using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Automation;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace DailyCheckIn
{
    public class OcrTextHit
    {
        public string Text { get; set; }
        public RectangleF Bounds { get; set; }
        public Point Center
        {
            get
            {
                return new Point(
                    (int)Math.Round(Bounds.X + Bounds.Width / 2f),
                    (int)Math.Round(Bounds.Y + Bounds.Height / 2f));
            }
        }
    }

    public enum DetectionOutcome
    {
        FoundButton,
        AlreadySignedIn,
        NotFound
    }

    public class DetectionResult
    {
        public DetectionOutcome Outcome { get; set; }
        public Point ScreenClickPoint { get; set; }
        public string Source { get; set; }
        public string Detail { get; set; }
        public AutomationElement UiaElement { get; set; }
        public bool UiReady { get; set; }
    }

    public enum IncentivePageStatus
    {
        NotLoaded,
        AlreadySignedIn,
        NeedsCheckIn
    }

    public class IncentiveCheckResult
    {
        public IncentivePageStatus Status { get; set; }
        public AutomationElement SignButton { get; set; }
        public Point SignButtonPoint { get; set; }
        public string Detail { get; set; }
    }

    public static class RecognitionEngine
    {
        private static OcrEngine _ocrEngine;
        private static readonly object _ocrLock = new object();

        private static OcrEngine GetOcrEngine()
        {
            lock (_ocrLock)
            {
                if (_ocrEngine == null)
                {
                    try
                    {
                        _ocrEngine = OcrEngine.TryCreateFromLanguage(new Language("zh-Hans-CN"));
                    }
                    catch { }
                    if (_ocrEngine == null)
                    {
                        try
                        {
                            _ocrEngine = OcrEngine.TryCreateFromUserProfileLanguages();
                        }
                        catch { }
                    }
                }
                return _ocrEngine;
            }
        }

        public static bool IsOcrAvailable()
        {
            return GetOcrEngine() != null;
        }

        public static Rectangle ComputeBottomLeftRoi(NativeWin32.RECT winRect)
        {
            int roiW = Math.Min(winRect.Width, Math.Max(420, (int)(winRect.Width * 0.42)));
            int roiH = Math.Min(winRect.Height, Math.Max(400, (int)(winRect.Height * 0.48)));
            return new Rectangle(winRect.Left, winRect.Bottom - roiH, roiW, roiH);
        }

        public static DetectionResult DetectDoubao(IntPtr hWnd, NativeWin32.RECT winRect)
        {
            // 1. Try UI Automation first (fast, DPI/theme independent)
            var uiaRes = TryDetectDoubaoByUia(hWnd, winRect);
            if (uiaRes.Outcome != DetectionOutcome.NotFound)
            {
                return uiaRes;
            }

            // 2. Fallback to Dual-Channel Enhanced Windows Native OCR on Bottom-Left ROI
            Rectangle roi = ComputeBottomLeftRoi(winRect);
            using (var bmp = NativeWin32.CaptureScreenRegion(roi))
            {
                if (bmp == null)
                {
                    return new DetectionResult { Outcome = DetectionOutcome.NotFound, Detail = "截图区域无效" };
                }
                var localRes = AnalyzeDoubaoBitmap(bmp);
                if (uiaRes.UiReady) localRes.UiReady = true;
                if (localRes.Outcome == DetectionOutcome.FoundButton)
                {
                    localRes.ScreenClickPoint = new Point(
                        roi.Left + localRes.ScreenClickPoint.X,
                        roi.Top + localRes.ScreenClickPoint.Y);
                }
                return localRes;
            }
        }

        public static DetectionResult AnalyzeDoubaoBitmap(Bitmap bmp)
        {
            var normalHits = RunOcrChannelNormal(bmp, 3);
            var buttonHits = RunOcrChannelButton(bmp, 3);

            bool uiReady = false;
            foreach (var h in normalHits)
            {
                if (IsDoubaoUiReadyText(h.Text))
                {
                    uiReady = true;
                    break;
                }
            }

            // Check if already signed in
            foreach (var h in Concat(normalHits, buttonHits))
            {
                if (IsDoubaoAlreadySignedText(h.Text))
                {
                    return new DetectionResult
                    {
                        Outcome = DetectionOutcome.AlreadySignedIn,
                        Source = "OCR",
                        Detail = "检测到已签到状态(" + h.Text + ")",
                        UiReady = true
                    };
                }
            }

            // Find anchor card ("今日签到" / "200额度" / "额度可用于")
            OcrTextHit cardAnchor = null;
            foreach (var h in normalHits)
            {
                if (IsDoubaoCardText(h.Text))
                {
                    cardAnchor = h;
                    uiReady = true;
                    break;
                }
            }

            // Prefer button channel hit ("立即签到" / fuzzy)
            OcrTextHit bestBtn = FindBestMatch(buttonHits, IsDoubaoButtonText, cardAnchor);
            if (bestBtn == null)
            {
                bestBtn = FindBestMatch(normalHits, IsDoubaoButtonText, cardAnchor);
            }

            if (bestBtn != null)
            {
                return new DetectionResult
                {
                    Outcome = DetectionOutcome.FoundButton,
                    ScreenClickPoint = bestBtn.Center,
                    Source = "OCR-按钮通道",
                    Detail = "识别到按钮[" + bestBtn.Text + "]" + (cardAnchor != null ? "，卡片[" + cardAnchor.Text + "]" : ""),
                    UiReady = true
                };
            }

            return new DetectionResult
            {
                Outcome = DetectionOutcome.NotFound,
                Source = "OCR",
                Detail = cardAnchor != null
                    ? "看到卡片[" + cardAnchor.Text + "]但未识别到签到按钮"
                    : (uiReady ? "豆包界面已加载，等待签到卡片弹出" : "豆包页面仍在加载中"),
                UiReady = uiReady
            };
        }

        public static bool TryInvokeUiaElement(AutomationElement element)
        {
            if (element == null) return false;
            try
            {
                // Try invoking the matched element itself or its immediate Button parent
                AutomationElement cur = element;
                for (int depth = 0; depth < 3 && cur != null; depth++)
                {
                    object patternObj;
                    if (cur.TryGetCurrentPattern(InvokePattern.Pattern, out patternObj))
                    {
                        var inv = patternObj as InvokePattern;
                        if (inv != null)
                        {
                            inv.Invoke();
                            return true;
                        }
                    }
                    cur = TreeWalker.ControlViewWalker.GetParent(cur);
                }
            }
            catch { }
            return false;
        }

        /// <summary>
        /// Checks if the "免费用豆包工作" tab/document is already open and reads the authoritative
        /// server-backed status of the "每日签到" task row directly from UIA DOM.
        /// </summary>
        public static IncentiveCheckResult InspectIncentivePage(IntPtr hWnd)
        {
            try
            {
                var root = AutomationElement.FromHandle(hWnd);
                if (root == null) return new IncentiveCheckResult { Status = IncentivePageStatus.NotLoaded };

                var all = root.FindAll(TreeScope.Descendants, Condition.TrueCondition);
                if (all == null || all.Count == 0)
                    return new IncentiveCheckResult { Status = IncentivePageStatus.NotLoaded };

                AutomationElement dailySignLabel = null;
                System.Windows.Rect dailyRect = System.Windows.Rect.Empty;
                bool sawIncentiveDoc = false;

                // Direct fast lookup for "每日签到" anywhere in the tree (never truncated by chat history length!)
                try
                {
                    var dailyCond = new PropertyCondition(AutomationElement.NameProperty, "每日签到");
                    var foundDaily = root.FindFirst(TreeScope.Descendants, dailyCond);
                    if (foundDaily != null)
                    {
                        var r = foundDaily.Current.BoundingRectangle;
                        if (!r.IsEmpty)
                        {
                            dailySignLabel = foundDaily;
                            dailyRect = r;
                            sawIncentiveDoc = true;
                        }
                    }
                }
                catch { }

                var buttons = new List<Tuple<AutomationElement, string, bool, System.Windows.Rect>>();
                var btnCond = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button);
                var btnEls = root.FindAll(TreeScope.Descendants, btnCond);
                if (btnEls != null)
                {
                    for (int i = 0; i < btnEls.Count; i++)
                    {
                        AutomationElement el = null;
                        try { el = btnEls[i]; } catch { continue; }
                        if (el == null) continue;
                        try
                        {
                            string name = CleanText(el.Current.Name);
                            var rect = el.Current.BoundingRectangle;
                            bool enabled = el.Current.IsEnabled;
                            if (!string.IsNullOrEmpty(name) && !rect.IsEmpty && rect.Width > 10 && rect.Height > 10)
                            {
                                buttons.Add(Tuple.Create(el, name, enabled, rect));
                            }
                        }
                        catch { }
                    }
                }

                if (dailySignLabel == null)
                {
                    return new IncentiveCheckResult
                    {
                        Status = IncentivePageStatus.NotLoaded,
                        Detail = sawIncentiveDoc ? "任务页已打开，等待「每日签到」条目加载..." : "尚未打开「免费用豆包工作」页面"
                    };
                }

                // Inspect buttons on the exact same horizontal row as "每日签到" (to its right, within +-55px Y)
                foreach (var b in buttons)
                {
                    var r = b.Item4;
                    double dy = Math.Abs((r.Top + r.Height / 2.0) - (dailyRect.Top + dailyRect.Height / 2.0));
                    if (dy <= 55 && r.Left > dailyRect.Left + 80)
                    {
                        string btnName = b.Item2;
                        bool isEnabled = b.Item3;
                        if (IsDoubaoAlreadySignedText(btnName) || btnName.Contains("已完成") || !isEnabled)
                        {
                            return new IncentiveCheckResult
                            {
                                Status = IncentivePageStatus.AlreadySignedIn,
                                Detail = "官方任务页确认「每日签到」状态为[" + btnName + "]"
                            };
                        }
                        if (btnName.Contains("签到") || btnName.Contains("领") || btnName.Contains("去完成"))
                        {
                            return new IncentiveCheckResult
                            {
                                Status = IncentivePageStatus.NeedsCheckIn,
                                SignButton = b.Item1,
                                SignButtonPoint = new Point((int)Math.Round(r.Left + r.Width / 2.0), (int)Math.Round(r.Top + r.Height / 2.0)),
                                Detail = "官方任务页发现可点击按钮[" + btnName + "]"
                            };
                        }
                    }
                }

                // Verified on real Doubao DOM: when "每日签到" is completed today, Doubao renders
                // [Text] "每日签到" + [Text] "+200 额度" with NO actionable button on that row.
                return new IncentiveCheckResult
                {
                    Status = IncentivePageStatus.AlreadySignedIn,
                    Detail = "官方「免费用豆包工作」任务页确认：今日「每日签到」已完成"
                };
            }
            catch
            {
                return new IncentiveCheckResult { Status = IncentivePageStatus.NotLoaded };
            }
        }

        /// <summary>
        /// Locates the bottom-left user profile button (next to the Settings gear, independent of user nickname).
        /// </summary>
        public static AutomationElement FindBottomLeftProfileButton(IntPtr hWnd, NativeWin32.RECT winRect, out Point centerPoint)
        {
            centerPoint = Point.Empty;
            try
            {
                var root = AutomationElement.FromHandle(hWnd);
                if (root == null) return null;

                var cond = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button);
                var buttons = root.FindAll(TreeScope.Descendants, cond);
                if (buttons == null) return null;

                AutomationElement best = null;
                double bestScore = -1;

                for (int i = 0; i < buttons.Count; i++)
                {
                    AutomationElement el = null;
                    try { el = buttons[i]; } catch { continue; }
                    if (el == null) continue;

                    string name = "";
                    System.Windows.Rect r;
                    try
                    {
                        name = CleanText(el.Current.Name);
                        r = el.Current.BoundingRectangle;
                    }
                    catch { continue; }

                    if (r.IsEmpty || r.Width < 90 || r.Height < 28 || r.Height > 85) continue;
                    // Must sit at the very bottom-left of the Doubao window
                    if (r.Left < winRect.Left - 5 || r.Left > winRect.Left + 260) continue;
                    if (r.Bottom < winRect.Bottom - 95 || r.Top > winRect.Bottom) continue;
                    if (name == "设置" || IsDoubaoButtonText(name)) continue;

                    double score = r.Top + (name.Contains("免费体验") || name.Contains("会员") || name.Contains("专业版") ? 1000 : 0);
                    if (score > bestScore)
                    {
                        bestScore = score;
                        best = el;
                        centerPoint = new Point((int)Math.Round(r.Left + r.Width / 2.0), (int)Math.Round(r.Top + r.Height / 2.0));
                    }
                }
                return best;
            }
            catch { return null; }
        }

        /// <summary>
        /// Searches the main Doubao window and any visible popup windows owned by Doubao for a menu item by text.
        /// Uses native UIA PropertyCondition first so React Portal menus appended at the end of DOM are NEVER truncated!
        /// </summary>
        public static AutomationElement FindMenuItemInDoubao(IntPtr mainHwnd, string[] keywords, out Point centerPoint)
        {
            centerPoint = Point.Empty;
            var candidateHwnds = NativeWin32.FindVisibleWindowsOfSameProcessName("Doubao", mainHwnd);
            foreach (var h in candidateHwnds)
            {
                try
                {
                    var root = AutomationElement.FromHandle(h);
                    if (root == null) continue;

                    // 1. Fast exact C++ UIA lookup (searches full tree without any count truncation)
                    foreach (var kw in keywords)
                    {
                        var exactCond = new PropertyCondition(AutomationElement.NameProperty, kw);
                        var matches = root.FindAll(TreeScope.Descendants, exactCond);
                        if (matches != null)
                        {
                            // Search from back to front so freshly appended React Portal popup menu wins over older elements
                            for (int i = matches.Count - 1; i >= 0; i--)
                            {
                                try
                                {
                                    var el = matches[i];
                                    var r = el.Current.BoundingRectangle;
                                    if (!r.IsEmpty && r.Width >= 20 && r.Height >= 12)
                                    {
                                        centerPoint = new Point((int)Math.Round(r.Left + r.Width / 2.0), (int)Math.Round(r.Top + r.Height / 2.0));
                                        return el;
                                    }
                                }
                                catch { }
                            }
                        }
                    }

                    // 2. Fallback: scan menu items / buttons / text from the END of the tree (where React Portals mount)
                    var typeCond = new OrCondition(
                        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem),
                        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text));
                    var all = root.FindAll(TreeScope.Descendants, typeCond);
                    if (all == null) continue;

                    for (int i = all.Count - 1; i >= 0; i--)
                    {
                        AutomationElement el = null;
                        try { el = all[i]; } catch { continue; }
                        if (el == null) continue;

                        string name = "";
                        System.Windows.Rect r;
                        try
                        {
                            name = CleanText(el.Current.Name);
                            if (string.IsNullOrEmpty(name)) continue;
                            r = el.Current.BoundingRectangle;
                        }
                        catch { continue; }

                        if (r.IsEmpty || r.Width < 20 || r.Height < 12) continue;
                        if (name.Contains("关闭标签页")) continue;

                        foreach (var kw in keywords)
                        {
                            if (name == kw || (name.Contains(kw) && name.Length <= kw.Length + 6))
                            {
                                centerPoint = new Point((int)Math.Round(r.Left + r.Width / 2.0), (int)Math.Round(r.Top + r.Height / 2.0));
                                return el;
                            }
                        }
                    }
                }
                catch { }
            }
            return null;
        }

        /// <summary>
        /// Closes the temporary "免费用豆包工作" tab cleanly via its UIA close button.
        /// </summary>
        public static bool CloseIncentiveTab(IntPtr hWnd)
        {
            try
            {
                var root = AutomationElement.FromHandle(hWnd);
                if (root == null) return false;
                var cond = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button);
                var buttons = root.FindAll(TreeScope.Descendants, cond);
                if (buttons == null) return false;

                for (int i = buttons.Count - 1; i >= 0; i--)
                {
                    AutomationElement el = null;
                    try { el = buttons[i]; } catch { continue; }
                    if (el == null) continue;

                    string name = "";
                    try { name = CleanText(el.Current.Name); } catch { continue; }
                    if (name.Contains("关闭标签页") && (name.Contains("免费用豆包") || name.Contains("豆包工作")))
                    {
                        return TryInvokeUiaElement(el);
                    }
                }
            }
            catch { }
            return false;
        }

        private static DetectionResult TryDetectDoubaoByUia(IntPtr hWnd, NativeWin32.RECT winRect)
        {
            try
            {
                var root = AutomationElement.FromHandle(hWnd);
                if (root == null) return new DetectionResult { Outcome = DetectionOutcome.NotFound };

                Rectangle roi = ComputeBottomLeftRoi(winRect);
                var condition = new OrCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text));

                var elements = root.FindAll(TreeScope.Descendants, condition);
                if (elements == null || elements.Count == 0)
                    return new DetectionResult { Outcome = DetectionOutcome.NotFound, UiReady = false };

                bool uiReady = elements.Count >= 12;
                int limit = Math.Min(elements.Count, 400);
                for (int i = 0; i < limit; i++)
                {
                    AutomationElement el = null;
                    try { el = elements[i]; } catch { continue; }
                    if (el == null) continue;

                    string name = "";
                    System.Windows.Rect rect;
                    try
                    {
                        name = CleanText(el.Current.Name);
                        if (string.IsNullOrEmpty(name)) continue;
                        if (!uiReady && IsDoubaoUiReadyText(name)) uiReady = true;
                        rect = el.Current.BoundingRectangle;
                    }
                    catch { continue; }

                    if (rect.IsEmpty || rect.Width <= 4 || rect.Height <= 4) continue;
                    int cx = (int)Math.Round(rect.Left + rect.Width / 2.0);
                    int cy = (int)Math.Round(rect.Top + rect.Height / 2.0);
                    if (!roi.Contains(cx, cy)) continue;

                    if (IsDoubaoAlreadySignedText(name))
                    {
                        return new DetectionResult
                        {
                            Outcome = DetectionOutcome.AlreadySignedIn,
                            Source = "UIA",
                            Detail = "UIA检测到[" + name + "]",
                            UiReady = true
                        };
                    }
                    if (IsDoubaoButtonText(name))
                    {
                        return new DetectionResult
                        {
                            Outcome = DetectionOutcome.FoundButton,
                            ScreenClickPoint = new Point(cx, cy),
                            Source = "UIA",
                            Detail = "UIA定位到按钮[" + name + "]",
                            UiaElement = el,
                            UiReady = true
                        };
                    }
                }
                return new DetectionResult { Outcome = DetectionOutcome.NotFound, UiReady = uiReady };
            }
            catch { }

            return new DetectionResult { Outcome = DetectionOutcome.NotFound, UiReady = false };
        }

        private static List<OcrTextHit> RunOcrChannelNormal(Bitmap src, int scale)
        {
            using (var prepared = PrepareNormalImage(src, scale))
            {
                return RecognizeBitmap(prepared, scale);
            }
        }

        private static List<OcrTextHit> RunOcrChannelButton(Bitmap src, int scale)
        {
            using (var prepared = PrepareButtonExtractImage(src, scale))
            {
                return RecognizeBitmap(prepared, scale);
            }
        }

        private static Bitmap PrepareNormalImage(Bitmap src, int scale)
        {
            var scaled = new Bitmap(src.Width * scale, src.Height * scale, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(scaled))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(src, 0, 0, scaled.Width, scaled.Height);
            }

            // Auto-invert if user is in Dark Mode (average luminance < 115) so light text becomes dark on white
            var rect = new Rectangle(0, 0, scaled.Width, scaled.Height);
            var data = scaled.LockBits(rect, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            try
            {
                int bytes = Math.Abs(data.Stride) * scaled.Height;
                byte[] buf = new byte[bytes];
                Marshal.Copy(data.Scan0, buf, 0, bytes);

                long totalLuma = 0;
                int sampleCount = 0;
                for (int i = 0; i < bytes; i += 16)
                {
                    int b = buf[i], g = buf[i + 1], r = buf[i + 2];
                    totalLuma += (299 * r + 587 * g + 114 * b) / 1000;
                    sampleCount++;
                }

                if (sampleCount > 0 && (totalLuma / sampleCount) < 115)
                {
                    for (int i = 0; i < bytes; i += 4)
                    {
                        buf[i] = (byte)(255 - buf[i]);
                        buf[i + 1] = (byte)(255 - buf[i + 1]);
                        buf[i + 2] = (byte)(255 - buf[i + 2]);
                    }
                    Marshal.Copy(buf, 0, data.Scan0, bytes);
                }
            }
            finally
            {
                scaled.UnlockBits(data);
            }

            return scaled;
        }

        private static Bitmap PrepareButtonExtractImage(Bitmap orig, int scale)
        {
            int w = orig.Width * scale;
            int h = orig.Height * scale;
            var scaled = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(scaled))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(orig, 0, 0, w, h);
            }

            var rect = new Rectangle(0, 0, w, h);
            var data = scaled.LockBits(rect, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            try
            {
                int stride = data.Stride;
                int bytes = Math.Abs(stride) * h;
                byte[] buf = new byte[bytes];
                Marshal.Copy(data.Scan0, buf, 0, bytes);

                byte[] luma = new byte[w * h];
                byte[] sat = new byte[w * h];
                bool[] darkBg = new bool[w * h];

                for (int y = 0; y < h; y++)
                {
                    int rowOffset = y * stride;
                    int idxRow = y * w;
                    for (int x = 0; x < w; x++)
                    {
                        int p = rowOffset + x * 4;
                        int b = buf[p], g = buf[p + 1], r = buf[p + 2];
                        int l = (299 * r + 587 * g + 114 * b) / 1000;
                        int maxC = r > g ? (r > b ? r : b) : (g > b ? g : b);
                        int minC = r < g ? (r < b ? r : b) : (g < b ? g : b);
                        int s = maxC - minC;

                        int idx = idxRow + x;
                        luma[idx] = (byte)l;
                        sat[idx] = (byte)s;
                        if (l < 130 || s > 85) darkBg[idx] = true;
                    }
                }

                int radius = 10 * scale;
                for (int y = 0; y < h; y++)
                {
                    int rowOffset = y * stride;
                    int idxRow = y * w;
                    for (int x = 0; x < w; x++)
                    {
                        int idx = idxRow + x;
                        bool insideBtn = darkBg[idx];
                        if (!insideBtn)
                        {
                            bool hasL = false, hasR = false, hasU = false, hasD = false;
                            for (int d = 2; d <= radius; d += 2)
                            {
                                if (!hasL && x - d >= 0 && darkBg[idx - d]) hasL = true;
                                if (!hasR && x + d < w && darkBg[idx + d]) hasR = true;
                                if (!hasU && y - d >= 0 && darkBg[idx - d * w]) hasU = true;
                                if (!hasD && y + d < h && darkBg[idx + d * w]) hasD = true;
                                if ((hasL && hasR) || (hasU && hasD))
                                {
                                    insideBtn = true;
                                    break;
                                }
                            }
                        }

                        byte outVal = 255;
                        if (insideBtn)
                        {
                            int whiteness = luma[idx] - sat[idx];
                            int gv = (int)((230 - whiteness) * 255.0 / 140.0);
                            if (gv < 0) gv = 0;
                            if (gv > 255) gv = 255;
                            outVal = (byte)gv;
                        }

                        int p = rowOffset + x * 4;
                        buf[p] = outVal;
                        buf[p + 1] = outVal;
                        buf[p + 2] = outVal;
                        buf[p + 3] = 255;
                    }
                }

                Marshal.Copy(buf, 0, data.Scan0, bytes);
            }
            finally
            {
                scaled.UnlockBits(data);
            }

            return scaled;
        }

        private static List<OcrTextHit> RecognizeBitmap(Bitmap bmp, int scale)
        {
            var results = new List<OcrTextHit>();
            var engine = GetOcrEngine();
            if (engine == null) return results;

            try
            {
                using (var ms = new MemoryStream())
                {
                    bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                    ms.Position = 0;
                    var ocrRes = RecognizeStreamSync(engine, ms);
                    if (ocrRes == null) return results;

                    foreach (var line in ocrRes.Lines)
                    {
                        double minX = double.MaxValue, minY = double.MaxValue;
                        double maxX = 0, maxY = 0;
                        foreach (var w in line.Words)
                        {
                            var r = w.BoundingRect;
                            if (r.X < minX) minX = r.X;
                            if (r.Y < minY) minY = r.Y;
                            if (r.X + r.Width > maxX) maxX = r.X + r.Width;
                            if (r.Y + r.Height > maxY) maxY = r.Y + r.Height;
                        }
                        if (minX >= maxX || minY >= maxY) continue;

                        string clean = CleanText(line.Text);
                        if (string.IsNullOrEmpty(clean)) continue;

                        results.Add(new OcrTextHit
                        {
                            Text = clean,
                            Bounds = new RectangleF(
                                (float)(minX / scale),
                                (float)(minY / scale),
                                (float)((maxX - minX) / scale),
                                (float)((maxY - minY) / scale))
                        });
                    }
                }
            }
            catch { }

            return results;
        }

        private static T WaitOp<T>(Windows.Foundation.IAsyncOperation<T> op)
        {
            using (var ev = new ManualResetEventSlim(false))
            {
                op.Completed = (info, status) => ev.Set();
                if (op.Status == Windows.Foundation.AsyncStatus.Started)
                    ev.Wait(5000);
                return op.GetResults();
            }
        }

        private static OcrResult RecognizeStreamSync(OcrEngine engine, MemoryStream ms)
        {
            byte[] bytes = ms.ToArray();
            using (var ras = new InMemoryRandomAccessStream())
            {
                using (var writer = new DataWriter(ras.GetOutputStreamAt(0)))
                {
                    writer.WriteBytes(bytes);
                    WaitOp(writer.StoreAsync());
                    WaitOp(writer.FlushAsync());
                    writer.DetachStream();
                }
                ras.Seek(0);
                var decoder = WaitOp(BitmapDecoder.CreateAsync(ras));
                using (var sb = WaitOp(decoder.GetSoftwareBitmapAsync()))
                {
                    return WaitOp(engine.RecognizeAsync(sb));
                }
            }
        }

        private static string CleanText(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            return Regex.Replace(text, @"\s+", "").Trim();
        }

        private static bool IsDoubaoUiReadyText(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            return text.Contains("免费体验")
                || text.Contains("新对话")
                || text.Contains("工作台")
                || text.Contains("发消息")
                || text.Contains("新工作任务")
                || text.Contains("最近")
                || text.Contains("今日签到")
                || text.Contains("额度");
        }

        private static bool IsDoubaoAlreadySignedText(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            string status = text.Trim('!', '！', '.', '。');
            return status == "已签到" || status == "今日已签" || status == "今日已签到"
                || status == "今天已签到" || status == "签到成功" || status == "已签到，明日再来";
        }

        private static bool IsDoubaoCardText(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            return text.Contains("今日签到") || text.Contains("签到领") || text.Contains("200额度") || text.Contains("完成工作任务");
        }

        private static bool IsDoubaoButtonText(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            if (text.Contains("已签")) return false;
            if (text.Contains("今日签到")) return false;
            if (text.Contains("立即签到") || text.Contains("马上签到") || text.Contains("点击签到") || text == "签到")
                return true;
            if (text.Contains("立即") && (text.Contains("签") || text.Contains("筌") || text.Contains("到")))
                return true;
            return false;
        }

        private static OcrTextHit FindBestMatch(List<OcrTextHit> hits, Predicate<string> matcher, OcrTextHit anchor)
        {
            OcrTextHit best = null;
            double bestDist = double.MaxValue;
            foreach (var h in hits)
            {
                if (!matcher(h.Text)) continue;
                if (anchor == null) return h;

                double dy = h.Center.Y - anchor.Center.Y;
                double dx = Math.Abs(h.Center.X - anchor.Center.X);
                if (dy < -10 || dy > 220 || dx > 260) continue;

                double dist = dx + dy * 1.5;
                if (dist < bestDist)
                {
                    bestDist = dist;
                    best = h;
                }
            }
            return best;
        }

        private static IEnumerable<OcrTextHit> Concat(List<OcrTextHit> a, List<OcrTextHit> b)
        {
            foreach (var x in a) yield return x;
            foreach (var x in b) yield return x;
        }
    }
}
