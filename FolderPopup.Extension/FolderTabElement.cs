#nullable enable
using AppGroup.Extensibility;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;

namespace FolderPopup;

// The content of the "Folder" tab in the Customize dialog (slot editor.tab.folder, the tab the manifest declares in "tabs"). The host builds this element each time the
// dialog opens, so it is filled here from scratch. Values are kept with ctx.SetValue and committed when the user presses Save Changes.
// A dropdown picks which folder inside the edited group the settings below are for; each one keeps its own choice.
// Same page as the Sub Group tab of Nested Groups: a preview of the popup (with 6 items of the folder) and the settings below it.
internal static class FolderTabElement
{
    private static readonly string[] Modes = { "main", "custom" };
    private static readonly string[] Columns = { "1", "2" };
    private static readonly string[] IconSizes = { "Tiny", "Small", "Normal", "Large" };
    private static readonly string[] Layouts = { "Default", "Card" };
    private static readonly string[] HeaderPositions = { "Top", "Bottom" };
    private static readonly string[] LabelSizes = { "10", "11", "12", "13", "14", "16", "18", "20" };
    private static readonly string[] LabelPositions = { "Right", "Bottom" };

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
        "<Grid x:Name='Header' Visibility='Collapsed'>" +
        "<Grid.ColumnDefinitions><ColumnDefinition Width='*'/><ColumnDefinition Width='Auto'/><ColumnDefinition Width='Auto'/></Grid.ColumnDefinitions>" +
        "<TextBlock x:Name='HeaderText' VerticalAlignment='Center' TextTrimming='CharacterEllipsis'/>" +
        "<FontIcon x:Name='HeaderSearch' Grid.Column='1' Glyph='&#xE721;' FontSize='13' Margin='7,0' VerticalAlignment='Center'/>" +
        "<FontIcon x:Name='HeaderEdit' Grid.Column='2' Glyph='&#xE70F;' FontSize='13' Margin='7,0' VerticalAlignment='Center'/></Grid>" +
        "<Border x:Name='Body' Grid.Row='1'><Grid x:Name='Cells' HorizontalAlignment='Center' VerticalAlignment='Center'/></Border>" +
        "</Grid></Border></Viewbox></Grid></Border>";

    private const double PadH = 6, PadV = 4;   // MainGrid padding of the popup window

