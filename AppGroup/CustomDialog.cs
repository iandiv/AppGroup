using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media.Imaging;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Media;

namespace AppGroup {
    // Shared look for small dialogs: rounded panel, header with title + X, a card, Cancel/Confirm buttons.
    internal static class CustomDialog {
        // What the dialog shows after onConfirm finishes. Tone: "success", "critical", "caution" or "accent".
        // ActionText/OnAction add an action button (e.g. "Restart") next to a "Later" button; OnAction
        // runs after the dialog has closed, only if that button was clicked.
        public sealed record DialogOutcome(string Title, string Message, string Glyph = "\uE73E",
                                     string Tone = "success", string ImagePath = null,
                                     string ActionText = null, Action OnAction = null, string Description = null,
                                     string IconGlyph = null);
        // WinUI allows only one ContentDialog open per window. A second ShowAsync would throw, so dialogs queue here
        // and the next one opens when the current one closes.
        private static readonly SemaphoreSlim _dialogGate = new(1, 1);

        private const string Shell = @"
<StackPanel xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
            xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'
            x:Name='ShellRoot'
            Spacing='10' Width='400' CornerRadius='5' VerticalAlignment='Center'
            Background='{ThemeResource LayerOnMicaBaseAltFillColorSecondaryBrush}'>
    <Grid Padding='10,0,5,0'>
        <Grid.ColumnDefinitions>
            <ColumnDefinition Width='*'/>
            <ColumnDefinition Width='Auto'/>
        </Grid.ColumnDefinitions>
       <StackPanel VerticalAlignment='Center'>
    <TextBlock x:Name='TitleText' FontSize='20' FontWeight='SemiBold' Margin='10' TextWrapping='Wrap'/>
    <TextBlock x:Name='SubtitleText' FontSize='12' Opacity='0.7' Margin='10,-11,10,8'
               TextWrapping='Wrap' Visibility='Collapsed'/>
</StackPanel>
        <Button x:Name='CloseButton' Grid.Column='1' Background='Transparent' Height='35'
                BorderThickness='0' HorizontalAlignment='Right'>
            <FontIcon Glyph='&#xE711;' FontSize='15'/>
        </Button>
    </Grid>
    <StackPanel x:Name='BodyPanel' Padding='15,0,15,15'>
        <Border x:Name='CardHost' CornerRadius='5' Padding='10' BorderThickness='1'
                Background='{ThemeResource CardBackgroundFillColorDefault}'
                BorderBrush='{ThemeResource CardStrokeColorDefaultBrush}'/>
        <StackPanel x:Name='Buttons' Margin='0,30,0,0' Orientation='Horizontal' Spacing='8' HorizontalAlignment='Right'>
            <Button x:Name='CancelButton' MinWidth='90' Style='{StaticResource DefaultButtonStyle}'/>
            <Button x:Name='ConfirmButton' MinWidth='90' Style='{StaticResource AccentButtonStyle}'/>
        </StackPanel>
    </StackPanel>
</StackPanel>";

