import Foundation
import AppKit

private struct GitHubReleasePayload: Decodable {
    let tag_name: String
    let html_url: String?
    let assets: [GitHubAssetPayload]?
}

private struct GitHubAssetPayload: Decodable {
    let name: String
    let browser_download_url: String
    let size: Int64?
}

struct UpdateCheckResult {
    let success: Bool
    let hasUpdate: Bool
    let latestVersion: String
    let downloadURL: String
    let assetName: String
    let releaseURL: String
    let errorMessage: String
}

enum AutoUpdater {
    private static let repoSlug = "liaotian-hub/doubao-auto-checkin"
    private static let latestApiURL = "https://api.github.com/repos/\(repoSlug)/releases/latest"
    private static let latestWebURL = "https://github.com/\(repoSlug)/releases/latest"

    static var updateDir: URL {
        let dir = StorageManager.dataDir.appendingPathComponent("update", isDirectory: true)
        try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        return dir
    }

    static func compareVersions(_ v1: String, _ v2: String) -> Int {
        let p1 = parseVersion(v1)
        let p2 = parseVersion(v2)
        let count = max(p1.count, p2.count)
        for i in 0..<count {
            let a = i < p1.count ? p1[i] : 0
            let b = i < p2.count ? p2[i] : 0
            if a != b { return a < b ? -1 : 1 }
        }
        return 0
    }

    private static func parseVersion(_ raw: String) -> [Int] {
        var s = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        if s.hasPrefix("v") || s.hasPrefix("V") {
            s = String(s.dropFirst())
        }
        if let dash = s.firstIndex(of: "-") {
            s = String(s[..<dash])
        }
        return s.split(separator: ".").map { Int($0) ?? 0 }
    }

    static func checkForUpdate(currentVersion: String) -> UpdateCheckResult {
        let apiRes = checkViaGitHubApi(currentVersion: currentVersion)
        if apiRes.success { return apiRes }

        let webRes = checkViaReleaseRedirect(currentVersion: currentVersion)
        if webRes.success { return webRes }

        return UpdateCheckResult(
            success: false,
            hasUpdate: false,
            latestVersion: "",
            downloadURL: "",
            assetName: "",
            releaseURL: "",
            errorMessage: "\(apiRes.errorMessage) | 备用通道: \(webRes.errorMessage)"
        )
    }

    private static func checkViaGitHubApi(currentVersion: String) -> UpdateCheckResult {
        guard let url = URL(string: latestApiURL) else {
            return UpdateCheckResult(success: false, hasUpdate: false, latestVersion: "", downloadURL: "", assetName: "", releaseURL: "", errorMessage: "无效的更新地址")
        }

        var req = URLRequest(url: url, cachePolicy: .reloadIgnoringLocalCacheData, timeoutInterval: 12)
        req.httpMethod = "GET"
        req.setValue("DoubaoAutoCheckIn/\(currentVersion)", forHTTPHeaderField: "User-Agent")
        req.setValue("application/vnd.github+json", forHTTPHeaderField: "Accept")

        let sem = DispatchSemaphore(value: 0)
        var outResult = UpdateCheckResult(success: false, hasUpdate: false, latestVersion: "", downloadURL: "", assetName: "", releaseURL: "", errorMessage: "检查更新超时")

        let task = URLSession.shared.dataTask(with: req) { data, response, error in
            defer { sem.signal() }
            if let error = error {
                outResult = UpdateCheckResult(success: false, hasUpdate: false, latestVersion: "", downloadURL: "", assetName: "", releaseURL: "", errorMessage: error.localizedDescription)
                return
            }
            guard let http = response as? HTTPURLResponse, (200...299).contains(http.statusCode),
                  let data = data,
                  let dto = try? JSONDecoder().decode(GitHubReleasePayload.self, from: data) else {
                let code = (response as? HTTPURLResponse)?.statusCode ?? 0
                outResult = UpdateCheckResult(success: false, hasUpdate: false, latestVersion: "", downloadURL: "", assetName: "", releaseURL: "", errorMessage: "API HTTP \(code)")
                return
            }

            let latest = dto.tag_name.trimmingCharacters(in: .whitespacesAndNewlines)
                .replacingOccurrences(of: "^[vV]", with: "", options: .regularExpression)
            let hasUpdate = compareVersions(latest, currentVersion) > 0

            var dlURL = ""
            var dlName = ""
            if let assets = dto.assets {
                if let macAsset = assets.first(where: { $0.name.lowercased().hasSuffix("-macos-universal.zip") })
                    ?? assets.first(where: { $0.name.lowercased().contains("macos") && $0.name.lowercased().hasSuffix(".zip") }) {
                    dlURL = macAsset.browser_download_url
                    dlName = macAsset.name
                }
            }

            outResult = UpdateCheckResult(
                success: true,
                hasUpdate: hasUpdate,
                latestVersion: latest,
                downloadURL: dlURL,
                assetName: dlName,
                releaseURL: dto.html_url ?? "",
                errorMessage: ""
            )
        }
        task.resume()
        _ = sem.wait(timeout: .now() + 15)
        return outResult
    }

