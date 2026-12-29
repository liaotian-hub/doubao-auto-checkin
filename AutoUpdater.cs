using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading.Tasks;

namespace DailyCheckIn
{
    [DataContract]
    internal class GitHubReleaseDto
    {
        [DataMember(Name = "tag_name")] public string TagName { get; set; }
        [DataMember(Name = "name")] public string Name { get; set; }
        [DataMember(Name = "html_url")] public string HtmlUrl { get; set; }
        [DataMember(Name = "body")] public string Body { get; set; }
        [DataMember(Name = "assets")] public List<GitHubAssetDto> Assets { get; set; }
    }

    [DataContract]
    internal class GitHubAssetDto
    {
        [DataMember(Name = "name")] public string Name { get; set; }
        [DataMember(Name = "browser_download_url")] public string BrowserDownloadUrl { get; set; }
        [DataMember(Name = "size")] public long Size { get; set; }
    }

    public class UpdateCheckResult
    {
        public bool Success { get; set; }
        public bool HasUpdate { get; set; }
        public string LatestVersion { get; set; }
        public string DownloadUrl { get; set; }
        public string AssetName { get; set; }
        public string ChecksumsUrl { get; set; }
        public string ReleaseUrl { get; set; }
        public string ErrorMessage { get; set; }
    }

    public static class AutoUpdater
    {
        private const string RepoSlug = "liaotian-hub/doubao-auto-checkin";
        private const string LatestReleaseApiUrl = "https://api.github.com/repos/" + RepoSlug + "/releases/latest";
        private const string LatestReleaseWebUrl = "https://github.com/" + RepoSlug + "/releases/latest";

        static AutoUpdater()
        {
            try
            {
                // .NET Framework 4.8 requires explicit TLS 1.2 for GitHub API
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            }
            catch { }
        }

        public static string UpdateDir
        {
            get
            {
                string dir = Path.Combine(StorageManager.DataDir, "update");
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                return dir;
            }
        }

        public static int CompareVersions(string v1, string v2)
        {
            int[] p1 = ParseVersion(v1);
            int[] p2 = ParseVersion(v2);
            int len = Math.Max(p1.Length, p2.Length);
            for (int i = 0; i < len; i++)
            {
                int a = i < p1.Length ? p1[i] : 0;
                int b = i < p2.Length ? p2[i] : 0;
                if (a != b) return a.CompareTo(b);
            }
            return 0;
        }

        private static int[] ParseVersion(string v)
        {
            if (string.IsNullOrWhiteSpace(v)) return new[] { 0 };
            v = v.Trim().TrimStart('v', 'V');
            int dash = v.IndexOf('-');
            if (dash >= 0) v = v.Substring(0, dash);
            string[] parts = v.Split('.');
            int[] nums = new int[parts.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                int n;
                if (int.TryParse(parts[i], out n)) nums[i] = n;
            }
            return nums;
        }

        public static UpdateCheckResult CheckForUpdate(string currentVersion)
        {
            // Strategy 1: Try GitHub API first (exact asset metadata)
            var apiRes = CheckViaGitHubApi(currentVersion);
            if (apiRes.Success) return apiRes;

            // Strategy 2: Fallback to web /releases/latest 302 redirect (immune to API 60/hr shared-IP rate limits!)
            var webRes = CheckViaReleaseRedirect(currentVersion);
            if (webRes.Success) return webRes;

            return new UpdateCheckResult
            {
                Success = false,
                ErrorMessage = apiRes.ErrorMessage + " | 备用通道: " + webRes.ErrorMessage
            };
        }

        private static UpdateCheckResult CheckViaGitHubApi(string currentVersion)
        {
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(LatestReleaseApiUrl);
                req.Method = "GET";
                req.UserAgent = "DoubaoAutoCheckIn/" + currentVersion;
                req.Accept = "application/vnd.github+json";
                req.Timeout = 12000;
                req.ReadWriteTimeout = 12000;

                string json;
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var stream = resp.GetResponseStream())
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                {
                    json = reader.ReadToEnd();
                }

