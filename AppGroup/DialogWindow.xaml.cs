using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Windows.Graphics;
using Windows.System;

namespace AppGroup {
    // A small window with the same look as CustomDialog (title + X, body, Cancel/Confirm).
    // It does not need MainWindow or a XamlRoot, so it can be shown while the app runs hidden (--silent).
    // ShowDialogAsync returns true only when the confirm button was clicked (Cancel, X, Esc and Alt+F4 return false).
    public sealed partial class DialogWindow : Window {
        private const double DialogWidth = 400;      // DIPs, same as CustomDialog's default (minimum width)
        private const double MaxDialogWidth = 560;   // a long title widens the window up to this, then it wraps
        private double _width = DialogWidth;
        private readonly TaskCompletionSource<bool> _tcs = new();
        private readonly WindowHelper _windowHelper;
        private readonly IntPtr _hwnd;
        private bool _sized;

        // Plain message with an OK button (used for errors). Shown with a critical Hero like the other dialogs.
        public DialogWindow(string title, string message)
            : this(title, CustomDialog.Hero("\uE783", "critical", message), null, Loc.T("DialogOK"), card: false) { }

        // body: any element, e.g. CustomDialog.Hero(...). cancelText/confirmText: null or empty hides that button.
        public DialogWindow(string title, UIElement body, string? cancelText, string? confirmText, bool card = false) {
            InitializeComponent();
            Loc.FollowDirection(Root);
            this.Title = title;

            Root.RequestedTheme = SettingsHelper.GetCurrentSettings().AppTheme switch {
                "Light" => ElementTheme.Light,
                "Dark" => ElementTheme.Dark,
                _ => ElementTheme.Default
            };

            TitleText.Text = title;
            // Keep the title on one line: widen the window to fit it (header = title + X button), within limits.
            HeaderGrid.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            _width = Math.Min(MaxDialogWidth, Math.Max(DialogWidth, Math.Ceiling(HeaderGrid.DesiredSize.Width) + 8));
            CardHost.Child = body;
            if (!card) {   // same as CustomDialog: plain body, no fill or border
                CardHost.Background = null;
                CardHost.BorderBrush = null;
                CardHost.BorderThickness = new Thickness(0);
                CardHost.Padding = new Thickness(5, 0, 5, 0);
            }

            CancelButton.Content = cancelText;
            CancelButton.Visibility = string.IsNullOrEmpty(cancelText) ? Visibility.Collapsed : Visibility.Visible;
            ConfirmButton.Content = confirmText;
            ConfirmButton.Visibility = string.IsNullOrEmpty(confirmText) ? Visibility.Collapsed : Visibility.Visible;
            Buttons.Visibility = string.IsNullOrEmpty(cancelText) && string.IsNullOrEmpty(confirmText)
                ? Visibility.Collapsed : Visibility.Visible;   // no button text: only the X is shown

            var esc = new KeyboardAccelerator { Key = VirtualKey.Escape };
            esc.Invoked += (_, a) => { a.Handled = true; Finish(false); };
            Root.KeyboardAccelerators.Add(esc);
            Root.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;   // no "Esc" tooltip

            _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            _windowHelper = new WindowHelper(this);
            _windowHelper.SetSystemBackdrop(WindowHelper.BackdropType.None);   // opaque background (see XAML), like the ContentDialog
            _windowHelper.IsMaximizable = false;
            _windowHelper.IsMinimizable = false;
            _windowHelper.IsResizable = false;
            _windowHelper.HasBorder = true;
            _windowHelper.HasTitleBar = false;   // the header with its own X replaces the system title bar
            _windowHelper.IsAlwaysOnTop = true;  // visible even when nothing else of the app is on screen

            try { AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "AppGroup.ico")); } catch { }

