using System;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace DailyCheckIn
{
    public enum PostActionMode
    {
        Minimize = 0,
        KeepOpen = 1,
        CloseWindow = 2
    }

    [DataContract]
    public class AppConfig
    {
        [DataMember] public string DoubaoPath { get; set; }
        [DataMember] public bool AutoStart { get; set; }
        [DataMember] public int StartupDelaySeconds { get; set; }
        [DataMember] public int PostAction { get; set; }
        [DataMember] public bool OnlyOncePerDay { get; set; }
        [DataMember] public bool MinimizeToTray { get; set; }
        [DataMember] public int WaitSeconds { get; set; }

        // v1.1.0: Background cross-day & unlock auto check-in
        [DataMember] public bool EnableBackgroundWatch { get; set; }
        [DataMember] public int DailyCheckHour { get; set; }
        [DataMember] public int DailyCheckMinute { get; set; }

        // v1.3.0: Auto check & install updates from GitHub Releases
        [DataMember] public bool AutoCheckUpdate { get; set; }

        public AppConfig()
        {
            DoubaoPath = "";
            AutoStart = true;
            StartupDelaySeconds = 25;
            PostAction = (int)PostActionMode.Minimize;
            OnlyOncePerDay = true;
            MinimizeToTray = true;
            WaitSeconds = 90;
            EnableBackgroundWatch = true;
            DailyCheckHour = 9;
            DailyCheckMinute = 0;
            AutoCheckUpdate = true;
        }
    }

    [DataContract]
    public class CheckInState
    {
        [DataMember] public string LastDate { get; set; }
        [DataMember] public string LastMessage { get; set; }

        public CheckInState()
        {
            LastDate = "";
            LastMessage = "尚未签到";
        }
    }

    public enum CheckResultStatus
    {
        Success,
        AlreadyDone,
        Skipped,
        UserDismissed,
        NotFoundOrMaybeDone,
        Failed
    }

    public class CheckResult
    {
        public CheckResultStatus Status { get; set; }
        public string Message { get; set; }

        public bool CountsAsDoneToday
        {
            get
            {
                return Status == CheckResultStatus.Success
                    || Status == CheckResultStatus.AlreadyDone;
            }
        }
    }

    public static class StorageManager
    {
        public const string AppVersion = "1.5.0";

        public static string DataDir
        {
            get
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "DoubaoAutoCheckIn");
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                return dir;
            }
        }

        public static string LogDir
        {
            get
            {
                string dir = Path.Combine(DataDir, "logs");
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                return dir;
            }
        }

        public static string ConfigPath { get { return Path.Combine(DataDir, "config.json"); } }
        public static string StatePath { get { return Path.Combine(DataDir, "state.json"); } }

        public static string TodayString()
        {
            return DateTime.Now.ToString("yyyy-MM-dd");
        }

        public static AppConfig LoadConfig()
        {
            try
            {
                if (File.Exists(ConfigPath))
                {
                    string raw = File.ReadAllText(ConfigPath, Encoding.UTF8);
                    var cfg = Deserialize<AppConfig>(raw);
                    if (cfg != null)
                    {
                        if (cfg.StartupDelaySeconds < 0) cfg.StartupDelaySeconds = 25;
                        // Smoothly upgrade old 18s timeout to 90s for slow/low-spec PCs
                        if (cfg.WaitSeconds < 60) cfg.WaitSeconds = 90;
                        // Migrate v1.0 config cleanly: default EnableBackgroundWatch = true & 09:00
                        if (raw.IndexOf("EnableBackgroundWatch", StringComparison.OrdinalIgnoreCase) < 0)
                        {
                            cfg.EnableBackgroundWatch = true;
                            cfg.DailyCheckHour = 9;
                            cfg.DailyCheckMinute = 0;
                        }
                        if (raw.IndexOf("AutoCheckUpdate", StringComparison.OrdinalIgnoreCase) < 0)
                        {
                            cfg.AutoCheckUpdate = true;
                        }
                        if (cfg.DailyCheckHour < 0 || cfg.DailyCheckHour > 23) cfg.DailyCheckHour = 9;
                        if (cfg.DailyCheckMinute < 0 || cfg.DailyCheckMinute > 59) cfg.DailyCheckMinute = 0;
                        return cfg;
                    }
                }
            }
            catch { }
            return new AppConfig();
        }

        public static void SaveConfig(AppConfig config)
        {
            try
            {
                File.WriteAllText(ConfigPath, Serialize(config), Encoding.UTF8);
            }
            catch { }
        }

        public static CheckInState LoadState()
        {
            try
            {
                if (File.Exists(StatePath))
                {
                    var st = Deserialize<CheckInState>(File.ReadAllText(StatePath, Encoding.UTF8));
                    if (st != null) return st;
                }
            }
            catch { }
            return new CheckInState();
        }

        public static void SaveState(CheckInState state)
        {
            try
            {
                File.WriteAllText(StatePath, Serialize(state), Encoding.UTF8);
            }
            catch { }
        }

        public static void AppendLog(string message)
        {
            try
            {
                string logFile = Path.Combine(LogDir, DateTime.Now.ToString("yyyy-MM-dd") + ".log");
                string line = string.Format("[{0}] {1}{2}", DateTime.Now.ToString("HH:mm:ss"), message, Environment.NewLine);
                File.AppendAllText(logFile, line, Encoding.UTF8);
            }
            catch { }
        }

        public static string SanitizePathForShare(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            try
            {
                string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (!string.IsNullOrEmpty(userProfile))
                {
                    text = text.Replace(userProfile, "%USERPROFILE%");
                    text = text.Replace(userProfile.Replace("\\", "/"), "%USERPROFILE%");
                }
            }
            catch { }
            return text;
        }

        public static string BuildDiagnosticReport(AppConfig config, CheckInState state, string uiLogText, string extraEnv)
        {
            var sb = new StringBuilder();
            sb.AppendLine("=== 豆包每日自动签到助手 诊断日志报告 ===");
            sb.AppendLine("软件版本：v" + AppVersion + " (Windows x64)");
            sb.AppendLine("导出时间：" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.AppendLine("操作系统：" + Environment.OSVersion.VersionString + (Environment.Is64BitOperatingSystem ? " (64位)" : " (32位)"));
            if (!string.IsNullOrWhiteSpace(extraEnv))
            {
                sb.AppendLine("显示与识别：" + extraEnv);
            }
            string pathInfo = string.IsNullOrWhiteSpace(config.DoubaoPath)
                ? "未配置"
                : (SanitizePathForShare(config.DoubaoPath) + " (存在: " + File.Exists(config.DoubaoPath) + ")");
            sb.AppendLine("豆包路径：" + pathInfo);
            string[] postNames = new[] { "自动最小化", "保持打开", "关闭窗口" };
            string postName = (config.PostAction >= 0 && config.PostAction < postNames.Length) ? postNames[config.PostAction] : config.PostAction.ToString();
            sb.AppendLine(string.Format("关键配置：开机自启={0}, 延迟={1}s, 不关机守护={2}({3:D2}:{4:D2}), 仅签一次={5}, 签后={6}, 最长等待={7}s, 自动更新={8}",
                config.AutoStart, config.StartupDelaySeconds, config.EnableBackgroundWatch,
                config.DailyCheckHour, config.DailyCheckMinute, config.OnlyOncePerDay,
                postName, config.WaitSeconds, config.AutoCheckUpdate));
            sb.AppendLine(string.Format("今日状态：LastDate={0} | LastMessage={1}",
                string.IsNullOrEmpty(state.LastDate) ? "(空)" : state.LastDate,
                state.LastMessage ?? ""));
            sb.AppendLine("--- 最近运行日志（最多 80 行，路径已脱敏）---");

            string rawLog = "";
            try
            {
                string todayFile = Path.Combine(LogDir, DateTime.Now.ToString("yyyy-MM-dd") + ".log");
                if (File.Exists(todayFile))
                {
                    var lines = File.ReadAllLines(todayFile, Encoding.UTF8);
                    int start = Math.Max(0, lines.Length - 80);
                    for (int i = start; i < lines.Length; i++)
                    {
                        sb.AppendLine(SanitizePathForShare(lines[i]));
                    }
                    rawLog = "file";
                }
            }
            catch { }

            if (string.IsNullOrEmpty(rawLog) && !string.IsNullOrWhiteSpace(uiLogText))
            {
                var lines = uiLogText.Replace("\r\n", "\n").Split('\n');
                int start = Math.Max(0, lines.Length - 80);
                for (int i = start; i < lines.Length; i++)
                {
                    if (!string.IsNullOrEmpty(lines[i]))
                        sb.AppendLine(SanitizePathForShare(lines[i]));
                }
            }
            sb.AppendLine("=== 诊断日志结束 ===");
            return sb.ToString();
        }

        private static string Serialize<T>(T obj)
        {
            var ser = new DataContractJsonSerializer(typeof(T));
            using (var ms = new MemoryStream())
            {
                ser.WriteObject(ms, obj);
                return Encoding.UTF8.GetString(ms.ToArray());
            }
        }

        private static T Deserialize<T>(string json) where T : class
        {
            var ser = new DataContractJsonSerializer(typeof(T));
            using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(json)))
            {
                return ser.ReadObject(ms) as T;
            }
        }
    }
}
