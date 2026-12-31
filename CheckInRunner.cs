using System;
using System.Diagnostics;
using System.Drawing;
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
            bool wasAlreadyRunning = (hWnd != IntPtr.Zero);
            if (!wasAlreadyRunning)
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

            // 2. Wait patiently for main window (up to 90s for slower/low-spec PCs at boot)
            var winSw = Stopwatch.StartNew();
            int nextWaitLogSec = 12;
            bool relaunchedOnce = false;
            while (hWnd == IntPtr.Zero && winSw.Elapsed.TotalSeconds < 90)
            {
                if (token.IsCancellationRequested)
                    return new CheckResult { Status = CheckResultStatus.Failed, Message = "已取消" };

                if ((int)winSw.Elapsed.TotalSeconds >= nextWaitLogSec)
                {
                    Log(string.Format("… 豆包正在加载中，已等待 {0} 秒（适配低配电脑慢启动，最长等待 90 秒）...", (int)winSw.Elapsed.TotalSeconds));
                    nextWaitLogSec += 12;

                    // If Doubao is running in tray without a visible window after 18s, invoke exe once to surface window
                    if (!relaunchedOnce && winSw.Elapsed.TotalSeconds >= 18)
                    {
                        relaunchedOnce = true;
                        try
                        {
                            Process.Start(new ProcessStartInfo(exePath) { UseShellExecute = true });
                        }
                        catch { }
                    }
                }

                SleepCancellable(800, token);
                hWnd = NativeWin32.FindMainWindowByProcessName("Doubao");
            }

            if (hWnd == IntPtr.Zero)
            {
                string msg = "等待豆包主窗口超时（已等待 90 秒，请确认豆包能正常打开）";
                Log("❌ " + msg);
                SaveOutcome(state, today, CheckResultStatus.Failed, msg);
                return new CheckResult { Status = CheckResultStatus.Failed, Message = msg };
            }

            NativeWin32.BringToFront(hWnd);
            Log(wasAlreadyRunning
                ? "豆包窗口已就绪（热启动），快速扫描左下角签到卡片..."
                : "豆包窗口已就绪，自适应等待页面渲染与左下角签到卡片弹出...");
            SleepCancellable(wasAlreadyRunning ? 1000 : 2000, token);

            // 3. Adaptive progressive-backoff polling for bottom-left sign-in card
            // - Cold start: wait patiently up to WaitSeconds (90s); once UI is ready, allow 12s for card popup, then verify via official task page!
            // - Warm start (Doubao already running): fast 4s scan, then immediately verify authoritative status via "免费用豆包工作" page!
            var postAction = (PostActionMode)config.PostAction;
            int maxWaitSeconds = Math.Max(30, config.WaitSeconds);
            double cardGraceAfterUiReadySeconds = wasAlreadyRunning ? 4.0 : 12.0;
            var scanSw = Stopwatch.StartNew();
            Stopwatch uiReadySw = null;
            bool incentiveAlreadyTried = false;
            int scanCount = 0;

            while (scanSw.Elapsed.TotalSeconds < maxWaitSeconds)
            {
                if (token.IsCancellationRequested)
                    return new CheckResult { Status = CheckResultStatus.Failed, Message = "已取消" };

                if (!NativeWin32.IsDesktopUnlocked())
                    return Pending(state, today, "检测到系统已锁屏，本次暂停");

                scanCount++;
                NativeWin32.RECT winRect;
                if (!NativeWin32.IsWindowReadyForAction(hWnd, out winRect))
                {
                    Log("ℹ️ 检测到你已关闭或最小化豆包窗口，立即停止本轮自动签到，不再重复弹出。");
                    return new CheckResult { Status = CheckResultStatus.UserDismissed, Message = "已手动关闭豆包，今日暂停自动打扰" };
                }

                DetectionResult det = RecognitionEngine.DetectDoubao(hWnd, winRect);
                if (token.IsCancellationRequested)
                    return new CheckResult { Status = CheckResultStatus.Failed, Message = "已取消" };

                if (det.UiReady && uiReadySw == null)
                {
                    uiReadySw = Stopwatch.StartNew();
                    Log(string.Format("📄 豆包主界面已就绪，等待左下角签到卡片（最多 {0:F0} 秒，未见卡片将自动进入官方任务页核验真实状态）...",
                        cardGraceAfterUiReadySeconds));
                }

                if (det.Outcome == DetectionOutcome.AlreadySignedIn)
                {
                    Log("✅ " + det.Detail);
                    FinishWindow(hWnd, postAction);
                    SaveOutcome(state, today, CheckResultStatus.AlreadyDone, "今日已签到");
                    return new CheckResult { Status = CheckResultStatus.AlreadyDone, Message = "今日已签到" };
                }

                if (det.Outcome == DetectionOutcome.FoundButton)
                {
                    Log(string.Format("🎯 识别到按钮（{0}）：{1}，坐标 ({2}, {3})",
                        det.Source, det.Detail, det.ScreenClickPoint.X, det.ScreenClickPoint.Y));

                    // Strategy 1 (Best): Direct UIA InvokePattern — works even if another window is on top and doesn't touch mouse!
                    bool clicked = false;
                    if (det.UiaElement != null && RecognitionEngine.TryInvokeUiaElement(det.UiaElement))
                    {
                        clicked = true;
                        Log("⚡ 已通过 UIA 无障碍接口直接触发「立即签到」（免抢焦点/不动鼠标），等待核验...");
                    }
                    else
                    {
                        if (!NativeWin32.WaitForBriefMousePause(2000, token))
                            return new CheckResult { Status = CheckResultStatus.Failed, Message = "已取消" };

                        // Respect user if they closed/minimized Doubao while we waited
                        if (!NativeWin32.IsWindowReadyForAction(hWnd, out winRect))
                        {
                            Log("ℹ️ 检测到你已关闭或最小化豆包窗口，立即停止本轮签到。");
                            return new CheckResult { Status = CheckResultStatus.UserDismissed, Message = "已手动关闭豆包，今日暂停自动打扰" };
                        }

                        // Re-detect right before clicking so coordinates stay accurate
                        var fresh = RecognitionEngine.DetectDoubao(hWnd, winRect);
                        if (fresh.Outcome == DetectionOutcome.AlreadySignedIn)
                        {
                            Log("✅ " + fresh.Detail);
                            FinishWindow(hWnd, postAction);
                            SaveOutcome(state, today, CheckResultStatus.AlreadyDone, "今日已签到");
                            return new CheckResult { Status = CheckResultStatus.AlreadyDone, Message = "今日已签到" };
                        }
                        Point clickPt = fresh.Outcome == DetectionOutcome.FoundButton ? fresh.ScreenClickPoint : det.ScreenClickPoint;

                        string failReason;
                        if (NativeWin32.TryClick(hWnd, clickPt, token, out failReason))
                        {
                            clicked = true;
                            Log("🖱️ 已点击「立即签到」，等待签到结果核验...");
                        }
                        else
                        {
                            if (!NativeWin32.IsWindowReadyForAction(hWnd, out winRect))
                            {
                                Log("ℹ️ 检测到豆包窗口已关闭/最小化，停止重试。");
                                return new CheckResult { Status = CheckResultStatus.UserDismissed, Message = "已手动关闭豆包，今日暂停自动打扰" };
                            }
                            Log("⚠️ 本次点击未执行（" + failReason + "），1 秒后重试...");
                            SleepCancellable(1000, token);
                            continue;
                        }
                    }

                    if (!clicked) continue;

                    int vanishedConfirmCount = 0;
                    for (int attempt = 0; attempt < 3; attempt++)
                    {
                        SleepCancellable(attempt == 0 ? 1800 : 1000, token);
                        if (token.IsCancellationRequested || !NativeWin32.IsDesktopUnlocked()) break;
                        NativeWin32.RECT curRect;
                        if (!NativeWin32.IsWindowReadyForAction(hWnd, out curRect))
                        {
                            Log("ℹ️ 豆包窗口已关闭/最小化，结束核验。");
                            SaveOutcome(state, today, CheckResultStatus.Success, "已点击签到");
                            return new CheckResult { Status = CheckResultStatus.Success, Message = "已点击签到" };
                        }
                        var verify = RecognitionEngine.DetectDoubao(hWnd, curRect);
                        if (verify.Outcome == DetectionOutcome.AlreadySignedIn)
                        {
                            Log("✅ 豆包签到成功！（" + verify.Detail + "）");
                            SaveOutcome(state, today, CheckResultStatus.Success, "签到成功");
                            FinishWindow(hWnd, postAction);
                            return new CheckResult { Status = CheckResultStatus.Success, Message = "签到成功" };
                        }
                        if (verify.Outcome == DetectionOutcome.NotFound)
                        {
                            vanishedConfirmCount++;
                            if (vanishedConfirmCount >= 2)
                            {
                                Log("✅ 豆包签到成功！（点击后签到卡片已消失）");
                                SaveOutcome(state, today, CheckResultStatus.Success, "签到成功（卡片已消失）");
                                FinishWindow(hWnd, postAction);
                                return new CheckResult { Status = CheckResultStatus.Success, Message = "签到成功（卡片已消失）" };
                            }
                        }
                        else
                        {
                            vanishedConfirmCount = 0;
                            // If UIA Invoke didn't trigger React onClick, fall back to real mouse click on next loop iteration!
                            if (attempt == 1 && det.UiaElement != null)
                            {
                                Log("ℹ️ UIA 直接调用未生效，自动切换为真实鼠标点击重试...");
                                string failReason2;
                                if (NativeWin32.TryClick(hWnd, verify.ScreenClickPoint, token, out failReason2))
                                {
                                    Log("🖱️ 已补发真实鼠标点击，继续核验...");
                                }
                                else
                                {
                                    Log("⚠️ 补发点击未执行：" + failReason2);
                                }
                            }
                        }
                    }
                    return Pending(state, today, "已点击，但按钮仍在，请在豆包内确认");
                }
                else
                {
                    if (uiReadySw != null && uiReadySw.Elapsed.TotalSeconds >= cardGraceAfterUiReadySeconds)
                    {
                        incentiveAlreadyTried = true;
                        Log("🔍 左下角未弹出签到卡片，正在自动打开「免费用豆包工作」核验官方真实签到状态...");
                        var verified = VerifyOrCheckInViaIncentivePage(hWnd, state, today, postAction, token);
                        if (verified != null) return verified;
                        break;
                    }
                    if (scanCount == 1 || scanCount % 4 == 0)
                    {
                        Log(string.Format("… 第 {0} 次扫描（已等 {1}s）：{2}",
                            scanCount, (int)scanSw.Elapsed.TotalSeconds, det.Detail));
                    }
                }

                // Progressive backoff interval to stay fast on fast PCs and light on slow PCs
                double elapsed = scanSw.Elapsed.TotalSeconds;
                int sleepMs = elapsed < 15 ? 1200 : (elapsed < 40 ? 2200 : 3500);
                SleepCancellable(sleepMs, token);
            }

            // Final fallback: only if we didn't already try the official task page
            if (!incentiveAlreadyTried && !token.IsCancellationRequested && NativeWin32.IsDesktopUnlocked())
            {
                NativeWin32.RECT finalRect;
                if (NativeWin32.IsWindowReadyForAction(hWnd, out finalRect))
                {
                    var verified = VerifyOrCheckInViaIncentivePage(hWnd, state, today, postAction, token);
                    if (verified != null) return verified;
                }
            }

            string timeoutMsg = "等待超时未见签到卡片（可能尚未登录或活动入口变更）";
            Log("ℹ️ " + timeoutMsg);
            SaveOutcome(state, today, CheckResultStatus.NotFoundOrMaybeDone, timeoutMsg);
            return new CheckResult { Status = CheckResultStatus.NotFoundOrMaybeDone, Message = timeoutMsg };
        }

        private CheckResult VerifyOrCheckInViaIncentivePage(
            IntPtr hWnd, CheckInState state, string today, PostActionMode postAction, CancellationToken token)
        {
            if (token.IsCancellationRequested || !NativeWin32.IsDesktopUnlocked()) return null;

            NativeWin32.RECT winRect;
            if (!NativeWin32.IsWindowReadyForAction(hWnd, out winRect)) return null;

            bool openedByUs = false;
            var inspect = RecognitionEngine.InspectIncentivePage(hWnd);

            if (inspect.Status == IncentivePageStatus.NotLoaded)
            {
                // Step 1: Open bottom-left user profile menu (try UIA Invoke first, and if menu didn't pop up, perform real click!)
                Point profilePt;
                var profileBtn = RecognitionEngine.FindBottomLeftProfileButton(hWnd, winRect, out profilePt);
                if (profileBtn == null)
                {
                    Log("ℹ️ 未找到左下角头像按钮，无法打开官方任务页核验。");
                    return null;
                }

                string[] menuKeywords = new[] { "免费用豆包工作", "免费用豆包", "免费领额度" };
                Point menuPt = Point.Empty;
                System.Windows.Automation.AutomationElement menuItem = null;

                if (RecognitionEngine.TryInvokeUiaElement(profileBtn))
                {
                    SleepCancellable(600, token);
                    menuItem = RecognitionEngine.FindMenuItemInDoubao(hWnd, menuKeywords, out menuPt);
                }

                if (menuItem == null && !profilePt.IsEmpty)
                {
                    // React popup triggers often require a real mouse click instead of UIA Invoke
                    string failReason;
                    NativeWin32.TryClick(hWnd, profilePt, token, out failReason);
                    SleepCancellable(800, token);
                    menuItem = RecognitionEngine.FindMenuItemInDoubao(hWnd, menuKeywords, out menuPt);
                }

                if (menuItem == null)
                {
                    Log("ℹ️ 展开菜单中未找到「免费用豆包工作」入口（可能未登录或无活动入口）。");
                    return null;
                }

                Log("📋 已找到入口「免费用豆包工作」，正在打开核验今日签到状态...");
                bool clickedMenu = false;
                if (!menuPt.IsEmpty)
                {
                    // Click popup menu item directly WITHOUT sending Alt/BringToFront (which would dismiss the menu!)
                    string failReason;
                    clickedMenu = NativeWin32.TryClickPopupItem(hWnd, menuPt, token, out failReason);
                    if (!clickedMenu)
                    {
                        Log("ℹ️ 菜单项直接点击未执行（" + failReason + "），尝试 UIA 触发...");
                    }
                }
                if (!clickedMenu)
                {
                    RecognitionEngine.TryInvokeUiaElement(menuItem);
                }
                openedByUs = true;

                // Step 3: Wait up to 12s for the official incentive page to render the "每日签到" row
                var loadSw = Stopwatch.StartNew();
                while (loadSw.Elapsed.TotalSeconds < 12 && !token.IsCancellationRequested)
                {
                    SleepCancellable(1000, token);
                    if (!NativeWin32.IsWindowReadyForAction(hWnd, out winRect))
                    {
                        return new CheckResult { Status = CheckResultStatus.UserDismissed, Message = "已手动关闭豆包，今日暂停自动打扰" };
                    }
                    inspect = RecognitionEngine.InspectIncentivePage(hWnd);
                    if (inspect.Status != IncentivePageStatus.NotLoaded) break;
                }
            }

            if (inspect.Status == IncentivePageStatus.AlreadySignedIn)
            {
                Log("✅ " + inspect.Detail);
                if (openedByUs)
                {
                    RecognitionEngine.CloseIncentiveTab(hWnd);
                    SleepCancellable(400, token);
                }
                SaveOutcome(state, today, CheckResultStatus.AlreadyDone, "今日已签到（官方任务页核验确认）");
                FinishWindow(hWnd, postAction);
                return new CheckResult { Status = CheckResultStatus.AlreadyDone, Message = "今日已签到（官方任务页核验确认）" };
            }

            if (inspect.Status == IncentivePageStatus.NeedsCheckIn)
            {
                Log("🎯 " + inspect.Detail + "，正在通过官方任务页直接补签...");
                bool triggered = RecognitionEngine.TryInvokeUiaElement(inspect.SignButton);
                if (!triggered && !inspect.SignButtonPoint.IsEmpty)
                {
                    string failReason;
                    triggered = NativeWin32.TryClick(hWnd, inspect.SignButtonPoint, token, out failReason);
                }

                if (triggered)
                {
                    for (int i = 0; i < 3; i++)
                    {
                        SleepCancellable(1400, token);
                        var recheck = RecognitionEngine.InspectIncentivePage(hWnd);
                        if (recheck.Status == IncentivePageStatus.AlreadySignedIn)
                        {
                            Log("✅ 官方任务页补签成功！（" + recheck.Detail + "）");
                            if (openedByUs)
                            {
                                RecognitionEngine.CloseIncentiveTab(hWnd);
                                SleepCancellable(400, token);
                            }
                            SaveOutcome(state, today, CheckResultStatus.Success, "任务页补签成功");
                            FinishWindow(hWnd, postAction);
                            return new CheckResult { Status = CheckResultStatus.Success, Message = "任务页补签成功" };
                        }
                    }
                }

                if (openedByUs) RecognitionEngine.CloseIncentiveTab(hWnd);
                return Pending(state, today, "已在官方任务页尝试补签，请抽空确认");
            }

            if (openedByUs) RecognitionEngine.CloseIncentiveTab(hWnd);
            return null;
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
