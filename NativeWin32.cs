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
            long bestArea = 0;

            EnumWindows((hWnd, lParam) =>
            {
                uint pid;
                GetWindowThreadProcessId(hWnd, out pid);
                if (!pids.Contains(pid)) return true;

                bool visible = IsWindowVisible(hWnd);
                bool iconic = IsIconic(hWnd);
                if (!visible && !iconic) return true;

                RECT rc;
                if (!GetWindowBounds(hWnd, out rc)) return true;

                // Iconic window has tiny/negative coordinates, still valid candidate if no visible window exists
                if (iconic)
                {
                    if (bestHwnd == IntPtr.Zero)
                    {
                        var sb = new StringBuilder(256);
                        GetWindowText(hWnd, sb, sb.Capacity);
                        if (sb.Length > 0) bestHwnd = hWnd;
                    }
                    return true;
                }

                int w = rc.Width;
                int h = rc.Height;
                if (w < 300 || h < 250) return true;

                long area = (long)w * h;
                if (area > bestArea)
                {
                    bestArea = area;
                    bestHwnd = hWnd;
                }
                return true;
            }, IntPtr.Zero);

            return bestHwnd;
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

        public static bool TryClick(IntPtr hWnd, Point point, CancellationToken token)
        {
            if (token.IsCancellationRequested || !IsDesktopUnlocked()) return false;

            RECT bounds;
            if (!IsWindowReadyForAction(hWnd, out bounds)) return false;

            POINT orig;
            bool hasOrig = GetCursorPos(out orig);
            POINT target = new POINT { X = point.X, Y = point.Y };

            BringToFront(hWnd);
            if (token.WaitHandle.WaitOne(80)) return false;

            if (!IsWindowReadyForAction(hWnd, out bounds)) return false;
            if (point.X < bounds.Left || point.X > bounds.Right || point.Y < bounds.Top || point.Y > bounds.Bottom)
                return false;

            // Safety check: confirm the target screen point belongs to Doubao window (not another popup covering it)
            IntPtr hitWnd = WindowFromPoint(target);
            IntPtr hitRoot = hitWnd != IntPtr.Zero ? GetAncestor(hitWnd, 2) : IntPtr.Zero;
            if (hitRoot != hWnd && hitWnd != hWnd)
                return false;

            if (!SetCursorPos(point.X, point.Y)) return false;
            try
            {
                if (token.WaitHandle.WaitOne(50)) return false;
                if (!IsDesktopUnlocked()) return false;

                // Ensure cursor is right on target right before clicking (in case user moved mouse during those 50ms)
                SetCursorPos(point.X, point.Y);

                var inputs = new INPUT[2];
                inputs[0].type = INPUT_MOUSE;
                inputs[0].mi.dwFlags = MOUSEEVENTF_LEFTDOWN;
                inputs[1].type = INPUT_MOUSE;
                inputs[1].mi.dwFlags = MOUSEEVENTF_LEFTUP;
                return SendInput(2, inputs, Marshal.SizeOf(typeof(INPUT))) == 2;
            }
            finally
            {
                Thread.Sleep(50);
                if (hasOrig)
                {
                    // Restore user's cursor gently only if cursor is still near the button (didn't yank away)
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
