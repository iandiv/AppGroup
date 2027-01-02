using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Windows.Graphics;
using WinRT.Interop;
using WinUIEx;
using Microsoft.UI.Xaml.Hosting;

namespace FolderPopup
{

    public sealed partial class FolderPopupWindow : WinUIEx.WindowEx
    {
        private const int TaskbarMargin = 10;
        private const int SLIDE_EXTRA_OFFSET = 60;
        private bool _directMode, _directClosing;
        private int _showSeq;
        private int _slideSeq;
        private string? _shellTitle;
        private readonly object _zLock = new();
        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out NativeMethods.RECT rect, int size);
        private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
        private static void PlaceAboveTaskbar(IntPtr hWnd, NativeMethods.POINT cursor)
        {
            if (!NativeMethods.GetWindowRect(hWnd, out var wr)) return;
            int w = wr.right - wr.left, h = wr.bottom - wr.top;

            IntPtr mon = NativeMethods.MonitorFromPoint(cursor, NativeMethods.MONITOR_DEFAULTTONEAREST);
            var mi = new NativeMethods.MONITORINFO { cbSize = (uint)Marshal.SizeOf<NativeMethods.MONITORINFO>() };
            NativeMethods.GetMonitorInfo(mon, ref mi);

            float scale = NativeMethods.GetDpiScaleForMonitor(mon);
            int m = (int)Math.Round(TaskbarMargin * scale);

            bool same =
                mi.rcWork.top == mi.rcMonitor.top && mi.rcWork.bottom == mi.rcMonitor.bottom &&
                mi.rcWork.left == mi.rcMonitor.left && mi.rcWork.right == mi.rcMonitor.right;
            bool cursorInWork = cursor.Y >= mi.rcWork.top && cursor.Y < mi.rcWork.bottom;

            int x = cursor.X - w / 2, y;
            if (same)
            {                                   // auto-hide: treat as bottom taskbar
                int tb = NativeMethods.IsTaskbarAutoHide() ? (int)Math.Round(52 * scale) : 0;
                y = mi.rcMonitor.bottom - tb - m - h;
            }
            else if (mi.rcWork.top > mi.rcMonitor.top)
            {          // taskbar top
                y = cursorInWork ? cursor.Y - h - m : mi.rcWork.top + m;
            }
            else if (mi.rcWork.bottom < mi.rcMonitor.bottom)
            {    // taskbar bottom
                y = cursorInWork ? cursor.Y - h - m : mi.rcWork.bottom - h - m;
            }
            else if (mi.rcWork.left > mi.rcMonitor.left)
            {        // taskbar left
                x = mi.rcWork.left + m; y = cursor.Y - h / 2;
            }
            else
            {                                                // taskbar right
                x = mi.rcWork.right - w - m; y = cursor.Y - h / 2;
            }

            x = Math.Max(mi.rcWork.left, Math.Min(x, mi.rcWork.right - w));
            y = Math.Max(mi.rcWork.top + m, Math.Min(y, mi.rcWork.bottom - h - m));

            // invisible border between the window rect and the visible frame
            int padBottom = 0, padLeft = 0;
            if (DwmGetWindowAttribute(hWnd, DWMWA_EXTENDED_FRAME_BOUNDS, out var vis, Marshal.SizeOf<NativeMethods.RECT>()) == 0)
            {
                padBottom = wr.bottom - vis.bottom;
                padLeft = vis.left - wr.left;
            }
            y += padBottom;
            x -= padLeft;

            NativeMethods.SetWindowPos(hWnd, IntPtr.Zero, x, y, 0, 0,
                NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
        }

        private NativeMethods.SubclassProc _subclassProc;
        private nint _hwnd;
        private WindowHelper _windowHelper;
        private const int SUBCLASS_ID = 2;
        public string? InitialPath { get; set; }

        private string _currentFolderPath;
        private bool _isOptionsView = false;

        private readonly ObservableCollection<FolderEntry> _entries = new();

        private static readonly List<FolderPopupWindow> _allWindows = new();
        private FolderPopupWindow _parentWindow;
        private FolderPopupWindow _childWindow;

        // A sub popup window is expensive to build (XAML, acrylic backdrop, DWM setup), so a closed one goes back
        // to this pool and the next sub popup reuses it. One is also built ahead in idle time (WarmChildPool).
        private static readonly Stack<FolderPopupWindow> _childPool = new();
        private const int ChildPoolMax = 4;
        private bool _pooled;            // sitting hidden in the pool: ignores activation changes
        private bool _hasBeenShown;      // false for a window built ahead: its first show still needs the render pause
        private int _openSeq;            // bumped on every use and release: tells a late OpenSubWindow continuation it is stale

        private Timer _focusTimer;
        private DateTime _lastChildOpenTime = DateTime.MinValue;
        private bool _isClosing = false;
        private Storyboard _entranceStoryboard;
        private bool _entranceStarted = false;
        private DispatcherTimer _hoverTimer;
        private FolderEntry _pendingHoverEntry;
        private bool _hoverToOpenEnabled => FolderSettings.HoverToOpen;

        // ── Look and grid metrics (DIPs) ───────────────────────────────────────
        // The look in use for this window's items. A plain full-width row (see Look.Wide) when _wide.
        private Look _look = Look.Default;
        private bool _wide;
        private int _cols = 1;
        private double _cellW = 248, _cellH = 36, _cellM = 1;   // item size and margin (Look.Cell)
        private double _contentW = 260;                          // window client width
        private ItemsWrapGrid _wrap;
        private const double PadH = 6, PadV = 6;                 // MainGrid padding in the XAML (top = bottom; was 4 plus 4 extra at the bottom only)

        private void ItemsWrap_Loaded(object sender, RoutedEventArgs e)
        {
            _wrap = sender as ItemsWrapGrid;
            ApplyWrap();
        }

        private void ApplyWrap()
        {
            if (_wrap == null) return;
            _wrap.MaximumRowsOrColumns = _cols;
            _wrap.ItemWidth = _cellW + 2 * _cellM;
            _wrap.ItemHeight = _cellH + 2 * _cellM;
        }

        private void GetCursorMonitor(out NativeMethods.MONITORINFO mi, out NativeMethods.POINT c, out bool hosted)
        {
            hosted = _parentWindow == null && _hostCursor.HasValue;
            if (hosted) c = _hostCursor.Value;
            else NativeMethods.GetCursorPos(out c);
            IntPtr monitor = NativeMethods.MonitorFromPoint(c, NativeMethods.MONITOR_DEFAULTTONEAREST);
            mi = new NativeMethods.MONITORINFO { cbSize = (uint)Marshal.SizeOf<NativeMethods.MONITORINFO>() };
            NativeMethods.GetMonitorInfo(monitor, ref mi);
        }

        private double DpiScale()
        {
            try { uint d = GetDpiForWindow(_hwnd); if (d > 0) return d / 96.0; }
            catch { }
            return 1.0;
        }

        // Item size, columns and window width for the current look. Call before the items are added.
        // The window width is the item width times the columns, and never wider than the screen.
        private void ApplyMetrics(bool wide, int itemCount = int.MaxValue)
        {
            _wide = wide;
            var current = FolderSettings.Current.Normalized();
            _look = wide ? current.Wide() : current;

            var (w, h, m) = _look.Cell();
            _cellW = w; _cellH = h; _cellM = m;
            double pitchW = w + 2 * m;

            GetCursorMonitor(out var mi, out _, out _);
            double workW = (mi.rcWork.right - mi.rcWork.left) / DpiScale() - 24;
            int fit = (int)Math.Floor((workW - 2 * PadH) / pitchW);
            // Never more columns than items: a 1-item folder with 2 columns would leave an empty column
            _cols = Math.Max(1, Math.Min(Math.Min(_look.Columns, fit), itemCount));
            // Card layout (like the main popup): the card fills the whole item area edge to edge, so the window
            // padding moves inside it, onto the grid. The sizes are the same either way.
            bool card = _look.Layout == ItemLayout.Card;
            CardBack.Visibility = card ? Visibility.Visible : Visibility.Collapsed;
            MainGrid.Padding = card ? new Thickness(0) : new Thickness(PadH, PadV, PadH, PadV);
            FolderGridView.Padding = card ? new Thickness(PadH, PadV, PadH, PadV) : new Thickness(0);
            _contentW = _cols * pitchW + 2 * PadH;
            ApplyWrap();
        }

        // Header text is the folder name. Row 0 is above the list, row 2 below it.
        private void ApplyHeader(string path)
        {
            bool show = _look.ShowHeader && !string.IsNullOrEmpty(path);
            HeaderHost.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (!show)
            {
                _search.Configure(false, true, _look.SearchPosition, false, false);
                return;
            }
            string name = _shellTitle ?? (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)
     ? Path.GetFileNameWithoutExtension(path) : Path.GetFileName(path.TrimEnd('\\', '/')));
            HeaderText.Text = string.IsNullOrEmpty(name) ? path : name;   // a drive root has no name
            HeaderText.FontSize = Math.Max(12, _look.LabelSize);
            HeaderHost.Height = _look.HeaderHeight;
            HeaderHost.Padding = _look.Layout == ItemLayout.Card ? new Thickness(15, 0, 5, 0) : new Thickness(10, 0, 5, 0);   // as the main popup
            HeaderEditButton.Padding = _look.Layout == ItemLayout.Card ? new Thickness(10) : new Thickness(7);
            HeaderEditButton.Visibility = string.IsNullOrEmpty(FolderSettings.RootGroup) ? Visibility.Collapsed : Visibility.Visible;
            bool bottom = _look.HeaderPosition == HeaderPos.Bottom;
            Grid.SetRow(HeaderHost, bottom ? 3 : 1);
            _search.Configure(true, !bottom, _look.SearchPosition, _look.ShowSearchButton, _look.ShowEditButton);
        }

        private void HeaderEditButton_Click(object sender, RoutedEventArgs e) => RequestEditGroup();

        // Header button and the "Edit this Group" menu items open the editor of the main group.
        // Subfolder popups pass the request up to the first window of the chain, the one the host listens to.
        private void RequestEditGroup()
        {
            var root = this;
            while (root._parentWindow != null) root = root._parentWindow;
            if (!string.IsNullOrEmpty(FolderSettings.RootGroup)) root.RaiseEditRequested(FolderSettings.RootGroup);
        }

        // Window size from the metrics and the item count. The position is left alone.
        private void ResizeToFit()
        {
            int h = GetContentHeight();
            double scale = DpiScale();
            int w = (int)Math.Ceiling(_contentW * scale);

            int frameH = Math.Max(0, AppWindow.Size.Height - AppWindow.ClientSize.Height);
            int frameW = Math.Max(0, AppWindow.Size.Width - AppWindow.ClientSize.Width);

            NativeMethods.SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, w + frameW, h + frameH,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
        }

