using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace DailyCheckIn
{
    public class CheckInRunner
    {
        public event Action<string> OnLog;

        private void Log(string msg)
        {
            StorageManager.AppendLog(msg);
            var h = OnLog;
            if (h != null) h(msg);
        }

        public CheckResult RunDoubao(AppConfig config, CheckInState state, bool forceManual, CancellationToken token)
        {
            string today = StorageManager.TodayString();

            if (!forceManual && config.OnlyOncePerDay && state.LastDate == today)
            {
                Log("豆包：今日已签到完成，跳过。");
                return new CheckResult { Status = CheckResultStatus.Skipped, Message = "今日已签到" };
            }

            if (!RecognitionEngine.IsOcrAvailable())
            {
                Log("⚠️ 警告：未检测到 Windows 原生中文 OCR 语言包，将仅尝试 UIA 控件识别。");
            }

            Log("====== 开始豆包自动签到 ======");

            string exePath = config.DoubaoPath;
            if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
            {
                exePath = AppLocator.FindDoubaoExe();
            }

            if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
            {
                string msg = "未找到豆包程序路径，请在界面中手动选择 Doubao.exe";
                Log("❌ " + msg);
                SaveOutcome(state, today, CheckResultStatus.Failed, msg);
                return new CheckResult { Status = CheckResultStatus.Failed, Message = msg };
            }

            // 1. Launch or wake up Doubao
            IntPtr hWnd = NativeWin32.FindMainWindowByProcessName("Doubao");
            if (hWnd == IntPtr.Zero)
            {
                Log("正在启动豆包：" + exePath);
                try
                {
                    var psi = new ProcessStartInfo(exePath);
                    psi.WorkingDirectory = Path.GetDirectoryName(exePath);
                    psi.UseShellExecute = true;
                    Process.Start(psi);
                }
                catch (Exception ex)
                {
                    string msg = "启动失败：" + ex.Message;
                    Log("❌ " + msg);
                    SaveOutcome(state, today, CheckResultStatus.Failed, msg);
                    return new CheckResult { Status = CheckResultStatus.Failed, Message = msg };
                }
            }
            else
            {
                Log("检测到豆包已在运行，正在唤起主窗口...");
            }

            // 2. Wait for main window (up to 25s)
            var winSw = Stopwatch.StartNew();
            while (hWnd == IntPtr.Zero && winSw.Elapsed.TotalSeconds < 25)
            {
                if (token.IsCancellationRequested)
                    return new CheckResult { Status = CheckResultStatus.Failed, Message = "已取消" };
                Thread.Sleep(700);
                hWnd = NativeWin32.FindMainWindowByProcessName("Doubao");
            }

            if (hWnd == IntPtr.Zero)
            {
                try
                {
                    Process.Start(new ProcessStartInfo(exePath) { UseShellExecute = true });
                    Thread.Sleep(2500);
                    hWnd = NativeWin32.FindMainWindowByProcessName("Doubao");
                }
                catch { }
            }

            if (hWnd == IntPtr.Zero)
            {
                string msg = "等待豆包主窗口超时（请确认豆包能正常打开）";
                Log("❌ " + msg);
                SaveOutcome(state, today, CheckResultStatus.Failed, msg);
                return new CheckResult { Status = CheckResultStatus.Failed, Message = msg };
            }

            NativeWin32.BringToFront(hWnd);
            Log("豆包窗口已就绪，等待界面及左下角签到卡片加载...");
            SleepCancellable(2200, token);

            // 3. Poll for bottom-left sign-in card
            var postAction = (PostActionMode)config.PostAction;
            var scanSw = Stopwatch.StartNew();
            int scanCount = 0;

            while (scanSw.Elapsed.TotalSeconds < config.WaitSeconds)
            {
                if (token.IsCancellationRequested)
                    return new CheckResult { Status = CheckResultStatus.Failed, Message = "已取消" };

                scanCount++;
                NativeWin32.RECT winRect;
                if (!NativeWin32.GetWindowBounds(hWnd, out winRect) || winRect.Width < 200 || winRect.Height < 200)
                {
                    SleepCancellable(1000, token);
                    continue;
                }

                if (!NativeWin32.TargetUnchanged(hWnd, winRect))
                    return Pending(state, today, "豆包窗口已失焦或锁屏，本次暂停");
                DetectionResult det = RecognitionEngine.DetectDoubao(hWnd, winRect);
                if (token.IsCancellationRequested || !NativeWin32.TargetUnchanged(hWnd, winRect))
                    return Pending(state, today, "已取消或窗口变化，本次暂停");

                if (det.Outcome == DetectionOutcome.AlreadySignedIn)
                {
                    Log("✅ " + det.Detail);
                    FinishWindow(hWnd, postAction);
                    SaveOutcome(state, today, CheckResultStatus.AlreadyDone, "今日已签到");
                    return new CheckResult { Status = CheckResultStatus.AlreadyDone, Message = "今日已签到" };
                }

                if (det.Outcome == DetectionOutcome.FoundButton)
                {
                    NativeWin32.POINT idle;
                    if (!NativeWin32.WaitForMouseIdle(3500, token, out idle)
                        || !NativeWin32.TargetUnchanged(hWnd, winRect))
                        return Pending(state, today, "操作已取消、鼠标忙或窗口变化，未点击");

                    // Re-detect after waiting. Never reuse coordinates from the earlier capture.
                    var fresh = RecognitionEngine.DetectDoubao(hWnd, winRect);
                    if (fresh.Outcome != DetectionOutcome.FoundButton ||
                        !NativeWin32.TryClick(hWnd, winRect, fresh.ScreenClickPoint, idle, token))
                        return Pending(state, today, "未能确认按钮或操作被中断，请手动检查");

                    Log("已点击，等待明确的已签到提示…");
                    for (int attempt = 0; attempt < 3; attempt++)
                    {
                        SleepCancellable(attempt == 0 ? 1600 : 900, token);
                        if (token.IsCancellationRequested || !NativeWin32.TargetUnchanged(hWnd, winRect)) break;
                        var verify = RecognitionEngine.DetectDoubao(hWnd, winRect);
                        if (verify.Outcome != DetectionOutcome.AlreadySignedIn) continue;
                        if (token.IsCancellationRequested || !NativeWin32.TargetUnchanged(hWnd, winRect)) break;
                        SaveOutcome(state, today, CheckResultStatus.Success, "签到成功");
                        FinishWindow(hWnd, postAction);
                        return new CheckResult { Status = CheckResultStatus.Success, Message = "签到成功" };
                    }
                    return Pending(state, today, "已点击，待确认。请在豆包内查看签到状态");
                }
                else
                {
                    if (scanCount == 1 || scanCount % 4 == 0)
                    {
                        Log(string.Format("… 第 {0} 次扫描：{1}（继续等待卡片加载）", scanCount, det.Detail));
                    }
                }

                SleepCancellable(1200, token);
            }

            string timeoutMsg = "等待超时未见签到卡片（可能今日已签或尚未登录）";
            Log("ℹ️ " + timeoutMsg);
            SaveOutcome(state, today, CheckResultStatus.NotFoundOrMaybeDone, timeoutMsg);
            return new CheckResult { Status = CheckResultStatus.NotFoundOrMaybeDone, Message = timeoutMsg };
        }

        private CheckResult Pending(CheckInState state, string today, string message)
        {
            Log(message);
            SaveOutcome(state, today, CheckResultStatus.NotFoundOrMaybeDone, message);
            return new CheckResult { Status = CheckResultStatus.NotFoundOrMaybeDone, Message = message };
        }

        private static void SaveOutcome(CheckInState state, string today, CheckResultStatus status, string message)
        {
            if (status == CheckResultStatus.Success || status == CheckResultStatus.AlreadyDone)
            {
                state.LastDate = today;
            }
            state.LastMessage = message;
            StorageManager.SaveState(state);
        }

        private void FinishWindow(IntPtr hWnd, PostActionMode postAction)
        {
            if (postAction == PostActionMode.Minimize)
            {
                NativeWin32.ApplyPostAction(hWnd, PostActionMode.Minimize);
                Log("已自动最小化豆包窗口。");
            }
            else if (postAction == PostActionMode.CloseWindow)
            {
                NativeWin32.ApplyPostAction(hWnd, PostActionMode.CloseWindow);
                Log("已发送关闭指令给豆包窗口。");
            }
        }

        private static void SleepCancellable(int ms, CancellationToken token)
        {
            int elapsed = 0;
            while (elapsed < ms && !token.IsCancellationRequested)
            {
                int step = Math.Min(200, ms - elapsed);
                Thread.Sleep(step);
                elapsed += step;
            }
        }
    }
}
