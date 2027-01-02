using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Windows.Graphics;

namespace AppGroup {
    // Shown once on a new install. Closing it without finishing keeps the defaults.
    public sealed class SetupWindow : Window {
        [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);

        private readonly SettingsHelper.AppSettings _settings;
        private readonly Grid _root = new();
        private string _popupTheme;
        private readonly ToggleSwitch _accent, _windowSlide, _contentSlide, _startup, _tray, _grayscale, _updates, _launchAll;
        private readonly ComboBox _language = new() { MinWidth = 220 };
        private readonly StackPanel[] _pages = new StackPanel[5];
        private readonly ContentControl _host = new() {
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Top
        };
        private readonly StackPanel _step = new() { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        private readonly Border[] _dots = new Border[5];
        private readonly List<Action> _texts = new();   // re-run when the language changes
        private readonly Button _back, _next, _skip;
        private readonly Func<System.Threading.Tasks.Task> _importBackup;
        private string _theme;
        private int _index;

        public SetupWindow(SettingsHelper.AppSettings settings, Func<System.Threading.Tasks.Task> importBackup) {
            _settings = settings;
            _importBackup = importBackup;
            _theme = settings.AppTheme;
            _popupTheme = settings.PopupTheme;
            Localize(() => Title = Loc.T("SetupTitle"));

            // 1: welcome and language
            var welcome = Page(0, "SetupWelcome",
                "SetupIntro");
            Localize(() => _language.Header = Loc.T("SetupLanguage"));
            // A TextBlock, not a string: the closed ComboBox then updates along with the item.
            _language.Items.Add(new ComboBoxItem { Content = LocalizedText("SetupSystem", 14), Tag = "System" });
            foreach (var language in Loc.GetAvailableLanguages())
                _language.Items.Add(new ComboBoxItem {
                    Content = language.IsDraft ? language.Name + " (beta)" : language.Name,
                    Tag = language.Tag
                });
            _language.SelectedIndex = 0;
            foreach (ComboBoxItem item in _language.Items)
                if (string.Equals(item.Tag as string, settings.Language, StringComparison.OrdinalIgnoreCase))
                    _language.SelectedItem = item;
            _language.SelectionChanged += (_, _) => {
                Loc.SetLanguage((_language.SelectedItem as ComboBoxItem)?.Tag as string);
                foreach (var apply in _texts) apply();
            };
            welcome.Children.Add(_language);

            // 2: app theme
            var look = Page(1, "SetupTheme", "SetupThemeDesc");
            look.Children.Add(Choices(_theme, value => { _theme = value; ApplyPreviewTheme(); },
                ("Light", "SetupLight", "app_light.png"),
                ("Dark", "SetupDark", "app_dark.png"),
                ("System", "SetupSystem", "app_system.png")));

            // 3: popup
            var popup = Page(2, "SetupPopup", "SetupPopupDesc");
            popup.Children.Add(Choices(_popupTheme, value => _popupTheme = value,
                ("WindowsMode", "SetupWindowsMode", "popup_auto.png"),
                ("AppMode", "SetupAppMode", "app_system.png"),
                ("Light", "SetupLight", "popup_light.png"),
                ("Dark", "SetupDark", "popup_dark.png")));
            _accent = Toggle(popup, "SetupAccent", settings.PopupAccentBackground);
            _windowSlide = Toggle(popup, "SetupWindowSlide", settings.EnableWindowSlideAnimation);
            _contentSlide = Toggle(popup, "SetupContentSlide", settings.EnableContentSlideAnimation);

            // 4: behavior
            var behavior = Page(3, "SetupBehavior", "SetupBehaviorDesc");
            _startup = Toggle(behavior, "SetupStartup", settings.RunAtStartup);
            _tray = Toggle(behavior, "SetupTray", settings.ShowSystemTrayIcon);
            _grayscale = Toggle(behavior, "SetupGrayscale", settings.UseGrayscaleIcon);
            _updates = Toggle(behavior, "SetupUpdates", settings.CheckForUpdatesOnStartup);
            _launchAll = Toggle(behavior, "SetupLaunchAll", settings.EnableLaunchAll);

            // 5: finish
            var done = Page(4, "SetupDone",
                "SetupDoneDesc");
            var import = new Button { Style = DefaultButton };
            Localize(() => import.Content = Loc.T("SetupImport"));
            import.Click += async (_, _) => {
                await FinishAsync();
                await _importBackup();   // runs in the main window, after this one closes
            };
            done.Children.Add(import);
            var star = new HyperlinkButton { NavigateUri = new Uri("https://github.com/iandiv/AppGroup") };
            Localize(() => star.Content = Loc.T("SetupStar"));
            done.Children.Add(star);

            // title bar, page, footer
            var titleBar = new Grid { Height = 40, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
            var caption = LocalizedText("SetupTitle", 12);
            caption.Margin = new Thickness(16, 0, 0, 0);
            caption.VerticalAlignment = VerticalAlignment.Center;
            titleBar.Children.Add(caption);

            var footer = new Grid { Margin = new Thickness(28, 12, 28, 20), ColumnSpacing = 8 };
            foreach (var width in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto })
                footer.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
            _skip = new Button { Style = DefaultButton };
            _back = new Button { Style = DefaultButton };
            _next = new Button { Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
            foreach (var button in new[] { _skip, _back, _next }) {
                button.MinWidth = 100;
                button.Height = 32;
                button.Padding = new Thickness(12, 0, 12, 0);
                button.VerticalAlignment = VerticalAlignment.Center;
                button.VerticalContentAlignment = VerticalAlignment.Center;
            }
            Localize(() => {
                _skip.Content = Loc.T("SetupSkip");
                _back.Content = Loc.T("SetupBack");
                _next.Content = NextLabel;
            });
            _skip.Click += (_, _) => Close();
            _back.Click += (_, _) => ShowPage(_index - 1);
            _next.Click += async (_, _) => {
                if (_index < _pages.Length - 1) ShowPage(_index + 1);
                else await FinishAsync();
            };
            _step.HorizontalAlignment = HorizontalAlignment.Center;
            for (int i = 0; i < _dots.Length; i++)
                _step.Children.Add(_dots[i] = new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4) });
            int column = 0;
            foreach (FrameworkElement element in new FrameworkElement[] { _skip, _step, _back, _next }) {
                Grid.SetColumn(element, column++);
                footer.Children.Add(element);
            }
            // Center the dots on the whole footer, so showing or hiding a button does not move them.
            Grid.SetColumn(_step, 0);
            Grid.SetColumnSpan(_step, footer.ColumnDefinitions.Count);

            _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _root.RowDefinitions.Add(new RowDefinition());
            _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var scroll = new ScrollViewer { Content = _host };
            Grid.SetRow(scroll, 1);
            Grid.SetRow(footer, 2);
            _root.Children.Add(titleBar);
            _root.Children.Add(scroll);
            _root.Children.Add(footer);
            Content = _root;
            ExtendsContentIntoTitleBar = true;
            SetTitleBar(titleBar);
            SystemBackdrop = new MicaBackdrop();
            NativeMica.Apply(this, _root);
            Loc.FollowDirection(_root);
            ShowPage(0);
            ApplyPreviewTheme();

            double scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
            var area = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(
                AppWindow.Id, Microsoft.UI.Windowing.DisplayAreaFallback.Nearest).WorkArea;
            int windowWidth = Math.Min((int)(720 * scale), area.Width);
            int windowHeight = Math.Min((int)(680 * scale), area.Height);
            AppWindow.MoveAndResize(new RectInt32(
                area.X + (area.Width - windowWidth) / 2, area.Y + (area.Height - windowHeight) / 2, windowWidth, windowHeight));
            Closed += OnClosed;
        }

