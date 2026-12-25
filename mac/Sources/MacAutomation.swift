import Foundation
import AppKit
import ApplicationServices
import CoreGraphics
import Network

final class NetworkMonitor {
    static let shared = NetworkMonitor()
    private let monitor = NWPathMonitor()
    private let queue = DispatchQueue(label: "com.liaotian.doubao.net")
    private(set) var isConnected: Bool = true

    private init() {
        monitor.pathUpdateHandler = { [weak self] path in
            self?.isConnected = (path.status == .satisfied)
        }
        monitor.start(queue: queue)
    }
}

struct TargetWindowInfo {
    let windowID: CGWindowID
    let ownerPID: pid_t
    let bounds: CGRect // Global screen points, top-left origin
}

enum MacAutomation {
    static func isScreenLocked() -> Bool {
        guard let dict = CGSessionCopyCurrentDictionary() as? [String: Any] else {
            return false
        }
        if let locked = dict["CGSSessionScreenIsLocked"] as? Bool {
            return locked
        }
        if let lockedNum = dict["CGSSessionScreenIsLocked"] as? Int {
            return lockedNum != 0
        }
        return false
    }

    static func findRunningDoubao(appPath: String) -> NSRunningApplication? {
        let targetBundleId = Bundle(path: appPath)?.bundleIdentifier
        for app in NSWorkspace.shared.runningApplications {
            if let bid = targetBundleId, app.bundleIdentifier == bid {
                return app
            }
            if let name = app.localizedName {
                let lower = name.lowercased()
                if (name.contains("豆包") || lower.contains("doubao"))
                    && !name.contains("签到")
                    && !lower.contains("checkin") {
                    return app
                }
            }
            if let url = app.bundleURL, !appPath.isEmpty, url.path == appPath {
                return app
            }
        }
        return nil
    }

    static func launchOrActivateDoubao(appPath: String) -> Bool {
        let url = URL(fileURLWithPath: appPath)
        guard FileManager.default.fileExists(atPath: appPath) else { return false }

        if let running = findRunningDoubao(appPath: appPath) {
            running.unhide()
            running.activate(options: [.activateIgnoringOtherApps])
            // Also open URL via NSWorkspace to restore minimized/closed main window
            let cfg = NSWorkspace.OpenConfiguration()
            cfg.activates = true
            NSWorkspace.shared.openApplication(at: url, configuration: cfg, completionHandler: nil)
            return true
        }

        let sem = DispatchSemaphore(value: 0)
        var ok = false
        let cfg = NSWorkspace.OpenConfiguration()
        cfg.activates = true
        NSWorkspace.shared.openApplication(at: url, configuration: cfg) { app, err in
            ok = (app != nil && err == nil)
            sem.signal()
        }
        _ = sem.wait(timeout: .now() + 8)
        return ok
    }

    static func findMainWindow(for pid: pid_t) -> TargetWindowInfo? {
        let options: CGWindowListOption = [.optionOnScreenOnly, .excludeDesktopElements]
        guard let list = CGWindowListCopyWindowInfo(options, kCGNullWindowID) as? [[String: Any]] else {
            return nil
        }

        var best: TargetWindowInfo?
        var bestArea: CGFloat = 0

        for item in list {
            guard let ownerPID = item[kCGWindowOwnerPID as String] as? pid_t,
                  ownerPID == pid else { continue }
            let layer = (item[kCGWindowLayer as String] as? Int) ?? 0
            if layer != 0 { continue }

            guard let boundsDict = item[kCGWindowBounds as String] as? [String: Any],
                  let rect = CGRect(dictionaryRepresentation: boundsDict as CFDictionary) else { continue }

            if rect.width < 320 || rect.height < 260 { continue }
            let area = rect.width * rect.height
            if area > bestArea, let wid = item[kCGWindowNumber as String] as? CGWindowID {
                bestArea = area
                best = TargetWindowInfo(windowID: wid, ownerPID: pid, bounds: rect)
            }
        }
        return best
    }

    static func bringToFront(app: NSRunningApplication) {
        app.unhide()
        app.activate(options: [.activateIgnoringOtherApps])
        // Also raise main AX window if accessible
        let axApp = AXUIElementCreateApplication(app.processIdentifier)
        var winVal: CFTypeRef?
        if AXUIElementCopyAttributeValue(axApp, kAXMainWindowAttribute as CFString, &winVal) == .success,
           let winObj = winVal {
            let axWin = winObj as! AXUIElement
            AXUIElementSetAttributeValue(axWin, kAXMinimizedAttribute as CFString, kCFBooleanFalse)
            AXUIElementPerformAction(axWin, kAXRaiseAction as CFString)
        }
    }

    static func applyPostAction(app: NSRunningApplication, mode: PostActionMode) {
        switch mode {
        case .hideApp:
            app.hide()
        case .minimizeWindow:
            let axApp = AXUIElementCreateApplication(app.processIdentifier)
            var windowsVal: CFTypeRef?
            if AXUIElementCopyAttributeValue(axApp, kAXWindowsAttribute as CFString, &windowsVal) == .success,
               let windows = windowsVal as? [AXUIElement] {
                for w in windows {
                    AXUIElementSetAttributeValue(w, kAXMinimizedAttribute as CFString, kCFBooleanTrue)
                }
            } else {
                app.hide()
            }
        case .keepOpen:
            break
        }
    }

    static func captureRegion(_ rect: CGRect) -> CGImage? {
        guard rect.width > 10, rect.height > 10 else { return nil }
        return CGWindowListCreateImage(rect, .optionOnScreenOnly, kCGNullWindowID, [.bestResolution])
    }

    static func waitForMouseIdle(maxWaitSeconds: Double = 3.5) {
        let start = Date()
        var prev = CGEvent(source: nil)?.location ?? .zero
        var stableMs = 0
        while Date().timeIntervalSince(start) < maxWaitSeconds {
            Thread.sleep(forTimeInterval: 0.2)
            let cur = CGEvent(source: nil)?.location ?? prev
            let dist = abs(cur.x - prev.x) + abs(cur.y - prev.y)
            if dist <= 6 {
                stableMs += 200
                if stableMs >= 600 { return }
            } else {
                stableMs = 0
            }
            prev = cur
        }
    }

    static func clickAt(_ point: CGPoint, restoreCursor: Bool = true) {
        let original = CGEvent(source: nil)?.location

        guard let src = CGEventSource(stateID: .hidSystemState) else { return }

        if let move = CGEvent(mouseEventSource: src, mouseType: .mouseMoved, mouseCursorPosition: point, mouseButton: .left) {
            move.post(tap: .cghidEventTap)
        }
        Thread.sleep(forTimeInterval: 0.14)

        if let down = CGEvent(mouseEventSource: src, mouseType: .leftMouseDown, mouseCursorPosition: point, mouseButton: .left),
           let up = CGEvent(mouseEventSource: src, mouseType: .leftMouseUp, mouseCursorPosition: point, mouseButton: .left) {
            down.post(tap: .cghidEventTap)
            Thread.sleep(forTimeInterval: 0.06)
            up.post(tap: .cghidEventTap)
        }
        Thread.sleep(forTimeInterval: 0.12)

        if restoreCursor, let orig = original,
           let restore = CGEvent(mouseEventSource: src, mouseType: .mouseMoved, mouseCursorPosition: orig, mouseButton: .left) {
            restore.post(tap: .cghidEventTap)
        }
    }
}
