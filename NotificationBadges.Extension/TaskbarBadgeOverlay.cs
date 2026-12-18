#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace NotificationBadges;

/// <summary>
/// Draws notification badges as tiny click-through, always-on-top windows
/// sitting on the top-right corner of the pinned group buttons on the taskbar.
///
/// Windows 11 does not reliably repaint a pinned shortcut when its icon changes, so instead
/// of editing the pinned .lnk we find each group's taskbar button with UI Automation and
/// float the badge over it. The pinned shortcuts themselves are never touched.
/// </summary>
internal sealed class TaskbarBadgeOverlay
{
    private const int TickMs = 400;
    private const string ButtonClass = "Taskbar.TaskListButtonAutomationPeer";
    private const string WindowClass = "AppGroupNotificationBadge";

    // Hide / fade / pop behaviour and numbers are the Running Indicator extension's, so the two look the same while an icon is dragged.
    // The taskbar slides an icon with an animation UI Automation cannot see (it only reports the destination), so no timing is guessed:
    // the badge hides when the button moves, the pixels of the button's lower half are watched, and once they have changed and then
    // stopped changing the icon has arrived and the badge comes back.
    private const int FollowMs = 16;          // follow tick, only while a badge is shown (TickMs stays the discovery interval)
    private const int StillMs = 60;           // the icon area must stay unchanged this long
    private const int NoChangeMs = 400;       // the area never changed at all: stop waiting
    private const int AppearMs = 100;         // a badge about to appear: the button must have been still this long
    private const int MaxHideMs = 1500;       // never stay hidden longer than this
    private const int MinHideDip = 12;        // shifts smaller than this snap instead of sliding (a drag hides at any size)
    private const int PopMs = 240;            // fade + pop in
    private const double PopFromScale = 0.35; // size the pop starts from
    private const int FadeMs = 160;           // shrink + fade out
    private const int UiaReadMs = 33;         // min gap between UI Automation reads of a button's rect
    private const int UiaDragMs = 60;         // same while the mouse button is down
    private const int CaptureMs = 25;         // min gap between screen captures while waiting for the icon to settle
    private static readonly Stopwatch Clock = Stopwatch.StartNew();

    private readonly object _lock = new();
    private Dictionary<string, int> _desired = new(StringComparer.OrdinalIgnoreCase);   // pinned .lnk name -> count
    private Thread? _thread;
    private uint _threadId;
    private volatile bool _stopping;

    private sealed class Badge
    {
        public IntPtr Hwnd;
        public IUIAutomationElement? El;                    // the matched taskbar button: its rect is re-read on every follow tick
        public Native.RECT Rect; public double Scale = 1;   // last good button rect and its DPI scale
        public int Count;                                   // 1-9, 10 = "9+"
        public int TX, TY;                                  // destination (UIA reports it before the shell's slide starts)
        public int CX = int.MinValue, CY;                   // where the badge is now
        public bool Shown;                                  // wanted on screen (it is hidden for a while when the icon moves)
        public bool Settling, Appearing, SawChange, Popping, Fading;
        public long SettleStart, LastChange, RaiseUntil, LastRaise, PopStart, FadeStart, LastRead, LastCap;
        public byte[]? Snap;                                // last picture of the button's lower half
    }
    private readonly Dictionary<string, Badge> _badges = new(StringComparer.OrdinalIgnoreCase);   // key: trayHwnd|lnkName

    private IUIAutomation? _uia;
    private bool _loggedNoButtons;
    private Native.WinEventProc? _winEventProc;
    private IntPtr _hook;
    private IntPtr _followTimer;   // exists only while a badge is shown or fading

    // The window class outlives one run of the overlay (the extension can be turned off and on again), so it is registered
    // once and its window procedure must never be collected.
    private static readonly Native.WndProc s_wndProc =
        (h, m, w, l) => m == Native.WM_NCHITTEST ? new IntPtr(-1) /*HTTRANSPARENT*/ : Native.DefWindowProc(h, m, w, l);
    private static readonly IntPtr s_wndProcPtr = Marshal.GetFunctionPointerForDelegate(s_wndProc);
    private static bool s_classRegistered;

