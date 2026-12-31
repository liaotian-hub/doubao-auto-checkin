import Foundation
import AppKit
import UserNotifications
import UniformTypeIdentifiers

private final class RoundedCardView: NSView {
    var fillColor: NSColor = .controlBackgroundColor
    var borderColor: NSColor = NSColor.separatorColor.withAlphaComponent(0.45)
    var cornerRadius: CGFloat = 12

    override var wantsUpdateLayer: Bool { return true }

    override init(frame frameRect: NSRect) {
        super.init(frame: frameRect)
        wantsLayer = true
    }

    required init?(coder: NSCoder) {
        super.init(coder: coder)
        wantsLayer = true
    }

    override func updateLayer() {
        layer?.backgroundColor = fillColor.cgColor
        layer?.cornerRadius = cornerRadius
        layer?.borderWidth = 1
        layer?.borderColor = borderColor.cgColor
    }
}

final class AppDelegate: NSObject, NSApplicationDelegate, NSWindowDelegate {
    private var config = StorageManager.loadConfig()
    private var state = StorageManager.loadState()
    private let runner = CheckInRunner()
    private let isAutoStartLaunch: Bool
    private let isJustUpdated: Bool

    private var statusItem: NSStatusItem!
    private var mainWindow: NSWindow?
    private var settingsWindow: NSWindow?

    // Main UI Controls (minimalist Apple-style layout)
    private var lblHeroTitle: NSTextField!
    private var lblHeroSub: NSTextField!
    private var lblGuardPills: NSTextField!
    private var lblFooterPath: NSTextField!
    private var lblLogHeader: NSTextField!
    private var permBanner: RoundedCardView!
    private var lblPermSummary: NSTextField!
    private var btnRun: NSButton!
    private var btnSettings: NSButton!
    private var btnCheckUpdate: NSButton!
    private var btnReset: NSButton!
    private var btnCopyLog: NSButton!
    private var txtLog: NSTextView!

    // Settings Window Controls
    private var txtPath: NSTextField?
    private var swAutoStart: NSSwitch?
    private var swBgWatch: NSSwitch?
    private var swOncePerDay: NSSwitch?
    private var swAutoUpdate: NSSwitch?
    private var txtDelay: NSTextField?
    private var dtpDailyTime: NSDatePicker?
    private var popPostAction: NSPopUpButton?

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

