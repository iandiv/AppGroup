using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using WinRT.Interop;
using WinUIEx;

namespace AppGroup {
    public class GroupItem : INotifyPropertyChanged {
        public int GroupId { get; set; }
        private string groupName;
        public string GroupName {
            get => groupName;
            set { if (groupName != value) { groupName = value; OnPropertyChanged(nameof(GroupName)); } }
        }
        private string groupIcon;
        public string GroupIcon {
            get => groupIcon;
            set { if (groupIcon != value) { groupIcon = value; OnPropertyChanged(nameof(GroupIcon)); } }
        }
        private List<string> pathIcons;
        public List<string> PathIcons {
            get => pathIcons;
            set { if (pathIcons != value) { pathIcons = value; OnPropertyChanged(nameof(PathIcons)); } }
        }
        public string AdditionalIconsText => AdditionalIconsCount > 0 ? $"+{AdditionalIconsCount}" : string.Empty;
        private int additionalIconsCount;
        public int AdditionalIconsCount {
            get => additionalIconsCount;
            set {
                if (additionalIconsCount != value) {
                    additionalIconsCount = value;
                    OnPropertyChanged(nameof(AdditionalIconsCount));
                    OnPropertyChanged(nameof(AdditionalIconsText));
                }
            }
        }
        public Dictionary<string, string> Tooltips { get; set; } = new Dictionary<string, string>();
        public Dictionary<string, string> Args { get; set; } = new Dictionary<string, string>();
        public Dictionary<string, string> CustomIcons { get; set; } = new Dictionary<string, string>();
        public event PropertyChangedEventHandler PropertyChanged;
        protected void OnPropertyChanged(string propertyName) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    public sealed partial class MainWindow : WinUIEx.WindowEx {
        private BackupHelper _backupHelper;
        private readonly IconHelper _iconHelper;

        private SupportDialogHelper _supportDialogHelper;
        private IntPtr _hwnd;
        private NativeMethods.SubclassProc _subclassProc;
        private const int SUBCLASS_ID = 2;

        private CancellationTokenSource _windowCloseCts = new CancellationTokenSource();

        // The Home page instance, set when the shell first navigates to it.
        private HomePage _home;

        // Exposed so pages can reach shell-owned state without copying it.
        public IntPtr Hwnd => _hwnd;
        public CancellationToken CloseToken => _windowCloseCts.Token;
        internal BackupHelper Backup => _backupHelper;

        // Set by a silent start, which runs the startup update check itself (App.xaml.cs).
        internal static bool StartupUpdateCheckHandled;

        public MainWindow() {
            InitializeComponent();
            if (Content is FrameworkElement rootElement) Loc.FollowDirection(rootElement);   // right-to-left languages mirror the window
            if (Content is FrameworkElement micaRoot) NativeMica.Apply(this, micaRoot);
            // In right-to-left the sidebar moves to the right edge, under the caption buttons. Start the navigation view below the title bar there.
            Action fitCaptionButtons = () => DispatcherQueue.TryEnqueue(() => {
                bool rtl = Loc.Direction == FlowDirection.RightToLeft;
                NavView.Margin = new Thickness(0, rtl ? 36 : 0, 0, 0);
                ShellContent.Margin = new Thickness(-7, rtl ? 0 : 25, -7, 0);
            });
            fitCaptionButtons();
            Loc.LanguageChanged += fitCaptionButtons;
            this.Closed += (s, e) => Loc.LanguageChanged -= fitCaptionButtons;
            ContentFrame.Navigated += (s, e) => {
                if (e.Content is HomePage h) _home = h;
                UpdateBreadcrumb(e.Content, e.Parameter);
            };
            // The breadcrumb is set in code, so it follows language changes by hand (XAML text follows by itself)
            Action refreshBreadcrumb = () => UpdateBreadcrumb(ContentFrame.Content, null);
            Loc.LanguageChanged += refreshBreadcrumb;
            this.Closed += (s, e) => Loc.LanguageChanged -= refreshBreadcrumb;
            ShowStartupNotice();
            ExtensionUpdateChecker.Changed += () => DispatcherQueue.TryEnqueue(UpdateExtensionsBadge);   // an update check finished
            ExtensionManager.Changed += () => DispatcherQueue.TryEnqueue(UpdateExtensionsBadge);         // installed or uninstalled
            ExtensionManager.ActionRequested += (id, action, a, b) => {                                  // an extension's "settings" button
                if (action == "settings") DispatcherQueue.TryEnqueue(() => ShowExtensionSettings(id));
            };
            UpdateChecker.Changed += () => DispatcherQueue.TryEnqueue(UpdateAboutBadge);   // an AppGroup update check finished
            // The window may be created long after those events were raised, so show what is already known.
            UpdateAboutBadge();
            UpdateExtensionsBadge();
            _hwnd = WindowNative.GetWindowHandle(this);
            SubclassWindow();
            _backupHelper = new BackupHelper(this);

            _iconHelper = new IconHelper();

            this.CenterOnScreen();
            this.MinHeight = 600;
            this.MinWidth = 530;
            this.SetTitleBar(AppTitleBar);

            this.ExtendsContentIntoTitleBar = true;

            var iconPath = Path.Combine(AppContext.BaseDirectory, "AppGroup.ico");
            this.AppWindow.SetIcon(iconPath);

            EnsureConfigFileExists();

            ThemeHelper.UpdateTitleBarColors(this);

            _supportDialogHelper = new SupportDialogHelper(this);
            this.AppWindow.Closing += AppWindow_Closing;
            SetWindowIcon();
            if (!StartupUpdateCheckHandled) _ = CheckForUpdatesOnStartupAsync();
        }
        // Safe mode and "an extension was blamed" never happen together (SafeMode = dirty && !culprit).
        private void ShowStartupNotice() {
            if (ExtensionManager.SafeMode) {
                SafeModeBar.Title = Loc.T("SafeModeTitle");
                SafeModeBar.Message = Loc.T("SafeModeMessage");
                SafeModeRestartButton.Content = Loc.T("DialogRestart");
                SafeModeBar.IsOpen = true;
            }
            else if (ExtensionManager.BlamedName is { } name) {
                SafeModeBar.Severity = InfoBarSeverity.Informational;
                SafeModeBar.Title = Loc.T("DialogExtensionOffTitle");
                SafeModeBar.Message = Loc.T("SafeModeBlamedMessage", name);
                SafeModeBar.IsClosable = true;                          // nothing needs a restart here
                SafeModeRestartButton.Visibility = Visibility.Collapsed;
                SafeModeBar.IsOpen = true;
            }
        }


        // A dot on About when the last check found a new AppGroup version.
        private void UpdateAboutBadge() {
            AboutBadge.Visibility = UpdateChecker.LastResult?.UpdateAvailable == true ? Visibility.Visible : Visibility.Collapsed;
        }
        // The number of extensions with an update, on the Extensions item of the navigation.
        private void UpdateExtensionsBadge() {
            int count = ExtensionUpdateChecker.Pending.Count;
            ExtensionsBadge.Value = count;
            ExtensionsBadge.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void NavView_Loaded(object sender, RoutedEventArgs e) {
            if (ContentFrame.Content == null) {
                NavView.SelectedItem = NavView.MenuItems[0];
                return;
            }
            // A page was requested before the window was first shown (editor, tray page): keep it, only highlight its item.
            object item = ContentFrame.Content switch {
                SettingsPage => NavView.SettingsItem,
                ExtensionsPage or ExtensionSettingsPage => NavView.MenuItems[1],
                AboutPage => NavView.FooterMenuItems[0],
                _ => NavView.MenuItems[0]
            };
            _revertingNav = true;   // SelectionChanged must not navigate
            try { NavView.SelectedItem = item; }
            finally { _revertingNav = false; }
        }
        private void UpdateBreadcrumb(object page, object parameter) {
            (string root, string leaf) = page switch {
                ExtensionsPage => (Loc.T("BreadcrumbExtension"), null),
                ExtensionSettingsPage => (Loc.T("BreadcrumbExtension"), Loc.T("BreadcrumbManage")),
                SettingsPage => (Loc.T("BreadcrumbSettings"), null),
                HomePage => ("AppGroup", null),
                EditGroupPage => ("", null),

                AboutPage => (Loc.T("BreadcrumbAbout"), null),
                _ => (null, null)   // Home, EditGroupPage keep their own headers
            };

            Breadcrumb.Visibility = root == null ? Visibility.Collapsed : Visibility.Visible;
            if (root == null) return;

            bool hasLeaf = leaf != null;
            CrumbRoot.Text = root;
            CrumbRoot.Opacity = hasLeaf ? 0.6 : 1;
            CrumbChevron.Visibility = CrumbLeaf.Visibility = hasLeaf ? Visibility.Visible : Visibility.Collapsed;
            CrumbLeaf.Text = leaf ?? "";
        }

        private void Crumb_Click(object sender, RoutedEventArgs e) {
            if (ContentFrame.Content is ExtensionSettingsPage && ContentFrame.CanGoBack)
                ContentFrame.GoBack(new SlideNavigationTransitionInfo { Effect = SlideNavigationTransitionEffect.FromRight });
        }
        private async void NavView_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args) {
            if (_revertingNav) return;

            Type target = args.IsSettingsSelected
                ? typeof(SettingsPage)
                : (args.SelectedItemContainer?.Tag as string) switch {
                    "extensions" => typeof(ExtensionsPage),
                    "about" => typeof(AboutPage),
                    _ => typeof(HomePage)
                };

            if (ContentFrame.CurrentSourcePageType == target) return;

            if (!await ConfirmLeaveEditAsync()) {
                _revertingNav = true;
                try { NavView.SelectedItem = NavView.MenuItems[0]; }   // highlight goes back to Home
                finally { _revertingNav = false; }
                return;
            }

            NavigateTo(target);
        }

        private async void NavView_ItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args) {
            if (args.IsSettingsInvoked) return;
            string tag = args.InvokedItemContainer?.Tag as string;

            if (tag == "home" && ContentFrame.Content is EditGroupPage) {
                if (await ConfirmLeaveEditAsync()) ShowHome();
            }
            else if (tag == "extensions" && ContentFrame.Content is ExtensionSettingsPage)
                ShowExtensionsList();
        }


