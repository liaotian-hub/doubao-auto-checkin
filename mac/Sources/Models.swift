import Foundation

enum PostActionMode: Int, Codable {
    case hideApp = 0
    case minimizeWindow = 1
    case keepOpen = 2
}

struct AppConfig: Codable {
    var doubaoAppPath: String = ""
    var autoStart: Bool = true
    var startupDelaySeconds: Int = 25
    var postAction: Int = PostActionMode.hideApp.rawValue
    var onlyOncePerDay: Bool = true
    var enableBackgroundWatch: Bool = true
    var dailyCheckHour: Int = 9
    var dailyCheckMinute: Int = 0
    var waitSeconds: Int = 90
    var autoCheckUpdate: Bool = true

    enum CodingKeys: String, CodingKey {
        case doubaoAppPath
        case autoStart
        case startupDelaySeconds
        case postAction
        case onlyOncePerDay
        case enableBackgroundWatch
        case dailyCheckHour
        case dailyCheckMinute
        case waitSeconds
        case autoCheckUpdate
    }

    init() {}

    init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        doubaoAppPath = try c.decodeIfPresent(String.self, forKey: .doubaoAppPath) ?? ""
        autoStart = try c.decodeIfPresent(Bool.self, forKey: .autoStart) ?? true
        startupDelaySeconds = try c.decodeIfPresent(Int.self, forKey: .startupDelaySeconds) ?? 25
        postAction = try c.decodeIfPresent(Int.self, forKey: .postAction) ?? PostActionMode.hideApp.rawValue
        onlyOncePerDay = try c.decodeIfPresent(Bool.self, forKey: .onlyOncePerDay) ?? true
        enableBackgroundWatch = try c.decodeIfPresent(Bool.self, forKey: .enableBackgroundWatch) ?? true
        dailyCheckHour = try c.decodeIfPresent(Int.self, forKey: .dailyCheckHour) ?? 9
        dailyCheckMinute = try c.decodeIfPresent(Int.self, forKey: .dailyCheckMinute) ?? 0
        waitSeconds = try c.decodeIfPresent(Int.self, forKey: .waitSeconds) ?? 90
        autoCheckUpdate = try c.decodeIfPresent(Bool.self, forKey: .autoCheckUpdate) ?? true
    }
}

struct CheckInState: Codable {
    var lastDate: String = ""
    var lastMessage: String = "尚未签到"
}

enum CheckResultStatus {
    case success
    case alreadyDone
    case skipped
    case userDismissed
    case notFoundOrMaybeDone
    case failed
}

struct CheckResult {
    let status: CheckResultStatus
    let message: String

    var countsAsDoneToday: Bool {
        return status == .success || status == .alreadyDone
    }
}

final class StorageManager {
    static let appVersion = "1.5.0"

    static var dataDir: URL {
        let base = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first!
        let dir = base.appendingPathComponent("DoubaoAutoCheckIn", isDirectory: true)
        try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        return dir
    }

    static var logDir: URL {
        let dir = dataDir.appendingPathComponent("logs", isDirectory: true)
        try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        return dir
    }

    static var configURL: URL { dataDir.appendingPathComponent("config.json") }
    static var stateURL: URL { dataDir.appendingPathComponent("state.json") }

    static func todayString() -> String {
        let df = DateFormatter()
        df.dateFormat = "yyyy-MM-dd"
        df.locale = Locale(identifier: "en_US_POSIX")
        return df.string(from: Date())
    }

    static func timeString() -> String {
        let df = DateFormatter()
        df.dateFormat = "HH:mm:ss"
        df.locale = Locale(identifier: "en_US_POSIX")
        return df.string(from: Date())
    }

    static func loadConfig() -> AppConfig {
        if let data = try? Data(contentsOf: configURL),
           var cfg = try? JSONDecoder().decode(AppConfig.self, from: data) {
            if cfg.startupDelaySeconds < 5 { cfg.startupDelaySeconds = 25 }
            if cfg.waitSeconds < 60 { cfg.waitSeconds = 90 }
            if cfg.dailyCheckHour < 0 || cfg.dailyCheckHour > 23 { cfg.dailyCheckHour = 9 }
            if cfg.dailyCheckMinute < 0 || cfg.dailyCheckMinute > 59 { cfg.dailyCheckMinute = 0 }
            return cfg
        }
        return AppConfig()
    }