        // After the options view widened a window that was already placed: keep it on its screen.
        private void ClampToWorkArea()
        {
            if (!NativeMethods.GetWindowRect(_hwnd, out NativeMethods.RECT r)) return;
            IntPtr mon = NativeMethods.MonitorFromWindow(_hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
            var mi = new NativeMethods.MONITORINFO { cbSize = (uint)Marshal.SizeOf<NativeMethods.MONITORINFO>() };
            NativeMethods.GetMonitorInfo(mon, ref mi);
            int w = r.right - r.left, h = r.bottom - r.top;
            int x = Math.Max(mi.rcWork.left, Math.Min(r.left, mi.rcWork.right - w));
            int y = Math.Max(mi.rcWork.top, Math.Min(r.top, mi.rcWork.bottom - h));
            if (x != r.left || y != r.top)
                NativeMethods.SetWindowPos(_hwnd, IntPtr.Zero, x, y, 0, 0,
                    NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
        }

        private static readonly ConcurrentDictionary<string, BitmapImage> _typeIconCache = new();
        private static readonly ConcurrentDictionary<string, Task<BitmapImage>> _iconInFlight = new();
        private int _noHighlightTicks;
        private static bool _flyoutOpen;
        private FolderEntry _menuEntry;   // the item whose right-click menu is open: it keeps its highlight
        private readonly PopupSearch _search;

        public FolderPopupWindow(FolderPopupWindow parent = null)
        {
            InitializeComponent();
            if (Content is FrameworkElement themeRoot) themeRoot.RequestedTheme = _hostTheme;
            _hwnd = WindowNative.GetWindowHandle(this);
            _parentWindow = parent;
            MinHeight = 0;   // WindowEx default would clamp small lists
            MinWidth = 0;
            _windowHelper = new WindowHelper(this);
            DwmAcrylic.Attach(this, MainGrid);
            _windowHelper.IsMaximizable = false;
            _windowHelper.IsMinimizable = false;
            _windowHelper.IsResizable = false;
            _windowHelper.HasBorder = true;
            _windowHelper.HasTitleBar = false;
            _windowHelper.IsAlwaysOnTop = true;
            var offscreen = GetOffscreenSize();
            _windowHelper.SetSize(offscreen.Width, offscreen.Height);

            NativeMethods.PositionWindowOffScreen(this.GetWindowHandle());

            NativeMethods.SetWindowPos(this.GetWindowHandle(), NativeMethods.HWND_NOTOPMOST, 0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);

            this.Title = "Taskbar Folder";
            try { this.IsShownInSwitchers = false; } catch (NotImplementedException) { }

            FolderGridView.ItemsSource = _entries;
            FolderGridView.ItemClick += FolderGridView_ItemClick;
            FolderGridView.ContainerContentChanging += FolderGridView_ContainerContentChanging;
            FolderGridView.SelectionChanged += FolderGridView_SelectionChanged;
            MainGrid.RightTapped += Background_RightTapped;   // right-click on the empty area / header: folder menu

            _search = new PopupSearch(this, MainGrid, HeaderGrid, HeaderHost, HeaderText, HeaderEditButton, CardHost, SearchTop, SearchBottom)
            {
                Filter = FilterEntries,
                Measure = width => (_entries.Count, _cols, _cellH + 2 * _cellM, FindScrollViewer(FolderGridView)?.ScrollableHeight ?? 0),
                OpenFirst = () => { if (FolderGridView.Items.Count > 0 && FolderGridView.Items[0] is FolderEntry first) OpenEntry(first); }
            };

            _allWindows.Add(this);

            this.Activated += OnWindowActivated;
            this.Closed += (_, _) => {
                _iconLoadCts.Cancel();
                _allWindows.Remove(this);
            };
            FolderGridView.ItemContainerTransitions = null;
            FolderGridView.Transitions = null;
            FolderGridView.ItemsSource = _entries;

        }

        private void ItemGrid_RightTapped(object sender, RightTappedRoutedEventArgs e)
        {
            if (sender is not FrameworkElement fe || fe.DataContext is not FolderEntry entry) return;
            if (entry.FullPath is null || entry.FullPath.StartsWith("__") || _isOptionsView) return;
            e.Handled = true;

            // cancel pending hover-open, keep the item highlighted
            _hoverTimer?.Stop(); _hoverTimer = null; _pendingHoverEntry = null;
            FolderGridView.SelectedItem = entry;

            string path = entry.FullPath;
            bool isFolder = entry.IsFolder;
            string ext = Path.GetExtension(path).ToLowerInvariant();

            MenuFlyoutItem Item(string text, string glyph, Action action)
            {
                var mi = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
                mi.Click += (_, _) => { try { action(); } catch (Exception ex) { Debug.WriteLine($"Menu action: {ex.Message}"); } };
                return mi;
            }

            // Cut / Copy / Delete need a real file-system item (virtual shell items have no path to act on)
            bool real = isFolder ? Directory.Exists(path) : File.Exists(path);

            var flyout = new MenuFlyout();

            if (!isFolder)
            {
                flyout.Items.Add(Item("Open", "\uE8A7", () => { CloseAllWindows(); TryOpenFile(path); }));
                if (ext is ".exe" or ".bat" or ".cmd" or ".msi" or ".lnk" or ".ps1")
                    flyout.Items.Add(Item("Run as administrator", "\uE7EF", () => {
                        CloseAllWindows();
                        Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true, Verb = "runas" });
                    }));
                flyout.Items.Add(Item("Open with...", "\uE7AC", () => { CloseAllWindows(); ShowOpenWith(path); }));
            }

            flyout.Items.Add(Item("Open in File Explorer", "\uE8DA", () => {
                CloseAllWindows();
                Process.Start("explorer.exe", isFolder ? $"\"{path}\"" : $"/select,\"{path}\"");
            }));

            if (isFolder)
                flyout.Items.Add(Item("Open in Terminal", "\uE756", () => { CloseAllWindows(); OpenTerminal(path); }));

            flyout.Items.Add(new MenuFlyoutSeparator());
            flyout.Items.Add(BuildSortSubItem());
            AddSearchItem(flyout);

            if (real)
            {
                flyout.Items.Add(new MenuFlyoutSeparator());
                flyout.Items.Add(Item("Cut", "\uE8C6", () => _ = PutOnClipboardAsync(path, isFolder, move: true)));
                flyout.Items.Add(Item("Copy", "\uE8C8", () => _ = PutOnClipboardAsync(path, isFolder, move: false)));
            }

            flyout.Items.Add(Item("Copy as path", "\uE8C8", () => CopyText($"\"{path}\"")));
            flyout.Items.Add(Item("Copy name", "\uE8C8", () => CopyText(entry.Name)));

            flyout.Items.Add(new MenuFlyoutSeparator());
            if (real)
                flyout.Items.Add(Item("Delete", "\uE74D", () => { CloseAllWindows(); MoveToRecycleBin(path); }));
            flyout.Items.Add(Item("Properties", "\uE946", () => { CloseAllWindows(); ShowProperties(path); }));
            if (!string.IsNullOrEmpty(FolderSettings.RootGroup))
            {
                flyout.Items.Add(new MenuFlyoutSeparator());
                flyout.Items.Add(Item("Edit this Group", "\uE70F", RequestEditGroup));
            }

            ShowMenu(flyout, fe, e.GetPosition(fe), entry);
        }

        // ── Sort order ───────────────────────────────────────────────────────
        // The order the user picked in the right-click menu, per folder, kept until the extension is unloaded.
        // Without a pick, a folder uses the sort of its look (Folder tab), which defaults to Name (A-Z).
        private static readonly Dictionary<string, string> _sortChoice = new(StringComparer.OrdinalIgnoreCase);
        private string _sortMode = FolderSort.Default;

        private static string SortFor(string folderPath) =>
            !string.IsNullOrEmpty(folderPath) && _sortChoice.TryGetValue(FolderGroups.Norm(folderPath), out var m) && FolderSort.Modes.Contains(m)
                ? m
                : FolderSettings.Current.SortMode;

        private MenuFlyoutSubItem BuildSortSubItem()
        {
            var sub = new MenuFlyoutSubItem { Text = "Sort by", Icon = new FontIcon { Glyph = "\uE8CB" } };
            foreach (var mode in FolderSort.Modes)
            {
                var m = mode;
                var mi = new RadioMenuFlyoutItem { Text = m, GroupName = "FolderPopupSort", IsChecked = m == _sortMode };
                mi.Click += (_, _) => SetSort(m);
                sub.Items.Add(mi);
            }
            return sub;
        }

        private void SetSort(string mode)
        {
            if (string.IsNullOrEmpty(_currentFolderPath) || mode == _sortMode) return;
            _sortChoice[FolderGroups.Norm(_currentFolderPath)] = mode;
            _sortMode = mode;
            _search.Close();

            var real = _entries.Where(x => x.FullPath != null).ToList();
            if (real.Count < 2) return;   // "(Empty)" / "(Access denied)": nothing to sort

            _hoverTimer?.Stop(); _hoverTimer = null; _pendingHoverEntry = null;
            if (_childWindow != null) CloseChildRecursive();

            var sorted = FolderSort.Apply(real, mode, x => x.Name, x => x.IsFolder, x => x.Modified);
            foreach (var x in sorted) x.Hot = false;
            FolderGridView.ItemsSource = null;
            _entries.Clear();
            foreach (var x in sorted) _entries.Add(x);   // the entries keep their icons
            FolderGridView.ItemsSource = _entries;
        }

        // ── Menu of the folder itself (right-click on the empty area or the header) ──
        private void Background_RightTapped(object sender, RightTappedRoutedEventArgs e)
        {
            if (e.Handled || _isOptionsView || string.IsNullOrEmpty(_currentFolderPath)) return;
            e.Handled = true;

            _hoverTimer?.Stop(); _hoverTimer = null; _pendingHoverEntry = null;

            string folder = _currentFolderPath;
            bool real = Directory.Exists(folder);

            var flyout = new MenuFlyout();
            flyout.Items.Add(MenuItem("Open in File Explorer", "\uE8DA", () => {
                CloseAllWindows();
                Process.Start("explorer.exe", $"\"{folder}\"");
            }));
            if (real)
                flyout.Items.Add(MenuItem("Open in Terminal", "\uE756", () => { CloseAllWindows(); OpenTerminal(folder); }));

            flyout.Items.Add(new MenuFlyoutSeparator());
            flyout.Items.Add(BuildSortSubItem());
            AddSearchItem(flyout);
            flyout.Items.Add(MenuItem("Refresh", "\uE72C", () => {
                if (_childWindow != null) CloseChildRecursive();
                _ = LoadFolder(folder);
            }));

            if (real)
            {
                flyout.Items.Add(new MenuFlyoutSeparator());
                flyout.Items.Add(MenuItem("Copy folder path", "\uE8C8", () => CopyText($"\"{folder}\"")));
                flyout.Items.Add(MenuItem("Properties", "\uE946", () => { CloseAllWindows(); ShowProperties(folder); }));
            }

            if (!string.IsNullOrEmpty(FolderSettings.RootGroup))
            {
                flyout.Items.Add(new MenuFlyoutSeparator());
                flyout.Items.Add(MenuItem("Edit this Group", "\uE70F", RequestEditGroup));
            }

            ShowMenu(flyout, MainGrid, e.GetPosition(MainGrid));
        }

