using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace DailyCheckIn
{
    public static class NativeWin32
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
            public int Width { get { return Right - Left; } }
            public int Height { get { return Bottom - Top; } }
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT
        {
            public uint type;
            public MOUSEINPUT mi;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        private const uint INPUT_MOUSE = 0;
        private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
        private const uint MOUSEEVENTF_LEFTUP = 0x0004;
        private const int SW_RESTORE = 9;
        private const int SW_SHOW = 5;
        private const int SW_MINIMIZE = 6;
        private const uint WM_CLOSE = 0x0010;
        private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
        private const int SM_XVIRTUALSCREEN = 76;
        private const int SM_YVIRTUALSCREEN = 77;
        private const int SM_CXVIRTUALSCREEN = 78;
        private const int SM_CYVIRTUALSCREEN = 79;
        private const byte VK_MENU = 0x12;
        private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
        private const uint KEYEVENTF_KEYUP = 0x0002;
        private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        private static readonly IntPtr HWND_NOTOPMOST = new IntPtr(-2);
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_SHOWWINDOW = 0x0040;

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool BringWindowToTop(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        [DllImport("user32.dll")]
        private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool SetCursorPos(int X, int Y);

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [DllImport("user32.dll")]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr value);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr OpenInputDesktop(uint dwFlags, bool fInherit, uint dwDesiredAccess);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool CloseDesktop(IntPtr hDesktop);

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int nIndex);

        public static void EnableDpiAwareness()
        {
            try
            {
                // DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = -4
                if (!SetProcessDpiAwarenessContext(new IntPtr(-4)))
                {
                    SetProcessDPIAware();
                }
            }
            catch
            {
                try { SetProcessDPIAware(); } catch { }
            }
        }

        public static bool IsDesktopUnlocked()
        {
            try
            {
                // DESKTOP_SWITCHDESKTOP = 0x0100
                IntPtr hDesk = OpenInputDesktop(0, false, 0x0100);
                if (hDesk != IntPtr.Zero)
                {
                    CloseDesktop(hDesk);
                    return true;
                }
                return false;
            }
            catch
            {
                return true;
            }
        }

        public static bool IsNetworkConnected()
        {
            try
            {
                return NetworkInterface.GetIsNetworkAvailable();
            }
            catch
            {
                return true;
            }
        }

        public static IntPtr FindMainWindowByProcessName(string processNameNoExt)
        {
            var pids = new HashSet<uint>();
            try
            {
                foreach (var p in Process.GetProcessesByName(processNameNoExt))
                {
                    pids.Add((uint)p.Id);
                    p.Dispose();
                }
            }
            catch { }

            if (pids.Count == 0) return IntPtr.Zero;

            IntPtr bestHwnd = IntPtr.Zero;
            long bestScore = 0;

            EnumWindows((hWnd, lParam) =>
            {
                uint pid;
                GetWindowThreadProcessId(hWnd, out pid);
                if (!pids.Contains(pid)) return true;

                bool visible = IsWindowVisible(hWnd);
                bool iconic = IsIconic(hWnd);
                if (!visible && !iconic) return true;

                var sb = new StringBuilder(256);
                GetWindowText(hWnd, sb, sb.Capacity);
                string title = sb.ToString();
                bool hasDoubaoTitle = title.IndexOf("豆包", StringComparison.OrdinalIgnoreCase) >= 0
                    || title.IndexOf("Doubao", StringComparison.OrdinalIgnoreCase) >= 0;

                RECT rc;
                if (!GetWindowBounds(hWnd, out rc)) return true;

                // Iconic window has tiny/negative coordinates, still valid candidate if no visible window exists
                if (iconic)
                {
                    if (bestHwnd == IntPtr.Zero && title.Length > 0)
                    {
                        bestHwnd = hWnd;
                        bestScore = hasDoubaoTitle ? 10 : 1;
                    }
                    return true;
                }

                int w = rc.Width;
                int h = rc.Height;
                if (w < 300 || h < 250) return true;

                // Strongly prefer the real main window titled "豆包" over unnamed helper Chrome_WidgetWin_0 windows
                long score = (long)w * h + (hasDoubaoTitle ? 100000000L : 0L);
                if (score > bestScore)
                {
                    bestScore = score;
                    bestHwnd = hWnd;
                }
                return true;
            }, IntPtr.Zero);

            return bestHwnd;
        }

        public static List<IntPtr> FindVisibleWindowsOfSameProcessName(string processNameNoExt, IntPtr primaryHwnd)
        {
            var result = new List<IntPtr>();
            var pids = new HashSet<uint>();
            try
            {
                foreach (var p in Process.GetProcessesByName(processNameNoExt))
                {
                    pids.Add((uint)p.Id);
                    p.Dispose();
                }
            }
            catch { }

            // Put popup/secondary windows first (menus often live in separate top-level popup HWNDs), then primaryHwnd
            EnumWindows((hWnd, lParam) =>
            {
                if (hWnd == primaryHwnd) return true;
                uint pid;
                GetWindowThreadProcessId(hWnd, out pid);
                if (!pids.Contains(pid) || !IsWindowVisible(hWnd)) return true;
                RECT rc;
                if (GetWindowBounds(hWnd, out rc) && rc.Width >= 80 && rc.Height >= 60)
                {
                    result.Add(hWnd);
                }
                return true;
            }, IntPtr.Zero);

            if (primaryHwnd != IntPtr.Zero) result.Add(primaryHwnd);
            return result;
        }

        public static bool GetWindowBounds(IntPtr hWnd, out RECT rect)
        {
            try
            {
                if (DwmGetWindowAttribute(hWnd, DWMWA_EXTENDED_FRAME_BOUNDS, out rect, Marshal.SizeOf(typeof(RECT))) == 0)
                {
                    if (rect.Width > 0 && rect.Height > 0) return true;
                }
            }
            catch { }
            return GetWindowRect(hWnd, out rect);
        }

        public static void BringToFront(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero) return;
            try
            {
                if (IsIconic(hWnd))
                {
                    ShowWindow(hWnd, SW_RESTORE);
                }
                else
                {
                    ShowWindow(hWnd, SW_SHOW);
                }

                IntPtr fg = GetForegroundWindow();
                uint curTid = GetCurrentThreadId();
                uint fgTid = 0;
                if (fg != IntPtr.Zero)
                {
                    uint fgPid;
                    fgTid = GetWindowThreadProcessId(fg, out fgPid);
                }

                bool attached = false;
                if (fgTid != 0 && fgTid != curTid)
                {
                    attached = AttachThreadInput(curTid, fgTid, true);
                }
                try
                {
                    // Bypass Windows background foreground lock reliably when launched silently from tray
                    if (GetForegroundWindow() != hWnd)
                    {
                        keybd_event(VK_MENU, 0, KEYEVENTF_EXTENDEDKEY, UIntPtr.Zero);
                        keybd_event(VK_MENU, 0, KEYEVENTF_EXTENDEDKEY | KEYEVENTF_KEYUP, UIntPtr.Zero);
                    }
                    SetWindowPos(hWnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
                    SetWindowPos(hWnd, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
                    BringWindowToTop(hWnd);
                    SetForegroundWindow(hWnd);
                }
                finally
                {
                    if (attached) AttachThreadInput(curTid, fgTid, false);
                }
            }
            catch { }
        }

        public static void ApplyPostAction(IntPtr hWnd, PostActionMode mode)
        {
            if (hWnd == IntPtr.Zero) return;
            try
            {
                if (mode == PostActionMode.Minimize)
                {
                    ShowWindow(hWnd, SW_MINIMIZE);
                }
                else if (mode == PostActionMode.CloseWindow)
                {
                    PostMessage(hWnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                }
            }
            catch { }
        }

        public static Bitmap CaptureScreenRegion(Rectangle rect)
        {
            int vx = GetSystemMetrics(SM_XVIRTUALSCREEN);
            int vy = GetSystemMetrics(SM_YVIRTUALSCREEN);
            int vw = GetSystemMetrics(SM_CXVIRTUALSCREEN);
            int vh = GetSystemMetrics(SM_CYVIRTUALSCREEN);

            int left = Math.Max(rect.Left, vx);
            int top = Math.Max(rect.Top, vy);
            int right = Math.Min(rect.Right, vx + vw);
            int bottom = Math.Min(rect.Bottom, vy + vh);

            int width = right - left;
            int height = bottom - top;
            if (width <= 10 || height <= 10) return null;

            var bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.CopyFromScreen(left, top, 0, 0, new Size(width, height), CopyPixelOperation.SourceCopy);
            }
            return bmp;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr WindowFromPoint(POINT point);

        [DllImport("user32.dll")]
        private static extern IntPtr GetAncestor(IntPtr hWnd, uint flags);

        public static bool IsWindowReadyForAction(IntPtr hWnd, out RECT bounds)
        {
            bounds = new RECT();
            if (hWnd == IntPtr.Zero || !IsDesktopUnlocked() || !IsWindowVisible(hWnd) || IsIconic(hWnd))
                return false;
            return GetWindowBounds(hWnd, out bounds) && bounds.Width >= 200 && bounds.Height >= 200;
        }

        /// <summary>
        /// Gently waits up to maxWaitMs for the mouse to pause briefly (tolerate <= 8px sensor jitter).
        /// Never aborts check-in just because the user is moving the mouse; returns false only on cancellation.
        /// </summary>
        public static bool WaitForBriefMousePause(int maxWaitMs, CancellationToken token)
        {
            POINT prev;
            if (!GetCursorPos(out prev)) return !token.IsCancellationRequested;
            var total = Stopwatch.StartNew();
            var stable = Stopwatch.StartNew();
            while (total.ElapsedMilliseconds < maxWaitMs)
            {
                if (token.WaitHandle.WaitOne(100)) return false;
                POINT cur;
                if (!GetCursorPos(out cur)) return true;
                int dist = Math.Abs(cur.X - prev.X) + Math.Abs(cur.Y - prev.Y);
                if (dist > 8)
                {
                    prev = cur;
                    stable.Restart();
                }
                if (stable.ElapsedMilliseconds >= 350) return true;
            }
            // Proceed anyway after brief wait so moving the mouse never prevents check-in
            return !token.IsCancellationRequested;
        }

        public static bool IsSameAppWindow(IntPtr targetHwnd, IntPtr hitHwnd)
        {
            if (hitHwnd == IntPtr.Zero) return false;
            if (hitHwnd == targetHwnd) return true;
            IntPtr hitRoot = GetAncestor(hitHwnd, 2);
            if (hitRoot == targetHwnd) return true;
            IntPtr hitOwner = GetAncestor(hitHwnd, 3);
            if (hitOwner == targetHwnd) return true;

            try
            {
                uint targetPid, hitPid;
                GetWindowThreadProcessId(targetHwnd, out targetPid);
                GetWindowThreadProcessId(hitHwnd, out hitPid);
                if (targetPid == hitPid && targetPid != 0) return true;
                if (targetPid != 0 && hitPid != 0)
                {
                    using (var p1 = Process.GetProcessById((int)targetPid))
                    using (var p2 = Process.GetProcessById((int)hitPid))
                    {
                        return string.Equals(p1.ProcessName, p2.ProcessName, StringComparison.OrdinalIgnoreCase);
                    }
                }
            }
            catch { }
            return false;
        }

        public static string DescribeWindowAt(Point point)
        {
            try
            {
                IntPtr hit = WindowFromPoint(new POINT { X = point.X, Y = point.Y });
                if (hit == IntPtr.Zero) return "无窗口";
                IntPtr root = GetAncestor(hit, 2);
                IntPtr w = root != IntPtr.Zero ? root : hit;
                uint pid;
                GetWindowThreadProcessId(w, out pid);
                string pname = "unknown";
                try { using (var p = Process.GetProcessById((int)pid)) pname = p.ProcessName; } catch { }
                var sb = new StringBuilder(128);
                GetWindowText(w, sb, sb.Capacity);
                return string.Format("{0}[{1}]", pname, sb.ToString());
            }
            catch { return "未知窗口"; }
        }

        public static bool TryClick(IntPtr hWnd, Point point, CancellationToken token, out string failReason)
        {
            return TryClickInternal(hWnd, point, token, true, out failReason);
        }

        /// <summary>
        /// Clicks a point belonging to Doubao (such as an already-open popup menu item) WITHOUT calling
        /// BringToFront / Alt key, because sending Alt or refocusing the main window dismisses popup menus!
        /// </summary>
        public static bool TryClickPopupItem(IntPtr hWnd, Point point, CancellationToken token, out string failReason)
        {
            return TryClickInternal(hWnd, point, token, false, out failReason);
        }

        private static bool TryClickInternal(IntPtr hWnd, Point point, CancellationToken token, bool bringToFrontFirst, out string failReason)
        {
            failReason = "";
            if (token.IsCancellationRequested || !IsDesktopUnlocked())
            {
                failReason = "已取消或锁屏";
                return false;
            }

            RECT bounds;
            if (!IsWindowReadyForAction(hWnd, out bounds))
            {
                failReason = "豆包窗口不可见或已最小化";
                return false;
            }

            POINT orig;
            bool hasOrig = GetCursorPos(out orig);
            POINT target = new POINT { X = point.X, Y = point.Y };

            if (bringToFrontFirst)
            {
                BringToFront(hWnd);
                if (token.WaitHandle.WaitOne(120)) { failReason = "已取消"; return false; }

                if (!IsWindowReadyForAction(hWnd, out bounds))
                {
                    failReason = "豆包窗口已隐藏或最小化";
                    return false;
                }
                if (point.X < bounds.Left || point.X > bounds.Right || point.Y < bounds.Top || point.Y > bounds.Bottom)
                {
                    failReason = string.Format("目标点({0},{1})超出窗口范围({2},{3},{4}x{5})", point.X, point.Y, bounds.Left, bounds.Top, bounds.Width, bounds.Height);
                    return false;
                }
            }

            // Safety check: confirm the target screen point belongs to Doubao (any window/popup of Doubao process)
            IntPtr hitWnd = WindowFromPoint(target);
            if (!IsSameAppWindow(hWnd, hitWnd))
            {
                failReason = "目标点被窗口 " + DescribeWindowAt(point) + " 遮挡";
                return false;
            }

            if (!SetCursorPos(point.X, point.Y))
            {
                failReason = "移动鼠标失败";
                return false;
            }
            try
            {
                if (token.WaitHandle.WaitOne(50)) { failReason = "已取消"; return false; }
                if (!IsDesktopUnlocked()) { failReason = "系统已锁屏"; return false; }

                SetCursorPos(point.X, point.Y);

                var inputs = new INPUT[2];
                inputs[0].type = INPUT_MOUSE;
                inputs[0].mi.dwFlags = MOUSEEVENTF_LEFTDOWN;
                inputs[1].type = INPUT_MOUSE;
                inputs[1].mi.dwFlags = MOUSEEVENTF_LEFTUP;
                bool ok = SendInput(2, inputs, Marshal.SizeOf(typeof(INPUT))) == 2;
                if (!ok) failReason = "SendInput 发送点击失败";
                return ok;
            }
            finally
            {
                Thread.Sleep(50);
                if (hasOrig)
                {
                    POINT cur;
                    if (GetCursorPos(out cur) && Math.Abs(cur.X - point.X) <= 30 && Math.Abs(cur.Y - point.Y) <= 30)
                    {
                        SetCursorPos(orig.X, orig.Y);
                    }
                }
            }
        }
    }
}