    public static void Wire(ElementContext ctx)
    {
        if (ctx.Root is not StackPanel root) return;
        var note = root.FindName("Note") as TextBlock;

        // The host hands over the editor's items as they are now, so a folder added in this edit is listed before saving.
        // An older host does not: the saved group is used then.
        var folders = new List<string>(FolderGroups.FoldersOf(ctx.GroupId, ctx.GetValue("liveItems") as string));   // kept up to date by the tab while it is open
        if (folders.Count == 0)
        {
            // Nothing in this group is a folder.
            if (note != null) note.Visibility = Visibility.Visible;
            return;
        }
        if (note != null) note.Visibility = Visibility.Collapsed;

        var looks = FolderGroups.Parse(ctx.GetValue(FolderGroups.Key) as string);   // includes edits not saved yet

        void Commit()
        {
            var keep = looks.Where(kv => kv.Key == FolderGroups.AllKey || folders.Any(f => f.Equals(kv.Key, StringComparison.OrdinalIgnoreCase)))
                            .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
            ctx.SetValue(FolderGroups.Key, FolderGroups.Serialize(keep));
        }

        BuildPage(ctx, root, folders, looks, Commit);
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

    // A card whose title has a small badge right after it. The badge is returned so it can be shown or hidden later.
    private static Border BadgeCard(string text, string badge, FrameworkElement control, out Border badgeBox)
    {
        var card = (Border)XamlReader.Load(CardXaml);
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        title.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        badgeBox = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 1, 6, 2),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x33, 0x80, 0x80, 0x80)),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = badge, FontSize = 11, Opacity = 0.85 }
        };
        title.Children.Add(badgeBox);
        g.Children.Add(title);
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
    private static bool IsPlace(string path) => path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase);

    private static string FolderName(string path)
    {
        string name = IsPlace(path) ? Path.GetFileNameWithoutExtension(path) : Path.GetFileName(path);
        return string.IsNullOrEmpty(name) ? path : name;   // a drive root has no name
    }

    private static ComboBoxItem FolderItem(string path)
    {
        string name = FolderName(path);
        bool place = IsPlace(path);

        var placeholder = new FontIcon { Glyph = "\uE8B7", FontSize = 16, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var image = new Image { Stretch = Stretch.Uniform };
        var slot = new Grid { Width = 20, Height = 20, VerticalAlignment = VerticalAlignment.Center };
        slot.Children.Add(placeholder);
        slot.Children.Add(image);
        _ = LoadIconAsync(new PreviewAssets.PreviewEntry(name, path, true, DateTime.MinValue), image, placeholder);

        var badge = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 1, 6, 2),
            Margin = new Thickness(16, 0, 0, 0),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x33, 0x80, 0x80, 0x80)),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = place ? "Place" : "Folder", FontSize = 11, Opacity = 0.85 }
        };

        var row = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(slot);
        var label = new TextBlock { Text = name, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        Grid.SetColumn(label, 1);
        row.Children.Add(label);
        Grid.SetColumn(badge, 2);
        row.Children.Add(badge);

        var item = new ComboBoxItem { Content = row, Tag = path, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        ToolTipService.SetToolTip(item, place ? name : path);   // a place has no real path to show
        return item;
    }

    // One preview item, drawn like the popup draws it (FolderEntry): no labels / label right (with a chevron on a folder) / label below.
    // The icon loads in the background; a placeholder shows until it is there (and stays for an item whose icon cannot be read).
    private static Grid PreviewCell(PreviewAssets.PreviewEntry it, Look look, Brush fg)
    {
        var (cw, ch, cm) = look.Cell();
        bool right = look.ShowLabels && look.LabelPosition == LabelPos.Right;

        var placeholder = new FontIcon
        {
            Glyph = it.IsFolder ? "\uE8B7" : "\uE8A5",
            FontSize = Math.Max(8, look.IconSize * 0.6),
            Foreground = fg,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var image = new Image { Stretch = Stretch.Uniform };
        var icon = new Grid { Width = look.IconSize, Height = look.IconSize, VerticalAlignment = VerticalAlignment.Center };
        icon.Children.Add(placeholder);
        icon.Children.Add(image);
        _ = LoadIconAsync(it, image, placeholder);

        FrameworkElement body;
        if (!look.ShowLabels)
        {
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            body = new Grid { Children = { icon } };
            ToolTipService.SetToolTip(body, it.Name);   // without labels the name is only a tooltip
        }
        else if (right)
        {
            icon.HorizontalAlignment = HorizontalAlignment.Left;
            var g = new Grid { Padding = new Thickness(10, 0, 8, 0) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.Children.Add(icon);
            var label = new TextBlock
            {
                Text = it.Name,
                FontSize = look.LabelSize,
                Foreground = fg,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 2)
            };
            Grid.SetColumn(label, 1);
            g.Children.Add(label);
            if (it.IsFolder)
            {
                var chevron = new FontIcon
                {
                    Glyph = "\uE76C",
                    FontSize = Math.Max(8, look.LabelSize - 3),
                    Foreground = fg,
                    Opacity = 0.7,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(chevron, 2);
                g.Children.Add(chevron);
            }
            body = g;
        }
        else
        {
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            var sp = new StackPanel { Padding = new Thickness(4, 6, 4, 6), VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(icon);
            sp.Children.Add(new TextBlock
            {
                Text = it.Name,
                FontSize = look.LabelSize,
                Foreground = fg,
                TextWrapping = TextWrapping.Wrap,
                MaxLines = 2,
                TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 4, 0, 0)
            });
            body = sp;
        }

        // The slot on the grid is W + 2M by H + 2M; the item sits inside it.
        var cell = new Grid { Width = cw + 2 * cm, Height = ch + 2 * cm };
        body.Width = cw;
        body.Height = ch;
        body.Margin = new Thickness(cm);
        body.HorizontalAlignment = HorizontalAlignment.Center;
        body.VerticalAlignment = VerticalAlignment.Center;
        cell.Children.Add(body);
        return cell;
    }

    private static async Task LoadIconAsync(PreviewAssets.PreviewEntry it, Image image, FontIcon placeholder)
    {
        var bmp = await PreviewAssets.GetIconAsync(it.Path, it.IsFolder);   // an item with no path ("(Empty)") keeps its placeholder
        if (bmp == null) return;
        image.Source = bmp;
        placeholder.Visibility = Visibility.Collapsed;
    }

    private static bool PersonalizeFlag(string name, bool whenMissing)
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        object? v = key?.GetValue(name);
        return v == null ? whenMissing : (int)v == 1;
    }

    private static void BuildPage(ElementContext ctx, StackPanel root, List<string> folders,
                                  Dictionary<string, FolderLookDto> looks, Action commit)
    {
        // Open directly only applies to a group with a single item: with more, the switch is disabled (its saved value is kept)
        // and a badge next to the title says why.
        bool single = FolderGroups.ItemCountOf(ctx.GroupId, ctx.GetValue("liveItems") as string) <= 1;
        var openDirectly = Toggle(ctx.GetValue("openDirectly") is bool od ? od : true);
        openDirectly.IsEnabled = single;
        openDirectly.Toggled += (_, _) => ctx.SetValue("openDirectly", openDirectly.IsOn);

        var pick = new ComboBox { MinWidth = 200, VerticalAlignment = VerticalAlignment.Center, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        foreach (var f in folders) pick.Items.Add(FolderItem(f));
        var mode = new ComboBox { MinWidth = 200, VerticalAlignment = VerticalAlignment.Center };
        var columns = Combo(Columns, "1");
        var icon = Combo(IconSizes, "Small");
        var layout = Combo(Layouts, "Default");
        var sort = Combo(FolderSort.Modes, FolderSort.Default);
        var header = Toggle(false);
        var headerPos = Combo(HeaderPositions, "Top");
        var labels = Toggle(true);
        var size = Combo(LabelSizes, "12");
        var pos = Combo(LabelPositions, "Right");
        var editButton = Toggle(true);
        var searchPos = Combo(HeaderPositions, "Bottom");
        var searchButton = Toggle(true);
        var tooltips = Toggle(true);
        var applyAll = Toggle(looks.ContainsKey(FolderGroups.AllKey));   // one shared look for every folder in the group

        // Preview of the selected folder's popup (shown in "custom" mode only).
        var pane = (Border)XamlReader.Load(PreviewXaml);
        var popup = (Border)pane.FindName("Popup");
        var wallpaper = (Image)pane.FindName("Wallpaper");
        var hdr = (Grid)pane.FindName("Header");
        var hdrText = (TextBlock)pane.FindName("HeaderText");
        var hdrSearch = (FontIcon)pane.FindName("HeaderSearch");
        var hdrEdit = (FontIcon)pane.FindName("HeaderEdit");
        var popupRoot = (Grid)pane.FindName("PopupRoot");
        var bodyBox = (Border)pane.FindName("Body");
        var cells = (Grid)pane.FindName("Cells");
        var themeButton = (Button)pane.FindName("ThemeButton");
        var themeIcon = (FontIcon)pane.FindName("ThemeIcon");
        // (the pane is added to "body" below, together with the settings list)

        // Top: open directly, which folder inside this group, and where it gets its look.
        // No Spacing and no right gutter: the cards carry their own 2px bottom margin, like the Group tab.
        var list = new StackPanel { Spacing = 0 };
        var openCard = BadgeCard("Open directly", "More than 1 item", openDirectly, out var openBadge);
        void ShowOpenState(bool onlyOne)
        {
            openDirectly.IsEnabled = onlyOne;
            openBadge.Visibility = onlyOne ? Visibility.Collapsed : Visibility.Visible;
            openCard.Opacity = onlyOne ? 1.0 : 0.6;
        }
        ShowOpenState(single);
        list.Children.Add(openCard);
        list.Children.Add(Card("Folder", pick));
        list.Children.Add(Card("Settings", mode));
        list.Children.Add(Card("Apply to all folders", applyAll));

        // The settings below are used only for "Use settings for <folder>".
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
                // No preview (mode is "main"): the settings take the full width instead of leaving the left half empty.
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

        // Looked up each time the dialog opens, so a changed wallpaper is picked up.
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

        // Popup theme + base acrylic.
        ElementTheme? themeOverride = null;   // null = follow the popup theme; the button in the corner cycles Auto, Light, Dark
        void ApplyTheme(out bool isDark)
        {
            bool light = themeOverride != null ? themeOverride == ElementTheme.Light : FolderSettings.Theme switch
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
            hdrSearch.Foreground = hdrEdit.Foreground = fg;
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

        // Items slide to their new place (200 ms) when the columns, icon size, labels or sort order change.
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

        // Same size and layout math as the popup window (ApplyMetrics, ApplyHeader, ResizeToFit), with 6 items of the real folder.
        void Preview(FolderLookDto s, string folderPath, List<PreviewAssets.PreviewEntry> listing)
        {
            var look = FolderGroups.ToLook(s).Normalized();   // the Card layout needs the header
            ApplyTheme(out bool isDark);

            var items = FolderSort.Apply(listing, look.SortMode, e => e.Name, e => e.IsFolder, e => e.Modified)
                                  .Take(PreviewAssets.PreviewCount).ToList();
            if (items.Count == 0)   // an empty folder (or one that cannot be read): a plain row, as the popup does
            {
                items.Add(new PreviewAssets.PreviewEntry("(Empty)", null, false, DateTime.MinValue));
                look = look.Wide();
            }

            bool showHeader = look.ShowHeader;
            bool card = look.Layout == ItemLayout.Card;
            bool top = look.HeaderPosition == HeaderPos.Top;
            var (cw, ch, cm) = look.Cell();
            double pitchW = cw + 2 * cm, pitchH = ch + 2 * cm;
            int cols = Math.Max(1, Math.Min(look.Columns, items.Count));
            int rows = (int)Math.Ceiling((double)items.Count / cols);

            double width = cols * pitchW + 2 * PadH;
            double height = rows * pitchH + 2 * PadV + (showHeader ? look.HeaderHeight : 0);
            AnimateSize(width, height);

            hdr.Visibility = showHeader ? Visibility.Visible : Visibility.Collapsed;
            hdrText.Text = FolderName(folderPath);
            hdrText.FontSize = Math.Max(12, look.LabelSize);
            hdrEdit.Opacity = s.ShowEditButton ? 1 : 0;
            hdrSearch.Opacity = s.ShowSearchButton ? 1 : 0;
            hdr.Height = look.HeaderHeight;
            hdr.Padding = card ? new Thickness(15, 0, 8, 0) : new Thickness(10, 0, 8, 0);   // as the main popup
            Grid.SetRow(bodyBox, top ? 1 : 0);
            Grid.SetRow(hdr, top ? 0 : 1);
            popupRoot.RowDefinitions[0].Height = top ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
            popupRoot.RowDefinitions[1].Height = top ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;

            // Card: the card fills the item area edge to edge and the window padding moves inside it, as in the popup.
            bodyBox.Padding = new Thickness(PadH, PadV, PadH, PadV);
            if (card)
            {
                bodyBox.Background = new SolidColorBrush(isDark ? Windows.UI.Color.FromArgb(13, 255, 255, 255) : Windows.UI.Color.FromArgb(179, 255, 255, 255));
                bodyBox.BorderBrush = new SolidColorBrush(isDark ? Windows.UI.Color.FromArgb(25, 0, 0, 0) : Windows.UI.Color.FromArgb(15, 0, 0, 0));
                bodyBox.BorderThickness = new Thickness(0, 0, 0, 1);
            }
            else { bodyBox.Background = null; bodyBox.BorderBrush = null; bodyBox.BorderThickness = new Thickness(0); }

            cells.ColumnDefinitions.Clear();
            cells.RowDefinitions.Clear();
            for (int i = 0; i < cols; i++) cells.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(pitchW) });
            for (int r = 0; r < rows; r++) cells.RowDefinitions.Add(new RowDefinition { Height = new GridLength(pitchH) });

            // Cells are reused (only their content is replaced) so their move animation can slide them.
            for (int i = 0; i < items.Count; i++)
            {
                var fresh = PreviewCell(items[i], look, fg);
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

        string current = folders[0];
        bool ready = false;   // true only while the user is editing; filling the controls raises events that must be ignored

        // The look entry in force for a folder: the shared one while "Apply to all folders" is on, else the folder's own.
        FolderLookDto Active(string path) => FolderGroups.Effective(looks, path) ?? new FolderLookDto();

        void SetModeItems(string path)
        {
            string who = looks.ContainsKey(FolderGroups.AllKey) ? "all folders" : FolderName(path);
            mode.ItemsSource = new[] { "Use the main popup's settings", $"Use settings for {who}" };
            mode.SelectedIndex = Active(path).IsCustom ? 1 : 0;
        }

        // The items of each folder are read once per dialog; the preview sorts and trims them each time.
        var listings = new Dictionary<string, List<PreviewAssets.PreviewEntry>>(StringComparer.OrdinalIgnoreCase);
        async Task PreviewAsync()
        {
            string path = current;
            if (!listings.TryGetValue(path, out var listing))
            {
                listing = await PreviewAssets.ListAsync(path);
                listings[path] = listing;
                if (!path.Equals(current, StringComparison.OrdinalIgnoreCase)) return;   // another folder was picked meanwhile
            }
            Preview(Active(path), path, listing);
        }

        // Shows the saved choice of one folder in the controls.
        void Load(string path)
        {
            ready = false;
            current = path;
            var s = Active(path);
            applyAll.IsOn = looks.ContainsKey(FolderGroups.AllKey);
            SetModeItems(path);

            columns.SelectedItem = Columns.Contains(s.Columns.ToString()) ? s.Columns.ToString() : "1";
            icon.SelectedItem = IconSizes.Contains(s.IconSize) ? s.IconSize : "Small";
            layout.SelectedItem = Layouts.Contains(s.Layout) ? s.Layout : "Default";
            sort.SelectedItem = FolderSort.Modes.Contains(s.SortMode) ? s.SortMode : FolderSort.Default;
            header.IsOn = s.ShowHeader;
            headerPos.SelectedItem = HeaderPositions.Contains(s.HeaderPosition) ? s.HeaderPosition : "Top";
            labels.IsOn = s.ShowLabels;
            editButton.IsOn = s.ShowEditButton;
            searchButton.IsOn = s.ShowSearchButton;
            tooltips.IsOn = s.ShowTooltips;
            searchPos.SelectedItem = s.SearchPosition is "Top" or "Bottom" ? s.SearchPosition : headerPos.SelectedItem;
            size.SelectedItem = LabelSizes.Contains(s.LabelSize.ToString()) ? s.LabelSize.ToString() : "12";
            pos.SelectedItem = LabelPositions.Contains(s.LabelPosition) ? s.LabelPosition : "Right";
            Refresh();
            _ = PreviewAsync();
            ready = true;
        }

        void Changed()
        {
            if (!ready) return;
            string key = looks.ContainsKey(FolderGroups.AllKey) ? FolderGroups.AllKey : current;   // shared look while "Apply to all folders" is on
            var s = looks.TryGetValue(key, out var existing) ? existing : new FolderLookDto();
            s.Mode = Modes[Math.Clamp(mode.SelectedIndex, 0, Modes.Length - 1)];
            s.Columns = int.TryParse(columns.SelectedItem as string, out int c) ? c : 1;
            s.IconSize = icon.SelectedItem as string ?? "Small";
            s.ShowHeader = header.IsOn;
            s.HeaderPosition = headerPos.SelectedItem as string ?? "Top";
            s.Layout = header.IsOn ? layout.SelectedItem as string ?? "Default" : "Default";
            s.SortMode = sort.SelectedItem as string ?? FolderSort.Default;
            s.ShowLabels = labels.IsOn;
            s.ShowEditButton = editButton.IsOn;
            s.ShowSearchButton = searchButton.IsOn;
            s.ShowTooltips = tooltips.IsOn;
            s.SearchPosition = searchPos.SelectedItem as string;
            s.LabelSize = int.TryParse(size.SelectedItem as string, out int v) ? v : 12;
            s.LabelPosition = pos.SelectedItem as string ?? "Right";
            Refresh();
            looks[key] = s;
            _ = PreviewAsync();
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
                looks[FolderGroups.AllKey] = Active(current).Clone();      // the folder being edited becomes the shared look
            else
                looks.Remove(FolderGroups.AllKey);   // each folder's own saved look was never touched: it is back in force as it was
            Load(current);   // shows the look now in force (the shared one, or the folder's own again) in the controls and the preview
            commit();
        };
        bool rebuilding = false;   // true while the folder dropdown is refilled: its events are ignored
        pick.SelectionChanged += (_, _) => { if (!rebuilding && pick.SelectedItem is ComboBoxItem { Tag: string p }) Load(p); };

        // The tab is built once when the dialog opens, but items can be added or removed in the dialog afterwards.
        // While the tab is on screen, the editor's items are checked now and then and the dropdown follows them (no save needed).
        string? lastLive = ctx.GetValue("liveItems") as string;
        void RefreshFolders()
        {
            if (ctx.GetValue("liveItems") is not string live || live == lastLive) return;   // nothing changed (or the host does not say)
            lastLive = live;
            ShowOpenState(FolderGroups.ItemCountOf(ctx.GroupId, live) <= 1);

            var now = FolderGroups.FoldersOf(ctx.GroupId, live);
            if (now.Count == 0 || now.SequenceEqual(folders, StringComparer.OrdinalIgnoreCase)) return;
            folders.Clear();
            folders.AddRange(now);

            rebuilding = true;
            pick.Items.Clear();
            foreach (var f in folders) pick.Items.Add(FolderItem(f));
            string target = folders.FirstOrDefault(f => f.Equals(current, StringComparison.OrdinalIgnoreCase)) ?? folders[0];
            pick.SelectedIndex = folders.IndexOf(target);
            rebuilding = false;
            Load(target);
        }
        var refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        refreshTimer.Tick += (_, _) =>
        {
            try { RefreshFolders(); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"FolderPopup tab refresh: {ex.Message}"); }
        };
        root.Loaded += (_, _) => refreshTimer.Start();
        root.Unloaded += (_, _) => refreshTimer.Stop();

        var wallpaperTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        wallpaperTimer.Tick += async (_, _) => { try { await ApplyWallpaperAsync(); } catch { } };
        root.Loaded += (_, _) => wallpaperTimer.Start();
        root.Unloaded += (_, _) => wallpaperTimer.Stop();

        themeButton.Click += (_, _) =>
        {
            themeOverride = themeOverride switch { null => ElementTheme.Light, ElementTheme.Light => ElementTheme.Dark, _ => (ElementTheme?)null };
            themeIcon.Glyph = themeOverride switch { ElementTheme.Light => "\uE706", ElementTheme.Dark => "\uE708", _ => "\uE790" };
            ToolTipService.SetToolTip(themeButton, $"Preview theme: {(themeOverride?.ToString() ?? "Auto")}");
            _ = PreviewAsync();
        };
        ToolTipService.SetToolTip(themeButton, "Preview theme: Auto");
        // The first Preview ran before the pane was in the tree: draw it again once it is.
        pane.Loaded += (_, _) => _ = PreviewAsync();
        pick.SelectedIndex = 0;   // loads the first folder
        if (!ready) Load(current);   // a single folder: nothing was raised
    }
}