        private void Localize(Action apply) {
            apply();
            _texts.Add(apply);
        }

        private TextBlock LocalizedText(string key, double size) {
            var block = Text("", size);
            Localize(() => block.Text = Loc.T(key));
            return block;
        }

        private string NextLabel => Loc.T(_index == _pages.Length - 1 ? "SetupFinish" : "SetupNext");

        private StackPanel Page(int index, string headingKey, string descriptionKey) {
            var page = new StackPanel { Spacing = 10, Margin = new Thickness(32, 4, 32, 12) };
            page.Children.Add(Picture($"hero{index + 1}.png", 160, 8));
            var title = LocalizedText(headingKey, 28);
            title.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            title.Margin = new Thickness(0, 8, 0, 0);
            page.Children.Add(title);
            var sub = LocalizedText(descriptionKey, 14);
            sub.Opacity = 0.7;
            page.Children.Add(sub);
            return _pages[index] = page;
        }

        private void ShowPage(int index) {
            _host.ContentTransitions = new TransitionCollection {
                new ContentThemeTransition { HorizontalOffset = index >= _index ? 80 : -80, VerticalOffset = 0 } };
            _index = index;
            _host.Content = _pages[index];
            (_host.Parent as ScrollViewer)?.ChangeView(null, 0, null, true);
            bool last = index == _pages.Length - 1;
            _back.Visibility = index > 0 ? Visibility.Visible : Visibility.Collapsed;
            _skip.Visibility = last ? Visibility.Collapsed : Visibility.Visible;
            _next.Content = NextLabel;
            for (int i = 0; i < _dots.Length; i++) {
                _dots[i].Background = i == index ? Accent : Tint(0x60);
                AnimateWidth(_dots[i], i == index ? 22 : 8);
            }
        }

