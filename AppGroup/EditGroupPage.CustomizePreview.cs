using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Windows.UI;
using System.Numerics;
using Microsoft.UI.Composition;
namespace AppGroup {
    // Live preview inside the Customize dialog. It draws the popup the way PopupWindow does:
    // same item/button sizes, same window-size math (CreateDynamicContent / LoadGroup), same
    // theme + acrylic rules (UpdateMainGridBackground), over the user's desktop wallpaper.
    public sealed partial class EditGroupPage {
        // Popup constants (copied from PopupWindow). Sizes that depend on "Icon size" come from IconMetrics.
        private const int PV_BUTTON_MARGIN = 4;

        private bool _customizeOpen;                 // the preview only refreshes while the dialog is showing
        private static BitmapImage _previewWallpaper;   // static: the page is recreated on every navigation
        private static string _wallpaperKey;                  // path|lastWrite|size of the loaded picture
        private static readonly System.Threading.SemaphoreSlim _wallpaperLock = new(1, 1);
        private ElementTheme? _previewThemeOverride;   // null = follow the popup theme setting

        private static string TagOf(ComboBox box, string fallback = null) =>
            (box.SelectedItem as ComboBoxItem)?.Tag as string ?? fallback;

        private static void SelectByTag(ComboBox box, string tag) {
            var item = box.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (i.Tag as string) == tag);
            if (item != null) box.SelectedItem = item;
        }

        private static string ItemCountText(int n) =>
            n > 1 ? Loc.T("EditDlgItemsCount", n) : n == 1 ? Loc.T("EditDlgItemCountOne") : "";

