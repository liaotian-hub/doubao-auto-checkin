import Foundation
import AppKit

let cliArgs = CommandLine.arguments
if cliArgs.contains("--test-version") {
    print("DoubaoAutoCheckIn macOS v\(StorageManager.appVersion)")
    exit(0)
}

let isAutoStart = cliArgs.contains("--autostart")
let isJustUpdated = cliArgs.contains("--updated")

// Single-instance check via Bundle ID
if let myBid = Bundle.main.bundleIdentifier {
    let running = NSRunningApplication.runningApplications(withBundleIdentifier: myBid)
    if running.count > 1 {
        if !isAutoStart {
            let alert = NSAlert()
            alert.messageText = "豆包每日自动签到助手已在运行"
            alert.informativeText = "请点击屏幕右上角顶部菜单栏中的对勾小图标打开主界面。"
            alert.runModal()
        }
        exit(0)
    }
}

let app = NSApplication.shared
app.setActivationPolicy(.accessory)
let delegate = AppDelegate(isAutoStartLaunch: isAutoStart, isJustUpdated: isJustUpdated)
app.delegate = delegate
app.run()
