#nullable enable
using AppGroup.Extensibility;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace AppGroup;

/// <summary>An element that was loaded and placed. Kept so ElementCreated can be raised once the page has its data.</summary>
internal sealed record BuiltElement(ExtensionEntry Ext, ElementDef Def, string Slot, FrameworkElement Root);

/// <summary>
/// Places the XAML elements extensions declare in their manifest ("elements") into a page.
/// A page registers its slots once, then calls Build() every time it is shown and RaiseCreated()
/// when the data the extensions need (the group) is ready. A bad element is skipped and logged.
/// </summary>
internal sealed class ElementHost {
    private sealed record SlotHost(Panel Inline, Panel? Vertical, bool CollapseInline, Panel? Left, HorizontalAlignment? VerticalDefault, bool Lazy);

    private readonly Dictionary<string, SlotHost> _slots = new();
    private readonly List<(Panel Panel, UIElement Element, string ExtId, string Slot)> _placed = new();

    // Menu slots (e.g. "home.menu"): the element is a menu item that goes into a MenuFlyout.
    private readonly Dictionary<string, MenuFlyout> _menus = new();
    private readonly List<(MenuFlyout Menu, MenuFlyoutItemBase Item, string ExtId)> _placedMenu = new();


    /// <param name="inline">Where "inline" placements go (and the only panel for slots without orientation).</param>
    /// <param name="vertical">Where "vertical" placements go, if the slot has such a panel.</param>
    /// <param name="collapseInline">Collapse the inline panel while it is empty (for panels added only to host elements).</param>
    /// <param name="left">Where "align": "left" inline placements go, if the slot has a left side.</param>
    /// <param name="verticalDefault">HorizontalAlignment for vertical placements that set no "align" (null = leave as is).</param>
    /// <param name="lazy">Build() skips this slot. The page builds it later with RebuildSlot (a tab that is created when it is opened).</param>
    public void Register(string slot, Panel inline, Panel? vertical = null, bool collapseInline = false,
                         Panel? left = null, HorizontalAlignment? verticalDefault = null, bool lazy = false) =>
        _slots[slot] = new SlotHost(inline, vertical, collapseInline, left, verticalDefault, lazy);

    /// <summary>Registers a slot whose elements are menu items placed in <paramref name="menu"/>.</summary>
    public void RegisterMenu(string slot, MenuFlyout menu) => _menus[slot] = menu;

    /// <summary>Set by the group editor: adds an item to the group being edited (ElementContext.AddItemAsync).</summary>
    public Func<string, string?, string?, Task<bool>>? ItemAdder { get; set; }

    /// <summary>Set by pages that own a window: passed to extensions as ElementContext.WindowHandle.</summary>
    public IntPtr WindowHandle { get; set; }

    /// <summary>Removes what the last Build() placed, then places every element of every registered slot.</summary>
    public IReadOnlyList<BuiltElement> Build() {
        Clear();
        var built = new List<BuiltElement>();
        var starts = new Dictionary<Panel, int>();   // how many "start" elements each panel already got

        foreach (var (slot, host) in _slots)
            if (!host.Lazy) PlaceSlot(slot, host, starts, built);

        var menuStarts = new Dictionary<MenuFlyout, int>();
        foreach (var (slot, menu) in _menus)
            foreach (var (ext, def, placement) in ExtensionManager.Elements(slot)) {
                try {
                    if (LoadXaml(ext, def) is not { } root) continue;
                    if (root is not MenuFlyoutItemBase item) {
                        Debug.WriteLine($"Element {ext.Id}/{def.Key}: the XAML root of a menu slot must be a MenuFlyoutItem, MenuFlyoutSubItem or MenuFlyoutSeparator");
                        continue;
                    }
                    menu.Items.Insert(MenuIndexFor(menu, placement, menuStarts, ext, def), item);
                    _placedMenu.Add((menu, item, ext.Id));
                    Track(root, ext);
                    built.Add(new BuiltElement(ext, def, slot, item));
                }
                catch (Exception ex) { Debug.WriteLine($"Element {ext.Id}/{def.Key} in {slot}: {ex.Message}"); ExtensionManager.ReportFault(ext, ex); }
            }

        UpdateVisibility();
        return built;
    }

    // Loads and places every element of one panel slot.
    private void PlaceSlot(string slot, SlotHost host, Dictionary<Panel, int> starts, List<BuiltElement> built) {
        foreach (var (ext, def, placement) in ExtensionManager.Elements(slot)) {
            try {
                var root = LoadXaml(ext, def);
                if (root == null) continue;
                var panel = placement.Orientation == "vertical" && host.Vertical != null ? host.Vertical
                          : placement.Align == "left" && host.Left != null ? host.Left
                          : host.Inline;
                ApplyAlign(root, panel, placement.Align, panel == host.Vertical ? host.VerticalDefault : null);
                panel.Children.Insert(IndexFor(panel, placement, starts, ext, def), root);
                _placed.Add((panel, root, ext.Id, slot));
                Track(root, ext);
                built.Add(new BuiltElement(ext, def, slot, root));
            }
            catch (Exception ex) { Debug.WriteLine($"Element {ext.Id}/{def.Key} in {slot}: {ex.Message}"); ExtensionManager.ReportFault(ext, ex); }
        }
    }

