#nullable enable
using AppGroup.Extensibility;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Win32;
using System.IO;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using System.Text.Json;

namespace NestedGroups;

// The content of the "Sub Group" tab in the Customize dialog (slot editor.tab.subgroup, the tab the manifest declares in "tabs"). The host builds this element each time the
// dialog opens, so it is filled here from scratch. Values are kept with ctx.SetValue and committed when the user presses Save Changes.
// A dropdown picks which group inside the edited group the settings below are for; each one keeps its own choice.
internal static class SubGroupsElement
{
    private static readonly string[] Modes = { "parent", "custom", "own" };
    private static readonly string[] Columns = { "1", "2", "3", "4", "5", "6", "7", "8" };
    private static readonly string[] IconSizes = { "Tiny", "Small", "Normal", "Large" };
    private static readonly string[] Layouts = { "Default", "Card" };
    private static readonly string[] HeaderPositions = { "Top", "Bottom" };
    private static readonly string[] LabelSizes = { "10", "11", "12", "13", "14", "16", "18", "20" };
    private static readonly string[] LabelPositions = { "Right", "Bottom" };
    private static readonly string[] SortModes = { "Manual", "Alphabetical" };

    // Same switch point as the host's Customize dialog (EditGroupPage.CustomizeWideMinWindow): window width in DIPs from which
    // the preview sits beside the settings instead of above them. Keep in sync with the host.
    private const double WideMinWindow = 1000;

    // Same look as the host's own cards in the Customize dialog.
    private const string CardXaml =
        "<Border xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Margin='0,0,0,2' Padding='10,10,15,10' " +
        "BorderThickness='1' CornerRadius='5' " +
        "Background='{ThemeResource CardBackgroundFillColorDefaultBrush}' " +
        "BorderBrush='{ThemeResource CardStrokeColorDefaultBrush}'/>";

    // Preview pane: the user's wallpaper with a mock of the popup over it, like the Group tab's preview.
    private const string PreviewXaml =
        "<Border xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' " +
        "MinHeight='240' MaxHeight='240' Margin='0,0,0,10' CornerRadius='8' BorderThickness='1' Background='#FF1E1E1E' " +
        "BorderBrush='{ThemeResource CardStrokeColorDefaultBrush}'>" +
        "<Grid><Image x:Name='Wallpaper' Stretch='UniformToFill'/>" +
        "<Button x:Name='ThemeButton' Canvas.ZIndex='1' HorizontalAlignment='Right' VerticalAlignment='Top' Margin='6' Padding='7' " +
        "CornerRadius='4' BorderThickness='0' Background='#66000000' Foreground='White'>" +
        "<FontIcon x:Name='ThemeIcon' Glyph='&#xE790;' FontSize='13'/></Button>" +
        "<Viewbox Stretch='Uniform' StretchDirection='DownOnly' Margin='20' HorizontalAlignment='Center' VerticalAlignment='Center'>" +
        "<Border x:Name='Popup' CornerRadius='8' BorderThickness='1'>" +
        "<Grid x:Name='PopupRoot'><Grid.RowDefinitions><RowDefinition Height='Auto'/><RowDefinition Height='*'/></Grid.RowDefinitions>" +
        "<Grid x:Name='Header' Visibility='Collapsed'><Grid.ColumnDefinitions><ColumnDefinition Width='*'/><ColumnDefinition Width='Auto'/><ColumnDefinition Width='Auto'/></Grid.ColumnDefinitions>" +
        "<TextBlock x:Name='HeaderText' VerticalAlignment='Center' FontSize='12' TextTrimming='CharacterEllipsis'/>" +
        "<Border x:Name='HeaderSearch' Grid.Column='1' VerticalAlignment='Center'><FontIcon Glyph='&#xE721;' FontSize='13'/></Border>" +
        "<Border x:Name='HeaderEdit' Grid.Column='2' VerticalAlignment='Center'><FontIcon x:Name='HeaderIcon' Glyph='&#xE70F;' FontSize='13'/></Border></Grid>" +
        "<Border x:Name='Body' Grid.Row='1'><Grid x:Name='Cells' HorizontalAlignment='Center' VerticalAlignment='Center'/></Border>" +
        "</Grid></Border></Viewbox></Grid></Border>";