        private static void AnimateWidth(FrameworkElement element, double width) {
            var animation = new DoubleAnimation {
                To = width,
                Duration = TimeSpan.FromMilliseconds(250),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                EnableDependentAnimation = true   // Width affects layout, so WinUI skips it without this
            };
            Storyboard.SetTarget(animation, element);
            Storyboard.SetTargetProperty(animation, "Width");
            var storyboard = new Storyboard();
            storyboard.Children.Add(animation);
            storyboard.Begin();
        }

        private async System.Threading.Tasks.Task FinishAsync() {
            _root.IsHitTestVisible = false;
            await SaveAsync();
            Close();
        }

        private async void OnClosed(object sender, WindowEventArgs args) {
            if (_settings.SetupCompleted) return;
            Loc.SetLanguage(_settings.Language);   // skipped: drop the previewed language
            _settings.SetupCompleted = true;   // skipped: do not ask again
            await SettingsHelper.SaveSettingsAsync(_settings);
        }

        private async System.Threading.Tasks.Task SaveAsync() {
            _settings.AppTheme = _theme;
            _settings.PopupTheme = _popupTheme;
            _settings.PopupAccentBackground = _accent.IsOn;
            _settings.RunAtStartup = _startup.IsOn;
            _settings.ShowSystemTrayIcon = _tray.IsOn;
            _settings.CheckForUpdatesOnStartup = _updates.IsOn;
            _settings.EnableWindowSlideAnimation = _windowSlide.IsOn;
            _settings.EnableContentSlideAnimation = _contentSlide.IsOn;
            _settings.UseGrayscaleIcon = _grayscale.IsOn;
            _settings.EnableLaunchAll = _launchAll.IsOn;
            string language = (_language.SelectedItem as ComboBoxItem)?.Tag as string ?? "System";
            bool languageChanged = language != _settings.Language;
            _settings.Language = language;
            _settings.SetupCompleted = true;
            await SettingsHelper.SaveSettingsAsync(_settings);

            try {
                if (_settings.RunAtStartup) SettingsHelper.AddToStartup();
                else SettingsHelper.RemoveFromStartup();
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Setup startup: {ex.Message}"); }

            if (Application.Current is App app) {
                app.HideSystemTray();   // recreate it so the grayscale choice applies
                if (_settings.ShowSystemTrayIcon) app.ShowSystemTray();
                app.ApplyTheme(App.ThemeFromSetting(_theme));
            }

            if (!languageChanged) return;
            try {
                Loc.SetLanguage(language);
                foreach (string file in Directory.EnumerateFiles(AppPaths.BaseDataPath, "jl_*")) File.Delete(file);
                Program.SyncGroupJumpLists();
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Setup language: {ex.Message}"); }
        }

        // Translucent neutrals read well in both themes, including while the preview theme changes.
        private static SolidColorBrush Tint(byte alpha) => new(Windows.UI.Color.FromArgb(alpha, 128, 128, 128));
        private static Style DefaultButton => (Style)Application.Current.Resources["DefaultButtonStyle"];
        private static Brush Accent => (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"];

        private static Border Picture(string name, double height, double radius) => new() {
            Height = height,
            CornerRadius = new CornerRadius(radius),
            Background = new ImageBrush { ImageSource = Load(name), Stretch = Stretch.UniformToFill }
        };

        // A row of picture cards; the selected one gets an accent border.
        private Grid Choices(string selected, Action<string> pick, params (string Tag, string Key, string Image)[] options) {
            var row = new Grid { ColumnSpacing = 10 };
            foreach (var option in options) {
                var picture = Picture(option.Image, 84, 5);
                var label = LocalizedText(option.Key, 13);
                label.HorizontalAlignment = HorizontalAlignment.Center;
                var content = new StackPanel { Spacing = 8 };
                content.Children.Add(picture);
                content.Children.Add(label);
                var frame = new Border {
                    Child = content,
                    Padding = new Thickness(8),
                    CornerRadius = new CornerRadius(8),
                    BorderThickness = new Thickness(2),
                    Background = Tint(0x18)
                };
                var button = new Button {
                    Style = DefaultButton,
                    Content = frame,
                    Padding = new Thickness(0),
                    BorderThickness = new Thickness(0),
                    CornerRadius = new CornerRadius(8),
                    Background = Tint(0),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch
                };
                Localize(() => Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, Loc.T(option.Key)));
                void Refresh(string current) => frame.BorderBrush = current == option.Tag ? Accent : Tint(0x30);
                Refresh(selected);
                button.Click += (_, _) => {
                    pick(option.Tag);
                    for (int i = 0; i < row.Children.Count; i++)
                        ((Border)((Button)row.Children[i]).Content).BorderBrush = i == row.Children.IndexOf(button) ? Accent : Tint(0x30);
                };
                Grid.SetColumn(button, row.ColumnDefinitions.Count);
                row.ColumnDefinitions.Add(new ColumnDefinition());
                row.Children.Add(button);
            }
            return row;
        }

        private void ApplyPreviewTheme() {
            _root.RequestedTheme = App.ThemeFromSetting(_theme);
            ThemeHelper.ApplyTitleBarColors(this);
        }

        private static BitmapImage Load(string name) =>
            new(new Uri(Path.Combine(AppContext.BaseDirectory, "Assets", "Setup", name)));

        private ToggleSwitch Toggle(StackPanel page, string key, bool isOn) {
            var toggle = new ToggleSwitch { IsOn = isOn };
            toggle.MinWidth = 0;
            toggle.OnContent = "";
            toggle.OffContent = "";
            Localize(() => Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(toggle, Loc.T(key)));
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var label = LocalizedText(key, 14);
            label.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(toggle, 1);
            row.Children.Add(label);
            row.Children.Add(toggle);
            page.Children.Add(new Border {
                Child = row,
                Padding = new Thickness(16, 6, 6, 6),
                CornerRadius = new CornerRadius(5),
                Background = Tint(0x18),
                BorderBrush = Tint(0x30),
                BorderThickness = new Thickness(1)
            });
            return toggle;
        }

        private static TextBlock Text(string text, double size) =>
            new() { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap };
    }
}