        // Back from an extension's settings page to the Extensions list.
        private void ShowExtensionsList() {
            if (ContentFrame.CanGoBack)
                ContentFrame.GoBack(new SlideNavigationTransitionInfo { Effect = SlideNavigationTransitionEffect.FromRight });
            else
                ContentFrame.Navigate(typeof(ExtensionsPage), this,
                    new SlideNavigationTransitionInfo { Effect = SlideNavigationTransitionEffect.FromLeft });
        }
        // Used by EditGroupPage after Save.
        public void ShowHome() {
            NavView.SelectedItem = NavView.MenuItems[0];
            if (ContentFrame.CurrentSourcePageType != typeof(HomePage))
                NavigateTo(typeof(HomePage));
        }

        // Window re-shown from hidden: land on Home with a slide-up entrance.
        // Frame only animates a real page change, and Home is cached (same instance),
        // so when Home is already current the slide-up is played on the frame directly.
        private bool _entrancePending;

        private void PrepareHomeEntrance() {
            _entrancePending = ContentFrame.CurrentSourcePageType == typeof(HomePage);
            if (!_entrancePending) return;
            var frameVisual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(ContentFrame);
            Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.SetIsTranslationEnabled(ContentFrame, true);
            frameVisual.Opacity = 0f;   // hide until the animation starts so there is no flash
        }

