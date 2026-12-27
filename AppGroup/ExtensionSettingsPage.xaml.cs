using AppGroup.Extensibility;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Windows.UI.ApplicationSettings;

namespace AppGroup {
    public sealed partial class ExtensionSettingsPage : Page {
        private ExtensionEntry _ext;

        public ExtensionSettingsPage() {
            InitializeComponent();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e) {
            base.OnNavigatedTo(e);
            _ext = e.Parameter is string id ? ExtensionManager.Get(id) : null;
            if (_ext == null) { if (Frame.CanGoBack) Frame.GoBack(); return; }
            ExtensionManager.Faulted -= OnExtFaulted; ExtensionManager.Faulted += OnExtFaulted;
            ExtensionUpdateChecker.Changed -= OnUpdatesChanged; ExtensionUpdateChecker.Changed += OnUpdatesChanged;
            Build();
            BuildChangelog();
            BuildHeader();
            UpdateTabs();
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e) {
            base.OnNavigatedFrom(e);
            ExtensionManager.Faulted -= OnExtFaulted;
            ExtensionUpdateChecker.Changed -= OnUpdatesChanged;
        }

        // The extension was disabled after errors: show the badge and the toggle's new state.
        private void OnExtFaulted(string id) => DispatcherQueue.TryEnqueue(() => {
            if (_ext == null || !string.Equals(id, _ext.Id, StringComparison.OrdinalIgnoreCase)) return;
            BuildBadges();
            UpdateEnableToggle();
        });

        // An update check finished: show or hide the badge and the Update button.
        private void OnUpdatesChanged() => DispatcherQueue.TryEnqueue(() => { BuildBadges(); BuildUpdate(); });

        // ───────────── header ─────────────

        private void BuildHeader() {
            IconHost.Child = BuildIcon();
            NameText.Text = _ext.Name;
            ToolTipService.SetToolTip(NameText, _ext.Id);   // the ID used to be in the Details tab

            bool hasAuthor = !string.IsNullOrWhiteSpace(_ext.Author);
            bool hasSite = ExtensionDialogs.TryWebsite(_ext.Website, out var uri);

            // The author's name is the link. With no author but a website, the host is shown as the link.
            string label = hasAuthor ? _ext.Author : hasSite ? uri.Host : Loc.T("ExtAuthorNotStated");

            AuthorText.Inlines.Clear();
            if (hasSite) {
                var link = new Hyperlink { NavigateUri = uri };
                link.Inlines.Add(new Run { Text = label });
                AuthorText.Inlines.Add(link);
            }
            else AuthorText.Inlines.Add(new Run { Text = label });

            AuthorText.Opacity = hasAuthor || hasSite ? 1 : 0.6;
            ToolTipService.SetToolTip(AuthorText,
                _ext.Reviewed ? (hasSite ? $"{uri.Host} · {Loc.T("ExtReviewed")}" : Loc.T("ExtReviewed"))
                : hasSite ? Loc.T("ExtAuthorTipSite", uri.Host)
                : Loc.T("ExtAuthorTip"));
            ReviewedIcon.Visibility = _ext.Reviewed ? Visibility.Visible : Visibility.Collapsed;
            ToolTipService.SetToolTip(ReviewedIcon, Loc.T("ExtReviewed"));

            BuildVersionMenu();
            _ = LoadVersionsAsync();
            DescText.Text = _ext.Description;
            DescText.Visibility = string.IsNullOrEmpty(_ext.Description) ? Visibility.Collapsed : Visibility.Visible;

            UpdateEnableToggle();
            BuildBadges();
            BuildUpdate();
        }

        // Published versions of this extension, newest first. Empty until loaded, or when GitHub can't be reached.
        private IReadOnlyList<(string Version, string AssetUrl)> _versions = Array.Empty<(string, string)>();

        private async Task LoadVersionsAsync() {
            var ext = _ext;
            var versions = await ExtensionUpdateChecker.ListVersionsAsync(ext);
            if (ext != _ext) return;   // reloaded meanwhile: the newer call fills the menu
            _versions = versions;
            BuildVersionMenu();
            BuildBadges();
        }

        private bool IsLatestInstalled =>
            _versions.Count > 0 && !ExtensionUpdateChecker.IsOlder(_ext.Version, _versions[0].Version);

