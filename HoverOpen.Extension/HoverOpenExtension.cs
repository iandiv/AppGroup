#nullable enable
using AppGroup.Extensibility;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Com;
using Windows.Win32.UI.Accessibility;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.Win32.UI.WindowsAndMessaging;
using System.Runtime.InteropServices;

namespace HoverOpen;

/// <summary>
/// Background extension: opens an AppGroup group when the cursor rests on its pinned taskbar icon, its tray icon, or either.
/// A taskbar pin must target a known group and match the button label unambiguously.
/// All work is on one background thread so a slow explorer/UI Automation call can never trip the host's UI-thread watchdog.
/// </summary>
public sealed class HoverOpenExtension : IAppGroupExtension, IGroupAware
{
    private const int DefaultDelayMs = 600;   // must match the manifest default of the "delayMs" setting
    private static volatile int _delayMs = DefaultDelayMs;   // set by Configure (UI thread), read by the hover thread
    // Values of the "target" setting: must match the manifest options.
    private const string TargetPinned = "Taskbar pinned icon";   // manifest default
    private const string TargetTray = "Tray icon";
    private const string TargetBoth = "Both";
    private static volatile string _target = TargetPinned;
    private static volatile string[] _groupNames = Array.Empty<string>();
    private const int PollMs = 15;          // button check: fast, so a quick right click is not missed
    private const int HeavyMs = 100;        // hover work (taskbar check, UI Automation) runs this often
    private const int ScanLeadMs = 60;      // spend the end of the dwell on the conflict check

    private readonly object _gate = new();
    private CancellationTokenSource? _cts;

#pragma warning disable CS0067
    public event Action<string, string, string>? ActionRequested;   // not used: nothing to ask of the host
#pragma warning restore CS0067

    // The host calls Configure at startup and again whenever a setting is changed on the settings page.
    public void Configure(HostSettings settings)
    {
        _delayMs = settings.GetInt("delayMs", DefaultDelayMs);
        _target = settings.GetString("target", TargetPinned);
    }
    public Task ShowAsync(ShowRequest request) => Task.CompletedTask;   // handles nothing
    public bool ContainsWindow(IntPtr hwnd) => false;
    public bool IsFlyoutOpen => false;

    // The host sends the group list at startup and when re-enabled: that is the "start" signal (idempotent).
    public void GroupsChanged(IReadOnlyList<GroupInfo> groups)
    {
        _groupNames = groups.Select(g => g.Name).ToArray();
        Start();
    }

    // May run on a non-UI thread after a fault, and when disabled/uninstalled/exiting.
    public void CloseAll()
    {
        lock (_gate) { _cts?.Cancel(); _cts = null; }
    }

    private void Start()
    {
        lock (_gate)
        {
            if (_cts != null) return;
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            new Thread(() => Run(token)) { IsBackground = true, Name = "HoverOpen" }.Start();
        }
    }

