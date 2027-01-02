using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Windows.Graphics;
using WinUIEx;

namespace NestedGroups
{
    public sealed partial class NestedGroupWindow : Window
    {
        private const int BUTTON_MARGIN = 4;
        private const string Ns = "xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"";

        private static ElementTheme _hostTheme = ElementTheme.Default;
        private static bool _flyoutOpen;
        private static readonly SemaphoreSlim _iconSem = new(6, 6);
        private const int ChildPoolMax = 4;
        private static readonly Stack<NestedGroupWindow> _childPool = new();   // hidden sub windows kept for reuse (building one is expensive)
        private static BitmapImage _placeholder;
        private static Style _gridItemStyle;
        private static readonly JsonSerializerOptions JsonOpts = new()
        {
            PropertyNameCaseInsensitive = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };

        public static bool IsFlyoutOpen => _flyoutOpen;
        public event Action<string, string, string> ActionRequested;

        private NestedGroupWindow _parent;
        private NestedGroupWindow _child;
        private readonly WindowHelper _windowHelper;
        private readonly ObservableCollection<NestedItem> _items = new();
        private Payload _payload;
        private GroupDto _group;
        private Look _look;
        private GridView _gridView;
        private NativeMethods.POINT _click;
        private NativeMethods.RECT? _anchor;    // screen rect of the parent's icon this sub group was opened from (null = place near the click)
        private CancellationTokenSource _cts = new();
        private Storyboard _sb;
        private bool _cardLayoutActive;
        private NestedItem _subItem;            // the item whose sub group is open (kept highlighted while it shows)
        private NestedItem _closedItem;         // the item whose sub group a click on this window just closed
        private long _closedAt;
        private bool _hasBeenShown;             // a window shown for the first time needs a short pause to settle its acrylic backdrop

        private readonly PopupSearch _search;
        private bool _tooltips = true;

        public NestedGroupWindow() : this(null) { }

