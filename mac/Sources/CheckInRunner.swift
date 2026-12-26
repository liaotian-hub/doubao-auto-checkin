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
        log("正在启动/唤起豆包：\(appPath)")
        if !MacAutomation.launchOrActivateDoubao(appPath: appPath) {
            let msg = "启动豆包失败，请检查应用路径是否正确"
            log("❌ \(msg)")
            saveOutcome(&state, today: today, status: .failed, message: msg)
            return CheckResult(status: .failed, message: msg)
        }

        // 2. Wait for running app & main window (up to 25s)
        let winStart = Date()
        var runningApp: NSRunningApplication?
        var targetWin: TargetWindowInfo?

        while Date().timeIntervalSince(winStart) < 25 {
            if cancelRequested {
                return CheckResult(status: .failed, message: "已取消")
            }
            if let app = MacAutomation.findRunningDoubao(appPath: appPath) {
                runningApp = app
                MacAutomation.bringToFront(app: app)
                if let win = MacAutomation.findMainWindow(for: app.processIdentifier) {
                    targetWin = win
                    break
                }
            }
            sleepCancellable(0.7)
        }

        guard let app = runningApp, let win = targetWin else {
            let msg = "等待豆包主窗口超时（请确认豆包能正常打开）"
            log("❌ \(msg)")
            saveOutcome(&state, today: today, status: .failed, message: msg)
            return CheckResult(status: .failed, message: msg)
        }

        MacAutomation.bringToFront(app: app)
        log("豆包窗口已就绪，等待界面及左下角签到卡片加载...")
        sleepCancellable(2.2)

        // 3. Poll for sign-in card
        let postAction = PostActionMode(rawValue: config.postAction) ?? .hideApp
        let scanStart = Date()
        var scanCount = 0

        while Date().timeIntervalSince(scanStart) < Double(config.waitSeconds) {
            if cancelRequested {
                return CheckResult(status: .failed, message: "已取消")
            }

            scanCount += 1
            guard MacAutomation.targetUnchanged(win) else {
                return pending(&state, today, "窗口已变化、失焦或锁屏，暂停操作")
            }
            let det = RecognitionEngine.detectDoubao(window: win)
            guard !cancelRequested, MacAutomation.targetUnchanged(win) else {
                return pending(&state, today, "已取消或窗口变化，本次暂停")
            }

            if det.outcome == .alreadySignedIn {
                log("✅ \(det.detail)")
                finishWindow(app: app, mode: postAction)
                saveOutcome(&state, today: today, status: .alreadyDone, message: "今日已签到")
                return CheckResult(status: .alreadyDone, message: "今日已签到")
            }

            if det.outcome == .foundButton {
                guard let idle = MacAutomation.waitForMouseIdle(cancelled: { self.cancelRequested }),
                      MacAutomation.targetUnchanged(win) else {
                    return pending(&state, today, "操作已取消、鼠标忙或窗口变化，未点击")
                }
                let fresh = RecognitionEngine.detectDoubao(window: win)
                guard fresh.outcome == .foundButton,
                      MacAutomation.tryClick(fresh.screenPoint, in: win, idle: idle,
                                             cancelled: { self.cancelRequested }) else {
                    return pending(&state, today, "未能确认按钮或操作被中断，请手动检查")
                }
                log("已点击，等待明确的已签到提示…")
                for attempt in 0..<3 {
                    sleepCancellable(attempt == 0 ? 1.6 : 0.9)
                    guard !cancelRequested, MacAutomation.targetUnchanged(win) else { break }
                    let verify = RecognitionEngine.detectDoubao(window: win)
                    guard verify.outcome == .alreadySignedIn else { continue }
                    guard !cancelRequested, MacAutomation.targetUnchanged(win) else { break }
                    saveOutcome(&state, today: today, status: .success, message: "签到成功")
                    finishWindow(app: app, mode: postAction)
                    return CheckResult(status: .success, message: "签到成功")
                }
                return pending(&state, today, "已点击，待确认。请在豆包内查看签到状态")
            } else if scanCount == 1 || scanCount % 4 == 0 {
                log("… 第 \(scanCount) 次扫描：\(det.detail)（继续等待卡片加载）")
            }

            sleepCancellable(1.2)
        }

        let timeoutMsg = "等待超时未见签到卡片（可能今日已签、未登录或未授屏幕录制权限）"
        log("ℹ️ \(timeoutMsg)")
        saveOutcome(&state, today: today, status: .notFoundOrMaybeDone, message: timeoutMsg)
        return CheckResult(status: .notFoundOrMaybeDone, message: timeoutMsg)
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