        private void PlayHomeEntrance() {
            if (!_entrancePending) {
                ShowHome();   // another page was showing: Frame's default transition is the entrance
                return;
            }
            _entrancePending = false;

            var frameVisual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(ContentFrame);
            var compositor = frameVisual.Compositor;
            var decelerate = compositor.CreateCubicBezierEasingFunction(
                new System.Numerics.Vector2(0.1f, 0.9f), new System.Numerics.Vector2(0.2f, 1f));

            var slide = compositor.CreateScalarKeyFrameAnimation();
            slide.InsertKeyFrame(0f, 100f);
            slide.InsertKeyFrame(1f, 0f, decelerate);
            slide.Duration = TimeSpan.FromMilliseconds(400);

            var fade = compositor.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(0f, 0f);
            fade.InsertKeyFrame(1f, 1f);
            fade.Duration = TimeSpan.FromMilliseconds(200);

            frameVisual.StartAnimation("Translation.Y", slide);
            frameVisual.StartAnimation("Opacity", fade);
        }

        // Leaving the edit page for Home slides back in from the left; everything else uses the default transition.


        // Replaces `new EditGroupWindow(id)`. Safe to call when the edit page is already open.


        // Lets tray or other callers open Settings, which used to be a dialog.
        public void ShowSettings() {
            // The Settings item doesn't exist until the window has loaded once: go to the page directly then.
            if (NavView.SettingsItem == null) NavigateTo(typeof(SettingsPage));
            else NavView.SelectedItem = NavView.SettingsItem;
        }
        public void ShowAbout() => NavView.SelectedItem = NavView.FooterMenuItems[0];

