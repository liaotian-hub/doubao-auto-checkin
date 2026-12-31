import Foundation
import AppKit
import UserNotifications
import UniformTypeIdentifiers

final class AppDelegate: NSObject, NSApplicationDelegate, NSWindowDelegate {
    private var config = StorageManager.loadConfig()
    private var state = StorageManager.loadState()
    private let runner = CheckInRunner()
    private let isAutoStartLaunch: Bool
    private let isJustUpdated: Bool

    private var statusItem: NSStatusItem!
    private var mainWindow: NSWindow?

    // UI Controls
    private var lblStatus: NSTextField!
    private var lblPermAx: NSTextField!
    private var lblPermScr: NSTextField!
    private var txtPath: NSTextField!
    private var chkAutoStart: NSButton!
    private var txtDelay: NSTextField!
    private var popPostAction: NSPopUpButton!
    private var chkBgWatch: NSButton!
    private var dtpDailyTime: NSDatePicker!
    private var chkOncePerDay: NSButton!
    private var chkAutoUpdate: NSButton!
    private var btnRun: NSButton!
    private var btnStop: NSButton!
    private var btnCheckUpdate: NSButton!
    private var btnCopyLog: NSButton!
    private var lblLogHeader: NSTextField!
    private var txtLog: NSTextView!

    // Runtime & cross-day state
    private var isRunning = false
    private var isUpdating = false
    private var lastUpdateCheckDate = ""
    private var watchTimer: Timer?
    private var lastObservedDate = StorageManager.todayString()
    private var autoRetryDate = ""
    private var autoFailCountToday = 0
    private var nextAutoRetryAfter = Date.distantPast
    private var wakeTriggerPending = false
    private let stateLock = NSLock()

    private let maxAutoAttemptsPerDay = 3
    private let autoRetryCooldownMinutes = [5, 15, 30]

    init(isAutoStartLaunch: Bool, isJustUpdated: Bool) {
        self.isAutoStartLaunch = isAutoStartLaunch
        self.isJustUpdated = isJustUpdated
        super.init()
    }

    func applicationDidFinishLaunching(_ notification: Notification) {
        _ = NetworkMonitor.shared
        autoDetectPathIfEmpty()
        AppLocator.setAutoStart(enabled: config.autoStart)

        runner.onLog = { [weak self] msg in
            DispatchQueue.main.async {
                self?.appendLog(msg)
            }
        }

        setupStatusBar()
        buildMainWindow()
        setupBackgroundWatchers()
        requestNotificationPermission()

        appendLog(String(format: "豆包签到助手 v%@ (macOS) 已启动 | 跨天守护：%@（每日 %02d:%02d 及解锁/开盖）| 自动更新：%@",
                         StorageManager.appVersion,
                         config.enableBackgroundWatch ? "已开启" : "已关闭",
                         config.dailyCheckHour,
                         config.dailyCheckMinute,
                         config.autoCheckUpdate ? "已开启" : "已关闭"))

        if isJustUpdated {
            appendLog("🎉 已自动更新至最新版本 v\(StorageManager.appVersion)！")
            sendNotification(title: "豆包每日自动签到助手", body: "已自动更新至最新版本 v\(StorageManager.appVersion)！")
        }

        if isAutoStartLaunch {
            beginStartupAutoCheckIn()
        } else {
            showMainWindow()
        }

        if config.autoCheckUpdate {
            DispatchQueue.global(qos: .utility).asyncAfter(deadline: .now() + 12) { [weak self] in
                guard let self = self else { return }
                let today = StorageManager.todayString()
                if self.lastUpdateCheckDate != today && NetworkMonitor.shared.isConnected {
                    self.lastUpdateCheckDate = today
                    self.checkAndApplyUpdate(manual: false)
                }
            }
        }
    }

    func applicationWillTerminate(_ notification: Notification) {
        watchTimer?.invalidate()
        NSWorkspace.shared.notificationCenter.removeObserver(self)
        DistributedNotificationCenter.default().removeObserver(self)
    }

    func windowShouldClose(_ sender: NSWindow) -> Bool {
        // Hide window instead of quitting so menu bar guard keeps running
        sender.orderOut(nil)
        sendNotification(title: "豆包每日自动签到助手", body: "已隐藏到顶部菜单栏继续守护，无论明天是否关机，解锁或到点后都会自动签到。")
        return false
    }

    private func autoDetectPathIfEmpty() {
        if config.doubaoAppPath.isEmpty || !FileManager.default.fileExists(atPath: config.doubaoAppPath) {
            let found = AppLocator.findDoubaoApp()
            if !found.isEmpty {
                config.doubaoAppPath = found
                StorageManager.saveConfig(config)
            }
        }
    }

