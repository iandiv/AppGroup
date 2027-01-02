#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using AppGroup.Extensibility;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.System;
using Windows.UI.Core;

namespace GroupHotkeys;

/// <summary>
/// Background extension: one global shortcut per group, assigned in the Customize dialog.
/// The shortcut fires "opengroup" (group name, "x,y" cursor position) at the host.
/// </summary>
public sealed class GroupHotkeysExtension : IAppGroupExtension, IGroupAware, IElementAware
{
    private const string Field = "hotkey";

    // Ctrl+F is the popup's search shortcut; a global hotkey would take it first.
    private static readonly HotkeySpec SearchHotkey = new(HotkeySpec.Ctrl, (uint)VirtualKey.F);
    private const string ReservedNote = "Ctrl+F is reserved for search in the popup.";

    private readonly object _lock = new();
    private HotkeyWindow? _win;
    private List<GroupInfo> _groups = new();
    // Failed registrations from the last GroupsChanged: group id -> (shortcut text, reason).
    private readonly Dictionary<int, (string Hotkey, string Reason)> _failed = new();

    public event Action<string, string, string>? ActionRequested;

    public void Configure(HostSettings settings) { }
    public Task ShowAsync(ShowRequest request) => Task.CompletedTask;
    public bool ContainsWindow(IntPtr hwnd) => false;
    public bool IsFlyoutOpen => false;

    /// <summary>May run on any thread (guide section 1): remove every registration and forget the groups.</summary>
    public void CloseAll()
    {
        HotkeyWindow? w;
        lock (_lock) { w = _win; _win = null; _groups = new(); _failed.Clear(); }
        w?.Close();
    }

    // ───────────── registration (UI thread, after Save Changes) ─────────────

    public void GroupsChanged(IReadOnlyList<GroupInfo> groups)
    {
        try
        {
            var wanted = new List<(GroupInfo Group, HotkeySpec Spec)>();
            foreach (var g in groups)
                if (HotkeySpec.TryParse(g.GetString(Field), out var spec)) wanted.Add((g, spec));

            lock (_lock)
            {
                _groups = groups.ToList();
                _failed.Clear();
                _win?.UnregisterAll();

                if (wanted.Count == 0) { _win?.Close(); _win = null; return; }
                _win ??= new HotkeyWindow(OnHotkey);

                var taken = new Dictionary<HotkeySpec, string>();
                foreach (var (g, spec) in wanted)
                {
                    if (spec == SearchHotkey)
                        _failed[g.Id] = (spec.ToString(), ReservedNote);
                    else if (taken.TryGetValue(spec, out var owner))
                        _failed[g.Id] = (spec.ToString(), $"Already used by \"{owner}\".");
                    else if (!_win.Register(g.Name, spec))
                        _failed[g.Id] = (spec.ToString(), "Another app is already using this shortcut.");
                    else
                        taken[spec] = g.Name;
                }
            }
        }
        catch (Exception ex) { Debug.WriteLine($"GroupHotkeys GroupsChanged: {ex}"); }
    }

    private void OnHotkey(string groupName)
    {
        HotkeyWindow.GetCursorPos(out var p);
        var target = TargetOf(groupName);
        string[] allGroups = AllNames();
        if (target == LocateTarget.Cursor) { Raise(groupName, p.X, p.Y); return; }

        // UI Automation calls into explorer.exe, so keep them off the UI thread. The host marshals the action back.
        Task.Run(() =>
        {
            int x = p.X, y = p.Y;
            try
            {
                if (TaskbarLocator.TryFind(groupName, allGroups, target, p.X, p.Y, out int ix, out int iy)) { x = ix; y = iy; }
                else if (TaskbarLocator.TryTaskbarCenter(p.X, p.Y, out int tx, out int ty))
                {
                    Debug.WriteLine($"GroupHotkeys: no {target} icon found for '{groupName}', using the taskbar");
                    x = tx; y = ty;
                }
                else Debug.WriteLine($"GroupHotkeys: no {target} icon found for '{groupName}', using the cursor");
            }
            catch (Exception ex) { Debug.WriteLine($"GroupHotkeys locate: {ex.Message}"); }
            Raise(groupName, x, y);
        });
    }

    private string[] AllNames()
    {
        lock (_lock) return _groups.Select(g => g.Name).ToArray();
    }

    private LocateTarget TargetOf(string groupName)
    {
        lock (_lock)
            foreach (var g in _groups)
                if (g.Name == groupName)
                    return g.GetString("target") switch
                    {
                        "Tray icon" => LocateTarget.Tray,
                        "Cursor" => LocateTarget.Cursor,
                        _ => LocateTarget.Taskbar,
                    };
        return LocateTarget.Taskbar;
    }