        // Hero body: icon circle, headline, optional subtitle, optional version pills (from -> to, or just to).
        // tone: "accent", "success", "critical" or "caution".
        public static UIElement Hero(string glyph, string tone, string headline, string subtitle = null,
                              string pillFrom = null, string pillTo = null, string imagePath = null,
                              string iconGlyph = null) {
            string brush = tone switch {
                "success" => "SystemFillColorSuccessBrush",
                "critical" => "SystemFillColorCriticalBrush",
                "caution" => "SystemFillColorCautionBrush",
                _ => "AccentTextFillColorPrimaryBrush"
            };
            string fill = tone == "accent" ? "AccentFillColorDefaultBrush" : brush;

            string xaml = @"
<StackPanel xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
            xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'
            Spacing='10' HorizontalAlignment='Center' Padding='0,5,0,5'>
   <Grid x:Name='IconHost' Width='64' Height='64' HorizontalAlignment='Center'>
        <Ellipse Fill='{ThemeResource $FILL$}' Opacity='0.18'/>
        <FontIcon x:Name='Icon' FontSize='28' Foreground='{ThemeResource $ICON$}'/>
    </Grid>
    <TextBlock x:Name='Head' FontSize='18' FontWeight='SemiBold' HorizontalAlignment='Center'
               TextAlignment='Center' TextWrapping='Wrap'/>
    <TextBlock x:Name='Sub' FontSize='12' Opacity='0.7' TextAlignment='Center'
               TextWrapping='Wrap' HorizontalAlignment='Center'/>
    <StackPanel x:Name='Pills' Orientation='Horizontal' Spacing='8' HorizontalAlignment='Center' Margin='0,4,0,0'>
        <Border x:Name='FromPill' CornerRadius='12' Padding='10,3' Background='{ThemeResource ControlFillColorSecondaryBrush}'>
            <TextBlock x:Name='FromText' FontSize='12' Opacity='0.7'/>
        </Border>
        <FontIcon x:Name='Arrow' Glyph='&#xE72A;' FontSize='12' Opacity='0.6' VerticalAlignment='Center'/>
        <Border CornerRadius='12' Padding='10,3' Background='{ThemeResource AccentFillColorDefaultBrush}'>
            <TextBlock x:Name='ToText' FontSize='12' FontWeight='SemiBold'
                       Foreground='{ThemeResource TextOnAccentFillColorPrimaryBrush}'/>
        </Border>
    </StackPanel>
</StackPanel>".Replace("$FILL$", fill).Replace("$ICON$", brush);

            var root = (StackPanel)XamlReader.Load(xaml);
            ((FontIcon)root.FindName("Icon")).Glyph = glyph;
            ((TextBlock)root.FindName("Head")).Text = headline;

            var sub = (TextBlock)root.FindName("Sub");
            sub.Text = subtitle ?? "";
            sub.Visibility = string.IsNullOrEmpty(subtitle) ? Visibility.Collapsed : Visibility.Visible;

            var pills = (FrameworkElement)root.FindName("Pills");
            pills.Visibility = string.IsNullOrEmpty(pillTo) ? Visibility.Collapsed : Visibility.Visible;
            ((TextBlock)root.FindName("ToText")).Text = pillTo ?? "";
            bool from = !string.IsNullOrEmpty(pillFrom);
            ((FrameworkElement)root.FindName("FromPill")).Visibility = from ? Visibility.Visible : Visibility.Collapsed;
            ((FrameworkElement)root.FindName("Arrow")).Visibility = from ? Visibility.Visible : Visibility.Collapsed;
            ((TextBlock)root.FindName("FromText")).Text = pillFrom ?? "";
            if (!string.IsNullOrEmpty(imagePath) && File.Exists(imagePath)
       && root.FindName("IconHost") is Grid host && root.FindName("Icon") is FontIcon fontIcon) {
                fontIcon.Visibility = Visibility.Collapsed;
                host.Children.Add(new Image { Width = 40, Height = 40, Source = new BitmapImage(new Uri(imagePath)) });
            }
            else if (!string.IsNullOrEmpty(iconGlyph))
                ((FontIcon)root.FindName("Icon")).Glyph = iconGlyph;
            return root;
        }

