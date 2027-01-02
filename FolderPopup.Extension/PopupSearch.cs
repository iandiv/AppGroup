using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System;
using System.Runtime.InteropServices;
using Windows.Graphics;

namespace FolderPopup
{
    // Search of an extension popup: header button, Ctrl+F, the box (in the header or on its own row), fit to matches.
    // Same rules and animation as AppGroup's PopupWindow.
    internal sealed class PopupSearch
    {
        private const double RowHeight = 38;   // 28 box + 5 above and below
        private const double AnimMs = 200, SlidePx = 16;

        private readonly Window _window;
        private readonly Grid _root, _headerGrid, _topHost, _bottomHost;
        private readonly FrameworkElement _header, _content;
        private readonly TextBlock _title, _empty;
        private readonly Button _editButton, _button;
        private readonly TextBox _box;

        private bool _headerShown, _inHeader, _top, _showButton, _showEdit;
        private bool _ownRow;               // open on its own row, in place of the header
        private RectInt32 _base, _expanded; // window before the search / with it open
        private Thickness _rootMargin, _headerSpace;
        private double _extra, _headerHeight, _headerActual, _rowPitch, _overflow;
        private int _columns, _shown;
        private bool _anchorBottom;

        private bool _prepared;              // open, opening or closing
        private bool _animating;
        private double _progress, _from;     // 0 = closed, 1 = open
        private double _fit, _fitFrom, _fitTarget;   // physical pixels removed because fewer items match
        private readonly TranslateTransform _slide = new();
        private readonly System.Diagnostics.Stopwatch _clock = new();

        public Func<string, int> Filter;    // "" = everything; returns the number of items shown
        public Func<double, (int Total, int Columns, double RowHeight, double Overflow)> Measure;   // argument: window width in DIPs
        public Action OpenFirst;
        public bool IsOpen { get; private set; }