        private void AddSearchItem(MenuFlyout flyout)
        {
            bool search = false;   // opened once the menu has closed: closing it moves focus, which would hide the box again
            var item = MenuItem("Search", "\uE721", () => search = true);
            item.KeyboardAcceleratorTextOverride = "Ctrl+F";
            flyout.Items.Add(item);
            flyout.Closed += (_, _) => { if (search) DispatcherQueue.TryEnqueue(_search.Open); };
        }

        private int FilterEntries(string q)
        {
            _hoverTimer?.Stop(); _hoverTimer = null; _pendingHoverEntry = null;
            CloseChildRecursive();
            var matches = q.Length == 0 ? null : _entries.Where(e => e.FullPath != null
                && e.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase)).ToList();
            FolderGridView.ItemsSource = matches == null ? _entries : matches;
            return matches?.Count ?? _entries.Count;
        }

        private void ShowMenu(MenuFlyout flyout, FrameworkElement target, Windows.Foundation.Point position, FolderEntry forEntry = null)
        {
            _menuEntry = forEntry;
            flyout.Opened += (_, _) => _flyoutOpen = true;
            flyout.Closed += (_, _) =>
            {
                _flyoutOpen = false;
                var m = _menuEntry;
                _menuEntry = null;
                // The menu is gone: the item goes back to the normal hover rules (a folder with an open subpopup keeps its highlight)
                bool childOpenForIt = m != null && m.IsFolder && _childWindow?._currentFolderPath == m.FullPath;
                if (m != null && !childOpenForIt && FolderGridView.SelectedItem == m)
                    FolderGridView.SelectedItem = null;
            };
            flyout.ShowAt(target, new FlyoutShowOptions { Position = position });
        }

        private static MenuFlyoutItem MenuItem(string text, string glyph, Action action)
        {
            var mi = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
            mi.Click += (_, _) => { try { action(); } catch (Exception ex) { Debug.WriteLine($"Menu action: {ex.Message}"); } };
            return mi;
        }

        private static void OpenTerminal(string path)
        {
            try { Process.Start(new ProcessStartInfo { FileName = "wt.exe", Arguments = $"-d \"{path}\"", UseShellExecute = true }); }
            catch { Process.Start(new ProcessStartInfo { FileName = "cmd.exe", Arguments = $"/k cd /d \"{path}\"", UseShellExecute = true }); }
        }

        // Cut / Copy: the item goes on the clipboard as a file, so Ctrl+V in File Explorer (or the desktop) pastes or moves it.
        private static async Task PutOnClipboardAsync(string path, bool isFolder, bool move)
        {
            try
            {
                Windows.Storage.IStorageItem item = isFolder
                    ? await Windows.Storage.StorageFolder.GetFolderFromPathAsync(path)
                    : await Windows.Storage.StorageFile.GetFileFromPathAsync(path);
                var dp = new Windows.ApplicationModel.DataTransfer.DataPackage
                {
                    RequestedOperation = move
                        ? Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move
                        : Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy
                };
                dp.SetStorageItems(new[] { item });
                Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp);
                try { Windows.ApplicationModel.DataTransfer.Clipboard.Flush(); } catch { /* keeps the item after the popup closes */ }
            }
            catch (Exception ex) { Debug.WriteLine($"Clipboard: {ex.Message}"); }
        }

        // "Open with..." dialog of Windows
        private static void ShowOpenWith(string path)
        {
            var info = new SHELLEXECUTEINFO
            {
                cbSize = Marshal.SizeOf<SHELLEXECUTEINFO>(),
                lpVerb = "openas",
                lpFile = path,
                nShow = 5
            };
            ShellExecuteEx(ref info);
        }

        // Delete = to the Recycle Bin (undoable), with Windows' own confirmation.
        // SHFILEOPSTRUCT is packed to 8 bytes on 64-bit Windows, which is what this extension runs as.
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SHFILEOPSTRUCT
        {
            public IntPtr hwnd;
            public uint wFunc;
            public string pFrom;
            public string pTo;
            public ushort fFlags;
            public int fAnyOperationsAborted;
            public IntPtr hNameMappings;
            public string lpszProgressTitle;
        }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHFileOperation(ref SHFILEOPSTRUCT op);

        private static void MoveToRecycleBin(string path) => _ = Task.Run(() =>
        {
            try
            {
                var op = new SHFILEOPSTRUCT
                {
                    wFunc = 0x0003,                 // FO_DELETE
                    pFrom = path + "\0",            // the list ends with a double null
                    fFlags = 0x0040 | 0x4000        // FOF_ALLOWUNDO | FOF_WANTNUKEWARNING
                };
                SHFileOperation(ref op);
            }
            catch (Exception ex) { Debug.WriteLine($"Recycle: {ex.Message}"); }
        });

        private static void CopyText(string text)
        {
            var dp = new Windows.ApplicationModel.DataTransfer.DataPackage();
            dp.SetText(text);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp);
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SHELLEXECUTEINFO
        {
            public int cbSize; public uint fMask; public IntPtr hwnd;
            public string lpVerb, lpFile, lpParameters, lpDirectory;
            public int nShow; public IntPtr hInstApp, lpIDList;
            public string lpClass; public IntPtr hkeyClass;
            public uint dwHotKey; public IntPtr hIcon, hProcess;
        }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool ShellExecuteEx(ref SHELLEXECUTEINFO info);

        private static void ShowProperties(string path)
        {
            var info = new SHELLEXECUTEINFO
            {
                cbSize = Marshal.SizeOf<SHELLEXECUTEINFO>(),
                fMask = 0x0000000C,          // SEE_MASK_INVOKEIDLIST
                lpVerb = "properties",
                lpFile = path,
                nShow = 5                    // SW_SHOW
            };
            ShellExecuteEx(ref info);
        }
        private static bool IsCursorInWindowChain(FolderPopupWindow w, NativeMethods.POINT c)
        {
            for (; w != null; w = w._childWindow)
            {
                NativeMethods.GetWindowRect(w.GetWindowHandle(), out NativeMethods.RECT r);
                if (c.X >= r.left && c.X < r.right && c.Y >= r.top && c.Y < r.bottom)
                    return true;
            }
            return false;
        }

        // The highlight is drawn on the item itself (FolderEntry.Hot), not on its container.
        private void FolderGridView_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            foreach (var o in e.RemovedItems) if (o is FolderEntry r) r.Hot = false;
            foreach (var o in e.AddedItems) if (o is FolderEntry a) a.Hot = true;
        }

        private void FolderGridView_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
        {
            if (args.InRecycleQueue) return; // container being recycled, not shown
            if (args.ItemContainer != null)
            {
                args.ItemContainer.Width = _cellW;
                args.ItemContainer.Height = _cellH;
                args.ItemContainer.Margin = new Thickness(_cellM);
            }
            if (args.Item is not FolderEntry entry) return;
            if (entry.Icon != null || entry.FullPath == null) return; // already loaded / no icon needed

            _ = LoadEntryIconAsync(entry, _iconLoadCts.Token);
        }
        private SizeInt32 GetOffscreenSize()
        {
            var workArea = DisplayArea.Primary.WorkArea;
            return new SizeInt32(workArea.Width * 2, workArea.Height * 2);
        }

        // Select on hover: files and folders. Folders also open their subpopup after a short delay.
        // Select on hover: files and folders. Folders also open their subpopup after a short delay.
        private void ItemGrid_PointerEntered(object sender, PointerRoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not FolderEntry entry) return;

            _hoverTimer?.Stop();
            _hoverTimer = null;
            _pendingHoverEntry = null;

            // "(Empty)", "(Access denied)": nothing to select
            if (entry.FullPath is null)
            {
                FolderGridView.SelectedItem = null;
                return;
            }

            FolderGridView.SelectedItem = entry;

            if (!entry.IsFolder)
            {
                // A file closes the open subpopup after the same hover delay a folder needs to open its own
                if (_childWindow == null) return;
                _pendingHoverEntry = entry;
                var closeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(FolderSettings.HoverDelay) };
                closeTimer.Tick += (_, _) => {
                    closeTimer.Stop();
                    if (_pendingHoverEntry != entry || _hoverTimer != closeTimer) return;   // hovered away meanwhile
                    _hoverTimer = null;
                    _pendingHoverEntry = null;
                    if (_childWindow != null) CloseChildRecursive();
                };
                _hoverTimer = closeTimer;
                closeTimer.Start();
                return;
            }

            if (_childWindow?._currentFolderPath == entry.FullPath) return;   // already open

            if (!_hoverToOpenEnabled)
            {
                if (_childWindow != null) CloseChildRecursive();
                return;
            }

            _pendingHoverEntry = entry;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(FolderSettings.HoverDelay) };
            timer.Tick += (_, _) => {
                timer.Stop();
                // Guard: only open if this entry is still the pending one
                // AND the timer reference hasn't been replaced
                if (_pendingHoverEntry != entry || _hoverTimer != timer) return;
                _hoverTimer = null;
                _pendingHoverEntry = null;
                if (_childWindow?._currentFolderPath == entry.FullPath) return;   // already open (e.g. by a click)
                OpenSubWindow(entry.FullPath);
            };
            _hoverTimer = timer;
            timer.Start();
        }
        private void ItemGrid_PointerExited(object sender, PointerRoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not FolderEntry entry) return;

            if (_pendingHoverEntry == entry)
            {
                _hoverTimer?.Stop();
                _hoverTimer = null;
                _pendingHoverEntry = null;
            }

            // Keep the highlight on the item whose right-click menu is open (the pointer is on the menu, not on the item)
            if (entry == _menuEntry) return;

            // Keep the highlight on a folder whose subpopup is open, clear it otherwise
            bool childOpenForIt = entry.IsFolder && _childWindow?._currentFolderPath == entry.FullPath;
            if (!childOpenForIt && FolderGridView.SelectedItem == entry)
                FolderGridView.SelectedItem = null;
        }
        private void OnWindowActivated(object sender, WindowActivatedEventArgs e)
        {
            if (e.WindowActivationState == WindowActivationState.Deactivated)
            {
                if (_pooled) return;
                if (_parentWindow != null) return;  // children do nothing
                if (HostManaged) return;
                if (_focusTimer != null) return;    // timer already running
                if (_isClosing) return;
                StartFocusTimer();
            }
            else if (e.WindowActivationState == WindowActivationState.CodeActivated ||
                     e.WindowActivationState == WindowActivationState.PointerActivated)
            {
                if (!_allWindows.Contains(this))
                    _allWindows.Add(this);
            }
        }

        // ── Focus timer ────────────────────────────────────────────────────────
        private void TriggerContentAnimation()
        {
            if (!FolderSettings.ContentAnimation)
            {
                StopEntranceStoryboard();
                ResetContentTransform();
                MainGrid.Opacity = 1;
                return;
            }
            MainGrid.Opacity = 1;

            NativeMethods.GetCursorPos(out NativeMethods.POINT cursor);
            IntPtr monitor = NativeMethods.MonitorFromPoint(cursor, NativeMethods.MONITOR_DEFAULTTONEAREST);
            var mi = new NativeMethods.MONITORINFO
            {
                cbSize = (uint)Marshal.SizeOf<NativeMethods.MONITORINFO>()
            };
            NativeMethods.GetMonitorInfo(monitor, ref mi);

            bool workEqualsMonitor =
                mi.rcWork.top == mi.rcMonitor.top && mi.rcWork.bottom == mi.rcMonitor.bottom &&
                mi.rcWork.left == mi.rcMonitor.left && mi.rcWork.right == mi.rcMonitor.right;

            bool slideOnX = false;
            double slideFrom = 40;

            if (!workEqualsMonitor)
            {
                if (mi.rcWork.left > mi.rcMonitor.left) { slideOnX = true; slideFrom = -40; }
                else if (mi.rcWork.right < mi.rcMonitor.right) { slideOnX = true; slideFrom = 40; }
                else if (mi.rcWork.top > mi.rcMonitor.top) { slideOnX = false; slideFrom = -40; }
                else { slideOnX = false; slideFrom = 40; }
            }
            // bottom taskbar (workEqualsMonitor) → slide up from below
            // no else needed: defaults already set to slideOnX=false, slideFrom=40

            var transform = new Microsoft.UI.Xaml.Media.TranslateTransform
            {
                X = slideOnX ? slideFrom : 0,
                Y = slideOnX ? 0 : slideFrom
            };
            // The card behind the items and the header stay still (like the main popup): only the items move.
            FolderGridView.RenderTransform = transform;
            FolderGridView.Opacity = 0;

            var sb = new Storyboard();

            var slideAnim = new DoubleAnimation
            {
                From = slideFrom,
                To = 0,
                Duration = new Duration(TimeSpan.FromMilliseconds(350)),
                EasingFunction = new CircleEase { EasingMode = EasingMode.EaseOut }
            };
            Storyboard.SetTarget(slideAnim, transform);
            Storyboard.SetTargetProperty(slideAnim, slideOnX ? "X" : "Y");

            var fadeAnim = new DoubleAnimation
            {
                From = 0,
                To = 1,
                Duration = new Duration(TimeSpan.FromMilliseconds(150))
            };
            Storyboard.SetTarget(fadeAnim, FolderGridView);
            Storyboard.SetTargetProperty(fadeAnim, "Opacity");

            sb.Children.Add(slideAnim);
            sb.Children.Add(fadeAnim);
            _entranceStoryboard = sb;
            _entranceStarted = true;
            sb.Begin();
        }

        // Items back to rest: no slide, fully visible
        private void ResetContentTransform()
        {
            FolderGridView.RenderTransform = null;
            FolderGridView.Opacity = 1;
        }

        private void StopEntranceStoryboard()
        {
            if (_entranceStarted && _entranceStoryboard != null)
            {
                try { _entranceStoryboard.Stop(); } catch { }
                _entranceStoryboard = null;
                _entranceStarted = false;
            }
        }
        private void StartFocusTimer()
        {
            if (_parentWindow != null) { _parentWindow.StartFocusTimer(); return; }
            if (HostManaged) return;
            var old = Interlocked.Exchange(ref _focusTimer, null);
            old?.Dispose();

            Timer newTimer = null;
            newTimer = new Timer(_ => {
                if (_flyoutOpen) return;
                if ((DateTime.Now - _lastChildOpenTime).TotalMilliseconds < 400) return;
                IntPtr foreground = NativeMethods.GetForegroundWindow();
                bool anyFocused = IsAnywhereInChain(foreground);
                if (!anyFocused)
                {
                    DispatcherQueue.TryEnqueue(() => {
                        StopFocusTimer();
                        CloseAllWindows();
                    });
                }
            }, null, 50, 50);

            Interlocked.Exchange(ref _focusTimer, newTimer);
        }

        private void StopFocusTimer()
        {
            if (_parentWindow != null) { _parentWindow.StopFocusTimer(); return; }
            var t = Interlocked.Exchange(ref _focusTimer, null);
            t?.Dispose();
        }

        private bool IsAnywhereInChain(IntPtr hwnd)
        {
            if (this.GetWindowHandle() == hwnd) return true;
            if (_childWindow != null && _childWindow.IsAnywhereInChain(hwnd)) return true;
            return false;
        }

        private void UpdateLastChildOpenTime()
        {
            _lastChildOpenTime = DateTime.Now;
            _parentWindow?.UpdateLastChildOpenTime();
        }

        // ── Close all ──────────────────────────────────────────────────────────

        private void CloseAllWindows()
        {
            if (_parentWindow != null) { _parentWindow.CloseAllWindows(); return; }
            if (HostManaged) { CloseAllAnimated(); RaiseCloseRequested(); return; }
            if (_isClosing) return;
            _isClosing = true;

            CloseChildRecursive();
            FolderGridView.SelectedItem = null;
            StopEntranceStoryboard();

            AnimateWindowSlideDown(this.GetWindowHandle(), () => {
                DispatcherQueue.TryEnqueue(() => {
                    NativeMethods.ShowWindow(this.GetWindowHandle(), NativeMethods.SW_HIDE);
                    NativeMethods.PositionWindowOffScreen(this.GetWindowHandle());
                    _isClosing = false;
                });
            });
        }


        // Blue indicator: only the folder whose subpopup is open shows it
        private void SetSubOpen(string folderPath)
        {
            foreach (var e in _entries)
                e.SubOpen = folderPath != null && e.IsFolder && e.FullPath == folderPath;
        }

        private void CloseChildRecursive()
        {
            SetSubOpen(null);
            if (_childWindow == null) return;
            var child = _childWindow;
            child.CloseChildRecursive();
            NativeMethods.ShowWindow(child.GetWindowHandle(), NativeMethods.SW_HIDE);
            NativeMethods.PositionWindowOffScreen(child.GetWindowHandle());
            _allWindows.Remove(child);
            child._parentWindow = null;
            _childWindow = null;
            ReleaseToPool(child);
        }

        // ── Sub popup window pool ──────────────────────────────────────────────

        private static FolderPopupWindow CreateChild(FolderPopupWindow parent)
        {
            var win = new FolderPopupWindow(parent: parent);
            NativeMethods.PositionWindowOffScreen(win.GetWindowHandle());
            int disableTransitions = 1;   // 1 = disable the DWM show/hide fade
            NativeMethods.DwmSetWindowAttribute(win.GetWindowHandle(),
               NativeMethods.DWMWA_TRANSITIONS_FORCEDISABLED,
               ref disableTransitions, sizeof(int));
            return win;
        }

        private static FolderPopupWindow RentChild(FolderPopupWindow parent)
        {
            if (_childPool.Count == 0) return CreateChild(parent);

            var win = _childPool.Pop();
            win._pooled = false;
            win._parentWindow = parent;
            win._isClosing = false;
            if (win.Content is FrameworkElement fe) fe.RequestedTheme = _hostTheme;   // the theme may have changed while it waited
            if (!_allWindows.Contains(win)) _allWindows.Add(win);
            return win;
        }

        // Hides nothing (the caller already did): stops what the window was doing for its last folder and parks it.
        private static void ReleaseToPool(FolderPopupWindow w)
        {
            w._openSeq++;
            w._pooled = true;
            w._parentWindow = null;
            Interlocked.Exchange(ref w._focusTimer, null)?.Dispose();
            w._hoverTimer?.Stop(); w._hoverTimer = null; w._pendingHoverEntry = null;
            w._menuEntry = null;
            try { w._iconLoadCts.Cancel(); } catch { }   // a LoadFolder still running for it stops
            w.StopEntranceStoryboard();
            w._search.Reset();
            w.FolderGridView.SelectedItem = null;
            w._currentFolderPath = null;
            w._entries.Clear();                          // do not keep a big folder's items alive while parked
            w.ScrollListToTop();                         // the next folder must not open scrolled where this one was

            if (_childPool.Count < ChildPoolMax) _childPool.Push(w);
            else { _allWindows.Remove(w); w.Close(); }
        }

        private void ScrollListToTop()
        {
            try { if (FindScrollViewer(FolderGridView) is { } sv) sv.ChangeView(0, 0, null, true); }
            catch { }
        }

        private static ScrollViewer FindScrollViewer(DependencyObject d)
        {
            int n = VisualTreeHelper.GetChildrenCount(d);
            for (int i = 0; i < n; i++)
            {
                var c = VisualTreeHelper.GetChild(d, i);
                if (c is ScrollViewer sv) return sv;
                if (FindScrollViewer(c) is { } r) return r;
            }
            return null;
        }

        // Builds one spare sub popup window when the UI thread is idle, so the next sub popup does not pay for it.
        private void WarmChildPool()
        {
            if (_childPool.Count > 0) return;
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                if (_childPool.Count > 0) return;
                try
                {
                    var spare = CreateChild(this);
                    spare._parentWindow = null;
                    spare._pooled = true;
                    _childPool.Push(spare);
                }
                catch (Exception ex) { Debug.WriteLine($"WarmChildPool: {ex.Message}"); }
            });
        }

        // ── Slide animations ───────────────────────────────────────────────────

        private void AnimateWindowSlideDown(IntPtr hWnd, Action onComplete)
        {
            // Cancel any slide and remove TOPMOST atomically: a slide-up on its last iteration fails the check
            // under the lock and cannot restore TOPMOST afterwards.
            int downSeq;
            lock (_zLock)
            {
                downSeq = Interlocked.Increment(ref _slideSeq);
                NativeMethods.SetWindowPos(hWnd, NativeMethods.HWND_NOTOPMOST, 0, 0, 0, 0,
                    NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
            }

            NativeMethods.GetWindowRect(hWnd, out NativeMethods.RECT rect);
            int startX = rect.left;
            int startY = rect.top;
            int windowWidth = rect.right - rect.left;
            int windowHeight = rect.bottom - rect.top;

            NativeMethods.POINT cursor = _hostCursor ?? (NativeMethods.GetCursorPos(out var p) ? p : default);
            IntPtr monitor = NativeMethods.MonitorFromPoint(cursor, NativeMethods.MONITOR_DEFAULTTONEAREST);
            var mi = new NativeMethods.MONITORINFO { cbSize = (uint)Marshal.SizeOf<NativeMethods.MONITORINFO>() };
            NativeMethods.GetMonitorInfo(monitor, ref mi);

            bool workEqualsMonitor =
                mi.rcWork.top == mi.rcMonitor.top && mi.rcWork.bottom == mi.rcMonitor.bottom &&
                mi.rcWork.left == mi.rcMonitor.left && mi.rcWork.right == mi.rcMonitor.right;

            int endX = startX, endY = startY;
            if (!workEqualsMonitor)
            {
                if (mi.rcWork.left > mi.rcMonitor.left) endX = startX - windowWidth;
                else if (mi.rcWork.right < mi.rcMonitor.right) endX = startX + windowWidth;
                else if (mi.rcWork.top > mi.rcMonitor.top) endY = startY - windowHeight;
                else endY = startY + windowHeight + SLIDE_EXTRA_OFFSET;   // fully behind the taskbar
            }
            else
            {
                endY = startY + windowHeight + SLIDE_EXTRA_OFFSET;
            }

            int intervalMs = GetRefreshIntervalMs(hWnd);
            int steps = Math.Max(1, 150 / intervalMs);
            int currentStep = 0;

            Timer timer = null;
            timer = new Timer(_ => {
                if (downSeq != Volatile.Read(ref _slideSeq)) { timer?.Dispose(); return; }
                currentStep++;
                double t = Math.Min(1.0, (double)currentStep / steps);   // overlapping ticks must not pass 1 (Sqrt gives NaN)
                double ease = 1 - Math.Sqrt(1 - Math.Pow(t, 2));   // accelerates toward the taskbar, like PopupWindow
                int cx = (int)(startX + (endX - startX) * ease);
                int cy = (int)(startY + (endY - startY) * ease);
                NativeMethods.SetWindowPos(hWnd, IntPtr.Zero, cx, cy, 0, 0,
                    NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);

                if (currentStep >= steps)
                {
                    onComplete?.Invoke();
                    timer?.Dispose();
                }
            }, null, intervalMs, intervalMs);
        }
        private void AnimateWindowSlideUp(IntPtr hWnd, Action onComplete = null)
        {
            // Same lock: an older slide-up that already passed its check cannot set TOPMOST after this NOTOPMOST.
            int slideSeq;
            lock (_zLock)
            {
                slideSeq = Interlocked.Increment(ref _slideSeq);
                NativeMethods.SetWindowPos(hWnd, NativeMethods.HWND_NOTOPMOST, 0, 0, 0, 0,
                    NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
            }

            NativeMethods.GetWindowRect(hWnd, out NativeMethods.RECT rect);
            int finalX = rect.left, finalY = rect.top;
            int w = rect.right - rect.left, h = rect.bottom - rect.top;

            NativeMethods.POINT cursor = _hostCursor ?? (NativeMethods.GetCursorPos(out var p) ? p : default);
            IntPtr monitor = NativeMethods.MonitorFromPoint(cursor, NativeMethods.MONITOR_DEFAULTTONEAREST);
            var mi = new NativeMethods.MONITORINFO { cbSize = (uint)Marshal.SizeOf<NativeMethods.MONITORINFO>() };
            NativeMethods.GetMonitorInfo(monitor, ref mi);

            bool same =
                mi.rcWork.top == mi.rcMonitor.top && mi.rcWork.bottom == mi.rcMonitor.bottom &&
                mi.rcWork.left == mi.rcMonitor.left && mi.rcWork.right == mi.rcMonitor.right;

            int startX = finalX, startY = finalY;
            if (!same)
            {
                if (mi.rcWork.left > mi.rcMonitor.left) startX = finalX - w;
                else if (mi.rcWork.right < mi.rcMonitor.right) startX = finalX + w;
                else if (mi.rcWork.top > mi.rcMonitor.top) startY = finalY - h;
                else startY = finalY + h + SLIDE_EXTRA_OFFSET;
            }
            else startY = finalY + h + SLIDE_EXTRA_OFFSET;

            NativeMethods.SetWindowPos(hWnd, IntPtr.Zero, startX, startY, 0, 0,
                NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
            NativeMethods.ShowWindow(hWnd, NativeMethods.SW_SHOWNOACTIVATE);

            const double durationMs = 200;

            _ = Task.Run(() => {
                Thread.CurrentThread.Priority = ThreadPriority.Highest;
                var clock = Stopwatch.StartNew();
                int lastX = startX, lastY = startY;
                bool early = false;
                while (true)
                {
                    if (slideSeq != Volatile.Read(ref _slideSeq)) break;
                    double t = Math.Min(1.0, clock.Elapsed.TotalMilliseconds / durationMs);
                    double ease = 1 - Math.Pow(1 - t, 3);   // cubic ease-out
                    int cx = (int)Math.Round(startX + (finalX - startX) * ease);
                    int cy = (int)Math.Round(startY + (finalY - startY) * ease);

                    if (cx != lastX || cy != lastY)
                    {
                        NativeMethods.SetWindowPos(hWnd, IntPtr.Zero, cx, cy, 0, 0,
                            NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
                        lastX = cx; lastY = cy;
                    }
                    NativeMethods.DwmFlush();

                    if (!early && ease >= 0.9)
                    {
                        early = true;
                        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.High, () => onComplete?.Invoke());
                    }
                    if (t >= 1.0)
                    {
                        lock (_zLock)
                        {
                            if (slideSeq == Volatile.Read(ref _slideSeq))
                                NativeMethods.SetWindowPos(hWnd, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0,
                                    NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
                        }
                        break;
                    }
                }
            });
        }
        private static int GetRefreshIntervalMs(IntPtr hWnd)
        {
            try
            {
                IntPtr monitor = NativeMethods.MonitorFromWindow(hWnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
                NativeMethods.MONITORINFOEX monitorInfo = new NativeMethods.MONITORINFOEX();
                monitorInfo.cbSize = Marshal.SizeOf(typeof(NativeMethods.MONITORINFOEX));
                NativeMethods.GetMonitorInfo(monitor, ref monitorInfo);
                NativeMethods.DEVMODE devMode = new NativeMethods.DEVMODE();
                devMode.dmSize = (short)Marshal.SizeOf(typeof(NativeMethods.DEVMODE));
                if (NativeMethods.EnumDisplaySettings(monitorInfo.szDevice, -1, ref devMode))
                {
                    int refreshRate = (int)devMode.dmDisplayFrequency;
                    if (refreshRate > 0) return 1000 / refreshRate;
                }
            }
            catch { }
            return 16;
        }

        // ── Subclassing ────────────────────────────────────────────────────────

        private void SubclassWindow()
        {
            _subclassProc = new NativeMethods.SubclassProc(SubclassProc);
            NativeMethods.SetWindowSubclass(_hwnd, _subclassProc, SUBCLASS_ID, IntPtr.Zero);
        }

        private IntPtr SubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam,
                                     IntPtr uIdSubclass, IntPtr dwRefData)
        {
            if (msg == NativeMethods.WM_COPYDATA)
            {
                try
                {
                    var cds = (NativeMethods.COPYDATASTRUCT)Marshal.PtrToStructure(
                        lParam, typeof(NativeMethods.COPYDATASTRUCT));
                    if (cds.dwData == (IntPtr)100)
                    {
                        string path = Marshal.PtrToStringUni(cds.lpData);
                        this.DispatcherQueue.TryEnqueue(async () => {
                            try
                            {
                                if (!_allWindows.Contains(this))
                                    _allWindows.Add(this);

                                _isClosing = false;
                                await LoadFolder(path);
                                NativeMethods.PositionWindowAboveTaskbar(hWnd, show: false);
                                MainGrid.Opacity = 0;
                                AnimateWindowSlideUp(hWnd, onComplete: TriggerContentAnimation);
                                NativeMethods.SetForegroundWindow(_hwnd);
                            }
                            catch (Exception ex) { Debug.WriteLine($"Error: {ex.Message}"); }
                        });
                        return (IntPtr)1;
                    }
                }
                catch (Exception ex) { Debug.WriteLine($"SubclassProc error: {ex.Message}"); }
            }
            return NativeMethods.DefSubclassProc(hWnd, msg, wParam, lParam);
        }

        // ── Folder loading ─────────────────────────────────────────────────────
        private CancellationTokenSource _iconLoadCts = new();
        private static readonly SemaphoreSlim _iconLoadSemaphore = new SemaphoreSlim(6, 6);

        public async Task LoadFolder(string folderPath)
        {
            _currentFolderPath = folderPath;
            _isOptionsView = false;
            _search.Reset();

            _iconLoadCts.Cancel();
            _iconLoadCts = new CancellationTokenSource();
            var token = _iconLoadCts.Token;
            string? shellPath = ShellSpace.IsParsing(folderPath) ? folderPath : ShellSpace.Resolve(folderPath);
            _shellTitle = null;
            _entries.Clear();

            string sortMode = SortFor(folderPath);   // the user's pick from the right-click menu, else the look chosen for this folder (Folder tab)
            _sortMode = sortMode;
            List<FolderEntry> loaded;
            try
            {
                loaded = await Task.Run(() => {
                    if (shellPath != null)
                    {
                        if (ShellSpace.List(shellPath) is not { } r)
                            return new List<FolderEntry> { new FolderEntry { Name = "(Access denied)", Glyph = "\uE8A5", FullPath = null } };
                        _shellTitle = r.Title;
                        var all = r.Items.Select(c => new FolderEntry
                        {
                            Name = c.Name,
                            FullPath = c.FullPath,
                            IsFolder = c.IsFolder,
                            Modified = c.Modified,
                            Pidl = c.Pidl,
                            Glyph = c.IsFolder ? "\uE8B7" : GetFileTypeGlyph(c.Name)
                        });
                        return FolderSort.Apply(all, sortMode, e => e.Name, e => e.IsFolder, e => e.Modified);
                    }
                    var dirs = new List<FolderEntry>();
                    var files = new List<FolderEntry>();

                    IEnumerator<FileSystemInfo> enumerator;
                    try
                    {
                        enumerator = new DirectoryInfo(folderPath).EnumerateFileSystemInfos().GetEnumerator();
                    }
                    catch (UnauthorizedAccessException)
                    {
                        // This folder itself denies listing (e.g. Cookies) — same as a top-level access-denied folder
                        return new List<FolderEntry> { new FolderEntry { Name = "(Access denied)", Glyph = "\uE8A5", FullPath = null } };
                    }

                    using (enumerator)
                    {
                        while (true)
                        {
                            FileSystemInfo info;
                            try
                            {
                                if (!enumerator.MoveNext()) break;
                                info = enumerator.Current;
                            }
                            catch (UnauthorizedAccessException)
                            {
                                continue; // skip this entry (e.g. restricted junctions like PrintHood), keep going
                            }

                            if ((info.Attributes & FileAttributes.Directory) != 0)
                                dirs.Add(new FolderEntry { Name = info.Name, FullPath = info.FullName, IsFolder = true, Glyph = "\uE8B7", Modified = info.LastWriteTime });
                            else
                                files.Add(new FolderEntry { Name = info.Name, FullPath = info.FullName, IsFolder = false, Glyph = GetFileTypeGlyph(info.Name), Modified = info.LastWriteTime });
                        }
                    }

                    return FolderSort.Apply(dirs.Concat(files), sortMode, e => e.Name, e => e.IsFolder, e => e.Modified);
                }, token);
            }
            catch (UnauthorizedAccessException)
            {
                loaded = new List<FolderEntry> { new FolderEntry { Name = "(Access denied)", Glyph = "\uE8A5", FullPath = null } };
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (token.IsCancellationRequested) return;

            if (loaded.Count == 0)
                loaded.Add(new FolderEntry { Name = "(Empty)", Glyph = "\uE8A5", FullPath = null });

            // "(Empty)" / "(Access denied)" alone: a plain full-width row, whatever the look is
            ApplyMetrics(wide: loaded.All(e => e.FullPath == null), itemCount: loaded.Count);
            foreach (var entry in loaded)
                entry.Appearance = _look;
            ApplyHeader(folderPath);

            FolderGridView.ItemsSource = null;
            foreach (var entry in loaded)
                _entries.Add(entry);
            FolderGridView.ItemsSource = _entries;


            ResizeToFit();
        }


        private async Task LoadEntryIconsAsync(CancellationToken token)
        {
            // Fire all icon loads immediately, no batching delay
            var tasks = _entries
                .Where(e => e.FullPath != null)
                .Select(e => LoadEntryIconAsync(e, token));

            await Task.WhenAll(tasks);

            if (!token.IsCancellationRequested)
                IconCache.SaveIconCache();
        }


        // A folder with an icon of its own: a drive (C:\), or a special folder (Documents, Downloads...) which has a desktop.ini.
        // Every other folder shares one generic icon (see "__folder__" below).
        private static bool HasOwnFolderIcon(string path)
        {
            try
            {
                string p = path.TrimEnd('\\');
                string root = (Path.GetPathRoot(path) ?? "").TrimEnd('\\');
                if (root.Length > 0 && string.Equals(root, p, StringComparison.OrdinalIgnoreCase)) return true;
                return File.Exists(Path.Combine(path, "desktop.ini"));
            }
            catch { return false; }
        }

        private async Task LoadShellIconAsync(FolderEntry entry, CancellationToken token, string path = null)
        {
            string key = $"shell:{path ?? entry.FullPath}|{entry.Name}";
            if (_typeIconCache.TryGetValue(key, out var cached))
            {
                DispatcherQueue.TryEnqueue(() => entry.Icon = cached);
                return;
            }

            var png = await ShellIcon.GetPngAsync(path ?? entry.FullPath!, 64, entry.Pidl).ConfigureAwait(false);
            if (png == null || token.IsCancellationRequested) return;

            DispatcherQueue.TryEnqueue(async () =>
            {
                try
                {
                    using var ms = new MemoryStream(png);
                    using var ras = ms.AsRandomAccessStream();
                    var bmp = new BitmapImage { DecodePixelWidth = 64 };
                    await bmp.SetSourceAsync(ras);
                    _typeIconCache[key] = bmp;
                    entry.Icon = bmp;
                }
                catch { }
            });
        }


        private async Task LoadEntryIconAsync(FolderEntry entry, CancellationToken token)
        {
            await _iconLoadSemaphore.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (token.IsCancellationRequested) return;
                if (entry.FullPath == null || entry.FullPath == "__back__") return;
                if (entry.Pidl != null || ShellSpace.IsParsing(entry.FullPath)) { await LoadShellIconAsync(entry, token); return; }
                string realPath = ResolveRealPath(entry, out bool isFolder);
                if (realPath == null) return;
                if (isFolder && HasOwnFolderIcon(realPath)) { await LoadShellIconAsync(entry, token, realPath); return; }

                string cacheKey = isFolder
                    ? "__folder__"
                    : (Path.GetExtension(realPath).ToLowerInvariant() is var ext &&
                       ext is ".lnk" or ".exe" or ".msi" or ".url"
                           ? realPath   // unique per file
                           : (string.IsNullOrEmpty(ext) ? "__noext__" : ext));

                // Fast path: already cached
                if (_typeIconCache.TryGetValue(cacheKey, out var cached))
                {
                    DispatcherQueue.TryEnqueue(() => entry.Icon = cached);
                    return;
                }

                // Dedup: if another task is already loading this key, await it
                var bmp = await _iconInFlight.GetOrAdd(cacheKey, _ => LoadBitmapForKeyAsync(cacheKey, realPath, isFolder, token))
                                             .ConfigureAwait(false);

                _iconInFlight.TryRemove(cacheKey, out _);

                if (bmp != null && !token.IsCancellationRequested)
                {
                    _typeIconCache.TryAdd(cacheKey, bmp);
                    DispatcherQueue.TryEnqueue(() => entry.Icon = bmp);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Debug.WriteLine($"LoadEntryIconAsync: {ex.Message}"); }
            finally { _iconLoadSemaphore.Release(); }
        }

        private async Task<BitmapImage> LoadBitmapForKeyAsync(string cacheKey, string realPath, bool isFolder, CancellationToken token)
        {
            const int maxAttempts = 3;
            for (int attempt = 0; attempt < maxAttempts; attempt++)
            {
                if (token.IsCancellationRequested) return null;
                try
                {
                    string iconPath = isFolder
                        ? await IconCache.GetFolderIconPathAsync(realPath).ConfigureAwait(false)
                        : await IconCache.GetIconPathAsync(realPath).ConfigureAwait(false);

                    if (string.IsNullOrEmpty(iconPath) || !File.Exists(iconPath))
                    {
                        if (attempt < maxAttempts - 1)
                            await Task.Delay(50 * (attempt + 1), token).ConfigureAwait(false);
                        continue;
                    }

                    var bmp = await LoadBitmapAsync(iconPath, token).ConfigureAwait(false);
                    if (bmp != null) return bmp;
                }
                catch (OperationCanceledException) { return null; }
                catch (Exception ex) { Debug.WriteLine($"LoadBitmapForKeyAsync attempt {attempt}: {ex.Message}"); }

                if (attempt < maxAttempts - 1)
                    await Task.Delay(50 * (attempt + 1), token).ConfigureAwait(false);
            }
            return null;
        }
        private static string ResolveRealPath(FolderEntry entry, out bool isFolder)
        {
            isFolder = false;
            if (entry.FullPath == null || entry.FullPath.StartsWith("__back__")) return null;

            string path;
            if (!entry.FullPath.StartsWith("__"))
            {
                path = entry.FullPath;
                isFolder = entry.IsFolder;
            }
            else if (entry.FullPath.StartsWith("__open__:"))
            {
                path = entry.FullPath["__open__:".Length..];
                isFolder = Directory.Exists(path);
            }
            else if (entry.FullPath.StartsWith("__location__:"))
            {
                path = Path.GetDirectoryName(entry.FullPath["__location__:".Length..]);
                isFolder = true;
            }
            else if (entry.FullPath.StartsWith("__copy__:"))
            {
                path = entry.FullPath["__copy__:".Length..];
                isFolder = Directory.Exists(path);
            }
            else return null;

            return path;
        }

        // Optimized LoadBitmapAsync — reuse byte[] stream directly
        private async Task<BitmapImage> LoadBitmapAsync(string iconPath, CancellationToken token)
        {
            byte[] bytes;
            try
            {
                bytes = await Task.Run(() => File.ReadAllBytes(iconPath), token).ConfigureAwait(false);
            }
            catch { return null; }

            if (token.IsCancellationRequested) return null;

            var tcs = new TaskCompletionSource<BitmapImage>(TaskCreationOptions.RunContinuationsAsynchronously);
            DispatcherQueue.TryEnqueue(async () => {
                try
                {
                    using var ms = new System.IO.MemoryStream(bytes);
                    using var stream = ms.AsRandomAccessStream();
                    var bmp = new BitmapImage { DecodePixelWidth = 64 };
                    await bmp.SetSourceAsync(stream);
                    tcs.TrySetResult(bmp);
                }
                catch { tcs.TrySetResult(null); }
            });
            return await tcs.Task.ConfigureAwait(false);
        }

        // ── Item click ─────────────────────────────────────────────────────────

        private void FolderGridView_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is not FolderEntry entry || entry.FullPath is null) return;

            // the click decides now: a pending hover-open must not fire afterwards and reopen the same folder
            _hoverTimer?.Stop(); _hoverTimer = null; _pendingHoverEntry = null;

            bool ctrl = Microsoft.UI.Input.InputKeyboardSource
                .GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control)
                .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

            if (ctrl) { ShowOptions(entry); return; }
            if (_isOptionsView) return;

            OpenEntry(entry);
        }

        private void OpenEntry(FolderEntry entry)
        {
            bool alreadyOpen = entry.IsFolder && _childWindow != null && entry.FullPath == _childWindow._currentFolderPath;

            if (_childWindow != null && !alreadyOpen)
                CloseChildRecursive();

            if (entry.IsFolder)
            {
                if (!alreadyOpen)
                    OpenSubWindow(entry.FullPath);
                else
                    NativeMethods.SetForegroundWindow(_childWindow._hwnd);
            }
            else
            {
                CloseAllWindows();
                TryOpenFile(entry.FullPath);
            }
        }
        public void CloseAllAnimated()
        {
            _showSeq++;
            var hWnd = this.GetWindowHandle();
            if (!_directMode || !FolderSettings.WindowAnimation || !NativeMethods.IsWindowVisible(hWnd))
            {
                _directMode = false;
                CloseAll();
                return;
            }
            if (_directClosing) return;
            _directClosing = true;

            CloseChildRecursive();
            // No StopEntranceStoryboard() here: Stop() reverts the items to invisible before the slide.
            // CloseAll() stops it after the window is gone.
            AnimateWindowSlideDown(hWnd, () => DispatcherQueue.TryEnqueue(() => {
                if (!_directClosing) return;      // reopened while sliding out
                _directClosing = false;
                _directMode = false;
                CloseAll();                       // normal cleanup after the slide
            }));
        }


        private void ForceHeight()
        {
            int want = GetContentHeight();
            int frame = Math.Max(0, AppWindow.Size.Height - AppWindow.ClientSize.Height);
            if (AppWindow.ClientSize.Height != want)
                AppWindow.Resize(new SizeInt32(AppWindow.Size.Width, want + frame));
        }
        public async Task ShowDirectAsync(string path, int cursorX, int cursorY, Action<IntPtr> place)
        {
            int seq = ++_showSeq;
            if (!_allWindows.Contains(this)) _allWindows.Add(this);
            _isClosing = false;
            var cursor = new NativeMethods.POINT { X = cursorX, Y = cursorY };
            _hostCursor = cursor;
            _directMode = true;
            _directClosing = false;

            await LoadFolder(path);
            StopEntranceStoryboard();
            ResetContentTransform();

            var hWnd = this.GetWindowHandle();
            NativeMethods.ShowWindow(hWnd, NativeMethods.SW_HIDE);
            int dis = 1;
            NativeMethods.DwmSetWindowAttribute(hWnd, NativeMethods.DWMWA_TRANSITIONS_FORCEDISABLED, ref dis, sizeof(int));

            MainGrid.Opacity = FolderSettings.ContentAnimation ? 0 : 1;
            MainGrid.UpdateLayout();
            var compositor = ElementCompositionPreview.GetElementVisual(MainGrid).Compositor;
            await compositor.RequestCommitAsync();
            if (seq != _showSeq || !_directMode || _directClosing) return;

            if (place != null) place(hWnd);
            else PlaceAboveTaskbar(hWnd, cursor);
            ResizeToFit();   // now on the target monitor: size again at its DPI
            if (place != null) place(hWnd);
            else PlaceAboveTaskbar(hWnd, cursor);

            if (FolderSettings.WindowAnimation)
            {
                AnimateWindowSlideUp(hWnd, onComplete: TriggerContentAnimation);

            }
            else
            {
                NativeMethods.SetWindowPos(hWnd, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0,
                    NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
                NativeMethods.ShowWindow(hWnd, NativeMethods.SW_SHOWNOACTIVATE);
                TriggerContentAnimation();
            }

            DwmAcrylic.Refresh(hWnd);
            PopupSearch.TakeFocus(this, MainGrid);
            //WarmChildPool();
        }
        private void ShowOptions(FolderEntry entry)
        {
            _search.Close();
            _isOptionsView = true;
            _entries.Clear();
            ApplyMetrics(wide: true);   // plain full-width rows, so the options stay readable in any look

            FolderEntry Opt(string optName, string optGlyph, string optPath) =>
                new FolderEntry { Name = optName, Glyph = optGlyph, FullPath = optPath, Appearance = _look };

            _entries.Add(Opt(entry.Name, entry.Glyph, null));
            _entries.Add(Opt("── Back ──", "\uE72B", "__back__"));

            if (entry.IsFolder)
            {
                _entries.Add(Opt("Open folder", "\uE8B7", "__open__:" + entry.FullPath));
                _entries.Add(Opt("Copy path", "\uE8C8", "__copy__:" + entry.FullPath));
            }
            else
            {
                _entries.Add(Opt("Open", "\uE8A7", "__open__:" + entry.FullPath));
                _entries.Add(Opt("Open file location", "\uE8DA", "__location__:" + entry.FullPath));
                _entries.Add(Opt("Copy path", "\uE8C8", "__copy__:" + entry.FullPath));
            }
            ResizeToFit();
            ClampToWorkArea();

            FolderGridView.ItemClick -= FolderGridView_ItemClick;
            FolderGridView.ItemClick += OptionsListView_ItemClick;
            _ = LoadEntryIconsAsync(_iconLoadCts.Token);
        }

        private void OptionsListView_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is not FolderEntry entry) return;

            FolderGridView.ItemClick -= OptionsListView_ItemClick;
            FolderGridView.ItemClick += FolderGridView_ItemClick;

            if (entry.FullPath == "__back__")
            {
                _ = LoadFolder(_currentFolderPath);
                return;
            }

            if (entry.FullPath?.StartsWith("__open__:") == true)
            {
                string path = entry.FullPath["__open__:".Length..];
                CloseAllWindows();
                TryOpenFile(path);
            }
            else if (entry.FullPath?.StartsWith("__location__:") == true)
            {
                string path = entry.FullPath["__location__:".Length..];
                CloseAllWindows();
                TryOpenFile(Path.GetDirectoryName(path));
            }
            else if (entry.FullPath?.StartsWith("__copy__:") == true)
            {
                string path = entry.FullPath["__copy__:".Length..];
                var dp = new Windows.ApplicationModel.DataTransfer.DataPackage();
                dp.SetText(path);
                Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp);
            }
        }

        // ── Sub-window ─────────────────────────────────────────────────────────

        private async void OpenSubWindow(string folderPath)
        {
            if (_childWindow != null)
                CloseChildRecursive();

            var win = RentChild(this);   // a pooled window when there is one: no XAML / backdrop setup
            int seq = ++win._openSeq;
            _childWindow = win;
            bool wasShownBefore = win._hasBeenShown;

            await win.LoadFolder(folderPath);

            if (_childWindow != win || win._openSeq != seq) return; // hovered away / another subfolder opened while this one was loading

            // land the hidden child on the parent's monitor, then size it at that monitor's DPI
            NativeMethods.GetWindowRect(_hwnd, out NativeMethods.RECT parentRect);
            NativeMethods.SetWindowPos(win.GetWindowHandle(), IntPtr.Zero, parentRect.left, parentRect.top, 0, 0,
                NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
            win.ResizeToFit();

            PositionChildWindow(win, folderPath);

            // Show the window cloaked, let the acrylic backdrop and content render one frame,
            // then uncloak. This hides the opaque -> acrylic flicker.
            var childHwnd = win.GetWindowHandle();
            int cloak = 1;
            NativeMethods.DwmSetWindowAttribute(childHwnd, 13 /* DWMWA_CLOAK */, ref cloak, sizeof(int));

            NativeMethods.SetWindowPos(childHwnd, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
            NativeMethods.ShowWindow(childHwnd, NativeMethods.SW_SHOWNOACTIVATE);
            win.MainGrid.Opacity = 0;
            win.MainGrid.UpdateLayout();
            win.ScrollListToTop();
            try
            {
                var compositor = ElementCompositionPreview.GetElementVisual(win.MainGrid).Compositor;
                await compositor.RequestCommitAsync();
                // Only a window shown for the first time needs the extra pause to settle its acrylic backdrop; a reused one has it already.
                if (!wasShownBefore) await Task.Delay(50);
            }
            catch { }

            if (_childWindow != win || win._openSeq != seq) return;   // closed meanwhile: it is hidden and parked, leave it cloaked
            DwmAcrylic.Refresh(childHwnd);
            cloak = 0;
            NativeMethods.DwmSetWindowAttribute(childHwnd, 13, ref cloak, sizeof(int));
            win._hasBeenShown = true;
            SetSubOpen(folderPath);
            PopupSearch.TakeFocus(win, win.MainGrid);
            win.TriggerContentAnimation();

            UpdateLastChildOpenTime();

            var root = this;
            while (root._parentWindow != null) root = root._parentWindow;
            root.StopFocusTimer();
            root.StartFocusTimer();

            WarmChildPool();   // a spare for the next level / sibling, built when idle
        }

        [DllImport("Shcore.dll", EntryPoint = "GetDpiForMonitor")]
        private static extern int DpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);
        [DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr hWnd);
        public int GetContentHeight()
        {
            const int ScreenMargin = 30;
            const int CursorGap = 10;

            GetCursorMonitor(out var mi, out var c, out bool hosted);

            // Item sizes are DIPs, window sizes are real pixels: convert with the monitor's scale
            double scale = DpiScale();

            int avail = (mi.rcWork.bottom - mi.rcWork.top) - ScreenMargin;
            if (hosted)
            {
                bool workEqualsMonitor =
                    mi.rcWork.top == mi.rcMonitor.top && mi.rcWork.bottom == mi.rcMonitor.bottom &&
                    mi.rcWork.left == mi.rcMonitor.left && mi.rcWork.right == mi.rcMonitor.right;
                bool taskbarOnTop = !workEqualsMonitor && mi.rcWork.top > mi.rcMonitor.top;
                bool taskbarOnSide = !workEqualsMonitor &&
                    (mi.rcWork.left > mi.rcMonitor.left || mi.rcWork.right < mi.rcMonitor.right);
                bool cursorInWork = c.Y >= mi.rcWork.top && c.Y < mi.rcWork.bottom;

                if (!taskbarOnSide)
                {
                    if (!cursorInWork)               // click on the taskbar itself: fit inside the work area
                        avail = (mi.rcWork.bottom - mi.rcWork.top) - (int)(ScreenMargin * scale);
                    else if (taskbarOnTop)
                        avail = mi.rcWork.bottom - (c.Y + CursorGap);
                    else
                        avail = (c.Y - CursorGap) - mi.rcWork.top;
                }
            }

            // Content = padding + header + rows of items. Computed, not measured: a GridView has not
            // realized its items yet, and measuring a huge folder would realize every one.
            double pitchH = _cellH + 2 * _cellM;
            double headerH = _look.ShowHeader ? _look.HeaderHeight : 0;
            int rows = Math.Max(1, (int)Math.Ceiling(_entries.Count / (double)Math.Max(1, _cols)));
            double dips = 2 * PadV + headerH + rows * pitchH;
            double minDips = 2 * PadV + headerH + pitchH;

            int frame = Math.Max(0, AppWindow.Size.Height - AppWindow.ClientSize.Height);
            int minClient = (int)Math.Ceiling(minDips * scale);
            int maxClient = Math.Max(minClient, avail - frame);
            int wanted = (int)Math.Ceiling(dips * scale);
            return Math.Clamp(wanted, minClient, maxClient);
        }
        [DllImport("user32.dll", EntryPoint = "ClientToScreen")]
        private static extern bool ClientOrigin(IntPtr hWnd, ref NativeMethods.POINT p);

        // Screen Y (px) the child window must have so that its first row sits level with the row of `folderPath` in this window.
        // Null when that row cannot be found: the caller keeps the old placement (near the cursor).
        private int? AlignedChildTop(FolderPopupWindow child, string folderPath)
        {
            try
            {
                var entry = _entries.FirstOrDefault(e => e.IsFolder && e.FullPath == folderPath);
                if (entry == null || FolderGridView.ContainerFromItem(entry) is not FrameworkElement row || row.XamlRoot == null) return null;

                double s = DpiScale();                                   // this window's monitor (the child is still off screen)
                var po = new NativeMethods.POINT();
                if (!ClientOrigin(_hwnd, ref po)) return null;
                int parentRowTop = po.Y + (int)Math.Round(row.TransformToVisual(null).TransformPoint(new Windows.Foundation.Point(0, 0)).Y * s);

                // distance from the top of the child window to the top of its first row
                if (!NativeMethods.GetWindowRect(child._hwnd, out var cr)) return null;
                var co = new NativeMethods.POINT();
                if (!ClientOrigin(child._hwnd, ref co)) return null;
                int clientTop = co.Y - cr.top;                           // border above the client area

                double firstRowDips = -1;
                // Only a window that is on screen has up to date rows. A hidden one (every sub popup at this point, and a reused
                // one still holds the rows and scroll offset of its previous folder) is not laid out, so its rows cannot be trusted.
                if (NativeMethods.IsWindowVisible(child._hwnd))
                {
                    child.MainGrid.UpdateLayout();
                    if (child.FolderGridView.ContainerFromIndex(0) is FrameworkElement first && first.XamlRoot != null && first.ActualHeight > 0)
                        firstRowDips = first.TransformToVisual(null).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
                }
                if (firstRowDips < 0)                                    // not realized: padding + top header + cell margin
                    firstRowDips = PadV + (child._look.ShowHeader && child._look.HeaderPosition != HeaderPos.Bottom ? child._look.HeaderHeight : 0) + child._cellM;

                return parentRowTop - (clientTop + (int)Math.Round(firstRowDips * s));
            }
            catch { return null; }
        }

        private void PositionChildWindow(FolderPopupWindow child, string folderPath)
        {
            NativeMethods.GetCursorPos(out NativeMethods.POINT cursor);
            IntPtr monitor = NativeMethods.MonitorFromPoint(cursor, NativeMethods.MONITOR_DEFAULTTONEAREST);
            var mi = new NativeMethods.MONITORINFO { cbSize = (uint)Marshal.SizeOf<NativeMethods.MONITORINFO>() };
            NativeMethods.GetMonitorInfo(monitor, ref mi);

            int childW = child.AppWindow.Size.Width;
            int childH = child.AppWindow.Size.Height;

            var parentPos = this.AppWindow.Position;
            var parentSize = this.AppWindow.Size;
            int borderW = this.AppWindow.Size.Width - this.AppWindow.ClientSize.Width;

            bool taskbarOnLeft = mi.rcWork.left > mi.rcMonitor.left;
            bool taskbarOnRight = mi.rcWork.right < mi.rcMonitor.right;
            bool taskbarOnTop = mi.rcWork.top > mi.rcMonitor.top;

            int x, y;

            if (taskbarOnLeft)
            {
                x = parentPos.X + parentSize.Width - borderW;
                if (x + childW > mi.rcWork.right) x = parentPos.X - childW + borderW;
            }
            else if (taskbarOnRight)
            {
                x = parentPos.X - childW + borderW;
                if (x < mi.rcWork.left) x = parentPos.X + parentSize.Width - borderW;
            }
            else
            {
                x = parentPos.X + parentSize.Width - borderW;
                if (x + childW > mi.rcWork.right) x = parentPos.X - childW + borderW;
            }

            // First row level with the row that opened it; no such row: near the cursor, as before
            if (AlignedChildTop(child, folderPath) is int alignedY)
                y = alignedY;
            else
            {
                int topAlignY = cursor.Y - 20;
                int centeredY = cursor.Y - childH / 2;
                y = (topAlignY + childH <= mi.rcWork.bottom) ? topAlignY : centeredY;
            }
            y = Math.Max(mi.rcWork.top, Math.Min(y, mi.rcWork.bottom - childH));

            child.AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(x, y, childW, childH));
            NativeMethods.ShowWindow(this.GetWindowHandle(), NativeMethods.SW_SHOWNOACTIVATE);
        }
        // ── Helpers ────────────────────────────────────────────────────────────

        private static void TryOpenFile(string path)
        {
            try
            {
                Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
            }
            catch (Exception ex) { Debug.WriteLine($"Failed to open: {ex.Message}"); }
        }
        private static string GetFileTypeGlyph(string filePath)
        {
            string ext = Path.GetExtension(filePath).ToLowerInvariant();
            return ext switch

            {
                ".jpg" or ".jpeg" or ".png" or ".gif" or ".bmp" or ".webp" or ".ico"
                    or ".svg" or ".tiff" or ".tif" or ".heic" or ".heif" or ".avif"
                    or ".raw" or ".cr2" or ".nef" or ".arw" or ".psd" or ".ai"
                    or ".eps" or ".xcf" => "\uEB9F",

                ".mp4" or ".mov" or ".avi" or ".mkv" or ".wmv" or ".flv" or ".m4v"
                    or ".webm" or ".mpeg" or ".mpg" or ".3gp" or ".vob"
                    or ".ogv" or ".rm" or ".rmvb" or ".divx" => "\uE8B2",

                ".mp3" or ".wav" or ".flac" or ".aac" or ".ogg" or ".m4a" or ".wma"
                    or ".opus" or ".aiff" or ".mid" or ".midi" or ".amr" or ".ape" => "\uEC4F",

                ".pdf" => "\uEA90",

                ".docx" or ".doc" or ".odt" or ".rtf" or ".pages" or ".tex" or ".wpd" => "\uE8A5",

                ".xlsx" or ".xls" or ".ods" or ".csv" or ".tsv" or ".numbers" => "\uE9F9",

                ".pptx" or ".ppt" or ".odp" or ".key" => "\uE8D1",

                ".txt" or ".md" or ".mdx" or ".log" or ".nfo" or ".rst" or ".asciidoc" => "\uE8A5",

                ".zip" or ".rar" or ".7z" or ".tar" or ".gz" or ".bz2" or ".xz"
                    or ".lz" or ".lzma" or ".zst" or ".cab" or ".iso" or ".img"
                    or ".dmg" or ".pkg" or ".deb" or ".rpm" => "\uE8B1",

                ".exe" or ".msi" or ".msix" or ".appx" or ".appxbundle" or ".apk"
                    or ".ipa" or ".jar" or ".war" or ".ear" => "\uE756",

                ".lnk" => "\uE71B",
                ".url" => "\uE774",

                ".bat" or ".cmd" or ".ps1" or ".psm1" or ".psd1" or ".sh" or ".bash"
                    or ".zsh" or ".fish" or ".ksh" or ".csh" or ".vbs" or ".wsf"
                    or ".ahk" => "\uE756",

                ".msc" or ".cpl" or ".reg" or ".inf" or ".sys" or ".drv" => "\uE770",

                ".html" or ".htm" or ".xhtml" or ".shtml" => "\uE943",
                ".css" or ".scss" or ".sass" or ".less" or ".styl" => "\uE943",
                ".js" or ".mjs" or ".cjs" => "\uE943",
                ".jsx" => "\uE943",
                ".ts" => "\uE943",
                ".tsx" => "\uE943",
                ".vue" or ".svelte" or ".astro" or ".erb" or ".ejs" or ".hbs"
                    or ".handlebars" or ".pug" or ".jade" or ".jinja" or ".j2"
                    or ".njk" or ".twig" => "\uE943",
                ".py" or ".pyw" or ".pyi" or ".ipynb" => "\uE943",
                ".rb" or ".rake" or ".gemspec" => "\uE943",
                ".php" or ".phtml" => "\uE943",
                ".java" or ".kt" or ".kts" or ".groovy" or ".scala" => "\uE943",
                ".cs" or ".vb" or ".fs" or ".fsx" => "\uE943",
                ".go" => "\uE943",
                ".rs" => "\uE943",
                ".swift" => "\uE943",
                ".dart" => "\uE943",
                ".r" or ".rmd" => "\uE943",
                ".m" or ".mm" => "\uE943",
                ".cpp" or ".cc" or ".cxx" or ".c" or ".h" or ".hpp" or ".hxx" => "\uE943",
                ".asm" or ".s" => "\uE943",
                ".lua" => "\uE943",
                ".pl" or ".pm" => "\uE943",
                ".ex" or ".exs" => "\uE943",
                ".clj" or ".cljs" or ".cljc" => "\uE943",
                ".hs" or ".lhs" => "\uE943",
                ".erl" or ".hrl" => "\uE943",
                ".ml" or ".mli" => "\uE943",
                ".nim" => "\uE943",
                ".zig" => "\uE943",
                ".v" or ".vh" or ".vhd" or ".vhdl" => "\uE943",
                ".sol" => "\uE943",
                ".json" or ".jsonc" or ".json5" => "\uE943",
                ".xml" or ".xsd" or ".xsl" or ".xslt" or ".wsdl" or ".dtd" => "\uE943",
                ".yaml" or ".yml" => "\uE943",
                ".toml" => "\uE943",
                ".ini" or ".cfg" or ".conf" or ".config" or ".properties" or ".env"
                    or ".editorconfig" or ".gitattributes" or ".gitignore"
                    or ".npmrc" or ".yarnrc" or ".babelrc" or ".eslintrc"
                    or ".prettierrc" => "\uE943",

                ".sql" or ".db" or ".sqlite" or ".sqlite3" or ".mdb" or ".accdb"
                    or ".dbf" or ".pgsql" or ".mysql" => "\uF0CE",

                ".ttf" or ".otf" or ".woff" or ".woff2" or ".eot" or ".fon" => "\uE8D2",

                ".obj" or ".fbx" or ".stl" or ".blend" or ".dae" or ".gltf" or ".glb"
                    or ".3ds" or ".max" or ".dwg" or ".dxf" or ".step" or ".stp" => "\uE8B8",

                ".epub" or ".mobi" or ".azw" or ".azw3" or ".fb2" or ".lit" => "\uE8A5",

                ".vhd" or ".vhdx" or ".vmdk" or ".vdi" or ".qcow2" => "\uE958",

                ".pem" or ".crt" or ".cer" or ".key" or ".p12" or ".pfx" or ".der" => "\uE8D7",

                ".torrent" or ".magnet" => "\uE896",

                _ => "\uE8A5",
            };
        }


    }
}