    public static void Wire(ElementContext ctx)
    {
        if (ctx.Root is not StackPanel root) return;
        var note = root.FindName("Note") as TextBlock;

        int gid = ctx.GroupId ?? -1;
        string parent = SubGroupStore.NameOf(gid) ?? "this group";
        // The host hands over the editor's items as they are now, so a group added in this edit is listed before saving.
        // An older host does not: the saved groups are used then.
        IReadOnlyList<(string Name, string? Icon)> kids =
            ctx.GetValue("liveItems") is string live
                ? SubGroupStore.ChildrenOfPaths(live.Split('\n', StringSplitOptions.RemoveEmptyEntries), SubGroupStore.NameOf(gid))
                : gid >= 0 ? SubGroupStore.ChildrenOf(gid) : new List<(string Name, string? Icon)>();
        if (kids.Count == 0)
        {
            // Nothing in this group is a known group.
            if (note != null) note.Visibility = Visibility.Visible;
            return;
        }
        if (note != null) note.Visibility = Visibility.Collapsed;

        var looks = SubGroupStore.Parse(ctx.GetValue(SubGroupStore.Key) as string);   // includes edits not saved yet

        void Commit()
        {
            var keep = looks.Where(kv => kv.Key == SubGroupStore.AllKey || kids.Any(k => k.Name.Equals(kv.Key, StringComparison.OrdinalIgnoreCase)))
                            .ToDictionary(kv => kv.Key, kv => kv.Value);
            ctx.SetValue(SubGroupStore.Key, JsonSerializer.Serialize(keep, SubGroupStore.Json));
        }

        BuildPage(root, parent, kids, looks, Commit);
    }

    // ── controls ──