        // The button shows the installed version; the menu lists the published ones and links to the installed release.
        private void BuildVersionMenu() {
            string version = (_ext.Version ?? "").TrimStart('v', 'V');
            if (version.Length == 0) {
                VersionButton.Visibility = Visibility.Collapsed;
                return;
            }
            VersionButton.Visibility = Visibility.Visible;
            VersionButton.Content = $"v{version}";

            VersionMenu.Items.Clear();
            for (int i = 0; i < _versions.Count; i++) {
                var (v, url) = _versions[i];
                bool installed = ExtensionUpdateChecker.IsSame(v, version);
                var item = new RadioMenuFlyoutItem {
                    Text = i == 0 ? $"v{v} ({Loc.T("ExtLatest")})" : $"v{v}",
                    GroupName = "ExtVersion",
                    IsChecked = installed
                };
                if (!installed)
                    item.Click += async (_, _) => await UpdateAsync(new ExtUpdate(_ext.Id, _ext.Name, _ext.Version, v, url));
                VersionMenu.Items.Add(item);
            }

            // https://github.com/<repo>/releases/tag/agx-<id>-v<version>
            string tag = $"agx-{Uri.EscapeDataString(_ext.Id)}-v{Uri.EscapeDataString(version)}";
            if (Uri.TryCreate($"https://github.com/{_ext.Repo}/releases/tag/{tag}", UriKind.Absolute, out var link)) {
                if (VersionMenu.Items.Count > 0) VersionMenu.Items.Add(new MenuFlyoutSeparator());
                var view = new MenuFlyoutItem { Text = Loc.T("ExtViewRelease") };
                view.Click += async (_, _) => await Windows.System.Launcher.LaunchUriAsync(link);
                VersionMenu.Items.Add(view);
            }
        }