    private void Raise(string groupName, int x, int y)
    {
        try { ActionRequested?.Invoke("opengroup", groupName, $"{x},{y}"); }
        catch (Exception ex) { Debug.WriteLine($"GroupHotkeys: {ex.Message}"); }
    }

    // ───────────── the Customize card ─────────────

    public void ElementCreated(string key, ElementContext ctx)
    {
        try
        {
            if (key != "hotkeyCard") return;
            if (ctx.Root.FindName("RecordButton") is not Button record ||
                ctx.Root.FindName("ClearButton") is not Button clear ||
                ctx.Root.FindName("StatusText") is not TextBlock status) return;

            if (ctx.Root.FindName("TargetCombo") is ComboBox combo)
            {
                string t = ctx.GetValue("target") as string ?? "Taskbar icon";
                combo.SelectedIndex = t == "Tray icon" ? 1 : t == "Cursor" ? 2 : 0;   // set before subscribing, so it does not write back
                combo.SelectionChanged += (_, _) => Guard(() =>
                {
                    if (combo.SelectedItem is ComboBoxItem item && item.Content is string v) ctx.SetValue("target", v);
                });
            }

            string value = ctx.GetValue(Field) as string ?? "";
            bool recording = false;
            string? note = null;

            if (ctx.GroupId is int gid && gid >= 0)
                lock (_lock)
                    if (_failed.TryGetValue(gid, out var f) && f.Hotkey == value) note = f.Reason;

            void Refresh()
            {
                record.Content = recording ? "Press a shortcut…" : value.Length == 0 ? "Not set" : value;
                clear.Visibility = recording || value.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
                status.Text = note ?? "";
                status.Visibility = note == null ? Visibility.Collapsed : Visibility.Visible;
            }

            void Set(string v)
            {
                value = v; recording = false; note = null;
                ctx.SetValue(Field, v);          // committed on Save Changes
                Refresh();
            }

            record.Click += (_, _) => Guard(() => { recording = true; note = null; Refresh(); });
            record.LostFocus += (_, _) => Guard(() => { if (recording) { recording = false; Refresh(); } });
            clear.Click += (_, _) => Guard(() => Set(""));

            record.PreviewKeyDown += (_, e) => Guard(() =>
            {
                if (!recording) return;           // not recording: Space and Enter press the button as usual
                e.Handled = true;
                if (IsModifier(e.Key)) return;

                uint mods = CurrentModifiers();
                if (mods == 0 && e.Key == VirtualKey.Escape) { recording = false; Refresh(); return; }
                if (mods == 0 && e.Key is VirtualKey.Back or VirtualKey.Delete) { Set(""); return; }
                if ((mods & (HotkeySpec.Ctrl | HotkeySpec.Alt | HotkeySpec.Win)) == 0)
                {
                    note = "Include Ctrl, Alt or Win so the shortcut does not clash with typing.";
                    Refresh(); return;
                }

                var spec = new HotkeySpec(mods, (uint)e.Key);
                if (spec == SearchHotkey) { note = ReservedNote; Refresh(); return; }
                string? owner = FindOwner(ctx.GroupId, spec);
                if (owner != null) { note = $"Already used by \"{owner}\"."; Refresh(); return; }
                Set(spec.ToString());
            });

            Refresh();
        }
        catch (Exception ex) { Debug.WriteLine($"GroupHotkeys ElementCreated: {ex}"); }
    }

    /// <summary>Name of another group that already has this shortcut saved, or null.</summary>
    private string? FindOwner(int? groupId, HotkeySpec spec)
    {
        lock (_lock)
            foreach (var g in _groups)
                if (g.Id != groupId && HotkeySpec.TryParse(g.GetString(Field), out var other) && other == spec) return g.Name;
        return null;
    }

    private static void Guard(Action a)
    {
        try { a(); } catch (Exception ex) { Debug.WriteLine($"GroupHotkeys: {ex}"); }
    }

    private static bool IsModifier(VirtualKey k) => k is VirtualKey.Control or VirtualKey.LeftControl or VirtualKey.RightControl
        or VirtualKey.Shift or VirtualKey.LeftShift or VirtualKey.RightShift
        or VirtualKey.Menu or VirtualKey.LeftMenu or VirtualKey.RightMenu
        or VirtualKey.LeftWindows or VirtualKey.RightWindows;

    private static bool Down(VirtualKey k) => InputKeyboardSource.GetKeyStateForCurrentThread(k).HasFlag(CoreVirtualKeyStates.Down);

    private static uint CurrentModifiers()
    {
        uint m = 0;
        if (Down(VirtualKey.Control)) m |= HotkeySpec.Ctrl;
        if (Down(VirtualKey.Menu)) m |= HotkeySpec.Alt;
        if (Down(VirtualKey.Shift)) m |= HotkeySpec.Shift;
        if (Down(VirtualKey.LeftWindows) || Down(VirtualKey.RightWindows)) m |= HotkeySpec.Win;
        return m;
    }
}