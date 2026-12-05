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
/// A pin counts when its shortcut targets AppGroup.exe AND has arguments (a bare AppGroup.exe pin is ignored).
/// Opening = running the pinned .lnk itself, exactly what a click does.
/// All work is on one background thread so a slow explorer/UI Automation call can never trip the host's UI-thread watchdog.
/// </summary>
public sealed class HoverOpenExtension : IAppGroupExtension, IGroupAware
{
    private const int DefaultDelayMs = 400;   // must match the manifest default of the "delayMs" setting
    private static volatile int _delayMs = DefaultDelayMs;   // set by Configure (UI thread), read by the hover thread
    // Values of the "target" setting: must match the manifest options.
    private const string TargetPinned = "Taskbar pinned icon";   // manifest default
    private const string TargetTray = "Tray icon";
    private const string TargetBoth = "Both";
    private static volatile string _target = TargetPinned;
    private static volatile string[] _groupNames = Array.Empty<string>();   // tray icons are matched by group name
    private const int PollMs = 15;          // button check: fast, so a quick right click is not missed
    private const int HeavyMs = 100;        // hover work (taskbar check, UI Automation) runs this often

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
        var pins = new List<(string Base, string Path)>();
        var trayNames = Array.Empty<string>();
        bool inTaskbar = false;
        string? hovered = null;     // pin path or tray key under the cursor
        long since = 0;
        int dwell = _delayMs;   // refreshed each time the cursor enters the taskbar
        bool fired = false;
        bool suppress = true;   // cursor may already be on the icon that was just clicked to start AppGroup
        bool rightSeen = false; // a right click happened since the last hover pass
        long lastHeavy = 0;

        while (!ct.WaitHandle.WaitOne(PollMs))
        {
            try
            {
                // Fast part (every 15 ms): a right click cancels the current hover at once.
                if ((PInvoke.GetAsyncKeyState(0x02) & 0x8001) != 0)
                {
                    rightSeen = true;
                    if (hovered != null) fired = true;
                }

                if (Environment.TickCount64 - lastHeavy < HeavyMs) continue;
                lastHeavy = Environment.TickCount64;

                if (!PInvoke.GetCursorPos(out var pt)) continue;

                if (!OverTaskbar(pt)) { inTaskbar = false; hovered = null; suppress = false; rightSeen = false; continue; }

                if (!inTaskbar)
                {
                    inTaskbar = true;
                    string target = _target;
                    pins = target == TargetTray ? new() : LoadPins();   // re-read pins on each entry
                    trayNames = target == TargetTray || target == TargetBoth ? _groupNames : Array.Empty<string>();
                    dwell = _delayMs;
                    hovered = null;
                }
                if (pins.Count == 0 && trayNames.Length == 0) continue;

                uia ??= CreateUia();
                var (name, cls) = NameAt(uia, pt);
                bool isTray = cls.StartsWith("SystemTray", StringComparison.OrdinalIgnoreCase)
                              || cls == "ToolbarWindow32"
                              || OverTrayFlyout(pt);

                string? path = isTray ? MatchTray(trayNames, name) : Match(pins, name);

                if (path == null) suppress = false;    // off any pin, later hovers fire normally

                if (path != hovered) { hovered = path; since = Environment.TickCount64; fired = suppress || rightSeen; suppress = false; rightSeen = false; continue; }

                // A real click on the icon (manual open) counts as this hover being handled
                if (path != null && PInvoke.GetAsyncKeyState(0x01) < 0) fired = true;

                // A right click (jump list / context menu) cancels the hover until the cursor leaves the icon
                if (path != null && rightSeen) fired = true;
                rightSeen = false;

                // Fires once per hover: the cursor has to leave the icon before it can fire again.
                if (path != null && !fired && Environment.TickCount64 - since >= dwell)
                {
                    fired = true;
                    // Last check right before clicking: a right click in the last moments still cancels it.
                    if ((PInvoke.GetAsyncKeyState(0x02) & 0x8001) != 0) continue;
                    // Real click, not a launch: AppGroup positions its popup from the click.
                    // Skip if the user already holds the button (dragging an icon, selecting...).
                    if (PInvoke.GetAsyncKeyState(0x01) >= 0) ClickAtCursor();
                }
            }
            catch (Exception ex) { Debug.WriteLine($"HoverOpen: {ex.Message}"); }
        }
    }

    // Left click at the current cursor position (no ABSOLUTE flag: the cursor is already on the icon).
    private static void ClickAtCursor()
    {
        var down = new INPUT { type = INPUT_TYPE.INPUT_MOUSE };
        down.Anonymous.mi.dwFlags = MOUSE_EVENT_FLAGS.MOUSEEVENTF_LEFTDOWN;
        var up = down;
        up.Anonymous.mi.dwFlags = MOUSE_EVENT_FLAGS.MOUSEEVENTF_LEFTUP;
        PInvoke.SendInput(new[] { down, up }, Marshal.SizeOf<INPUT>());
    }

    private static IUIAutomation CreateUia()
    {
        PInvoke.CoCreateInstance<IUIAutomation>(typeof(CUIAutomation).GUID, null, CLSCTX.CLSCTX_INPROC_SERVER, out var uia).ThrowOnFailure();
        return uia;
    }

    // Name of the UI Automation element under the cursor. A pinned button is named after its shortcut
    // ("Work"), a running one adds a suffix ("Work - 1 running window").
    private static (string Name, string Class) NameAt(IUIAutomation uia, System.Drawing.Point pt)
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
            if (name.Length > 0) return (name, cls);
            el = walker.GetParentElement(el);
        }
        return ("", cls);
    }

    private static string? Match(List<(string Base, string Path)> pins, string name)
    {
        foreach (var (b, p) in pins)
            if (name.Equals(b, StringComparison.OrdinalIgnoreCase) ||
                name.Equals(b + " pinned", StringComparison.OrdinalIgnoreCase) ||          // Windows 11: "Work pinned"
                name.StartsWith(b + " - ", StringComparison.OrdinalIgnoreCase))            // running: "Work - 1 running window pinned"
                return p;
        return null;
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

    // Pinned taskbar shortcuts whose target is AppGroup.exe and that have arguments.
    private static List<(string Base, string Path)> LoadPins()
    {
        var list = new List<(string, string)>();
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                                  @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");
        if (!Directory.Exists(dir)) return list;

        dynamic? shell = null;
        foreach (var file in Directory.GetFiles(dir, "*.lnk"))
        {
            try
            {
                shell ??= Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
                dynamic link = shell.CreateShortcut(file);
                string target = link.TargetPath ?? "";
                string args = (link.Arguments ?? "").Trim();
                bool ok = args.Length > 0 && Path.GetFileName(target).Equals("AppGroup.exe", StringComparison.OrdinalIgnoreCase);
                if (ok) list.Add((Path.GetFileNameWithoutExtension(file), file));
            }
            catch (Exception ex) { Debug.WriteLine($"HoverOpen pin {file}: {ex.Message}"); }
        }
        return list;
    }
}