                GitHubReleaseDto dto;
                var ser = new DataContractJsonSerializer(typeof(GitHubReleaseDto));
                using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(json)))
                {
                    dto = ser.ReadObject(ms) as GitHubReleaseDto;
                }

                if (dto == null || string.IsNullOrWhiteSpace(dto.TagName))
                {
                    return new UpdateCheckResult { Success = false, ErrorMessage = "无法解析远程版本信息" };
                }

                string latestVer = dto.TagName.Trim().TrimStart('v', 'V');
                bool hasUpdate = CompareVersions(latestVer, currentVersion) > 0;

                string downloadUrl = "";
                string assetName = "";
                string checksumsUrl = "";
                if (dto.Assets != null)
                {
                    foreach (var asset in dto.Assets)
                    {
                        if (asset != null && string.Equals(asset.Name, "checksums.txt", StringComparison.OrdinalIgnoreCase))
                        {
                            checksumsUrl = asset.BrowserDownloadUrl;
                            break;
                        }
                    }
                    foreach (var asset in dto.Assets)
                    {
                        if (asset == null || string.IsNullOrEmpty(asset.Name)) continue;
                        if (asset.Name.EndsWith("-win-x64.exe", StringComparison.OrdinalIgnoreCase))
                        {
                            downloadUrl = asset.BrowserDownloadUrl;
                            assetName = asset.Name;
                            break;
                        }
                    }
                    if (string.IsNullOrEmpty(downloadUrl))
                    {
                        foreach (var asset in dto.Assets)
                        {
                            if (asset != null && !string.IsNullOrEmpty(asset.Name)
                                && asset.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                            {
                                downloadUrl = asset.BrowserDownloadUrl;
                                assetName = asset.Name;
                                break;
                            }
                        }
                    }
                }

                return new UpdateCheckResult
                {
                    Success = true,
                    HasUpdate = hasUpdate,
                    LatestVersion = latestVer,
                    DownloadUrl = downloadUrl,
                    AssetName = assetName,
                    ChecksumsUrl = checksumsUrl,
                    ReleaseUrl = dto.HtmlUrl ?? ""
                };
            }
            catch (Exception ex)
            {
                return new UpdateCheckResult
                {
                    Success = false,
                    ErrorMessage = ex.Message
                };
            }
        }

        private static UpdateCheckResult CheckViaReleaseRedirect(string currentVersion)
        {
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(LatestReleaseWebUrl);
                req.Method = "HEAD";
                req.UserAgent = "Mozilla/5.0 DoubaoAutoCheckIn/" + currentVersion;
                req.AllowAutoRedirect = false;
                req.Timeout = 12000;

                string location = "";
                using (var resp = (HttpWebResponse)req.GetResponse())
                {
                    location = resp.Headers["Location"] ?? "";
                    if (string.IsNullOrEmpty(location) && resp.ResponseUri != null)
                    {
                        location = resp.ResponseUri.AbsoluteUri;
                    }
                }

                int idx = location.IndexOf("/releases/tag/", StringComparison.OrdinalIgnoreCase);
                if (idx < 0)
                {
                    return new UpdateCheckResult { Success = false, ErrorMessage = "未获取到最新 Release 标签" };
                }

                string tag = location.Substring(idx + "/releases/tag/".Length).Trim().TrimEnd('/');
                int q = tag.IndexOf('?');
                if (q >= 0) tag = tag.Substring(0, q);

                string latestVer = tag.TrimStart('v', 'V');
                string assetName = "DoubaoAutoCheckIn-v" + latestVer + "-win-x64.exe";
                string downloadUrl = string.Format("https://github.com/{0}/releases/download/{1}/{2}", RepoSlug, tag, assetName);
                string checksumsUrl = string.Format("https://github.com/{0}/releases/download/{1}/checksums.txt", RepoSlug, tag);

                return new UpdateCheckResult
                {
                    Success = true,
                    HasUpdate = CompareVersions(latestVer, currentVersion) > 0,
                    LatestVersion = latestVer,
                    DownloadUrl = downloadUrl,
                    AssetName = assetName,
                    ChecksumsUrl = checksumsUrl,
                    ReleaseUrl = location
                };
            }
            catch (Exception ex)
            {
                return new UpdateCheckResult
                {
                    Success = false,
                    ErrorMessage = ex.Message
                };
            }
        }

        // Only these hosts may serve update downloads / checksums.
        private static readonly string[] AllowedDownloadHosts =
        {
            "github.com",
            "objects.githubusercontent.com",
            "release-assets.githubusercontent.com"
        };

        private static void EnsureAllowedDownloadUrl(string url, string what)
        {
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri)
                || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
                || Array.IndexOf(AllowedDownloadHosts, uri.Host.ToLowerInvariant()) < 0)
            {
                throw new InvalidOperationException(what + "下载地址不在允许的域名白名单内，已取消更新");
            }
        }

        private static string DownloadText(string url, string currentVersion)
        {
            EnsureAllowedDownloadUrl(url, "校验文件");
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "GET";
            req.UserAgent = "DoubaoAutoCheckIn/" + currentVersion;
            req.AllowAutoRedirect = true;
            req.Timeout = 30000;
            req.ReadWriteTimeout = 30000;
            using (var resp = (HttpWebResponse)req.GetResponse())
            {
                // Final URL after redirects must also be whitelisted.
                EnsureAllowedDownloadUrl(resp.ResponseUri.AbsoluteUri, "校验文件");
                using (var stream = resp.GetResponseStream())
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                {
                    return reader.ReadToEnd();
                }
            }
        }

        private static string ComputeSha256Hex(string path)
        {
            using (var sha = SHA256.Create())
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                byte[] hash = sha.ComputeHash(fs);
                var sb = new StringBuilder(hash.Length * 2);
                foreach (byte b in hash) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }

        // checksums.txt format: one "<sha256>  <filename>" per line (sha256sum style).
        private static void VerifySha256(string filePath, string assetName, string checksumsUrl, string currentVersion)
        {
            if (string.IsNullOrWhiteSpace(checksumsUrl) || string.IsNullOrWhiteSpace(assetName))
            {
                throw new InvalidOperationException("该版本未提供 SHA256 校验文件，为安全起见已取消自动更新，请到 GitHub Release 页面手动下载");
            }

            string expected = null;
            string text = DownloadText(checksumsUrl, currentVersion);
            foreach (string rawLine in text.Split('\n'))
            {
                string line = rawLine.Trim();
                if (line.Length == 0) continue;
                string[] parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2 && string.Equals(parts[parts.Length - 1].TrimStart('*'), assetName, StringComparison.OrdinalIgnoreCase))
                {
                    expected = parts[0].Trim().ToLowerInvariant();
                    break;
                }
            }
            if (string.IsNullOrEmpty(expected) || expected.Length != 64)
            {
                throw new InvalidOperationException("校验文件中未找到该安装包的 SHA256 记录，已取消自动更新，请手动下载");
            }

            string actual = ComputeSha256Hex(filePath);
            if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("SHA256 校验不匹配，下载文件可能已被篡改或损坏，已取消更新");
            }
        }

        public static string DownloadNewExe(string downloadUrl, string assetName, string checksumsUrl, string currentVersion)
        {
            if (string.IsNullOrWhiteSpace(downloadUrl))
                throw new InvalidOperationException("该版本未提供 Windows 单文件 (.exe) 下载附件");
            EnsureAllowedDownloadUrl(downloadUrl, "更新包");

            string targetPath = Path.Combine(UpdateDir, "DoubaoAutoCheckIn_new.exe");
            if (File.Exists(targetPath))
            {
                try { File.Delete(targetPath); } catch { }
            }

            var req = (HttpWebRequest)WebRequest.Create(downloadUrl);
            req.Method = "GET";
            req.UserAgent = "DoubaoAutoCheckIn/" + currentVersion;
            req.AllowAutoRedirect = true;
            req.Timeout = 90000;
            req.ReadWriteTimeout = 90000;

            using (var resp = (HttpWebResponse)req.GetResponse())
            {
                // Final URL after redirects must also be whitelisted.
                EnsureAllowedDownloadUrl(resp.ResponseUri.AbsoluteUri, "更新包");
                using (var netStream = resp.GetResponseStream())
                using (var fs = new FileStream(targetPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    netStream.CopyTo(fs);
                }
            }

            // Integrity check: verify file size > 20KB and valid PE header ("MZ")
            var fi = new FileInfo(targetPath);
            if (!fi.Exists || fi.Length < 20 * 1024)
            {
                try { File.Delete(targetPath); } catch { }
                throw new InvalidOperationException("下载的新版本文件大小异常，已取消覆盖");
            }

            byte[] magic = new byte[2];
            using (var fs = new FileStream(targetPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                fs.Read(magic, 0, 2);
            }
            if (magic[0] != (byte)'M' || magic[1] != (byte)'Z')
            {
                try { File.Delete(targetPath); } catch { }
                throw new InvalidOperationException("下载的文件不是有效的 Windows 可执行程序，已取消覆盖");
            }

            // SHA256 integrity check against checksums.txt from the same Release.
            try
            {
                VerifySha256(targetPath, assetName, checksumsUrl, currentVersion);
            }
            catch
            {
                try { File.Delete(targetPath); } catch { }
                throw;
            }

            return targetPath;
        }

        public static bool LaunchSelfReplaceAndRestart(string downloadedExePath, string currentExePath, bool restartSilent)
        {
            try
            {
                int currentPid = Process.GetCurrentProcess().Id;
                string scriptPath = Path.Combine(UpdateDir, "apply_update.ps1");
                string restartArg = restartSilent ? "--autostart" : "--updated";

                string psScript = @"
param(
    [int]$OldPid,
    [string]$NewExe,
    [string]$TargetExe,
    [string]$RestartArg
)
$ErrorActionPreference = 'SilentlyContinue'

# 1. Wait for old process to exit cleanly (up to 15s)
for ($i = 0; $i -lt 30; $i++) {
    $p = Get-Process -Id $OldPid -ErrorAction SilentlyContinue
    if (-not $p) { break }
    Start-Sleep -Milliseconds 500
}
Start-Sleep -Milliseconds 400

# 2. Backup old exe and replace with retry
$bak = $TargetExe + '.bak'
$copied = $false
for ($try = 0; $try -lt 8; $try++) {
    try {
        if (Test-Path $TargetExe) {
            Copy-Item -LiteralPath $TargetExe -Destination $bak -Force -ErrorAction Stop
        }
        Copy-Item -LiteralPath $NewExe -Destination $TargetExe -Force -ErrorAction Stop
        $copied = $true
        break
    } catch {
        Start-Sleep -Milliseconds 600
    }
}

if ($copied) {
    Remove-Item -LiteralPath $bak -Force -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $NewExe -Force -ErrorAction SilentlyContinue
    Start-Process -FilePath $TargetExe -ArgumentList $RestartArg
} else {
    if (Test-Path $bak) {
        Copy-Item -LiteralPath $bak -Destination $TargetExe -Force -ErrorAction SilentlyContinue
        Remove-Item -LiteralPath $bak -Force -ErrorAction SilentlyContinue
    }
    Start-Process -FilePath $TargetExe
}

Remove-Item -LiteralPath $MyInvocation.MyCommand.Path -Force -ErrorAction SilentlyContinue
";
                // UTF-8 with BOM ensures Windows PowerShell 5.1 parses script safely
                File.WriteAllText(scriptPath, psScript, new UTF8Encoding(true));

                var psi = new ProcessStartInfo("powershell.exe");
                psi.Arguments = string.Format(
                    "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{0}\" -OldPid {1} -NewExe \"{2}\" -TargetExe \"{3}\" -RestartArg \"{4}\"",
                    scriptPath, currentPid, downloadedExePath, currentExePath, restartArg);
                psi.CreateNoWindow = true;
                psi.UseShellExecute = false;
                psi.WindowStyle = ProcessWindowStyle.Hidden;

                Process.Start(psi);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
