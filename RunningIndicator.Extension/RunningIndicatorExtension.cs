#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using AppGroup.Extensibility;

namespace RunningIndicator;

public sealed class RunningIndicatorExtension : IAppGroupExtension, IItemDecorator, IItemClickHandler, IGroupAware
{
    public event Action<string, string, string>? ActionRequested;
    public Task ShowAsync(ShowRequest request) => Task.CompletedTask;
    public bool ContainsWindow(IntPtr hwnd) => false;
    public bool IsFlyoutOpen => false;
    // The host calls this at launch (activation: startup). Configure may not have run yet, so start the indicator here with the default (on).
    public void GroupsChanged(IReadOnlyList<GroupInfo> groups)
    {
        if (!_configured && !_indicator) { _indicator = true; StartIndicator(); }
    }
    public void CloseAll() { lock (_winsLock) { _wins = null; _winCache.Clear(); } StopIndicator(); _indicator = false; }   // disable/uninstall/exit: stop the indicator thread and remove its windows

    private bool _restore, _indicator, _configured, _flyout, _flyoutWas;   // _flyout: Start/Search/Quick Settings is in the foreground
    public void Configure(HostSettings s)
    {
        _configured = true;
        _restore = s.Own.TryGetValue("restoreOnClick", out var v) && v;
        bool want = !s.Own.TryGetValue("indicatorOnGroupIcon", out var g) || g;   // on unless the user switched it off
        if (want && !_indicator) StartIndicator();
        else if (!want && _indicator) StopIndicator();
        _indicator = want;
    }

    private static readonly ItemBadge Dot = new("auto");

    private sealed record Win(IntPtr Hwnd, string Path, string? Aumid, string? ProcAumid = null);   // ProcAumid: the owning process's package identity (packaged desktop apps)
    private sealed record LinkInfo(string? Target, string? Args, string? Aumid)
    {
        // A browser app window (PWA): it shares the browser's exe, so only its own AUMID may match.
        public bool IsBrowserApp => Args != null &&
            (Args.Contains("--app-id=", StringComparison.OrdinalIgnoreCase) || Args.Contains("--app=", StringComparison.OrdinalIgnoreCase));

        // explorer.exe with arguments opens one particular place, but every Explorer window has the same exe path.
        public bool IsExplorerLocation => Target != null && IsExplorer(Target) && !string.IsNullOrWhiteSpace(Args);

        // The folder those arguments open, or null when it isn't a plain folder (/select, shell: places, ...).
        public string? ExplorerFolder
        {
            get
            {
                var a = System.Text.RegularExpressions.Regex.Replace(Args!.Trim(), @"^(/(n|e|root)\s*,\s*)+", "",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim().Trim('"');
                a = Environment.ExpandEnvironmentVariables(a);
                return Path.IsPathFullyQualified(a) ? Path.GetFullPath(a).TrimEnd('\\') : null;
            }
        }
    }

    // ── badges ──
    public ItemBadge?[] GetBadges(IReadOnlyList<ItemInfo> items)
    {
        var infos = items.Select(i => i.IsSubgroup ? null : InfoOfSafe(i.Path)).ToList();
        var wins = Wins(infos.Any(i => i?.Aumid != null));
        var res = new ItemBadge?[items.Count];
        for (int i = 0; i < res.Length; i++)
            if (infos[i] is { } info && wins.Any(w => Matches(info, w))) res[i] = Dot;
        return res;
    }

    // ── click ──
    public bool ItemClicked(ItemInfo item)
    {
        if (item.IsFolder || item.IsSubgroup) return false;
        if (_restore && TryRestore(item)) return true;   // focused an existing window: nothing launches
        return false;   // the host launches it
    }

    private bool TryRestore(ItemInfo item)
    {
        try
        {
            var info = InfoOf(item.Path ?? "");
            if (info == null) return false;
            var wins = Wins(info.Aumid != null, fresh: true, refreshAumid: true);
            lock (_foldersLock) _folders = null;   // a click must see where each Explorer window is now
            if (info.IsExplorerLocation)
                Log($"click: args={info.Args} folder={info.ExplorerFolder ?? "(none)"} open=[{string.Join(" | ", ExplorerFolders().Select(e => $"{e.Hwnd}:{e.Folder}"))}]");
            foreach (var w in wins)
                if (Matches(info, w)) { Focus(w.Hwnd); return true; }
        }
        catch { }
        return false;
    }

    private bool Matches(LinkInfo info, Win w)
    {
        if (info.Aumid != null)
        {
            if (string.Equals(info.Aumid, w.Aumid, StringComparison.OrdinalIgnoreCase) || string.Equals(info.Aumid, w.ProcAumid, StringComparison.OrdinalIgnoreCase)) return true;
            if (SamePackage(info.Aumid, w.ProcAumid)) return true;   // a packaged app whose window belongs to another app id of the same package
        }
        if (info.IsBrowserApp) return false;
        if (info.IsExplorerLocation)
            return info.ExplorerFolder is { } folder && IsExplorer(w.Path)
                && ExplorerFolders().Any(e => e.Hwnd == w.Hwnd && e.Folder.Equals(folder, StringComparison.OrdinalIgnoreCase));
        return info.Target != null && w.Path.Equals(info.Target, StringComparison.OrdinalIgnoreCase);
    }

    // ── what each Explorer window is showing ──
    private readonly object _foldersLock = new();
    private List<(IntPtr Hwnd, string Folder)>? _folders;
    private DateTime _foldersAt;

    private List<(IntPtr Hwnd, string Folder)> ExplorerFolders()
    {
        lock (_foldersLock)
        {
            if (_folders != null && DateTime.UtcNow - _foldersAt < TimeSpan.FromMilliseconds(1500)) return _folders;
            var list = new List<(IntPtr, string)>();
            try
            {
                dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
                foreach (dynamic window in shell.Windows())
                {
                    try
                    {
                        var hwnd = new IntPtr((long)window.HWND);
                        if (!IsActiveTab((object)window, hwnd)) continue;
                        string folder = window.Document.Folder.Self.Path;
                        list.Add((hwnd, folder.TrimEnd('\\')));
                    }
                    catch (Exception ex) { Log($"explorer window skipped: {ex.GetType().Name}: {ex.Message}"); }
                }
            }
            catch (Exception ex) { Log($"explorer windows unreadable: {ex.GetType().Name}: {ex.Message}"); }
            _foldersAt = DateTime.UtcNow;
            return _folders = list;
        }
    }

    // Windows 11 lists every tab under the same window; only the one in front counts.
    private static bool IsActiveTab(object window, IntPtr hwnd)
    {
        var active = FindWindowEx(hwnd, IntPtr.Zero, "ShellTabWindowClass", null);
        if (active == IntPtr.Zero) return true;   // no tabs (Windows 10)
        var service = new Guid("4C96BE40-915C-11CF-99D3-00AA004A19F2");   // SID_STopLevelBrowser
        var iid = new Guid("000214E2-0000-0000-C000-000000000046");       // IID_IShellBrowser
        if (((IComServiceProvider)window).QueryService(ref service, ref iid, out var ptr) != 0) return true;   // can't tell: count it
        try { return ((IOleWindow)Marshal.GetObjectForIUnknown(ptr)).GetWindow(out var tab) == 0 && tab == active; }
        finally { Marshal.Release(ptr); }
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("6D5140C1-7436-11CE-8034-00AA006009FA")]
    private interface IComServiceProvider
    {
        [PreserveSig] int QueryService(ref Guid service, ref Guid riid, out IntPtr ppv);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("00000114-0000-0000-C000-000000000046")]
    private interface IOleWindow
    {
        [PreserveSig] int GetWindow(out IntPtr hwnd);
    }

    private static bool SamePackage(string a, string? b)
    {
        if (b == null) return false;
        int i = a.IndexOf('!'), j = b.IndexOf('!');
        return i > 0 && j > 0 && string.Equals(a[..i], b[..j], StringComparison.OrdinalIgnoreCase);   // PackageFamilyName!AppId
    }

    // ── shortcut info (cached until the .lnk changes) ──
    private readonly Dictionary<string, (DateTime Stamp, LinkInfo? Info)> _links = new(StringComparer.OrdinalIgnoreCase);

    private const string AppsFolder = "shell:AppsFolder\\";
    private LinkInfo? InfoOfSafe(string? raw) { try { return raw == null ? null : InfoOf(raw); } catch { return null; } }

    private LinkInfo? InfoOf(string raw)
    {
        var p = Environment.ExpandEnvironmentVariables(raw);
        if (p.StartsWith(AppsFolder, StringComparison.OrdinalIgnoreCase)) return new LinkInfo(null, null, p[AppsFolder.Length..].Trim('"'));   // Store app: only its AUMID identifies it
        if (Directory.Exists(p)) return new LinkInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), $"\"{p}\"", null);   // folder item: match the Explorer window showing it
        if (p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return new LinkInfo(Path.GetFullPath(p), null, null);
        if (!p.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) || !File.Exists(p)) return null;

        var stamp = File.GetLastWriteTimeUtc(p);
        lock (_links) { if (_links.TryGetValue(p, out var c) && c.Stamp == stamp) return c.Info; }

        string? target = null, args = null, aumid = null;
        try
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
            dynamic sc = shell.CreateShortcut(p);
            string t = sc.TargetPath; args = sc.Arguments;
            if (t.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                target = Path.GetFullPath(Environment.ExpandEnvironmentVariables(t));
        }
        catch { }
        try { aumid = AumidOfFile(p); } catch { }
        if (aumid == null && args != null && args.IndexOf(AppsFolder, StringComparison.OrdinalIgnoreCase) is var at and >= 0)
        { aumid = args[(at + AppsFolder.Length)..].Trim().Trim('"'); target = null; }   // a shortcut that opens a Store app through explorer.exe shell:AppsFolder\<AUMID>