        // Returns true only when the confirm button was clicked (Cancel and X both return false).
        // If onConfirm is given, the dialog stays open after Confirm: the buttons are replaced by a
        // progress bar, onConfirm runs, then the same dialog shows the returned outcome with an OK button.
        // If consentText is given, a checkbox with that text is shown above the buttons and Confirm stays
        // disabled until it is ticked. The checkbox is hidden once Confirm is clicked.
        public static async Task<bool> ShowAsync(XamlRoot xamlRoot, string title, UIElement content,
                                                 string cancelText, string confirmText, bool card = true,
                                                 Func<IProgress<(int Percent, string Text)>, Task<DialogOutcome>> onConfirm = null,
                                                 double width = 400, string consentText = null, double maxWidth = 0, string subtitle = null) {
            var theme = SettingsHelper.GetCurrentSettings().AppTheme switch {
                "Light" => ElementTheme.Light,
                "Dark" => ElementTheme.Dark,
                _ => ElementTheme.Default
            };

            var root = (StackPanel)XamlReader.Load(Shell);
            root.Width = width;
            var titleText = (TextBlock)root.FindName("TitleText");
            titleText.Text = title;
            // Small line under the title, owned by the host (used to say which extension opened the dialog).
            if (!string.IsNullOrEmpty(subtitle)) {
                var subText = (TextBlock)root.FindName("SubtitleText");
                subText.Text = subtitle;
                subText.Visibility = Visibility.Visible;
            }

            var host = (Border)root.FindName("CardHost");

            // Progress area: hidden until Confirm is clicked.
            ProgressBar bar = null;
            TextBlock status = null;
            StackPanel progressPanel = null;
            StackPanel body = null;   // wraps content when a progress bar is shown
            if (onConfirm != null) {
                bar = new ProgressBar { Minimum = 0, Maximum = 100 };
                status = new TextBlock {
                    Text = Loc.T("DialogPreparing"),
                    FontSize = 12,
                    Opacity = 0.7,
                    HorizontalAlignment = HorizontalAlignment.Center
                };
                progressPanel = new StackPanel { Spacing = 8, Margin = new Thickness(0, 10, 0, 0), Visibility = Visibility.Collapsed };
                progressPanel.Children.Add(status);
                progressPanel.Children.Add(bar);

                body = new StackPanel();
                body.Children.Add(content);
                body.Children.Add(progressPanel);
                host.Child = body;
            }
            else host.Child = content;

            if (!card) {   // plain body: no fill, border or card padding (5px keeps text aligned with the title)
                host.Background = null;
                host.BorderBrush = null;
                host.BorderThickness = new Thickness(0);
                host.Padding = new Thickness(5, 0, 5, 0);
            }

            var close = (Button)root.FindName("CloseButton");
            var cancel = (Button)root.FindName("CancelButton");
            var confirm = (Button)root.FindName("ConfirmButton");
            var buttons = (FrameworkElement)root.FindName("Buttons");
            cancel.Content = cancelText;
            cancel.Visibility = string.IsNullOrEmpty(cancelText) ? Visibility.Collapsed : Visibility.Visible;
            confirm.Content = confirmText;
            buttons.Visibility = string.IsNullOrEmpty(cancelText) && string.IsNullOrEmpty(confirmText)
                ? Visibility.Collapsed : Visibility.Visible;   // no button text: only the X is shown

            // Consent checkbox: sits just above the buttons; Confirm is disabled until it is ticked.
            CheckBox consent = null;
            if (!string.IsNullOrEmpty(consentText)) {
                consent = new CheckBox {
                    Content = new TextBlock { Text = consentText, TextWrapping = TextWrapping.Wrap, FontSize = 12 },
                    Margin = new Thickness(0, 12, 0, 0)
                };
                var panel = (StackPanel)root.FindName("BodyPanel");
                panel.Children.Insert(panel.Children.IndexOf(buttons), consent);
                confirm.IsEnabled = false;
                consent.Checked += (_, _) => confirm.IsEnabled = true;
                consent.Unchecked += (_, _) => confirm.IsEnabled = false;
            }

            var dialog = new ContentDialog { XamlRoot = xamlRoot, RequestedTheme = theme, Content = root, MinHeight = 0, FlowDirection = Loc.Direction };
            dialog.Resources["ContentDialogPadding"] = new Thickness(0, 0, 0, -5);
            dialog.Resources["ContentDialogMaxWidth"] = Math.Max(548.0, Math.Max(width, maxWidth));   // ContentDialog caps its width at 548 by default
            dialog.Resources["ContentDialogMinHeight"] = 0.0;   // default is ~184px; short dialogs were centered inside it

            bool confirmed = false, busy = false, done = false, runAction = false;
            Action pendingAction = null;

            close.Click += (_, _) => dialog.Hide();
            cancel.Click += (_, _) => dialog.Hide();
            confirm.Click += async (_, _) => {
                if (done) { runAction = pendingAction != null; dialog.Hide(); return; }   // OK / action button of the result view
                confirmed = true;
                if (onConfirm == null) { dialog.Hide(); return; }

                busy = true;
                close.IsEnabled = false;
                buttons.Visibility = Visibility.Collapsed;
                if (consent != null) consent.Visibility = Visibility.Collapsed;   // gone once the install is running
                progressPanel.Visibility = Visibility.Visible;

                // Created on the UI thread, so reports are posted back to it.
                var progress = new Progress<(int Percent, string Text)>(p => { bar.Value = p.Percent; status.Text = p.Text; });

                DialogOutcome outcome;
                try { outcome = await onConfirm(progress); }
                catch (Exception ex) { outcome = new DialogOutcome(Loc.T("DialogSomethingWentWrong"), ex.Message, "\uE783", "critical"); }
                busy = false;

                if (outcome == null) { dialog.Hide(); return; }

                // Swap the progress view for the result, in the same dialog.
                titleText.Text = outcome.Title;
                host.Child = Hero(outcome.Glyph, outcome.Tone, outcome.Message, outcome.Description,
                   imagePath: outcome.ImagePath, iconGlyph: outcome.IconGlyph);
                done = true;
                close.IsEnabled = true;
                if (outcome.ActionText != null) {
                    pendingAction = outcome.OnAction;
                    cancel.Content = Loc.T("DialogLater");
                    cancel.Visibility = Visibility.Visible;
                    confirm.Content = outcome.ActionText;
                }
                else {
                    cancel.Visibility = Visibility.Collapsed;
                    confirm.Content = Loc.T("DialogOK");
                }
                buttons.Visibility = Visibility.Visible;
            };
            dialog.Closing += (_, e) => { if (busy) e.Cancel = true; };   // Esc can't dismiss it mid-operation

            await _dialogGate.WaitAsync();
            try { await dialog.ShowAsync(); }
            finally { _dialogGate.Release(); }

            // Release the content so callers can show the same element again (a reused control can't have two parents)
            body?.Children.Clear();
            host.Child = null;

            if (runAction) pendingAction?.Invoke();   // the dialog is fully closed by now
            return confirmed;
        }
        // OK-only message. Long text scrolls.
        public static async Task ShowMessageAsync(XamlRoot xamlRoot, string title, string message, double width = 450) =>
            await ShowAsync(xamlRoot, title, MessageBody(message), null, Loc.T("DialogOK"), card: false, width: width);