        // Same badges as the card on the Extensions page.
        private void BuildBadges() {
            BadgesHost.Children.Clear();
            if (IsLatestInstalled) {
                var latest = ExtensionsPage.NewUpdateBadge(Loc.T("ExtLatest"));
                latest.VerticalAlignment = VerticalAlignment.Center;
                BadgesHost.Children.Add(latest);
            }
            if (!_ext.Enabled && ExtensionManager.IsFaulted(_ext.Id))
                BadgesHost.Children.Add(new TextBlock {
                    Text = Loc.T("ExtDisabledAfterErrors"),
                    FontSize = 12,
                    Opacity = 0.7,
                    Foreground = (Brush)Application.Current.Resources["SystemFillColorCriticalBrush"],
                    VerticalAlignment = VerticalAlignment.Center
                });
            if (ExtensionManager.IsPendingRestart(_ext.Id))
                BadgesHost.Children.Add(new TextBlock {
                    Text = Loc.T("ExtRestartRequired"),
                    FontSize = 12,
                    Foreground = (Brush)Application.Current.Resources["SystemFillColorCautionBrush"],
                    VerticalAlignment = VerticalAlignment.Center
                });
            if (ExtensionUpdateChecker.TryGet(_ext.Id, out var upd)) {
                var badge = ExtensionsPage.NewUpdateBadge(Loc.T("ExtVersionAvailable", upd.Latest));
                badge.VerticalAlignment = VerticalAlignment.Center;
                BadgesHost.Children.Add(badge);
            }
            BadgesHost.Visibility = BadgesHost.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        // The Update button, or the progress bar while a package downloads. Hidden when there is neither.
        private void BuildUpdate() {
            if (ExtensionsPage._downloads.TryGetValue(_ext.Id, out int percent)) {
                UpdateHost.Visibility = Visibility.Visible;
                UpdateHost.Content = ExtensionsPage.BuildDownloadProgress(_ext.Id, percent);
                return;
            }
            if (!ExtensionUpdateChecker.TryGet(_ext.Id, out var upd)) {
                UpdateHost.Content = null;
                UpdateHost.Visibility = Visibility.Collapsed;
                return;
            }
            UpdateHost.Visibility = Visibility.Visible;
            var button = new Button { Content = Loc.T("ExtUpdate"), VerticalAlignment = VerticalAlignment.Center };
            button.Click += async (_, _) => await UpdateAsync(upd);
            UpdateHost.Content = button;
        }

        private UIElement BuildIcon() {
            var host = new Grid { Width = 72, Height = 72 };
            if (_ext.IconPath != null)
                host.Children.Add(new Image { Stretch = Stretch.Uniform, Source = new BitmapImage(new Uri(_ext.IconPath)) });
            else if (!string.IsNullOrEmpty(_ext.IconGlyph))
                host.Children.Add(new FontIcon { Glyph = _ext.IconGlyph, FontSize = 48 });
            else
                host.Children.Add(new Image { Stretch = Stretch.Uniform, Source = new BitmapImage(new Uri("ms-appx:///default_preview.png")) });
            return host;
        }

        private bool _loading;   // setting IsOn from code also raises Toggled

        private void UpdateEnableToggle() {
            _loading = true;
            EnableToggle.IsOn = _ext.Enabled;
            _loading = false;
            EnableToggle.IsEnabled = !ExtensionManager.SafeMode;   // SetEnabled ignores calls in safe mode
        }

        private void EnableToggle_Toggled(object sender, RoutedEventArgs e) {
            if (_loading || _ext == null) return;
            ExtensionManager.SetEnabled(_ext.Id, EnableToggle.IsOn);
        }

        // ───────────── update ─────────────

        private bool _busy;

        // Used by the Update button and the version menu (u.Latest is then the chosen version, possibly older).
        // Same flow as the Update button on the Extensions page. The download state is that page's static one,
        // so the progress also shows there if you go back while it downloads.
        private async Task UpdateAsync(ExtUpdate u) {
            if (_busy) return;
            _busy = true;
            string path = null;
            try {
                ExtensionsPage._downloads[u.Id] = -1;
                BuildUpdate();   // the button becomes the progress bar

                var progress = new Progress<int>(p => {
                    ExtensionsPage._downloads[u.Id] = p;
                    if (ExtensionsPage._bars.TryGetValue(u.Id, out var bar)) { bar.IsIndeterminate = false; bar.Value = p; }
                });
                string error;
                (path, error) = await ExtensionUpdateChecker.DownloadAsync(u, progress);

                ExtensionsPage._downloads.Remove(u.Id);
                ExtensionsPage._bars.Remove(u.Id);
                BuildUpdate();   // back to the button
                if (XamlRoot == null) return;   // the page was left while downloading

                if (path == null) {
                    await CustomDialog.ShowAsync(this.XamlRoot, Loc.T("ExtUpdateFailed"),
                        CustomDialog.Hero("\uE783", "critical", error ?? Loc.T("ExtCouldNotDownload")),
                        null, "OK", card: false);
                    return;
                }
                string file = path;
                await ExtensionDialogs.ConfirmInstallAsync(this.XamlRoot, file,
                    async (pkg, p) => ExtensionsPage.ToOutcome(pkg, await ExtensionManager.InstallAsync(file, p, ExtensionUpdateChecker.IsOfficial(u.AssetUrl))));
            }
            finally {
                ExtensionsPage._downloads.Remove(u.Id);
                ExtensionsPage._bars.Remove(u.Id);
                _busy = false;
                try { if (path != null && File.Exists(path)) File.Delete(path); } catch { }
                BuildVersionMenu();   // puts the check mark back on the installed version after a cancel or failure
            }
            Reload();
            _ = ExtensionUpdateChecker.CheckOneAsync(_ext.Id);   // after a downgrade, offer the update again
        }

        // After an install the manager holds a new entry (new version, changelog, settings): redraw everything from it.
        private void Reload() {
            _ext = ExtensionManager.Get(_ext.Id) ?? _ext;
            Build();
            BuildChangelog();
            BuildHeader();   // also redraws the badges and the Update button
            UpdateTabs();
        }

        // A tab with nothing to show is removed instead of left empty, then the first remaining tab is selected.
        // Also runs after an update, when a tab can have appeared or gone.
        private void UpdateTabs() {
            if (!Tabs.Items.Contains(SettingsTab)) Tabs.Items.Insert(0, SettingsTab);
            if (!Tabs.Items.Contains(ChangelogTab)) Tabs.Items.Add(ChangelogTab);

            if (_ext.Settings.Count == 0) Tabs.Items.Remove(SettingsTab);
            if (_ext.Changelog.Count == 0) Tabs.Items.Remove(ChangelogTab);

            Tabs.Visibility = Tabs.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (Tabs.Items.Count > 0 && (Tabs.SelectedItem == null || !Tabs.Items.Contains(Tabs.SelectedItem)))
                Tabs.SelectedItem = Tabs.Items[0];
        }

        private int _prevTab = -1;   // -1: the first selection shows without animation

        private void Tabs_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args) {
            if (SettingsPanel == null) return;   // can fire while the page is still being created
            var sel = sender.SelectedItem;
            if (sel == null) return;
            int index = sender.Items.IndexOf(sel);   // index among the tabs that are left, as in your sample

            SettingsPanel.Visibility = sel == SettingsTab ? Visibility.Visible : Visibility.Collapsed;
            ChangelogPanel.Visibility = sel == ChangelogTab ? Visibility.Visible : Visibility.Collapsed;

            if (_prevTab >= 0 && index != _prevTab) {
                FrameworkElement panel = sel == SettingsTab ? SettingsPanel : ChangelogPanel;
                SlideIn(panel, fromRight: index > _prevTab);
            }
            _prevTab = index;
        }