    private static Border Card(string text, FrameworkElement control)
    {
        var card = (Border)XamlReader.Load(CardXaml);
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(new TextBlock { Text = text, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
        Grid.SetColumn(control, 1);
        g.Children.Add(control);
        card.Child = g;
        return card;
    }

    // Same margin as the section titles of the Group tab.
    private static TextBlock Heading(string text) => new()
    {
        Text = text,
        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        Margin = new Thickness(5, 20, 5, 6)
    };

    private static ComboBox Combo(string[] items, string selected)
    {
        var cb = new ComboBox { MinWidth = 140, VerticalAlignment = VerticalAlignment.Center, ItemsSource = items };
        cb.SelectedItem = items.Contains(selected) ? selected : items[0];
        return cb;
    }

    private static ToggleSwitch Toggle(bool on) =>
        new() { OnContent = "", OffContent = "", MinWidth = 0, VerticalAlignment = VerticalAlignment.Center, IsOn = on };

    // One dropdown item: the group's icon and name.
    private static ComboBoxItem KidItem(string name, string? iconPath)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        if (!string.IsNullOrEmpty(iconPath) && File.Exists(iconPath))
            row.Children.Add(new Image { Width = 20, Height = 20, Source = new BitmapImage(new Uri(iconPath)) });
        row.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center });
        return new ComboBoxItem { Content = row, Tag = name };
    }

    // One preview item: same three visuals as the popup (plain / label below / label right). The icon loads in the background;
    // a placeholder shows until it is there (and stays for an item whose icon cannot be read).
    private static FrameworkElement PreviewCell(SubGroupStore.PreviewItem it, bool showLabels, bool horiz, int fs, IconMetrics m, Brush fg)
    {
        const int mg = 4;   // same as BUTTON_MARGIN
        var placeholder = new FontIcon
        {
            Glyph = "\uE7C3",
            FontSize = m.Icon - 4,
            Foreground = fg,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var image = new Image { Stretch = Stretch.Uniform };
        var icon = new Grid
        {
            Width = m.Icon,
            Height = m.Icon,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent)   // so the tooltip of a failed icon can show
        };
        icon.Children.Add(placeholder);
        icon.Children.Add(image);
        _ = LoadIconAsync(it, image, placeholder);

        FrameworkElement body; int w, h;
        if (horiz)
        {
            icon.Margin = new Thickness(8, 0, 8, 0);
            var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
            sp.Children.Add(icon);
            sp.Children.Add(new TextBlock
            {
                Text = it.Label,
                FontSize = fs,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Opacity = 0.9,
                Foreground = fg,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(5, 0, 0, 0),
                MaxWidth = m.WidthH - m.Icon - 12 - 6
            });
            body = new Grid { Width = m.WidthH, Height = m.HeightH, Children = { sp } };
            w = m.WidthH + mg * 2; h = m.HeightH + mg * 2;
        }
        else if (showLabels)
        {
            icon.Margin = new Thickness(4, 6, 4, 2);
            var sp = new StackPanel { Width = m.ButtonLabel, Height = m.ButtonLabel };
            sp.Children.Add(icon);
            sp.Children.Add(new TextBlock
            {
                Text = it.Label,
                FontSize = fs,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextAlignment = TextAlignment.Center,
                Foreground = fg,
                HorizontalAlignment = HorizontalAlignment.Center,
                MaxWidth = m.ButtonLabel - 4,
                Opacity = 0.9
            });
            body = sp; w = h = m.ButtonLabel + mg * 2;
        }
        else
        {
            body = new Grid { Width = m.Button, Height = m.Button, Children = { icon } };
            w = h = m.Button + mg * 2;
        }
        body.HorizontalAlignment = HorizontalAlignment.Center;
        body.VerticalAlignment = VerticalAlignment.Center;
        return new Grid { Width = w, Height = h, Children = { body } };
    }

    private static async Task LoadIconAsync(SubGroupStore.PreviewItem it, Image image, FontIcon placeholder)
    {
        var (bmp, error) = await PreviewAssets.GetIconAsync(it.FilePath, it.IconFile);   // a cached icon returns without waiting
        if (bmp == null)
        {
            // Keep the placeholder; hovering it says which item and why (helps when an icon cannot be read).
            if (placeholder.Parent is UIElement slot) ToolTipService.SetToolTip(slot, $"{it.FilePath}\n{error}");
            return;
        }
        image.Source = bmp;
        placeholder.Visibility = Visibility.Collapsed;
    }

    private static bool PersonalizeFlag(string name, bool whenMissing)
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        object? v = key?.GetValue(name);
        return v == null ? whenMissing : (int)v == 1;
    }

    private static void BuildPage(StackPanel root, string parent, IReadOnlyList<(string Name, string? Icon)> kids,
                                  Dictionary<string, SubDto> looks, Action commit)
    {
        var pick = new ComboBox { MinWidth = 200, VerticalAlignment = VerticalAlignment.Center };
        foreach (var (kidName, kidIcon) in kids) pick.Items.Add(KidItem(kidName, kidIcon));
        var mode = new ComboBox { MinWidth = 200, VerticalAlignment = VerticalAlignment.Center };
        var columns = Combo(Columns, "3");
        var icon = Combo(IconSizes, "Normal");
        var layout = Combo(Layouts, "Default");
        var sort = Combo(SortModes, "Manual");
        var header = Toggle(false);
        var headerPos = Combo(HeaderPositions, "Top");
        var labels = Toggle(false);
        var size = Combo(LabelSizes, "12");
        var pos = Combo(LabelPositions, "Bottom");
        var editButton = Toggle(true);
        var searchPos = Combo(HeaderPositions, "Bottom");
        var searchButton = Toggle(true);
        var tooltips = Toggle(true);
        var applyAll = Toggle(looks.ContainsKey(SubGroupStore.AllKey));   // one shared look for every group inside this group

        // Preview of the selected group's popup (shown in "custom" mode only).
        var pane = (Border)XamlReader.Load(PreviewXaml);
        var popup = (Border)pane.FindName("Popup");
        var wallpaper = (Image)pane.FindName("Wallpaper");
        var hdr = (Grid)pane.FindName("Header");
        var hdrText = (TextBlock)pane.FindName("HeaderText");
        var hdrIcon = (FontIcon)pane.FindName("HeaderIcon");
        var hdrEdit = (Border)pane.FindName("HeaderEdit");
        var hdrSearch = (Border)pane.FindName("HeaderSearch");
        var popupRoot = (Grid)pane.FindName("PopupRoot");
        var bodyBox = (Border)pane.FindName("Body");
        var cells = (Grid)pane.FindName("Cells");
        var themeButton = (Button)pane.FindName("ThemeButton");
        var themeIcon = (FontIcon)pane.FindName("ThemeIcon");
        // (the pane is added to "body" below, together with the settings list)

        // Top: which group inside this group, and where it gets its settings.
        // No Spacing and no right gutter: the cards carry their own 2px bottom margin, like the Group tab.
        var list = new StackPanel { Spacing = 0 };
        list.Children.Add(Card("Sub Group", pick));
        list.Children.Add(Card("Settings", mode));
        list.Children.Add(Card("Apply to all groups", applyAll));

        // The settings below are used only for "Use settings for <group> inside <parent>".
        var custom = new StackPanel();
        custom.Children.Add(Heading("Grid"));
        custom.Children.Add(Card("Columns", columns));
        custom.Children.Add(Card("Icon Size", icon));
        var layoutCard = Card("Layout", layout);   // the Card layout needs the header, as in the Group tab
        custom.Children.Add(layoutCard);
        custom.Children.Add(Card("Sort Order", sort));
        custom.Children.Add(Heading("Header"));
        custom.Children.Add(Card("Title", header));
        var headerPosCard = Card("Position", headerPos);
        custom.Children.Add(headerPosCard);
        var editCard = Card("Edit button", editButton);
        custom.Children.Add(editCard);
        custom.Children.Add(Heading("Search"));
        custom.Children.Add(Card("Position", searchPos));
        var searchCard = Card("Show search button", searchButton);
        custom.Children.Add(searchCard);
        custom.Children.Add(Heading("Label"));
        custom.Children.Add(Card("Show", labels));
        var sizeCard = Card("Size", size);
        var posCard = Card("Position", pos);
        custom.Children.Add(sizeCard);
        custom.Children.Add(posCard);
        custom.Children.Add(Card("Tooltips", tooltips));
        list.Children.Add(custom);
        var scroll = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

        // Narrow window: preview above, settings below (only the settings scroll). Wide window: preview on the left, settings on
        // the right, like the host's Group tab. Place() switches between the two.
        var body = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch };
        body.RowDefinitions.Add(new RowDefinition());
        body.RowDefinitions.Add(new RowDefinition());
        body.Children.Add(pane);
        body.Children.Add(scroll);
        root.Children.Add(body);

        bool wide = false;
        void Place()
        {
            bool showPane = pane.Visibility == Visibility.Visible;
            body.ColumnDefinitions.Clear();
            pane.MaxHeight = 240;   // FitHeight lets it grow in the wide layout
            if (wide)
            {
                body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                body.RowDefinitions[0].Height = new GridLength(1, GridUnitType.Star);
                body.RowDefinitions[1].Height = GridLength.Auto;
                Grid.SetRow(pane, 0); Grid.SetColumn(pane, 0); Grid.SetColumnSpan(pane, 1);
                pane.Margin = new Thickness(0, 0, 10, 0);
                // No preview (mode is not "custom"): the settings take the full width instead of leaving the left half empty.
                Grid.SetRow(scroll, 0); Grid.SetColumn(scroll, showPane ? 1 : 0); Grid.SetColumnSpan(scroll, showPane ? 1 : 2);
            }
            else
            {
                body.RowDefinitions[0].Height = GridLength.Auto;
                body.RowDefinitions[1].Height = new GridLength(1, GridUnitType.Star);
                Grid.SetRow(pane, 0); Grid.SetColumn(pane, 0); Grid.SetColumnSpan(pane, 1);
                pane.Margin = new Thickness(0, 0, 0, 10);
                Grid.SetRow(scroll, 1); Grid.SetColumn(scroll, 0); Grid.SetColumnSpan(scroll, 1);
            }
        }
        Place();

        // The host scrolls this whole tab and caps its height (ScrollViewer.MaxHeight). Cap the settings list at what is left
        // under the preview instead, so the preview stays in view and the list scrolls by itself.
        // Without a host scroll area found, the list is not capped and the tab scrolls as a whole, as before.
        ScrollViewer? hostScroll = null;
        void FitHeight()
        {
            if (hostScroll == null) return;
            double room = hostScroll.MaxHeight;
            if (double.IsNaN(room) || double.IsInfinity(room)) return;
            // Stacked: the preview takes vertical room. Side by side: it takes none and may grow as tall as the settings.
            double previewHeight = !wide && pane.Visibility == Visibility.Visible ? 250 : 0;   // 240 + its bottom margin
            scroll.MaxHeight = Math.Max(room - previewHeight - 4, 80);
            if (wide) pane.MaxHeight = Math.Max(room - 4, 240);
        }

        // Follow the window width while the dialog is open (the host widens the dialog at the same point).
        XamlRoot? xamlRoot = null;
        void SetWide(bool w)
        {
            if (w == wide) return;
            wide = w;
            Place();
            FitHeight();
        }
        void OnXamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => SetWide(sender.Size.Width >= WideMinWindow);
        root.Loaded += (_, _) =>
        {
            if (xamlRoot != null) xamlRoot.Changed -= OnXamlRootChanged;
            xamlRoot = root.XamlRoot;
            if (xamlRoot == null) return;
            xamlRoot.Changed += OnXamlRootChanged;
            SetWide(xamlRoot.Size.Width >= WideMinWindow);
        };
        root.Unloaded += (_, _) =>
        {
            if (xamlRoot != null) xamlRoot.Changed -= OnXamlRootChanged;
            xamlRoot = null;
        };
        root.Loaded += (_, _) =>
        {
            if (hostScroll != null) return;
            DependencyObject? d = VisualTreeHelper.GetParent(root);
            while (d != null && d is not ScrollViewer) d = VisualTreeHelper.GetParent(d);
            hostScroll = d as ScrollViewer;
            if (hostScroll == null) return;
            hostScroll.Margin = new Thickness(-5, 0, -5, 0);   // same as CustomizeBody in the Group tab
            root.Margin = new Thickness(0);                    // drop the host's 12px right gutter
            hostScroll.RegisterPropertyChangedCallback(FrameworkElement.MaxHeightProperty, (_, _) => FitHeight());
            FitHeight();
        };

        void Refresh()
        {
            pane.Visibility = mode.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
            custom.Visibility = mode.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
            Place();
            layoutCard.Opacity = headerPosCard.Opacity = header.IsOn ? 1.0 : 0.5;
            layout.IsEnabled = headerPos.IsEnabled = header.IsOn;
            editCard.Opacity = searchCard.Opacity = header.IsOn ? 1.0 : 0.5;   // both buttons sit in the header
            editButton.IsEnabled = searchButton.IsEnabled = header.IsOn;
            sizeCard.Opacity = posCard.Opacity = labels.IsOn ? 1.0 : 0.5;
            size.IsEnabled = pos.IsEnabled = labels.IsOn;
            FitHeight();
        }

        // ── wallpaper, theme and animations: same as the Group tab's preview (EditGroupPage.Preview*) ──

        // Checked on a timer while the dialog is open, so a changed wallpaper is picked up.
        async Task ApplyWallpaperAsync()
        {
            var bmp = await PreviewAssets.GetWallpaperAsync();
            if (bmp == null)   // solid color wallpaper: a gradient instead
            {
                if (wallpaper.Source == null && pane.Background is LinearGradientBrush) return;   // already showing it
                wallpaper.Source = null;
                pane.Background = new LinearGradientBrush
                {
                    StartPoint = new Windows.Foundation.Point(0, 0),
                    EndPoint = new Windows.Foundation.Point(1, 1),
                    GradientStops =
                    {
                        new GradientStop { Color = Windows.UI.Color.FromArgb(0xFF, 0x2B, 0x58, 0x76), Offset = 0 },
                        new GradientStop { Color = Windows.UI.Color.FromArgb(0xFF, 0x4E, 0x43, 0x76), Offset = 1 }
                    }
                };
                return;
            }
            if (ReferenceEquals(wallpaper.Source, bmp)) return;   // same picture
            pane.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x1E, 0x1E, 0x1E));
            wallpaper.Source = bmp;
        }
        _ = ApplyWallpaperAsync();

        Brush fg = new SolidColorBrush(Microsoft.UI.Colors.White);

        // Popup theme + base acrylic (the accent-colored popup of the host's settings is not known to the extension).
        ElementTheme? themeOverride = null;   // null = follow the popup theme; the button in the corner cycles Auto, Light, Dark
        void ApplyTheme(out bool isDark)
        {
            bool light = themeOverride != null ? themeOverride == ElementTheme.Light : SubGroupStore.Theme switch
            {
                ElementTheme.Light => true,
                ElementTheme.Dark => false,
                _ => PersonalizeFlag("SystemUsesLightTheme", false)
            };
            isDark = !light;
            popup.RequestedTheme = light ? ElementTheme.Light : ElementTheme.Dark;
            // TextFillColorPrimary: Dark=#FFFFFFFF, Light=#E4000000
            fg = new SolidColorBrush(isDark ? Windows.UI.Color.FromArgb(0xFF, 255, 255, 255) : Windows.UI.Color.FromArgb(0xE4, 0, 0, 0));
            hdrText.Foreground = fg;
            hdrIcon.Foreground = fg;
            ((FontIcon)hdrSearch.Child).Foreground = fg;
            var tint = light ? Windows.UI.Color.FromArgb(0xFF, 0xF3, 0xF3, 0xF3) : Windows.UI.Color.FromArgb(0xFF, 0x2C, 0x2C, 0x2C);
            popup.Background = new AcrylicBrush { TintColor = tint, TintOpacity = 0.6, FallbackColor = Windows.UI.Color.FromArgb(0xD8, tint.R, tint.G, tint.B) };
            popup.BorderBrush = new SolidColorBrush(light ? Windows.UI.Color.FromArgb(0x26, 0, 0, 0) : Windows.UI.Color.FromArgb(0x33, 255, 255, 255));
        }

        // The popup grows and shrinks to its new size (200 ms ease-out) instead of jumping.
        Storyboard? sizeAnim = null;
        bool sized = false;   // the first size is set directly, not animated from 0
        void AnimateSize(double w, double h)
        {
            sizeAnim?.Stop();
            if (!sized || popup.ActualWidth < 1)   // first show, or the pane was hidden and never laid out
            {
                popup.Width = w; popup.Height = h; sized = true;
                return;
            }
            double fromW = popup.ActualWidth, fromH = popup.ActualHeight;   // from what is on screen, so an interrupted animation does not jump
            if (Math.Abs(fromW - w) < 0.5 && Math.Abs(fromH - h) < 0.5) return;

            var sb = new Storyboard();
            foreach (var (prop, from, to) in new[] { ("Width", fromW, w), ("Height", fromH, h) })
            {
                var a = new DoubleAnimation
                {
                    From = from,
                    To = to,
                    Duration = TimeSpan.FromMilliseconds(200),
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                    EnableDependentAnimation = true   // Width/Height animations need this
                };
                Storyboard.SetTarget(a, popup);
                Storyboard.SetTargetProperty(a, prop);
                sb.Children.Add(a);
            }
            sb.Completed += (_, _) => { popup.Width = w; popup.Height = h; sb.Stop(); };   // commit, then release the animation hold
            sizeAnim = sb;
            sb.Begin();
        }

        // Items slide to their new place (200 ms) when the columns, icon size or labels change.
        var previewCells = new List<Grid>();
        ImplicitAnimationCollection? moveAnims = null;
        void EnableMoveAnimation(UIElement el)
        {
            var visual = ElementCompositionPreview.GetElementVisual(el);
            if (moveAnims == null)
            {
                var c = visual.Compositor;
                var slide = c.CreateVector3KeyFrameAnimation();
                slide.Target = "Offset";
                slide.Duration = TimeSpan.FromMilliseconds(200);
                slide.InsertExpressionKeyFrame(1f, "this.FinalValue", c.CreateCubicBezierEasingFunction(new Vector2(0.2f, 0f), new Vector2(0f, 1f)));
                moveAnims = c.CreateImplicitAnimationCollection();
                moveAnims["Offset"] = slide;
            }
            visual.ImplicitAnimations = moveAnims;
        }

        // Same size and layout math as the Group tab's preview (EditGroupPage.UpdateCustomizePreview), with the group's real items.
        void Preview(SubDto s, string name)
        {
            bool showHeader = s.ShowHeader;
            bool card = showHeader && s.Layout == "Card";
            bool top = s.HeaderPosition != "Bottom";
            bool horiz = s.ShowLabels && s.LabelPosition == "Right";
            var m = IconMetrics.For(s.IconSize);
            ApplyTheme(out bool isDark);

            var items = SubGroupStore.PreviewItemsOf(name).ToList();
            if (s.SortMode == "Alphabetical")
                items = items.OrderBy(i => i.Label, StringComparer.OrdinalIgnoreCase).ToList();   // the popup sorts by the shown label
            int cols = Math.Clamp(s.Columns, 1, Math.Max(1, items.Count));
            int rows = (int)Math.Ceiling((double)items.Count / cols);

            int bw = horiz ? m.WidthH : s.ShowLabels ? m.ButtonLabel : m.Button;
            int bh = horiz ? m.HeightH : s.ShowLabels ? m.ButtonLabel : m.Button;
            int slotW = bw + 8, slotH = bh + 8;
            int dynW = cols * slotW;
            if (showHeader && cols < 2 && !horiz) dynW = 2 * slotW;
            if (horiz) dynW = Math.Max(dynW, m.WidthH + 8);
            double scale = pane.XamlRoot?.RasterizationScale ?? 1.0;
            double px = 1.0 / scale;
            double width = dynW + 30 * px;
            double height = rows * slotH + (showHeader ? 40 * px : 0) + 20 * px + (card ? 15 * px : 0);
            height = Math.Min(height, Microsoft.UI.Windowing.DisplayArea.Primary.WorkArea.Height / scale - 30 * px);   // the popup caps at the work area
            AnimateSize(width, height);

            hdr.Visibility = showHeader ? Visibility.Visible : Visibility.Collapsed;
            hdrText.Text = name;
            hdrEdit.Padding = hdrSearch.Padding = new Thickness(card ? 10 : 7);
            hdrEdit.Opacity = s.ShowEditButton ? 1 : 0;   // hidden keeps its space, as in the popup
            hdrSearch.Opacity = s.ShowSearchButton ? 1 : 0;
            hdr.Margin = top ? (card ? new Thickness(15, 5, 5, 5) : new Thickness(10, 5, 5, -5))
                             : (card ? new Thickness(15, 1, 5, 5) : new Thickness(10, -5, 5, 5));
            Grid.SetRow(bodyBox, top ? 1 : 0);
            Grid.SetRow(hdr, top ? 0 : 1);
            popupRoot.RowDefinitions[0].Height = top ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
            popupRoot.RowDefinitions[1].Height = top ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
            bodyBox.Margin = !showHeader ? new Thickness(0, 5, 0, 5) : top ? new Thickness(0) : new Thickness(0, 0, 0, 5);

            if (card)
            {
                bodyBox.Background = new SolidColorBrush(isDark ? Windows.UI.Color.FromArgb(13, 255, 255, 255) : Windows.UI.Color.FromArgb(179, 255, 255, 255));
                bodyBox.BorderBrush = new SolidColorBrush(isDark ? Windows.UI.Color.FromArgb(25, 0, 0, 0) : Windows.UI.Color.FromArgb(15, 0, 0, 0));
                bodyBox.BorderThickness = new Thickness(0, 0, 0, 1);
            }
            else { bodyBox.Background = null; bodyBox.BorderBrush = null; bodyBox.BorderThickness = new Thickness(0); }

            cells.ColumnDefinitions.Clear();
            cells.RowDefinitions.Clear();
            for (int i = 0; i < cols; i++) cells.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(slotW) });
            for (int r = 0; r < rows; r++) cells.RowDefinitions.Add(new RowDefinition { Height = new GridLength(slotH) });

            // Cells are reused (only their content is replaced) so their move animation can slide them.
            for (int i = 0; i < items.Count; i++)
            {
                var fresh = (Grid)PreviewCell(items[i], s.ShowLabels, horiz, s.LabelSize, m, fg);
                Grid cell;
                if (i < previewCells.Count)
                {
                    cell = previewCells[i];
                    cell.Width = fresh.Width;
                    cell.Height = fresh.Height;
                    var body = fresh.Children[0];
                    fresh.Children.Clear();
                    cell.Children.Clear();
                    cell.Children.Add(body);
                }
                else
                {
                    cell = fresh;
                    previewCells.Add(cell);
                    cells.Children.Add(cell);
                    var target = cell;
                    target.Loaded += (_, _) => EnableMoveAnimation(target);
                }
                Grid.SetRow(cell, i / cols);
                Grid.SetColumn(cell, i % cols);
            }
            for (int i = previewCells.Count - 1; i >= items.Count; i--)
            {
                cells.Children.Remove(previewCells[i]);
                previewCells.RemoveAt(i);
            }
        }

        string current = kids[0].Name;
        bool ready = false;   // true only while the user is editing; filling the controls raises events that must be ignored

        // The look entry in force for a group: the shared one while "Apply to all groups" is on, else the group's own.
        SubDto Active(string name) => SubGroupStore.Effective(looks, name) ?? new SubDto();

        void SetModeItems(string name)
        {
            bool all = looks.ContainsKey(SubGroupStore.AllKey);
            mode.ItemsSource = new[]
            {
                $"Use {parent} settings",
                all ? $"Use settings for all groups inside {parent}" : $"Use settings for {name} inside {parent}",
                all ? "Use each group's own settings" : $"Use {name}'s own settings"
            };
            mode.SelectedIndex = Math.Max(0, Array.IndexOf(Modes, Active(name).Mode));
        }

        // Columns: 1..item count of this group (at most the length of the list). With "Apply to all groups" on the look is shared,
        // so the list goes up to the biggest group; a smaller group draws fewer columns on its own.
        void SetColumns(string name, int value)
        {
            int max = looks.ContainsKey(SubGroupStore.AllKey) ? kids.Max(k => SubGroupStore.ItemCountOf(k.Name)) : SubGroupStore.ItemCountOf(name);
            max = Math.Clamp(max, 1, Columns.Length);
            var cols = Columns.Take(max).ToArray();
            columns.ItemsSource = cols;
            columns.SelectedItem = cols[Math.Clamp(value, 1, max) - 1];
        }

        // Shows the saved choice of one group in the controls.
        void Load(string name)
        {
            ready = false;
            current = name;
            var s = Active(name);
            applyAll.IsOn = looks.ContainsKey(SubGroupStore.AllKey);
            SetModeItems(name);
            SetColumns(name, s.Columns);

            icon.SelectedItem = IconSizes.Contains(s.IconSize) ? s.IconSize : "Normal";
            layout.SelectedItem = Layouts.Contains(s.Layout) ? s.Layout : "Default";
            sort.SelectedItem = SortModes.Contains(s.SortMode) ? s.SortMode : "Manual";
            header.IsOn = s.ShowHeader;
            headerPos.SelectedItem = HeaderPositions.Contains(s.HeaderPosition) ? s.HeaderPosition : "Top";
            labels.IsOn = s.ShowLabels;
            editButton.IsOn = s.ShowEditButton;
            searchButton.IsOn = s.ShowSearchButton;
            tooltips.IsOn = s.ShowTooltips;
            searchPos.SelectedItem = s.SearchPosition is "Top" or "Bottom" ? s.SearchPosition : headerPos.SelectedItem;
            size.SelectedItem = LabelSizes.Contains(s.LabelSize.ToString()) ? s.LabelSize.ToString() : "12";
            pos.SelectedItem = LabelPositions.Contains(s.LabelPosition) ? s.LabelPosition : "Bottom";
            Refresh();
            Preview(s, name);
            ready = true;
        }

        void Changed()
        {
            if (!ready) return;
            string key = looks.ContainsKey(SubGroupStore.AllKey) ? SubGroupStore.AllKey : current;   // shared look while "Apply to all groups" is on
            var s = looks.TryGetValue(key, out var existing) ? existing : new SubDto();
            s.Mode = Modes[Math.Clamp(mode.SelectedIndex, 0, Modes.Length - 1)];
            s.Columns = int.TryParse(columns.SelectedItem as string, out int c) ? c : 3;
            s.IconSize = icon.SelectedItem as string ?? "Normal";
            s.ShowHeader = header.IsOn;
            s.HeaderPosition = headerPos.SelectedItem as string ?? "Top";
            s.Layout = header.IsOn ? layout.SelectedItem as string ?? "Default" : "Default";
            s.SortMode = sort.SelectedItem as string ?? "Manual";
            s.ShowLabels = labels.IsOn;
            s.ShowEditButton = editButton.IsOn;
            s.ShowSearchButton = searchButton.IsOn;
            s.ShowTooltips = tooltips.IsOn;
            s.SearchPosition = searchPos.SelectedItem as string;
            s.LabelSize = int.TryParse(size.SelectedItem as string, out int v) ? v : 12;
            s.LabelPosition = pos.SelectedItem as string ?? "Bottom";
            Refresh();
            looks[key] = s;
            Preview(s, current);
            commit();
        }

        foreach (var cb in new[] { mode, columns, icon, layout, sort, headerPos, searchPos, size, pos }) cb.SelectionChanged += (_, _) => Changed();
        header.Toggled += (_, _) => Changed();
        foreach (var t in new[] { editButton, searchButton, tooltips }) t.Toggled += (_, _) => Changed();
        labels.Toggled += (_, _) => Changed();
        applyAll.Toggled += (_, _) =>
        {
            if (!ready) return;
            if (applyAll.IsOn)
                looks[SubGroupStore.AllKey] = Active(current).Clone();      // the group being edited becomes the shared look
            else
                looks.Remove(SubGroupStore.AllKey);   // each group's own saved look was never touched: it is back in force as it was
            Load(current);   // shows the look now in force (the shared one, or the group's own again) in the controls and the preview
            commit();
        };
        pick.SelectionChanged += (_, _) => { if (pick.SelectedItem is ComboBoxItem { Tag: string n }) Load(n); };
        themeButton.Click += (_, _) =>
        {
            themeOverride = themeOverride switch { null => ElementTheme.Light, ElementTheme.Light => ElementTheme.Dark, _ => (ElementTheme?)null };
            themeIcon.Glyph = themeOverride switch { ElementTheme.Light => "\uE706", ElementTheme.Dark => "\uE708", _ => "\uE790" };
            ToolTipService.SetToolTip(themeButton, $"Preview theme: {(themeOverride?.ToString() ?? "Auto")}");
            Preview(Active(current), current);
        };
        ToolTipService.SetToolTip(themeButton, "Preview theme: Auto");
        var wallpaperTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        wallpaperTimer.Tick += async (_, _) => { try { await ApplyWallpaperAsync(); } catch { } };
        root.Loaded += (_, _) => wallpaperTimer.Start();
        root.Unloaded += (_, _) => wallpaperTimer.Stop();
        // The first Preview ran before the pane was in the tree (no DPI scale yet): draw it again once it is.
        pane.Loaded += (_, _) => Preview(Active(current), current);
        pick.SelectedIndex = 0;   // loads the first group
        if (!ready) Load(current);   // a single group: nothing was raised
    }
}