    private static void Run(CancellationToken ct)
    {
        IUIAutomation? uia = null;
        var pins = new TaskbarPins();
        var trayNames = Array.Empty<string>();
        bool inTaskbar = false;
        string? hovered = null;     // pin path or tray key under the cursor
        IUIAutomationElement? pinButton = null;
        long since = 0;
        int dwell = _delayMs;   // refreshed each time the cursor enters the taskbar
        bool fired = false;
        bool suppress = true;   // cursor may already be on the icon that was just clicked to start AppGroup
        bool rightSeen = false; // a right click happened since the last hover pass
        long lastHeavy = 0;
        var sub = new SubgroupHover();

        while (!ct.WaitHandle.WaitOne(PollMs))
        {
            try
            {
                // Fast part (every 15 ms): a right click cancels the current hover at once.
                if ((PInvoke.GetAsyncKeyState(SecondaryButton) & 0x8001) != 0)
                {
                    rightSeen = true;
                    if (hovered != null) fired = true;
                }
                // a press, right click or drag on a subgroup icon counts as this hover being handled
                if ((PInvoke.GetAsyncKeyState(PrimaryButton) & 0x8000) != 0 || (PInvoke.GetAsyncKeyState(SecondaryButton) & 0x8000) != 0)
                    sub.Fired = true;

                bool scanDue = pinButton != null && !fired && Environment.TickCount64 - since >= dwell - ScanLeadMs;
                if (!scanDue && Environment.TickCount64 - lastHeavy < HeavyMs) continue;
                lastHeavy = Environment.TickCount64;

                if (!PInvoke.GetCursorPos(out var pt)) continue;

                // Subgroup icons inside an open AppGroup popup (same process as this extension).
                if (OverOwnWindow(pt))
                {
                    uia ??= CreateUia();
                    sub.Update(uia, pt, _delayMs, ct);
                    inTaskbar = false; hovered = null; pinButton = null; suppress = false; rightSeen = false;
                    continue;
                }
                sub.Leave();

                if (!OverTaskbar(pt)) { inTaskbar = false; hovered = null; pinButton = null; suppress = false; rightSeen = false; continue; }

                if (!inTaskbar)
                {
                    inTaskbar = true;
                    string target = _target;
                    pins = target == TargetTray ? new() : LoadPins(_groupNames);   // re-read pins on each entry
                    trayNames = target == TargetTray || target == TargetBoth ? _groupNames : Array.Empty<string>();
                    dwell = _delayMs;
                    hovered = null;
                }
                if (!pins.HasGroups && trayNames.Length == 0) continue;

                uia ??= CreateUia();
                var (name, cls, button) = NameAt(uia, pt);
                bool isTray = cls.StartsWith("SystemTray", StringComparison.OrdinalIgnoreCase)
                              || cls == "ToolbarWindow32"
                              || OverTrayFlyout(pt);

                string? path = isTray ? MatchTray(trayNames, name) : pins.Match(name);

                if (path == null) suppress = false;    // off any pin, later hovers fire normally

                if (path != hovered)
                {
                    hovered = path;
                    pinButton = path != null && !isTray ? button : null;
                    since = Environment.TickCount64;
                    fired = suppress || rightSeen;
                    suppress = rightSeen = false;
                    continue;
                }

                // A real click on the icon (manual open) counts as this hover being handled
                if (path != null && PInvoke.GetAsyncKeyState(PrimaryButton) < 0) fired = true;

                // A right click (jump list / context menu) cancels the hover until the cursor leaves the icon
                if (path != null && rightSeen) fired = true;
                rightSeen = false;

                // Fires once per hover: the cursor has to leave the icon before it can fire again.
                if (path != null && !fired && Environment.TickCount64 - since >= dwell - (isTray ? 0 : ScanLeadMs))
                {
                    fired = true;
                    if (!isTray && (pinButton == null || button == null || !uia.CompareElements(pinButton, button)
                        || !CanClickPin(uia, pinButton, name, path, since + dwell, ct))) continue;
                    // Last check right before clicking: a right click in the last moments still cancels it.
                    if ((PInvoke.GetAsyncKeyState(SecondaryButton) & 0x8001) != 0) continue;
                    // Real click, not a launch: AppGroup positions its popup from the click.
                    // Skip if the user already holds the primary button (dragging an icon, selecting...).
                    int primary = PInvoke.GetAsyncKeyState(PrimaryButton);
                    if (primary >= 0 && (isTray || (primary & 1) == 0)) ClickAtCursor();
                }
            }
            catch (Exception ex)
            {
                if (pinButton != null) fired = true;
                Debug.WriteLine($"HoverOpen: {ex.Message}");
            }
        }
    }

    // Rests on a subgroup icon -> the same real click as on the tray icon. AppGroup tags those items.
    private sealed class SubgroupHover
    {
        private const string Tag = "AppGroupSubgroup";   // must match PopupWindow in AppGroup
        private IUIAutomationElement? _current;
        // Subgroups opened by hover, outermost first. Clicking an open one again would close it.
        private readonly List<(IUIAutomationElement Item, HWND Window)> _opened = new();
        private long _since;
        public bool Fired;

        public void Leave() => _current = null;

