import Foundation
import AppKit

final class CheckInRunner {
    var onLog: ((String) -> Void)?
    private let lock = NSLock()
    private var cancelled = false
    private var cancelRequested: Bool {
        lock.lock()
        defer { lock.unlock() }
        return cancelled
    }

    func setCancelled(_ value: Bool) {
        lock.lock()
        cancelled = value
        lock.unlock()
    }

    private func log(_ msg: String) {
        StorageManager.appendLog(msg)
        onLog?(msg)
    }

    func runDoubao(config: AppConfig, state: inout CheckInState, forceManual: Bool) -> CheckResult {
        let today = StorageManager.todayString()

        if !forceManual && config.onlyOncePerDay && state.lastDate == today {
            log("豆包：今日已签到完成，跳过。")
            return CheckResult(status: .skipped, message: "今日已签到")
        }

        log("====== 开始豆包自动签到 (macOS) ======")

        if !Permissions.isAccessibilityTrusted(prompt: false) {
            let msg = "尚未授予「辅助功能」权限，无法模拟点击，请在主界面点击一键授权"
            log("❌ \(msg)")
            saveOutcome(&state, today: today, status: .failed, message: msg)
            return CheckResult(status: .failed, message: msg)
        }

        if !Permissions.isScreenRecordingGranted() {
            log("⚠️ 提示：尚未授予「屏幕录制」权限，OCR 识别可能无法截取豆包画面。")
        }

        var appPath = config.doubaoAppPath
        if appPath.isEmpty || !FileManager.default.fileExists(atPath: appPath) {
            appPath = AppLocator.findDoubaoApp()
        }

        if appPath.isEmpty || !FileManager.default.fileExists(atPath: appPath) {
            let msg = "未找到豆包应用，请在界面中手动选择 豆包.app"
            log("❌ \(msg)")
            saveOutcome(&state, today: today, status: .failed, message: msg)
            return CheckResult(status: .failed, message: msg)
        }

        // 1. Launch or wake Doubao
        let wasAlreadyRunning = (MacAutomation.findRunningDoubao(appPath: appPath) != nil)
        log(wasAlreadyRunning ? "检测到豆包已在运行，正在唤起主窗口..." : "正在启动豆包：\(appPath)")
        if !MacAutomation.launchOrActivateDoubao(appPath: appPath) {
            let msg = "启动豆包失败，请检查应用路径是否正确"
            log("❌ \(msg)")
            saveOutcome(&state, today: today, status: .failed, message: msg)
            return CheckResult(status: .failed, message: msg)
        }

        // 2. Wait patiently for running app & main window (up to 90s for slower/booting Macs)
        let winStart = Date()
        var runningApp: NSRunningApplication?
        var targetWin: TargetWindowInfo?
        var nextWaitLogSec = 12

        while Date().timeIntervalSince(winStart) < 90 {
            if cancelRequested {
                return CheckResult(status: .failed, message: "已取消")
            }
            let elapsedSec = Int(Date().timeIntervalSince(winStart))
            if elapsedSec >= nextWaitLogSec {
                log("… 豆包正在加载中，已等待 \(elapsedSec) 秒（适配慢启动环境，最长等待 90 秒）...")
                nextWaitLogSec += 12
            }
            if let app = MacAutomation.findRunningDoubao(appPath: appPath) {
                runningApp = app
                MacAutomation.bringToFront(app: app)
                if let win = MacAutomation.findMainWindow(for: app.processIdentifier) {
                    targetWin = win
                    break
                }
            }
            sleepCancellable(0.8)
        }

        guard let app = runningApp, var win = targetWin else {
            let msg = "等待豆包主窗口超时（已等待 90 秒，请确认豆包能正常打开）"
            log("❌ \(msg)")
            saveOutcome(&state, today: today, status: .failed, message: msg)
            return CheckResult(status: .failed, message: msg)
        }

        MacAutomation.bringToFront(app: app)
        log(wasAlreadyRunning
            ? "豆包窗口已就绪（热启动），快速扫描左下角签到卡片..."
            : "豆包窗口已就绪，自适应等待页面渲染与左下角签到卡片弹出...")
        sleepCancellable(wasAlreadyRunning ? 1.0 : 2.0)

        // 3. Adaptive progressive-backoff polling for sign-in card
        // - Warm start: fast 4s scan, then immediately verify authoritative status via "免费用豆包工作" page
        // - Cold start: wait up to WaitSeconds (90s); once UI is ready, allow 12s for card popup then verify via task page
        let postAction = PostActionMode(rawValue: config.postAction) ?? .hideApp
        let maxWaitSeconds = Double(max(30, config.waitSeconds))
        let cardGraceAfterUiReadySeconds: Double = wasAlreadyRunning ? 4.0 : 12.0
        let scanStart = Date()
        var uiReadyTime: Date?
        var incentiveAlreadyTried = false
        var scanCount = 0

        while Date().timeIntervalSince(scanStart) < maxWaitSeconds {
            if cancelRequested {
                return CheckResult(status: .failed, message: "已取消")
            }

            if MacAutomation.isScreenLocked() {
                return pending(&state, today, "检测到系统已锁屏，本次暂停")
            }

            scanCount += 1
            if app.isHidden || app.isTerminated {
                log("ℹ️ 检测到你已隐藏或关闭豆包，立即停止本轮自动签到，不再重复弹出。")
                return CheckResult(status: .userDismissed, message: "已手动关闭豆包，今日暂停自动打扰")
            }
            guard let freshWin = MacAutomation.findMainWindow(for: app.processIdentifier) else {
                log("ℹ️ 检测到你已关闭或最小化豆包窗口，立即停止本轮自动签到，不再重复弹出。")
                return CheckResult(status: .userDismissed, message: "已手动关闭豆包，今日暂停自动打扰")
            }
            win = freshWin

            let det = RecognitionEngine.detectDoubao(window: win)
            if cancelRequested {
                return CheckResult(status: .failed, message: "已取消")
            }

            if det.uiReady && uiReadyTime == nil {
                uiReadyTime = Date()
                log("📄 豆包主界面已就绪，等待左下角签到卡片（最多 \(Int(cardGraceAfterUiReadySeconds)) 秒，未见卡片将自动进入官方任务页核验真实状态）...")
            }

            if det.outcome == .alreadySignedIn {
                log("✅ \(det.detail)")
                finishWindow(app: app, mode: postAction)
                saveOutcome(&state, today: today, status: .alreadyDone, message: "今日已签到")
                return CheckResult(status: .alreadyDone, message: "今日已签到")
            }

            if det.outcome == .foundButton {
                log(String(format: "🎯 识别到按钮（%@）：%@，坐标 (%.0f, %.0f)",
                           det.source, det.detail, det.screenPoint.x, det.screenPoint.y))

                var usedDirectAx = false
                if let axEl = det.axElement, RecognitionEngine.tryPressAxElement(axEl) {
                    usedDirectAx = true
                    log("⚡ 已通过辅助功能直接触发「立即签到」（免抢焦点/不动鼠标），等待核验…")
                } else {
                    guard MacAutomation.waitForBriefMousePause(maxWaitSeconds: 2.0, cancelled: { self.cancelRequested }) else {
                        return CheckResult(status: .failed, message: "已取消")
                    }

                    if app.isHidden || app.isTerminated {
                        log("ℹ️ 检测到你已隐藏/关闭豆包，停止本轮签到。")
                        return CheckResult(status: .userDismissed, message: "已手动关闭豆包，今日暂停自动打扰")
                    }
                    guard let latestWin = MacAutomation.findMainWindow(for: app.processIdentifier) else {
                        log("ℹ️ 检测到豆包窗口已关闭/最小化，停止本轮签到。")
                        return CheckResult(status: .userDismissed, message: "已手动关闭豆包，今日暂停自动打扰")
                    }
                    win = latestWin

                    let fresh = RecognitionEngine.detectDoubao(window: win)
                    if fresh.outcome == .alreadySignedIn {
                        log("✅ \(fresh.detail)")
                        finishWindow(app: app, mode: postAction)
                        saveOutcome(&state, today: today, status: .alreadyDone, message: "今日已签到")
                        return CheckResult(status: .alreadyDone, message: "今日已签到")
                    }
                    let clickPt = (fresh.outcome == .foundButton) ? fresh.screenPoint : det.screenPoint

                    guard MacAutomation.tryClick(clickPt, app: app, in: win, cancelled: { self.cancelRequested }) else {
                        if app.isHidden || app.isTerminated || MacAutomation.findMainWindow(for: app.processIdentifier) == nil {
                            log("ℹ️ 检测到豆包窗口已关闭/隐藏，停止重试。")
                            return CheckResult(status: .userDismissed, message: "已手动关闭豆包，今日暂停自动打扰")
                        }
                        log("⚠️ 目标区域暂时被其他窗口遮挡，1 秒后重试...")
                        sleepCancellable(1.0)
                        continue
                    }

                    log("🖱️ 已点击「立即签到」，等待签到结果核验…")
                }

                var vanishedConfirmCount = 0
                for attempt in 0..<3 {
                    sleepCancellable(attempt == 0 ? 1.8 : 1.0)
                    guard !cancelRequested, !MacAutomation.isScreenLocked() else { break }
                    if app.isHidden || app.isTerminated {
                        saveOutcome(&state, today: today, status: .success, message: "已点击签到")
                        return CheckResult(status: .success, message: "已点击签到")
                    }
                    guard let curWin = MacAutomation.findMainWindow(for: app.processIdentifier) else {
                        saveOutcome(&state, today: today, status: .success, message: "已点击签到")
                        return CheckResult(status: .success, message: "已点击签到")
                    }
                    win = curWin
                    let verify = RecognitionEngine.detectDoubao(window: win)
                    if verify.outcome == .alreadySignedIn {
                        log("✅ 豆包签到成功！（\(verify.detail)）")
                        saveOutcome(&state, today: today, status: .success, message: "签到成功")
                        finishWindow(app: app, mode: postAction)
                        return CheckResult(status: .success, message: "签到成功")
                    }
                    if verify.outcome == .notFound {
                        vanishedConfirmCount += 1
                        if vanishedConfirmCount >= 2 {
                            log("✅ 豆包签到成功！（点击后签到卡片已消失）")
                            saveOutcome(&state, today: today, status: .success, message: "签到成功（卡片已消失）")
                            finishWindow(app: app, mode: postAction)
                            return CheckResult(status: .success, message: "签到成功（卡片已消失）")
                        }
                    } else {
                        vanishedConfirmCount = 0
                        if attempt == 1 && usedDirectAx {
                            log("ℹ️ 辅助功能直接触发未生效，自动切换为真实鼠标点击重试…")
                            _ = MacAutomation.tryClick(verify.screenPoint, app: app, in: win, cancelled: { self.cancelRequested })
                        }
                    }
                }
                return pending(&state, today, "已点击，但按钮仍在，请在豆包内确认")
            } else {
                if let readyAt = uiReadyTime, Date().timeIntervalSince(readyAt) >= cardGraceAfterUiReadySeconds {
                    incentiveAlreadyTried = true
                    log("🔍 左下角未弹出签到卡片，正在自动打开「免费用豆包工作」核验官方真实签到状态...")
                    if let verified = verifyOrCheckInViaIncentivePage(app: app, win: win, state: &state, today: today, postAction: postAction) {
                        return verified
                    }
                    break
                }
                if scanCount == 1 || scanCount % 4 == 0 {
                    let waited = Int(Date().timeIntervalSince(scanStart))
                    log("… 第 \(scanCount) 次扫描（已等 \(waited)s）：\(det.detail)")
                }
            }

            let elapsed = Date().timeIntervalSince(scanStart)
            let interval = elapsed < 15 ? 1.2 : (elapsed < 40 ? 2.2 : 3.5)
            sleepCancellable(interval)
        }

        if !incentiveAlreadyTried && !cancelRequested && !MacAutomation.isScreenLocked() && !app.isHidden && !app.isTerminated {
            if let curWin = MacAutomation.findMainWindow(for: app.processIdentifier),
               let verified = verifyOrCheckInViaIncentivePage(app: app, win: curWin, state: &state, today: today, postAction: postAction) {
                return verified
            }
        }

        let timeoutMsg = "等待超时未见签到卡片（可能尚未登录、未授屏幕录制权限或活动入口变更）"
        log("ℹ️ \(timeoutMsg)")
        saveOutcome(&state, today: today, status: .notFoundOrMaybeDone, message: timeoutMsg)
        return CheckResult(status: .notFoundOrMaybeDone, message: timeoutMsg)
    }

