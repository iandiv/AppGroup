using AppGroup.Extensibility;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;

namespace AppGroup {


    // Fields that extensions add to the group editor ("Others" section), drawn from their manifests:
    //   "groupFields": [ { "key", "type": "toggle|choice|text", "label", "description", "default", "options", "legacyKey" } ]
    // Values are stored per group by ExtensionManager and pushed to the extension through IGroupAware.
    public sealed partial class EditGroupPage {
        private readonly List<(ExtensionEntry Ext, GroupField Field, FrameworkElement Control)> _extFields = new();

        // Old "Show on Tray" value from groups.json. Written back unchanged so nothing is lost
        // if the TrayIcon extension is not installed.
        private bool _legacyShowOnTray;

        // XAML elements extensions place in the editor (manifest "elements"; see ElementHost).
        private readonly ElementHost _elementHost = new();
        private bool _elementSlotsRegistered;
        private IReadOnlyList<BuiltElement> _builtElements = Array.Empty<BuiltElement>();

        // Values elements set through ElementContext.SetValue. SaveExtensionValues commits them; Cancel drops them.
        private readonly Dictionary<(string ExtId, string Key), object> _pendingValues = new();

        private const string CardXaml =
            "<Border xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Margin='0,0,0,2' Padding='10,10,15,10' " +
            "BorderThickness='1' CornerRadius='5' " +
            "Background='{ThemeResource CardBackgroundFillColorDefaultBrush}' " +
            "BorderBrush='{ThemeResource CardStrokeColorDefaultBrush}'/>";

