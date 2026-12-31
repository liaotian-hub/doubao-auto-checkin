using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace DailyCheckIn
{
    static class Program
    {
        private const string MutexName = "Global\\DoubaoAutoCheckIn_SingleInstance";

        [STAThread]
        static int Main(string[] args)
        {
            NativeWin32.EnableDpiAwareness();

            // Built-in self-test CLI mode: --test-ocr <imagePath>
            if (args != null && args.Length >= 2 && string.Equals(args[0], "--test-ocr", StringComparison.OrdinalIgnoreCase))
            {
                return RunOcrSelfTest(args[1]);
            }

            if (args != null && args.Length >= 1 && string.Equals(args[0], "--test-locate", StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine("OCR_AVAILABLE=" + RecognitionEngine.IsOcrAvailable());
                Console.WriteLine("DOUBAO=" + AppLocator.FindDoubaoExe());
                return 0;
            }

            if (args != null && args.Length >= 1 && string.Equals(args[0], "--test-update-check", StringComparison.OrdinalIgnoreCase))
            {
                var res = AutoUpdater.CheckForUpdate(StorageManager.AppVersion);
                Console.WriteLine(string.Format("SUCCESS={0} CURRENT={1} LATEST={2} HAS_UPDATE={3} ASSET={4} URL={5} ERR={6}",
                    res.Success, StorageManager.AppVersion, res.LatestVersion, res.HasUpdate, res.AssetName, res.DownloadUrl, res.ErrorMessage));
                return res.Success ? 0 : 1;
            }

            if (args != null && args.Length >= 1 && string.Equals(args[0], "--run-once", StringComparison.OrdinalIgnoreCase))
            {
                var cfg = StorageManager.LoadConfig();
                var st = StorageManager.LoadState();
                var runner = new CheckInRunner();
                runner.OnLog += msg => Console.WriteLine(msg);
                var r = runner.RunDoubao(cfg, st, forceManual: true, token: CancellationToken.None);
                Console.WriteLine("FINAL_STATUS=" + r.Status + " MSG=" + r.Message);
                return r.CountsAsDoneToday ? 0 : 1;
            }

            bool isAutoStart = false;
            bool isJustUpdated = false;
            if (args != null)
            {
                foreach (var a in args)
                {
                    if (string.Equals(a, "--autostart", StringComparison.OrdinalIgnoreCase))
                        isAutoStart = true;
                    if (string.Equals(a, "--updated", StringComparison.OrdinalIgnoreCase))
                        isJustUpdated = true;
                }
            }

            bool createdNew;
            using (var mutex = new Mutex(true, MutexName, out createdNew))
            {
                if (!createdNew)
                {
                    if (!isAutoStart)
                    {
                        MessageBox.Show(
                            "「豆包每日自动签到助手」已在后台运行，请双击屏幕右下角系统托盘图标打开主界面。",
                            "豆包每日自动签到助手",
                            MessageBoxButtons.OK,
                            MessageBoxIcon.Information);
                    }
                    return 0;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new MainForm(isAutoStart, isJustUpdated));
            }
            return 0;
        }

        private static int RunOcrSelfTest(string imagePath)
        {
            if (!File.Exists(imagePath))
            {
                Console.WriteLine("ERR: File not found: " + imagePath);
                return 2;
            }

            using (var bmp = new Bitmap(imagePath))
            {
                DetectionResult res = RecognitionEngine.AnalyzeDoubaoBitmap(bmp);
                Console.WriteLine(string.Format("OUTCOME={0} POINT=({1},{2}) SOURCE={3} DETAIL={4}",
                    res.Outcome, res.ScreenClickPoint.X, res.ScreenClickPoint.Y, res.Source, res.Detail));
                return res.Outcome == DetectionOutcome.FoundButton ? 0 : 1;
            }
        }
    }
}
