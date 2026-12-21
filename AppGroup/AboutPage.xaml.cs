using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.VisualBasic;
using System;
using System.Diagnostics;
using System.Threading.Tasks;

namespace AppGroup {
    public sealed partial class AboutPage : Page {
        private bool _isCheckingForUpdates;
        private UpdateChecker.UpdateInfo _update;   // non-null once an update is known
        private bool _isLoading = true;   // blocks Toggled while the saved value is applied
        public AboutPage() {
            this.InitializeComponent();
            VersionText.Text = Loc.T("AboutVersion", UpdateChecker.GetCurrentVersion());
            Loaded += async (_, _) => {
                UpdateChecker.Changed += OnStateChanged;
                UpdateChecker.DownloadChanged += OnStateChanged;
                Refresh();
                await LoadStartupToggleAsync();
            };
            Unloaded += (_, _) => {
                UpdateChecker.Changed -= OnStateChanged;
                UpdateChecker.DownloadChanged -= OnStateChanged;
            };
        }

        private void OnStateChanged() => DispatcherQueue.TryEnqueue(Refresh);   // both events can fire off the UI thread
        private async Task LoadStartupToggleAsync() {
            var s = await SettingsHelper.LoadSettingsAsync();
            _isLoading = true;
            CheckUpdatesToggle.IsOn = s.CheckForUpdatesOnStartup;
            _isLoading = false;
        }

        private async void CheckUpdatesToggle_Toggled(object sender, RoutedEventArgs e) {
            if (_isLoading) return;
            try {
                var s = await SettingsHelper.LoadSettingsAsync();   // load fresh so no other setting is overwritten
                s.CheckForUpdatesOnStartup = CheckUpdatesToggle.IsOn;
                await SettingsHelper.SaveSettingsAsync(s);
            }
            catch (Exception ex) {
                Debug.WriteLine($"Error saving update-check setting: {ex.Message}");
                _isLoading = true;
                CheckUpdatesToggle.IsOn = !CheckUpdatesToggle.IsOn;   // revert, as the Settings page did
                _isLoading = false;
            }
        }
        private void Refresh() {
            if (UpdateChecker.LastResult is { UpdateAvailable: true } known) _update = known;

            bool downloading = UpdateChecker.IsDownloading;
            UpdateButton.Visibility = downloading ? Visibility.Collapsed : Visibility.Visible;
            DownloadText.Visibility = downloading ? Visibility.Visible : Visibility.Collapsed;
            if (downloading)
                DownloadText.Text = UpdateChecker.DownloadPercent > 0
                    ? Loc.T("AboutDownloadingPercent", UpdateChecker.DownloadPercent) : Loc.T("AboutDownloading");

            if (_update != null) {
                UpdateButton.Content = Loc.T("AboutDownload");
                UpdateButton.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
                UpdateButton.IsEnabled = true;
                if (!downloading && UpdateChecker.DownloadError != null)
                    ShowInfo(InfoBarSeverity.Error, Loc.T("AboutDownloadFailed"), UpdateChecker.DownloadError);
                else
                    ShowInfo(InfoBarSeverity.Success, Loc.T("AboutUpdateAvailable"),
                        Loc.T("AboutUpdateAvailableDesc", _update.LatestVersion, _update.CurrentVersion));
            }
            else if (!_isCheckingForUpdates) {
                UpdateButton.Content = Loc.T("AboutCheckForUpdates");
                UpdateButton.ClearValue(FrameworkElement.StyleProperty);   // back to the default look
                UpdateButton.IsEnabled = true;
            }
        }

        private void ShowInfo(InfoBarSeverity severity, string title, string message) {
            UpdateInfoBar.Severity = severity;
            UpdateInfoBar.Title = title;
            UpdateInfoBar.Message = message;
            UpdateInfoBar.IsOpen = true;
        }

        private async void UpdateButton_Click(object sender, RoutedEventArgs e) {
            if (_update != null) {   // the button is "Download"
                Download();
                return;
            }
            if (_isCheckingForUpdates) return;

            _isCheckingForUpdates = true;
            UpdateButton.IsEnabled = false;
            UpdateButton.Content = Loc.T("AboutChecking");
            UpdateInfoBar.IsOpen = false;

            try {
                var info = await UpdateChecker.CheckForUpdatesAsync();

                if (!string.IsNullOrEmpty(info.ErrorMessage))
                    ShowInfo(InfoBarSeverity.Error, Loc.T("AboutUpdateCheckFailed"), info.ErrorMessage);
                else if (!info.UpdateAvailable)
                    ShowInfo(InfoBarSeverity.Informational, Loc.T("AboutUpToDate"), Loc.T("AboutLatestVersion", info.CurrentVersion));
                // update found: Refresh below picks it up from LastResult
            }
            catch (Exception ex) {
                Debug.WriteLine($"Error checking for updates: {ex}");
                ShowInfo(InfoBarSeverity.Error, Loc.T("AboutUpdateCheckFailed"), Loc.T("AboutUpdateCheckError"));
            }
            finally {
                _isCheckingForUpdates = false;
                Refresh();
            }
        }

        private void Download() {
            // Portable copies (or no matching installer): open the file/release in the browser as before.
            if (!UpdateChecker.CanSelfUpdate || _update.DownloadUrl.Length == 0) {
                UpdateChecker.OpenReleasesPage(_update.DownloadUrl.Length > 0 ? _update.DownloadUrl : _update.ReleaseUrl);
                return;
            }
            _ = UpdateChecker.StartDownloadAsync(_update);   // DownloadChanged then drives Refresh
        }
    }
}