        private void BuildExtensionFields() {
            ExtensionFieldsHost.Children.Clear();
            _extFields.Clear();

            foreach (var (ext, field) in ExtensionManager.GroupFields().Where(x => x.Field.Render)) {   // render:false = an element draws it
                FrameworkElement control = field.Type switch {
                    "choice" => BuildChoice(field),
                    "text" => new TextBox { MinWidth = 160, VerticalAlignment = VerticalAlignment.Center },
                    _ => new ToggleSwitch { OnContent = "", OffContent = "", MinWidth = 0, VerticalAlignment = VerticalAlignment.Center }
                };

                var label = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                label.Children.Add(new TextBlock { Text = field.Label, Margin = new Thickness(10, 0, 0, 0), TextWrapping = TextWrapping.Wrap });
                if (!string.IsNullOrEmpty(field.Description))
                    label.Children.Add(new TextBlock {
                        Text = field.Description,
                        Margin = new Thickness(10, 0, 0, 0),
                        FontSize = 12,
                        Opacity = 0.7,
                        TextWrapping = TextWrapping.Wrap
                    });

                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.Children.Add(label);
                Grid.SetColumn(control, 1);
                grid.Children.Add(control);

                var card = (Border)XamlReader.Load(CardXaml);
                card.Child = grid;
                ExtensionFieldsHost.Children.Add(card);
                _extFields.Add((ext, field, control));
            }

            OthersHeader.Visibility = _extFields.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        // Call on every visit, after BuildExtensionFields(). ElementCreated is raised later, from LoadExtensionValues,
        // because the group (and so GroupId and the stored values) is not known yet.
        private void BuildElements() {

            if (!_elementSlotsRegistered) {
                _elementHost.Register("editor.footer", FooterPanel, FooterAboveHost, left: FooterLeftHost, verticalDefault: HorizontalAlignment.Right);
                _elementHost.Register("editor.customize", CustomizeHost);
                _elementHost.Register("editor.header", ListHeaderHost, collapseInline: true);

                _elementSlotsRegistered = true;
            }

            _elementHost.ItemAdder = AddItemFromExtensionAsync;   // ElementContext.AddItemAsync 
            _elementHost.WindowHandle = _owner.Hwnd;         // ElementContext.WindowHandle

            _pendingValues.Clear();
            _builtElements = _elementHost.Build();
        }

        private void RaiseElementsCreated(int groupId) {
            var built = _builtElements;
            _builtElements = Array.Empty<BuiltElement>();   // once per build
            RaiseElementsCreated(built, groupId);
        }

        // ElementContext.GetValue("liveItems"): the editor's items as they are now, saved or not, one path per line.
        // Tabs use it (instead of the saved group) to list the folders / groups in the group being edited.
        private const string LiveItemsKey = "liveItems";
        private string LiveItems() => string.Join("\n", ExeFiles.Select(f => f.FilePath));

        private void RaiseElementsCreated(IReadOnlyList<BuiltElement> built, int groupId) {
            _elementHost.RaiseCreated(built, groupId,
                (b, key) => key == LiveItemsKey ? LiveItems()
                          : _pendingValues.TryGetValue((b.Ext.Id, key), out var v) ? v
                          : ExtensionManager.GetGroupValue(b.Ext, key, groupId),
                WriteElementValue,
              (title, body, showClose, owner) => ElementHost.ShowDialogAsync(this.XamlRoot, title, body, showClose, owner));
        }

        // ───────────── item rows ("editor.item") ─────────────
        // Every row of the item list has a strip after the item's name. Extensions place elements in it (a badge, a short text...),
        // one copy per row. The host owns the strip and knows nothing about what goes in it: it builds the elements when a row gets its
        // item, builds them again when the items change or a value could have changed, and raises ElementCreated with ElementContext.Item.

        private const string ItemSlot = "editor.item";
        private readonly List<StackPanel> _itemPanels = new();   // the strips of the rows that are on screen

        private void ItemElements_Loaded(object sender, RoutedEventArgs e) {
            if (sender is not StackPanel panel) return;
            if (!_itemPanels.Contains(panel)) _itemPanels.Add(panel);
            FillItemPanel(panel, force: false);   // the DataContext may have been set before the row was loaded
        }

        private void ItemElements_Unloaded(object sender, RoutedEventArgs e) {
            if (sender is StackPanel panel) _itemPanels.Remove(panel);
        }

        private void ItemElements_DataContextChanged(FrameworkElement sender, DataContextChangedEventArgs args) {
            if (sender is StackPanel panel) FillItemPanel(panel, force: true);   // a recycled row now shows another item
        }

        // Builds the elements of one row. force = false keeps what is already built for the same item.
        private void FillItemPanel(StackPanel panel, bool force) {
            var item = panel.DataContext as ExeFileModel;
            if (!force && item != null && ReferenceEquals(panel.Tag, item)) return;

            panel.Children.Clear();
            panel.Tag = item;
            panel.Visibility = Visibility.Collapsed;
            if (item == null) return;

            var built = _elementHost.BuildInto(ItemSlot, panel);
            if (built.Count == 0) return;
            panel.Visibility = Visibility.Visible;

            var info = new EditorItemInfo(item.FilePath, item.Args, item.DisplayName,
                System.IO.Directory.Exists(item.FilePath), IsGroupShortcut(item.FilePath), ExeFiles.IndexOf(item), ExeFiles.Count);
            _elementHost.RaiseCreated(built, GroupId,
                (b, key) => key == LiveItemsKey ? LiveItems()
                          : _pendingValues.TryGetValue((b.Ext.Id, key), out var v) ? v
                          : ExtensionManager.GetGroupValue(b.Ext, key, GroupId),
                WriteElementValue,
              (title, body, showClose, owner) => ElementHost.ShowDialogAsync(this.XamlRoot, title, body, showClose, owner),
                info);
            if (panel.Children.Count == 0) panel.Visibility = Visibility.Collapsed;   // every element was removed after an error
        }

        // The items or a value changed: build the elements of the rows that are on screen again.
        private void RefreshItemElements() {
            foreach (var panel in _itemPanels.ToList()) FillItemPanel(panel, force: true);
        }

        private void WriteElementValue(BuiltElement b, string key, object value) {
            if (!ExtensionManager.HasGroupField(b.Ext, key)) { Debug.WriteLine($"{b.Ext.Id}: SetValue('{key}') ignored, not declared in groupFields"); return; }
            if (value is bool or string) _pendingValues[(b.Ext.Id, key)] = value;
            else Debug.WriteLine($"{b.Ext.Id}: SetValue('{key}') ignored, only bool and string are supported");
        }

        // ───────────── Customize dialog tabs ─────────────
        // The dialog normally shows one page of settings. An extension can add tabs ("tabs" in its manifest) and place elements
        // in them ("editor.tab.<key>"). When at least one extension tab applies to the group being edited, the dialog gets a tab bar:
        // "Group" (the host's own settings) first, then the extension tabs. Otherwise nothing changes and the dialog is shown exactly
        // as before. The host knows nothing about what a tab holds; the manifest's "showWhen" is the only condition it evaluates.

        private const double CustomizeTabBarHeight = 48;   // SelectorBar + its margin; AdjustCustomizeHeight takes it off the room left

        // One tab an extension declared: its title and slot (Def) and the controls that hold its elements.
        private sealed class ExtTab {
            public ExtTab(TabDef def) { Def = def; }
            public TabDef Def { get; set; }
            public StackPanel Host { get; } = new() { Spacing = 2 };
            public ScrollViewer Scroll { get; } = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Visibility = Visibility.Collapsed };
        }

