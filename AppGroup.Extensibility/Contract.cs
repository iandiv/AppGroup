using Microsoft.UI.Xaml;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Windows.Graphics;

namespace AppGroup.Extensibility;

/// <summary>
/// A setting an extension declares in its manifest ("settings"). Type: "toggle" (bool), "int", "text" (string) or "choice" (string).
/// For "toggle", Default holds the default. For the other types, DefaultValue holds it (int or string).
/// Min/Max/Step/Unit apply to "int"; Options applies to "choice".
/// Category groups settings under a header on the settings page ("" = none). Row: settings with the same
/// non-empty Row (and Category) share one card, two at most.
/// </summary>
public sealed record ExtensionSetting(string Key, string Label, string Description, bool Default,
    string Type = "toggle", object? DefaultValue = null,
    int Min = int.MinValue, int Max = int.MaxValue, int Step = 1, string Unit = "",
    string[]? Options = null, string Category = "", string Row = "");

/// <summary>Everything the host pushes to an extension before every show.</summary>
public sealed class HostSettings
{
    public bool WindowSlide { get; init; } = true;
    public bool ContentSlide { get; init; } = true;
    public string? Accent { get; init; }
    public ElementTheme Theme { get; init; } = ElementTheme.Default;
    /// <summary>The host's "Launch All" setting. Hide your own Launch All command when false.</summary>
    public bool LaunchAll { get; init; } = true;
    /// <summary>The extension's own toggles, keyed as declared in its manifest.</summary>
    public IReadOnlyDictionary<string, bool> Own { get; init; } = new Dictionary<string, bool>();
    /// <summary>All of the extension's own settings by key: bool for "toggle", int for "int", string for "text" and "choice".</summary>
    public IReadOnlyDictionary<string, object?> OwnValues { get; init; } = new Dictionary<string, object?>();

    public bool GetBool(string key, bool fallback = false) => OwnValues.TryGetValue(key, out var v) && v is bool b ? b : fallback;
    public int GetInt(string key, int fallback = 0) => OwnValues.TryGetValue(key, out var v) && v is int i ? i : fallback;
    public string? GetString(string key, string? fallback = null) => OwnValues.TryGetValue(key, out var v) && v is string s ? s : fallback;
}

/// <summary>One request to open something.</summary>
public sealed class ShowRequest
{
    public string Kind { get; init; } = "";      // "folder", "group", ...
    public string Target { get; init; } = "";    // folder path or group name
    public string? Json { get; init; }           // optional payload (used by nested groups)
    public int X { get; init; }
    public int Y { get; init; }
    public RectInt32 Anchor { get; init; }
    public Action<IntPtr>? Place { get; init; }  // when set, the extension places the window directly
}

/// <summary>
/// One group as an extension sees it. <see cref="Values"/> holds this extension's own
/// per-group fields (the "groupFields" it declared in its manifest), keyed by field key:
/// bool for "toggle", string for "choice" and "text".
/// </summary>
public sealed class GroupInfo
{
    public int Id { get; init; }
    public string Name { get; init; } = "";
    public string? IconPath { get; init; }
    public IReadOnlyDictionary<string, object?> Values { get; init; } = new Dictionary<string, object?>();
    /// <summary>Paths of the group's items, in order (apps, folders and group shortcuts). Lets an extension see which groups are nested.</summary>
    public IReadOnlyList<string> Items { get; init; } = Array.Empty<string>();

    public bool GetBool(string key, bool fallback = false) =>
        Values.TryGetValue(key, out var v) && v is bool b ? b : fallback;

    public string? GetString(string key, string? fallback = null) =>
        Values.TryGetValue(key, out var v) && v is string s ? s : fallback;
}

