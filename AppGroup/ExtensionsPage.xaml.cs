using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace AppGroup {
    public sealed partial class ExtensionsPage : Page {
        private FileSystemWatcher _watcher;
        private DispatcherQueueTimer _debounce;
        private bool _busy;
        private MainWindow _owner;
        private List<ExtensionEntry> _extensions = new();

        // Browse tab. The list is loaded the first time the tab opens and kept while the page lives; the update checker's
        // own 30-minute cache means that usually costs no GitHub call at all.
        private IReadOnlyList<AvailableExt> _catalog;   // null = not loaded yet
        private string _browseError;
        private bool _loadingBrowse;
        private bool _checkingUpdates;                   // the Installed tab's update check is running
        private DateTime _retryAfter;                    // Retry is disabled until then (see ExtensionUpdateChecker.ForceCooldown)
        private DispatcherQueueTimer _retryTimer;
        private DispatcherQueueTimer _tipTimer;          // once a second while the button is cooling down: keeps "Wait Ns" current

        public ExtensionsPage() {
            this.InitializeComponent();
            Loaded += (_, _) => {
                Refresh();
                // Browse is the first tab and is selected by default; the selection event fired before the page was ready, so load here.
                if (BrowseActive && _catalog == null && !_loadingBrowse) _ = LoadBrowseAsync(false);
                StartWatching();
                ExtensionManager.Faulted -= OnExtFaulted; ExtensionManager.Faulted += OnExtFaulted;
                ExtensionUpdateChecker.Changed -= OnUpdatesChanged; ExtensionUpdateChecker.Changed += OnUpdatesChanged;
                if (SettingsHelper.GetCurrentSettings().CheckForUpdatesOnStartup) _ = ExtensionUpdateChecker.CheckAllAsync();   // MainWindow already did this at startup; it is throttled
            };
            Unloaded += (_, _) => { StopWatching(); _retryTimer?.Stop(); _tipTimer?.Stop(); ExtensionManager.Faulted -= OnExtFaulted; ExtensionUpdateChecker.Changed -= OnUpdatesChanged; };
        }
        private void OnExtFaulted(string id) => DispatcherQueue.TryEnqueue(Refresh);
        private void OnUpdatesChanged() => DispatcherQueue.TryEnqueue(ApplyFilter);   // the check finished: show or hide the badges
        // Set by the settings page after an uninstall: the page then opens on the Installed tab.
        internal static bool OpenInstalledTab;

        protected override void OnNavigatedTo(NavigationEventArgs e) {
            base.OnNavigatedTo(e);
            if (OpenInstalledTab) { OpenInstalledTab = false; Tabs.SelectedItem = InstalledTab; }
            _owner = e.Parameter as MainWindow;     // same pattern as HomePage
        }

        private Task ShowMessage(string title, string text, string glyph = "\uE7BA", string tone = "caution", string imagePath = null) =>
            CustomDialog.ShowAsync(this.XamlRoot, title,
                CustomDialog.Hero(glyph, tone, text, imagePath: imagePath), null, "OK", card: false);

        // ───────────── install ─────────────

        private async void Install_Click(object sender, RoutedEventArgs e) {
            if (_owner == null) { await ShowMessage(Loc.T("ExtInstallFailed"), Loc.T("ExtNoWindowHandle"), "\uE783", "critical"); return; }

            var picker = new FileOpenPicker();
            picker.FileTypeFilter.Add(".agx");
            InitializeWithWindow.Initialize(picker, _owner.Hwnd);
            var file = await picker.PickSingleFileAsync();
            if (file == null) return;

            _busy = true;   // keeps the file watcher's Refresh() from running mid-install
            string installedId = null;
            try {
                await ExtensionDialogs.ConfirmInstallAsync(this.XamlRoot, file.Path,
                    async (pkg, p) => {
                        var r = await ExtensionManager.InstallAsync(file.Path, p);
                        if (r.Success) installedId = pkg.Id;
                        return ToOutcome(pkg, r);
                    });
            }
            finally { _busy = false; }
            Refresh();
            // An .agx from a file may be older than the newest release.
            if (installedId != null && SettingsHelper.GetCurrentSettings().CheckForUpdatesOnStartup)
                _ = ExtensionUpdateChecker.CheckOneAsync(installedId);
        }

        // What the install / update dialog shows when it is done. Shared by Install_Click and UpdateExtensionAsync.
        internal static CustomDialog.DialogOutcome ToOutcome(ExtPackageInfo pkg, ExtInstallResult r) {
            var ext = ExtensionManager.Get(pkg.Id);
            string description = string.IsNullOrEmpty(r.Warning) ? null : r.Warning;
            return r.Success
                ? new CustomDialog.DialogOutcome(
                    r.RestartRequired ? Loc.T("ExtUpdatedTitle") : Loc.T("ExtInstalledTitle"), r.Message,
                    ImagePath: ext?.IconPath,
                    IconGlyph: ext?.IconGlyph,
                    ActionText: r.RestartRequired ? Loc.T("DialogRestart") : null,
                    OnAction: r.RestartRequired ? RestartApp : null,
                    Description: description)
                : new CustomDialog.DialogOutcome(Loc.T("ExtInstallFailed"), r.Message, "\uE783", "critical");
        }

        // ───────────── updates ─────────────

        // id -> download percent (-1 = size unknown). Static, so a rebuilt card keeps showing the progress.
        internal static readonly Dictionary<string, int> _downloads = new(StringComparer.OrdinalIgnoreCase);
        internal static readonly Dictionary<string, ProgressRing> _bars = new(StringComparer.OrdinalIgnoreCase);
        internal static Border NewUpdateBadge(string text) {
            var badge = (Border)XamlReader.Load(
                $@"<Border {Ns} CornerRadius=""8"" Padding=""7,1"" VerticalAlignment=""Bottom""
                           Background=""{{ThemeResource AccentFillColorDefaultBrush}}"">
                     <TextBlock FontSize=""11"" Foreground=""{{ThemeResource TextOnAccentFillColorPrimaryBrush}}""/>
                   </Border>");
            ((TextBlock)badge.Child).Text = text;
            return badge;
        }

        // Replaces the Update button while the package downloads.
        // Replaces the Update button while the package downloads.
        internal static UIElement BuildDownloadProgress(string id, int percent) {
            var ring = new ProgressRing { Width = 10, Height = 10, Minimum = 0, Maximum = 100, IsIndeterminate = percent < 0, Value = Math.Max(percent, 0) };
            _bars[id] = ring;
            var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
            panel.Children.Add(ring);
            panel.Children.Add(new TextBlock { Text = Loc.T("ExtDownloading"), FontSize = 11, Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center });
            return panel;
        }

        private async Task UpdateExtensionAsync(ExtUpdate u) {
            if (_busy) return;
            _busy = true;   // same guard as a manual install: the watcher's Refresh() waits
            string path = null;
            try {
                _downloads[u.Id] = -1;
                ApplyFilter();   // the card swaps its button for the progress bar

                var progress = new Progress<int>(p => {
                    _downloads[u.Id] = p;
                    if (_bars.TryGetValue(u.Id, out var bar)) { bar.IsIndeterminate = false; bar.Value = p; }
                });
                string error;
                (path, error) = await ExtensionUpdateChecker.DownloadAsync(u, progress);

                _downloads.Remove(u.Id);
                _bars.Remove(u.Id);
                ApplyFilter();   // back to the normal card
                if (XamlRoot == null) return;   // the page was left while downloading

                if (path == null) {
                    await ShowMessage(Loc.T("ExtUpdateFailed"), error ?? Loc.T("ExtCouldNotDownload"), "\uE783", "critical");
                    return;
                }
                string file = path;
                await ExtensionDialogs.ConfirmInstallAsync(this.XamlRoot, file,
                    async (pkg, p) => ToOutcome(pkg, await ExtensionManager.InstallAsync(file, p, ExtensionUpdateChecker.IsOfficial(u.AssetUrl))));
            }
            finally {
                _downloads.Remove(u.Id);
                _bars.Remove(u.Id);
                _busy = false;
                try { if (path != null && File.Exists(path)) File.Delete(path); } catch { }
            }
            Refresh();
        }

        internal static void RestartApp() => RestartApp(false);

        // silent: start the new copy with --silent (a restart from a silent session must not open the main window)
        internal static void RestartApp(bool silent) {
            try {
                string exe = Environment.ProcessPath;
                string dir = Path.GetDirectoryName(exe);
                string Q(string s) => s.Replace("'", "''");

                // A helper waits for this process to exit, then starts the app again.
                // Starting the new copy from here could clash with a single-instance check.
                Process.Start(new ProcessStartInfo("powershell.exe",
                    $"-NoProfile -WindowStyle Hidden -Command \"Wait-Process -Id {Environment.ProcessId} -ErrorAction SilentlyContinue; " +
                    $"Start-Process -FilePath '{Q(exe)}' -WorkingDirectory '{Q(dir)}'{(silent ? " -ArgumentList '--silent'" : "")}\"") {
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
            }
            catch (Exception ex) {
                Debug.WriteLine($"Restart: {ex.Message}");
                return;   // could not start the helper: stay running rather than quit
            }
            ExtensionManager.Shutdown();
            Application.Current.Exit();
            _ = Task.Delay(1500).ContinueWith(_ => Environment.Exit(0));   // fallback if Exit() leaves the process alive
        }



        // ───────────── cards ─────────────

        private const string Ns = "xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"";


        private static Button NewCardButton() => (Button)XamlReader.Load(
            $@"<Button {Ns} HorizontalAlignment=""Stretch"" VerticalAlignment=""Stretch""
                       HorizontalContentAlignment=""Stretch"" Padding=""0"" CornerRadius=""5"" BorderThickness=""1"">
                 <Button.Resources>
                   <StaticResource x:Key=""ButtonBackground"" ResourceKey=""CardBackgroundFillColorDefaultBrush""/>
                   <StaticResource x:Key=""ButtonBackgroundPressed"" ResourceKey=""ControlFillColorSecondaryBrush""/>
                   <StaticResource x:Key=""ButtonBackgroundPointerOver"" ResourceKey=""ControlFillColorTertiaryBrush""/>
                   <StaticResource x:Key=""ButtonBorderBrush"" ResourceKey=""CardStrokeColorDefaultBrush""/>
                   <StaticResource x:Key=""ButtonBorderBrushPressed"" ResourceKey=""CardStrokeColorDefaultBrush""/>
                   <StaticResource x:Key=""ButtonBorderBrushPointerOver"" ResourceKey=""CardStrokeColorDefaultBrush""/>
                 </Button.Resources>
               </Button>");

        private UIElement BuildCard(ExtensionEntry ext) {
            bool hasSettings = true;

            var icon = new Grid { Width = 40, Height = 40, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
            if (ext.IconPath != null)
                icon.Children.Add(new Image { Stretch = Stretch.Uniform, Source = new BitmapImage(new Uri(ext.IconPath)) });
            else
                icon.Children.Add(new FontIcon { Glyph = string.IsNullOrEmpty(ext.IconGlyph) ? "\uEA86" : ext.IconGlyph, FontSize = 24 });
            var title = new FlowPanel { HorizontalSpacing = 8, VerticalSpacing = 2 };   // badges wrap instead of being clipped
            title.Children.Add(new TextBlock { Text = ext.Name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Bottom });
            if (!string.IsNullOrEmpty(ext.Version))
                title.Children.Add(new TextBlock { Text = $"v{ext.Version}", Opacity = 0.5, FontSize = 11, VerticalAlignment = VerticalAlignment.Bottom });
            if (!ext.Enabled && ExtensionManager.IsFaulted(ext.Id))
                title.Children.Add(new TextBlock {
                    Text = Loc.T("ExtDisabledAfterErrors"),
                    FontSize = 11,
                    Opacity = 0.7,
                    Foreground = (Brush)Application.Current.Resources["SystemFillColorCriticalBrush"],
                    VerticalAlignment = VerticalAlignment.Bottom
                });
            if (ExtensionManager.IsPendingRestart(ext.Id))
                title.Children.Add(new TextBlock {
                    Text = Loc.T("ExtRestartRequired"),
                    FontSize = 11,
                    Foreground = (Brush)Application.Current.Resources["SystemFillColorCautionBrush"],
                    VerticalAlignment = VerticalAlignment.Bottom
                });
            bool hasUpdate = ExtensionUpdateChecker.TryGet(ext.Id, out var upd);
            if (hasUpdate) title.Children.Add(NewUpdateBadge(Loc.T("ExtVersionAvailable", upd.Latest)));
            var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
            text.Children.Add(title);
            text.Children.Add(new TextBlock { Text = ext.Description, TextWrapping = TextWrapping.Wrap, Opacity = 0.7, FontSize = 12 });
            var toggle = new ToggleSwitch {
                OnContent = "",
                OffContent = "",
                MinWidth = 0,
                IsOn = ext.Enabled,
                IsEnabled = !ExtensionManager.SafeMode
            };
            toggle.Toggled += (_, _) => { if (!_busy) ExtensionManager.SetEnabled(ext.Id, toggle.IsOn); };

            var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, VerticalAlignment = VerticalAlignment.Center };
            right.Children.Add(toggle);
            if (hasUpdate) {
                if (_downloads.TryGetValue(ext.Id, out int percent)) right.Children.Insert(0, BuildDownloadProgress(ext.Id, percent));
                else {
                    var updateButton = new Button { Content = Loc.T("ExtUpdate"), VerticalAlignment = VerticalAlignment.Center };
                    updateButton.Click += async (_, _) => await UpdateExtensionAsync(upd);
                    right.Children.Insert(0, updateButton);
                }
            }
            right.Children.Add(new FontIcon { Glyph = "\uE76C", FontSize = 14, Opacity = 0.6, Margin = new Thickness(0, 0, 4, 0), IsHitTestVisible = false });

            var row = new Grid { Margin = new Thickness(16), ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(text, 1);
            Grid.SetColumn(right, 2);
            row.Children.Add(icon);
            row.Children.Add(text);
            row.Children.Add(right);

            // Clickable card: a button underneath, the content on top (so the toggle stays clickable)
            var button = NewCardButton();
            button.Click += (_, _) => {
                if (_busy) return;
                Frame.Navigate(typeof(ExtensionSettingsPage), ext.Id,
                    new SlideNavigationTransitionInfo { Effect = SlideNavigationTransitionEffect.FromRight });
            };
            var host = new Grid();
            host.Children.Add(button);
            host.Children.Add(row);
            return host;
        }

        private void Refresh() {
            if (_busy) return;
            _extensions = ExtensionManager.Discover().ToList();
            ApplyFilter();
        }

        private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

        private bool BrowseActive => ReferenceEquals(Tabs.SelectedItem, BrowseTab);

        // Rebuilds the cards of the active tab, keeping only those that match the search text
        private void ApplyFilter() {
            string q = SearchBox.Text.Trim();
            BrowseStatus.Children.Clear();
            BrowseStatus.Visibility = Visibility.Collapsed;
            UpdateRefreshButton();
            if (BrowseActive) { ShowBrowse(q); return; }

            EmptyView.Visibility = _extensions.Count == 0 ? Visibility.Visible : Visibility.Collapsed;   // only for the Installed tab
            var shown = q.Length == 0
                ? _extensions
                : _extensions.Where(x =>
                    (x.Name?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false) ||
                    (x.Description?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false)).ToList();

            CardsHost.Children.Clear();
            foreach (var ext in shown) CardsHost.Children.Add(BuildCard(ext));
            NoResults.Visibility = _extensions.Count > 0 && shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        // ───────────── browse ─────────────

        private void Tabs_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args) {
            if (CardsHost == null || BrowseStatus == null || NoResults == null || EmptyView == null || SearchBox == null) return;   // fires while the page is still being created
            if (BrowseActive && _catalog == null && !_loadingBrowse) _ = LoadBrowseAsync(false);
            else ApplyFilter();
        }

        private async Task LoadBrowseAsync(bool force) {
            if (_loadingBrowse) return;
            _loadingBrowse = true;
            _browseError = null;
            ApplyFilter();   // shows the spinner
            try { (_catalog, _browseError) = await ExtensionUpdateChecker.ListAvailableAsync(force); }
            finally { _loadingBrowse = false; }
            ApplyFilter();
        }

        // Retry bypasses the cache, but only once per cooldown: the button stays disabled until it is over.
        private async Task RetryBrowseAsync() {
            if (_loadingBrowse || DateTime.UtcNow < _retryAfter) return;
            _retryAfter = DateTime.UtcNow + ExtensionUpdateChecker.ForceCooldown;
            await LoadBrowseAsync(true);
        }

        private async void Refresh_Click(object sender, RoutedEventArgs e) {
            if (BrowseActive) await RetryBrowseAsync();
            else await CheckUpdatesAsync();
        }

        // Installed tab: asks GitHub again for every installed extension (shares Retry's cooldown).
        private async Task CheckUpdatesAsync() {
            if (_checkingUpdates || DateTime.UtcNow < _retryAfter) return;
            _checkingUpdates = true;
            _retryAfter = DateTime.UtcNow + ExtensionUpdateChecker.ForceCooldown;
            ApplyFilter();   // disables the button
            try { await ExtensionUpdateChecker.CheckAllAsync(force: true); }
            finally { _checkingUpdates = false; }
            ApplyFilter();
        }

        // Browse: reloads the list. Installed: checks for updates. Enabled when nothing is running and the cooldown is over.
        private void UpdateRefreshButton() {
            if (RefreshButton == null) return;
            var wait = _retryAfter - DateTime.UtcNow;
            bool cooling = wait > TimeSpan.Zero;
            RefreshButton.IsEnabled = !_loadingBrowse && !_checkingUpdates && !cooling;
            RefreshButton.Opacity = RefreshButton.IsEnabled ? 1 : 0.4;   // greyed out while it cannot be used
            ToolTipService.SetToolTip(RefreshButton,
                cooling ? Loc.T("ExtWaitSeconds", (int)Math.Ceiling(wait.TotalSeconds)) : BrowseActive ? Loc.T("ExtRefresh") : Loc.T("ExtCheckForUpdates"));
            if (cooling) { StartRetryTimer(wait); StartTipTimer(); }
            else _tipTimer?.Stop();
        }

        // Refreshes only the button (not the cards), so the countdown in the tooltip stays current.
        private void StartTipTimer() {
            if (_tipTimer == null) {
                _tipTimer = DispatcherQueue.CreateTimer();
                _tipTimer.Interval = TimeSpan.FromSeconds(1);
                _tipTimer.IsRepeating = true;
                _tipTimer.Tick += (_, _) => UpdateRefreshButton();
            }
            if (!_tipTimer.IsRunning) _tipTimer.Start();
        }

        // One shared timer: when the cooldown is over, rebuild so Retry and Refresh become enabled again.
        private void StartRetryTimer(TimeSpan wait) {
            if (_retryTimer == null) {
                _retryTimer = DispatcherQueue.CreateTimer();
                _retryTimer.IsRepeating = false;
                _retryTimer.Tick += (_, _) => ApplyFilter();
            }
            _retryTimer.Stop();
            _retryTimer.Interval = wait + TimeSpan.FromMilliseconds(100);
            _retryTimer.Start();
        }

        private void ShowBrowse(string q) {
            EmptyView.Visibility = Visibility.Collapsed;   // "no extensions installed" belongs to the Installed tab
            NoResults.Visibility = Visibility.Collapsed;

            if (_loadingBrowse || (_catalog == null && _browseError == null)) { ShowBrowseStatus(Loc.T("ExtLoading"), loading: true); return; }
            if (_browseError != null) { ShowBrowseStatus(_browseError, retry: true); return; }
            if (_catalog.Count == 0) { ShowBrowseStatus(Loc.T("ExtNonePublished")); return; }

            var shown = q.Length == 0
                ? _catalog
                : _catalog.Where(a =>
                    a.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    a.Id.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    a.Description.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();

            CardsHost.Children.Clear();
            foreach (var a in shown) CardsHost.Children.Add(BuildBrowseCard(a));
            NoResults.Visibility = shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ShowBrowseStatus(string text, bool loading = false, bool retry = false) {
            CardsHost.Children.Clear();
            BrowseStatus.Visibility = Visibility.Visible;
            if (loading) BrowseStatus.Children.Add(new ProgressRing { Width = 24, Height = 24, HorizontalAlignment = HorizontalAlignment.Center });
            BrowseStatus.Children.Add(new TextBlock {
                Text = text,
                Opacity = 0.7,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 320,
                HorizontalAlignment = HorizontalAlignment.Center
            });
            if (!retry) return;

            var wait = _retryAfter - DateTime.UtcNow;
            var button = new Button { Content = Loc.T("ExtRetry"), HorizontalAlignment = HorizontalAlignment.Center, IsEnabled = wait <= TimeSpan.Zero };
            button.Click += async (_, _) => await RetryBrowseAsync();
            BrowseStatus.Children.Add(button);

            if (!button.IsEnabled) StartRetryTimer(wait);   // enable it again when the cooldown is over
        }

        private static Border NewCardBorder() => (Border)XamlReader.Load(
            $@"<Border {Ns} CornerRadius=""5"" BorderThickness=""1""
                       Background=""{{ThemeResource CardBackgroundFillColorDefaultBrush}}""
                       BorderBrush=""{{ThemeResource CardStrokeColorDefaultBrush}}""/>");

        // Install goes through UpdateExtensionAsync: download, check id and version against the release tag, the confirm
        // dialog (with the trust checkbox), then install. An installed extension with a newer release gets Update instead.
        private UIElement BuildBrowseCard(AvailableExt a) {
            bool installed = ExtensionManager.Get(a.Id) != null;
            bool hasUpdate = ExtensionUpdateChecker.TryGet(a.Id, out var upd);

            var icon = new Grid { Width = 40, Height = 40, VerticalAlignment = VerticalAlignment.Center };
            var inst = ExtensionManager.Get(a.Id);   // installed: same icon as the Installed tab
            if (inst?.IconPath != null)
                icon.Children.Add(new Image { Stretch = Stretch.Uniform, Source = new BitmapImage(new Uri(inst.IconPath)) });
            else
                icon.Children.Add(new FontIcon { Glyph = string.IsNullOrEmpty(inst?.IconGlyph) ? "\uEA86" : inst.IconGlyph, FontSize = 24 });
            var title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            title.Children.Add(new TextBlock { Text = a.Title, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Bottom });
            title.Children.Add(new TextBlock { Text = $"v{a.Version}", Opacity = 0.5, FontSize = 11, VerticalAlignment = VerticalAlignment.Bottom });
            var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(title);
            if (a.Description.Length > 0)
                text.Children.Add(new TextBlock { Text = a.Description, TextWrapping = TextWrapping.Wrap, Opacity = 0.7, FontSize = 12 });

            UIElement action;
            if (_downloads.TryGetValue(a.Id, out int percent)) action = BuildDownloadProgress(a.Id, percent);
            else if (installed && !hasUpdate)
                action = new TextBlock { Text = Loc.T("ExtInstalled"), Opacity = 0.7, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            else {
                var button = new Button { Content = installed ? Loc.T("ExtUpdate") : Loc.T("ExtInstall"), VerticalAlignment = VerticalAlignment.Center };
                if (!installed) button.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
                var target = hasUpdate ? upd : new ExtUpdate(a.Id, a.Title, "", a.Version, a.AssetUrl);
                button.Click += async (_, _) => await UpdateExtensionAsync(target);
                action = button;
            }

            var row = new Grid { Margin = new Thickness(16), ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(text, 1);
            Grid.SetColumn((FrameworkElement)action, 2);
            row.Children.Add(icon);
            row.Children.Add(text);
            row.Children.Add(action);

            var card = NewCardBorder();
            card.Child = row;
            return card;
        }

        // ───────────── watcher ─────────────

        // Re-check when extension files are added/removed/renamed (even manually in Explorer).
        private void StartWatching() {
            if (_watcher != null) return;
            _debounce = DispatcherQueue.CreateTimer();
            _debounce.Interval = TimeSpan.FromMilliseconds(300);
            _debounce.IsRepeating = false;
            _debounce.Tick += (_, _) => Refresh();

            try {
                Directory.CreateDirectory(ExtensionManager.UserRoot);
                _watcher = new FileSystemWatcher(ExtensionManager.UserRoot) {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName,
                    EnableRaisingEvents = true
                };
                FileSystemEventHandler h = (_, _) => DispatcherQueue.TryEnqueue(() => _debounce.Start());
                _watcher.Created += h;
                _watcher.Deleted += h;
                _watcher.Changed += h;
                _watcher.Renamed += (_, _) => DispatcherQueue.TryEnqueue(() => _debounce.Start());
            }
            catch (Exception ex) {
                Debug.WriteLine($"Extension watcher: {ex.Message}");
            }
        }

        private void StopWatching() {
            _debounce?.Stop();
            _debounce = null;
            if (_watcher != null) {
                _watcher.EnableRaisingEvents = false;
                _watcher.Dispose();
                _watcher = null;
            }
        }
    }
}