    private static func checkViaReleaseRedirect(currentVersion: String) -> UpdateCheckResult {
        guard let url = URL(string: latestWebURL) else {
            return UpdateCheckResult(success: false, hasUpdate: false, latestVersion: "", downloadURL: "", assetName: "", releaseURL: "", errorMessage: "无效地址")
        }

        var req = URLRequest(url: url, cachePolicy: .reloadIgnoringLocalCacheData, timeoutInterval: 12)
        req.httpMethod = "HEAD"
        req.setValue("Mozilla/5.0 DoubaoAutoCheckIn/\(currentVersion)", forHTTPHeaderField: "User-Agent")

        let sem = DispatchSemaphore(value: 0)
        var outResult = UpdateCheckResult(success: false, hasUpdate: false, latestVersion: "", downloadURL: "", assetName: "", releaseURL: "", errorMessage: "备用通道超时")

        let task = URLSession.shared.dataTask(with: req) { _, response, error in
            defer { sem.signal() }
            if let error = error {
                outResult = UpdateCheckResult(success: false, hasUpdate: false, latestVersion: "", downloadURL: "", assetName: "", releaseURL: "", errorMessage: error.localizedDescription)
                return
            }
            guard let finalURL = response?.url?.absoluteString,
                  let range = finalURL.range(of: "/releases/tag/") else {
                outResult = UpdateCheckResult(success: false, hasUpdate: false, latestVersion: "", downloadURL: "", assetName: "", releaseURL: "", errorMessage: "未解析到最新版本标签")
                return
            }

            var tag = String(finalURL[range.upperBound...]).trimmingCharacters(in: CharacterSet(charactersIn: "/ "))
            if let q = tag.firstIndex(of: "?") { tag = String(tag[..<q]) }
            let latest = tag.replacingOccurrences(of: "^[vV]", with: "", options: .regularExpression)
            let assetName = "DoubaoAutoCheckIn-v\(latest)-macos-universal.zip"
            let dlURL = "https://github.com/\(repoSlug)/releases/download/\(tag)/\(assetName)"

            outResult = UpdateCheckResult(
                success: true,
                hasUpdate: compareVersions(latest, currentVersion) > 0,
                latestVersion: latest,
                downloadURL: dlURL,
                assetName: assetName,
                releaseURL: finalURL,
                errorMessage: ""
            )
        }
        task.resume()
        _ = sem.wait(timeout: .now() + 15)
        return outResult
    }