    /// <summary>Removes what one slot holds and places its elements again with fresh controls. Use it for a slot registered with
    /// lazy: true, each time its tab is about to be shown. The caller raises ElementCreated for the result (RaiseCreated).</summary>
    public IReadOnlyList<BuiltElement> RebuildSlot(string slot) {
        var built = new List<BuiltElement>();
        if (!_slots.TryGetValue(slot, out var host)) return built;
        foreach (var p in _placed.Where(x => x.Slot == slot).ToList()) { p.Panel.Children.Remove(p.Element); _placed.Remove(p); }
        PlaceSlot(slot, host, new Dictionary<Panel, int>(), built);
        UpdateVisibility();
        return built;
    }

    /// <summary>Places the elements of <paramref name="slot"/> into a panel the caller owns and is not registered (the panel of one list row,
    /// "editor.item"). Nothing is remembered: the caller clears the panel itself before it builds again, and raises ElementCreated
    /// for the result (RaiseCreated with the item).</summary>
    public IReadOnlyList<BuiltElement> BuildInto(string slot, Panel panel) {
        var built = new List<BuiltElement>();
        var starts = new Dictionary<Panel, int>();
        foreach (var (ext, def, placement) in ExtensionManager.Elements(slot)) {
            try {
                var root = LoadXaml(ext, def);
                if (root == null) continue;
                ApplyAlign(root, panel, placement.Align, null);
                panel.Children.Insert(IndexFor(panel, placement, starts, ext, def), root);
                Track(root, ext);
                built.Add(new BuiltElement(ext, def, slot, root));
            }
            catch (Exception ex) { Debug.WriteLine($"Element {ext.Id}/{def.Key} in {slot}: {ex.Message}"); ExtensionManager.ReportFault(ext, ex); }
        }
        return built;
    }

    /// <summary>Removes everything one extension placed (it was disabled after errors).</summary>
    public void RemoveFor(string extId) {
        foreach (var p in _placed.Where(x => x.ExtId == extId).ToList()) { p.Panel.Children.Remove(p.Element); _placed.Remove(p); }
        foreach (var p in _placedMenu.Where(x => x.ExtId == extId).ToList()) { p.Menu.Items.Remove(p.Item); _placedMenu.Remove(p); }
        UpdateVisibility();
    }

    public void Clear() {
        foreach (var (panel, element, _, _) in _placed) panel.Children.Remove(element);
        _placed.Clear();
        foreach (var (menu, item, _) in _placedMenu) menu.Items.Remove(item);
        _placedMenu.Clear();
        UpdateVisibility();
    }