    private func setupStatusBar() {
        statusItem = NSStatusBar.system.statusItem(withLength: NSStatusItem.squareLength)
        if let btn = statusItem.button {
            btn.image = createMenuBarIcon()
            btn.toolTip = "豆包每日自动签到助手 v\(StorageManager.appVersion)"
        }

        let menu = NSMenu()
        menu.addItem(withTitle: "打开主界面", action: #selector(menuOpenMain), keyEquivalent: "o")
        menu.addItem(withTitle: "立即执行签到", action: #selector(menuRunNow), keyEquivalent: "r")
        menu.addItem(withTitle: "检查更新", action: #selector(menuCheckUpdate), keyEquivalent: "u")
        menu.addItem(withTitle: "📋 复制日志反馈", action: #selector(menuCopyLog), keyEquivalent: "c")
        menu.addItem(withTitle: "打开日志文件夹", action: #selector(menuOpenLogs), keyEquivalent: "l")
        menu.addItem(NSMenuItem.separator())
        menu.addItem(withTitle: "退出程序", action: #selector(menuQuit), keyEquivalent: "q")
        for item in menu.items {
            item.target = self
        }
        statusItem.menu = menu
    }

    private func createMenuBarIcon() -> NSImage {
        let size = NSSize(width: 18, height: 18)
        let img = NSImage(size: size, flipped: false) { rect in
            let path = NSBezierPath(ovalIn: rect.insetBy(dx: 1.5, dy: 1.5))
            NSColor.labelColor.setStroke()
            path.lineWidth = 1.6
            path.stroke()

            let check = NSBezierPath()
            check.move(to: NSPoint(x: 5.2, y: 9.0))
            check.line(to: NSPoint(x: 8.0, y: 6.2))
            check.line(to: NSPoint(x: 13.0, y: 11.8))
            check.lineWidth = 1.8
            check.lineCapStyle = .round
            check.lineJoinStyle = .round
            check.stroke()
            return true
        }
        img.isTemplate = true
        return img
    }

    private func buildMainWindow() {
        let win = NSWindow(
            contentRect: NSRect(x: 0, y: 0, width: 620, height: 642),
            styleMask: [.titled, .closable, .miniaturizable],
            backing: .buffered,
            defer: false
        )
        win.title = "豆包每日自动签到助手 v\(StorageManager.appVersion) (macOS)"
        win.center()
        win.delegate = self
        win.isReleasedWhenClosed = false

        let root = NSView(frame: win.contentView!.bounds)
        root.autoresizingMask = [.width, .height]
        win.contentView = root

        let W: CGFloat = 620
        let pad: CGFloat = 18
        var y: CGFloat = 588

        // 1. Status label
        let lblTitle = makeLabel("豆包今日签到状态", bold: true, frame: NSRect(x: pad, y: y + 22, width: 240, height: 20))
        lblStatus = makeLabel("", bold: false, frame: NSRect(x: pad, y: y, width: W - pad * 2, height: 20))
        root.addSubview(lblTitle)
        root.addSubview(lblStatus)
        y -= 44

        // 2. Permissions box (critical on macOS)
        let permBox = NSBox(frame: NSRect(x: pad, y: y - 48, width: W - pad * 2, height: 84))
        permBox.title = "macOS 必需权限（首次使用点击右侧按钮授权，之后永久生效）"
        let permContent = permBox.contentView!

        lblPermAx = makeLabel("", bold: false, frame: NSRect(x: 10, y: 34, width: 320, height: 20))
        let btnPermAx = NSButton(title: "前往开启辅助功能", target: self, action: #selector(onOpenAxSettings))
        btnPermAx.bezelStyle = .rounded
        btnPermAx.frame = NSRect(x: 340, y: 30, width: 136, height: 26)

        lblPermScr = makeLabel("", bold: false, frame: NSRect(x: 10, y: 8, width: 320, height: 20))
        let btnPermScr = NSButton(title: "前往开启屏幕录制", target: self, action: #selector(onOpenScrSettings))
        btnPermScr.bezelStyle = .rounded
        btnPermScr.frame = NSRect(x: 340, y: 4, width: 136, height: 26)

        let btnRefreshPerm = NSButton(title: "刷新状态", target: self, action: #selector(onRefreshPermissions))
        btnRefreshPerm.bezelStyle = .rounded
        btnRefreshPerm.frame = NSRect(x: 484, y: 17, width: 80, height: 28)

        permContent.addSubview(lblPermAx)
        permContent.addSubview(btnPermAx)
        permContent.addSubview(lblPermScr)
        permContent.addSubview(btnPermScr)
        permContent.addSubview(btnRefreshPerm)
        root.addSubview(permBox)
        y -= 104

        // 3. App path box
        let appBox = NSBox(frame: NSRect(x: pad, y: y - 46, width: W - pad * 2, height: 86))
        appBox.title = "豆包应用路径（自动查找 /Applications/豆包.app）"
        let appContent = appBox.contentView!

        let lblPath = makeLabel("应用路径:", bold: false, frame: NSRect(x: 10, y: 36, width: 70, height: 20))
        txtPath = NSTextField(frame: NSRect(x: 82, y: 34, width: 396, height: 24))
        txtPath.stringValue = config.doubaoAppPath
        let btnBrowse = NSButton(title: "选择...", target: self, action: #selector(onBrowseApp))
        btnBrowse.bezelStyle = .rounded
        btnBrowse.frame = NSRect(x: 486, y: 32, width: 78, height: 28)

        let btnAutoFind = NSButton(title: "重新自动查找本机豆包", target: self, action: #selector(onAutoFindApp))
        btnAutoFind.bezelStyle = .rounded
        btnAutoFind.frame = NSRect(x: 82, y: 4, width: 168, height: 26)

        appContent.addSubview(lblPath)
        appContent.addSubview(txtPath)
        appContent.addSubview(btnBrowse)
        appContent.addSubview(btnAutoFind)
        root.addSubview(appBox)
        y -= 102

        // 4. Settings box
        let setBox = NSBox(frame: NSRect(x: pad, y: y - 122, width: W - pad * 2, height: 162))
        setBox.title = "开机自启、不关机跨天签到、自动更新与窗口习惯"
        let setContent = setBox.contentView!

        chkAutoStart = NSButton(checkboxWithTitle: "登录开机自动签到", target: self, action: #selector(onConfigChanged))
        chkAutoStart.state = config.autoStart ? .on : .off
        chkAutoStart.frame = NSRect(x: 10, y: 108, width: 155, height: 22)

        let lblDelay = makeLabel("延迟(秒):", bold: false, frame: NSRect(x: 174, y: 109, width: 62, height: 20))
        txtDelay = NSTextField(frame: NSRect(x: 238, y: 107, width: 46, height: 22))
        txtDelay.stringValue = "\(config.startupDelaySeconds)"
        txtDelay.target = self
        txtDelay.action = #selector(onConfigChanged)

        let lblPost = makeLabel("签完后:", bold: false, frame: NSRect(x: 300, y: 109, width: 52, height: 20))
        popPostAction = NSPopUpButton(frame: NSRect(x: 354, y: 105, width: 146, height: 26))
        popPostAction.addItems(withTitles: ["自动隐藏豆包(推荐)", "最小化豆包窗口", "保持打开"])
        popPostAction.selectItem(at: max(0, min(2, config.postAction)))
        popPostAction.target = self
        popPostAction.action = #selector(onConfigChanged)

        chkBgWatch = NSButton(checkboxWithTitle: "不关机/合盖唤醒也自动签到（解锁或每天定时巡检）", target: self, action: #selector(onConfigChanged))
        chkBgWatch.state = config.enableBackgroundWatch ? .on : .off
        chkBgWatch.frame = NSRect(x: 10, y: 74, width: 356, height: 22)

        let lblTime = makeLabel("定时:", bold: false, frame: NSRect(x: 374, y: 75, width: 38, height: 20))
        dtpDailyTime = NSDatePicker(frame: NSRect(x: 416, y: 72, width: 84, height: 26))
        dtpDailyTime.datePickerElements = .hourMinute
        dtpDailyTime.datePickerStyle = .textFieldAndStepper
        var comps = Calendar.current.dateComponents([.year, .month, .day], from: Date())
        comps.hour = config.dailyCheckHour
        comps.minute = config.dailyCheckMinute
        dtpDailyTime.dateValue = Calendar.current.date(from: comps) ?? Date()
        dtpDailyTime.target = self
        dtpDailyTime.action = #selector(onConfigChanged)
        dtpDailyTime.isEnabled = config.enableBackgroundWatch

        chkOncePerDay = NSButton(checkboxWithTitle: "每天仅自动签到一次（当天重启/解锁不重复打扰）", target: self, action: #selector(onConfigChanged))
        chkOncePerDay.state = config.onlyOncePerDay ? .on : .off
        chkOncePerDay.frame = NSRect(x: 10, y: 42, width: 380, height: 22)

        chkAutoUpdate = NSButton(checkboxWithTitle: "自动检查更新（发现新版本自动下载并覆盖升级）", target: self, action: #selector(onConfigChanged))
        chkAutoUpdate.state = config.autoCheckUpdate ? .on : .off
        chkAutoUpdate.frame = NSRect(x: 10, y: 12, width: 380, height: 22)

        setContent.addSubview(chkAutoStart)
        setContent.addSubview(lblDelay)
        setContent.addSubview(txtDelay)
        setContent.addSubview(lblPost)
        setContent.addSubview(popPostAction)
        setContent.addSubview(chkBgWatch)
        setContent.addSubview(lblTime)
        setContent.addSubview(dtpDailyTime)
        setContent.addSubview(chkOncePerDay)
        setContent.addSubview(chkAutoUpdate)
        root.addSubview(setBox)
        y -= 166

        // 5. Action Buttons
        btnRun = NSButton(title: "▶ 立即签到测试", target: self, action: #selector(onRunNow))
        btnRun.bezelStyle = .rounded
        btnRun.keyEquivalent = "\r"
        btnRun.frame = NSRect(x: pad, y: y, width: 146, height: 32)

        btnStop = NSButton(title: "停止", target: self, action: #selector(onStop))
        btnStop.bezelStyle = .rounded
        btnStop.isEnabled = false
        btnStop.frame = NSRect(x: pad + 154, y: y, width: 68, height: 32)

        btnCheckUpdate = NSButton(title: "检查更新", target: self, action: #selector(onCheckUpdate))
        btnCheckUpdate.bezelStyle = .rounded
        btnCheckUpdate.frame = NSRect(x: pad + 230, y: y, width: 88, height: 32)

        let btnReset = NSButton(title: "重置今日状态", target: self, action: #selector(onResetState))
        btnReset.bezelStyle = .rounded
        btnReset.frame = NSRect(x: W - pad - 118, y: y, width: 118, height: 32)

        root.addSubview(btnRun)
        root.addSubview(btnStop)
        root.addSubview(btnCheckUpdate)
        root.addSubview(btnReset)
        y -= 34

        // 6. Log Feedback Toolbar
        lblLogHeader = makeLabel("运行日志（遇到问题可点右侧按钮一键复制反馈）", bold: false, frame: NSRect(x: pad, y: y + 4, width: 350, height: 18))
        lblLogHeader.font = NSFont.systemFont(ofSize: 11.5)
        lblLogHeader.textColor = NSColor.secondaryLabelColor

        btnCopyLog = NSButton(title: "📋 复制日志反馈", target: self, action: #selector(onCopyLog))
        btnCopyLog.bezelStyle = .rounded
        btnCopyLog.frame = NSRect(x: W - pad - 224, y: y, width: 124, height: 26)

        let btnOpenLogs = NSButton(title: "打开日志目录", target: self, action: #selector(menuOpenLogs))
        btnOpenLogs.bezelStyle = .rounded
        btnOpenLogs.frame = NSRect(x: W - pad - 94, y: y, width: 94, height: 26)

        root.addSubview(lblLogHeader)
        root.addSubview(btnCopyLog)
        root.addSubview(btnOpenLogs)
        y -= 8

        // 7. Log viewer
        let scrollView = NSScrollView(frame: NSRect(x: pad, y: pad, width: W - pad * 2, height: y - pad))
        scrollView.hasVerticalScroller = true
        scrollView.borderType = .bezelBorder

        txtLog = NSTextView(frame: scrollView.bounds)
        txtLog.isEditable = false
        txtLog.font = NSFont.monospacedSystemFont(ofSize: 11.5, weight: .regular)
        txtLog.backgroundColor = NSColor(calibratedRed: 0.08, green: 0.11, blue: 0.18, alpha: 1.0)
        txtLog.textColor = NSColor(calibratedRed: 0.89, green: 0.91, blue: 0.94, alpha: 1.0)
        txtLog.autoresizingMask = [.width]
        scrollView.documentView = txtLog
        root.addSubview(scrollView)

        mainWindow = win
        refreshStatusLabel()
        refreshPermissionLabels()
    }

    private func makeLabel(_ text: String, bold: Bool, frame: NSRect) -> NSTextField {
        let lbl = NSTextField(labelWithString: text)
        lbl.frame = frame
        lbl.font = bold ? NSFont.boldSystemFont(ofSize: 13) : NSFont.systemFont(ofSize: 12.5)
        return lbl
    }

    private func showMainWindow() {
        refreshStatusLabel()
        refreshPermissionLabels()
        mainWindow?.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)
    }

    private func refreshStatusLabel() {
        let today = StorageManager.todayString()
        let done = (state.lastDate == today)
        let pendingHint = (autoRetryDate == today && autoFailCountToday > 0 && !state.lastMessage.isEmpty)
            ? state.lastMessage
            : "等待开机/解锁/定时触发或点击测试"

        if done {
            lblStatus.stringValue = "✅ 今日已完成签到（\(state.lastMessage)）"
            lblStatus.textColor = NSColor.systemGreen
        } else {
            lblStatus.stringValue = "⏳ 今日待签到（\(pendingHint)）"
            lblStatus.textColor = NSColor.systemOrange
        }
    }

    private func refreshPermissionLabels() {
        let axOk = Permissions.isAccessibilityTrusted(prompt: false)
        let scrOk = Permissions.isScreenRecordingGranted()

        lblPermAx.stringValue = axOk ? "✅ 辅助功能权限：已授权（可模拟点击）" : "❌ 辅助功能权限：未授权（必开）"
        lblPermAx.textColor = axOk ? NSColor.systemGreen : NSColor.systemRed

        lblPermScr.stringValue = scrOk ? "✅ 屏幕录制权限：已授权（可本地 OCR 识别）" : "❌ 屏幕录制权限：未授权（强烈建议开启）"
        lblPermScr.textColor = scrOk ? NSColor.systemGreen : NSColor.systemOrange
    }

    private func appendLog(_ msg: String) {
        guard let txtLog = txtLog else { return }
        let line = "[\(StorageManager.timeString())] \(msg)\n"
        let attrs: [NSAttributedString.Key: Any] = [
            .font: NSFont.monospacedSystemFont(ofSize: 11.5, weight: .regular),
            .foregroundColor: NSColor(calibratedRed: 0.89, green: 0.91, blue: 0.94, alpha: 1.0)
        ]
        txtLog.textStorage?.append(NSAttributedString(string: line, attributes: attrs))
        txtLog.scrollToEndOfDocument(nil)
    }

    private func setupBackgroundWatchers() {
        watchTimer = Timer.scheduledTimer(withTimeInterval: 120, repeats: true) { [weak self] _ in
            self?.onWatchTimerTick()
        }

        let wsCenter = NSWorkspace.shared.notificationCenter
        wsCenter.addObserver(self, selector: #selector(onSystemWake), name: NSWorkspace.didWakeNotification, object: nil)
        wsCenter.addObserver(self, selector: #selector(onScreenWake), name: NSWorkspace.screensDidWakeNotification, object: nil)

        DistributedNotificationCenter.default().addObserver(
            self,
            selector: #selector(onScreenUnlocked),
            name: NSNotification.Name("com.apple.screenIsUnlocked"),
            object: nil
        )
    }

    @objc private func onSystemWake() {
        handleWakeOrUnlock(reason: "检测到 Mac 从休眠/合盖唤醒")
    }

    @objc private func onScreenWake() {
        handleWakeOrUnlock(reason: "检测到屏幕唤醒")
    }

    @objc private func onScreenUnlocked() {
        handleWakeOrUnlock(reason: "检测到解锁屏幕")
    }

    private func handleWakeOrUnlock(reason: String) {
        guard config.enableBackgroundWatch else { return }

        let today = StorageManager.todayString()
        if lastObservedDate != today {
            lastObservedDate = today
            resetDailyAutoRetryState()
            DispatchQueue.main.async { self.refreshStatusLabel() }
        }

        let hour = Calendar.current.component(.hour, from: Date())
        if hour < 6 { return }
        guard canAutoTriggerNow(today: today) else { return }

        stateLock.lock()
        if wakeTriggerPending || isRunning {
            stateLock.unlock()
            return
        }
        wakeTriggerPending = true
        stateLock.unlock()

        DispatchQueue.global(qos: .utility).async { [weak self] in
            guard let self = self else { return }
            defer {
                self.stateLock.lock()
                self.wakeTriggerPending = false
                self.stateLock.unlock()
            }

            DispatchQueue.main.async {
                self.appendLog("\(reason)，且今日尚未签到，等待 15 秒系统与网络稳定后自动签到...")
            }

            let waitStart = Date()
            while (MacAutomation.isScreenLocked() || !NetworkMonitor.shared.isConnected)
                    && Date().timeIntervalSince(waitStart) < 120 {
                Thread.sleep(forTimeInterval: 2.0)
            }
            Thread.sleep(forTimeInterval: 15.0)

            let curToday = StorageManager.todayString()
            if self.config.enableBackgroundWatch && self.canAutoTriggerNow(today: curToday) && !MacAutomation.isScreenLocked() {
                DispatchQueue.main.async {
                    self.startRunAsync(forceManual: false, triggerReason: reason)
                }
            }
        }
    }

    private func onWatchTimerTick() {
        let today = StorageManager.todayString()
        if lastObservedDate != today {
            lastObservedDate = today
            resetDailyAutoRetryState()
            refreshStatusLabel()
            appendLog("已跨入新的一天 (\(today))，等待解锁或到达定时时间后自动签到。")
        }

        if config.autoCheckUpdate && lastUpdateCheckDate != today && NetworkMonitor.shared.isConnected {
            lastUpdateCheckDate = today
            checkAndApplyUpdate(manual: false)
        }

        guard config.enableBackgroundWatch else { return }
        guard canAutoTriggerNow(today: today) else { return }

        let now = Date()
        var comps = Calendar.current.dateComponents([.year, .month, .day], from: now)
        comps.hour = config.dailyCheckHour
        comps.minute = config.dailyCheckMinute
        guard let targetToday = Calendar.current.date(from: comps), now >= targetToday else { return }

        if MacAutomation.isScreenLocked() || !NetworkMonitor.shared.isConnected { return }

        startRunAsync(forceManual: false, triggerReason: String(format: "跨天定时巡检(%02d:%02d)", config.dailyCheckHour, config.dailyCheckMinute))
    }

    private func canAutoTriggerNow(today: String) -> Bool {
        if isRunning { return false }
        if config.onlyOncePerDay && state.lastDate == today { return false }

        if autoRetryDate != today {
            resetDailyAutoRetryState()
        }
        if autoFailCountToday >= maxAutoAttemptsPerDay { return false }
        if Date() < nextAutoRetryAfter { return false }
        return true
    }

    private func resetDailyAutoRetryState() {
        autoRetryDate = StorageManager.todayString()
        autoFailCountToday = 0
        nextAutoRetryAfter = Date.distantPast
    }

    private func beginStartupAutoCheckIn() {
        DispatchQueue.global(qos: .utility).async { [weak self] in
            guard let self = self else { return }
            let today = StorageManager.todayString()
            if self.config.onlyOncePerDay && self.state.lastDate == today {
                DispatchQueue.main.async { self.appendLog("开机检测：豆包今日已签到，无需打扰。") }
                return
            }

            DispatchQueue.main.async { self.appendLog("开机自启模式：等待桌面解锁与网络就绪...") }
            let start = Date()
            while (MacAutomation.isScreenLocked() || !NetworkMonitor.shared.isConnected)
                    && Date().timeIntervalSince(start) < 180 {
                Thread.sleep(forTimeInterval: 2.0)
            }

            let delay = max(5, self.config.startupDelaySeconds)
            DispatchQueue.main.async { self.appendLog("系统已就绪，将在 \(delay) 秒后自动签到豆包...") }
            Thread.sleep(forTimeInterval: Double(delay))

            DispatchQueue.main.async {
                self.startRunAsync(forceManual: false, triggerReason: "开机自启")
            }
        }
    }

    private func startRunAsync(forceManual: Bool, triggerReason: String) {
        if isRunning {
            appendLog("当前已有签到任务正在运行中...")
            return
        }

        saveUiToConfig()
        refreshPermissionLabels()
        runner.setCancelled(false)
        isRunning = true
        btnRun.isEnabled = false
        btnStop.isEnabled = true
        appendLog("触发来源：\(triggerReason)")

        let cfgSnapshot = config
        var stSnapshot = state

        DispatchQueue.global(qos: .userInitiated).async { [weak self] in
            guard let self = self else { return }
            let res = self.runner.runDoubao(config: cfgSnapshot, state: &stSnapshot, forceManual: forceManual)

            DispatchQueue.main.async {
                self.state = stSnapshot
                if !forceManual && res.status == .userDismissed {
                    let today = StorageManager.todayString()
                    if self.autoRetryDate != today { self.resetDailyAutoRetryState() }
                    self.autoFailCountToday = self.maxAutoAttemptsPerDay
                    self.appendLog("已尊重你的操作，今天不再自动弹出豆包（如需补签可手动点击「立即签到测试」）。")
                } else if !forceManual && !res.countsAsDoneToday && res.status != .skipped {
                    let today = StorageManager.todayString()
                    if self.autoRetryDate != today { self.resetDailyAutoRetryState() }
                    let idx = min(self.autoFailCountToday, self.autoRetryCooldownMinutes.count - 1)
                    let cooldownMin = self.autoRetryCooldownMinutes[idx]
                    self.autoFailCountToday += 1
                    self.nextAutoRetryAfter = Date().addingTimeInterval(TimeInterval(cooldownMin * 60))
                    if self.autoFailCountToday >= self.maxAutoAttemptsPerDay {
                        self.appendLog("今日自动尝试已达上限 (\(self.maxAutoAttemptsPerDay) 次)，今日不再自动打扰，可手动点击「立即签到测试」。")
                    } else {
                        self.appendLog("本次未完成签到，将在 \(cooldownMin) 分钟后自动重试（今日第 \(self.autoFailCountToday)/\(self.maxAutoAttemptsPerDay) 次，避开开机卡顿高峰）。")
                    }
                } else if res.countsAsDoneToday {
                    self.resetDailyAutoRetryState()
                }

                self.isRunning = false
                self.btnRun.isEnabled = true
                self.btnStop.isEnabled = false
                self.refreshStatusLabel()
                self.showSummaryNotification(res)
            }
        }
    }

    private func saveUiToConfig() {
        config.doubaoAppPath = txtPath.stringValue.trimmingCharacters(in: .whitespacesAndNewlines)
        config.autoStart = (chkAutoStart.state == .on)
        if let d = Int(txtDelay.stringValue), d >= 5, d <= 180 {
            config.startupDelaySeconds = d
        }
        config.postAction = popPostAction.indexOfSelectedItem
        config.enableBackgroundWatch = (chkBgWatch.state == .on)
        let hm = Calendar.current.dateComponents([.hour, .minute], from: dtpDailyTime.dateValue)
        config.dailyCheckHour = hm.hour ?? 9
        config.dailyCheckMinute = hm.minute ?? 0
        config.onlyOncePerDay = (chkOncePerDay.state == .on)
        config.autoCheckUpdate = (chkAutoUpdate.state == .on)
        dtpDailyTime.isEnabled = config.enableBackgroundWatch

        StorageManager.saveConfig(config)
        AppLocator.setAutoStart(enabled: config.autoStart)
    }

    private func requestNotificationPermission() {
        guard Bundle.main.bundleIdentifier != nil else { return }
        UNUserNotificationCenter.current().requestAuthorization(options: [.alert, .sound]) { _, _ in }
    }

    private func sendNotification(title: String, body: String) {
        guard Bundle.main.bundleIdentifier != nil else { return }
        let content = UNMutableNotificationContent()
        content.title = title
        content.body = body
        let req = UNNotificationRequest(identifier: UUID().uuidString, content: content, trigger: nil)
        UNUserNotificationCenter.current().add(req, withCompletionHandler: nil)
    }

    private func showSummaryNotification(_ res: CheckResult) {
        let icon: String
        var hasIssue = false
        switch res.status {
        case .success, .alreadyDone: icon = "✅"
        case .skipped: icon = "⏭️"
        case .userDismissed: icon = "⏸️"
        case .notFoundOrMaybeDone: icon = "ℹ️"; hasIssue = true
        case .failed: icon = "❌"; hasIssue = true
        }
        let summary = "\(icon) 豆包：\(res.message)"
        appendLog("------ 本次结果 ------ \(summary)")
        if hasIssue {
            lblLogHeader?.stringValue = "⚠️ 检测到异常/未完成，可点右侧「📋 复制日志反馈」发给开发者排查"
            lblLogHeader?.textColor = NSColor.systemOrange
            appendLog("💡 如需反馈问题，请点击上方「📋 复制日志反馈」按钮，直接粘贴发给开发者即可精准排查。")
        } else {
            lblLogHeader?.stringValue = "运行日志（遇到问题可点右侧按钮一键复制反馈）"
            lblLogHeader?.textColor = NSColor.secondaryLabelColor
        }
        sendNotification(title: "豆包每日自动签到助手", body: hasIssue ? "\(summary)（菜单栏可一键复制日志反馈）" : summary)
    }

    private func copyDiagnosticLog(notify: Bool) {
        let axOk = Permissions.isAccessibilityTrusted(prompt: false)
        let scrOk = Permissions.isScreenRecordingGranted()
        let permSummary = "辅助功能=\(axOk ? "已授权" : "未授权"), 屏幕录制=\(scrOk ? "已授权" : "未授权")"
        let report = StorageManager.buildDiagnosticReport(
            config: config,
            state: state,
            uiLogText: txtLog?.string ?? "",
            permSummary: permSummary
        )
        let pb = NSPasteboard.general
        pb.clearContents()
        pb.setString(report, forType: .string)

        appendLog("✅ 已复制完整诊断日志（含版本号/系统环境/最近 80 行脱敏日志）到剪贴板，直接粘贴发送即可！")
        btnCopyLog?.title = "✅ 已复制反馈！"
        DispatchQueue.main.asyncAfter(deadline: .now() + 2.5) { [weak self] in
            self?.btnCopyLog?.title = "📋 复制日志反馈"
        }
        if notify {
            sendNotification(title: "豆包每日自动签到助手", body: "已复制诊断日志到剪贴板，直接粘贴发送即可排查问题。")
        }
    }

    // MARK: - Auto Update
    private func checkAndApplyUpdate(manual: Bool) {
        if isUpdating {
            if manual { appendLog("正在检查/下载更新中，请稍候...") }
            return
        }
        isUpdating = true
        if manual {
            DispatchQueue.main.async {
                self.btnCheckUpdate.isEnabled = false
                self.btnCheckUpdate.title = "检查中..."
            }
        }

        DispatchQueue.global(qos: .utility).async { [weak self] in
            guard let self = self else { return }
            defer {
                DispatchQueue.main.async {
                    self.isUpdating = false
                    if manual {
                        self.btnCheckUpdate.isEnabled = true
                        self.btnCheckUpdate.title = "检查更新"
                    }
                }
            }

            if manual {
                DispatchQueue.main.async {
                    self.appendLog("正在检查 GitHub 最新版本（当前 v\(StorageManager.appVersion)）...")
                }
            }

            let res = AutoUpdater.checkForUpdate(currentVersion: StorageManager.appVersion)
            if !res.success {
                if manual {
                    DispatchQueue.main.async {
                        self.appendLog("检查更新失败：\(res.errorMessage)")
                        self.sendNotification(title: "豆包每日自动签到助手", body: "检查更新失败，请检查网络连接。")
                    }
                } else {
                    StorageManager.appendLog("后台检查更新跳过：\(res.errorMessage)")
                }
                return
            }

            if !res.hasUpdate {
                if manual {
                    DispatchQueue.main.async {
                        self.appendLog("✅ 当前已是最新版本 v\(StorageManager.appVersion)（远程最新 v\(res.latestVersion)）。")
                        self.sendNotification(title: "豆包每日自动签到助手", body: "当前已是最新版本 v\(StorageManager.appVersion)。")
                    }
                } else {
                    StorageManager.appendLog("后台检查更新：当前已是最新版本 v\(StorageManager.appVersion)")
                }
                return
            }

            DispatchQueue.main.async {
                self.appendLog("🚀 发现新版本 v\(res.latestVersion)（当前 v\(StorageManager.appVersion)），正在自动下载并覆盖升级...")
                self.sendNotification(title: "豆包每日自动签到助手", body: "发现新版本 v\(res.latestVersion)，正在后台下载并自动升级...")
                if manual { self.btnCheckUpdate.title = "下载中..." }
            }

            do {
                let newAppURL = try AutoUpdater.downloadAndExtractNewApp(downloadURL: res.downloadURL, assetName: res.assetName, checksumsURL: res.checksumsURL, currentVersion: StorageManager.appVersion)
                DispatchQueue.main.async {
                    self.appendLog("✅ 新版本下载并校验通过，准备覆盖旧版本并自动重启...")
                }

                let waitStart = Date()
                while self.isRunning && Date().timeIntervalSince(waitStart) < 60 {
                    Thread.sleep(forTimeInterval: 0.5)
                }

                var isMainVisible = false
                DispatchQueue.main.sync {
                    isMainVisible = self.mainWindow?.isVisible ?? false
                }
                let restartSilent = !manual && !isMainVisible

                if AutoUpdater.launchSelfReplaceAndRestart(newAppURL: newAppURL, restartSilent: restartSilent) {
                    DispatchQueue.main.async {
                        self.appendLog("正在退出旧版本以完成覆盖升级...")
                        NSApp.terminate(nil)
                    }
                } else {
                    DispatchQueue.main.async {
                        self.appendLog("❌ 无法写入当前应用目录完成自动覆盖，请将应用移至「应用程序」目录或手动前往 GitHub 下载。")
                    }
                }
            } catch {
                DispatchQueue.main.async {
                    self.appendLog("自动更新出错：\(error.localizedDescription)")
                    if manual {
                        self.sendNotification(title: "豆包每日自动签到助手", body: "自动更新失败：\(error.localizedDescription)")
                    }
                }
            }
        }
    }

    // MARK: - Actions
    @objc private func menuOpenMain() { showMainWindow() }
    @objc private func menuRunNow() { startRunAsync(forceManual: true, triggerReason: "菜单栏手动触发") }
    @objc private func menuCheckUpdate() { checkAndApplyUpdate(manual: true) }
    @objc private func menuCopyLog() { copyDiagnosticLog(notify: true) }
    @objc private func menuOpenLogs() { NSWorkspace.shared.open(StorageManager.logDir) }
    @objc private func menuQuit() { NSApp.terminate(nil) }

    @objc private func onOpenAxSettings() {
        Permissions.openAccessibilitySettings()
        appendLog("已打开「辅助功能」设置，请勾选本应用后点击「刷新状态」。")
    }

    @objc private func onOpenScrSettings() {
        Permissions.openScreenRecordingSettings()
        appendLog("已打开「屏幕录制」设置，请勾选本应用（勾选后建议重启一次本助手生效）。")
    }

    @objc private func onRefreshPermissions() {
        refreshPermissionLabels()
    }

    @objc private func onBrowseApp() {
        let panel = NSOpenPanel()
        panel.title = "选择豆包应用 (豆包.app)"
        panel.allowedContentTypes = [.applicationBundle]
        panel.directoryURL = URL(fileURLWithPath: "/Applications")
        if panel.runModal() == .OK, let url = panel.url {
            txtPath.stringValue = url.path
            saveUiToConfig()
        }
    }

    @objc private func onAutoFindApp() {
        let found = AppLocator.findDoubaoApp()
        if !found.isEmpty {
            txtPath.stringValue = found
            saveUiToConfig()
            appendLog("自动查找完成 -> \(found)")
        } else {
            appendLog("未在 /Applications 中找到豆包，请点击「选择...」手动指定。")
        }
    }

    @objc private func onConfigChanged() {
        saveUiToConfig()
    }

    @objc private func onRunNow() {
        startRunAsync(forceManual: true, triggerReason: "手动测试")
    }

    @objc private func onStop() {
        runner.setCancelled(true)
        appendLog("已请求停止当前签到任务...")
    }

    @objc private func onCheckUpdate() {
        checkAndApplyUpdate(manual: true)
    }

    @objc private func onCopyLog() {
        copyDiagnosticLog(notify: false)
    }

    @objc private func onResetState() {
        state = CheckInState()
        StorageManager.saveState(state)
        resetDailyAutoRetryState()
        refreshStatusLabel()
        appendLog("已重置今日签到记录，下次触发时会重新执行签到。")
    }
}