public interface IAppGroupExtension
{
    void Configure(HostSettings settings);       // called before every ShowAsync
    Task ShowAsync(ShowRequest request);
    /// <summary>
    /// Popup extensions (those with "handles"): called whenever the host closes its popups.
    /// Background extensions (no "handles"): called only when the extension is disabled,
    /// uninstalled or the app exits, so remove whatever you added (tray icons, hooks...).
    /// </summary>
    void CloseAll();
    bool ContainsWindow(IntPtr hwnd);
    bool IsFlyoutOpen { get; }
    event Action<string, string, string>? ActionRequested;   // (action, a, b)
}

/// <summary>Optional. Implement it if the extension needs the host's periodic timer.</summary>
public interface ITickable { void Tick(); }

/// <summary>
/// Optional. The host calls this (on the UI thread) with every group, at startup (when the manifest says
/// "activation": "startup" or declares "groupFields"), after any group is saved, and when the extension
/// is enabled. Always the full list: add/update what you need and remove what is gone.
/// </summary>
public interface IGroupAware { void GroupsChanged(IReadOnlyList<GroupInfo> groups); }

/// <summary>
/// Optional. The async form of <see cref="IGroupAware"/>, for an extension whose reaction to a group change is slow (disk, network, a database).
/// The host calls it on the UI thread with the same list, at the same times, and <see cref="IAppGroupExtension.Configure"/> is called first.
/// You may await inside it. The host calls it for one extension one at a time: a change that arrives while the previous call is still running
/// replaces any change already waiting, and its call starts when the running one finishes (every call carries the whole list, so only the newest matters).
/// An exception, or a call that has not finished after 30 seconds, counts toward the 3-error limit.
/// Implement this or <see cref="IGroupAware"/>. If a class implements both, only this one is called.
/// </summary>
public interface IAsyncGroupAware { Task GroupsChangedAsync(IReadOnlyList<GroupInfo> groups); }

/// <summary>
/// Optional. Implement it on the extension that handles "folder". When the user clicks a group on the taskbar, the host asks it
/// whether the group opens one folder directly instead of showing the group popup. Return the folder path, or null to let the host
/// show the group popup as usual. Called on the UI thread. <see cref="IAppGroupExtension.Configure"/> is not called first, so use only the group you are
/// given and what you already hold. Exceptions count toward the 3-error limit.
/// </summary>
public interface IGroupOpenHandler { string? DirectTarget(GroupInfo group); }

/// <summary>
/// One item of the group being edited, for an element placed in the "editor.item" slot (the area of a list row, after the name).
/// Path is the item's file, folder or group shortcut. Index and Count are as the editor holds the items now, saved or not.
/// </summary>
public sealed record EditorItemInfo(string Path, string? Args, string Name, bool IsFolder, bool IsGroup, int Index, int Count);

/// <summary>
/// What an extension receives for one XAML element it declared in its manifest ("elements").
/// The host loaded the XAML and placed it; the extension wires its behavior here, because the
/// XAML itself cannot carry event attributes (there is no code-behind).
/// </summary>
public sealed class ElementContext
{
    /// <summary>The element's "key" from the manifest.</summary>
    public string Key { get; init; } = "";
    /// <summary>Where this copy was placed, for example "editor.footer".</summary>
    public string Slot { get; init; } = "";
    /// <summary>The loaded XAML root. Use Root.FindName("x") for nested x:Name elements.</summary>
    public FrameworkElement Root { get; init; } = null!;
    /// <summary>The group being edited (-1 = a new group). Null where there is no group (Home).</summary>
    public int? GroupId { get; init; }
    /// <summary>
    /// Set only for elements placed in "editor.item": the list row this copy belongs to. There is one copy per row, and the host
    /// builds them again whenever the items change (an item added, removed or moved, or the Customize dialog closed), so
    /// read the state here, show or hide Root, and keep nothing between calls. Null in every other slot.
    /// </summary>
    public EditorItemInfo? Item { get; init; }

    // Supplied by the host.
    public Func<string, object?>? ValueReader { get; init; }
    public Action<string, object?>? ValueWriter { get; init; }
    public Func<string, UIElement, bool, Task>? DialogShower { get; init; }
    public Func<string, string?, string?, Task<bool>>? ItemAdder { get; init; }