    /// <summary>Calls IElementAware.ElementCreated for each built element. groupId is null where there is no group (Home).
    /// item is set for "editor.item" elements: the list row they were built for.</summary>
    public void RaiseCreated(IEnumerable<BuiltElement> built, int? groupId,
                             Func<BuiltElement, string, object?> read,
                             Action<BuiltElement, string, object?> write,
Func<string, UIElement, bool, string?, Task> dialog,
                             EditorItemInfo? item = null) {
        foreach (var b in built) {
            try {
                var element = b;
                if (ExtensionManager.InstanceOf(b.Ext) is not IElementAware aware) continue;   // static XAML: nothing to wire
                using var scope = ExtensionManager.Active(b.Ext);   // after InstanceOf: Load() has its own scope

                aware.ElementCreated(b.Def.Key, new ElementContext {
                    Key = b.Def.Key,
                    Slot = b.Slot,
                    Root = b.Root,
                    GroupId = groupId,
                    Item = item,
                    ItemAdder = ItemAdder,
                    WindowHandle = WindowHandle,
                    ValueReader = key => read(element, key),
                    ValueWriter = (key, value) => write(element, key, value),
                    DialogShower = (title, body, showClose) => dialog(title, body, showClose, Via(element.Ext, title))
                });

            }
            catch (Exception ex) { Debug.WriteLine($"ElementCreated {b.Ext.Id}/{b.Def.Key}: {ex.Message}"); ExtensionManager.ReportFault(b.Ext, ex); }
        }
    }
    // Null (no subtitle) when it would only repeat the dialog title. The id is never hidden when it differs from the name.
    private static string? Via(ExtensionEntry ext, string title) {
        static string Key(string? s) => new string((s ?? "").Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        string name = string.IsNullOrWhiteSpace(ext.Name) ? ext.Id : ext.Name;
        bool idSameAsName = Key(name) == Key(ext.Id);
        if (idSameAsName && Key(title) == Key(name)) return null;
        return idSameAsName ? $"via {name}" : $"via {name} ({ext.Id})";
    }
    /// <summary>The standard AppGroup dialog around an extension's body. showClose = false leaves only the X.</summary>
    public static Task ShowDialogAsync(XamlRoot root, string title, UIElement body, bool showClose = true, string? owner = null) {
        var content = body as FrameworkElement ?? new ContentControl { Content = body };
        return CustomDialog.ShowAsync(root, title, content, null, showClose ? Loc.T("DialogClose") : null, card: false, subtitle: owner);
    }

    // ── helpers ──

    // Best effort: a click handler an extension wired runs outside any host call, so a hard crash inside it would
    // not name the extension. From pointer-down until the next idle turn after release, the extension counts as active.
    // (Caught exceptions are attributed by their stack trace anyway; this only helps with crashes that kill the process.)
    private static void Track(FrameworkElement root, ExtensionEntry ext) {
        ExtensionManager.Scope? scope = null;
        Microsoft.UI.Dispatching.DispatcherQueueTimer? cap = null;

        void End() { cap?.Stop(); var s = scope; scope = null; s?.Dispose(); }
        void EndLater() => root.DispatcherQueue?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, End);

        void Begin() {
            if (scope != null) return;
            scope = ExtensionManager.Active(ext);
            if (cap == null && root.DispatcherQueue != null) {
                cap = root.DispatcherQueue.CreateTimer();
                cap.Interval = TimeSpan.FromSeconds(2);
                cap.IsRepeating = false;
                cap.Tick += (_, _) => End();   // safety net: the release never arrived
            }
            cap?.Start();
        }

        root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => Begin()), true);
        root.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) => EndLater()), true);
        root.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler((_, _) => EndLater()), true);
        root.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler((_, _) => EndLater()), true);
        root.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((_, _) => Begin()), true);
        root.AddHandler(UIElement.KeyUpEvent, new KeyEventHandler((_, _) => EndLater()), true);
    }
    private static FrameworkElement? LoadXaml(ExtensionEntry ext, ElementDef def) {
        string path = Path.Combine(ext.Dir, def.Xaml);
        if (!File.Exists(path)) { Debug.WriteLine($"Element {ext.Id}/{def.Key}: '{def.Xaml}' not found"); return null; }
        if (XamlReader.Load(File.ReadAllText(path)) is FrameworkElement root) return root;
        Debug.WriteLine($"Element {ext.Id}/{def.Key}: the XAML root is not a FrameworkElement");
        return null;
    }

    // Vertical stacks: align is the element's own HorizontalAlignment. Horizontal panels: it is which panel (Left/Inline).
    private static void ApplyAlign(FrameworkElement root, Panel panel, string? align, HorizontalAlignment? fallback) {
        if (panel is not StackPanel { Orientation: Orientation.Vertical }) return;
        HorizontalAlignment? a = align switch {
            "left" => HorizontalAlignment.Left,
            "center" => HorizontalAlignment.Center,
            "right" => HorizontalAlignment.Right,
            "stretch" => HorizontalAlignment.Stretch,
            _ => fallback
        };
        if (a != null) root.HorizontalAlignment = a.Value;
    }

    private static int IndexFor(Panel panel, ElementPlacement p, Dictionary<Panel, int> starts, ExtensionEntry ext, ElementDef def) {
        var children = panel.Children;

        int AtStart() {
            starts.TryGetValue(panel, out int n);
            starts[panel] = n + 1;
            return Math.Min(n, children.Count);
        }

        int Anchored() {
            var anchor = p.Anchor == null ? null : children.OfType<FrameworkElement>().FirstOrDefault(c => c.Name == p.Anchor);
            if (anchor != null) {
                int i = children.IndexOf(anchor);
                return p.Position == "before" ? i : i + 1;
            }
            Debug.WriteLine($"Element {ext.Id}/{def.Key}: anchor '{p.Anchor}' not found in {p.Slot}");
            return p.Position == "before" ? AtStart() : children.Count;
        }

        return p.Position switch {
            "start" => AtStart(),
            "before" or "after" => Anchored(),
            _ => children.Count
        };
    }

    // Same rules as IndexFor, for the items of a MenuFlyout. "anchor" is the x:Name of an item already in the menu.
    private static int MenuIndexFor(MenuFlyout menu, ElementPlacement p, Dictionary<MenuFlyout, int> starts, ExtensionEntry ext, ElementDef def) {
        var items = menu.Items;

        int AtStart() {
            starts.TryGetValue(menu, out int n);
            starts[menu] = n + 1;
            return Math.Min(n, items.Count);
        }

        int Anchored() {
            var anchor = p.Anchor == null ? null : items.FirstOrDefault(c => c.Name == p.Anchor);
            if (anchor != null) {
                int i = items.IndexOf(anchor);
                return p.Position == "before" ? i : i + 1;
            }
            Debug.WriteLine($"Element {ext.Id}/{def.Key}: anchor '{p.Anchor}' not found in {p.Slot}");
            return p.Position == "before" ? AtStart() : items.Count;
        }

        return p.Position switch {
            "start" => AtStart(),
            "before" or "after" => Anchored(),
            _ => items.Count
        };
    }

    private void UpdateVisibility() {
        foreach (var host in _slots.Values) {
            if (host.CollapseInline) host.Inline.Visibility = host.Inline.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (host.Vertical != null) host.Vertical.Visibility = host.Vertical.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (host.Left != null) host.Left.Visibility = host.Left.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}