        // An extension's own settings page (Extensions > Manage). Back returns to the Extensions list.
        // Open dialogs (e.g. the editor's Customize dialog) are closed first.
        public void ShowExtensionSettings(string id) {
            if (ExtensionManager.Get(id) == null) return;
            try {
                foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(this.Content.XamlRoot))
                    if (popup.Child is ContentDialog dialog) dialog.Hide();
            }
            catch { }

            if (ContentFrame.Content is ExtensionSettingsPage) return;
            if (ContentFrame.CurrentSourcePageType != typeof(ExtensionsPage)) {
                _suppressTransition = true;   // only the second navigation animates
                try { ShowPage("extensions"); }
                finally { _suppressTransition = false; }
            }
            ContentFrame.Navigate(typeof(ExtensionSettingsPage), id,
                new SlideNavigationTransitionInfo { Effect = SlideNavigationTransitionEffect.FromRight });
        }

        // Same signatures as before so existing callers (EditGroupWindow, tray, BackupHelper) keep working.
        public Task LoadGroupsAsync() => _home?.LoadGroupsAsync() ?? Task.CompletedTask;

        public Task UpdateGroupItemAsync(string jsonFilePath) =>
            _home?.UpdateGroupItemAsync(jsonFilePath) ?? Task.CompletedTask;

        private void EnsureConfigFileExists() {
            string path = JsonConfigHelper.GetDefaultConfigPath();
            if (!File.Exists(path))
                File.WriteAllText(path, "{}");
        }

        public void ShowEdit(int groupId, bool fromHome = false) {
            if (ContentFrame.Content is EditGroupPage page)
                _ = page.ReloadAsync(groupId, fromHome);
            else if (fromHome)   // window already showing (or Edit/Add button): slide in from the right
                ContentFrame.Navigate(
                    typeof(EditGroupPage),
                    new EditGroupPage.EditGroupNavArgs(this, groupId, fromHome),
                    new Microsoft.UI.Xaml.Media.Animation.SlideNavigationTransitionInfo {
                        Effect = Microsoft.UI.Xaml.Media.Animation.SlideNavigationTransitionEffect.FromRight
                    });
            else                 // window was hidden (jumplist): default transition, same as the other pages
                ContentFrame.Navigate(typeof(EditGroupPage), new EditGroupPage.EditGroupNavArgs(this, groupId, fromHome));
        }