    public void Start()
    {
        if (_thread != null) return;
        _stopping = false;
        _thread = new Thread(ThreadMain) { IsBackground = true, Name = "TaskbarBadgeOverlay" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    public void Stop()
    {
        var t = _thread;
        if (t == null) return;
        _thread = null;
        _stopping = true;
        if (_threadId != 0) Native.PostThreadMessage(_threadId, Native.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        t.Join(2000);
    }

    /// <summary>Set the badge counts, keyed by the pinned shortcut's file name without extension.</summary>
    public void Update(Dictionary<string, int> countsByPinName)
    {
        lock (_lock) _desired = new Dictionary<string, int>(countsByPinName, StringComparer.OrdinalIgnoreCase);
        if (_threadId != 0) Native.PostThreadMessage(_threadId, Native.WM_APP_REFRESH, IntPtr.Zero, IntPtr.Zero);
    }

    // ---------------- thread ----------------

    private void ThreadMain()
    {
        try
        {
            Native.SetThreadDpiAwarenessContext(new IntPtr(-4)); // PER_MONITOR_AWARE_V2: physical pixels everywhere
            _threadId = Native.GetCurrentThreadId();
            RegisterWindowClass();
            try { _uia = (IUIAutomation)new CUIAutomation(); }
            catch (Exception ex) { BadgeLog.Write("UI Automation unavailable: " + ex.Message); }

            // Re-assert z-order as soon as focus changes (clicking the taskbar can raise it over us).
            _winEventProc = (h, e, hwnd, o, c, t, ms) => Reassert();
            _hook = Native.SetWinEventHook(Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND, IntPtr.Zero,
                                           _winEventProc, 0, 0, Native.WINEVENT_OUTOFCONTEXT);
            IntPtr timer = Native.SetTimer(IntPtr.Zero, IntPtr.Zero, TickMs, IntPtr.Zero);

            try
            {
                while (!_stopping && Native.GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
                {
                    if (msg.hwnd == IntPtr.Zero && msg.message == Native.WM_TIMER && _followTimer != IntPtr.Zero && msg.wParam == _followTimer)
                    {
                        try { Follow(); } catch (Exception ex) { BadgeLog.Write("Overlay follow error: " + ex.Message); }
                        UpdateFollowTimer();
                        continue;
                    }
                    if (msg.hwnd == IntPtr.Zero && (msg.message == Native.WM_TIMER || msg.message == Native.WM_APP_REFRESH))
                    {
                        try { Refresh(); } catch (Exception ex) { BadgeLog.Write("Overlay refresh error: " + ex.Message); }
                        UpdateFollowTimer();
                        continue;
                    }
                    Native.TranslateMessage(ref msg);
                    Native.DispatchMessage(ref msg);
                }
            }
            finally
            {
                if (timer != IntPtr.Zero) Native.KillTimer(IntPtr.Zero, timer);
                if (_followTimer != IntPtr.Zero) { Native.KillTimer(IntPtr.Zero, _followTimer); _followTimer = IntPtr.Zero; }
            }
        }
        catch (Exception ex)
        {
            BadgeLog.Write("Overlay thread error: " + ex);
        }
        finally
        {
            foreach (var b in _badges.Values) { if (b.Hwnd != IntPtr.Zero) Native.DestroyWindow(b.Hwnd); Release(b.El); b.El = null; }
            _badges.Clear();
            if (_hook != IntPtr.Zero) { Native.UnhookWinEvent(_hook); _hook = IntPtr.Zero; }
            if (_uia != null) { try { Marshal.ReleaseComObject(_uia); } catch { } _uia = null; }
            _threadId = 0;
        }
    }

    private static void RegisterWindowClass()
    {
        if (s_classRegistered) return;
        var wc = new Native.WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<Native.WNDCLASSEX>(),
            lpfnWndProc = s_wndProcPtr,
            hInstance = Native.GetModuleHandle(null),
            lpszClassName = WindowClass
        };
        // Zero with ERROR_CLASS_ALREADY_EXISTS (1410) still means the class is there to use.
        if (Native.RegisterClassEx(ref wc) != 0 || Marshal.GetLastWin32Error() == 1410) s_classRegistered = true;
    }

    private static IntPtr CreateBadgeWindow()
    {
        const uint exStyle = Native.WS_EX_LAYERED | Native.WS_EX_TRANSPARENT | Native.WS_EX_TOOLWINDOW |
                             Native.WS_EX_NOACTIVATE | Native.WS_EX_TOPMOST;
        return Native.CreateWindowEx(exStyle, WindowClass, "", Native.WS_POPUP,
                                     0, 0, 1, 1, IntPtr.Zero, IntPtr.Zero, Native.GetModuleHandle(null), IntPtr.Zero);
    }

    // ---------------- layout ----------------

    private static void Release(object? o) { if (o != null) { try { Marshal.ReleaseComObject(o); } catch { } } }
    private static bool MouseDown() => (Native.GetAsyncKeyState(0x01 /* VK_LBUTTON */) & 0x8000) != 0;

    private bool AnyActive() { foreach (var b in _badges.Values) if (b.Shown || b.Fading) return true; return false; }

    // The fast follow tick exists only while a badge is on screen or fading out.
    private void UpdateFollowTimer()
    {
        bool need = AnyActive();
        if (need && _followTimer == IntPtr.Zero) _followTimer = Native.SetTimer(IntPtr.Zero, IntPtr.Zero, FollowMs, IntPtr.Zero);
        else if (!need && _followTimer != IntPtr.Zero) { Native.KillTimer(IntPtr.Zero, _followTimer); _followTimer = IntPtr.Zero; }
    }

    // Discovery (every TickMs): which pinned buttons exist and which badges are wanted. Moving and animating is Follow's job.
    private void Refresh()
    {
        if (MouseDown()) return;   // an icon drag keeps explorer busy: Follow hides the badges, discovery resumes after the release

        Dictionary<string, int> desired;
        lock (_lock) desired = _desired;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool anyWanted = false;
        foreach (var kv in desired) if (kv.Value > 0) { anyWanted = true; break; }

        int traysShown = 0;
        if (anyWanted && _uia != null)
        {
            IntPtr fg = Native.GetForegroundWindow();
            foreach (var tray in FindTrays())
            {
                if (!TrayIsShowing(tray, fg)) continue;
                traysShown++;
                double scale = Native.GetDpiForWindow(tray) / 96.0;
                if (scale <= 0) scale = 1;
                foreach (var (name, rect, el) in GetPinnedButtons(_uia, tray))
                {
                    if (!desired.TryGetValue(name, out int count) || count <= 0) { Release(el); continue; }
                    string key = tray.ToInt64() + "|" + name;
                    seen.Add(key);
                    Track(key, rect, el, count, scale);   // takes over the element
                }
            }
        }

        // Unsupported taskbar (e.g. Windows 10, a third-party taskbar) or a localized button name:
        // nothing is drawn. Log it once so the diagnostics report and badges.log explain the missing badge.
        if (anyWanted && traysShown > 0 && seen.Count == 0 && !_loggedNoButtons)
        {
            BadgeLog.Write("No matching taskbar buttons found for pinned groups with notifications; taskbar badges skipped.");
            _loggedNoButtons = true;
        }
        else if (seen.Count > 0) _loggedNoButtons = false;

        long now = Clock.ElapsedMilliseconds;
        foreach (var kv in _badges)
        {
            if (seen.Contains(kv.Key) || !kv.Value.Shown) continue;
            HideBadge(kv.Value, now);
        }
    }

    private void Track(string key, Native.RECT rect, IUIAutomationElement el, int count, double s)
    {
        if (!_badges.TryGetValue(key, out var b))
        {
            IntPtr h = CreateBadgeWindow();
            if (h == IntPtr.Zero) { Release(el); return; }
            b = new Badge { Hwnd = h };
            _badges[key] = b;
        }
        var old = b.El; b.El = el;
        if (!ReferenceEquals(old, el)) Release(old);

        int shown = Math.Min(count, 10);
        bool changed = b.Count != shown;
        b.Count = shown; b.Rect = rect; b.Scale = s;
        Slide(b, changed);
        if (changed && b.Shown && !b.Settling && !b.Fading && !b.Popping) Draw(b);   // the number (or the size) changed while it is on screen

        if (!b.Shown)   // a new badge (or one that was fading out): appear only once the button has been still
        {
            long now = Clock.ElapsedMilliseconds;
            b.CX = int.MinValue; b.Settling = b.Appearing = true; b.SawChange = false; b.Snap = null; b.SettleStart = b.LastChange = now;
            b.Fading = false; Native.ShowWindow(b.Hwnd, Native.SW_HIDE);   // (cancels a fade-out still running)
        }
        else if (!b.Settling) Native.SetWindowPos(b.Hwnd, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
        b.Shown = true;
    }

    private static void HideBadge(Badge b, long now)
    {
        b.Shown = false; b.Settling = false; b.Popping = false;
        BeginFade(b, now);   // shrinks and fades out, then hides (Follow keeps stepping it)
    }

    private static int Diameter(Badge b) => (int)Math.Round((b.Count >= 10 ? 19 : 16) * b.Scale);

    // Badge hangs off the icon's top-right corner (like a normal notification badge), so the group's top-right app stays mostly visible.
    private static void Target(Badge b, out int x, out int y)
    {
        double s = b.Scale;
        int bw = b.Rect.Right - b.Rect.Left, bh = b.Rect.Bottom - b.Rect.Top;
        double icon = 24 * s;   // taskbar icons are 24x24 (logical), centred in the button
        double iconRight = b.Rect.Left + (bw + icon) / 2.0;
        double iconTop = b.Rect.Top + (bh - icon) / 2.0;
        int d = Diameter(b);
        double cx = iconRight + 2 * s, cy = iconTop - 1 * s;
        x = (int)Math.Round(cx - d / 2.0);
        y = (int)Math.Round(cy - d / 2.0);
        x = Math.Min(x, b.Rect.Right - d);   // keep inside the button so it never bleeds onto a neighbour
        y = Math.Max(y, b.Rect.Top);
    }

    // Recompute the destination from the current button rect and hide the badge while the icon moves.
    private static void Slide(Badge b, bool countChanged)
    {
        Target(b, out int tx, out int ty);
        if (tx == b.TX && ty == b.TY) return;
        if (countChanged)   // the badge itself grew or shrank, the icon did not move: no hiding
        {
            b.TX = tx; b.TY = ty;
            if (b.Shown && !b.Settling && b.CX != int.MinValue) { b.CX = tx; b.CY = ty; }
            return;
        }
        if (Math.Abs(tx - b.TX) <= 1 && Math.Abs(ty - b.TY) <= 1) return;   // UIA can wobble by a pixel while the taskbar lays out its buttons
        bool dragging = MouseDown();
        b.TX = tx; b.TY = ty;
        if (!b.Shown || (b.CX == int.MinValue && !b.Settling)) return;
        long now = Clock.ElapsedMilliseconds;
        if (!b.Settling)
        {
            double dip = Math.Sqrt((double)(tx - b.CX) * (tx - b.CX) + (double)(ty - b.CY) * (ty - b.CY)) / Math.Max(0.5, b.Scale);
            if (!dragging && dip < MinHideDip) return;   // small settle: MoveToward just snaps
        }
        StartSettle(b, now);
    }

    // The icon is moving: the badge fades out and stays hidden until it has arrived.
    private static void StartSettle(Badge b, long now)
    {
        if (!b.Settling) BeginFade(b, now);
        b.Popping = false;
        b.Settling = true; b.SawChange = false; b.Snap = null; b.SettleStart = b.LastChange = now;
    }

    // UI Automation does not always report a button moving while it is being dragged (the taskbar draws the dragged icon itself), so a drag
    // is also recognised by the pointer: pressed on a taskbar, then moved past the system drag distance. All badges hide at once; they come
    // back through the normal settle once the button is released and the icons have stopped moving.
    private bool _pressTracked, _pressOnTray, _dragActive;
    private Native.POINT _pressPt;

    private void UpdateDrag(bool down, long now)
    {
        if (!down) { _pressTracked = _dragActive = false; return; }
        if (!_pressTracked)
        {
            _pressTracked = true; _dragActive = false;
            Native.GetCursorPos(out _pressPt);
            _pressOnTray = false;
            foreach (var tray in FindTrays())
                if (Native.GetWindowRect(tray, out var r) && _pressPt.X >= r.Left && _pressPt.X < r.Right && _pressPt.Y >= r.Top && _pressPt.Y < r.Bottom) { _pressOnTray = true; break; }
            return;
        }
        if (_dragActive || !_pressOnTray) return;
        Native.GetCursorPos(out var p);
        int slop = Math.Max(4, Native.GetSystemMetrics(68 /* SM_CXDRAG */));
        if (Math.Abs(p.X - _pressPt.X) < slop && Math.Abs(p.Y - _pressPt.Y) < slop) return;
        _dragActive = true;
        foreach (var b in _badges.Values) if (b.Shown) StartSettle(b, now);
    }

    // Fast path (FollowMs): re-read each shown badge's button rect from its cached element, and run the fade / settle / pop.
    private void Follow()
    {
        long now = Clock.ElapsedMilliseconds;
        bool down = MouseDown();
        UpdateDrag(down, now);
        int readGap = down ? UiaDragMs : UiaReadMs;
        foreach (var b in _badges.Values)
        {
            if (b.Fading) StepFade(b, now);
            if (!b.Shown) continue;
            if (now - b.LastRead >= readGap) { b.LastRead = now; UpdateTarget(b); }
            MoveToward(b, now);
        }
    }

    private static void UpdateTarget(Badge b)
    {
        var el = b.El;
        if (el == null) return;
        try
        {
            // BoundingRectangle comes back as { left, top, width, height }
            if (el.GetCurrentPropertyValue(UIA_BoundingRectanglePropertyId) is not double[] r || r.Length != 4) return;
            var rect = new Native.RECT
            {
                Left = (int)Math.Round(r[0]),
                Top = (int)Math.Round(r[1]),
                Right = (int)Math.Round(r[0] + r[2]),
                Bottom = (int)Math.Round(r[1] + r[3])
            };
            if (rect.Right - rect.Left < 8 || rect.Bottom - rect.Top < 8) return;   // transient read: keep the current spot
            b.Rect = rect;
            Slide(b, false);
        }
        catch { Release(el); b.El = null; }   // the button is gone: the next discovery pass re-matches
    }

    // arrived = the icon area changed (the icon moved in) and then stopped changing
    private static bool Arrived(Badge b, long now)
    {
        if (now - b.SettleStart >= MaxHideMs) return true;
        var snap = CaptureIconArea(b);
        if (snap == null) return now - b.SettleStart >= NoChangeMs;
        if (b.Snap != null && !snap.AsSpan().SequenceEqual(b.Snap)) { b.SawChange = true; b.LastChange = now; }
        b.Snap = snap;
        return b.SawChange ? now - b.LastChange >= StillMs : now - b.SettleStart >= (b.Appearing ? AppearMs : NoChangeMs);
    }

    // The screen pixels of the button's lower half (the compositor's picture, so a running slide shows up). The badge hangs over the
    // upper half, so its own fade never counts as the icon changing.
    private static byte[]? CaptureIconArea(Badge b)
    {
        int top = b.Rect.Top + (b.Rect.Bottom - b.Rect.Top) / 2;
        int w = b.Rect.Right - b.Rect.Left, h = b.Rect.Bottom - top;
        if (w <= 0 || h <= 0) return null;
        IntPtr screen = Native.GetDC(IntPtr.Zero), dc = Native.CreateCompatibleDC(screen), bmp = IntPtr.Zero;
        try
        {
            var bi = new Native.BITMAPINFO { biSize = Marshal.SizeOf<Native.BITMAPINFO>(), biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
            bmp = Native.CreateDIBSection(IntPtr.Zero, ref bi, 0, out IntPtr bits, IntPtr.Zero, 0);
            if (bmp == IntPtr.Zero) return null;
            var old = Native.SelectObject(dc, bmp);
            bool ok = Native.BitBlt(dc, 0, 0, w, h, screen, b.Rect.Left, top, 0x00CC0020 /* SRCCOPY */);
            Native.SelectObject(dc, old);
            if (!ok) return null;
            var buf = new byte[w * h * 4];
            Marshal.Copy(bits, buf, 0, buf.Length);
            return buf;
        }
        finally { if (bmp != IntPtr.Zero) Native.DeleteObject(bmp); Native.DeleteDC(dc); Native.ReleaseDC(IntPtr.Zero, screen); }
    }

    private static void MoveToward(Badge b, long now)
    {
        if (b.Settling)
        {
            if (MouseDown()) { b.SettleStart = b.LastChange = now; b.Snap = null; b.SawChange = false; return; }   // still dragging: stay hidden, settle after release
            if (now - b.LastCap < CaptureMs) return;   // a screen capture every tick would load the compositor
            b.LastCap = now;
            if (!Arrived(b, now)) return;              // the icon is still sliding: the badge stays hidden
            if (b.Fading) return;                      // arrived, but still fading out: let it finish first
            b.Settling = b.Appearing = false; b.CX = int.MinValue;   // arrived: force the move below so the badge is shown again
            b.RaiseUntil = now + 800; b.LastRaise = now;
            b.Popping = true; b.PopStart = now;        // it comes back with a fade + pop
            StepPop(b, now);                           // first frame (invisible) is in place before the window is shown
        }
        int nx = b.TX, ny = b.TY;   // glued to the button
        if (now < b.RaiseUntil && now - b.LastRaise >= 40)   // the taskbar is topmost too and can cover the badge right after a slide
        {
            b.LastRaise = now;
            Native.SetWindowPos(b.Hwnd, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
        }
        if (nx != b.CX || ny != b.CY)
        {
            Native.SetWindowPos(b.Hwnd, Native.HWND_TOPMOST, nx, ny, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
            b.CX = nx; b.CY = ny;
        }
        if (b.Popping) StepPop(b, now);
    }

    // the reverse of the pop-in: the window is hidden only once the fade-out has finished
    private static void BeginFade(Badge b, long now)
    {
        if (b.Fading) return;
        if (!Native.IsWindowVisible(b.Hwnd) || b.CX == int.MinValue) { Native.ShowWindow(b.Hwnd, Native.SW_HIDE); return; }   // nothing on screen to fade
        b.Popping = false; b.Fading = true; b.FadeStart = now;
    }

    private static void StepFade(Badge b, long now)
    {
        double t = Math.Clamp((now - b.FadeStart) / (double)FadeMs, 0.0, 1.0);
        if (t >= 1.0) { b.Fading = false; Native.ShowWindow(b.Hwnd, Native.SW_HIDE); return; }
        Draw(b, 1.0 - (1.0 - PopFromScale) * t * t, (int)Math.Round(255 * (1.0 - t)));   // ease-in shrink, linear fade
    }

    // one frame of the pop-in: alpha eases in, the badge grows from PopFromScale with a slight overshoot, always centred on its spot
    private static void StepPop(Badge b, long now)
    {
        double t = Math.Clamp((now - b.PopStart) / (double)PopMs, 0.0, 1.0);
        if (t >= 1.0) { b.Popping = false; Draw(b); return; }   // final frame: full size, full opacity
        double u = t - 1.0;
        double back = 1.0 + 2.2 * u * u * u + 1.2 * u * u;       // ease-out-back
        double fade = 1.0 + u * u * u;                            // ease-out cubic
        Draw(b, PopFromScale + (1.0 - PopFromScale) * back, (int)Math.Round(255 * Math.Clamp(fade, 0.0, 1.0)));
    }

    // One frame: the badge at `scale` of its full size, centred on its full-size spot.
    private static void Draw(Badge b, double scale = 1.0, int alpha = 255)
    {
        int fd = Diameter(b);
        int d = Math.Max(2, (int)Math.Round(fd * scale));
        using var bmp = BadgeRenderer.RenderBadge(d, b.Count, b.Scale * scale);
        int x = (b.CX == int.MinValue ? b.TX : b.CX) + (fd - d) / 2;
        int y = (b.CX == int.MinValue ? b.TY : b.CY) + (fd - d) / 2;
        Render(b.Hwnd, bmp, x, y, alpha);
    }

    private void Reassert()
    {
        foreach (var b in _badges.Values)
            if (b.Shown && !b.Settling)
                Native.SetWindowPos(b.Hwnd, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        if (_threadId != 0) Native.PostThreadMessage(_threadId, Native.WM_APP_REFRESH, IntPtr.Zero, IntPtr.Zero);
    }

    private static List<IntPtr> FindTrays()
    {
        var list = new List<IntPtr>();
        IntPtr main = Native.FindWindow("Shell_TrayWnd", null);
        if (main != IntPtr.Zero) list.Add(main);
        IntPtr h = IntPtr.Zero;
        while ((h = Native.FindWindowEx(IntPtr.Zero, h, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero) list.Add(h);
        return list;
    }

    /// <summary>False when the taskbar is auto-hidden or covered by a full-screen app on its monitor.</summary>
    private static bool TrayIsShowing(IntPtr tray, IntPtr fg)
    {
        if (!Native.IsWindowVisible(tray)) return false;
        Native.GetWindowRect(tray, out var tr);
        IntPtr mon = Native.MonitorFromWindow(tray, 2);
        var mi = new Native.MONITORINFO { cbSize = Marshal.SizeOf<Native.MONITORINFO>() };
        if (!Native.GetMonitorInfo(mon, ref mi)) return true;
        var m = mi.rcMonitor;
        int visW = Math.Min(tr.Right, m.Right) - Math.Max(tr.Left, m.Left);
        int visH = Math.Min(tr.Bottom, m.Bottom) - Math.Max(tr.Top, m.Top);
        if (visW < 8 || visH < 8) return false; // auto-hidden

        if (fg != IntPtr.Zero && fg != tray && Native.MonitorFromWindow(fg, 2) == mon)
        {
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

    // The caller owns (and releases) each returned element.
    private static List<(string name, Native.RECT rect, IUIAutomationElement el)> GetPinnedButtons(IUIAutomation uia, IntPtr tray)
    {
        var result = new List<(string, Native.RECT, IUIAutomationElement)>();
        IUIAutomationElement? root = null;
        IUIAutomationCondition? cond = null;
        IUIAutomationElementArray? arr = null;
        try
        {
            root = uia.ElementFromHandle(tray);
            if (root == null) return result;
            cond = uia.CreatePropertyCondition(UIA_ClassNamePropertyId, ButtonClass);
            arr = root.FindAll(TreeScope_Descendants, cond);
            if (arr == null) return result;

            Native.GetWindowRect(tray, out var trayRect);
            int n = arr.Length;
            for (int i = 0; i < n; i++)
            {
                IUIAutomationElement? el = null;
                try
                {
                    el = arr.GetElement(i);
                    // BoundingRectangle comes back as { left, top, width, height }
                    if (el.GetCurrentPropertyValue(UIA_BoundingRectanglePropertyId) is not double[] r || r.Length != 4) continue;
                    var rect = new Native.RECT
                    {
                        Left = (int)Math.Round(r[0]),
                        Top = (int)Math.Round(r[1]),
                        Right = (int)Math.Round(r[0] + r[2]),
                        Bottom = (int)Math.Round(r[1] + r[3])
                    };
                    if (rect.Right - rect.Left < 8 || rect.Bottom - rect.Top < 8) continue;
                    // skip buttons scrolled/overflowed outside the visible taskbar
                    if (rect.Left < trayRect.Left || rect.Right > trayRect.Right || rect.Top < trayRect.Top - 2 || rect.Bottom > trayRect.Bottom + 2) continue;
                    string? name = ParsePinName(el.GetCurrentPropertyValue(UIA_NamePropertyId) as string);
                    if (!string.IsNullOrEmpty(name) && el != null) { result.Add((name, rect, el)); el = null; }
                }
                catch { }
                finally { if (el != null) { try { Marshal.ReleaseComObject(el); } catch { } } }
            }
        }
        catch { }
        finally
        {
            foreach (object? o in new object?[] { arr, cond, root })
                if (o != null) { try { Marshal.ReleaseComObject(o); } catch { } }
        }
        return result;
    }

    /// <summary>For the diagnostics report: the taskbar buttons the overlay can see.</summary>
    internal static string DescribeButtons()
    {
        var sb = new StringBuilder();
        IUIAutomation? uia = null;
        try
        {
            uia = (IUIAutomation)new CUIAutomation();
            IntPtr fg = Native.GetForegroundWindow();
            foreach (var tray in FindTrays())
            {
                sb.AppendLine($"   taskbar 0x{tray.ToInt64():X} showing={TrayIsShowing(tray, fg)} dpi={Native.GetDpiForWindow(tray)}");
                foreach (var (name, r, el) in GetPinnedButtons(uia, tray))
                {
                    sb.AppendLine($"      \"{name}\" at {r.Left},{r.Top} {r.Right - r.Left}x{r.Bottom - r.Top}");
                    Release(el);
                }
            }
        }
        catch (Exception ex) { sb.AppendLine("   UI Automation error: " + ex.Message); }
        finally { if (uia != null) { try { Marshal.ReleaseComObject(uia); } catch { } } }
        return sb.ToString();
    }

    /// <summary>"Work pinned" / "Work - 1 running window pinned" -> "Work"</summary>
    internal static string? ParsePinName(string? uiaName)
    {
        if (string.IsNullOrWhiteSpace(uiaName)) return null;
        string n = uiaName.Trim();
        if (n.EndsWith(" pinned", StringComparison.OrdinalIgnoreCase)) n = n.Substring(0, n.Length - " pinned".Length);
        int dash = n.LastIndexOf(" - ", StringComparison.Ordinal);
        if (dash > 0 && Regex.IsMatch(n.Substring(dash + 3), @"^\d+\s+running", RegexOptions.IgnoreCase))
            n = n.Substring(0, dash);
        return n.Trim();
    }

    // ---------------- rendering ----------------

    private static void Render(IntPtr hwnd, Bitmap bmp, int x, int y, int alpha = 255)
    {
        int w = bmp.Width, h = bmp.Height;
        IntPtr screenDc = Native.GetDC(IntPtr.Zero);
        IntPtr memDc = Native.CreateCompatibleDC(screenDc);
        var bi = new Native.BITMAPINFO
        {
            biSize = Marshal.SizeOf<Native.BITMAPINFO>(),
            biWidth = w,
            biHeight = -h,
            biPlanes = 1,
            biBitCount = 32
        };
        IntPtr hbmp = Native.CreateDIBSection(memDc, ref bi, 0, out IntPtr bits, IntPtr.Zero, 0);
        IntPtr old = Native.SelectObject(memDc, hbmp);
        try
        {
            var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
            try
            {
                var row = new byte[w * 4];
                for (int yy = 0; yy < h; yy++)
                {
                    Marshal.Copy(data.Scan0 + yy * data.Stride, row, 0, row.Length);
                    Marshal.Copy(row, 0, bits + yy * w * 4, row.Length);
                }
            }
            finally { bmp.UnlockBits(data); }

            var dst = new Native.POINT { X = x, Y = y };
            var size = new Native.SIZE { cx = w, cy = h };
            var src = new Native.POINT();
            var blend = new Native.BLENDFUNCTION { BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = (byte)Math.Clamp(alpha, 0, 255), AlphaFormat = 1 };
            Native.UpdateLayeredWindow(hwnd, screenDc, ref dst, ref size, memDc, ref src, 0, ref blend, 2 /*ULW_ALPHA*/);
        }
        finally
        {
            Native.SelectObject(memDc, old);
            Native.DeleteObject(hbmp);
            Native.DeleteDC(memDc);
            Native.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    // ---------------- UI Automation (declared here: the host does not ship an interop assembly) ----------------

    private const int UIA_BoundingRectanglePropertyId = 30001, UIA_NamePropertyId = 30005, UIA_ClassNamePropertyId = 30012;
    private const int TreeScope_Descendants = 4;

    [ComImport, Guid("ff48dba4-60ef-4201-aa87-54103eef594e")] private class CUIAutomation { }

    [ComImport, Guid("352ffba8-0973-437c-a61f-f64cafd81df9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationCondition { }

    // Method order is the real vtable order; only the slots we call have signatures.
    [ComImport, Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomation
    {
        void CompareElements(); void CompareRuntimeIds(); void GetRootElement();
        IUIAutomationElement ElementFromHandle(IntPtr hwnd);
        void ElementFromPoint(); void GetFocusedElement(); void GetRootElementBuildCache();
        void ElementFromHandleBuildCache(); void ElementFromPointBuildCache(); void GetFocusedElementBuildCache();
        void CreateTreeWalker(); void ControlViewWalker(); void ContentViewWalker(); void RawViewWalker();
        void RawViewCondition(); void ControlViewCondition(); void ContentViewCondition(); void CreateCacheRequest();
        IUIAutomationCondition CreateTrueCondition();
        IUIAutomationCondition CreateFalseCondition();
        IUIAutomationCondition CreatePropertyCondition(int propertyId, [MarshalAs(UnmanagedType.Struct)] object value);
    }

    [ComImport, Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationElement
    {
        void SetFocus(); void GetRuntimeId(); void FindFirst();
        IUIAutomationElementArray FindAll(int scope, IUIAutomationCondition condition);
        void FindFirstBuildCache(); void FindAllBuildCache(); void BuildUpdatedCache();
        [return: MarshalAs(UnmanagedType.Struct)] object GetCurrentPropertyValue(int propertyId);
    }

    [ComImport, Guid("14314595-b4bc-4055-95f2-58f2e42c9855"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationElementArray
    {
        int Length { get; }
        IUIAutomationElement GetElement(int index);
    }

    // ---------------- interop ----------------

    private static class Native
    {
        public const uint WM_QUIT = 0x0012, WM_TIMER = 0x0113, WM_NCHITTEST = 0x0084, WM_APP_REFRESH = 0x8001;
        public const uint WS_POPUP = 0x80000000;
        public const uint WS_EX_LAYERED = 0x00080000, WS_EX_TRANSPARENT = 0x00000020, WS_EX_TOOLWINDOW = 0x00000080,
                          WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOPMOST = 0x00000008;
        public const int SW_HIDE = 0, SW_SHOWNOACTIVATE = 4;
        public static readonly IntPtr HWND_TOPMOST = new(-1);
        public const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOACTIVATE = 0x0010, SWP_SHOWWINDOW = 0x0040;
        public const uint EVENT_SYSTEM_FOREGROUND = 0x0003, WINEVENT_OUTOFCONTEXT = 0;

        public delegate IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
        public delegate void WinEventProc(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct WNDCLASSEX
        {
            public uint cbSize, style; public IntPtr lpfnWndProc; public int cbClsExtra, cbWndExtra;
            public IntPtr hInstance, hIcon, hCursor, hbrBackground; public string? lpszMenuName, lpszClassName; public IntPtr hIconSm;
        }
        [StructLayout(LayoutKind.Sequential)] public struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public POINT pt; }
        [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] public struct SIZE { public int cx, cy; }
        [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] public struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }
        [StructLayout(LayoutKind.Sequential, Pack = 1)] public struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }
        [StructLayout(LayoutKind.Sequential)]
        public struct BITMAPINFO
        {
            public int biSize, biWidth, biHeight; public short biPlanes, biBitCount; public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
            public uint bmiColors;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern ushort RegisterClassEx(ref WNDCLASSEX wc);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr CreateWindowEx(uint exStyle, string cls, string name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
        [DllImport("user32.dll")] public static extern IntPtr DefWindowProc(IntPtr h, uint m, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] public static extern bool DestroyWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern int GetMessage(out MSG msg, IntPtr h, uint min, uint max);
        [DllImport("user32.dll")] public static extern bool TranslateMessage(ref MSG msg);
        [DllImport("user32.dll")] public static extern IntPtr DispatchMessage(ref MSG msg);
        [DllImport("user32.dll")] public static extern bool PostThreadMessage(uint tid, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] public static extern IntPtr SetTimer(IntPtr h, IntPtr id, uint ms, IntPtr proc);
        [DllImport("user32.dll")] public static extern bool KillTimer(IntPtr h, IntPtr id);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] public static extern bool UpdateLayeredWindow(IntPtr h, IntPtr dstDc, ref POINT dst, ref SIZE size, IntPtr srcDc, ref POINT src, int key, ref BLENDFUNCTION blend, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string cls, string? name);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string? name);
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
        [DllImport("gdi32.dll")] public static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, uint rop);
        [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vKey);
        [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
        [DllImport("user32.dll")] public static extern int GetSystemMetrics(int index);
        [DllImport("gdi32.dll")] public static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFO bi, uint usage, out IntPtr bits, IntPtr section, uint offset);
        [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr GetModuleHandle(string? name);
    }
}

/// <summary>Draws the red notification badge used by the taskbar overlay.</summary>
internal static class BadgeRenderer
{
    private static readonly Color BadgeRed = Color.FromArgb(255, 226, 35, 52);

    /// <param name="diameter">badge size in physical pixels</param>
    /// <param name="count">1-9 = number, 10 = "9+"</param>
    /// <param name="scale">monitor DPI scale (1.0 = 96 dpi)</param>
    public static Bitmap RenderBadge(int diameter, int count, double scale)
    {
        var bmp = new Bitmap(diameter, diameter, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.Transparent);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.CompositingQuality = CompositingQuality.HighQuality;

        // thin dark ring separates the badge from whatever icon is underneath
        float ring = (float)Math.Max(1.0, scale);
        var outer = new RectangleF(0, 0, diameter, diameter);
        var inner = RectangleF.Inflate(outer, -ring, -ring);
        using (var ringBrush = new SolidBrush(Color.FromArgb(150, 0, 0, 0))) g.FillEllipse(ringBrush, outer);
        using (var red = new SolidBrush(BadgeRed)) g.FillEllipse(red, inner);

        string text = count >= 10 ? "9+" : Math.Max(1, count).ToString();
        float emPx = inner.Height * (text.Length > 1 ? 0.56f : 0.70f);
        using var family = new FontFamily("Segoe UI");
        using var path = new GraphicsPath();
        path.AddString(text, family, (int)FontStyle.Bold, emPx, PointF.Empty, StringFormat.GenericTypographic);
        // Centre the glyphs' actual outline, not the font's line box: digits have no descenders,
        // so line-box centring leaves them visibly low and off to one side.
        RectangleF glyphs = path.GetBounds();
        using (var m = new Matrix())
        {
            m.Translate(inner.X + inner.Width / 2f - (glyphs.X + glyphs.Width / 2f),
                        inner.Y + inner.Height / 2f - (glyphs.Y + glyphs.Height / 2f));
            path.Transform(m);
        }
        g.FillPath(Brushes.White, path);
        return bmp;
    }
}