        private readonly Dictionary<string, ExtTab> _extTabs = new();   // by slot; created the first time the tab applies
        private readonly List<ExtTab> _shownTabs = new();               // the extension tabs of the dialog that is open
        private Grid? _customizeShell;   // non-null only while the dialog is open with tabs

        // A group item is the shortcut Groups\<Name>\<Name>.lnk (the same test the Add Group picker uses to create it).
        internal static bool IsGroupShortcut(string? path) {
            if (string.IsNullOrEmpty(path) || !path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return false;
            string? dir = System.IO.Path.GetDirectoryName(path);
            if (string.IsNullOrEmpty(dir)) return false;
            string groupsRoot = System.IO.Path.Combine(AppPaths.BaseDataPath, "Groups");
            return dir.StartsWith(groupsRoot, StringComparison.OrdinalIgnoreCase)
                && string.Equals(System.IO.Path.GetFileNameWithoutExtension(path), System.IO.Path.GetFileName(dir), StringComparison.OrdinalIgnoreCase);
        }

        // Whether a tab's "showWhen" holds for the items of the editor as they are now, saved or not.
        private bool TabApplies(TabDef tab) => tab.ShowWhen switch {
            "hasItems" => ExeFiles.Any(),
            "hasGroups" => ExeFiles.Any(f => IsGroupShortcut(f.FilePath)),
            "hasFolders" => ExeFiles.Any(f => System.IO.Directory.Exists(f.FilePath) || ShellPlaces.IsPlace(f.FilePath)),
            _ => true   // "always"
        };

        // Places the elements of every extension tab that applies with fresh controls and raises ElementCreated for them.
        // False when no tab has anything to show, so the dialog opens without tabs.
        private bool PrepareExtensionTabs() {
            foreach (var t in _extTabs.Values) { t.Scroll.Content = null; t.Host.Children.Clear(); }   // detach from the previous dialog
            _shownTabs.Clear();
            foreach (var (_, def) in ExtensionManager.Tabs()) {
                if (!TabApplies(def) || !ExtensionManager.Elements(def.Slot).Any()) continue;
                if (!_extTabs.TryGetValue(def.Slot, out var tab)) {
                    _extTabs[def.Slot] = tab = new ExtTab(def);
                    _elementHost.Register(def.Slot, tab.Host, lazy: true);   // built each time the dialog opens, not with the page
                }
                tab.Def = def;   // the manifest may have been read again since
                var built = _elementHost.RebuildSlot(def.Slot);
                if (built.Count == 0) continue;
                RaiseElementsCreated(built, GroupId);   // values set earlier in this edit are read back from _pendingValues
                // An element can be removed again at once (disabled after errors in ElementCreated).
                if (tab.Host.Children.Count > 0) _shownTabs.Add(tab);
            }
            return _shownTabs.Count > 0;
        }

        // Group | the extension tabs. The body of each tab keeps its own state: switching only shows and hides them.
        private int _prevCustomizeTab = -1;   // -1: the first selection shows without animation

        private FrameworkElement BuildCustomizeShell() {
            Detach(CustomizeBody);   // from the dialog of the last open
            _prevCustomizeTab = -1;

            var groupTab = new SelectorBarItem { Text = Loc.T("EditDlgTabGroup"), IsSelected = true };
            var bar = new SelectorBar { Margin = new Thickness(0, -20, 0, 8), HorizontalAlignment = HorizontalAlignment.Left };
            bar.Items.Add(groupTab);
            var tabOf = new Dictionary<SelectorBarItem, ExtTab>();
            foreach (var t in _shownTabs) {
                var item = new SelectorBarItem { Text = t.Def.Title };
                tabOf[item] = t;
                bar.Items.Add(item);
                t.Scroll.Content = t.Host;
                t.Scroll.Visibility = Visibility.Collapsed;
            }
            bar.SelectionChanged += (s, _) => {
                if (s.SelectedItem is not SelectorBarItem sel) return;
                int index = s.Items.IndexOf(sel);
                tabOf.TryGetValue(sel, out var active);   // null = the host's own "Group" tab

                CustomizeBody.Visibility = active == null ? Visibility.Visible : Visibility.Collapsed;
                foreach (var t in _shownTabs) t.Scroll.Visibility = t == active ? Visibility.Visible : Visibility.Collapsed;
                AdjustCustomizeHeight();

                if (_prevCustomizeTab >= 0 && index != _prevCustomizeTab) {
                    if (active != null) SlideTabIn(active.Scroll, fromRight: index > _prevCustomizeTab);
                    else SlideTabIn(CustomizeBody, fromRight: index > _prevCustomizeTab);
                }
                _prevCustomizeTab = index;
            };

            var shell = new Grid();
            shell.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            shell.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            Grid.SetRow(bar, 0);
            Grid.SetRow(CustomizeBody, 1);
            CustomizeBody.Visibility = Visibility.Visible;
            shell.Children.Add(bar);
            shell.Children.Add(CustomizeBody);
            foreach (var t in _shownTabs) {
                Grid.SetRow(t.Scroll, 1);
                shell.Children.Add(t.Scroll);
            }
            return shell;
        }

        // Same idea as SlideNavigationTransitionInfo: the new tab slides in from the side it is on, with a short fade.
        private static void SlideTabIn(FrameworkElement panel, bool fromRight) {
            var visual = ElementCompositionPreview.GetElementVisual(panel);
            ElementCompositionPreview.SetIsTranslationEnabled(panel, true);
            var compositor = visual.Compositor;
            var decelerate = compositor.CreateCubicBezierEasingFunction(new Vector2(0.1f, 0.9f), new Vector2(0.2f, 1f));

            var slide = compositor.CreateScalarKeyFrameAnimation();
            slide.InsertKeyFrame(0f, fromRight ? 60f : -60f);
            slide.InsertKeyFrame(1f, 0f, decelerate);
            slide.Duration = TimeSpan.FromMilliseconds(300);

            var fade = compositor.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(0f, 0f);
            fade.InsertKeyFrame(1f, 1f);
            fade.Duration = TimeSpan.FromMilliseconds(200);

            visual.StartAnimation("Translation.X", slide);
            visual.StartAnimation("Opacity", fade);
        }

        // The dialog body for this open: the tabs when an extension tab applies, CustomizeBody alone otherwise.
        private FrameworkElement CreateCustomizeContent() {
            if (_customizeShell != null) { _customizeShell.Children.Clear(); _customizeShell = null; }
            if (!PrepareExtensionTabs()) { CustomizeBody.Visibility = Visibility.Visible; return CustomizeBody; }
            return _customizeShell = (Grid)BuildCustomizeShell();
        }

        // Height left for the extension tabs' own scroll areas (the Group tab is sized by AdjustCustomizeHeight through CustomizeScroll).
        private void AdjustExtensionTabHeights(double room) {
            foreach (var t in _shownTabs) t.Scroll.MaxHeight = Math.Max(room, 120);
        }

        private static ComboBox BuildChoice(GroupField field) {
            var cb = new ComboBox { MinWidth = 140, VerticalAlignment = VerticalAlignment.Center };
            foreach (var o in field.Options) cb.Items.Add(o);
            return cb;
        }

        // groupId -1 = a new group: the fields show their defaults.
        private void LoadExtensionValues(int groupId) {
            foreach (var (ext, field, control) in _extFields) {
                object value = ExtensionManager.GetGroupValue(ext, field, groupId);
                switch (control) {
                    case ToggleSwitch t: t.IsOn = value is bool b && b; break;
                    case ComboBox c: c.SelectedItem = value as string; if (c.SelectedItem == null && c.Items.Count > 0) c.SelectedIndex = 0; break;
                    case TextBox tb: tb.Text = value as string ?? ""; break;
                }
            }
            RaiseElementsCreated(groupId);   // the group is known now: let the extensions' elements read their values
        }

        // Call after the group itself was written to groups.json (extensions read it back).
        private void SaveExtensionValues() {
            foreach (var byExt in _extFields.GroupBy(x => x.Ext.Id)) {
                var values = new Dictionary<string, object>();
                foreach (var (_, field, control) in byExt)
                    values[field.Key] = control switch {
                        ToggleSwitch t => t.IsOn,
                        ComboBox c => c.SelectedItem as string ?? "",
                        TextBox tb => tb.Text ?? "",
                        _ => null
                    };
                ExtensionManager.SetGroupValues(byExt.Key, GroupId, values.Where(kv => kv.Value != null)
                    .ToDictionary(kv => kv.Key, kv => (object)kv.Value));
            }
            // Values set by elements (ElementContext.SetValue) win over the controls above.
            foreach (var byExt in _pendingValues.GroupBy(kv => kv.Key.ExtId))
                ExtensionManager.SetGroupValues(byExt.Key, GroupId, byExt.ToDictionary(kv => kv.Key.Key, kv => (object)kv.Value));
            _pendingValues.Clear();
            ExtensionManager.NotifyGroupsChanged();
        }
    }
}