    static func saveConfig(_ config: AppConfig) {
        let enc = JSONEncoder()
        enc.outputFormatting = [.prettyPrinted, .sortedKeys]
        if let data = try? enc.encode(config) {
            try? data.write(to: configURL)
        }
    }

    static func loadState() -> CheckInState {
        if let data = try? Data(contentsOf: stateURL),
           let st = try? JSONDecoder().decode(CheckInState.self, from: data) {
            return st
        }
        return CheckInState()
    }

    static func saveState(_ state: CheckInState) {
        let enc = JSONEncoder()
        enc.outputFormatting = [.prettyPrinted]
        if let data = try? enc.encode(state) {
            try? data.write(to: stateURL)
        }
    }

    static func appendLog(_ message: String) {
        let line = "[\(timeString())] \(message)\n"
        let logFile = logDir.appendingPathComponent("\(todayString()).log")
        guard let data = line.data(using: .utf8) else { return }
        if FileManager.default.fileExists(atPath: logFile.path) {
            if let fh = try? FileHandle(forWritingTo: logFile) {
                fh.seekToEndOfFile()
                fh.write(data)
                try? fh.close()
            }
        } else {
            try? data.write(to: logFile)
        }
    }

    static func sanitizePath(_ text: String) -> String {
        let home = FileManager.default.homeDirectoryForCurrentUser.path
        if !home.isEmpty {
            return text.replacingOccurrences(of: home, with: "~")
        }
        return text
    }

    static func buildDiagnosticReport(config: AppConfig, state: CheckInState, uiLogText: String, permSummary: String) -> String {
        var lines: [String] = []
        lines.append("=== 豆包每日自动签到助手 诊断日志报告 ===")
        lines.append("软件版本：v\(appVersion) (macOS Universal)")
        lines.append("导出时间：\(todayString()) \(timeString())")
        lines.append("系统版本：macOS \(ProcessInfo.processInfo.operatingSystemVersionString)")
        lines.append("权限状态：\(permSummary)")
        let pathExists = !config.doubaoAppPath.isEmpty && FileManager.default.fileExists(atPath: config.doubaoAppPath)
        lines.append("豆包路径：\(config.doubaoAppPath.isEmpty ? "未配置" : "\(sanitizePath(config.doubaoAppPath)) (存在: \(pathExists))")")
        lines.append(String(format: "关键配置：开机自启=%@, 延迟=%ds, 不关机守护=%@(%02d:%02d), 仅签一次=%@, 最长等待=%ds, 自动更新=%@",
                            "\(config.autoStart)", config.startupDelaySeconds, "\(config.enableBackgroundWatch)",
                            config.dailyCheckHour, config.dailyCheckMinute, "\(config.onlyOncePerDay)",
                            config.waitSeconds, "\(config.autoCheckUpdate)"))
        lines.append("今日状态：lastDate=\(state.lastDate.isEmpty ? "(空)" : state.lastDate) | lastMessage=\(state.lastMessage)")
        lines.append("--- 最近运行日志（最多 80 行，路径已脱敏）---")

        let todayFile = logDir.appendingPathComponent("\(todayString()).log")
        if let content = try? String(contentsOf: todayFile, encoding: .utf8) {
            let logLines = content.components(separatedBy: .newlines).filter { !$0.isEmpty }
            for line in logLines.suffix(80) {
                lines.append(sanitizePath(line))
            }
        } else if !uiLogText.isEmpty {
            let logLines = uiLogText.components(separatedBy: .newlines).filter { !$0.isEmpty }
            for line in logLines.suffix(80) {
                lines.append(sanitizePath(line))
            }
        }
        lines.append("=== 诊断日志结束 ===")
        return lines.joined(separator: "\n")
    }
}