        private void SelectIconSize(string name) {
            IconSizeComboBox.SelectedItem =
                IconSizeComboBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (i.Tag as string) == name)
                ?? IconSizeComboBox.Items.OfType<ComboBoxItem>().First(i => (i.Tag as string) == "Normal");
        }

        // Auto -> Light -> Dark -> Auto. Lets you see the popup in both modes regardless of your settings.
        private void PreviewTheme_Click(object sender, RoutedEventArgs e) {
            _previewThemeOverride = _previewThemeOverride switch {
                null => ElementTheme.Light,
                ElementTheme.Light => ElementTheme.Dark,
                _ => (ElementTheme?)null
            };
            PreviewThemeIcon.Glyph = _previewThemeOverride switch { ElementTheme.Light => "\uE706", ElementTheme.Dark => "\uE708", _ => "\uE790" };
            ToolTipService.SetToolTip(PreviewThemeButton, Loc.T("EditDlgPreviewTheme", _previewThemeOverride switch { ElementTheme.Light => Loc.T("EditDlgThemeLight"), ElementTheme.Dark => Loc.T("EditDlgThemeDark"), _ => Loc.T("EditDlgThemeAuto") }));
            UpdateCustomizePreview();
        }

        private void CustomizePreview_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateCustomizePreview();

        // ───────────── wallpaper ─────────────

        [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool PreviewSystemParametersInfo(uint action, uint param, StringBuilder buffer, uint winIni);
        private const uint SPI_GETDESKWALLPAPER = 0x0073;

        private static string FindWallpaperPath() {
            try {
                var sb = new StringBuilder(520);
                if (PreviewSystemParametersInfo(SPI_GETDESKWALLPAPER, (uint)sb.Capacity, sb, 0)) {
                    string path = sb.ToString();
                    if (!string.IsNullOrEmpty(path) && File.Exists(path)) return path;
                }
            }
            catch { }
            // Slideshow / spotlight: Windows keeps the current picture here.
            string transcoded = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                @"Microsoft\Windows\Themes\TranscodedWallpaper");
            return File.Exists(transcoded) ? transcoded : null;
        }
        private Storyboard _sizeAnim;
        private bool _previewSized;   // false until the first size is applied; that one is set directly, not animated
        private readonly List<Grid> _previewCells = new();
        private ImplicitAnimationCollection _moveAnims;

        // Any layout-driven change of the cell's Offset now slides instead of jumping
        private void EnableMoveAnimation(UIElement el) {
            var visual = ElementCompositionPreview.GetElementVisual(el);
            if (_moveAnims == null) {
                var c = visual.Compositor;
                var slide = c.CreateVector3KeyFrameAnimation();
                slide.Target = "Offset";
                slide.Duration = TimeSpan.FromMilliseconds(200);
                slide.InsertExpressionKeyFrame(1f, "this.FinalValue",
                    c.CreateCubicBezierEasingFunction(new Vector2(0.2f, 0f), new Vector2(0f, 1f)));
                _moveAnims = c.CreateImplicitAnimationCollection();
                _moveAnims["Offset"] = slide;
            }
            visual.ImplicitAnimations = _moveAnims;
        }
        private void AnimatePreviewSize(double w, double h) {
            _sizeAnim?.Stop();

            if (!_previewSized) {   // first show: no animation from 0
                PreviewPopup.Width = w;
                PreviewPopup.Height = h;
                _previewSized = true;
                return;
            }

            // Start from what's on screen now, so an interrupted animation doesn't jump
            double fromW = PreviewPopup.ActualWidth, fromH = PreviewPopup.ActualHeight;
            if (Math.Abs(fromW - w) < 0.5 && Math.Abs(fromH - h) < 0.5) return;

            var sb = new Storyboard();
            foreach (var (prop, from, to) in new[] { ("Width", fromW, w), ("Height", fromH, h) }) {
                var a = new DoubleAnimation {
                    From = from,
                    To = to,
                    Duration = TimeSpan.FromMilliseconds(200),
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                    EnableDependentAnimation = true   // Width/Height animations need this
                };
                Storyboard.SetTarget(a, PreviewPopup);
                Storyboard.SetTargetProperty(a, prop);
                sb.Children.Add(a);
            }
            sb.Completed += (_, _) => {
                PreviewPopup.Width = w;    // commit, then release the animation hold
                PreviewPopup.Height = h;
                sb.Stop();
            };
            _sizeAnim = sb;
            sb.Begin();
        }

        // Re-checked every time the dialog opens, so a changed wallpaper (or one that differs
        // on another desktop) is picked up. The bitmap is only reloaded when the file changed.
        private async Task EnsurePreviewWallpaperAsync() {
            await _wallpaperLock.WaitAsync();
            try {
                string path = FindWallpaperPath();
                if (path == null) {
                    if (PreviewWallpaper.Source == null && PreviewPane.Background is LinearGradientBrush) return;   // already showing it
                    _previewWallpaper = null;
                    _wallpaperKey = null;
                    PreviewWallpaper.Source = null;
                    PreviewPane.Background = new LinearGradientBrush {
                        StartPoint = new Windows.Foundation.Point(0, 0),
                        EndPoint = new Windows.Foundation.Point(1, 1),
                        GradientStops = {
                            new GradientStop { Color = Color.FromArgb(0xFF, 0x2B, 0x58, 0x76), Offset = 0 },
                            new GradientStop { Color = Color.FromArgb(0xFF, 0x4E, 0x43, 0x76), Offset = 1 } }
                    };
                    return;
                }

                var fi = new FileInfo(path);
                string key = $"{path}|{fi.LastWriteTimeUtc.Ticks}|{fi.Length}";
                if (key != _wallpaperKey || _previewWallpaper == null) {
                    var bmp = new BitmapImage { DecodePixelWidth = 800 };
                    using var fs = File.OpenRead(path);
                    using var ras = fs.AsRandomAccessStream();   // stream load: TranscodedWallpaper has no extension
                    await bmp.SetSourceAsync(ras);
                    _previewWallpaper = bmp;
                    _wallpaperKey = key;
                }
                PreviewPane.Background = new SolidColorBrush(Color.FromArgb(0xFF, 0x1E, 0x1E, 0x1E));
                PreviewWallpaper.Source = _previewWallpaper;
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Preview wallpaper: {ex.Message}"); }
            finally { _wallpaperLock.Release(); }
        }

        // ───────────── theme / acrylic (mirrors PopupWindow.UpdateMainGridBackground) ─────────────

        private static bool PersonalizeFlag(string name, bool whenMissing) {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            object v = key?.GetValue(name);
            return v == null ? whenMissing : (int)v == 1;
        }

        private void ApplyPreviewBackground(out bool isDark) {
            var s = SettingsHelper.GetCurrentSettings();
            string popupTheme = s?.PopupTheme ?? "WindowsMode";

            // Accent acrylic: only in Windows mode, with "accent on Start and taskbar" enabled.
            if (_previewThemeOverride == null && popupTheme == "WindowsMode" && s != null && s.PopupAccentBackground
                && PersonalizeFlag("ColorPrevalence", false)
                && Application.Current.Resources.TryGetValue("SystemAccentColorDark2", out object o) && o is Color accent) {
                PreviewPopup.RequestedTheme = ElementTheme.Dark;
                isDark = true;
                SetPreviewForeground(true);
                PreviewPopup.Background = new AcrylicBrush {
                    TintColor = accent,
                    TintOpacity = 0.8,
                    FallbackColor = Color.FromArgb(0xE6, accent.R, accent.G, accent.B)
                };
                PreviewPopup.BorderBrush = new SolidColorBrush(Color.FromArgb(0x33, 255, 255, 255));
                return;
            }

            bool light = _previewThemeOverride != null ? _previewThemeOverride == ElementTheme.Light : popupTheme switch {
                "Light" => true,
                "Dark" => false,
                "AppMode" => PersonalizeFlag("AppsUseLightTheme", false),
                _ => PersonalizeFlag("SystemUsesLightTheme", false)
            };
            isDark = !light;
            PreviewPopup.RequestedTheme = light ? ElementTheme.Light : ElementTheme.Dark;
            SetPreviewForeground(isDark);

            // Base acrylic tint (what the popup window's AcrylicBase backdrop looks like).
            var tint = light ? Color.FromArgb(0xFF, 0xF3, 0xF3, 0xF3) : Color.FromArgb(0xFF, 0x2C, 0x2C, 0x2C);
            PreviewPopup.Background = new AcrylicBrush {
                TintColor = tint,
                TintOpacity = 0.6,
                FallbackColor = Color.FromArgb(0xD8, tint.R, tint.G, tint.B)
            };
            PreviewPopup.BorderBrush = new SolidColorBrush(light
                ? Color.FromArgb(0x26, 0, 0, 0) : Color.FromArgb(0x33, 255, 255, 255));
        }

        private Brush _previewFg = new SolidColorBrush(Colors.White);

        private void SetPreviewForeground(bool dark) {
            // TextFillColorPrimary: Dark=#FFFFFFFF, Light=#E4000000
            _previewFg = new SolidColorBrush(dark ? Color.FromArgb(0xFF, 255, 255, 255) : Color.FromArgb(0xE4, 0, 0, 0));
            PreviewHeaderText.Foreground = _previewFg;
            PreviewHeaderIcon.Foreground = _previewFg;
            PreviewHeaderSearchIcon.Foreground = _previewFg;
            PreviewSearchText.Foreground = _previewFg;
        }

        // ───────────── preview ─────────────

        private void UpdateCustomizePreview() {
            if (!_customizeOpen) return;
            if (!_customizeOpen || PreviewGrid == null) return;

            // Same rules as save + PopupWindow.ApplyGroupLayout
            bool header = GroupHeader.IsEnabled && GroupHeader.IsOn;
            bool card = header && TagOf(LayoutComboBox) == "Card";
            bool headerTop = TagOf(HeaderPositionComboBox, "Top") == "Top";
            int cols = int.TryParse(GroupColComboBox.SelectedItem?.ToString(), out int c) && c > 0 ? c : 1;
            bool showLabels = ShowLabels.IsOn;
            int labelSize = int.TryParse(LabelSizeComboBox.SelectedItem?.ToString(), out int ls) ? ls : DEFAULT_LABEL_SIZE;
            bool horizontal = showLabels && TagOf(LabelPositionComboBox, DEFAULT_LABEL_POSITION) == "Right";
            var m = IconMetrics.For(TagOf(IconSizeComboBox));
            string searchSide = TagOf(SearchPositionComboBox, "Bottom");
            bool searchOpen = PreviewSearchSwitch.IsOn;
            bool searchInHeader = searchOpen && header && searchSide == (headerTop ? "Top" : "Bottom");
            bool searchRow = searchOpen && !searchInHeader;

            ApplyPreviewBackground(out bool isDark);

            // Items: real ones in the current sort order; placeholders for an empty group.
            var items = GetDisplayOrderedExeFiles()
     .Select(f => (Label: string.IsNullOrWhiteSpace(f.Tooltip)
         ? (ShellPlaces.IsPlace(f.FilePath) ? f.DisplayName : f.FileName)
         : f.Tooltip,
         Icon: f.Icon)).ToList();
            if (items.Count == 0)
                items = Enumerable.Range(1, Math.Max(cols, 4)).Select(i => (Loc.T("EditDlgPreviewApp", i), (string)null)).ToList();

            // ── window size: PopupWindow.LoadGroup math, in DIPs ──
            int bw = horizontal ? m.WidthH : showLabels ? m.ButtonLabel : m.Button;
            int bh = horizontal ? m.HeightH : showLabels ? m.ButtonLabel : m.Button;
            int slotW = bw + PV_BUTTON_MARGIN * 2, slotH = bh + PV_BUTTON_MARGIN * 2;
            int rows = (int)Math.Ceiling((double)items.Count / cols);

            int dynW = cols * slotW;
            if (header && cols < 2 && !horizontal) dynW = 2 * slotW;
            if (horizontal) dynW = Math.Max(dynW, m.WidthH + PV_BUTTON_MARGIN * 2);

            // so convert those pixels to DIPs the same way the window does.
            double scale = XamlRoot?.RasterizationScale ?? 1.0;
            double px = 1.0 / scale;

            // an open search widens a narrow header-less popup, and the items rewrap
            if (searchRow && !header && dynW + 30 * px < 160) {
                cols = Math.Max(cols, 160 / slotW);
                rows = (int)Math.Ceiling((double)items.Count / cols);
                dynW = 160 - (int)(30 * px);
            }
            double width = dynW + 30 * px;
            double height = rows * slotH + (header ? 40 * px : 0) + 20 * px + (card ? 15 * px : 0);
            if (searchRow && !header) height += 38;   // with a header, the search row just takes its place
            double maxHeight = DisplayArea.Primary.WorkArea.Height / scale - 30 * px;   // popup caps at the work area
            height = Math.Min(height, maxHeight);
            AnimatePreviewSize(width, height);

            // ── layout: PopupWindow.ApplyGroupLayout / CreateDynamicContent ──
            PreviewHeader.Visibility = header && !searchRow ? Visibility.Visible : Visibility.Collapsed;
            PreviewHeaderText.Text = string.IsNullOrWhiteSpace(GroupNameTextBox.Text) ? Loc.T("EditDlgGroupName") : GroupNameTextBox.Text.Trim();
            PreviewHeaderEdit.Padding = PreviewHeaderSearch.Padding = new Thickness(card ? 10 : 7);
            PreviewHeaderSearch.Opacity = ShowSearchButtonSwitch.IsOn && !searchInHeader ? 1 : 0;
            PreviewHeaderEdit.Opacity = ShowEditButtonSwitch.IsOn && !searchInHeader ? 1 : 0;   // hidden, not collapsed: same as the popup, the header keeps its height
            PreviewHeader.Margin = headerTop
                ? (card ? new Thickness(15, 5, 5, 5) : new Thickness(10, 5, 5, -5))
                : (card ? new Thickness(15, 1, 5, 5) : new Thickness(10, -5, 5, 5));

            // rows: 0 search (top), 1-2 header and items, 3 search (bottom)
            Grid.SetRow(PreviewScroll, headerTop ? 2 : 1);
            Grid.SetRow(PreviewHeader, headerTop ? 1 : 2);
            PreviewRoot.RowDefinitions[1].Height = headerTop ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
            PreviewRoot.RowDefinitions[2].Height = headerTop ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;

            PreviewHeaderText.Opacity = searchInHeader ? 0 : 1;
            PreviewSearchBox.Visibility = searchOpen ? Visibility.Visible : Visibility.Collapsed;
            PreviewSearchText.Text = Loc.T("EditDlgSearch");
            // inside the header it shares the header's cell and covers the title and buttons
            var searchParent = searchInHeader ? PreviewHeader : PreviewRoot;
            if (!searchParent.Children.Contains(PreviewSearchBox)) {   // Parent can be null before the dialog is shown
                PreviewHeader.Children.Remove(PreviewSearchBox);
                PreviewRoot.Children.Remove(PreviewSearchBox);
                searchParent.Children.Add(PreviewSearchBox);
            }
            Grid.SetColumnSpan(PreviewSearchBox, searchInHeader ? 3 : 1);
            Grid.SetRow(PreviewSearchBox, searchInHeader ? 0 : searchSide == "Top" ? 0 : 3);
            double headerTotal = card ? 39 : 27;   // the same on both sides, like the popup
            double rowSpace = header ? Math.Max(0, headerTotal - 28) / 2 : 5;
            PreviewSearchBox.Margin = searchInHeader
                ? new Thickness(5 - PreviewHeader.Margin.Left, 0, 5 - PreviewHeader.Margin.Right, 0)
                : new Thickness(5, rowSpace, 5, rowSpace);

            PreviewScroll.Margin = !header ? new Thickness(0, 5, 0, 5)
                : headerTop ? new Thickness(0)
                : new Thickness(0, 0, 0, 5);

            if (header && searchRow && !headerTop)   // same as the popup: no margin where the header was
                PreviewScroll.Margin = new Thickness(0);

            if (card) {   // PopupWindow.ApplyCardBrush
                PreviewScroll.Background = new SolidColorBrush(isDark ? Color.FromArgb(13, 255, 255, 255) : Color.FromArgb(179, 255, 255, 255));
                PreviewScroll.BorderBrush = new SolidColorBrush(isDark ? Color.FromArgb(25, 0, 0, 0) : Color.FromArgb(15, 0, 0, 0));
                PreviewScroll.BorderThickness = new Thickness(0, 0, 0, 1);
            }
            else {
                PreviewScroll.Background = null;
                PreviewScroll.BorderBrush = null;
                PreviewScroll.BorderThickness = new Thickness(0);
            }

            // ── items ──
            PreviewGrid.ColumnDefinitions.Clear();
            PreviewGrid.RowDefinitions.Clear();
            for (int i = 0; i < cols; i++) PreviewGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(slotW) });
            for (int r = 0; r < rows; r++) PreviewGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(slotH) });

            for (int i = 0; i < items.Count; i++) {
                var fresh = (Grid)BuildPopupItem(items[i].Label, items[i].Icon, showLabels, horizontal, labelSize, _previewFg, m);
                Grid cell;
                if (i < _previewCells.Count) {
                    cell = _previewCells[i];
                    cell.Width = fresh.Width;
                    cell.Height = fresh.Height;
                    var body = fresh.Children[0];
                    fresh.Children.Clear();
                    cell.Children.Clear();
                    cell.Children.Add(body);
                }
                else {
                    cell = fresh;
                    _previewCells.Add(cell);
                    PreviewGrid.Children.Add(cell);
                    var target = cell;
                    target.Loaded += (_, _) => EnableMoveAnimation(target);
                }
                Grid.SetRow(cell, i / cols);
                Grid.SetColumn(cell, i % cols);
            }
            for (int i = _previewCells.Count - 1; i >= items.Count; i--) {
                PreviewGrid.Children.Remove(_previewCells[i]);
                _previewCells.RemoveAt(i);
            }

        }

        private static FrameworkElement MakePreviewIcon(string iconPath, Brush fg, IconMetrics m) {
            try {
                if (!string.IsNullOrEmpty(iconPath))
                    return new Image {
                        Width = m.Icon,
                        Height = m.Icon,
                        Stretch = Stretch.Uniform,
                        Source = new BitmapImage(new Uri(iconPath)) { DecodePixelWidth = m.Icon * 2 }
                    };
            }
            catch { }
            return new FontIcon { Glyph = "\uE7C3", FontSize = m.Icon - 4, Width = m.Icon, Height = m.Icon, Foreground = fg };
        }

        // Same visuals as the popup's item templates (plain / label below / label right).
        private static FrameworkElement BuildPopupItem(string label, string iconPath, bool showLabels, bool horizontal, int labelSize, Brush fg, IconMetrics m) {
            var icon = MakePreviewIcon(iconPath, fg, m);
            FrameworkElement body;
            int slotW, slotH;

            if (horizontal) {
                icon.Margin = new Thickness(8, 0, 8, 0);
                icon.VerticalAlignment = VerticalAlignment.Center;
                var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
                sp.Children.Add(icon);
                sp.Children.Add(new TextBlock {
                    Text = label,
                    FontSize = labelSize,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center,
                    Opacity = 0.9,
                    Foreground = fg,
                    Margin = new Thickness(5, 0, 0, 0),
                    MaxWidth = m.WidthH - m.Icon - 12 - 6
                });
                body = new Grid { Width = m.WidthH, Height = m.HeightH, Children = { sp } };
                slotW = m.WidthH + PV_BUTTON_MARGIN * 2;
                slotH = m.HeightH + PV_BUTTON_MARGIN * 2;
            }
            else if (showLabels) {
                icon.HorizontalAlignment = HorizontalAlignment.Center;
                icon.Margin = new Thickness(4, 6, 4, 2);
                var sp = new StackPanel { Width = m.ButtonLabel, Height = m.ButtonLabel, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
                sp.Children.Add(icon);
                sp.Children.Add(new TextBlock {
                    Text = label,
                    FontSize = labelSize,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    TextAlignment = TextAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    MaxWidth = m.ButtonLabel - 4,
                    Opacity = 0.9,
                    Foreground = fg
                });
                body = sp;
                slotW = slotH = m.ButtonLabel + PV_BUTTON_MARGIN * 2;
            }
            else {
                icon.HorizontalAlignment = HorizontalAlignment.Center;
                icon.VerticalAlignment = VerticalAlignment.Center;
                body = new Grid { Width = m.Button, Height = m.Button, Children = { icon } };
                slotW = slotH = m.Button + PV_BUTTON_MARGIN * 2;
            }

            body.HorizontalAlignment = HorizontalAlignment.Center;
            body.VerticalAlignment = VerticalAlignment.Center;
            return new Grid { Width = slotW, Height = slotH, Children = { body } };
        }
    }
}