        // Same idea as SlideNavigationTransitionInfo: the new panel slides in from the side the tab is on, with a short fade.
        private static void SlideIn(FrameworkElement panel, bool fromRight) {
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

        // ───────────── settings tab ─────────────

        // Every setting row, so a toggle can enable or disable the rows that depend on it (manifest "enabledWhen").
        // IsEnabled lives on Control, so each row sits in a ContentControl: disabling it disables everything inside.
        private readonly List<(ExtensionSetting Def, ContentControl Row, TextBlock Label)> _rows = new();

        // Settings with no category come first, without a header. Categories follow in the order they first appear.
        // Settings that share a "row" (same category) go in one card, two at most; the card sits where its first setting is.
        private void Build() {
            SettingsHost.Children.Clear();
            _rows.Clear();

            var groups = new List<(string Category, List<List<ExtensionSetting>> Cards)>();
            foreach (var d in _ext.Settings) {
                string cat = d.Category ?? "";
                var g = groups.Find(x => x.Category == cat);
                if (g.Cards == null) { g = (cat, new List<List<ExtensionSetting>>()); groups.Add(g); }

                var card = d.Row.Length == 0 ? null
                    : g.Cards.Find(c => c.Count < 2 && c[0].Row == d.Row);
                if (card != null) card.Add(d);
                else g.Cards.Add(new List<ExtensionSetting> { d });
            }
            groups = groups.OrderBy(x => x.Category.Length == 0 ? 0 : 1).ToList();

            foreach (var (category, cards) in groups) {
                if (category.Length > 0)
                    SettingsHost.Children.Add(new TextBlock {
                        Text = category,
                        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                        FontSize = 14,
                        Margin = new Thickness(2, SettingsHost.Children.Count == 0 ? 0 : 16, 0, 4)
                    });

                foreach (var card in cards) {
                    var stack = new StackPanel { Spacing = 0 };
                    for (int i = 0; i < card.Count; i++) {
                        if (i > 0)
                            stack.Children.Add(new Border {
                                Height = 1,
                                Margin = new Thickness(-16, 5, -16, 5),
                                Background = (Brush)Application.Current.Resources["DividerStrokeColorDefaultBrush"]
                            });
                        stack.Children.Add(BuildRow(card[i]));
                    }
                    SettingsHost.Children.Add(new Border { Style = (Style)Resources["SettingCard"], Child = stack });
                }
            }
        }

        // A toggle changed: the rows that depend on it ("enabledWhen") enable or disable at once.
        private void RefreshEnabled() {
            foreach (var (d, row, label) in _rows) {
                bool on = ExtensionManager.IsSettingEnabled(_ext, d);
                row.IsEnabled = on;
                label.Opacity = on ? 1 : 0.5;   // a TextBlock does not grey itself out
            }
        }

        // One setting: label on the left, control, and a restore-default button for everything except toggles.
        private ContentControl BuildRow(ExtensionSetting d) {
            FrameworkElement control = d.Type switch {
                "int" => BuildInt(d),
                "text" => BuildText(d),
                "choice" => BuildChoice(d),
                _ => BuildToggle(d)
            };

            var grid = new Grid { ColumnSpacing = 12, MinHeight = 44 };
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var label = new TextBlock {
                Text = d.Label,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            };
            if (!string.IsNullOrEmpty(d.Description))
                ToolTipService.SetToolTip(label, d.Description);
            grid.Children.Add(label);
            Grid.SetColumn(control, 1);
            grid.Children.Add(control);

            if (d.Type != "toggle") {
                var reset = new Button {
                    Content = new FontIcon { Glyph = "\uE777", FontSize = 14 },
                    Padding = new Thickness(6),
                    BorderThickness = new Thickness(0),
                    Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent),
                    VerticalAlignment = VerticalAlignment.Center
                };
                ToolTipService.SetToolTip(reset, Loc.T("ExtRestoreDefault", DescribeDefault(d)));
                reset.Click += (_, _) => {
                    ExtensionManager.SetValue(_ext.Id, d.Key, ExtensionManager.DefaultOf(d));
                    Build();   // redraw so the control shows the default (also re-evaluates every row's enabled state)
                };
                Grid.SetColumn(reset, 2);
                grid.Children.Add(reset);
            }

            // A disabled row greys out its control and its restore button.
            var host = new ContentControl {
                Content = grid,
                IsTabStop = false,
                Padding = new Thickness(0),
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Stretch
            };
            bool enabled = ExtensionManager.IsSettingEnabled(_ext, d);
            host.IsEnabled = enabled;
            label.Opacity = enabled ? 1 : 0.5;
            _rows.Add((d, host, label));
            return host;
        }
        private static string DescribeDefault(ExtensionSetting d) => ExtensionManager.DefaultOf(d) switch {
            int i => $"{i} {d.Unit}".Trim(),
            string { Length: 0 } => Loc.T("ExtEmptyValue"),
            var v => v.ToString()!
        };
        private FrameworkElement BuildToggle(ExtensionSetting d) {
            var toggle = new ToggleSwitch {
                IsOn = (bool)ExtensionManager.GetValue(_ext, d),
                OnContent = "",
                OffContent = "",
                MinWidth = 0,
                VerticalAlignment = VerticalAlignment.Center
            };
            toggle.Toggled += (_, _) => {
                ExtensionManager.SetValue(_ext.Id, d.Key, toggle.IsOn);
                RefreshEnabled();
            };
            return toggle;
        }

