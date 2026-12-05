#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using AppGroup.Extensibility;

namespace ShowOnTray;

// Port of the host's GroupTrayManager. Differences: it is fed by IGroupAware.GroupsChanged instead of
// reading groups.json itself, and it is an instance (the extension owns its lifetime).
internal sealed class TrayManager
{
    private const uint WM_GROUPTRAY = 0x8001;                 // WM_USER-range callback (0x8000 + 1)
    private const string WndClassName = "AppGroupTrayExtWndClass";
    private static uint Uid(int groupId) => (uint)(0x1000 + groupId);

    private readonly TrayNative.WndProcDelegate _wndProc;      // kept in a field so the GC cannot free it
    private readonly Dictionary<int, (IntPtr hIcon, string name)> _icons = new();
    private IReadOnlyList<GroupInfo> _groups = Array.Empty<GroupInfo>();
    private IntPtr _hwnd, _hMenu;
    private uint _taskbarCreated;
    private int _menuGroupId = -1;

    /// <summary>(action, a, b) for the host: "edit" and "launchall", both with the group name.</summary>
    public event Action<string, string, string>? ActionRequested;

    public TrayManager() { _wndProc = WndProc; }

    /// <summary>The host's "Launch All" setting.</summary>
    public bool ShowLaunchAll { get; set; } = true;

    // ── public ──

    /// <summary>The full group list. Adds/updates the icons that should show and removes the rest.</summary>
    public void Apply(IReadOnlyList<GroupInfo> groups)
    {
        _groups = groups;
        try
        {
            EnsureWindow();
            var wanted = new HashSet<int>();
            foreach (var g in groups)
            {
                if (!g.GetBool("showOnTray") || string.IsNullOrWhiteSpace(g.Name)) continue;
                wanted.Add(g.Id);
                Add(g);
            }
            foreach (var id in new List<int>(_icons.Keys))
                if (!wanted.Contains(id)) Remove(id);
        }
        catch (Exception ex) { Debug.WriteLine($"ShowOnTray.Apply: {ex.Message}"); }
    }

    public void RemoveAll()
    {
        foreach (var id in new List<int>(_icons.Keys)) Remove(id);
        if (_hMenu != IntPtr.Zero) { TrayNative.DestroyMenu(_hMenu); _hMenu = IntPtr.Zero; }

        // Forget the groups and drop the window: otherwise a later TaskbarCreated (Explorer restart)
        // would re-add the icons while the extension is disabled. Apply() recreates the window on re-enable.
        _groups = Array.Empty<GroupInfo>();
        _menuGroupId = -1;
        if (_hwnd != IntPtr.Zero) { TrayNative.DestroyWindow(_hwnd); _hwnd = IntPtr.Zero; }
    }

    // ── window ──

