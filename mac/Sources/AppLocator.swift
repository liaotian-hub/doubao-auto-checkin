import Foundation
import AppKit

enum AppLocator {
    private static let launchAgentLabel = "com.liaotian.doubao-auto-checkin"

    private static var launchAgentURL: URL {
        let home = FileManager.default.homeDirectoryForCurrentUser
        return home
            .appendingPathComponent("Library/LaunchAgents", isDirectory: true)
            .appendingPathComponent("\(launchAgentLabel).plist")
    }

    static func findDoubaoApp() -> String {
        let fm = FileManager.default
        let knownBundleIds = [
            "com.bytedance.doubao",
            "com.bytedance.doubao.desktop",
            "com.bot.pc.doubao",
            "com.doubao.desktop"
        ]
        for bid in knownBundleIds {
            if let url = NSWorkspace.shared.urlForApplication(withBundleIdentifier: bid) {
                return url.path
            }
        }

        let searchDirs = [
            "/Applications",
            fm.homeDirectoryForCurrentUser.appendingPathComponent("Applications").path
        ]

        let exactNames = ["豆包.app", "Doubao.app"]
        for dir in searchDirs {
            for name in exactNames {
                let path = (dir as NSString).appendingPathComponent(name)
                if fm.fileExists(atPath: path) {
                    return path
                }
            }
        }

        // Fuzzy scan .app bundles in /Applications and ~/Applications
        for dir in searchDirs {
            guard let items = try? fm.contentsOfDirectory(atPath: dir) else { continue }
            for item in items where item.hasSuffix(".app") {
                let lower = item.lowercased()
                if item.contains("豆包") || lower.contains("doubao") {
                    if lower.contains("checkin") || item.contains("签到") { continue }
                    return (dir as NSString).appendingPathComponent(item)
                }
            }
        }

        return ""
    }

    static func setAutoStart(enabled: Bool) {
        let fm = FileManager.default
        let plistURL = launchAgentURL

        if !enabled {
            try? fm.removeItem(at: plistURL)
            return
        }

        let dir = plistURL.deletingLastPathComponent()
        try? fm.createDirectory(at: dir, withIntermediateDirectories: true)

        guard let execPath = Bundle.main.executablePath else { return }
        let plist: [String: Any] = [
            "Label": launchAgentLabel,
            "ProgramArguments": [execPath, "--autostart"],
            "RunAtLoad": true,
            "KeepAlive": false,
            "ProcessType": "Interactive"
        ]

        if let data = try? PropertyListSerialization.data(fromPropertyList: plist, format: .xml, options: 0) {
            try? data.write(to: plistURL)
        }
    }
}