        public void Update(IUIAutomation uia, System.Drawing.Point pt, int delayMs, CancellationToken ct)
        {
            // forget what was opened from a popup that has closed since
            _opened.RemoveAll(o => !PInvoke.IsWindowVisible(o.Window));

            var item = Find(uia, pt);
            if (item == null) { _current = null; return; }
            if (_current == null || !uia.CompareElements(_current, item))
            {
                _current = item;
                _since = Environment.TickCount64;
                Fired = false;
                return;
            }
            if (Fired || Environment.TickCount64 - _since < delayMs || ct.IsCancellationRequested) return;
            Fired = true;
            if (_opened.Exists(o => uia.CompareElements(o.Item, item))) return;
            var window = PInvoke.GetAncestor(PInvoke.WindowFromPoint(pt), GET_ANCESTOR_FLAGS.GA_ROOT);
            // another subgroup in the same popup replaces the one opened there and everything under it
            int level = _opened.FindIndex(o => o.Window == window);
            if (level >= 0) _opened.RemoveRange(level, _opened.Count - level);
            _opened.Add((item, window));
            ClickAtCursor();
        }

        private static IUIAutomationElement? Find(IUIAutomation uia, System.Drawing.Point pt)
        {
            var el = uia.ElementFromPoint(pt);
            var walker = uia.RawViewWalker;
            for (int i = 0; i < 5 && el != null; i++)
            {
                var id = el.CurrentAutomationId;
                try { if (id.ToString() == Tag) return el; }
                finally { PInvoke.SysFreeString(id); }
                el = walker.GetParentElement(el);
            }
            return null;
        }
    }

    private static unsafe bool OverOwnWindow(System.Drawing.Point pt)
    {
        var root = PInvoke.GetAncestor(PInvoke.WindowFromPoint(pt), GET_ANCESTOR_FLAGS.GA_ROOT);
        uint pid = 0;
        if (!root.IsNull) PInvoke.GetWindowThreadProcessId(root, &pid);
        return pid == (uint)Environment.ProcessId;
    }

    private static bool CanClickPin(IUIAutomation uia, IUIAutomationElement button, string name,
                                    string path, long deadline, CancellationToken ct)
    {
        // A pin can change while the cursor stays on the taskbar.
        var pins = LoadPins(_groupNames);
        var bars = TaskbarScan.Read(uia, button, name);
        if (!pins.AllowsClick(path, name, bars)) return false;

        // A fast scan must never shorten the configured delay.
        while (Environment.TickCount64 < deadline)
        {
            if (ct.WaitHandle.WaitOne(PollMs) || (PInvoke.GetAsyncKeyState(SecondaryButton) & 0x8001) != 0
                || (PInvoke.GetAsyncKeyState(PrimaryButton) & 0x8001) != 0) return false;
        }

        // The real click goes to the cursor, so re-check the exact button after the scan.
        if (ct.IsCancellationRequested || !PInvoke.GetCursorPos(out var pt)) return false;
        var hit = NameAt(uia, pt);
        return hit.Name == name && hit.Element != null && uia.CompareElements(button, hit.Element)
            && PInvoke.GetCursorPos(out var final) && final == pt && !ct.IsCancellationRequested;
    }