    private func verifyOrCheckInViaIncentivePage(
        app: NSRunningApplication,
        win: TargetWindowInfo,
        state: inout CheckInState,
        today: String,
        postAction: PostActionMode
    ) -> CheckResult? {
        if cancelRequested || MacAutomation.isScreenLocked() || app.isHidden || app.isTerminated { return nil }
        let pid = app.processIdentifier
        var openedByUs = false
        var inspect = RecognitionEngine.inspectIncentivePage(pid: pid)

        if inspect.status == .notLoaded {
            guard let (profileEl, profilePt) = RecognitionEngine.findBottomLeftProfileButton(pid: pid, winRect: win.bounds) else {
                log("ℹ️ 未找到左下角头像按钮，无法打开官方任务页核验。")
                return nil
            }
            let menuKeywords = ["免费用豆包工作", "免费用豆包", "免费领额度"]
            var menuMatch: (AXUIElement, CGPoint)?
            if RecognitionEngine.tryPressAxElement(profileEl) {
                sleepCancellable(0.6)
                menuMatch = RecognitionEngine.findMenuItemInDoubao(pid: pid, keywords: menuKeywords)
            }
            if menuMatch == nil {
                _ = MacAutomation.tryClick(profilePt, app: app, in: win, cancelled: { self.cancelRequested })
                sleepCancellable(0.8)
                menuMatch = RecognitionEngine.findMenuItemInDoubao(pid: pid, keywords: menuKeywords)
            }

            guard let (menuEl, menuPt) = menuMatch else {
                log("ℹ️ 展开菜单中未找到「免费用豆包工作」入口（可能未登录或无活动入口）。")
                return nil
            }

            log("📋 已找到入口「免费用豆包工作」，正在打开核验今日签到状态...")
            if !MacAutomation.tryClick(menuPt, app: app, in: win, refocus: false, cancelled: { self.cancelRequested }) {
                _ = RecognitionEngine.tryPressAxElement(menuEl)
            }
            openedByUs = true

            let loadStart = Date()
            while Date().timeIntervalSince(loadStart) < 12 && !cancelRequested {
                sleepCancellable(1.0)
                if app.isHidden || app.isTerminated || MacAutomation.findMainWindow(for: pid) == nil {
                    return CheckResult(status: .userDismissed, message: "已手动关闭豆包，今日暂停自动打扰")
                }
                inspect = RecognitionEngine.inspectIncentivePage(pid: pid)
                if inspect.status != .notLoaded { break }
            }
        }

        if inspect.status == .alreadySignedIn {
            log("✅ \(inspect.detail)")
            if openedByUs {
                RecognitionEngine.closeIncentiveTab(pid: pid)
                sleepCancellable(0.4)
            }
            saveOutcome(&state, today: today, status: .alreadyDone, message: "今日已签到（官方任务页核验确认）")
            finishWindow(app: app, mode: postAction)
            return CheckResult(status: .alreadyDone, message: "今日已签到（官方任务页核验确认）")
        }

        if inspect.status == .needsCheckIn {
            log("🎯 \(inspect.detail)，正在通过官方任务页直接补签...")
            var triggered = RecognitionEngine.tryPressAxElement(inspect.signButton)
            if !triggered && inspect.signButtonPoint != .zero {
                triggered = MacAutomation.tryClick(inspect.signButtonPoint, app: app, in: win, cancelled: { self.cancelRequested })
            }
            if triggered {
                for _ in 0..<3 {
                    sleepCancellable(1.4)
                    let recheck = RecognitionEngine.inspectIncentivePage(pid: pid)
                    if recheck.status == .alreadySignedIn {
                        log("✅ 官方任务页补签成功！（\(recheck.detail)）")
                        if openedByUs {
                            RecognitionEngine.closeIncentiveTab(pid: pid)
                            sleepCancellable(0.4)
                        }
                        saveOutcome(&state, today: today, status: .success, message: "任务页补签成功")
                        finishWindow(app: app, mode: postAction)
                        return CheckResult(status: .success, message: "任务页补签成功")
                    }
                }
            }
            if openedByUs { RecognitionEngine.closeIncentiveTab(pid: pid) }
            return pending(&state, today, "已在官方任务页尝试补签，请抽空确认")
        }

        if openedByUs { RecognitionEngine.closeIncentiveTab(pid: pid) }
        return nil
    }

    private func pending(_ state: inout CheckInState, _ today: String, _ message: String) -> CheckResult {
        log(message)
        saveOutcome(&state, today: today, status: .notFoundOrMaybeDone, message: message)
        return CheckResult(status: .notFoundOrMaybeDone, message: message)
    }

    private func finishWindow(app: NSRunningApplication, mode: PostActionMode) {
        MacAutomation.applyPostAction(app: app, mode: mode)
        switch mode {
        case .hideApp:
            log("已自动隐藏豆包到后台。")
        case .minimizeWindow:
            log("已自动最小化豆包窗口。")
        case .keepOpen:
            break
        }
    }

    private func saveOutcome(_ state: inout CheckInState, today: String, status: CheckResultStatus, message: String) {
        if status == .success || status == .alreadyDone {
            state.lastDate = today
        }
        state.lastMessage = message
        StorageManager.saveState(state)
    }

    private func sleepCancellable(_ seconds: Double) {
        let end = Date().addingTimeInterval(seconds)
        while Date() < end && !cancelRequested {
            Thread.sleep(forTimeInterval: min(0.2, end.timeIntervalSinceNow))
        }
    }
}