    static func downloadAndExtractNewApp(downloadURL: String, currentVersion: String) throws -> URL {
        guard let url = URL(string: downloadURL), !downloadURL.isEmpty else {
            throw NSError(domain: "AutoUpdater", code: 1, userInfo: [NSLocalizedDescriptionKey: "该版本未提供 macOS 安装包"])
        }

        let fm = FileManager.default
        let zipURL = updateDir.appendingPathComponent("update_macos.zip")
        let extractDir = updateDir.appendingPathComponent("extracted", isDirectory: true)
        try? fm.removeItem(at: zipURL)
        try? fm.removeItem(at: extractDir)
        try fm.createDirectory(at: extractDir, withIntermediateDirectories: true)

        var req = URLRequest(url: url, cachePolicy: .reloadIgnoringLocalCacheData, timeoutInterval: 90)
        req.setValue("DoubaoAutoCheckIn/\(currentVersion)", forHTTPHeaderField: "User-Agent")

        let sem = DispatchSemaphore(value: 0)
        var downloadErr: Error?

        let task = URLSession.shared.downloadTask(with: req) { tempURL, response, error in
            defer { sem.signal() }
            if let error = error {
                downloadErr = error
                return
            }
            guard let tempURL = tempURL,
                  let http = response as? HTTPURLResponse,
                  (200...299).contains(http.statusCode) else {
                downloadErr = NSError(domain: "AutoUpdater", code: 2, userInfo: [NSLocalizedDescriptionKey: "下载新版本失败"])
                return
            }
            do {
                try fm.copyItem(at: tempURL, to: zipURL)
            } catch {
                downloadErr = error
            }
        }
        task.resume()
        _ = sem.wait(timeout: .now() + 95)

        if let err = downloadErr { throw err }

        // Integrity check: > 50 KB & valid ZIP header ("PK")
        let attrs = try fm.attributesOfItem(atPath: zipURL.path)
        let size = (attrs[.size] as? NSNumber)?.int64Value ?? 0
        guard size > 50 * 1024 else {
            throw NSError(domain: "AutoUpdater", code: 3, userInfo: [NSLocalizedDescriptionKey: "下载的安装包大小异常，已取消更新"])
        }

        let fh = try FileHandle(forReadingFrom: zipURL)
        defer { try? fh.close() }
        let headData = fh.readData(ofLength: 2)
        guard headData.count == 2, headData[0] == 0x50, headData[1] == 0x4B else {
            throw NSError(domain: "AutoUpdater", code: 4, userInfo: [NSLocalizedDescriptionKey: "下载文件不是有效的 ZIP 压缩包"])
        }

        // Extract using ditto (preserves macOS bundle metadata & symlinks)
        let proc = Process()
        proc.executableURL = URL(fileURLWithPath: "/usr/bin/ditto")
        proc.arguments = ["-x", "-k", zipURL.path, extractDir.path]
        try proc.run()
        proc.waitUntilExit()
        guard proc.terminationStatus == 0 else {
            throw NSError(domain: "AutoUpdater", code: 5, userInfo: [NSLocalizedDescriptionKey: "解压新版本安装包失败"])
        }

        // Find .app bundle inside extracted folder
        let items = try fm.contentsOfDirectory(at: extractDir, includingPropertiesForKeys: nil)
        guard let appBundle = items.first(where: { $0.pathExtension == "app" }) else {
            throw NSError(domain: "AutoUpdater", code: 6, userInfo: [NSLocalizedDescriptionKey: "压缩包内未找到 .app 程序"])
        }

        let execPath = appBundle.appendingPathComponent("Contents/MacOS/DoubaoAutoCheckIn").path
        guard fm.fileExists(atPath: execPath) else {
            throw NSError(domain: "AutoUpdater", code: 7, userInfo: [NSLocalizedDescriptionKey: "新版本应用包不完整"])
        }

        return appBundle
    }

    static func launchSelfReplaceAndRestart(newAppURL: URL, restartSilent: Bool) -> Bool {
        let targetAppPath = Bundle.main.bundlePath
        guard targetAppPath.hasSuffix(".app") else { return false }

        let parentDir = (targetAppPath as NSString).deletingLastPathComponent
        guard FileManager.default.isWritableFile(atPath: parentDir) else { return false }

        let oldPid = ProcessInfo.processInfo.processIdentifier
        let scriptURL = updateDir.appendingPathComponent("apply_update.sh")
        let restartArg = restartSilent ? "--autostart" : "--updated"

        let script = """
        #!/bin/bash
        OLD_PID="\(oldPid)"
        NEW_APP="\(newAppURL.path)"
        TARGET_APP="\(targetAppPath)"
        BAK_APP="${TARGET_APP}.bak"
        RESTART_ARG="\(restartArg)"

        for i in $(seq 1 30); do
          if ! kill -0 "$OLD_PID" 2>/dev/null; then
            break
          fi
          sleep 0.5
        done
        sleep 0.4

        rm -rf "$BAK_APP"
        if mv "$TARGET_APP" "$BAK_APP"; then
          if ditto "$NEW_APP" "$TARGET_APP"; then
            rm -rf "$BAK_APP"
            open -n -a "$TARGET_APP" --args "$RESTART_ARG"
          else
            mv "$BAK_APP" "$TARGET_APP" 2>/dev/null || true
            open -n -a "$TARGET_APP"
          fi
        else
          open -n -a "$TARGET_APP"
        fi

        rm -rf "\(updateDir.path)"
        """

        do {
            try script.write(to: scriptURL, atomically: true, encoding: .utf8)
            try FileManager.default.setAttributes([.posixPermissions: 0o755], ofItemAtPath: scriptURL.path)

            let proc = Process()
            proc.executableURL = URL(fileURLWithPath: "/bin/bash")
            proc.arguments = [scriptURL.path]
            try proc.run()
            return true
        } catch {
            return false
        }
    }
}
