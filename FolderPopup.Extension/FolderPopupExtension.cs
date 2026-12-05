#nullable enable
using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;
using AppGroup.Extensibility;
using Windows.Graphics;

namespace FolderPopup;

// Behavior (hover to open, hover delay, selection indicator) is set on the extension settings page.
// The look is per folder: each group stores it in its "folderLooks" field, edited in the Folder tab of the Customize dialog.
public sealed class FolderPopupExtension : IAppGroupExtension, ITickable, IElementAware, IGroupAware, IGroupOpenHandler
{
    private FolderPopupWindow? _w;
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    public event Action<string, string, string>? ActionRequested;

    private FolderPopupWindow W
    {
        get
        {
            if (_w != null) return _w;
            _w = new FolderPopupWindow() { HostManaged = true };
            _w.CloseRequested += () => ActionRequested?.Invoke("close", "", "");
            _w.EditRequested += g => ActionRequested?.Invoke("edit", g, "");   // the host opens that group's editor
            return _w;
        }
    }

    // Called by the host before every show, on the UI thread.
    public void Configure(HostSettings s)
    {
        FolderSettings.WindowAnimation = s.WindowSlide;
        FolderSettings.ContentAnimation = s.ContentSlide;
        FolderSettings.HoverToOpen = s.Own.TryGetValue("enableFolderHoverOpen", out var v) ? v : true;
        FolderSettings.ShowIndicator = s.GetBool("showIndicator", true);
        FolderSettings.HoverDelay = Math.Clamp(s.GetInt("hoverDelay", 400), 100, 1500);
        FolderSettings.Theme = s.Theme;   // the Folder tab preview follows it
        W.ApplyTheme(s.Theme);
    }

    // The request's payload: the main popup's appearance and the group the popup chain was opened from.
    private static MainPayload? ReadPayload(string? json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        try { return JsonSerializer.Deserialize<MainPayload>(json, JsonOpts); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"FolderPopup payload: {ex.Message}"); return null; }
    }

    public Task ShowAsync(ShowRequest r)
    {
        var payload = ReadPayload(r.Json);
        var group = FolderGroups.Get(payload?.Root);
        FolderSettings.RootGroup = payload?.Root;

        // The look saved for this folder in its group (Folder tab). None, or "Follow main popup": the main popup's look.
        // A field the host does not send keeps the default; an older host that sends nothing gives the default look.
        FolderSettings.Current =
            FolderGroups.CustomLookFor(group, r.Target)
            ?? (payload?.Main is { } main ? Look.FromMain(main, Look.Default) : Look.Default);

        return r.Place != null
            ? W.ShowDirectAsync(r.Target, r.X, r.Y, r.Place)
            : W.ShowBesideAsync(r.Target, r.Anchor, new PointInt32(r.X, r.Y));
    }

    // The host pushes every group (with its per-group Folder tab fields) at startup and after each save.
    public void GroupsChanged(IReadOnlyList<GroupInfo> groups) => FolderGroups.Update(groups);

    // Asked when a group is clicked on the taskbar: the folder to open directly, or null to show the group popup.
    public string? DirectTarget(GroupInfo group) => FolderGroups.DirectTarget(group);

    public void CloseAll() => _w?.CloseAllAnimated();
    public bool ContainsWindow(IntPtr h) => _w?.ContainsWindow(h) ?? false;
    public bool IsFlyoutOpen => FolderPopupWindow.IsFlyoutOpen;
    public void Tick() => _w?.Tick();

    // Wires the Folder tab (Customize dialog) and the "opens directly" badge (item rows) the manifest places in the editor.
    public void ElementCreated(string key, ElementContext ctx)
    {
        try
        {
            if (key == "folderTab") FolderTabElement.Wire(ctx);
            else if (key == "openDirectlyBadge") OpenDirectlyBadge.Wire(ctx);
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"FolderPopup ElementCreated: {ex.Message}"); }
    }
}