        private NestedGroupWindow(NestedGroupWindow parent)
        {
            InitializeComponent();
            _parent = parent;
            Title = "Nested Group";

            _windowHelper = new WindowHelper(this);
            DwmAcrylic.Attach(this, MainGrid);
            _windowHelper.IsMaximizable = false;
            _windowHelper.IsMinimizable = false;
            _windowHelper.IsResizable = true;
            _windowHelper.HasBorder = true;
            _windowHelper.HasTitleBar = false;
            _windowHelper.IsAlwaysOnTop = true;

            NativeMethods.PositionWindowOffScreen(this.GetWindowHandle());
            int disableTransitions = 1;   // 1 = disable the DWM show/hide fade (same as FolderPopup)
            NativeMethods.DwmSetWindowAttribute(this.GetWindowHandle(), NativeMethods.DWMWA_TRANSITIONS_FORCEDISABLED, ref disableTransitions, sizeof(int));
            var wa = DisplayArea.Primary.WorkArea;
            AppWindow.Resize(new SizeInt32(wa.Width * 2, wa.Height * 2));
            this.Hide();
            AppWindow.IsShownInSwitchers = false;
            if (Content is FrameworkElement fe) fe.RequestedTheme = _hostTheme;
            // Any press inside this window, even one an item already handled (handledEventsToo = true).
            MainGrid.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnAnyPointerPressed), true);
            _search = new PopupSearch(this, MainGrid, Header, Header, HeaderText, HeaderEditButton, ScrollView, SearchTop, SearchBottom)
            {
                Filter = FilterItems,
                Measure = MeasureItems,
                OpenFirst = () => { if (_gridView?.Items.Count > 0 && _gridView.Items[0] is NestedItem first) OpenItem(first); }
            };
        }

        // A click anywhere in this window closes its sub group (and the ones opened from that).
        // Works on the press itself, so it does not depend on this window being activated.
        private void OnAnyPointerPressed(object sender, PointerRoutedEventArgs e)
        {
            if (_child == null) { _closedItem = null; return; }
            _closedItem = _subItem;             // if the click is on the icon that opened it, OpenChild must not reopen it
            _closedAt = Environment.TickCount64;
            CloseChild();
        }

        // ── Host API (called by reflection) ─────────────────────────────────────

        public void ApplyTheme(ElementTheme t)
        {
            _hostTheme = t;
            if (Content is FrameworkElement fe) fe.RequestedTheme = t;
        }

        public Task ShowAsync(string payloadJson, string groupName, int x, int y) =>
            ShowAsync(payloadJson, groupName, x, y, default);

        // anchor = screen rectangle of the host popup's icon this group was opened from (empty = the host sent none: place near x, y)
        public async Task ShowAsync(string payloadJson, string groupName, int x, int y, RectInt32 anchor)
        {
            CloseChild();
            _payload = JsonSerializer.Deserialize<Payload>(payloadJson, JsonOpts);

            if (IsSingleFolder(groupName, out var folder))
            {
                CloseAll();                     // hide a nested window still showing another group
                Raise("folder", folder, "");
                return;
            }

            NativeMethods.RECT? at = anchor.Width > 0 && anchor.Height > 0
                ? new NativeMethods.RECT { left = anchor.X, top = anchor.Y, right = anchor.X + anchor.Width, bottom = anchor.Y + anchor.Height }
                : null;
            await ShowGroupAsync(groupName, new NativeMethods.POINT { X = x, Y = y }, SubGroupStore.GuessEdge(groupName), null, at);
        }
        public void CloseAll()
        {
            CloseChild();
            _search.Reset();
            HideWindow();
            UnsubscribeGrid();
            _items.Clear();
            GridPanel.Children.Clear();
            _group = null;
            _flyoutOpen = false;
            var wa = DisplayArea.Primary.WorkArea;
            _windowHelper.SetSize(wa.Width * 2, wa.Height * 2);
        }

        public bool ContainsWindow(IntPtr h) =>
            this.GetWindowHandle() == h || (_child?.ContainsWindow(h) ?? false);

        // ── Show / build ────────────────────────────────────────────────────────

        private GroupDto FindGroup(string name) =>
            _payload?.Groups.Values.FirstOrDefault(g => g.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

        // A group with exactly one item, and that item is a folder: open the folder directly (same as the main popup).
        private bool IsSingleFolder(string name, out string folder)
        {
            var g = FindGroup(name);
            var only = g?.Items.Count == 1 ? g.Items[0] : null;
            folder = only?.Kind == "folder" ? only.Target : null;
            return folder != null;
        }

        // edge = the Sub Group choice for this group inside its parent; parent = the look of the window that opened it (null = the main popup)
        private async Task ShowGroupAsync(string name, NativeMethods.POINT click, SubDto edge, Look? parent, NativeMethods.RECT? anchor = null)
        {
            _group = FindGroup(name);
            if (_group == null) return;
            _click = click;
            _anchor = anchor;
            _cts.Cancel();
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            var g = _group;
            _look = LookFor(g, edge, parent);
            var m = _look.M;

            ApplyAppearance();
            var custom = edge?.Mode == "custom" ? edge : null;
            _tooltips = custom?.ShowTooltips ?? g.ShowTooltips;
            BuildContent();
            ApplyGroupLayout(_look.HeaderPosition, _look.Layout, _look.ShowHeader);
            _search.Configure(_look.ShowHeader, _look.HeaderPosition == "Top", custom?.SearchPosition ?? g.SearchPosition,
                custom?.ShowSearchButton ?? g.ShowSearchButton, custom?.ShowEditButton ?? g.ShowEditButton);
            MainGrid.UpdateLayout();

            // size (same math as the old sub popup)
            bool horiz = _look.ShowLabels && _look.LabelPosition == "Right";
            int bw = horiz ? m.WidthH : _look.ShowLabels ? m.ButtonLabel : m.Button;
            int bh = horiz ? m.HeightH : _look.ShowLabels ? m.ButtonLabel : m.Button;
            int cols = Math.Clamp(_look.Columns, 1, Math.Max(1, g.Items.Count));   // an inherited column count can be larger than this group
            int rows = (int)Math.Ceiling((double)g.Items.Count / cols);
            int dw = cols * (bw + BUTTON_MARGIN * 2);
            if (_look.ShowHeader && cols < 2 && !horiz) dw = 2 * (bw + BUTTON_MARGIN * 2);
            if (horiz) dw = Math.Max(dw, m.WidthH + BUTTON_MARGIN * 2);
            int dh = rows * (bh + BUTTON_MARGIN * 2);

            IntPtr mon = NativeMethods.MonitorFromPoint(click, NativeMethods.MONITOR_DEFAULTTONEAREST);
            float scale = NativeMethods.GetDpiScaleForMonitor(mon);
            int sh = (int)(dh * scale);
            if (_look.ShowHeader) sh += (int)(40 * scale);
            int fw = (int)(dw * scale) + (int)(30 * scale);
            int fh = sh + (int)(20 * scale);
            if (_look.Layout == "Card" && _look.ShowHeader) fh += (int)(15 * scale);
            fh = Math.Min(fh, (int)DisplayArea.Primary.WorkArea.Height - 30);

            var hwnd = this.GetWindowHandle();
            NativeMethods.PositionWindowOffScreen(hwnd);

            _windowHelper.SetSize(fw, fh);
            MainGrid.UpdateLayout();
            var compositor = ElementCompositionPreview.GetElementVisual(MainGrid).Compositor;
            await compositor.RequestCommitAsync();
            if (token.IsCancellationRequested) return;
            _windowHelper.IsAlwaysOnTop = true;

            PositionNearClick();               // hidden: moves it onto the click's monitor (Windows may rescale it here)
            _windowHelper.SetSize(fw, fh);     // now on that monitor, so fw/fh are correct
            PositionNearClick();               // again, using the real size
            // Show the window cloaked, let the acrylic backdrop and content render one frame, then uncloak (same as FolderPopup).
            // This hides the window animation / opaque -> acrylic flicker of a first show.
            bool wasShownBefore = _hasBeenShown;
            int cloak = 1;
            NativeMethods.DwmSetWindowAttribute(hwnd, 13 /* DWMWA_CLOAK */, ref cloak, sizeof(int));
            NativeMethods.ShowWindow(hwnd, NativeMethods.SW_SHOWNOACTIVATE);
            try
            {
                await compositor.RequestCommitAsync();
                if (!wasShownBefore) await Task.Delay(50);
            }
            catch { }
            if (token.IsCancellationRequested) return;   // closed meanwhile: it is hidden and parked, leave it cloaked
            DwmAcrylic.Refresh(hwnd);
            cloak = 0;
            NativeMethods.DwmSetWindowAttribute(hwnd, 13, ref cloak, sizeof(int));
            _hasBeenShown = true;
            PopupSearch.TakeFocus(this, MainGrid);
            LoadIcons(token);
            //WarmChildPool();   // a spare for the next sub group, built when idle
        }

        private void ApplyAppearance()
        {
            if (Content is not FrameworkElement root) return;
            if (!string.IsNullOrEmpty(_payload.Accent) && TryParseColor(_payload.Accent, out var c))
            {
                root.RequestedTheme = ElementTheme.Dark;
                MainGrid.Background = new AcrylicBrush { TintColor = c, TintOpacity = 0.8, FallbackColor = c };
            }
            else
            {
                MainGrid.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);   // hit-testable, so a click on the empty area closes the sub group
                root.RequestedTheme = _hostTheme;
            }
        }

        private static bool TryParseColor(string s, out Windows.UI.Color c)
        {
            c = default;
            try
            {
                uint v = Convert.ToUInt32(s.TrimStart('#'), 16);
                c = Windows.UI.Color.FromArgb((byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v);
                return true;
            }
            catch { return false; }
        }

        private void BuildContent()
        {
            _search.Reset();
            UnsubscribeGrid();
            StopEntrance();
            _items.Clear();
            _subItem = null;
            GridPanel.Children.Clear();
            HeaderText.Text = "";
            GridPanel.RenderTransform = null;
            GridPanel.Opacity = 0;
            var g = _group;

            if (_look.ShowHeader)
            {
                Header.Visibility = Visibility.Visible;
                HeaderText.Text = g.Name;
                ScrollView.Margin = new Thickness(0, 0, 0, 5);
            }
            else
            {
                Header.Visibility = Visibility.Collapsed;
                ScrollView.Margin = new Thickness(0, 5, 0, 5);
            }

            var (itemTemplate, panelTemplate) = CreateTemplates(_look);
            _gridView = new GridView
            {
                SelectionMode = ListViewSelectionMode.None,
                IsItemClickEnabled = true,
                HorizontalAlignment = HorizontalAlignment.Left,
                CanDragItems = true,
                CanReorderItems = g.CanReorder && _look.SortMode != "Alphabetical",   // a sorted list cannot be reordered
                AllowDrop = true,
                ItemTemplate = itemTemplate,
                ItemContainerStyle = GetGridItemStyle(),
                ItemsPanel = panelTemplate,
            };
            _gridView.ItemContainerTransitions = null;
            _gridView.Transitions = null;
            _gridView.RightTapped += GridView_RightTapped;
            _gridView.DragItemsCompleted += GridView_DragItemsCompleted;
            _gridView.ItemClick += GridView_ItemClick;
            HookPressAnimation(_gridView);
            // tag sub group items so the Hover Open extension can find them; set on every reuse of a container
            _gridView.ContainerContentChanging += (_, e) => Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(
                e.ItemContainer, e.Item is NestedItem { Kind: "group" } ? "AppGroupSubgroup" : "");

            _placeholder ??= new BitmapImage();
            // Same key the host sorts by (the tooltip), so the order matches the Group tab.
            var ordered = _look.SortMode == "Alphabetical"
                ? g.Items.OrderBy(i => i.Tooltip, StringComparer.OrdinalIgnoreCase).ToList()
                : g.Items;
            foreach (var i in ordered)
                _items.Add(new NestedItem
                {
                    Path = i.Path,
                    ToolTip = i.Tooltip,
                    TipText = _tooltips ? i.Tooltip : null,
                    Args = i.Args ?? "",
                    Kind = i.Kind ?? "app",
                    Target = i.Target,
                    IconPath = i.IconPath,
                    Icon = _placeholder
                });
            _gridView.ItemsSource = _items;
            GridPanel.Children.Add(_gridView);
        }

        private void UnsubscribeGrid()
        {
            if (_gridView == null) return;
            _gridView.RightTapped -= GridView_RightTapped;
            _gridView.DragItemsCompleted -= GridView_DragItemsCompleted;
            _gridView.ItemClick -= GridView_ItemClick;
            _gridView = null;
        }

        private static Style GetGridItemStyle()
        {
            if (_gridItemStyle != null) return _gridItemStyle;
            var style = new Style(typeof(GridViewItem));
            if (Application.Current.Resources.TryGetValue("DefaultGridViewItemStyle", out object o) && o is Style basedOn)
                style.BasedOn = basedOn;
            style.Setters.Add(new Setter(FrameworkElement.MinWidthProperty, 0.0));
            style.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 0.0));
            return _gridItemStyle = style;
        }

        // parent = the opening window's look (a window opened from the main popup has none); custom = values saved for this pair; own = the group's own.
        // Columns, header, header position, layout and sort follow the same rule (payload.Main carries the main popup's values).
        // SortMode: the group's own (the host sends CanReorder = false for an alphabetical group) or the one saved for "custom".
        private Look LookFor(GroupDto g, SubDto edge, Look? parent)
        {
            string label(string p) => string.IsNullOrEmpty(p) ? "Bottom" : p;
            Look Own() => new Look(IconMetrics.For(g.IconSize), g.ShowLabels, g.LabelSize > 0 ? g.LabelSize : 12, label(g.LabelPosition),
                                   Math.Max(1, g.Columns), g.ShowHeader, g.HeaderPosition ?? "Top", g.Layout ?? "Default",
                                   g.CanReorder ? "Manual" : "Alphabetical");
            switch (edge?.Mode)
            {
                case "own": return Own();
                case "custom":
                    bool header = edge.ShowHeader;
                    return new Look(IconMetrics.For(edge.IconSize), edge.ShowLabels, edge.LabelSize > 0 ? edge.LabelSize : 12, label(edge.LabelPosition),
                                    Math.Max(1, edge.Columns), header, edge.HeaderPosition ?? "Top", header ? edge.Layout ?? "Default" : "Default",
                                    edge.SortMode ?? "Manual");
                default:
                    if (parent.HasValue) return parent.Value;
                    var m = _payload.Main;
                    if (m == null) return Own();
                    var own = Own();
                    var look = own with { M = IconMetrics.For(m.IconSize), ShowLabels = m.ShowLabels, LabelSize = m.LabelSize > 0 ? m.LabelSize : 12, LabelPosition = label(m.LabelPosition) };
                    if (m.Columns <= 0) return look;
                    return look with
                    {
                        Columns = m.Columns,
                        ShowHeader = m.ShowHeader,
                        HeaderPosition = m.HeaderPosition ?? "Top",
                        Layout = m.ShowHeader ? m.Layout ?? "Default" : "Default",
                        SortMode = m.SortMode ?? "Manual"
                    };
            }
        }

        private static (DataTemplate, ItemsPanelTemplate) CreateTemplates(Look look)
        {
            var m = look.M;
            int fs = look.LabelSize;
            bool horiz = look.ShowLabels && look.LabelPosition == "Right";
            string item; int w, h; string align = "Center";
            // Highlight drawn behind an item while its sub group is open (NestedItem.SubOpen). Same colour as the hover highlight,
            // no blue bar. The negative margin stretches it over the whole cell (BUTTON_MARGIN on every side).
            string hot = @"<Border Visibility=""{Binding HotVisibility}"" CornerRadius=""5"" Margin=""-" + BUTTON_MARGIN + @""" Background=""{ThemeResource SubtleFillColorSecondaryBrush}"" IsHitTestVisible=""False""/>";

            // Arrow chip on the icon's bottom-right corner: marks an item that opens a sub group (same as the main popup).
            string chip = @"<Border Width=""13"" Height=""13"" CornerRadius=""4"" HorizontalAlignment=""Right"" VerticalAlignment=""Bottom""
 Margin=""0,0,-4,-3"" IsHitTestVisible=""False"" Visibility=""{Binding SubgroupVisibility}"" Background=""{ThemeResource AccentFillColorDefaultBrush}"">
 <FontIcon Glyph=""&#xE76C;"" FontSize=""8"" Foreground=""{ThemeResource TextOnAccentFillColorPrimaryBrush}""/></Border>";

            if (horiz)
            {
                w = m.WidthH + BUTTON_MARGIN * 2; h = m.HeightH + BUTTON_MARGIN * 2; align = "Left";
                item = $@"<DataTemplate {Ns}>
<Grid Width=""{m.WidthH}"" Height=""{m.HeightH}"" Background=""Transparent"" ToolTipService.ToolTip=""{{Binding TipText}}"">
 {hot}
 <StackPanel Orientation=""Horizontal"" VerticalAlignment=""Center"" HorizontalAlignment=""Left"">
  <Grid Width=""{m.Icon}"" Height=""{m.Icon}"" VerticalAlignment=""Center"" Margin=""8,0,8,0"">
   <Image Source=""{{Binding Icon}}"" Stretch=""Uniform"" />
   {chip}
  </Grid>
  <TextBlock Text=""{{Binding ToolTip}}"" FontSize=""{fs}"" TextTrimming=""CharacterEllipsis"" VerticalAlignment=""Center"" Margin=""5,0,0,0"" MaxWidth=""{m.WidthH - m.Icon - 12 - 6}"" Opacity=""0.9"" />
 </StackPanel></Grid></DataTemplate>";
            }
            else if (look.ShowLabels)
            {
                w = h = m.ButtonLabel + BUTTON_MARGIN * 2;
                item = $@"<DataTemplate {Ns}>
<Grid VerticalAlignment=""Center"" HorizontalAlignment=""Center"" Width=""{m.ButtonLabel}"" Height=""{m.ButtonLabel}"" Background=""Transparent"" ToolTipService.ToolTip=""{{Binding TipText}}"">
 {hot}
 <StackPanel VerticalAlignment=""Center"" HorizontalAlignment=""Center"" Width=""{m.ButtonLabel}"" Height=""{m.ButtonLabel}"">
  <Grid Width=""{m.Icon}"" Height=""{m.Icon}"" HorizontalAlignment=""Center"" Margin=""4,6,4,2"">
   <Image Source=""{{Binding Icon}}"" Stretch=""Uniform"" />
   {chip}
  </Grid>
  <TextBlock Text=""{{Binding ToolTip}}"" FontSize=""{fs}"" TextTrimming=""CharacterEllipsis"" TextAlignment=""Center"" HorizontalAlignment=""Center"" MaxWidth=""{m.ButtonLabel - 4}"" Opacity=""0.9"" />
 </StackPanel></Grid></DataTemplate>";
            }
            else
            {
                w = h = m.Button + BUTTON_MARGIN * 2;
                item = $@"<DataTemplate {Ns}>
<Grid VerticalAlignment=""Center"" HorizontalAlignment=""Center"" UseLayoutRounding=""True"" Width=""{m.Button}"" Height=""{m.Button}"" Background=""Transparent"" ToolTipService.ToolTip=""{{Binding TipText}}"">
 {hot}
 <Grid Width=""{m.Icon}"" Height=""{m.Icon}"" VerticalAlignment=""Center"" HorizontalAlignment=""Center"">
   <Image Source=""{{Binding Icon}}"" Stretch=""Uniform"" />
   {chip}
  </Grid>
</Grid></DataTemplate>";
            }

            string panel = $@"<ItemsPanelTemplate {Ns}>
<ItemsWrapGrid Orientation=""Horizontal"" ItemWidth=""{w}"" ItemHeight=""{h}"" HorizontalAlignment=""{align}"" VerticalAlignment=""Center""/></ItemsPanelTemplate>";

            return ((DataTemplate)XamlReader.Load(item), (ItemsPanelTemplate)XamlReader.Load(panel));
        }

        // ── Layout / theme (copied from PopupWindow) ────────────────────────────

        private void ApplyCardBrush(ElementTheme theme)
        {
            if (!_cardLayoutActive) return;
            bool isDark = theme == ElementTheme.Dark ||
                (theme == ElementTheme.Default && Application.Current.RequestedTheme == ApplicationTheme.Dark);
            ScrollView.Background = new SolidColorBrush(isDark
                ? Windows.UI.Color.FromArgb(13, 255, 255, 255) : Windows.UI.Color.FromArgb(179, 255, 255, 255));
            ScrollView.BorderBrush = new SolidColorBrush(isDark
                ? Windows.UI.Color.FromArgb(25, 0, 0, 0) : Windows.UI.Color.FromArgb(15, 0, 0, 0));
        }

        private void ApplyGroupLayout(string headerPosition, string layout, bool groupHeader)
        {
            if (!groupHeader) layout = "Default";
            _cardLayoutActive = layout == "Card";
            if (_cardLayoutActive)
            {
                ApplyCardBrush((Content as FrameworkElement)?.RequestedTheme ?? ElementTheme.Default);
                ScrollView.BorderThickness = new Thickness(0, 0, 0, 1);
            }
            else
            {
                ScrollView.Background = null;
                ScrollView.BorderBrush = null;
                ScrollView.BorderThickness = new Thickness(0);
            }

            var headerParent = Header.Parent as FrameworkElement;
            if (headerPosition == "Top")
            {
                Grid.SetRow(ScrollView, 2);
                if (headerParent != null) Grid.SetRow(headerParent, 1);
                MainGrid.RowDefinitions[1].Height = GridLength.Auto;
                MainGrid.RowDefinitions[2].Height = new GridLength(1, GridUnitType.Star);
                MainGrid.Margin = groupHeader ? new Thickness(0, 0, -1, -5) : new Thickness(0, -10, -1, -10);
                Header.Margin = layout == "Card" ? new Thickness(15, 5, 5, 5) : new Thickness(10, 5, 5, -5);
                HeaderEditButton.Padding = layout == "Card" ? new Thickness(10) : new Thickness(7);
                GridPanel.Padding = groupHeader ? new Thickness(0) : new Thickness(0, 10, 0, 15);
                GridPanel.Margin = layout == "Card" ? new Thickness(0, 0, -5, -15) : new Thickness(0, -5, -5, -25);
            }
            else
            {
                Grid.SetRow(ScrollView, 1);
                if (headerParent != null) Grid.SetRow(headerParent, 2);
                MainGrid.RowDefinitions[1].Height = new GridLength(1, GridUnitType.Star);
                MainGrid.RowDefinitions[2].Height = GridLength.Auto;
                MainGrid.Margin = groupHeader ? new Thickness(0, 0, -1, 0) : new Thickness(0, -10, -1, -10);
                Header.Margin = layout == "Card" ? new Thickness(15, 1, 5, 5) : new Thickness(10, -5, 5, 5);
                HeaderEditButton.Padding = layout == "Card" ? new Thickness(10) : new Thickness(7);
                GridPanel.Padding = new Thickness(0);
                GridPanel.Margin = layout == "Card" ? new Thickness(0, 0, -5, -15) : new Thickness(0, 0, -5, -15);
            }
        }

        // ── Positioning (PositionSubPopupNearParent) ────────────────────────────

        private void PositionNearClick()
        {
            var hwnd = this.GetWindowHandle();
            if (!NativeMethods.GetWindowRect(hwnd, out var wr)) return;
            int w = wr.right - wr.left, h = wr.bottom - wr.top;
            var c = _click;
            if (_anchor is { } ar) c = new NativeMethods.POINT { X = (ar.left + ar.right) / 2, Y = (ar.top + ar.bottom) / 2 };

            IntPtr monitor = NativeMethods.MonitorFromPoint(c, NativeMethods.MONITOR_DEFAULTTONEAREST);
            var mi = new NativeMethods.MONITORINFO { cbSize = (uint)Marshal.SizeOf<NativeMethods.MONITORINFO>() };
            NativeMethods.GetMonitorInfo(monitor, ref mi);

            bool same = mi.rcWork.top == mi.rcMonitor.top && mi.rcWork.bottom == mi.rcMonitor.bottom &&
                        mi.rcWork.left == mi.rcMonitor.left && mi.rcWork.right == mi.rcMonitor.right;
            bool tbTop = !same && mi.rcWork.top > mi.rcMonitor.top;
            bool tbLeft = !same && mi.rcWork.left > mi.rcMonitor.left;
            bool tbRight = !same && mi.rcWork.right < mi.rcMonitor.right;

            // Opened from an icon of the parent: the point to stay clear of is the icon's edge facing the popup
            // (top edge for a taskbar at the bottom, so the popup sits just above the icon), not the cursor.
            if (_anchor is { } an)
            {
                int cx = (an.left + an.right) / 2, cy = (an.top + an.bottom) / 2;
                c = tbLeft ? new NativeMethods.POINT { X = an.right, Y = cy }
                  : tbRight ? new NativeMethods.POINT { X = an.left, Y = cy }
                  : tbTop ? new NativeMethods.POINT { X = cx, Y = an.bottom }
                  : new NativeMethods.POINT { X = cx, Y = an.top };
            }

            int x, y;
            if (tbLeft)
            {
                x = c.X + 10; if (x + w > mi.rcWork.right) x = c.X - w - 10;
                y = c.Y - h / 2;
            }
            else if (tbRight)
            {
                x = c.X - w - 10; if (x < mi.rcWork.left) x = c.X + 10;
                y = c.Y - h / 2;
            }
            else if (tbTop)
            {
                x = c.X - w / 2; y = c.Y + 10;
                if (y + h > mi.rcWork.bottom) y = mi.rcWork.bottom - h;
            }
            else
            {
                x = c.X - w / 2; y = c.Y - h - 10;
                if (y < mi.rcWork.top) y = mi.rcWork.top;
            }
            x = Math.Max(mi.rcWork.left, Math.Min(x, mi.rcWork.right - w));
            y = Math.Max(mi.rcWork.top, Math.Min(y, mi.rcWork.bottom - h));

            NativeMethods.SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0,
                NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
        }

        // ── Icons + entrance animation ──────────────────────────────────────────

        private void LoadIcons(CancellationToken token)
        {
            int total = _items.Count, loaded = 0, icon = _look.M.Icon;
            if (total == 0) { GridPanel.Opacity = 1; return; }
            foreach (var item in _items.ToList())
                _ = LoadIconAsync(item, token, icon, () => {
                    if (Interlocked.Increment(ref loaded) == total && !token.IsCancellationRequested)
                    {
                        if (_payload.ContentSlide) TriggerContentAnimation();
                        else GridPanel.Opacity = 1;
                    }
                });
        }

        private async Task LoadIconAsync(NestedItem item, CancellationToken token, int iconSize, Action done)
        {
            try
            {
                await _iconSem.WaitAsync(token);
                try
                {
                    string p = item.IconPath;
                    if (!string.IsNullOrEmpty(p) && File.Exists(p))
                    {
                        byte[] bytes = await Task.Run(() => File.ReadAllBytes(p), token);
                        if (!token.IsCancellationRequested)
                        {
                            using var ms = new MemoryStream(bytes);
                            using var ras = ms.AsRandomAccessStream();
                            var bmp = new BitmapImage { DecodePixelWidth = iconSize, DecodePixelHeight = iconSize };
                            await bmp.SetSourceAsync(ras);
                            if (!token.IsCancellationRequested) item.Icon = bmp;
                        }
                    }
                }
                finally { _iconSem.Release(); }
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"NestedGroups icon: {ex.Message}"); }
            done();
        }

        private void TriggerContentAnimation()
        {
            GridPanel.Opacity = 1;
            NativeMethods.GetCursorPos(out var cursor);
            IntPtr monitor = NativeMethods.MonitorFromPoint(cursor, NativeMethods.MONITOR_DEFAULTTONEAREST);
            var mi = new NativeMethods.MONITORINFO { cbSize = (uint)Marshal.SizeOf<NativeMethods.MONITORINFO>() };
            NativeMethods.GetMonitorInfo(monitor, ref mi);

            bool same = mi.rcWork.top == mi.rcMonitor.top && mi.rcWork.bottom == mi.rcMonitor.bottom &&
                        mi.rcWork.left == mi.rcMonitor.left && mi.rcWork.right == mi.rcMonitor.right;
            bool slideOnX = false; double from = 40;
            if (!same)
            {
                if (mi.rcWork.left > mi.rcMonitor.left) { slideOnX = true; from = -40; }
                else if (mi.rcWork.right < mi.rcMonitor.right) { slideOnX = true; from = 40; }
                else if (mi.rcWork.top > mi.rcMonitor.top) { slideOnX = false; from = -40; }
            }

            var transform = new TranslateTransform { X = slideOnX ? from : 0, Y = slideOnX ? 0.5 : from };
            GridPanel.RenderTransform = transform;

            var sb = new Storyboard();
            var slide = new DoubleAnimation
            {
                From = from,
                To = slideOnX ? 0 : 0.5,
                Duration = new Duration(TimeSpan.FromMilliseconds(350)),
                EasingFunction = new CircleEase { EasingMode = EasingMode.EaseOut }
            };
            Storyboard.SetTarget(slide, transform);
            Storyboard.SetTargetProperty(slide, slideOnX ? "X" : "Y");
            var fade = new DoubleAnimation { From = 0, To = 1, Duration = new Duration(TimeSpan.FromMilliseconds(150)) };
            Storyboard.SetTarget(fade, GridPanel);
            Storyboard.SetTargetProperty(fade, "Opacity");
            sb.Children.Add(slide);
            sb.Children.Add(fade);
            sb.Completed += (_, _) => GridPanel.RenderTransform = null;
            _sb = sb;
            sb.Begin();
        }

        private void StopEntrance()
        {
            if (_sb == null) return;
            try { _sb.Stop(); } catch { }
            _sb = null;
        }

        // ── Interaction ─────────────────────────────────────────────────────────

        private void Raise(string action, string path, string args)
        {
            if (_parent != null) _parent.Raise(action, path, args);
            else ActionRequested?.Invoke(action, path, args ?? "");
        }

        private void GridView_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is NestedItem it) OpenItem(it);
        }

        private int FilterItems(string q)
        {
            if (_gridView == null) return 0;
            CloseChild();
            var matches = q.Length == 0 ? null : _items.Where(i =>
                (i.ToolTip?.Contains(q, StringComparison.CurrentCultureIgnoreCase) ?? false)
                || (Path.GetFileNameWithoutExtension(i.Path)?.Contains(q, StringComparison.CurrentCultureIgnoreCase) ?? false)).ToList();
            _gridView.ItemsSource = matches == null ? _items : matches;
            // reordering saves the whole list, so it is off while only part of it is shown
            _gridView.CanReorderItems = matches == null && _group.CanReorder && _look.SortMode != "Alphabetical";
            return matches?.Count ?? _items.Count;
        }

        private (int, int, double, double) MeasureItems(double width)
        {
            var panel = _gridView?.ItemsPanelRoot as ItemsWrapGrid;
            if (panel == null) return (_items.Count, 1, 0, 0);
            return (_items.Count, Math.Max(1, (int)(width / panel.ItemWidth)), panel.ItemHeight, ScrollView.ScrollableHeight);
        }

        private void OpenItem(NestedItem it)
        {
            switch (it.Kind)
            {
                case "group": OpenChild(it.Target, it); break;
                case "folder": Raise("folder", it.Target, ""); break;
                default: Raise("launch", it.Path, it.Args); break;
            }
        }

        private async void OpenChild(string name, NestedItem from = null)
        {
            // Clicking the icon whose sub group is showing closes it (toggle). Either it is still open, or the same click
            // already closed it with the press of this click (OnAnyPointerPressed).
            if (from != null && ((from == _subItem && _child != null) ||
                                 (from == _closedItem && Environment.TickCount64 - _closedAt < 3000)))
            {
                _closedItem = null;
                CloseChild();
                return;
            }
            // No cycle guard: A > B > C > B opens B again (each click opens one more window, it cannot loop by itself).
            if (FindGroup(name) == null) return;

            CloseChild();
            if (IsSingleFolder(name, out var folder)) { Raise("folder", folder, ""); return; }
            NativeMethods.GetCursorPos(out var click);
            var child = RentChild();
            _child = child;
            SetSubItem(from);   // the icon stays highlighted while its sub group is showing (no blue bar)
            NativeMethods.RECT? anchor = TryGetItemScreenRect(from, out var ir) ? (NativeMethods.RECT?)ir : null;
            try { await child.ShowGroupAsync(name, click, SubGroupStore.EdgeFor(_group?.Name, name), _look, anchor); }
            catch (Exception ex) { SetSubItem(null); System.Diagnostics.Debug.WriteLine($"NestedGroups open child: {ex.Message}"); }
        }

        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hWnd, ref NativeMethods.POINT p);

        // Screen rectangle (physical pixels) of an item's cell in this window, or false when it is not realized.
        private bool TryGetItemScreenRect(NestedItem item, out NativeMethods.RECT r)
        {
            r = default;
            try
            {
                if (item == null || _gridView == null) return false;
                if (_gridView.ContainerFromItem(item) is not FrameworkElement fe || fe.XamlRoot == null) return false;
                var tl = fe.TransformToVisual(null).TransformPoint(new Windows.Foundation.Point(0, 0));
                double s = fe.XamlRoot.RasterizationScale;
                var origin = new NativeMethods.POINT();                  // client area origin on screen
                if (!ClientToScreen(this.GetWindowHandle(), ref origin)) return false;
                r.left = origin.X + (int)Math.Round(tl.X * s);
                r.top = origin.Y + (int)Math.Round(tl.Y * s);
                r.right = r.left + (int)Math.Round(fe.ActualWidth * s);
                r.bottom = r.top + (int)Math.Round(fe.ActualHeight * s);
                return r.right > r.left && r.bottom > r.top;
            }
            catch { return false; }
        }

        private void SetSubItem(NestedItem item)
        {
            if (_subItem != null) _subItem.SubOpen = false;
            _subItem = item;
            if (item != null) item.SubOpen = true;
        }

        private void CloseChild()
        {
            SetSubItem(null);
            var c = _child;
            if (c == null) return;
            _child = null;
            c.CloseChild();
            c.HideWindow();
            ReleaseToPool(c);
        }

        private NestedGroupWindow RentChild()
        {
            if (_childPool.Count == 0) return new NestedGroupWindow(this) { _payload = _payload };
            var w = _childPool.Pop();
            w._parent = this;
            w._payload = _payload;
            return w;
        }

        // Builds one spare sub window when the UI thread is idle, so the next sub group does not pay for it.
        private void WarmChildPool()
        {
            if (_childPool.Count > 0) return;
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                if (_childPool.Count > 0) return;
                try
                {
                    var spare = new NestedGroupWindow(this);
                    spare._parent = null;
                    _childPool.Push(spare);
                }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"NestedGroups WarmChildPool: {ex.Message}"); }
            });
        }

        // The window is already hidden (HideWindow). Drops what it held for its last group and parks it.
        private static void ReleaseToPool(NestedGroupWindow w)
        {
            w._parent = null;
            w._payload = null;
            w._group = null;
            w._anchor = null;
            w._closedItem = null;
            w._closedAt = 0;
            w.UnsubscribeGrid();
            w._items.Clear();
            w.GridPanel.Children.Clear();
            if (_childPool.Count < ChildPoolMax) _childPool.Push(w);
            else { try { w.Close(); } catch { } }
        }

        private void HideWindow()
        {
            _cts.Cancel();
            StopEntrance();
            var h = this.GetWindowHandle();
            NativeMethods.ShowWindow(h, NativeMethods.SW_HIDE);
            NativeMethods.PositionWindowOffScreen(h);
        }

        private void GridView_DragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args) =>
            Raise("reorder", _group?.Name, string.Join("\n", _items.Select(i => i.Path)));

        // "Edit this Group" edits the main group the popup chain was opened from (the host sends it as payload.Root),
        // not the sub group shown here. An older host sends none: the group shown is edited then.
        private string EditTarget => string.IsNullOrEmpty(_payload?.Root) ? _group?.Name : _payload.Root;

        private void EditGroup_Click(object sender, RoutedEventArgs e) => Raise("edit", EditTarget, "");

        private void GridView_RightTapped(object sender, RightTappedRoutedEventArgs e)
        {
            if ((e.OriginalSource as FrameworkElement)?.DataContext is not NestedItem item) return;

            MenuFlyoutItem Menu(string text, string glyph, Action a)
            {
                var m = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
                m.Click += (_, _) => { try { a(); } catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"NestedGroups menu: {ex.Message}"); } };
                return m;
            }

            string path = item.Path ?? "";
            bool isFolder = item.Kind == "folder";
            bool isGroup = item.Kind == "group";
            bool isDir = isFolder && Directory.Exists(path);                       // a real folder (not a shell place like This PC)
            bool real = File.Exists(path) || Directory.Exists(path);               // something Copy path / Properties can act on

            var flyout = new MenuFlyout();

            // Open
            flyout.Items.Add(Menu(isFolder ? "Open in File Explorer" : "Open", isFolder ? "\ue838" : "\ue8a7", () => Raise("open", item.Path, item.Args)));
            if (!isFolder && !isGroup)
                flyout.Items.Add(Menu("Run as Administrator", "\uE7EF", () => Raise("admin", item.Path, item.Args)));
            if (!isFolder)
                flyout.Items.Add(Menu("Open File Location", "\ued43", () => Raise("location", item.Path, "")));
            if (isDir)
                flyout.Items.Add(Menu("Open in Terminal", "\ue756", () => { OpenTerminal(path); Raise("close", "", ""); }));

            // Copy / info
            flyout.Items.Add(new MenuFlyoutSeparator());
            if (real)
                flyout.Items.Add(Menu("Copy as path", "\ue8c8", () => CopyText($"\"{path}\"")));
            flyout.Items.Add(Menu("Copy name", "\ue8c8", () => CopyText(item.ToolTip ?? "")));
            if (real)
                flyout.Items.Add(Menu("Properties", "\ue946", () => { ShowProperties(path); Raise("close", "", ""); }));

            // Group
            flyout.Items.Add(new MenuFlyoutSeparator());
            bool search = false;   // opened once the menu has closed: closing it moves focus, which would hide the box again
            var searchItem = Menu("Search", "\uE721", () => search = true);
            searchItem.KeyboardAcceleratorTextOverride = "Ctrl+F";
            flyout.Items.Add(searchItem);
            flyout.Items.Add(Menu("Edit this Group", "\ue70f", () => Raise("edit", EditTarget, "")));
            if (_payload.LaunchAll)
                flyout.Items.Add(Menu("Launch All", "\ue8a9", () => Raise("launchall", _group?.Name, "")));

            // The pointer moves onto the menu, so the item loses its hover state: keep it highlighted until the menu closes.
            item.MenuOpen = true;
            flyout.Opened += (_, _) => _flyoutOpen = true;
            flyout.Closed += (_, _) => {
                _flyoutOpen = false;
                item.MenuOpen = false;
                if (search) DispatcherQueue.TryEnqueue(_search.Open);
            };
            flyout.ShowAt(_gridView, e.GetPosition(_gridView));
        }

        // ── Menu helpers ────────────────────────────────────────────────────────

        private static void CopyText(string text)
        {
            var dp = new Windows.ApplicationModel.DataTransfer.DataPackage();
            dp.SetText(text);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp);
        }

        private static void OpenTerminal(string path)
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo { FileName = "wt.exe", Arguments = $"-d \"{path}\"", UseShellExecute = true }); }
            catch { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo { FileName = "cmd.exe", Arguments = $"/k cd /d \"{path}\"", UseShellExecute = true }); }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SHELLEXECUTEINFO
        {
            public int cbSize; public uint fMask; public IntPtr hwnd;
            public string lpVerb, lpFile, lpParameters, lpDirectory;
            public int nShow; public IntPtr hInstApp, lpIDList;
            public string lpClass; public IntPtr hkeyClass;
            public uint dwHotKey; public IntPtr hIcon, hProcess;
        }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool ShellExecuteEx(ref SHELLEXECUTEINFO info);

        // The Windows Properties dialog of a file or folder
        private static void ShowProperties(string path)
        {
            var info = new SHELLEXECUTEINFO
            {
                cbSize = Marshal.SizeOf<SHELLEXECUTEINFO>(),
                fMask = 0x0000000C,          // SEE_MASK_INVOKEIDLIST
                lpVerb = "properties",
                lpFile = path,
                nShow = 5                    // SW_SHOW
            };
            ShellExecuteEx(ref info);
        }
    }
}