        private FrameworkElement BuildInt(ExtensionSetting d) {
            int current = (int)ExtensionManager.GetValue(_ext, d);
            bool bounded = d.Min != int.MinValue && d.Max != int.MaxValue;

            if (!bounded) {
                var box = new NumberBox {
                    Value = current,
                    SmallChange = d.Step,
                    MinWidth = 120,
                    SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
                    VerticalAlignment = VerticalAlignment.Center
                };
                box.ValueChanged += (_, a) => {
                    if (!double.IsNaN(a.NewValue)) ExtensionManager.SetValue(_ext.Id, d.Key, (int)a.NewValue);
                };
                return box;
            }

            var slider = new Slider {
                Minimum = d.Min,
                Maximum = d.Max,
                StepFrequency = d.Step,
                Value = current,
                Width = 200,
                VerticalAlignment = VerticalAlignment.Center
            };
            var value = new TextBlock {
                Text = $"{current} {d.Unit}".Trim(),
                Width = 70,
                TextAlignment = TextAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            slider.ValueChanged += (_, a) => {
                int v = (int)a.NewValue;
                value.Text = $"{v} {d.Unit}".Trim();
                ExtensionManager.SetValue(_ext.Id, d.Key, v);
            };
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row.Children.Add(slider);
            row.Children.Add(value);
            return row;
        }

        private FrameworkElement BuildText(ExtensionSetting d) {
            var box = new TextBox {
                Text = (string)ExtensionManager.GetValue(_ext, d),
                MinWidth = 200,
                VerticalAlignment = VerticalAlignment.Center
            };
            void Commit() => ExtensionManager.SetValue(_ext.Id, d.Key, box.Text);
            box.LostFocus += (_, _) => Commit();
            box.KeyDown += (_, a) => { if (a.Key == Windows.System.VirtualKey.Enter) Commit(); };
            return box;
        }

        private FrameworkElement BuildChoice(ExtensionSetting d) {
            var combo = new ComboBox { MinWidth = 160, VerticalAlignment = VerticalAlignment.Center };
            foreach (var o in d.Options!) combo.Items.Add(o);
            combo.SelectedItem = (string)ExtensionManager.GetValue(_ext, d);
            combo.SelectionChanged += (_, _) => {
                if (combo.SelectedItem is string s) ExtensionManager.SetValue(_ext.Id, d.Key, s);
            };
            return combo;
        }

        // ───────────── details tab ─────────────

        // Id, author and website. Name, version and description are in the header. Author and website come from the package and are not verified.


        // ───────────── changelog tab ─────────────

        private void BuildChangelog() {
            ChangelogHost.Child = ExtensionDialogs.BuildChangelog(_ext.Changelog);
        }

        // ───────────── uninstall ─────────────

        private async void Uninstall_Click(object sender, RoutedEventArgs e) {
            if (_ext == null) return;
            var ext = _ext;   // keep the entry; Discover() drops it from the manager after removal
            bool removed = false;

            await ExtensionDialogs.ConfirmUninstallAsync(this.XamlRoot, ext, async p => {
                removed = await ExtensionManager.UninstallAsync(ext.Id, p);
                return removed
                    ? new CustomDialog.DialogOutcome(Loc.T("ExtRemovedTitle"), Loc.T("ExtRemovedBody", ext.Name))
                    : new CustomDialog.DialogOutcome(Loc.T("ExtRemoveFailedTitle"),
                          Loc.T("ExtRemoveFailedBody", ext.Id),
                          "\uE7BA", "caution");
            });

            if (removed && Frame.CanGoBack) {
                ExtensionsPage.OpenInstalledTab = true;   // the page behind may have been left on Browse
                Frame.GoBack(new SlideNavigationTransitionInfo { Effect = SlideNavigationTransitionEffect.FromRight });
            }
        }
    }
}