        public PopupSearch(Window window, Grid root, Grid headerGrid, FrameworkElement header, TextBlock title,
                           Button editButton, FrameworkElement content, Grid topHost, Grid bottomHost)
        {
            _window = window; _root = root; _headerGrid = headerGrid; _header = header; _title = title;
            _editButton = editButton; _content = content; _topHost = topHost; _bottomHost = bottomHost;

            // [title *][search][edit]
            headerGrid.ColumnDefinitions.Insert(1, new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(editButton, 2);
            _button = new Button
            {
                Content = new FontIcon { Glyph = "\uE721", FontSize = 13 },
                VerticalAlignment = VerticalAlignment.Center,
                BorderThickness = new Thickness(0),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent)
            };
            Grid.SetColumn(_button, 1);
            headerGrid.Children.Add(_button);
            _button.Click += (_, _) => Open();

            _box = new TextBox
            {
                Visibility = Visibility.Collapsed,
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 12,
                MinWidth = 0,
                MinHeight = 0,
                Height = 28,
                Padding = new Thickness(6, 4, 6, 0),
                PlaceholderText = "Search"
            };
            _box.TextChanged += (_, _) => { if (IsOpen) OnTextChanged(); };
            _box.KeyDown += OnKeyDown;
            _box.LostFocus += (_, _) => CloseIfEmpty();

            _empty = new TextBlock
            {
                Text = "No results",
                FontSize = 12,
                Opacity = 0.7,
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            root.Children.Add(_empty);

            var hotkey = new KeyboardAccelerator { Modifiers = Windows.System.VirtualKeyModifiers.Control, Key = Windows.System.VirtualKey.F };
            hotkey.Invoked += (_, e) => { e.Handled = true; Open(); };
            root.KeyboardAccelerators.Add(hotkey);
            root.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
            root.PointerPressed += (_, _) => CloseIfEmpty();
        }

        // Call after the header was laid out for the group / folder shown. side: "Top" or "Bottom", else the header's side.
        public void Configure(bool headerShown, bool headerTop, string side, bool showButton, bool showEdit)
        {
            _headerShown = headerShown;
            _top = side == "Top" || (side != "Bottom" && headerTop);
            _inHeader = headerShown && _top == headerTop;
            _showButton = headerShown && showButton;
            _showEdit = showEdit;
            _button.Padding = _editButton.Padding;
            Show(_button, _showButton);   // hidden keeps its space, so the header height stays
            Show(_editButton, _showEdit);
        }

        private static void Show(Button b, bool on)
        {
            b.Opacity = on ? 1 : 0;
            b.IsHitTestVisible = b.IsTabStop = on;
        }

        public void Open()
        {
            if (IsOpen) { _box.Focus(FocusState.Programmatic); _box.SelectAll(); return; }
            if (!_prepared) Prepare();   // else: reopened while closing
            IsOpen = true;

            if (_inHeader) { Show(_button, false); _editButton.IsHitTestVisible = _editButton.IsTabStop = false; }
            _box.Text = "";
            _box.IsReadOnly = false;
            _box.Visibility = Visibility.Visible;
            Animate();
            TakeFocus(_window, _root);
            _box.Focus(FocusState.Programmatic);
        }

        private void Prepare()
        {
            var aw = _window.AppWindow;
            _base = new RectInt32(aw.Position.X, aw.Position.Y, aw.Size.Width, aw.Size.Height);
            var area = DisplayArea.GetFromWindowId(aw.Id, DisplayAreaFallback.Nearest).WorkArea;
            _anchorBottom = _base.Y + _base.Height / 2 > area.Y + area.Height / 2;
            _rootMargin = _root.Margin;
            _headerSpace = _header is Border border ? border.Padding : _header.Margin;
            _headerHeight = _header.Height;   // NaN, or the folder header's fixed height
            _headerActual = _header.ActualHeight;
            _extra = 0;
            _ownRow = !_inHeader;
            _prepared = true;

            double scale = Scale;
            // a one-column popup without a header is too narrow to type in
            int width = _ownRow && !_headerShown ? Math.Max(_base.Width, (int)(160 * scale)) : _base.Width;

            _headerGrid.Children.Remove(_box);
            _topHost.Children.Remove(_box);
            _bottomHost.Children.Remove(_box);
            _box.RenderTransform = _slide;
            _box.Opacity = 0;
            var pad = _root.Padding;   // cancelled below, so the box sits as in the other popups
            _box.Margin = new Thickness(-pad.Left, 0, -pad.Right, 0);
            if (_inHeader)
            {
                Grid.SetColumnSpan(_box, 3);
                _headerGrid.Children.Add(_box);
            }
            else
            {
                Grid.SetColumnSpan(_box, 1);
                var host = _top ? _topHost : _bottomHost;
                host.Children.Add(_box);
                // negative margins would clip the row
                double cut = Math.Max(0, -_rootMargin.Top) + Math.Max(0, -_rootMargin.Bottom);
                _extra = RowHeight + (_headerShown ? cut : Math.Min(cut, 7));
                if (_headerShown) _extra -= _headerActual + _header.Margin.Top + _header.Margin.Bottom;
                _extra -= _top ? pad.Top : pad.Bottom;
                host.Height = 0;
                host.Margin = new Thickness(5, 0, 6, 0);
                host.Visibility = Visibility.Visible;
            }

            var m = Measure(width / scale);
            _columns = Math.Max(1, m.Columns);
            _rowPitch = m.RowHeight * scale;
            _overflow = m.Overflow * scale;
            int height = _base.Height + (int)Math.Round(_extra * scale);
            int max = Math.Max(_base.Height, area.Height - 30);
            if (height > max) { _overflow += height - max; height = max; }
            int x = Math.Max(area.X, Math.Min(_base.X - (width - _base.Width) / 2, area.X + area.Width - width));
            int y = _anchorBottom ? _base.Y + _base.Height - height : _base.Y;
            _expanded = new RectInt32(x, y, width, height);
        }

        public void Close()
        {
            if (!IsOpen) return;
            IsOpen = false;
            _root.IsTabStop = true;
            _root.Focus(FocusState.Programmatic);
            _box.IsReadOnly = true;
            _box.Text = "";
            _empty.Visibility = Visibility.Collapsed;
            Filter("");
            Animate();
        }

        // Instant, and leaves the items and the window alone: for a popup that is rebuilt or hidden.
        public void Reset()
        {
            if (!_prepared) return;
            StopAnimation();
            IsOpen = false;
            _progress = _fit = _fitTarget = 0;
            Restore();
        }

        // Puts the controls back as they were before the search opened
        private void Restore()
        {
            _prepared = false;
            _box.Visibility = _empty.Visibility = Visibility.Collapsed;
            _title.Opacity = 1;
            SetHeaderSpace(_headerSpace);
            if (_ownRow)
            {
                _topHost.Visibility = _bottomHost.Visibility = Visibility.Collapsed;
                _root.Margin = _rootMargin;
                if (_headerShown)
                {
                    _header.Height = _headerHeight;
                    _header.Opacity = 1;
                    _header.IsHitTestVisible = true;
                }
            }
            Show(_button, _showButton);
            Show(_editButton, _showEdit);
        }

        private void SetHeaderSpace(Thickness t)
        {
            if (_header is Border border) border.Padding = t;
            else _header.Margin = t;
        }

        // The box, title, header and window size all follow p.
        private void Apply(double p)
        {
            _progress = p;
            _box.Opacity = p;
            _slide.X = (1 - p) * SlidePx;
            double Mix(double from, double to) => from + (to - from) * p;
            var s = _headerSpace;
            var r = _rootMargin;

            if (!_ownRow)
            {
                _title.Opacity = 1 - p;
                _editButton.Opacity = _showEdit ? 1 - p : 0;   // keeps its space, so the header height holds
                SetHeaderSpace(new Thickness(Mix(s.Left, 5), s.Top, Mix(s.Right, 6), s.Bottom));
            }
            else
            {
                var host = _top ? _topHost : _bottomHost;
                host.Height = 28 * p;
                var pad = _root.Padding;
                host.Margin = new Thickness(5, (5 - (_top ? pad.Top : 0)) * p, 6, (5 - (_top ? 0 : pad.Bottom)) * p);
                _root.Margin = new Thickness(Mix(r.Left, 0), Mix(r.Top, 0), Mix(r.Right, -1), Mix(r.Bottom, 0));
                if (_headerShown)   // the header makes way for the search box
                {
                    _header.Height = _headerActual * (1 - p);
                    _header.Opacity = 1 - p;
                    _header.IsHitTestVisible = false;
                    SetHeaderSpace(new Thickness(s.Left, s.Top * (1 - p), s.Right, s.Bottom * (1 - p)));
                }
            }

            int Lerp(int from, int to) => (int)Math.Round(Mix(from, to));
            var rect = new RectInt32(Lerp(_base.X, _expanded.X), Lerp(_base.Y, _expanded.Y),
                Lerp(_base.Width, _expanded.Width), Lerp(_base.Height, _expanded.Height));
            if (_anchorBottom)   // derive Y from the bottom edge, so rounding cannot make it jitter
                rect.Y = Lerp(_base.Y + _base.Height, _expanded.Y + _expanded.Height) - rect.Height;
            int fit = (int)Math.Round(_fit);
            rect.Height -= fit;
            if (_anchorBottom) rect.Y += fit;

            var aw = _window.AppWindow;
            if (aw.IsVisible && (aw.Position.X != rect.X || aw.Position.Y != rect.Y
                || aw.Size.Width != rect.Width || aw.Size.Height != rect.Height))
            {
                aw.MoveAndResize(rect);
                _root.UpdateLayout();
            }
        }

        // Height to remove so the popup fits the current matches (one row stays when nothing matches)
        private double Fit()
        {
            if (!IsOpen || _box.Text.Trim().Length == 0) return 0;
            int Rows(int n) => (Math.Max(1, n) + _columns - 1) / _columns;
            var m = Measure(_expanded.Width / Scale);
            return Math.Max(0, (Rows(m.Total) - Rows(_shown)) * _rowPitch - _overflow);
        }

        // Moves from wherever things are now to the latest targets
        private void Animate()
        {
            _from = _progress;
            _fitFrom = _fit;
            _fitTarget = Fit();
            if (!new Windows.UI.ViewManagement.UISettings().AnimationsEnabled) { Step(1); return; }
            _clock.Restart();
            if (_animating) return;
            _animating = true;
            CompositionTarget.Rendering += OnFrame;
        }

        private void OnFrame(object sender, object e) => Step(Math.Min(1, _clock.Elapsed.TotalMilliseconds / AnimMs));

        private void Step(double t)
        {
            double eased = 1 - Math.Pow(1 - t, 3);
            double target = IsOpen ? 1 : 0;
            _fit = _fitFrom + (_fitTarget - _fitFrom) * eased;
            Apply(_from + (target - _from) * eased);
            if (t < 1) return;
            StopAnimation();
            if (!IsOpen) Restore();
        }

        private void StopAnimation()
        {
            if (!_animating) return;
            _animating = false;
            CompositionTarget.Rendering -= OnFrame;
        }

        private void CloseIfEmpty()
        {
            if (IsOpen && _box.Text.Trim().Length == 0) Close();
        }

        private void OnTextChanged()
        {
            _shown = Filter(_box.Text.Trim());
            Grid.SetRow(_empty, Grid.GetRow(_content));
            _empty.Visibility = _shown == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (Math.Abs(Fit() - _fitTarget) > 0.5) Animate();
        }

        private double Scale => _root.XamlRoot?.RasterizationScale ?? 1.0;

        private void OnKeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == Windows.System.VirtualKey.Escape) { e.Handled = true; Close(); }
            else if (e.Key == Windows.System.VirtualKey.Enter && _box.Text.Trim().Length > 0) { e.Handled = true; OpenFirst(); }
        }

        // A popup is shown without activation: give it the keyboard, so typing and Ctrl+F work at once.
        public static void TakeFocus(Window window, Grid root)
        {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
            SetForegroundWindow(hwnd);
            var bridge = FindWindowEx(hwnd, IntPtr.Zero, "Microsoft.UI.Content.DesktopChildSiteBridge", null);
            if (bridge != IntPtr.Zero) SetFocus(bridge);
            root.IsTabStop = true;
            root.Focus(FocusState.Programmatic);
        }

        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern IntPtr SetFocus(IntPtr hWnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
    }
}