using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Interop.UIAutomationClient;

namespace AppGroup {
    /// <summary>
    /// Draws notification badges as tiny click-through, always-on-top windows
    /// sitting on the top-right corner of the pinned group buttons on the taskbar.
    ///
    /// Windows 11 does not reliably repaint a pinned shortcut when its icon changes, so instead
    /// of editing the pinned .lnk we find each group's taskbar button with UI Automation and
    /// float the badge over it. The pinned shortcuts themselves are never touched.
    /// </summary>
    internal sealed class TaskbarBadgeOverlay {
        private const int TickMs = 400;
        private const string ButtonClass = "Taskbar.TaskListButtonAutomationPeer";

        private readonly object _lock = new object();
        private Dictionary<string, int> _desired = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase); // pinned .lnk name -> count
        private Thread _thread;
        private uint _threadId;
        private volatile bool _stopping;

        private sealed class Badge {
            public IntPtr Hwnd;
            public int Count;
            public int Diameter;
            public int X, Y;
            public bool Visible;
        }
        private readonly Dictionary<string, Badge> _badges = new Dictionary<string, Badge>(StringComparer.OrdinalIgnoreCase); // key: trayHwnd|lnkName

        private CUIAutomation8 _uia;
        private bool _loggedNoButtons;
        private Native.WndProc _wndProc;
        private Native.WinEventProc _winEventProc;
        private IntPtr _hook;
        private ushort _classAtom;

        public void Start() {
            if (_thread != null) return;
            _thread = new Thread(ThreadMain) { IsBackground = true, Name = "TaskbarBadgeOverlay" };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
        }