        // Cancel / confirm question. True only when confirm is clicked.
        public static Task<bool> ConfirmAsync(XamlRoot xamlRoot, string title, string message,
                                              string confirmText, string cancelText = null, double width = 450) =>
            ShowAsync(xamlRoot, title, MessageBody(message), cancelText ?? Loc.T("DialogCancel"), confirmText, card: false, width: width);

        private static UIElement MessageBody(string message) => new ScrollViewer {
            MaxHeight = 320,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true }
        };
        // Resizes an open dialog. "content" is the element that was passed to ShowAsync.
        public static void SetWidth(DependencyObject content, double width) {
            while (content != null && content is not StackPanel { Name: "ShellRoot" })
                content = VisualTreeHelper.GetParent(content);
            if (content is StackPanel root) root.Width = width;
        }

        // Button-less "working" dialog. Hide() is safe to call more than once, or before it has opened.
        public sealed class ProgressHandle {
            internal ContentDialog Dialog;
            internal bool Opened, WantClose;
            public void Hide() {
                WantClose = true;
                if (Opened) Dialog.Hide();
            }
        }

        public static ProgressHandle ShowProgress(XamlRoot xamlRoot, string title) {
            var theme = SettingsHelper.GetCurrentSettings().AppTheme switch {
                "Light" => ElementTheme.Light,
                "Dark" => ElementTheme.Dark,
                _ => ElementTheme.Default
            };

            var root = (StackPanel)XamlReader.Load(Shell);
            ((TextBlock)root.FindName("TitleText")).Text = title;
            ((Button)root.FindName("CloseButton")).Visibility = Visibility.Collapsed;
            ((FrameworkElement)root.FindName("Buttons")).Visibility = Visibility.Collapsed;
            var host = (Border)root.FindName("CardHost");
            host.Background = null;
            host.BorderBrush = null;
            host.BorderThickness = new Thickness(0);
            host.Padding = new Thickness(5, 0, 5, 0);
            host.Child = new ProgressBar { IsIndeterminate = true };

            var dialog = new ContentDialog { XamlRoot = xamlRoot, RequestedTheme = theme, Content = root, MinHeight = 0, FlowDirection = Loc.Direction };
            dialog.Resources["ContentDialogPadding"] = new Thickness(0, 0, 0, -5);
            dialog.Resources["ContentDialogMaxWidth"] = 548.0;
            dialog.Resources["ContentDialogMinHeight"] = 0.0;

            var handle = new ProgressHandle { Dialog = dialog };
            dialog.Opened += (_, _) => { handle.Opened = true; if (handle.WantClose) dialog.Hide(); };
            dialog.Closing += (_, e) => { if (!handle.WantClose) e.Cancel = true; };   // Esc can't dismiss it

            async Task Run() {
                await _dialogGate.WaitAsync();
                try { if (!handle.WantClose) await dialog.ShowAsync(); }
                finally { _dialogGate.Release(); }
            }
            _ = Run();
            return handle;
        }

    }


}