    public const int ContractVersion = 1;
    /// <summary>Handle of the AppGroup window, for owning a file dialog. Set in the group editor; IntPtr.Zero on Home.</summary>
    public IntPtr WindowHandle { get; init; }

    /// <summary>
    /// Adds a file or folder to the group being edited, as if the user had picked it from the Add menu.
    /// It is kept until the user saves the group. Returns false if the path is blank or does not exist,
    /// is already in the group, or there is no group editor (Home).
    /// </summary>
    public Task<bool> AddItemAsync(string path, string? tooltip = null, string? args = null) =>
        ItemAdder?.Invoke(path, tooltip, args) ?? Task.FromResult(false);
    /// <summary>
    /// A per-group value, by a key the extension declared in its manifest "groupFields". Returns the value
    /// set during this edit if there is one, else the stored value (including the "legacyKey" fallback).
    /// Null when the key is not declared or there is no group.
    /// </summary>
    public object? GetValue(string key) => ValueReader?.Invoke(key);

    /// <summary>
    /// Sets a per-group value (bool for toggles, string otherwise). It is kept until the user saves the
    /// group, then stored and pushed to the extension through IGroupAware. Cancel drops it.
    /// </summary>
    public void SetValue(string key, object? value) => ValueWriter?.Invoke(key, value);

    /// <summary>Shows <paramref name="body"/> in AppGroup's standard dialog, with the Close button.</summary>
    public Task ShowDialogAsync(string title, UIElement body) => ShowDialogAsync(title, body, true);

    /// <summary>Same, but <paramref name="showClose"/> = false hides the Close button (the X in the header stays).</summary>
    public Task ShowDialogAsync(string title, UIElement body, bool showClose) =>
        DialogShower?.Invoke(title, body, showClose) ?? Task.CompletedTask;
}

/// <summary>
/// Optional. Implement it to wire the XAML elements declared in the manifest ("elements").
/// Called once per placed element, every time the page that shows it is built. On the editor page it is
/// called after the group has loaded, so GroupId and GetValue are valid. Do not keep the element between calls.
/// For "editor.item" it is called once per list row (see <see cref="ElementContext.Item"/>), and again for each row when the items change.
/// </summary>
public interface IElementAware { void ElementCreated(string key, ElementContext ctx); }


/// <summary>One popup item, as an extension sees it.</summary>
public sealed record ItemInfo(string Path, string? Args, string Name,
    bool IsFolder, bool IsSubgroup, string? SubgroupName, string? GroupName);

/// <summary>A dot under an item. Color: "#RRGGBB", "#AARRGGBB", "accent" or "auto" (a grey that suits the current theme). The host owns shape and position.</summary>
public sealed record ItemBadge(string Color)
{
    public string Shape { get; init; } = "bar";   // "bar" (default) or "dot"
}

/// <summary>
/// Optional. Needs "decorates": ["popup.item"] in the manifest. Called on the UI thread each time the host
/// refreshes an open popup (about every 2 s). Return an array the same length as items; null = no badge.
/// Keep it cheap. Exceptions count toward the 3-error limit.
/// </summary>
public interface IItemDecorator { ItemBadge?[] GetBadges(IReadOnlyList<ItemInfo> items); }

/// <summary>
/// Optional. Needs "intercepts": ["popup.item.click"] in the manifest. Called when the user left-clicks a popup item,
/// after the popups are closed. Return true if you handled it (the host does not launch); false to let the host launch.
/// Configure is called first, so your toggles are current. Right-click menu actions do not pass through here.
/// </summary>
public interface IItemClickHandler { bool ItemClicked(ItemInfo item); }

/// <summary>
/// Optional. Needs "observes": ["popup.item.click"] in the manifest (contract 2). Called when the user left-clicks a popup item,
/// after the popups are closed, for every observing extension. It cannot stop the launch and does not block other extensions' handlers.
/// Configure is called first. Exceptions count toward the 3-error limit.
/// </summary>
public interface IItemClickObserver { void ItemClicked(ItemInfo item); }