        var info = (target == null && aumid == null) ? null : new LinkInfo(target, args, aumid);
        bool partial = info == null || (info.IsBrowserApp && info.Aumid == null);   // the shell may not be ready yet: retry later
        lock (_links) { if (partial) _links.Remove(p); else _links[p] = (stamp, info); }
        return info;
    }

    // ── windows on the current virtual desktop ──
    private List<Win>? _wins; private bool _winsAumid; private DateTime _at;
    private IVirtualDesktopManager? _vdm; private bool _vdmTried;

    private readonly object _winsLock = new();
    private List<Win> Wins(bool needAumid, bool fresh = false, bool refreshAumid = false)
    {
        lock (_winsLock) return WinsLocked(needAumid, fresh, refreshAumid);
    }

    // Per window: the process image path and the AUMID are looked up once and kept while the window lives (a scan that
    // does not see a window drops it). A window with no AUMID is asked again every AumidRetryMs, because an app can set
    // it after its window appears, so a window younger than AumidYoungMs is asked on every scan; refreshAumid (a user click) asks again at once.
    private sealed class WinCache { public uint Pid; public string Path = ""; public string? Aumid; public long AumidAt = -1, FirstSeen; public int Gen; public string? ProcAumid; public bool ProcTried; }
    private const int AumidRetryMs = 5000, AumidYoungMs = 3000;
    private readonly Dictionary<IntPtr, WinCache> _winCache = new();   // under _winsLock
    private int _winGen;

    private List<Win> WinsLocked(bool needAumid, bool fresh, bool refreshAumid)
    {
        if (!fresh && _wins != null && (!needAumid || _winsAumid) && DateTime.UtcNow - _at < TimeSpan.FromMilliseconds(1500))
            return _wins;

        if (!_vdmTried) { _vdmTried = true; try { _vdm = (IVirtualDesktopManager)new VirtualDesktopManagerCom(); } catch { } }

        var list = new List<Win>();
        var pidPath = new Dictionary<uint, string?>();
        int gen = ++_winGen;
        long nowMs = Clock.ElapsedMilliseconds;
        EnumWindows((h, _) =>
        {
            try
            {
                if (!IsWindowVisible(h) || GetWindow(h, 4) != IntPtr.Zero) return true;
                long ex = GetWindowLongPtr(h, -20).ToInt64();
                if ((ex & 0x80) != 0 && (ex & 0x40000) == 0) return true;
                if (DwmGetWindowAttribute(h, 14, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return true;
                if (_vdm != null && _vdm.IsWindowOnCurrentVirtualDesktop(h, out bool onCurrent) == 0 && !onCurrent) return true;

                GetWindowThreadProcessId(h, out uint pid);
                if (!_winCache.TryGetValue(h, out var c) || c.Pid != pid)   // new window (or a recycled handle of another process)
                {
                    if (!pidPath.TryGetValue(pid, out var path)) pidPath[pid] = path = ImagePath((int)pid);
                    if (path == null) { _winCache.Remove(h); return true; }   // unreadable now (e.g. elevated): not cached, asked again next scan
                    _winCache[h] = c = new WinCache { Pid = pid, Path = path, FirstSeen = nowMs };
                }
                c.Gen = gen;
                if (needAumid && c.Aumid == null && (refreshAumid || c.AumidAt < 0 || nowMs - c.FirstSeen < AumidYoungMs || nowMs - c.AumidAt >= AumidRetryMs))
                { c.Aumid = AumidOfWindow(h); c.AumidAt = nowMs; }
                if (needAumid && !c.ProcTried) { c.ProcAumid = AumidOfProcess(c.Pid); c.ProcTried = true; }   // never changes for a process
                list.Add(new Win(h, c.Path, needAumid ? c.Aumid : null, needAumid ? c.ProcAumid : null));
            }
            catch { }
            return true;
        }, IntPtr.Zero);

        if (_winCache.Count > list.Count)   // drop windows that are gone
            foreach (var dead in _winCache.Where(kv => kv.Value.Gen != gen).Select(kv => kv.Key).ToList()) _winCache.Remove(dead);

        _wins = list; _winsAumid = needAumid; _at = DateTime.UtcNow;
        return list;
    }

    private static string? ImagePath(int pid)
    {
        var h = OpenProcess(0x1000, false, pid);
        if (h == IntPtr.Zero) return null;
        try { var sb = new StringBuilder(1024); int n = sb.Capacity; return QueryFullProcessImageName(h, 0, sb, ref n) ? sb.ToString() : null; }
        finally { CloseHandle(h); }
    }

    private static void Focus(IntPtr h)
    {
        if (IsIconic(h)) ShowWindow(h, 9);
        var fg = GetForegroundWindow();
        uint fgThread = fg == IntPtr.Zero ? 0 : GetWindowThreadProcessId(fg, out _);
        uint me = GetCurrentThreadId();
        bool attached = fgThread != 0 && fgThread != me && AttachThreadInput(me, fgThread, true);
        try { SetForegroundWindow(h); BringWindowToTop(h); }
        finally { if (attached) AttachThreadInput(me, fgThread, false); }
    }

    // ── AppUserModelID (System.AppUserModel.ID) of a window or a file ──
    private static readonly PROPERTYKEY PkeyAumid = new() { fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), pid = 5 };
    private static readonly Guid IidPropertyStore = new("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99");

    private static string? ReadAumid(IPropertyStore? ps)
    {
        if (ps == null) return null;
        try
        {
            var key = PkeyAumid;
            if (ps.GetValue(ref key, out var pv) != 0) return null;
            try { return pv.vt == 31 /* VT_LPWSTR */ && pv.p != IntPtr.Zero ? Marshal.PtrToStringUni(pv.p) : null; }
            finally { PropVariantClear(ref pv); }
        }
        finally { Marshal.ReleaseComObject(ps); }
    }
    private static string? AumidOfWindow(IntPtr h)
    {
        var iid = IidPropertyStore;
        return SHGetPropertyStoreForWindow(h, ref iid, out var ps) == 0 ? ReadAumid(ps) : null;
    }
    private static string? AumidOfFile(string path)
    {
        var iid = IidPropertyStore;
        return SHGetPropertyStoreFromParsingName(path, IntPtr.Zero, 0, ref iid, out var ps) == 0 ? ReadAumid(ps) : null;
    }
    // A packaged desktop app (e.g. a WinUI 3 app) has its own process and sets no AUMID on its windows: its AUMID is the process's package identity.
    // Not packaged (or ApplicationFrameHost) = null, so this only adds matches.
    private static string? AumidOfProcess(uint pid)
    {
        var h = OpenProcess(0x1000, false, (int)pid);
        if (h == IntPtr.Zero) return null;
        try { uint n = 130; var sb = new StringBuilder((int)n); return GetApplicationUserModelId(h, ref n, sb) == 0 ? sb.ToString() : null; }
        finally { CloseHandle(h); }
    }

    // ── running indicator on pinned group icons ──
    // While an app of a taskbar-pinned group runs, a small click-through window is drawn over the bottom of the group's
    // pinned taskbar button. The button is located with UI Automation. No window joins the button, so the taskbar's own
    // click, focus, close and preview behaviour is untouched. The pill stays fixed-width and neutral-colored.
    private const int DotWidth = 6, DotHeight = 3, DotTop = 8;   // DIPs, sized like the native Windows 11 indicator; DotTop is the dot's top edge above the button's bottom
    private static int Scale(int dip, int dpi) => (dip * dpi + 48) / 96;   // rounded, like the shell does
    private static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();
    // The taskbar slides an icon with an animation UI Automation cannot see (it only reports the destination), and the slide starts later
    // for some slots than for others. So no timing is guessed: the dot hides when the button moves, and the pixels of the button's icon
    // area are watched; once they have changed and then stopped changing, the icon has arrived and the dot comes back.
    private const int StillMs = 60;       // the icon area must stay unchanged this long
    private const int NoChangeMs = 400;   // the area never changed at all: stop waiting
    private const int AppearMs = 100;     // a dot that is about to appear for the first time: the button must have been still this long
    private const int MaxHideMs = 1500;   // never stay hidden longer than this
    // While the mouse button is down, any real movement of the icon hides the dot (however small) and it stays hidden until the button is released.
    private const int MinHideDip = 12;     // shifts smaller than this snap instead of sliding
    private const int OpenDelayMs = 500;       // an app must have had a window this long before the group dot first appears (it is still opening before that)
    private const int PopMs = 240;           // the dot fades and pops in over this long whenever it (re)appears
    private const double PopFromScale = 0.35; // size the pop starts from (1 = full size)
    private const int FadeMs = 160;          // the reverse: the dot shrinks and fades out over this long before it is hidden
    private const int UiaReadMs = 33;        // min gap between UI Automation reads of a button's rect (each one is a call into explorer)
    private const int UiaDragMs = 60;        // same while the mouse button is down (an icon drag keeps the taskbar busy)
    private const int CaptureMs = 25;        // min gap between screen captures while the dot waits for the icon to settle
    private const int RescanGapMs = 120;     // window events may not trigger window rescans more often than this
    private const int HideGraceMs = 400;      // a lost button / full-screen reading must last this long before the dot hides (Start and Search cause brief ones)
    private const int CloseConfirmMs = 150;   // app must be gone this long before the dot hides (was ~2 s)

    private sealed record PinnedGroup(List<LinkInfo> Members, string Pin, string? Aumid);
    private sealed record Button(string Name, string Id, RECT Rect, uint Dpi, IUIAutomationElement? El);
    private sealed class Overlay
    {
        public IntPtr Hwnd;
        public IUIAutomationElement? El;          // the matched button: its rect is re-read on every follow tick
        public RECT Rect; public uint Dpi = 96;   // last good button rect
        public int TX, TY;                        // destination (UIA reports it before the shell's slide starts)
        public int CX = int.MinValue, CY;         // where the dot is now
        public bool Settling, Appearing, SawChange; public long SettleStart, LastChange, RaiseUntil, LastRaise, PopStart, FadeStart; public bool Popping, Fading; public byte[]? Snap;   // Settling: the dot is hidden while the shell slides the icon; Snap = last picture of the button's icon area
        public int W, H; public bool Light, Shown, ZBelow; public long ZCheckAt, LostSince; public bool TargetOk = true; public long LastRead, LastCap;
    }

    private System.Threading.CancellationTokenSource? _indCts;
    private System.Threading.Thread? _indThread;
    private readonly Dictionary<string, Overlay> _overlays = new(StringComparer.OrdinalIgnoreCase);   // indicator thread only
    private readonly HashSet<string> _running = new(StringComparer.OrdinalIgnoreCase);                // indicator thread only
    private readonly Dictionary<string, long> _missingSince = new(StringComparer.OrdinalIgnoreCase);  // indicator thread only
    private readonly Dictionary<string, long> _presentSince = new(StringComparer.OrdinalIgnoreCase);  // indicator thread only: when a not-yet-running group first had a window
    private int _taskbarLocationChanged;
    private int _windowsChanged;              // set by WinEvent hook on window show/hide/destroy/cloak
    private readonly Dictionary<string, (DateTime Stamp, string? Aumid)> _pinAumid = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, PinnedGroup> _groups = new(StringComparer.OrdinalIgnoreCase);
    private string? _uwpSig, _pkgSig;
    private string? _cfgFile; private DateTime _cfgStamp; private string? _buttonSig;
    private bool _incomplete; private long _retryAt; private string? _groupSig;   // a member could not be resolved yet: re-read the groups every 2 s
    private Dictionary<string, List<LinkInfo>> _groupMembers = new(StringComparer.OrdinalIgnoreCase);

    private static bool IsOwnWindow(IntPtr h) => GetWindowThreadProcessId(h, out uint pid) != 0 && pid == (uint)Environment.ProcessId;

    private WinEventProc? _winEventProc;   // rooted for as long as the hooks exist

    private void OnWinEvent(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (ev == 0x0003) { System.Threading.Interlocked.Exchange(ref _fgChanged, 1); return; }   // SYSTEM_FOREGROUND: re-check full-screen
        if (hwnd == IntPtr.Zero || idObject != 0) return;   // OBJID_WINDOW only
        if (ev == 0x800B)                                    // LOCATIONCHANGE: taskbar or any of its child windows
        {
            if (hwnd == GetForegroundWindow()) System.Threading.Interlocked.Exchange(ref _fgChanged, 1);   // the foreground window moved or resized (F11)
            var root = GetAncestor(hwnd, 2 /* GA_ROOT */); if (root == IntPtr.Zero) root = hwnd;
            var cls = new StringBuilder(32);
            if (GetClassName(root, cls, cls.Capacity) > 0 && cls.ToString() is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
                System.Threading.Interlocked.Exchange(ref _taskbarLocationChanged, 1);
        }
        else if (idChild == 0)                               // DESTROY / SHOW / HIDE / CLOAKED / UNCLOAKED
            System.Threading.Interlocked.Exchange(ref _windowsChanged, 1);
    }

    // Log lines are queued and written by one background thread, so the indicator's hot path does no file I/O (and a message
    // that is costly to build is built on that thread). The file is capped: past LogCapBytes it is moved to .old (one generation).
    private const long LogCapBytes = 256 * 1024;
    private const int LogQueueMax = 2000;   // a runaway producer drops lines instead of growing memory
    private static readonly System.Collections.Concurrent.ConcurrentQueue<(DateTime At, Func<string> Msg)> LogQueue = new();
    private static readonly System.Threading.AutoResetEvent LogSignal = new(false);
    private static readonly object LogStartLock = new();
    private static System.Threading.Thread? _logThread;
    private static int _logPending;

    private static void Log(string msg) => Log(() => msg);

    private static void Log(Func<string> msg)
    {
        if (System.Threading.Volatile.Read(ref _logPending) >= LogQueueMax) return;
        System.Threading.Interlocked.Increment(ref _logPending);
        LogQueue.Enqueue((DateTime.Now, msg));
        if (_logThread == null)
            lock (LogStartLock)
                _logThread ??= StartLogThread();
        LogSignal.Set();
    }

    private static System.Threading.Thread StartLogThread()
    {
        var t = new System.Threading.Thread(LogWriter) { IsBackground = true, Name = "RunningIndicator.Log" };
        t.Start();
        return t;
    }

    private static void LogWriter()
    {
        var file = Path.Combine(Path.GetTempPath(), "RunningIndicator.log");
        var sb = new StringBuilder();
        while (true)
        {
            LogSignal.WaitOne();
            System.Threading.Thread.Sleep(200);   // let a burst of lines gather into one write
            sb.Clear();
            while (LogQueue.TryDequeue(out var e))
            {
                System.Threading.Interlocked.Decrement(ref _logPending);
                string text;
                try { text = e.Msg(); } catch (Exception ex) { text = "(log message failed: " + ex.Message + ")"; }
                Debug.WriteLine("RunningIndicator: " + text);
                sb.Append(e.At.ToString("HH:mm:ss")).Append(' ').Append(text).Append(Environment.NewLine);
            }
            if (sb.Length == 0) continue;
            try
            {
                var fi = new FileInfo(file);
                if (fi.Exists && fi.Length > LogCapBytes) File.Move(file, file + ".old", overwrite: true);
                File.AppendAllText(file, sb.ToString());
            }
            catch { }   // logging must never throw: a locked or unwritable %TEMP% just loses these lines
        }
    }

    private const int SafetyScanMs = 2000;          // window rescan with no event (hooks installed)
    private const int SafetyScanNoHooksMs = 500;    // a hook failed: keep the old cadence
    private bool AnyShown() { foreach (var o in _overlays.Values) if (o.Shown || o.Fading) return true; return false; }   // a dot that is fading out still needs the fast loop

    private void StartIndicator()
    {
        var cts = _indCts = new System.Threading.CancellationTokenSource();
        var t = new System.Threading.Thread(() => IndicatorLoop(cts.Token));
        t.SetApartmentState(System.Threading.ApartmentState.STA);   // overlay windows live on this thread, so it pumps messages
        t.IsBackground = true;
        _indThread = t;
        t.Start();
    }

    private void StopIndicator()
    {
        _indCts?.Cancel();
        var t = _indThread; _indThread = null;
        if (t != null && t != System.Threading.Thread.CurrentThread) t.Join(1500);   // the loop wakes within ~30 ms and destroys its windows on exit
    }

    private void IndicatorLoop(System.Threading.CancellationToken ct)
    {
        IUIAutomation uia;
        try { uia = (IUIAutomation)new CUIAutomation(); }
        catch (Exception ex) { Log("UI Automation unavailable: " + ex.Message); return; }
        // A call into a busy or dying taskbar element must give up fast instead of holding explorer's UI thread (default 2 s each).
        try { var u2 = (IUIAutomation2)uia; u2.put_ConnectionTimeout(250); u2.put_TransactionTimeout(250); }
        catch (Exception ex) { Log("UI Automation timeouts unavailable: " + ex.Message); }

        bool periodOn = false;   // 1 ms timer resolution (so the 8 ms wait below is real) is held only while a dot is shown: it is a system-wide setting
        // Must be a field, not a local: in Release the JIT treats a local as dead after its last use (the
        // SetWinEventHook calls), the GC then frees the delegate's thunk, and the next WinEvent crashes the process.
        _winEventProc = OnWinEvent;
        var proc = _winEventProc!;
        var hooks = new[]
        {
            SetWinEventHook(0x8001, 0x8003, IntPtr.Zero, proc, 0, 0, 0x2), // DESTROY..HIDE (SHOW in between)
            SetWinEventHook(0x8017, 0x8018, IntPtr.Zero, proc, 0, 0, 0x2), // CLOAKED, UNCLOAKED
            SetWinEventHook(0x800B, 0x800B, IntPtr.Zero, proc, 0, 0, 0x2), // LOCATIONCHANGE
            SetWinEventHook(0x0003, 0x0003, IntPtr.Zero, proc, 0, 0, 0),   // SYSTEM_FOREGROUND (own process included)
        };
        bool hooksOk = hooks.All(h => h != IntPtr.Zero);
        if (!hooksOk) Log("some WinEvent hooks unavailable; the faster polling fallback stays active");
        int safetyScanMs = hooksOk ? SafetyScanMs : SafetyScanNoHooksMs;
        try
        {
            long scanDue = 0, layoutDue = 0, lastScan = 0;
            _fgChanged = 1; _fullscreenAt = -FullscreenRecheckMs; _lightAt = -ThemeCacheMs;   // fresh readings after a (re)start
            while (!ct.IsCancellationRequested)
            {
                long now = Clock.ElapsedMilliseconds;
                bool anyShown = AnyShown();
                try
                {
                    if (anyShown) Follow();
                    if (System.Threading.Interlocked.Exchange(ref _windowsChanged, 0) != 0) scanDue = Math.Min(scanDue, lastScan + RescanGapMs);   // event: rescan soon, but not on every event
                    if (now >= scanDue)
                    {
                        lastScan = now;
                        bool changed = UpdateRunning(out bool pending);
                        scanDue = now + (pending ? 60 : safetyScanMs);   // pending = close being confirmed; the WinEvent hooks drive the rest, this is only a safety net
                        if (changed) layoutDue = 0;             // new/removed group: lay out immediately
                    }
                    if (now >= layoutDue)
                    {
                        if (!MouseDown()) Layout(uia);
                        layoutDue = now + (anyShown ? 1000 : 300);
                        if (_lastScanMs > 80) layoutDue = Clock.ElapsedMilliseconds + 3000;   // explorer is busy (an unpin or a slide): leave it alone for a while
                    }
                }
                catch (Exception ex) { Log("tick: " + ex.Message); }

                anyShown = AnyShown();   // this tick may have shown or hidden a dot
                if (anyShown != periodOn) { if (anyShown) timeBeginPeriod(1); else timeEndPeriod(1); periodOn = anyShown; }
                MsgWaitForMultipleObjects(0, IntPtr.Zero, false, anyShown ? 8u : 30u, 0x4FF /* QS_ALLINPUT */);   // hook events also wake this
                while (PeekMessage(out var m, IntPtr.Zero, 0, 0, 1)) { TranslateMessage(ref m); DispatchMessage(ref m); }
                if (System.Threading.Interlocked.Exchange(ref _taskbarLocationChanged, 0) != 0 && AnyShown())
                {
                    try { Follow(); } catch (Exception ex) { Log("event follow: " + ex.Message); }
                }
            }
        }
        finally
        {
            foreach (var h in hooks) if (h != IntPtr.Zero) UnhookWinEvent(h);
            GC.KeepAlive(_winEventProc);   // only after every hook is removed
            if (periodOn) timeEndPeriod(1);
            foreach (var n in _overlays.Keys.ToList()) DestroyOverlay(n);
            _running.Clear(); _missingSince.Clear(); _presentSince.Clear();
            if (_cache != null) { Marshal.ReleaseComObject(_cache); _cache = null; }
            Marshal.ReleaseComObject(uia);
        }
    }

    // which pinned groups have a running member app
    private bool UpdateRunning(out bool pending)
    {
        pending = false; bool changed = false;
        _groups = PinnedGroups();
        var wins = Wins(true, fresh: true);
        long now = Clock.ElapsedMilliseconds;

        var uwp = string.Join(", ", wins.Where(w => Path.GetFileName(w.Path).Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
                                        .Select(w => w.Aumid ?? "(none)").OrderBy(a => a));
        if (uwp != _uwpSig) { _uwpSig = uwp; Log("Store app windows (AUMID): " + (uwp.Length == 0 ? "-" : uwp)); }
        var pkg = string.Join(", ", wins.Where(w => w.ProcAumid != null).Select(w => $"{Path.GetFileName(w.Path)} win={w.Aumid ?? "(none)"} proc={w.ProcAumid}").OrderBy(a => a));
        if (pkg != _pkgSig) { _pkgSig = pkg; Log("Packaged app windows: " + (pkg.Length == 0 ? "-" : pkg)); }   // compare with the group's member AUMID   // compare with the group's member AUMID if a Store app is not detected

        foreach (var (name, g) in _groups)
        {
            bool hasMine = false;
            foreach (var w in wins)
                if (!IsOwnWindow(w.Hwnd) && g.Members.Any(m => (!IsExplorer(w.Path) || m.IsExplorerLocation) && Matches(m, w))) { hasMine = true; break; }

            if (!hasMine) _presentSince.Remove(name);
            if (hasMine)
            {
                _missingSince.Remove(name);
                if (!_running.Contains(name))
                {
                    if (!_presentSince.TryGetValue(name, out long first)) _presentSince[name] = first = now;
                    if (now - first >= OpenDelayMs) { _presentSince.Remove(name); _running.Add(name); changed = true; }
                    else pending = true;   // still opening: keep polling
                }
            }
            else if (_running.Contains(name))
            {
                if (!_missingSince.TryGetValue(name, out long since)) _missingSince[name] = since = now;
                if (now - since >= CloseConfirmMs)   // still gone after confirmation: hide at once, don't wait for Layout
                {
                    _running.Remove(name); _missingSince.Remove(name); HideOverlay(name); changed = true;
                }
                else pending = true;
            }
        }
        foreach (var n in _running.Where(n => !_groups.ContainsKey(n)).ToList())   // group unpinned or removed
        { _running.Remove(n); _missingSince.Remove(n); HideOverlay(n); changed = true; }
        return changed;
    }

    // place one overlay per running group over its taskbar button
    private void Layout(IUIAutomation uia)
    {
        foreach (var n in _overlays.Where(kv => !_running.Contains(kv.Key) && !kv.Value.Fading).Select(kv => kv.Key).ToList()) DestroyOverlay(n);   // a dot still fading out is destroyed by a later layout
        if (_running.Count == 0) return;

        var buttons = FindButtons(uia);
        try
        {
            bool fullscreen = ForegroundIsFullscreenCached(Clock.ElapsedMilliseconds);
            foreach (var name in _running)
            {
                var b = MatchButton(name, _groups[name], buttons, _groups.Keys);
                if (fullscreen || b == null || !RectVisible(b.Rect, b.Dpi)) continue;   // hiding is Follow's job (with a grace time): UI Automation can briefly lose the buttons while Start is open
                ShowOverlay(name, b);
            }
        }
        finally   // release the elements the overlays did not keep
        {
            var kept = new HashSet<object>(ReferenceEqualityComparer.Instance);
            foreach (var o in _overlays.Values) if (o.El != null) kept.Add(o.El);
            foreach (var b in buttons)
                if (b.El != null && !kept.Contains(b.El)) { try { Marshal.ReleaseComObject(b.El); } catch { } }
        }
    }

    // Fast path: re-read the button rect from its cached UIA element. A WinEvent location hook requests an
    // immediate follow on taskbar changes; this short-interval polling remains as a fallback.
    private void Follow()
    {
        long now = Clock.ElapsedMilliseconds;
        bool fullscreen = ForegroundIsFullscreenCached(now);
        bool light = UsesLightTheme(now);
        bool flyoutClosed = _flyoutWas && !_flyout; _flyoutWas = _flyout;
        foreach (var (name, o) in _overlays)
        {
            if (o.Fading) StepFade(o, now);
            if (!o.Shown) continue;
            if (flyoutClosed) { o.ZCheckAt = 0; o.LastRaise = 0; o.RaiseUntil = now + 800; }   // Start/Quick Settings just closed: put the dot back above the taskbar at once
            if (!fullscreen && now - o.LastRead >= (MouseDown() ? UiaDragMs : UiaReadMs)) { o.LastRead = now; o.TargetOk = UpdateTarget(o); }
            if (fullscreen || !o.TargetOk)
            {
                if (o.LostSince == 0) o.LostSince = now;
                if (now - o.LostSince >= HideGraceMs) HideOverlay(name);   // only if it lasts: Start/Search cause brief false readings
                continue;
            }
            o.LostSince = 0;
            if (light != o.Light) Render(o, light);
            MoveToward(o, now);
            if (!o.Settling) KeepAboveTaskbar(o, now);
        }
    }

    // The taskbar is topmost too and is put back above the dot when focus changes. Check often and re-raise at once;
    // the walk is short because the dot is normally at the top of the topmost windows.
    private void KeepAboveTaskbar(Overlay o, long now)
    {
        if (now < o.ZCheckAt) return;
        o.ZCheckAt = now + 50;
        bool below = false;
        int n = 0;
        for (var w = GetWindow(o.Hwnd, 3 /* GW_HWNDPREV */); w != IntPtr.Zero && n < 300; w = GetWindow(w, 3), n++)
        {
            if (!IsWindowVisible(w)) continue;
            var cls = new StringBuilder(64); GetClassName(w, cls, cls.Capacity);
            if (cls.ToString() is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") { below = true; break; }
        }
        if (below)
        {
            SetWindowPos(o.Hwnd, (IntPtr)(-1) /* HWND_TOPMOST */, 0, 0, 0, 0, 0x53 /* NOMOVE | NOSIZE | NOACTIVATE | SHOWWINDOW */);
            if (!o.ZBelow) { var fg = GetForegroundWindow(); Log(() => $"dot was below the taskbar, re-raised (foreground: {FgDescription(fg)})"); }   // logged once per cover, not per retry
        }
        o.ZBelow = below;
    }

    private static string FgDescription(IntPtr fg)
    {
        if (fg == IntPtr.Zero) return "(none)";
        var cls = new StringBuilder(64); GetClassName(fg, cls, cls.Capacity);
        GetWindowThreadProcessId(fg, out uint pid);
        return $"{cls} / {Path.GetFileName(ImagePath((int)pid) ?? "?")}";
    }

    private bool UpdateTarget(Overlay o)
    {
        var el = o.El;
        if (el == null) return false;
        try
        {
            if (el.get_CurrentBoundingRectangle(out RECT r) != 0 || r.Right <= r.Left || r.Bottom <= r.Top)
                return true;   // transient read failure: keep the current spot
            if (!RectVisible(r, o.Dpi)) return false;
            o.Rect = r;
            Slide(o);
            return true;
        }
        catch { o.El = null; return false; }   // the button is gone: the next layout re-matches
    }

    // Recompute the fixed-width pill's destination from the current button rect and hide the dot while the icon moves.
    private static void Slide(Overlay o)
    {
        int w = Math.Max(4, Scale(DotWidth, (int)o.Dpi));
        int tx = o.Rect.Left + (o.Rect.Right - o.Rect.Left - w) / 2;
        int ty = o.Rect.Bottom - Scale(DotTop, (int)o.Dpi);
        if (tx == o.TX && ty == o.TY) return;

        // UIA can wobble by a pixel while the taskbar is laying out its buttons. Ignore that noise.
        bool dragging = (GetAsyncKeyState(0x01 /* VK_LBUTTON */) & 0x8000) != 0;
        int noise = 1;
        if (Math.Abs(tx - o.TX) <= noise && Math.Abs(ty - o.TY) <= noise) return;
        o.TX = tx; o.TY = ty;
        if (!o.Shown || (o.CX == int.MinValue && !o.Settling)) return;
        long now = Clock.ElapsedMilliseconds;
        if (!o.Settling)
        {
            double dip = Math.Sqrt((double)(tx - o.CX) * (tx - o.CX) + (double)(ty - o.CY) * (ty - o.CY)) * 96.0 / Math.Max(1u, o.Dpi);
            if (!dragging && dip < MinHideDip) return;   // small settle: MoveToward just snaps (a drag hides at any size)
            BeginFade(o, now);                           // the icon is moving: the dot fades out and stays hidden until it has arrived
        }
        o.Popping = false;
        o.Settling = true; o.SawChange = false; o.Snap = null; o.SettleStart = o.LastChange = now;   // (re)start watching the button
    }

    // arrived = the icon area changed (the icon moved in) and then stopped changing
    private static bool Arrived(Overlay o, long now)
    {
        if (now - o.SettleStart >= MaxHideMs) return true;
        var snap = CaptureIconArea(o);
        if (snap == null) return now - o.SettleStart >= NoChangeMs;
        if (o.Snap != null && !snap.AsSpan().SequenceEqual(o.Snap)) { o.SawChange = true; o.LastChange = now; }
        o.Snap = snap;
        return o.SawChange ? now - o.LastChange >= StillMs : now - o.SettleStart >= (o.Appearing ? AppearMs : NoChangeMs);
    }

    // the screen pixels of the button above the dot's strip (the compositor's picture, so a running slide shows up)
    private static byte[]? CaptureIconArea(Overlay o)
    {
        int w = o.Rect.Right - o.Rect.Left, h = o.Rect.Bottom - o.Rect.Top - Scale(DotTop, (int)o.Dpi);
        if (w <= 0 || h <= 0) return null;
        IntPtr screen = GetDC(IntPtr.Zero), dc = CreateCompatibleDC(screen), bmp = IntPtr.Zero;
        try
        {
            var bmi = new BITMAPINFOHEADER { biSize = 40, biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
            bmp = CreateDIBSection(IntPtr.Zero, ref bmi, 0, out IntPtr bits, IntPtr.Zero, 0);
            if (bmp == IntPtr.Zero) return null;
            var old = SelectObject(dc, bmp);
            bool ok = BitBlt(dc, 0, 0, w, h, screen, o.Rect.Left, o.Rect.Top, 0x00CC0020 /* SRCCOPY */);
            SelectObject(dc, old);
            if (!ok) return null;
            var buf = new byte[w * h * 4];
            Marshal.Copy(bits, buf, 0, buf.Length);
            return buf;
        }
        finally { if (bmp != IntPtr.Zero) DeleteObject(bmp); DeleteDC(dc); ReleaseDC(IntPtr.Zero, screen); }
    }

    private void MoveToward(Overlay o, long now)
    {
        if (o.Settling)
        {
            if (MouseDown()) { o.SettleStart = o.LastChange = now; o.Snap = null; o.SawChange = false; return; }   // still dragging: stay hidden, settle after release
            if (now - o.LastCap < CaptureMs) return;   // a screen capture every tick would load the compositor
            o.LastCap = now;
            if (!Arrived(o, now)) return;   // the icon is still sliding: the dot stays hidden
            if (o.Fading) return;           // arrived, but the dot is still fading out: let it finish first
            o.Settling = o.Appearing = false; o.CX = int.MinValue;   // arrived: force the move below so the dot is shown again
            o.RaiseUntil = now + 800; o.LastRaise = now;
            o.Popping = true; o.PopStart = now;   // it comes back with a fade + pop instead of appearing at once
            StepPop(o, now);                      // first frame (invisible) is in place before the window is shown
        }
        int nx = o.TX, ny = o.TY;   // glued to the button
        if (now < o.RaiseUntil && now - o.LastRaise >= 40)   // the taskbar is topmost too and can cover the dot right after a slide
        {
            o.LastRaise = now;
            SetWindowPos(o.Hwnd, (IntPtr)(-1), 0, 0, 0, 0, 0x53 /* NOMOVE | NOSIZE | NOACTIVATE | SHOWWINDOW */);
        }
        if (nx != o.CX || ny != o.CY)
        {
            SetWindowPos(o.Hwnd, (IntPtr)(-1) /* HWND_TOPMOST */, nx, ny, 0, 0, 0x51u /* NOSIZE | NOACTIVATE | SHOWWINDOW */);
            o.CX = nx; o.CY = ny;
        }
        if (o.Popping) StepPop(o, now);
    }

    // the reverse of the pop-in: the window is hidden only once the fade-out has finished
    private static void BeginFade(Overlay o, long now)
    {
        if (o.Fading) return;
        if (!IsWindowVisible(o.Hwnd) || o.CX == int.MinValue) { ShowWindow(o.Hwnd, 0); return; }   // nothing on screen to fade
        o.Popping = false; o.Fading = true; o.FadeStart = now;
    }

    private static void StepFade(Overlay o, long now)
    {
        double t = Math.Clamp((now - o.FadeStart) / (double)FadeMs, 0.0, 1.0);
        if (t >= 1.0) { o.Fading = false; ShowWindow(o.Hwnd, 0); Render(o, o.Light); return; }   // done: hide, and leave a full-size picture for the next appearance
        Render(o, o.Light, 1.0 - (1.0 - PopFromScale) * t * t, (int)Math.Round(255 * (1.0 - t)));   // ease-in shrink, linear fade
    }

    // one frame of the pop-in: alpha eases in, the pill grows from PopFromScale with a slight overshoot, always centred on its spot
    private static void StepPop(Overlay o, long now)
    {
        double t = Math.Clamp((now - o.PopStart) / (double)PopMs, 0.0, 1.0);
        if (t >= 1.0) { o.Popping = false; Render(o, o.Light); return; }   // final frame: full size, full opacity
        double u = t - 1.0;
        double back = 1.0 + 2.2 * u * u * u + 1.2 * u * u;                    // ease-out-back: reaches 1.0 with a small overshoot on the way
        double fade = 1.0 + u * u * u;                                         // ease-out cubic
        Render(o, o.Light, PopFromScale + (1.0 - PopFromScale) * back, (int)Math.Round(255 * Math.Clamp(fade, 0.0, 1.0)));
    }

    // A group name can be a prefix of another ("Apps" and "Apps - Copy"), so every test must tell them apart:
    // the pin's file name is matched on a path boundary, an AUMID only when it is unique, and a name prefix
    // only when no longer group name claims the same button.
    private static Button? MatchButton(string name, PinnedGroup g, List<Button> buttons, IEnumerable<string> allNames)
    {
        bool IsPinPath(string id)
        {
            string file = name + ".lnk";
            for (int i = id.IndexOf(file, StringComparison.OrdinalIgnoreCase); i >= 0; i = id.IndexOf(file, i + 1, StringComparison.OrdinalIgnoreCase))
                if (i == 0 || id[i - 1] is '\\' or '/') return true;
            return false;
        }
        bool NameIs(string n, string group) => n.Equals(group, StringComparison.OrdinalIgnoreCase) ||
                                               n.StartsWith(group + " ", StringComparison.OrdinalIgnoreCase);

        var hit = buttons.FirstOrDefault(b => IsPinPath(b.Id));
        if (hit != null) return hit;

        if (g.Aumid != null)
        {
            var byAumid = buttons.Where(b => b.Id.Contains(g.Aumid, StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
            if (byAumid.Count == 1) return byAumid[0];   // two buttons with the same AUMID cannot be told apart by it
        }

        hit = buttons.FirstOrDefault(b => b.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        hit ??= buttons.FirstOrDefault(b => NameIs(b.Name, name) &&
                    !allNames.Any(o => o.Length > name.Length && NameIs(b.Name, o)));
        return hit;
    }

    // Properties FindButtons needs, fetched together with the elements (ids: ControlType, Name, AutomationId, BoundingRectangle).
    // Without this every element costs 4 synchronous calls into explorer's UI thread, and a scan during an unpin
    // animation starved it until Windows closed it (Event 1002).
    private IUIAutomationCacheRequest? _cache;
    private long _lastScanMs;
    private IUIAutomationCacheRequest? GetCache(IUIAutomation uia)
    {
        if (_cache != null) return _cache;
        if (uia.CreateCacheRequest(out var c) != 0 || c == null) return null;
        c.AddProperty(30003); c.AddProperty(30005); c.AddProperty(30011); c.AddProperty(30001);
        return _cache = c;
    }

    // every button of every taskbar (UI Automation control type 50000 = Button)
    private List<Button> FindButtons(IUIAutomation uia)
    {
        var res = new List<Button>();
        var cache = GetCache(uia);
        if (cache == null || uia.CreateTrueCondition(out var all) != 0 || all == null) return res;
        long t0 = Clock.ElapsedMilliseconds;
        try
        {
            foreach (var cls in new[] { "Shell_TrayWnd", "Shell_SecondaryTrayWnd" })
            {
                IntPtr tray = IntPtr.Zero;
                while ((tray = FindWindowEx(IntPtr.Zero, tray, cls, null)) != IntPtr.Zero)
                {
                    IUIAutomationElement? root = null; IUIAutomationElementArray? arr = null;
                    try
                    {
                        if (uia.ElementFromHandle(tray, out root) != 0 || root == null) continue;
                        if (root.FindAllBuildCache(4 /* TreeScope_Descendants */, all, cache, out arr) != 0 || arr == null) continue;   // one call: every property below comes from the cache, not from explorer
                        uint dpi = GetDpiForWindow(tray); if (dpi == 0) dpi = 96;
                        arr.get_Length(out int count);
                        for (int i = 0; i < count; i++)
                        {
                            IUIAutomationElement? e = null;
                            try
                            {
                                if (arr.GetElement(i, out e) != 0 || e == null) continue;
                                if (e.get_CachedControlType(out int type) != 0 || type != 50000) continue;
                                e.get_CachedName(out string? name);
                                e.get_CachedAutomationId(out string? id);
                                if (id != null && (id.Contains("SystemTrayIcon", StringComparison.OrdinalIgnoreCase)
                                                || id.Contains("NotifyItemIcon", StringComparison.OrdinalIgnoreCase))) continue;   // tray icons share the group's name
                                if (e.get_CachedBoundingRectangle(out RECT r) != 0 || r.Right <= r.Left || r.Bottom <= r.Top) continue;
                                res.Add(new Button(name ?? "", id ?? "", r, dpi, e));
                                e = null;   // ownership moves to the button; Layout releases what no overlay kept
                            }
                            finally { if (e != null) Marshal.ReleaseComObject(e); }
                        }
                    }
                    finally
                    {
                        if (arr != null) Marshal.ReleaseComObject(arr);
                        if (root != null) Marshal.ReleaseComObject(root);
                    }
                }
            }
        }
        finally { Marshal.ReleaseComObject(all); _lastScanMs = Clock.ElapsedMilliseconds - t0; }

        var sig = string.Join("|", res.Select(b => b.Name + "#" + b.Id));   // log the buttons whenever they change: this is how a pin's Name/AutomationId is found
        if (sig != _buttonSig)
        {
            _buttonSig = sig;
            foreach (var b in res) Log($"taskbar button: name='{b.Name}' id='{b.Id}' rect={b.Rect.Left},{b.Rect.Top},{b.Rect.Right},{b.Rect.Bottom}");
        }
        return res;
    }

    // hidden taskbar (auto-hide) or a button off every monitor: no dot
    private static bool RectVisible(RECT r, uint dpi)
    {
        var c = new POINT { x = (r.Left + r.Right) / 2, y = (r.Top + r.Bottom) / 2 };
        var mon = MonitorFromPoint(c, 0 /* MONITOR_DEFAULTTONULL */);
        if (mon == IntPtr.Zero) return false;
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(mon, ref mi)) return false;
        return r.Bottom <= mi.rcMonitor.Bottom && r.Top < mi.rcMonitor.Bottom - (int)(8 * dpi / 96);
    }

    // The full-screen answer only changes when the foreground window changes, or when it moves or resizes: the WinEvent hook
    // flags those (_fgChanged), and a slow recheck stays behind it as a safety net.
    private const int FullscreenRecheckMs = 250;
    private int _fgChanged = 1;
    private bool _fullscreen; private long _fullscreenAt = -FullscreenRecheckMs;
    private bool ForegroundIsFullscreenCached(long now)
    {
        if (System.Threading.Interlocked.Exchange(ref _fgChanged, 0) != 0 || now - _fullscreenAt >= FullscreenRecheckMs)
        { _fullscreen = ForegroundIsFullscreen(); _flyout = ForegroundIsFlyout(); _fullscreenAt = now; }
        return _fullscreen;
    }

    private static bool ForegroundIsFullscreen()
    {
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero) return false;
        var cls = new StringBuilder(64);
        GetClassName(fg, cls, cls.Capacity);
        var c = cls.ToString();
        if (c is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return false;
        if (!GetWindowRect(fg, out var r)) return false;
        var mon = MonitorFromWindow(fg, 2 /* MONITOR_DEFAULTTONEAREST */);
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (mon == IntPtr.Zero || !GetMonitorInfo(mon, ref mi)) return false;
        if (!(r.Left <= mi.rcMonitor.Left && r.Top <= mi.rcMonitor.Top && r.Right >= mi.rcMonitor.Right && r.Bottom >= mi.rcMonitor.Bottom)) return false;

        // Start, Search, Task View and Alt+Tab are full-screen windows of the shell, but the taskbar is still there: keep the dot
        GetWindowThreadProcessId(fg, out uint pid);
        string? img = ImagePath((int)pid);
        string exe = Path.GetFileNameWithoutExtension(img ?? "");
        bool shellUi = exe.Equals("explorer", StringComparison.OrdinalIgnoreCase) || exe.Equals("StartMenuExperienceHost", StringComparison.OrdinalIgnoreCase) ||
                       exe.Equals("SearchHost", StringComparison.OrdinalIgnoreCase) || exe.Equals("SearchApp", StringComparison.OrdinalIgnoreCase) ||
                       exe.Equals("ShellExperienceHost", StringComparison.OrdinalIgnoreCase) ||
                       IsUnderWindowsDir(img);   // any other shell host (e.g. ShellHost.exe on newer Windows 11) lives under %WINDIR%
        string key = $"{c} / {exe}";
        if (key != _lastFullscreen) { _lastFullscreen = key; Log($"full-screen foreground window: {key} -> {(shellUi ? "shell UI, dot stays" : "dot hidden")}"); }
        return !shellUi;
    }
    private static string? _lastFullscreen;
    // Start, Search and Quick Settings / notification centre run in these shell hosts
    private static bool ForegroundIsFlyout()
    {
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero) return false;
        GetWindowThreadProcessId(fg, out uint pid);
        string exe = Path.GetFileNameWithoutExtension(ImagePath((int)pid) ?? "");
        return exe.Equals("StartMenuExperienceHost", StringComparison.OrdinalIgnoreCase) || exe.Equals("SearchHost", StringComparison.OrdinalIgnoreCase) ||
               exe.Equals("SearchApp", StringComparison.OrdinalIgnoreCase) || exe.Equals("ShellExperienceHost", StringComparison.OrdinalIgnoreCase);
    }
    private static bool MouseDown() => (GetAsyncKeyState(0x01 /* VK_LBUTTON */) & 0x8000) != 0;
    private static bool IsUnderWindowsDir(string? path) =>
        path != null && path.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\", StringComparison.OrdinalIgnoreCase);

    // ── overlay windows ──
    private void ShowOverlay(string name, Button b)
    {
        if (_overlays.TryGetValue(name, out var dead) && !IsWindow(dead.Hwnd))   // the window is gone (e.g. explorer restarted): recreate it
        {
            Log($"overlay for '{name}' was destroyed (taskbar restarted?), recreating");
            if (dead.El != null) try { Marshal.ReleaseComObject(dead.El); } catch { }
            _overlays.Remove(name);
        }
        if (!_overlays.TryGetValue(name, out var o))
        {
            // layered | topmost | transparent (click-through) | toolwindow (no taskbar button, no Alt+Tab) | noactivate
            IntPtr h = CreateWindowEx(0x080800A8, "STATIC", "RunningIndicator", 0x80000000 /* WS_POPUP */, 0, 0, 1, 1,
                IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            if (h == IntPtr.Zero) { Log($"CreateWindowEx failed for '{name}'"); return; }
            o = new Overlay { Hwnd = h };
            _overlays[name] = o;
            Log($"overlay created for '{name}'");
        }

        if (!ReferenceEquals(o.El, b.El))
        {
            var old = o.El; o.El = b.El;
            if (old != null) try { Marshal.ReleaseComObject(old); } catch { }
        }

        o.Rect = b.Rect; o.Dpi = b.Dpi;
        Slide(o);
        bool light = UsesLightTheme(Clock.ElapsedMilliseconds);
        if (o.W == 0 || light != o.Light) Render(o, light);

        if (!o.Shown)   // a new window makes the taskbar rearrange, so the first rect can be wrong: appear only once the button has been still
        {
            long now = Clock.ElapsedMilliseconds;
            o.CX = int.MinValue; o.Settling = o.Appearing = true; o.SawChange = false; o.Snap = null; o.SettleStart = o.LastChange = now;
            o.Fading = false; ShowWindow(o.Hwnd, 0);   // (cancels a fade-out still running)
        }
        else if (!o.Settling) SetWindowPos(o.Hwnd, (IntPtr)(-1) /* HWND_TOPMOST */, 0, 0, 0, 0, 0x53 /* NOMOVE | NOSIZE | NOACTIVATE | SHOWWINDOW */);   // the taskbar is topmost too, so re-raise
        o.Shown = true;
    }

    private void HideOverlay(string name, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        if (_overlays.TryGetValue(name, out var o) && o.Shown)
        {
            o.Shown = false; o.Settling = false; o.LostSince = 0; o.Popping = false;
            BeginFade(o, Clock.ElapsedMilliseconds);   // shrinks and fades out, then hides (Follow keeps stepping it)
            var fg = GetForegroundWindow();   // only the handle is read here; the process lookup happens on the log thread
            Log(() => $"dot hidden for '{name}' (HideOverlay called from line {line}, foreground: {FgDescription(fg)})");   // diagnostic
        }
    }

    private void DestroyOverlay(string name)
    {
        if (!_overlays.Remove(name, out var o)) return;
        if (o.El != null) { try { Marshal.ReleaseComObject(o.El); } catch { } o.El = null; }
        o.Fading = false; ShowWindow(o.Hwnd, 0);
        DestroyWindow(o.Hwnd);
        Log($"overlay destroyed for '{name}'");
    }

    // the registry is read at most once per ThemeCacheMs, not on every follow tick
    private const int ThemeCacheMs = 1000;
    private bool _light; private long _lightAt = -ThemeCacheMs;
    private bool UsesLightTheme(long now)
    {
        if (now - _lightAt >= ThemeCacheMs) { _light = SystemUsesLightTheme(); _lightAt = now; }
        return _light;
    }

    private static bool SystemUsesLightTheme()
    {
        try
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return k?.GetValue("SystemUsesLightTheme") is int v && v != 0;
        }
        catch { return false; }
    }

    // a pill with anti-aliased ends, premultiplied alpha, pushed to the layered window together with its position
    private static void Render(Overlay o, bool light, double scale = 1.0, int alpha = 255)
    {
        int fw = Math.Max(4, Scale(DotWidth, (int)o.Dpi)), fh = Math.Max(2, Scale(DotHeight, (int)o.Dpi));   // full size
        int w = Math.Max(2, (int)Math.Round(fw * scale)), h = Math.Max(1, (int)Math.Round(fh * scale));       // size of this frame
        var bmi = new BITMAPINFOHEADER { biSize = 40, biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
        IntPtr bmp = CreateDIBSection(IntPtr.Zero, ref bmi, 0, out IntPtr bits, IntPtr.Zero, 0);
        if (bmp == IntPtr.Zero) return;
        IntPtr dc = CreateCompatibleDC(IntPtr.Zero);
        int col = IndicatorColor(light);   // fixed neutral color; never use the active accent
        try
        {
            var px = new int[w * h];
            double r = h / 2.0;
            int cr = col >> 16 & 0xFF, cg = col >> 8 & 0xFF, cb = col & 0xFF;
            for (int yy = 0; yy < h; yy++)
                for (int xx = 0; xx < w; xx++)
                {
                    double cx = Math.Clamp(xx + 0.5, r, w - r);
                    double dist = Math.Sqrt((xx + 0.5 - cx) * (xx + 0.5 - cx) + (yy + 0.5 - r) * (yy + 0.5 - r));
                    int a = (int)(Math.Clamp(r + 0.5 - dist, 0, 1) * 255);
                    px[yy * w + xx] = (a << 24) | (cr * a / 255 << 16) | (cg * a / 255 << 8) | (cb * a / 255);
                }
            Marshal.Copy(px, 0, bits, px.Length);

            var old = SelectObject(dc, bmp);
            int x = (o.CX == int.MinValue ? o.TX : o.CX) + (fw - w) / 2, y = (o.CX == int.MinValue ? o.TY : o.CY) + (fh - h) / 2;
            var dst = new POINT { x = x, y = y }; var size = new SIZE { cx = w, cy = h }; var src = new POINT();
            var bf = new BLENDFUNCTION { SourceConstantAlpha = (byte)Math.Clamp(alpha, 0, 255), AlphaFormat = 1 /* AC_SRC_ALPHA */ };
            UpdateLayeredWindow(o.Hwnd, IntPtr.Zero, ref dst, ref size, dc, ref src, 0, ref bf, 2 /* ULW_ALPHA */);
            SelectObject(dc, old);
        }
        finally { DeleteDC(dc); DeleteObject(bmp); }
        o.W = fw; o.H = fh; o.Light = light;
    }

    // The indicator deliberately keeps a neutral theme-aware color, including while an app is foregrounded.
    private static int IndicatorColor(bool light) => light ? 0x767676 : 0x9B9B9B;

    private static string? AumidOfFileSafe(string path) { try { return AumidOfFile(path); } catch { return null; } }

    private static bool IsExplorer(string path) =>
        Path.GetFileName(path).Equals("explorer.exe", StringComparison.OrdinalIgnoreCase);

    // pinned groups only (an unpinned group has no button to merge into) and their member apps
    private Dictionary<string, PinnedGroup> PinnedGroups()
    {
        var res = new Dictionary<string, PinnedGroup>(StringComparer.OrdinalIgnoreCase);
        if (_cfgFile == null || !File.Exists(_cfgFile)) _cfgFile = FindConfig();
        if (_cfgFile == null) return res;

        var stamp = File.GetLastWriteTimeUtc(_cfgFile);
        long nowMs = Clock.ElapsedMilliseconds;
        if (stamp != _cfgStamp || (_incomplete && nowMs >= _retryAt))
        {
            _retryAt = nowMs + 2000;
            var read = ReadGroups(_cfgFile);   // null while the host is still writing the file: retry next tick
            if (read != null) { _groupMembers = read; _cfgStamp = stamp; }
        }

        string pinnedDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Microsoft", "Internet Explorer", "Quick Launch", "User Pinned", "TaskBar");

        foreach (var (name, members) in _groupMembers)
        {
            string pinned = Path.Combine(pinnedDir, name + ".lnk");
            if (!File.Exists(pinned)) continue;
            var ps = File.GetLastWriteTimeUtc(pinned);
            if (!_pinAumid.TryGetValue(name, out var seen) || seen.Stamp != ps)   // re-read if the host rewrites the pin
            {
                string? aumid = AumidOfFileSafe(pinned);   // read only: the taskbar button's AutomationId carries it when the pin has one
                Log($"pin '{name}' AUMID={aumid ?? "(none)"}");
                _pinAumid[name] = (ps, aumid);
            }
            res[name] = new PinnedGroup(members, pinned, _pinAumid[name].Aumid);
        }
        return res;
    }

    // the host's groups file: debug builds keep it in <exe dir>\config, installed builds in %LOCALAPPDATA%\AppGroup
    private static string? FindConfig()
    {
        var roots = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "config"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AppGroup"),
        };
        foreach (var root in roots)
        {
            if (!Directory.Exists(root)) continue;
            foreach (var f in Directory.GetFiles(root, "*.json"))
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllBytes(f));
                    if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                        doc.RootElement.EnumerateObject().Any(g => g.Value.ValueKind == JsonValueKind.Object && g.Value.TryGetProperty("groupName", out _)))
                        return f;
                }
                catch { }
            }
        }
        return null;
    }

    private Dictionary<string, List<LinkInfo>>? ReadGroups(string file)
    {
        try
        {
            var res = new Dictionary<string, List<LinkInfo>>(StringComparer.OrdinalIgnoreCase);
            bool incomplete = false;
            using var doc = JsonDocument.Parse(File.ReadAllBytes(file));
            foreach (var g in doc.RootElement.EnumerateObject())
            {
                if (g.Value.ValueKind != JsonValueKind.Object || !g.Value.TryGetProperty("groupName", out var n)) continue;
                string? name = n.GetString();
                if (string.IsNullOrEmpty(name)) continue;
                var members = new List<LinkInfo>();
                if (g.Value.TryGetProperty("path", out var p) && p.ValueKind == JsonValueKind.Object)
                    foreach (var item in p.EnumerateObject())
                    {
                        if (InfoOfSafe(item.Name) is { } info) members.Add(info);   // missing files give null: skipped
                        else
                        {
                            var ex = Environment.ExpandEnvironmentVariables(item.Name);
                            if ((ex.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) || ex.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) && File.Exists(ex))
                                incomplete = true;   // exists but unreadable right now
                            else Log($"group '{name}': member not resolved: {item.Name}");
                        }
                    }
                res[name] = members;
            }
            var sum = string.Join(", ", res.Select(kv => $"{kv.Key}={kv.Value.Count}"));
            if (sum != _groupSig) { _groupSig = sum; foreach (var (gn, ms) in res) foreach (var m in ms) Log($"group '{gn}' member: aumid={m.Aumid ?? "-"} target={m.Target ?? "-"}"); Log($"groups read (members resolved): {sum}{(incomplete ? " [some unresolved, retrying]" : "")}"); }
            _incomplete = incomplete;
            return res;
        }
        catch { return null; }
    }

    // ── interop ──
    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void WinEventProc(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint eventThread, uint eventTime);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
    [DllImport("user32.dll", SetLastError = true)]
    static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr module, WinEventProc callback, uint processId, uint threadId, uint flags);
    [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint flags);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vKey);
    [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint ms);
    [DllImport("winmm.dll")] static extern uint timeEndPeriod(uint ms);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr h, int index);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool BringWindowToTop(IntPtr h);
    [DllImport("user32.dll")] static extern bool AttachThreadInput(uint from, uint to, bool attach);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int value, int size);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool QueryFullProcessImageName(IntPtr h, uint flags, StringBuilder sb, ref int size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern int GetApplicationUserModelId(IntPtr hProcess, ref uint length, StringBuilder id);
    [DllImport("ole32.dll")] static extern int PropVariantClear(ref PROPVARIANT pv);
    [DllImport("shell32.dll")]
    static extern int SHGetPropertyStoreForWindow(IntPtr hwnd, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IPropertyStore? ppv);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHGetPropertyStoreFromParsingName(string path, IntPtr pbc, int flags, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IPropertyStore? ppv);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateWindowEx(uint exStyle, string cls, string title, uint style, int x, int y, int w, int h,
        IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr h);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFOHEADER bmi, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, uint rop);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize; public int biWidth, biHeight; public ushort biPlanes, biBitCount; public uint biCompression, biSizeImage;
        public int biXPelsPerMeter, biYPelsPerMeter; public uint biClrUsed, biClrImportant;
    }
    [DllImport("user32.dll")] static extern bool PeekMessage(out MSG m, IntPtr h, uint min, uint max, uint remove);
    [DllImport("user32.dll")] static extern bool TranslateMessage(ref MSG m);
    [DllImport("user32.dll")] static extern IntPtr DispatchMessage(ref MSG m);
    [DllImport("user32.dll")] static extern uint MsgWaitForMultipleObjects(uint count, IntPtr handles, bool waitAll, uint ms, uint mask);
    [StructLayout(LayoutKind.Sequential)] private struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string? title);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr h, IntPtr dstDc, ref POINT dst, ref SIZE size, IntPtr srcDc, ref POINT src, uint key, ref BLENDFUNCTION bf, uint flags);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder sb, int max);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(POINT p, uint flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr mon, ref MONITORINFO mi);

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int x, y; }
    [StructLayout(LayoutKind.Sequential)] private struct SIZE { public int cx, cy; }
    [StructLayout(LayoutKind.Sequential)] private struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }
    [StructLayout(LayoutKind.Sequential)] private struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }

    // ── UI Automation (vtable order matters; unused slots are placeholders) ──
    [ComImport, Guid("e22ad333-b25f-460c-83d0-0581107395c9")] private class CUIAutomation { }   // CUIAutomation8: the older class does not offer IUIAutomation2 (timeouts)

    [ComImport, Guid("352ffba8-0973-437c-a61f-f64cafd81df9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationCondition { }

    [ComImport, Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomation
    {
        [PreserveSig] int S0(); [PreserveSig] int S1(); [PreserveSig] int S2();
        [PreserveSig] int ElementFromHandle(IntPtr hwnd, out IUIAutomationElement? element);
        [PreserveSig] int S4(); [PreserveSig] int S5(); [PreserveSig] int S6(); [PreserveSig] int S7(); [PreserveSig] int S8();
        [PreserveSig] int S9(); [PreserveSig] int S10(); [PreserveSig] int S11(); [PreserveSig] int S12(); [PreserveSig] int S13();
        [PreserveSig] int S14(); [PreserveSig] int S15(); [PreserveSig] int S16();
        [PreserveSig] int CreateCacheRequest(out IUIAutomationCacheRequest? cacheRequest);              // 17
        [PreserveSig] int CreateTrueCondition(out IUIAutomationCondition? condition);
    }

    [ComImport, Guid("b32a92b5-bc25-4078-9c08-d7ee95c48e03"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationCacheRequest
    {
        [PreserveSig] int AddProperty(int propertyId);
    }

    // IUIAutomation2 = IUIAutomation (slots 0-54) + these; only the two timeouts are used (slots 57-60)
    [ComImport, Guid("34723aff-0c9d-49d0-9896-7ab52df8cd8a"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomation2
    {
        [PreserveSig] int S0();
        [PreserveSig] int S1();
        [PreserveSig] int S2();
        [PreserveSig] int S3();
        [PreserveSig] int S4();
        [PreserveSig] int S5();
        [PreserveSig] int S6();
        [PreserveSig] int S7();
        [PreserveSig] int S8();
        [PreserveSig] int S9();
        [PreserveSig] int S10();
        [PreserveSig] int S11();
        [PreserveSig] int S12();
        [PreserveSig] int S13();
        [PreserveSig] int S14();
        [PreserveSig] int S15();
        [PreserveSig] int S16();
        [PreserveSig] int S17();
        [PreserveSig] int S18();
        [PreserveSig] int S19();
        [PreserveSig] int S20();
        [PreserveSig] int S21();
        [PreserveSig] int S22();
        [PreserveSig] int S23();
        [PreserveSig] int S24();
        [PreserveSig] int S25();
        [PreserveSig] int S26();
        [PreserveSig] int S27();
        [PreserveSig] int S28();
        [PreserveSig] int S29();
        [PreserveSig] int S30();
        [PreserveSig] int S31();
        [PreserveSig] int S32();
        [PreserveSig] int S33();
        [PreserveSig] int S34();
        [PreserveSig] int S35();
        [PreserveSig] int S36();
        [PreserveSig] int S37();
        [PreserveSig] int S38();
        [PreserveSig] int S39();
        [PreserveSig] int S40();
        [PreserveSig] int S41();
        [PreserveSig] int S42();
        [PreserveSig] int S43();
        [PreserveSig] int S44();
        [PreserveSig] int S45();
        [PreserveSig] int S46();
        [PreserveSig] int S47();
        [PreserveSig] int S48();
        [PreserveSig] int S49();
        [PreserveSig] int S50();
        [PreserveSig] int S51();
        [PreserveSig] int S52();
        [PreserveSig] int S53();
        [PreserveSig] int S54();
        [PreserveSig] int S55();
        [PreserveSig] int S56();
        [PreserveSig] int get_ConnectionTimeout(out uint ms);   // 57
        [PreserveSig] int put_ConnectionTimeout(uint ms);        // 58
        [PreserveSig] int get_TransactionTimeout(out uint ms);   // 59
        [PreserveSig] int put_TransactionTimeout(uint ms);       // 60
    }

    [ComImport, Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationElement
    {
        [PreserveSig] int S0(); [PreserveSig] int S1(); [PreserveSig] int S2();
        [PreserveSig] int FindAll(int scope, IUIAutomationCondition condition, out IUIAutomationElementArray? found);
        [PreserveSig] int S4();
        [PreserveSig] int FindAllBuildCache(int scope, IUIAutomationCondition condition, IUIAutomationCacheRequest cacheRequest, out IUIAutomationElementArray? found);   // 5
        [PreserveSig] int S6(); [PreserveSig] int S7(); [PreserveSig] int S8();
        [PreserveSig] int S9(); [PreserveSig] int S10(); [PreserveSig] int S11(); [PreserveSig] int S12(); [PreserveSig] int S13();
        [PreserveSig] int S14(); [PreserveSig] int S15(); [PreserveSig] int S16(); [PreserveSig] int S17();
        [PreserveSig] int get_CurrentControlType(out int type);                                         // 18
        [PreserveSig] int S19();
        [PreserveSig] int get_CurrentName([MarshalAs(UnmanagedType.BStr)] out string? name);            // 20
        [PreserveSig] int S21(); [PreserveSig] int S22(); [PreserveSig] int S23(); [PreserveSig] int S24(); [PreserveSig] int S25();
        [PreserveSig] int get_CurrentAutomationId([MarshalAs(UnmanagedType.BStr)] out string? id);      // 26
        [PreserveSig] int S27(); [PreserveSig] int S28(); [PreserveSig] int S29(); [PreserveSig] int S30(); [PreserveSig] int S31();
        [PreserveSig] int S32(); [PreserveSig] int S33(); [PreserveSig] int S34(); [PreserveSig] int S35(); [PreserveSig] int S36();
        [PreserveSig] int S37(); [PreserveSig] int S38(); [PreserveSig] int S39();
        [PreserveSig] int get_CurrentBoundingRectangle(out RECT rect);                                  // 40
        [PreserveSig] int S41(); [PreserveSig] int S42(); [PreserveSig] int S43(); [PreserveSig] int S44(); [PreserveSig] int S45(); [PreserveSig] int S46(); [PreserveSig] int S47(); [PreserveSig] int S48(); [PreserveSig] int S49();
        [PreserveSig] int get_CachedControlType(out int type);                                          // 50
        [PreserveSig] int S51();
        [PreserveSig] int get_CachedName([MarshalAs(UnmanagedType.BStr)] out string? name);             // 52
        [PreserveSig] int S53(); [PreserveSig] int S54(); [PreserveSig] int S55(); [PreserveSig] int S56(); [PreserveSig] int S57();
        [PreserveSig] int get_CachedAutomationId([MarshalAs(UnmanagedType.BStr)] out string? id);       // 58
        [PreserveSig] int S59(); [PreserveSig] int S60(); [PreserveSig] int S61(); [PreserveSig] int S62(); [PreserveSig] int S63(); [PreserveSig] int S64(); [PreserveSig] int S65(); [PreserveSig] int S66(); [PreserveSig] int S67(); [PreserveSig] int S68(); [PreserveSig] int S69(); [PreserveSig] int S70(); [PreserveSig] int S71();
        [PreserveSig] int get_CachedBoundingRectangle(out RECT rect);                                   // 72
    }

    [ComImport, Guid("14314595-b4bc-4055-95f2-58f2e42c9855"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationElementArray
    {
        [PreserveSig] int get_Length(out int length);
        [PreserveSig] int GetElement(int index, out IUIAutomationElement? element);
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)] private struct PROPERTYKEY { public Guid fmtid; public uint pid; }
    [StructLayout(LayoutKind.Explicit, Size = 24)] private struct PROPVARIANT { [FieldOffset(0)] public ushort vt; [FieldOffset(8)] public IntPtr p; }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PROPERTYKEY key);
        [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);
        [PreserveSig] int SetValue(ref PROPERTYKEY key, ref PROPVARIANT pv);
        [PreserveSig] int Commit();
    }

    [ComImport, Guid("a5cd92ff-29be-454c-8d04-d82879fb3f1b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IVirtualDesktopManager
    {
        [PreserveSig] int IsWindowOnCurrentVirtualDesktop(IntPtr topLevelWindow, [MarshalAs(UnmanagedType.Bool)] out bool onCurrentDesktop);
        [PreserveSig] int GetWindowDesktopId(IntPtr topLevelWindow, out Guid desktopId);
        [PreserveSig] int MoveWindowToDesktop(IntPtr topLevelWindow, ref Guid desktopId);
    }
    [ComImport, Guid("aa509086-5ca9-4c25-8f95-589d3c07b48a")] private class VirtualDesktopManagerCom { }
}