        appendLog("豆包签到助手 v\(StorageManager.appVersion) (macOS) 已就绪")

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
        if sender == mainWindow {
            sender.orderOut(nil)
            sendNotification(title: "豆包每日自动签到助手", body: "已隐藏到顶部菜单栏继续守护，明天自动签到不受影响。")
            return false
        }
        return true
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
        menu.addItem(withTitle: "复制日志反馈", action: #selector(menuCopyLog), keyEquivalent: "c")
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
        let W: CGFloat = 560
        let H: CGFloat = 500
        let pad: CGFloat = 20
        let contentW = W - pad * 2

        let win = NSWindow(
            contentRect: NSRect(x: 0, y: 0, width: W, height: H),
            styleMask: [.titled, .closable, .miniaturizable],
            backing: .buffered,
            defer: false
        )
        win.title = "豆包每日自动签到助手"
        win.titlebarAppearsTransparent = true
        win.backgroundColor = NSColor.windowBackgroundColor
        win.center()
        win.delegate = self
        win.isReleasedWhenClosed = false

        let root = NSView(frame: NSRect(x: 0, y: 0, width: W, height: H))
        win.contentView = root

        var y = H - 16

        // 1. Hero Status Card
        let heroH: CGFloat = 126
        y -= heroH
        let heroCard = RoundedCardView(frame: NSRect(x: pad, y: y, width: contentW, height: heroH))
        heroCard.cornerRadius = 14

        lblHeroTitle = makeLabel("等待今日自动签到", size: 16, bold: true, frame: NSRect(x: 20, y: 78, width: contentW - 150, height: 24))
        lblHeroSub = makeLabel("准备就绪", size: 12, bold: false, frame: NSRect(x: 20, y: 54, width: contentW - 150, height: 18))
        lblHeroSub.textColor = .secondaryLabelColor
        lblHeroSub.lineBreakMode = .byTruncatingTail

        btnRun = NSButton(title: "▶ 立即签到", target: self, action: #selector(onRunOrStop))
        btnRun.bezelStyle = .rounded
        btnRun.keyEquivalent = "\r"
        btnRun.frame = NSRect(x: contentW - 122, y: 64, width: 102, height: 34)

        let div1 = NSBox(frame: NSRect(x: 20, y: 42, width: contentW - 40, height: 1))
        div1.boxType = .separator

        lblGuardPills = makeLabel("", size: 11.5, bold: false, frame: NSRect(x: 20, y: 14, width: contentW - 40, height: 18))
        lblGuardPills.textColor = .secondaryLabelColor

        heroCard.addSubview(lblHeroTitle)
        heroCard.addSubview(lblHeroSub)
        heroCard.addSubview(btnRun)
        heroCard.addSubview(div1)
        heroCard.addSubview(lblGuardPills)
        root.addSubview(heroCard)
        y -= 14

        // 2. Compact Permission Banner (highlights only when missing macOS permissions)
        let permH: CGFloat = 46
        y -= permH
        permBanner = RoundedCardView(frame: NSRect(x: pad, y: y, width: contentW, height: permH))
        permBanner.cornerRadius = 10

        lblPermSummary = makeLabel("", size: 11.5, bold: false, frame: NSRect(x: 14, y: 14, width: 250, height: 18))
        let btnAx = NSButton(title: "辅助功能", target: self, action: #selector(onOpenAxSettings))
        btnAx.bezelStyle = .rounded
        btnAx.controlSize = .small
        btnAx.frame = NSRect(x: contentW - 224, y: 11, width: 74, height: 24)

        let btnScr = NSButton(title: "屏幕录制", target: self, action: #selector(onOpenScrSettings))
        btnScr.bezelStyle = .rounded
        btnScr.controlSize = .small
        btnScr.frame = NSRect(x: contentW - 144, y: 11, width: 74, height: 24)

        let btnRef = NSButton(title: "刷新", target: self, action: #selector(onRefreshPermissions))
        btnRef.bezelStyle = .rounded
        btnRef.controlSize = .small
        btnRef.frame = NSRect(x: contentW - 64, y: 11, width: 52, height: 24)

        permBanner.addSubview(lblPermSummary)
        permBanner.addSubview(btnAx)
        permBanner.addSubview(btnScr)
        permBanner.addSubview(btnRef)
        root.addSubview(permBanner)
        y -= 14

        // 3. Clean Secondary Action Row
        let btnRowH: CGFloat = 30
        y -= btnRowH
        btnSettings = NSButton(title: "⚙ 高级设置", target: self, action: #selector(onOpenSettings))
        btnSettings.bezelStyle = .rounded
        btnSettings.frame = NSRect(x: pad, y: y, width: 102, height: btnRowH)

        btnCheckUpdate = NSButton(title: "检查更新", target: self, action: #selector(onCheckUpdate))
        btnCheckUpdate.bezelStyle = .rounded
        btnCheckUpdate.frame = NSRect(x: pad + 110, y: y, width: 88, height: btnRowH)

        btnReset = NSButton(title: "重置今日状态", target: self, action: #selector(onResetState))
        btnReset.bezelStyle = .rounded
        btnReset.frame = NSRect(x: pad + 206, y: y, width: 106, height: btnRowH)

        root.addSubview(btnSettings)
        root.addSubview(btnCheckUpdate)
        root.addSubview(btnReset)
        y -= 14

        // 4. Soft Log Card
        let footerH: CGFloat = 30
        let logCardH = y - footerH
        let logCard = RoundedCardView(frame: NSRect(x: pad, y: footerH, width: contentW, height: logCardH))
        logCard.cornerRadius = 14

        lblLogHeader = makeLabel("运行动态", size: 12.5, bold: true, frame: NSRect(x: 16, y: logCardH - 30, width: contentW - 220, height: 18))

        btnCopyLog = NSButton(title: "复制日志反馈", target: self, action: #selector(onCopyLog))
        btnCopyLog.bezelStyle = .rounded
        btnCopyLog.controlSize = .small
        btnCopyLog.frame = NSRect(x: contentW - 190, y: logCardH - 33, width: 100, height: 24)

        let btnOpenLogs = NSButton(title: "日志目录", target: self, action: #selector(menuOpenLogs))
        btnOpenLogs.bezelStyle = .rounded
        btnOpenLogs.controlSize = .small
        btnOpenLogs.frame = NSRect(x: contentW - 84, y: logCardH - 33, width: 72, height: 24)

        let div2 = NSBox(frame: NSRect(x: 16, y: logCardH - 40, width: contentW - 32, height: 1))
        div2.boxType = .separator

        let scrollView = NSScrollView(frame: NSRect(x: 14, y: 12, width: contentW - 28, height: logCardH - 58))
        scrollView.hasVerticalScroller = true
        scrollView.drawsBackground = false
        scrollView.borderType = .noBorder

        txtLog = NSTextView(frame: scrollView.bounds)
        txtLog.isEditable = false
        txtLog.drawsBackground = false
        txtLog.font = NSFont.systemFont(ofSize: 11.5)
        txtLog.textColor = .labelColor
        txtLog.autoresizingMask = [.width]
        scrollView.documentView = txtLog

        logCard.addSubview(lblLogHeader)
        logCard.addSubview(btnCopyLog)
        logCard.addSubview(btnOpenLogs)
        logCard.addSubview(div2)
        logCard.addSubview(scrollView)
        root.addSubview(logCard)

        // 5. Subtle Footer
        lblFooterPath = makeLabel("", size: 11, bold: false, frame: NSRect(x: pad + 2, y: 8, width: contentW - 4, height: 16))
        lblFooterPath.textColor = .tertiaryLabelColor
        lblFooterPath.lineBreakMode = .byTruncatingMiddle
        root.addSubview(lblFooterPath)

        mainWindow = win
        refreshUiSummary()
        refreshPermissionBanner()
    }

    private func openSettingsWindow() {
        if let existing = settingsWindow {
            syncSettingsWindowFromConfig()
            existing.makeKeyAndOrderFront(nil)
            return
        }

        let W: CGFloat = 480
        let H: CGFloat = 448
        let pad: CGFloat = 18
        let cardW = W - pad * 2

        let win = NSWindow(
            contentRect: NSRect(x: 0, y: 0, width: W, height: H),
            styleMask: [.titled, .closable],
            backing: .buffered,
            defer: false
        )
        win.title = "高级设置"
        win.center()
        win.isReleasedWhenClosed = false
        let root = NSView(frame: NSRect(x: 0, y: 0, width: W, height: H))
        win.contentView = root

        // Card 1: Doubao path
        let pathCard = RoundedCardView(frame: NSRect(x: pad, y: H - 102, width: cardW, height: 86))
        let lblP = makeLabel("豆包应用路径", size: 12.5, bold: true, frame: NSRect(x: 16, y: 54, width: 160, height: 18))
        let tfPath = NSTextField(frame: NSRect(x: 16, y: 18, width: cardW - 180, height: 24))
        let btnBrowse = NSButton(title: "浏览", target: self, action: #selector(onBrowseApp))
        btnBrowse.bezelStyle = .rounded
        btnBrowse.frame = NSRect(x: cardW - 156, y: 16, width: 64, height: 28)
        let btnFind = NSButton(title: "自动查找", target: self, action: #selector(onAutoFindApp))
        btnFind.bezelStyle = .rounded
        btnFind.frame = NSRect(x: cardW - 88, y: 16, width: 76, height: 28)
        pathCard.addSubview(lblP)
        pathCard.addSubview(tfPath)
        pathCard.addSubview(btnBrowse)
        pathCard.addSubview(btnFind)
        root.addSubview(pathCard)
        txtPath = tfPath

        // Card 2: Modern NSSwitch toggles
        let optCard = RoundedCardView(frame: NSRect(x: pad, y: 58, width: cardW, height: 278))
        var ry: CGFloat = 232
        swAutoStart = addSwitchRow(to: optCard, y: &ry, title: "开机自动签到", subtitle: "登录 Mac 时自动后台守护")
        swBgWatch = addSwitchRow(to: optCard, y: &ry, title: "不关机 / 合盖唤醒也自动签到", subtitle: "次日解锁、开盖或到定时自动检查")
        swOncePerDay = addSwitchRow(to: optCard, y: &ry, title: "每天仅自动签到一次", subtitle: "当天重启或解锁不再重复打扰")
        swAutoUpdate = addSwitchRow(to: optCard, y: &ry, title: "自动检查并更新版本", subtitle: "发现新版本自动下载并覆盖升级")

        let sep = NSBox(frame: NSRect(x: 16, y: 52, width: cardW - 32, height: 1))
        sep.boxType = .separator
        optCard.addSubview(sep)

        let lblD = makeLabel("延迟(秒):", size: 11.5, bold: false, frame: NSRect(x: 16, y: 17, width: 58, height: 18))
        let tfD = NSTextField(frame: NSRect(x: 74, y: 14, width: 42, height: 22))
        let lblT = makeLabel("定时:", size: 11.5, bold: false, frame: NSRect(x: 126, y: 17, width: 34, height: 18))
        let dtp = NSDatePicker(frame: NSRect(x: 162, y: 13, width: 78, height: 26))
        dtp.datePickerElements = .hourMinute
        dtp.datePickerStyle = .textFieldAndStepper
        let lblPost = makeLabel("签完后:", size: 11.5, bold: false, frame: NSRect(x: 250, y: 17, width: 46, height: 18))
        let pop = NSPopUpButton(frame: NSRect(x: 298, y: 13, width: 130, height: 26))
        pop.addItems(withTitles: ["自动隐藏豆包", "最小化窗口", "保持打开"])

        optCard.addSubview(lblD)
        optCard.addSubview(tfD)
        optCard.addSubview(lblT)
        optCard.addSubview(dtp)
        optCard.addSubview(lblPost)
        optCard.addSubview(pop)
        root.addSubview(optCard)

        txtDelay = tfD
        dtpDailyTime = dtp
        popPostAction = pop

        let btnCancel = NSButton(title: "取消", target: self, action: #selector(onCancelSettings))
        btnCancel.bezelStyle = .rounded
        btnCancel.frame = NSRect(x: W - pad - 172, y: 14, width: 78, height: 30)

        let btnSave = NSButton(title: "保存设置", target: self, action: #selector(onSaveSettings))
        btnSave.bezelStyle = .rounded
        btnSave.keyEquivalent = "\r"
        btnSave.frame = NSRect(x: W - pad - 88, y: 14, width: 88, height: 30)

        root.addSubview(btnCancel)
        root.addSubview(btnSave)

        settingsWindow = win
        syncSettingsWindowFromConfig()
        win.makeKeyAndOrderFront(nil)
    }

    private func addSwitchRow(to parent: NSView, y: inout CGFloat, title: String, subtitle: String) -> NSSwitch {
        let lblT = makeLabel(title, size: 12.5, bold: true, frame: NSRect(x: 16, y: y + 16, width: 320, height: 18))
        let lblS = makeLabel(subtitle, size: 11, bold: false, frame: NSRect(x: 16, y: y, width: 320, height: 15))
        lblS.textColor = .secondaryLabelColor
        let sw = NSSwitch(frame: NSRect(x: parent.bounds.width - 56, y: y + 8, width: 40, height: 22))
        parent.addSubview(lblT)
        parent.addSubview(lblS)
        parent.addSubview(sw)
        y -= 44
        return sw
    }

    private func syncSettingsWindowFromConfig() {
        txtPath?.stringValue = config.doubaoAppPath
        swAutoStart?.state = config.autoStart ? .on : .off
        swBgWatch?.state = config.enableBackgroundWatch ? .on : .off
        swOncePerDay?.state = config.onlyOncePerDay ? .on : .off
        swAutoUpdate?.state = config.autoCheckUpdate ? .on : .off
        txtDelay?.stringValue = "\(config.startupDelaySeconds)"
        var comps = Calendar.current.dateComponents([.year, .month, .day], from: Date())
        comps.hour = config.dailyCheckHour
        comps.minute = config.dailyCheckMinute
        dtpDailyTime?.dateValue = Calendar.current.date(from: comps) ?? Date()
        popPostAction?.selectItem(at: max(0, min(2, config.postAction)))
    }

    private func makeLabel(_ text: String, size: CGFloat, bold: Bool, frame: NSRect) -> NSTextField {
        let lbl = NSTextField(labelWithString: text)
        lbl.frame = frame
        lbl.font = bold ? NSFont.boldSystemFont(ofSize: size) : NSFont.systemFont(ofSize: size)
        return lbl
    }

    private func showMainWindow() {
        refreshUiSummary()
        refreshPermissionBanner()
        mainWindow?.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)
    }

    private func refreshUiSummary() {
        let today = StorageManager.todayString()
        let done = (state.lastDate == today)

        if isRunning {
            lblHeroTitle.stringValue = "⏳ 正在执行自动签到..."
            lblHeroTitle.textColor = .systemBlue
            lblHeroSub.stringValue = "请稍候，完成后将自动隐藏豆包到后台"
        } else if done {
            lblHeroTitle.stringValue = "✅ 今日已完成签到"
            lblHeroTitle.textColor = .labelColor
            lblHeroSub.stringValue = state.lastMessage.isEmpty ? "已确认领完今日免费额度" : state.lastMessage
        } else {
            lblHeroTitle.stringValue = "等待今日自动签到"
            lblHeroTitle.textColor = .labelColor
            let hint = (autoRetryDate == today && autoFailCountToday > 0 && !state.lastMessage.isEmpty)
                ? state.lastMessage
                : "将在开机、开盖解锁或到达定时时间后自动完成"
            lblHeroSub.stringValue = hint
        }

        let postNames = ["签完隐藏", "签完最小化", "保持打开"]
        let postDesc = (config.postAction >= 0 && config.postAction < postNames.count) ? postNames[config.postAction] : "签完隐藏"
        let guardDesc = config.enableBackgroundWatch
            ? String(format: "每日 %02d:%02d / 解锁守护", config.dailyCheckHour, config.dailyCheckMinute)
            : "跨天守护已关"
        lblGuardPills.stringValue = "● \(config.autoStart ? "开机自启" : "未开机自启")   ·   ● \(guardDesc)   ·   ● \(postDesc)   ·   ● \(config.autoCheckUpdate ? "自动更新" : "手动更新")"

        let hasApp = !config.doubaoAppPath.isEmpty && FileManager.default.fileExists(atPath: config.doubaoAppPath)
        lblFooterPath.stringValue = "v\(StorageManager.appVersion)  ·  豆包：\(hasApp ? config.doubaoAppPath : "未自动识别（请点「⚙ 高级设置」指定）")"
    }

    private func refreshPermissionBanner() {
        let axOk = Permissions.isAccessibilityTrusted(prompt: false)
        let scrOk = Permissions.isScreenRecordingGranted()
        if axOk && scrOk {
            lblPermSummary.stringValue = "✅ 系统权限已就绪（辅助功能 & 屏幕录制）"
            lblPermSummary.textColor = .systemGreen
        } else {
            var missing: [String] = []
            if !axOk { missing.append("辅助功能") }
            if !scrOk { missing.append("屏幕录制") }
            lblPermSummary.stringValue = "⚠️ 请开启权限：\(missing.joined(separator: "、"))"
            lblPermSummary.textColor = .systemOrange
        }
    }

    private func appendLog(_ msg: String) {
        guard let txtLog = txtLog else { return }
        let ts = NSAttributedString(
            string: "\(StorageManager.timeString())  ",
            attributes: [.font: NSFont.systemFont(ofSize: 11.2), .foregroundColor: NSColor.tertiaryLabelColor]
        )
        var color = NSColor.labelColor
        if msg.contains("✅") || msg.contains("🎉") { color = .systemGreen }
        else if msg.contains("❌") { color = .systemRed }
        else if msg.contains("⚠️") || msg.contains("💡") { color = .systemOrange }
        else if msg.contains("⚡") || msg.contains("🎯") || msg.contains("🚀") { color = .systemBlue }

        let body = NSAttributedString(
            string: "\(msg)\n",
            attributes: [.font: NSFont.systemFont(ofSize: 11.5), .foregroundColor: color]
        )
        txtLog.textStorage?.append(ts)
        txtLog.textStorage?.append(body)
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

    @objc private func onSystemWake() { handleWakeOrUnlock(reason: "检测到 Mac 从休眠/合盖唤醒") }
    @objc private func onScreenWake() { handleWakeOrUnlock(reason: "检测到屏幕唤醒") }
    @objc private func onScreenUnlocked() { handleWakeOrUnlock(reason: "检测到解锁屏幕") }

    private func handleWakeOrUnlock(reason: String) {
        guard config.enableBackgroundWatch else { return }

        let today = StorageManager.todayString()
        if lastObservedDate != today {
            lastObservedDate = today
            resetDailyAutoRetryState()
            DispatchQueue.main.async { self.refreshUiSummary() }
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
            refreshUiSummary()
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
        if autoRetryDate != today { resetDailyAutoRetryState() }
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

            DispatchQueue.main.async { self.appendLog("开机自启：等待桌面解锁与网络就绪...") }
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

        refreshPermissionBanner()
        runner.setCancelled(false)
        isRunning = true
        btnRun.title = "■ 停止签到"
        btnSettings.isEnabled = false
        btnReset.isEnabled = false
        refreshUiSummary()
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
                    self.appendLog("已尊重你的操作，今天不再自动弹出豆包。")
                } else if !forceManual && !res.countsAsDoneToday && res.status != .skipped {
                    let today = StorageManager.todayString()
                    if self.autoRetryDate != today { self.resetDailyAutoRetryState() }
                    let idx = min(self.autoFailCountToday, self.autoRetryCooldownMinutes.count - 1)
                    let cooldownMin = self.autoRetryCooldownMinutes[idx]
                    self.autoFailCountToday += 1
                    self.nextAutoRetryAfter = Date().addingTimeInterval(TimeInterval(cooldownMin * 60))
                    if self.autoFailCountToday >= self.maxAutoAttemptsPerDay {
                        self.appendLog("今日自动尝试已达上限 (\(self.maxAutoAttemptsPerDay) 次)，今日不再自动打扰。")
                    } else {
                        self.appendLog("本次未完成签到，将在 \(cooldownMin) 分钟后自动重试（第 \(self.autoFailCountToday)/\(self.maxAutoAttemptsPerDay) 次）。")
                    }
                } else if res.countsAsDoneToday {
                    self.resetDailyAutoRetryState()
                }

                self.isRunning = false
                self.btnRun.title = "▶ 立即签到"
                self.btnSettings.isEnabled = true
                self.btnReset.isEnabled = true
                self.refreshUiSummary()
                self.showSummaryNotification(res)
            }
        }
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
        appendLog("结果：\(summary)")
        if hasIssue {
            lblLogHeader?.stringValue = "⚠️ 检测到异常 · 可点右侧复制日志反馈"
            lblLogHeader?.textColor = .systemOrange
            appendLog("💡 如遇问题，请点击上方「复制日志反馈」直接粘贴发给开发者排查。")
        } else {
            lblLogHeader?.stringValue = "运行动态"
            lblLogHeader?.textColor = .labelColor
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

        appendLog("✅ 已复制脱敏诊断日志到剪贴板，直接粘贴发送即可排查问题！")
        btnCopyLog?.title = "✓ 已复制"
        DispatchQueue.main.asyncAfter(deadline: .now() + 2.5) { [weak self] in
            self?.btnCopyLog?.title = "复制日志反馈"
        }
        if notify {
            sendNotification(title: "豆包每日自动签到助手", body: "已复制诊断日志到剪贴板，直接粘贴发送即可排查问题。")
        }
    }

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
                    self.appendLog("正在检查最新版本（当前 v\(StorageManager.appVersion)）...")
                }
            }

            let res = AutoUpdater.checkForUpdate(currentVersion: StorageManager.appVersion)
            if !res.success {
                if manual {
                    DispatchQueue.main.async {
                        self.appendLog("⚠️ 检查更新失败：\(res.errorMessage)")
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
                        self.appendLog("✅ 当前已是最新版本 v\(StorageManager.appVersion)。")
                        self.sendNotification(title: "豆包每日自动签到助手", body: "当前已是最新版本 v\(StorageManager.appVersion)。")
                    }
                } else {
                    StorageManager.appendLog("后台检查更新：当前已是最新版本 v\(StorageManager.appVersion)")
                }
                return
            }

            DispatchQueue.main.async {
                self.appendLog("🚀 发现新版本 v\(res.latestVersion)（当前 v\(StorageManager.appVersion)），正在自动下载并覆盖升级...")
                self.sendNotification(title: "豆包每日自动签到助手", body: "发现新版本 v\(res.latestVersion)，正在下载并自动升级...")
                if manual { self.btnCheckUpdate.title = "下载中..." }
            }

            do {
                let newAppURL = try AutoUpdater.downloadAndExtractNewApp(
                    downloadURL: res.downloadURL,
                    assetName: res.assetName,
                    checksumsURL: res.checksumsURL,
                    currentVersion: StorageManager.appVersion
                )
                DispatchQueue.main.async {
                    self.appendLog("✅ 新版本校验通过，正在覆盖升级并自动重启...")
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
                        NSApp.terminate(nil)
                    }
                } else {
                    DispatchQueue.main.async {
                        self.appendLog("❌ 无法写入当前应用目录完成自动覆盖，请移至「应用程序」目录或手动下载。")
                    }
                }
            } catch {
                DispatchQueue.main.async {
                    self.appendLog("❌ 自动更新出错：\(error.localizedDescription)")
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
        appendLog("已打开「辅助功能」设置，请勾选本应用后点击「刷新」。")
    }

    @objc private func onOpenScrSettings() {
        Permissions.openScreenRecordingSettings()
        appendLog("已打开「屏幕录制」设置，请勾选本应用后重启一次本助手生效。")
    }

    @objc private func onRefreshPermissions() {
        refreshPermissionBanner()
    }

    @objc private func onOpenSettings() {
        openSettingsWindow()
    }

    @objc private func onCancelSettings() {
        settingsWindow?.orderOut(nil)
    }

    @objc private func onSaveSettings() {
        if let p = txtPath?.stringValue.trimmingCharacters(in: .whitespacesAndNewlines) {
            config.doubaoAppPath = p
        }
        config.autoStart = (swAutoStart?.state == .on)
        config.enableBackgroundWatch = (swBgWatch?.state == .on)
        config.onlyOncePerDay = (swOncePerDay?.state == .on)
        config.autoCheckUpdate = (swAutoUpdate?.state == .on)
        if let ds = txtDelay?.stringValue, let d = Int(ds), d >= 5, d <= 180 {
            config.startupDelaySeconds = d
        }
        if let dt = dtpDailyTime?.dateValue {
            let hm = Calendar.current.dateComponents([.hour, .minute], from: dt)
            config.dailyCheckHour = hm.hour ?? 9
            config.dailyCheckMinute = hm.minute ?? 0
        }
        if let idx = popPostAction?.indexOfSelectedItem, idx >= 0 {
            config.postAction = idx
        }
        StorageManager.saveConfig(config)
        AppLocator.setAutoStart(enabled: config.autoStart)
        refreshUiSummary()
        settingsWindow?.orderOut(nil)
        appendLog("已保存最新设置。")
    }

    @objc private func onBrowseApp() {
        let panel = NSOpenPanel()
        panel.title = "选择豆包应用 (豆包.app)"
        panel.allowedContentTypes = [.applicationBundle]
        panel.directoryURL = URL(fileURLWithPath: "/Applications")
        if panel.runModal() == .OK, let url = panel.url {
            txtPath?.stringValue = url.path
        }
    }

    @objc private func onAutoFindApp() {
        let found = AppLocator.findDoubaoApp()
        if !found.isEmpty {
            txtPath?.stringValue = found
            appendLog("自动查找完成 -> \(found)")
        } else {
            appendLog("未在 /Applications 中找到豆包，请点击「浏览」手动指定。")
        }
    }

    @objc private func onRunOrStop() {
        if isRunning {
            runner.setCancelled(true)
            appendLog("已请求停止当前签到任务...")
        } else {
            startRunAsync(forceManual: true, triggerReason: "手动测试")
        }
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
        refreshUiSummary()
        appendLog("已重置今日签到状态，下次触发时会重新签到。")
    }
}