            AppWindow.Closing += (_, _) => _tcs.TrySetResult(false);   // Alt+F4 / taskbar close
            Root.Loaded += (_, _) => {
                FitToContent();
                // Layout has settled after the resize: measure what the window really gave us and correct it once.
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, CorrectSize);
            };
            FitToContent();
        }

        // The client area is exactly DialogWidth x content height (ResizeClient ignores the frame), centered on the
        // work area of the primary display.
        private void FitToContent() {
            Shell.Measure(new Windows.Foundation.Size(_width, double.PositiveInfinity));
            double height = Shell.DesiredSize.Height;
            if (height <= 0) return;

            double scale = Root.XamlRoot?.RasterizationScale ?? GetDpiForWindow(_hwnd) / 96.0;
            int w = (int)Math.Ceiling(_width * scale);
            int h = (int)Math.Ceiling(height * scale);
            AppWindow.ResizeClient(new SizeInt32(w, h));

            CenterOnWorkArea();
            _sized = true;
        }

        private void CenterOnWorkArea() {
            var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
            var outer = AppWindow.Size;   // includes the frame
            AppWindow.Move(new PointInt32(
                area.WorkArea.X + (area.WorkArea.Width - outer.Width) / 2,
                area.WorkArea.Y + (area.WorkArea.Height - outer.Height) / 2));
        }

        // ResizeClient can leave the client area larger than asked (e.g. room kept for a title bar that is not there),
        // which showed as an empty band under the buttons. The extra room is read from the layout and cut off.
        private bool _corrected;
        private void CorrectSize() {
            if (_corrected) return;
            _corrected = true;
            double scale = Root.XamlRoot?.RasterizationScale ?? 1.0;
            double dh = Root.ActualHeight - Shell.ActualHeight;
            double dw = Shell.ActualWidth - _width;
            if (Math.Abs(dh) <= 1 && Math.Abs(dw) <= 1) return;
            var size = AppWindow.Size;
            AppWindow.Resize(new SizeInt32(size.Width - (int)Math.Round(dw * scale), size.Height - (int)Math.Round(dh * scale)));
            CenterOnWorkArea();
        }

        public Task<bool> ShowDialogAsync() {
            if (!_sized) FitToContent();
            Activate();
            return _tcs.Task;
        }

        private void Finish(bool result) {
            _tcs.TrySetResult(result);
            Close();
        }

        private void ConfirmButton_Click(object sender, RoutedEventArgs e) => Finish(true);
        private void CancelButton_Click(object sender, RoutedEventArgs e) => Finish(false);
        private void CloseButton_Click(object sender, RoutedEventArgs e) => Finish(false);

        // No system title bar, so dragging the header moves the window. It is moved by hand (cursor delta, in screen
        // pixels) instead of sending WM_NCLBUTTONDOWN/HTCAPTION, which does not start a move on a caption-less window.
        private bool _dragging;
        private NativeMethods.POINT _dragStartCursor;
        private PointInt32 _dragStartPos;

        private void HeaderGrid_PointerPressed(object sender, PointerRoutedEventArgs e) {
            if (!e.GetCurrentPoint(HeaderGrid).Properties.IsLeftButtonPressed) return;
            if (!NativeMethods.GetCursorPos(out _dragStartCursor)) return;
            _dragStartPos = AppWindow.Position;
            _dragging = HeaderGrid.CapturePointer(e.Pointer);   // keep receiving moves when the cursor leaves the header
        }

        private void HeaderGrid_PointerMoved(object sender, PointerRoutedEventArgs e) {
            if (!_dragging || !NativeMethods.GetCursorPos(out var cursor)) return;
            AppWindow.Move(new PointInt32(_dragStartPos.X + cursor.X - _dragStartCursor.X,
                                          _dragStartPos.Y + cursor.Y - _dragStartCursor.Y));
        }

        private void HeaderGrid_PointerReleased(object sender, PointerRoutedEventArgs e) {
            _dragging = false;
            HeaderGrid.ReleasePointerCapture(e.Pointer);
        }

        private void HeaderGrid_PointerCaptureLost(object sender, PointerRoutedEventArgs e) => _dragging = false;

        [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hWnd);
    }
}