    private void EnsureWindow()
    {
        if (_hwnd != IntPtr.Zero) return;

        var wc = new TrayNative.WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<TrayNative.WNDCLASSEX>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = TrayNative.GetModuleHandle(null),
            hCursor = TrayNative.LoadCursor(IntPtr.Zero, 32512u),
            lpszClassName = WndClassName
        };
        TrayNative.RegisterClassEx(ref wc);   // fails harmlessly if the class already exists (extension reloaded)
        _taskbarCreated = TrayNative.RegisterWindowMessage("TaskbarCreated");
        _hwnd = TrayNative.CreateWindowEx(0, WndClassName, "AppGroup Tray Extension",
            0, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, TrayNative.GetModuleHandle(null), IntPtr.Zero);
    }

    // ── per-group icon ──

    private void Add(GroupInfo g)
    {
        bool existing = _icons.ContainsKey(g.Id);
        if (_icons.TryGetValue(g.Id, out var old))
        {
            if (old.hIcon != IntPtr.Zero) TrayNative.DestroyIcon(old.hIcon);
            _icons.Remove(g.Id);
        }

        IntPtr hIcon = LoadIcon(g.IconPath);
        var nid = new TrayNative.NOTIFYICONDATA
        {
            cbSize = Marshal.SizeOf<TrayNative.NOTIFYICONDATA>(),
            hWnd = _hwnd,
            uID = Uid(g.Id),
            uFlags = TrayNative.NIF_MESSAGE | TrayNative.NIF_ICON | TrayNative.NIF_TIP,
            uCallbackMessage = WM_GROUPTRAY,
            hIcon = hIcon,
            szTip = g.Name.Length > 127 ? g.Name[..127] : g.Name,
            szInfo = "",
            szInfoTitle = ""
        };

        bool ok = TrayNative.Shell_NotifyIcon(existing ? TrayNative.NIM_MODIFY : TrayNative.NIM_ADD, ref nid);
        if (!ok && existing) ok = TrayNative.Shell_NotifyIcon(TrayNative.NIM_ADD, ref nid);   // the icon vanished (Explorer restart)
        if (!ok)
        {
            Debug.WriteLine($"ShowOnTray: failed to add/modify icon for group {g.Id}");
            if (hIcon != IntPtr.Zero) TrayNative.DestroyIcon(hIcon);
            return;
        }
        _icons[g.Id] = (hIcon, g.Name);
    }

    private void Remove(int groupId)
    {
        var nid = new TrayNative.NOTIFYICONDATA
        {
            cbSize = Marshal.SizeOf<TrayNative.NOTIFYICONDATA>(),
            hWnd = _hwnd,
            uID = Uid(groupId),
            szTip = "",
            szInfo = "",
            szInfoTitle = ""
        };
        TrayNative.Shell_NotifyIcon(TrayNative.NIM_DELETE, ref nid);

        if (_icons.TryGetValue(groupId, out var entry))
        {
            if (entry.hIcon != IntPtr.Zero) TrayNative.DestroyIcon(entry.hIcon);
            _icons.Remove(groupId);
        }
    }

    private static IntPtr LoadIcon(string? iconPath)
    {
        int size = TrayNative.GetSystemMetricsForDpi(TrayNative.SM_CXSMICON, TrayNative.GetDpiForSystem());
        if (size <= 0) size = 16;

        if (!string.IsNullOrWhiteSpace(iconPath))
        {
            // The stored path can be a .png/.jpg; the matching .ico sits next to it.
            string ext = Path.GetExtension(iconPath).ToLowerInvariant();
            if (ext is ".png" or ".jpg" or ".jpeg")
            {
                string ico = Path.Combine(Path.GetDirectoryName(iconPath) ?? "", Path.GetFileNameWithoutExtension(iconPath) + ".ico");
                if (File.Exists(ico)) iconPath = ico;
            }
            if (File.Exists(iconPath))
            {
                IntPtr h = TrayNative.LoadImage(IntPtr.Zero, iconPath, TrayNative.IMAGE_ICON, size, size, TrayNative.LR_LOADFROMFILE);
                if (h != IntPtr.Zero) return h;
            }
        }
        return TrayNative.LoadImage(IntPtr.Zero, "#32516", TrayNative.IMAGE_ICON, size, size, 0);   // generic app icon
    }

    // ── window procedure ──

    private IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (_taskbarCreated != 0 && msg == _taskbarCreated)
        {
            // Explorer restarted: the icons are gone, add them all again.
            foreach (var kv in _icons)
                if (kv.Value.hIcon != IntPtr.Zero) TrayNative.DestroyIcon(kv.Value.hIcon);
            _icons.Clear();
            Apply(_groups);
            return IntPtr.Zero;
        }

        if (msg == WM_GROUPTRAY)
        {
            int groupId = (int)(wParam.ToInt64() - 0x1000);
            int mouseMsg = (int)(lParam.ToInt64() & 0xFFFF);

            if (mouseMsg == 0x0202 && _icons.TryGetValue(groupId, out var entry))   // left click only
            {
                TrayNative.GetCursorPos(out var pt);
                ActionRequested?.Invoke("clickgroup", entry.name, $"{pt.X},{pt.Y}");
            }

            if (mouseMsg == 0x0205) { _menuGroupId = groupId; ShowContextMenu(); }
            return IntPtr.Zero;
        }

        return TrayNative.DefWindowProc(hWnd, msg, wParam, lParam);
    }

    private void ShowContextMenu()
    {
        if (_hMenu != IntPtr.Zero) { TrayNative.DestroyMenu(_hMenu); _hMenu = IntPtr.Zero; }

        // Re-read the theme on every right click, so switching light/dark needs no restart.
        TrayNative.SetPreferredAppMode(TrayNative.APPMODE_ALLOWDARK);
        TrayNative.RefreshImmersiveColorPolicyState();
        TrayNative.FlushMenuThemes();

        _hMenu = TrayNative.CreatePopupMenu();
        TrayNative.AppendMenu(_hMenu, 0, 1, "Edit this Group");
        TrayNative.AppendMenu(_hMenu, 0, 3, "Open AppGroup");
        if (ShowLaunchAll)
        {
            TrayNative.AppendMenu(_hMenu, TrayNative.MF_SEPARATOR, 0, "");
            TrayNative.AppendMenu(_hMenu, 0, 2, "Launch All");
        }

        TrayNative.GetCursorPos(out var pt);
        TrayNative.SetForegroundWindow(_hwnd);
        uint result = TrayNative.TrackPopupMenu(_hMenu, TrayNative.TPM_RETURNCMD | TrayNative.TPM_RIGHTBUTTON,
            pt.X, pt.Y, 0, _hwnd, IntPtr.Zero);
        TrayNative.PostMessage(_hwnd, TrayNative.WM_NULL, IntPtr.Zero, IntPtr.Zero);

        if (result == 3) OpenAppGroup();
        if (!_icons.TryGetValue(_menuGroupId, out var e)) return;
        if (result == 1) ActionRequested?.Invoke("edit", e.name, "");   // the host's "edit" and "launchall" take the group name
        if (result == 2) ActionRequested?.Invoke("launchall", e.name, "");
    }

    // Started with no arguments, AppGroup.exe shows the running main window and exits.
    private static void OpenAppGroup()
    {
        try { Process.Start(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "AppGroup.exe")); }
        catch (Exception ex) { Debug.WriteLine($"ShowOnTray: open AppGroup failed: {ex.Message}"); }
    }

    // The host has no action that opens a group popup, so this one still starts AppGroup.exe.
    // ArgumentList quotes the name, so a group name containing a quote is safe.
    private static void OpenGroup(string name)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "AppGroup.exe"),
                UseShellExecute = false
            };
            psi.ArgumentList.Add(name);
            Process.Start(psi);
        }
        catch (Exception ex) { Debug.WriteLine($"ShowOnTray: open group '{name}' failed: {ex.Message}"); }
    }
}