    // GetAsyncKeyState and SendInput both work on physical buttons, so follow the "swap primary and
    // secondary buttons" setting ourselves. Read on each use: it can change while we are running.
    private static bool ButtonsSwapped => PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_SWAPBUTTON) != 0;
    private static int PrimaryButton => ButtonsSwapped ? 0x02 : 0x01;     // VK_RBUTTON : VK_LBUTTON
    private static int SecondaryButton => ButtonsSwapped ? 0x01 : 0x02;

    // Primary click at the current cursor position (no ABSOLUTE flag: the cursor is already on the icon).
    private static void ClickAtCursor()
    {
        bool swapped = ButtonsSwapped;
        var down = new INPUT { type = INPUT_TYPE.INPUT_MOUSE };
        down.Anonymous.mi.dwFlags = swapped ? MOUSE_EVENT_FLAGS.MOUSEEVENTF_RIGHTDOWN : MOUSE_EVENT_FLAGS.MOUSEEVENTF_LEFTDOWN;
        var up = down;
        up.Anonymous.mi.dwFlags = swapped ? MOUSE_EVENT_FLAGS.MOUSEEVENTF_RIGHTUP : MOUSE_EVENT_FLAGS.MOUSEEVENTF_LEFTUP;
        PInvoke.SendInput(new[] { down, up }, Marshal.SizeOf<INPUT>());
    }

    private static IUIAutomation CreateUia()
    {
        PInvoke.CoCreateInstance<IUIAutomation>(typeof(CUIAutomation).GUID, null, CLSCTX.CLSCTX_INPROC_SERVER, out var uia).ThrowOnFailure();
        return uia;
    }

    // Name of the UI Automation element under the cursor. A pinned button is named after its shortcut
    // ("Work"), a running one adds a suffix ("Work - 1 running window").
    private static (string Name, string Class, IUIAutomationElement? Element) NameAt(IUIAutomation uia, System.Drawing.Point pt)
    {
        var el = uia.ElementFromPoint(pt);
        var walker = uia.RawViewWalker;
        string cls = "";
        for (int i = 0; i < 4 && el != null; i++)
        {
            if (cls.Length == 0)
            {
                var cb = el.CurrentClassName;
                try { cls = cb.ToString() ?? ""; } finally { PInvoke.SysFreeString(cb); }
            }
            var bstr = el.CurrentName;
            string name;
            try { name = bstr.ToString() ?? ""; }
            finally { PInvoke.SysFreeString(bstr); }
            if (name.Length > 0) return (name, cls, el);
            el = walker.GetParentElement(el);
        }
        return ("", cls, null);
    }

    // A tray icon is named after its tooltip. Only an exact group name counts.
    private static string? MatchTray(string[] names, string name)
    {
        foreach (var n in names)
            if (name.Equals(n, StringComparison.OrdinalIgnoreCase))
                return "tray:" + n;
        return null;
    }

    // True when the topmost window under the cursor is the hidden-icons (^) flyout.
    private static bool OverTrayFlyout(System.Drawing.Point pt)
    {
        var root = PInvoke.GetAncestor(PInvoke.WindowFromPoint(pt), GET_ANCESTOR_FLAGS.GA_ROOT);
        return !root.IsNull &&
               (root == PInvoke.FindWindow("TopLevelWindowForOverflowXamlIsland", null) ||   // Windows 11
                root == PInvoke.FindWindow("NotifyIconOverflowWindow", null));              // Windows 10
    }

    // Cheap pre-check so UI Automation is only called while the cursor is over a taskbar or the tray flyout.
    private static bool OverTaskbar(System.Drawing.Point pt)
    {
        var h = PInvoke.FindWindow("Shell_TrayWnd", null);
        while (!h.IsNull)
        {
            if (PInvoke.GetWindowRect(h, out var r) && pt.X >= r.left && pt.X < r.right && pt.Y >= r.top && pt.Y < r.bottom)
                return true;
            h = PInvoke.FindWindowEx(HWND.Null, h, "Shell_SecondaryTrayWnd", null);
        }
        return _target != TargetPinned && OverTrayFlyout(pt);
    }

    // Keep other pins too: their names can rule out a click on an unrelated app.
    private static TaskbarPins LoadPins(string[] groupNames)
    {
        var pins = new TaskbarPins();
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                                  @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");
        if (!Directory.Exists(dir)) return pins;

        string[] files;
        try { files = Directory.GetFiles(dir, "*.lnk"); }
        catch (Exception ex) { Debug.WriteLine($"HoverOpen pins: {ex.Message}"); return pins; }

        dynamic? shell = null;
        foreach (var file in files)
        {
            try
            {
                shell ??= Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
                dynamic link = shell.CreateShortcut(file);
                string target = link.TargetPath ?? "";
                string args = (link.Arguments ?? "").Trim();
                pins.Add(file, target, args, groupNames);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"HoverOpen pin {file}: {ex.Message}");
                pins.Add(file, "", "", groupNames);   // unreadable shortcut can still veto a click
            }
        }
        return pins;
    }
}