        public void CloseEditWindow() {
            _ = HideWindowAsync();   // hide like the X button does; Close() would destroy the window and exit the app
            ShowHome();              // so reopening the window lands on Home, not a stale edit page
        }
        private void SubclassWindow() {
            _subclassProc = new NativeMethods.SubclassProc(SubclassProc);
            NativeMethods.SetWindowSubclass(_hwnd, _subclassProc, SUBCLASS_ID, IntPtr.Zero);
        }
        private const uint WM_ENDSESSION = 0x0016;
        private IntPtr SubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, IntPtr uIdSubclass, IntPtr dwRefData) {
            // wParam != 0: the session is really ending (it is 0 when a shutdown was cancelled after the query)
            if (msg == WM_ENDSESSION && wParam != IntPtr.Zero) {
                try { ExtensionManager.Shutdown(); } catch { }
            }
            if (msg == NativeMethods.WM_COPYDATA) {
                try {
                    NativeMethods.COPYDATASTRUCT cds = (NativeMethods.COPYDATASTRUCT)Marshal.PtrToStructure(
                        lParam, typeof(NativeMethods.COPYDATASTRUCT));
                    if (cds.dwData == (IntPtr)100) {
                        string command = Marshal.PtrToStringUni(cds.lpData);
                        if (command == "__SHOW_MAIN__") {
                            DispatcherQueue.TryEnqueue(() => {
                                bool wasVisible = this.AppWindow.IsVisible;   // read before restoring
                                if (!wasVisible) PrepareHomeEntrance();
                                ShowKeepingState();
                                NativeMethods.SetForegroundWindow(_hwnd);
                                this.AppWindow.IsShownInSwitchers = true;
                                if (!wasVisible)
                                    DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, PlayHomeEntrance);
                            });
                            return (IntPtr)1;
                        }
                        const string showEdit = "__SHOW_EDIT__|";
                        if (command != null && command.StartsWith(showEdit)
                            && int.TryParse(command.Substring(showEdit.Length), out int editGroupId)) {
                            DispatcherQueue.TryEnqueue(() => {
                                bool wasVisible = this.AppWindow.IsVisible;   // read before restoring
                                void showWindow() {
                                    ShowKeepingState();
                                    NativeMethods.SetForegroundWindow(_hwnd);
                                    this.AppWindow.IsShownInSwitchers = true;
                                }
                                // Window already showing: Cancel/Save return to Home. Hidden: they close it.
                                if (wasVisible) {
                                    showWindow();
                                    ShowEdit(editGroupId, fromHome: true);
                                }
                                else {
                                    ShowEdit(editGroupId, fromHome: false);   // navigate while hidden so Home never flashes
                                    DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, showWindow);
                                }
                            });
                            return (IntPtr)1;
                        }
                        if (command == "__CLEAR_CACHE__") {
                            IconCache.Clear();
                            return (IntPtr)1;
                        }
                        if (command == "__IMPORT_BACKUP__") {
                            DispatcherQueue.TryEnqueue(() => {
                                ShowKeepingState();
                                NativeMethods.SetForegroundWindow(_hwnd);
                                this.AppWindow.IsShownInSwitchers = true;
                                // Low: the window needs its XamlRoot before the progress dialog can show
                                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
                                    async () => await Backup.ImportBackupAsync());
                            });
                            return (IntPtr)1;
                        }
                        const string showPage = "__SHOW_PAGE__|";
                        if (command != null && command.StartsWith(showPage)) {
                            string page = command.Substring(showPage.Length);
                            DispatcherQueue.TryEnqueue(() => RevealPage(page));
                            return (IntPtr)1;
                        }
                    }
                }
                catch (Exception ex) {
                    Debug.WriteLine($"MainWindow SubclassProc error: {ex.Message}");
                }
            }
            return NativeMethods.DefSubclassProc(hWnd, msg, wParam, lParam);
        }
        // Shows the main window on a page, whether it is hidden (slide-up entrance) or already visible.
        private void RevealPage(string page) {
            bool wasVisible = this.AppWindow.IsVisible;   // read before restoring
            if (wasVisible) {
                ShowPage(page);
                ShowMainNow();
            }
            else {
                PreparePageEntrance(page);   // frame hidden + navigated, so no stale Home frame can show
                ShowMainNow();
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, PlayHomeEntrance);
            }
        }

        // Window re-shown from hidden onto Settings/Extensions/About: same slide-up as Home, no Frame transition.
        private void PreparePageEntrance(string page) {
            var frameVisual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(ContentFrame);
            Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.SetIsTranslationEnabled(ContentFrame, true);
            frameVisual.Opacity = 0f;     // hidden until the animation starts
            _entrancePending = true;      // makes PlayHomeEntrance animate the frame instead of calling ShowHome()
            _suppressTransition = true;   // NavigateTo uses SuppressNavigationTransitionInfo
            try { ShowPage(page); }
            finally { _suppressTransition = false; }
        }

        // SW_RESTORE also un-maximizes. Restore only a minimized window; otherwise SW_SHOW keeps the maximized/normal state.
        private void ShowKeepingState() {
            bool minimized = (this.AppWindow.Presenter as OverlappedPresenter)?.State == OverlappedPresenterState.Minimized;
            NativeMethods.ShowWindow(_hwnd, minimized ? NativeMethods.SW_RESTORE : 5 /* SW_SHOW */);
        }

        private void ShowMainNow() {
            ShowKeepingState();
            NativeMethods.SetForegroundWindow(_hwnd);
            this.AppWindow.IsShownInSwitchers = true;
        }

        private void ShowPage(string page) {
            switch (page) {
                case "settings": ShowSettings(); break;
                case "about": ShowAbout(); break;
                case "extensions":
                    foreach (var item in NavView.MenuItems)
                        if (item is NavigationViewItem nvi && (nvi.Tag as string) == "extensions") {
                            NavView.SelectedItem = nvi;
                            break;
                        }
                    break;
            }
        }
        private async Task CheckForUpdatesOnStartupAsync() {
            try {
                await Task.Delay(2000);
                var settings = await SettingsHelper.LoadSettingsAsync();
                if (!settings.CheckForUpdatesOnStartup) return;
                _ = ExtensionUpdateChecker.CheckAllAsync();   // fills the badge on the Extensions item; runs in the background

                var updateInfo = await UpdateChecker.CheckForUpdatesAsync();
                if (updateInfo.UpdateAvailable)
                    await ShowUpdateDialogAsync(updateInfo, this, () => this);
            }
            catch (Exception ex) {
                Debug.WriteLine($"Error checking for updates on startup: {ex.Message}");
            }
        }

        // Static so a silent start can show the prompt without creating MainWindow; getWindow is only called if it is needed.
        internal static async Task ShowUpdateDialogAsync(UpdateChecker.UpdateInfo updateInfo, MainWindow? owner, Func<MainWindow> getWindow) {
            try {
                const string hero = @"
<StackPanel xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
            xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'
            Spacing='10' HorizontalAlignment='Center' Padding='0,5,0,5'>
    <Grid Width='64' Height='64' HorizontalAlignment='Center'>
        <Ellipse Fill='{ThemeResource AccentFillColorDefaultBrush}' Opacity='0.18'/>
        <FontIcon Glyph='&#xE896;' FontSize='28' Foreground='{ThemeResource AccentTextFillColorPrimaryBrush}'/>
    </Grid>
    <TextBlock x:Name='HeroTitle' FontSize='18' FontWeight='SemiBold' HorizontalAlignment='Center'/>
    <TextBlock x:Name='HeroDesc'
               FontSize='12' Opacity='0.7' TextAlignment='Center' TextWrapping='Wrap' HorizontalAlignment='Center'/>
    <StackPanel Orientation='Horizontal' Spacing='8' HorizontalAlignment='Center' Margin='0,4,0,0'>
        <Border CornerRadius='12' Padding='10,3' Background='{ThemeResource ControlFillColorSecondaryBrush}'>
            <TextBlock x:Name='CurrentVer' FontSize='12' Opacity='0.7'/>
        </Border>
        <FontIcon Glyph='&#xE72A;' FontSize='12' Opacity='0.6' VerticalAlignment='Center'/>
        <Border CornerRadius='12' Padding='10,3' Background='{ThemeResource AccentFillColorDefaultBrush}'>
            <TextBlock x:Name='LatestVer' FontSize='12' FontWeight='SemiBold'
                       Foreground='{ThemeResource TextOnAccentFillColorPrimaryBrush}'/>
        </Border>
    </StackPanel>
</StackPanel>";

                var content = (StackPanel)Microsoft.UI.Xaml.Markup.XamlReader.Load(hero);
                ((TextBlock)content.FindName("HeroTitle")).Text = Loc.T("UpdateHeroTitle");
                ((TextBlock)content.FindName("HeroDesc")).Text = Loc.T("UpdateHeroDesc");
                ((TextBlock)content.FindName("CurrentVer")).Text = updateInfo.CurrentVersion?.ToString() ?? "";
                ((TextBlock)content.FindName("LatestVer")).Text = updateInfo.LatestVersion?.ToString() ?? "";

                // Visible window: ContentDialog. Hidden (--silent start): its own DialogWindow, so the prompt is not lost.
                bool download = await DialogService.ShowAsync(
                    owner, Loc.T("DialogUpdateAvailableTitle"), content, Loc.T("DialogMaybeLater"), Loc.T("DialogUpdateNow"), card: false);

                if (download) {
                    if (!UpdateChecker.CanSelfUpdate || updateInfo.DownloadUrl.Length == 0) {
                        UpdateChecker.OpenReleasesPage(updateInfo.DownloadUrl.Length > 0 ? updateInfo.DownloadUrl : updateInfo.ReleaseUrl);
                    }
                    else {
                        _ = UpdateChecker.StartDownloadAsync(updateInfo);   // sets IsDownloading before About loads
                        getWindow().RevealPage("about");   // also brings the window up if the prompt came from a hidden start
                    }
                }
            }
            catch (Exception ex) {
                Debug.WriteLine($"Error showing update dialog: {ex.Message}");
            }
        }

        private void SetWindowIcon() {
            try {
                IntPtr hWnd = WindowNative.GetWindowHandle(this);
                var iconPath = Path.Combine(AppContext.BaseDirectory, "AppGroup.ico");
                if (File.Exists(iconPath)) {
                    IntPtr hIcon = NativeMethods.LoadIcon(iconPath);
                    if (hIcon != IntPtr.Zero) {
                        NativeMethods.SendMessage(hWnd, NativeMethods.WM_SETICON, NativeMethods.ICON_SMALL, hIcon);
                        NativeMethods.SendMessage(hWnd, NativeMethods.WM_SETICON, NativeMethods.ICON_BIG, hIcon);
                    }
                }
            }
            catch (Exception ex) {
                Debug.WriteLine($"Failed to set window icon: {ex.Message}");
            }
        }

        private bool _suppressTransition;

        private void NavigateTo(Type target) {
            if (_suppressTransition)
                ContentFrame.Navigate(target, this, new Microsoft.UI.Xaml.Media.Animation.SuppressNavigationTransitionInfo());
            else if (target == typeof(HomePage) && ContentFrame.Content is EditGroupPage)
                ContentFrame.Navigate(target, this, new Microsoft.UI.Xaml.Media.Animation.SlideNavigationTransitionInfo {
                    Effect = Microsoft.UI.Xaml.Media.Animation.SlideNavigationTransitionEffect.FromLeft
                });
            else
                ContentFrame.Navigate(target, this);
        }

        private async void AppWindow_Closing(AppWindow sender, AppWindowClosingEventArgs args) {
            args.Cancel = true;
            await HideWindowAsync();
            if (ContentFrame.CurrentSourcePageType != typeof(HomePage)) {
                _suppressTransition = true;
                try { ShowHome(); }
                finally { _suppressTransition = false; }
            }
        }

        private async Task HideWindowAsync() {
            try {
                var popups = VisualTreeHelper.GetOpenPopupsForXamlRoot(this.Content.XamlRoot);
                foreach (var popup in popups) {
                    if (popup.Child is ContentDialog dialog) dialog.Hide();
                }
            }
            catch { }

            _windowCloseCts.Cancel();
            _windowCloseCts = new CancellationTokenSource();

            NativeMethods.GetCursorPos(out NativeMethods.POINT cursorPos);
            int screenWidth = NativeMethods.GetSystemMetrics(0);
            NativeMethods.SetCursorPos(screenWidth - 1, cursorPos.Y);

            this.Hide();
            await Task.Delay(10);

            NativeMethods.SetCursorPos(cursorPos.X, cursorPos.Y);
            this.AppWindow.IsShownInSwitchers = false;
        }
        private void SafeModeRestart_Click(object sender, RoutedEventArgs e) => ExtensionsPage.RestartApp();
        private bool _revertingNav;   // true while we put the nav selection back after "Stay"

        // True when leaving is fine: not on the edit page, nothing in it, or the user chose Leave.
        private async Task<bool> ConfirmLeaveEditAsync() {
            if (ContentFrame.Content is not EditGroupPage page || !page.HasUnsavedItems) return true;
            return await CustomDialog.ConfirmAsync(this.Content.XamlRoot, Loc.T("DialogUnsavedChangesTitle"),
                Loc.T("DialogUnsavedChangesBody"), Loc.T("DialogLeave"), Loc.T("DialogStay"));
        }

        private void BringEditWindowToFront(IntPtr hWnd) {
            try {
                if (hWnd != IntPtr.Zero) {
                    NativeMethods.SetForegroundWindow(hWnd);
                    NativeMethods.ShowWindow(hWnd, NativeMethods.SW_RESTORE);
                }
            }
            catch (Exception ex) {
                Debug.WriteLine($"Failed to bring window to front: {ex.Message}");
            }
        }
    }
}