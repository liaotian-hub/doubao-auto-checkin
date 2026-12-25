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

        public AppConfig()
        {
            DoubaoPath = "";
            AutoStart = true;
            StartupDelaySeconds = 25;
            PostAction = (int)PostActionMode.Minimize;
            OnlyOncePerDay = true;
            MinimizeToTray = true;
            WaitSeconds = 18;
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
                    var cfg = Deserialize<AppConfig>(File.ReadAllText(ConfigPath, Encoding.UTF8));
                    if (cfg != null)
                    {
                        if (cfg.StartupDelaySeconds < 0) cfg.StartupDelaySeconds = 25;
                        if (cfg.WaitSeconds < 5) cfg.WaitSeconds = 18;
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