        public void Stop() {
            _stopping = true;
            if (_threadId != 0) Native.PostThreadMessage(_threadId, Native.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            _thread?.Join(2000);
        }

        /// <summary>Set the badge counts, keyed by the pinned shortcut's file name without extension.</summary>
        public void Update(Dictionary<string, int> countsByPinName) {
            lock (_lock) _desired = new Dictionary<string, int>(countsByPinName, StringComparer.OrdinalIgnoreCase);
            if (_threadId != 0) Native.PostThreadMessage(_threadId, Native.WM_APP_REFRESH, IntPtr.Zero, IntPtr.Zero);
        }

        // ---------------- thread ----------------

        private void ThreadMain() {
            try {
                Native.SetThreadDpiAwarenessContext(new IntPtr(-4)); // PER_MONITOR_AWARE_V2: physical pixels everywhere
                _threadId = Native.GetCurrentThreadId();
                RegisterWindowClass();
                try { _uia = new CUIAutomation8(); }
                catch (Exception ex) { NotificationBadgeManager.Log("UI Automation unavailable: " + ex.Message); }

                // Re-assert z-order as soon as focus changes (clicking the taskbar can raise it over us).
                _winEventProc = (h, e, hwnd, o, c, t, ms) => Reassert();
                _hook = Native.SetWinEventHook(Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND, IntPtr.Zero,
                                               _winEventProc, 0, 0, Native.WINEVENT_OUTOFCONTEXT);
                Native.SetTimer(IntPtr.Zero, IntPtr.Zero, TickMs, IntPtr.Zero);

                while (!_stopping && Native.GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0) {
                    if (msg.hwnd == IntPtr.Zero && (msg.message == Native.WM_TIMER || msg.message == Native.WM_APP_REFRESH)) {
                        try { Refresh(); } catch (Exception ex) { NotificationBadgeManager.Log("Overlay refresh error: " + ex.Message); }
                        continue;
                    }
                    Native.TranslateMessage(ref msg);
                    Native.DispatchMessage(ref msg);
                }
            }
            catch (Exception ex) {
                NotificationBadgeManager.Log("Overlay thread error: " + ex);
            }
            finally {
                foreach (var b in _badges.Values) if (b.Hwnd != IntPtr.Zero) Native.DestroyWindow(b.Hwnd);
                _badges.Clear();
                if (_hook != IntPtr.Zero) Native.UnhookWinEvent(_hook);
            }
        }

        private void RegisterWindowClass() {
            _wndProc = (h, m, w, l) => m == Native.WM_NCHITTEST ? new IntPtr(-1) /*HTTRANSPARENT*/ : Native.DefWindowProc(h, m, w, l);
            var wc = new Native.WNDCLASSEX {
                cbSize = (uint)Marshal.SizeOf<Native.WNDCLASSEX>(),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
                hInstance = Native.GetModuleHandle(null),
                lpszClassName = "AppGroupNotificationBadge"
            };
            _classAtom = Native.RegisterClassEx(ref wc);
        }

        private IntPtr CreateBadgeWindow() {
            const uint exStyle = Native.WS_EX_LAYERED | Native.WS_EX_TRANSPARENT | Native.WS_EX_TOOLWINDOW |
                                 Native.WS_EX_NOACTIVATE | Native.WS_EX_TOPMOST;
            return Native.CreateWindowEx(exStyle, "AppGroupNotificationBadge", "", Native.WS_POPUP,
                                         0, 0, 1, 1, IntPtr.Zero, IntPtr.Zero, Native.GetModuleHandle(null), IntPtr.Zero);
        }

        // ---------------- layout ----------------

        private void Refresh() {
            Dictionary<string, int> desired;
            lock (_lock) desired = _desired;

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool anyWanted = false;
            foreach (var kv in desired) if (kv.Value > 0) { anyWanted = true; break; }

            int traysShown = 0;
            if (anyWanted && _uia != null) {
                IntPtr fg = Native.GetForegroundWindow();
                foreach (var tray in FindTrays()) {
                    if (!TrayIsShowing(tray, fg)) continue;
                    traysShown++;
                    double scale = Native.GetDpiForWindow(tray) / 96.0;
                    if (scale <= 0) scale = 1;
                    foreach (var (name, rect) in GetPinnedButtons(tray)) {
                        if (!desired.TryGetValue(name, out int count) || count <= 0) continue;
                        string key = tray.ToInt64() + "|" + name;
                        seen.Add(key);
                        Place(key, rect, count, scale);
                    }
                }
            }

            // Unsupported taskbar (e.g. Windows 10, a third-party taskbar) or a localized button name:
            // nothing is drawn. Log it once so --badge-diag / badges.log explain the missing badge.
            if (anyWanted && traysShown > 0 && seen.Count == 0 && !_loggedNoButtons) {
                NotificationBadgeManager.Log("No matching taskbar buttons found for pinned groups with notifications; taskbar badges skipped.");
                _loggedNoButtons = true;
            }
            else if (seen.Count > 0) _loggedNoButtons = false;

            foreach (var kv in _badges) {
                if (seen.Contains(kv.Key) || !kv.Value.Visible) continue;
                Native.ShowWindow(kv.Value.Hwnd, Native.SW_HIDE);
                kv.Value.Visible = false;
            }
        }

        private void Place(string key, Native.RECT button, int count, double s) {
            if (!_badges.TryGetValue(key, out var b)) {
                b = new Badge { Hwnd = CreateBadgeWindow() };
                if (b.Hwnd == IntPtr.Zero) return;
                _badges[key] = b;
            }

            // Taskbar icons are 24x24 (logical) centred in the button.
            int bw = button.Right - button.Left, bh = button.Bottom - button.Top;
            double icon = 24 * s;
            double iconRight = button.Left + (bw + icon) / 2.0;
            double iconTop = button.Top + (bh - icon) / 2.0;

            // Badge hangs off the icon's top-right corner (like a normal notification badge),
            // so the group's top-right app stays mostly visible.
            int diameter = (int)Math.Round((count >= 10 ? 19 : 16) * s);
            double cx = iconRight + 2 * s, cy = iconTop - 1 * s;
            int x = (int)Math.Round(cx - diameter / 2.0);
            int y = (int)Math.Round(cy - diameter / 2.0);
            // keep inside the button so it never bleeds onto a neighbour
            x = Math.Min(x, button.Right - diameter);
            y = Math.Max(y, button.Top);

            int shown = Math.Min(count, 10);
            if (b.Count != shown || b.Diameter != diameter) {
                using var bmp = BadgeRenderer.RenderBadge(diameter, shown, s);
                Render(b.Hwnd, bmp, x, y);
                b.Count = shown; b.Diameter = diameter; b.X = x; b.Y = y;
            }
            else if (b.X != x || b.Y != y) {
                Native.SetWindowPos(b.Hwnd, Native.HWND_TOPMOST, x, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
                b.X = x; b.Y = y;
            }

            if (!b.Visible) {
                Native.ShowWindow(b.Hwnd, Native.SW_SHOWNOACTIVATE);
                b.Visible = true;
            }
            Native.SetWindowPos(b.Hwnd, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        }

        private void Reassert() {
            foreach (var b in _badges.Values)
                if (b.Visible)
                    Native.SetWindowPos(b.Hwnd, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
            Native.PostThreadMessage(_threadId, Native.WM_APP_REFRESH, IntPtr.Zero, IntPtr.Zero);
        }

        private static List<IntPtr> FindTrays() {
            var list = new List<IntPtr>();
            IntPtr main = Native.FindWindow("Shell_TrayWnd", null);
            if (main != IntPtr.Zero) list.Add(main);
            IntPtr h = IntPtr.Zero;
            while ((h = Native.FindWindowEx(IntPtr.Zero, h, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero) list.Add(h);
            return list;
        }

        /// <summary>False when the taskbar is auto-hidden or covered by a full-screen app on its monitor.</summary>
        private static bool TrayIsShowing(IntPtr tray, IntPtr fg) {
            if (!Native.IsWindowVisible(tray)) return false;
            Native.GetWindowRect(tray, out var tr);
            IntPtr mon = Native.MonitorFromWindow(tray, 2);
            var mi = new Native.MONITORINFO { cbSize = Marshal.SizeOf<Native.MONITORINFO>() };
            if (!Native.GetMonitorInfo(mon, ref mi)) return true;
            var m = mi.rcMonitor;
            int visW = Math.Min(tr.Right, m.Right) - Math.Max(tr.Left, m.Left);
            int visH = Math.Min(tr.Bottom, m.Bottom) - Math.Max(tr.Top, m.Top);
            if (visW < 8 || visH < 8) return false; // auto-hidden

            if (fg != IntPtr.Zero && fg != tray && Native.MonitorFromWindow(fg, 2) == mon) {
                var cls = new StringBuilder(64);
                Native.GetClassName(fg, cls, cls.Capacity);
                string c = cls.ToString();
                if (c != "Progman" && c != "WorkerW" && c != "Shell_TrayWnd" && c != "Shell_SecondaryTrayWnd" &&
                    Native.GetWindowRect(fg, out var fr) &&
                    fr.Left <= m.Left && fr.Top <= m.Top && fr.Right >= m.Right && fr.Bottom >= m.Bottom)
                    return false; // full-screen app (video, game, presentation)
            }
            return true;
        }

        private IEnumerable<(string name, Native.RECT rect)> GetPinnedButtons(IntPtr tray) {
            var result = new List<(string, Native.RECT)>();
            IUIAutomationElement root;
            try { root = _uia.ElementFromHandle(tray); }
            catch { return result; }
            if (root == null) return result;

            var cond = _uia.CreatePropertyCondition(30012 /*UIA_ClassNamePropertyId*/, ButtonClass);
            IUIAutomationElementArray arr;
            try { arr = root.FindAll(TreeScope.TreeScope_Descendants, cond); }
            catch { return result; }
            if (arr == null) return result;

            Native.GetWindowRect(tray, out var trayRect);
            for (int i = 0; i < arr.Length; i++) {
                try {
                    var el = arr.GetElement(i);
                    var r = el.CurrentBoundingRectangle;
                    var rect = new Native.RECT { Left = r.left, Top = r.top, Right = r.right, Bottom = r.bottom };
                    if (rect.Right - rect.Left < 8 || rect.Bottom - rect.Top < 8) continue;
                    // skip buttons scrolled/overflowed outside the visible taskbar
                    if (rect.Left < trayRect.Left || rect.Right > trayRect.Right || rect.Top < trayRect.Top - 2 || rect.Bottom > trayRect.Bottom + 2) continue;
                    string name = ParsePinName(el.CurrentName);
                    if (!string.IsNullOrEmpty(name)) result.Add((name, rect));
                }
                catch { }
            }
            return result;
        }

        /// <summary>For --badge-diag: the taskbar buttons the overlay can see.</summary>
        internal static string DescribeButtons() {
            var sb = new StringBuilder();
            try {
                var o = new TaskbarBadgeOverlay { _uia = new CUIAutomation8() };
                IntPtr fg = Native.GetForegroundWindow();
                foreach (var tray in FindTrays()) {
                    sb.AppendLine($"   taskbar 0x{tray.ToInt64():X} showing={TrayIsShowing(tray, fg)} dpi={Native.GetDpiForWindow(tray)}");
                    foreach (var (name, r) in o.GetPinnedButtons(tray))
                        sb.AppendLine($"      \"{name}\" at {r.Left},{r.Top} {r.Right - r.Left}x{r.Bottom - r.Top}");
                }
            }
            catch (Exception ex) { sb.AppendLine("   UI Automation error: " + ex.Message); }
            return sb.ToString();
        }

        /// <summary>"Work pinned" / "Work - 1 running window pinned" -> "Work"</summary>
        internal static string ParsePinName(string uiaName) {
            if (string.IsNullOrWhiteSpace(uiaName)) return null;
            string n = uiaName.Trim();
            if (n.EndsWith(" pinned", StringComparison.OrdinalIgnoreCase)) n = n.Substring(0, n.Length - " pinned".Length);
            int dash = n.LastIndexOf(" - ", StringComparison.Ordinal);
            if (dash > 0 && System.Text.RegularExpressions.Regex.IsMatch(n.Substring(dash + 3), @"^\d+\s+running", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                n = n.Substring(0, dash);
            return n.Trim();
        }

        // ---------------- rendering ----------------

        private static void Render(IntPtr hwnd, Bitmap bmp, int x, int y) {
            int w = bmp.Width, h = bmp.Height;
            IntPtr screenDc = Native.GetDC(IntPtr.Zero);
            IntPtr memDc = Native.CreateCompatibleDC(screenDc);
            var bi = new Native.BITMAPINFO {
                biSize = Marshal.SizeOf<Native.BITMAPINFO>(), biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32
            };
            IntPtr hbmp = Native.CreateDIBSection(memDc, ref bi, 0, out IntPtr bits, IntPtr.Zero, 0);
            IntPtr old = Native.SelectObject(memDc, hbmp);
            try {
                var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
                try {
                    var row = new byte[w * 4];
                    for (int yy = 0; yy < h; yy++) {
                        Marshal.Copy(data.Scan0 + yy * data.Stride, row, 0, row.Length);
                        Marshal.Copy(row, 0, bits + yy * w * 4, row.Length);
                    }
                }
                finally { bmp.UnlockBits(data); }

                var dst = new Native.POINT { X = x, Y = y };
                var size = new Native.SIZE { cx = w, cy = h };
                var src = new Native.POINT();
                var blend = new Native.BLENDFUNCTION { BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = 255, AlphaFormat = 1 };
                Native.UpdateLayeredWindow(hwnd, screenDc, ref dst, ref size, memDc, ref src, 0, ref blend, 2 /*ULW_ALPHA*/);
            }
            finally {
                Native.SelectObject(memDc, old);
                Native.DeleteObject(hbmp);
                Native.DeleteDC(memDc);
                Native.ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        // ---------------- interop ----------------

        private static class Native {
            public const uint WM_QUIT = 0x0012, WM_TIMER = 0x0113, WM_NCHITTEST = 0x0084, WM_APP_REFRESH = 0x8001;
            public const uint WS_POPUP = 0x80000000;
            public const uint WS_EX_LAYERED = 0x00080000, WS_EX_TRANSPARENT = 0x00000020, WS_EX_TOOLWINDOW = 0x00000080,
                              WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOPMOST = 0x00000008;
            public const int SW_HIDE = 0, SW_SHOWNOACTIVATE = 4;
            public static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
            public const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOACTIVATE = 0x0010;
            public const uint EVENT_SYSTEM_FOREGROUND = 0x0003, WINEVENT_OUTOFCONTEXT = 0;

            public delegate IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
            public delegate void WinEventProc(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);

            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
            public struct WNDCLASSEX {
                public uint cbSize, style; public IntPtr lpfnWndProc; public int cbClsExtra, cbWndExtra;
                public IntPtr hInstance, hIcon, hCursor, hbrBackground; public string lpszMenuName, lpszClassName; public IntPtr hIconSm;
            }
            [StructLayout(LayoutKind.Sequential)] public struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public POINT pt; }
            [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
            [StructLayout(LayoutKind.Sequential)] public struct SIZE { public int cx, cy; }
            [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
            [StructLayout(LayoutKind.Sequential)] public struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }
            [StructLayout(LayoutKind.Sequential, Pack = 1)] public struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }
            [StructLayout(LayoutKind.Sequential)]
            public struct BITMAPINFO {
                public int biSize, biWidth, biHeight; public short biPlanes, biBitCount; public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
                public uint bmiColors;
            }

            [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern ushort RegisterClassEx(ref WNDCLASSEX wc);
            [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            public static extern IntPtr CreateWindowEx(uint exStyle, string cls, string name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
            [DllImport("user32.dll")] public static extern IntPtr DefWindowProc(IntPtr h, uint m, IntPtr w, IntPtr l);
            [DllImport("user32.dll")] public static extern bool DestroyWindow(IntPtr h);
            [DllImport("user32.dll")] public static extern int GetMessage(out MSG msg, IntPtr h, uint min, uint max);
            [DllImport("user32.dll")] public static extern bool TranslateMessage(ref MSG msg);
            [DllImport("user32.dll")] public static extern IntPtr DispatchMessage(ref MSG msg);
            [DllImport("user32.dll")] public static extern bool PostThreadMessage(uint tid, uint msg, IntPtr w, IntPtr l);
            [DllImport("user32.dll")] public static extern IntPtr SetTimer(IntPtr h, IntPtr id, uint ms, IntPtr proc);
            [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
            [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
            [DllImport("user32.dll")] public static extern bool UpdateLayeredWindow(IntPtr h, IntPtr dstDc, ref POINT dst, ref SIZE size, IntPtr srcDc, ref POINT src, int key, ref BLENDFUNCTION blend, uint flags);
            [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string cls, string name);
            [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string name);
            [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
            [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
            [DllImport("user32.dll")] public static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
            [DllImport("user32.dll")] public static extern bool GetMonitorInfo(IntPtr mon, ref MONITORINFO mi);
            [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr h);
            [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
            [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder sb, int max);
            [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr ctx);
            [DllImport("user32.dll")] public static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint tid, uint flags);
            [DllImport("user32.dll")] public static extern bool UnhookWinEvent(IntPtr hook);
            [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr h);
            [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr h, IntPtr dc);
            [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleDC(IntPtr dc);
            [DllImport("gdi32.dll")] public static extern bool DeleteDC(IntPtr dc);
            [DllImport("gdi32.dll")] public static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
            [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr obj);
            [DllImport("gdi32.dll")] public static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFO bi, uint usage, out IntPtr bits, IntPtr section, uint offset);
            [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr GetModuleHandle(string name);
        }
    }
}
