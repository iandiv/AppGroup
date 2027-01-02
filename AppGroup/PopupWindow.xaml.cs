using AppGroup.Extensibility;
using IWshRuntimeLibrary;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Windows.Graphics;
using Windows.UI.ViewManagement;
using WinRT.Interop;
using WinUIEx;
using File = System.IO.File;

namespace AppGroup {
    public class PathData {
        public string Tooltip { get; set; }
        public string Args { get; set; }
        public string Icon { get; set; }
    }

    public class GroupData {
        public required string GroupIcon { get; set; }
        public required string GroupName { get; set; }
        public bool GroupHeader { get; set; }
        public int GroupCol { get; set; }
        public int GroupId { get; set; }
        public bool ShowLabels { get; set; } = false;
        public int LabelSize { get; set; } = 12;
        public string LabelPosition { get; set; } = "Bottom";
        public string HeaderPosition { get; set; } = "Top";
        public string Layout { get; set; } = "Default";
        public bool OpenDirectly { get; set; } = true;
        public bool ShowTooltips { get; set; } = true;
        public bool ShowEditButton { get; set; } = true;
        public string SearchPosition { get; set; } = "Header";   // "Header", "Top" or "Bottom"
        public bool ShowSearchButton { get; set; } = true;

        public bool ShowOnTray { get; set; } = false;
        public string SortMode { get; set; } = "Manual";
        public string IconSize { get; set; } = "Normal";
        public Dictionary<string, PathData> Path { get; set; }
    }

    public class PopupItem : INotifyPropertyChanged {
        public string Path { get; set; }
        public string Name { get; set; }
        public string ToolTip { get; set; }
        // What the hover tooltip shows. null = no tooltip (group option "Tooltips" off). ToolTip itself stays: labels and "Copy name" use it.
        public string TipText { get; set; }
        public string Args { get; set; }
        public string IconPath { get; set; }
        public string CustomIconPath { get; set; }

        private BitmapImage _icon;
        public BitmapImage Icon {
            get => _icon;
            set {
                if (_icon != value) {
                    _icon = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Icon)));
                }
            }
        }
        public event PropertyChangedEventHandler PropertyChanged;
        public bool IsSubgroup { get; set; }
        public Visibility SubgroupVisibility => IsSubgroup ? Visibility.Visible : Visibility.Collapsed;
        public string SubgroupName { get; set; }

        public bool IsFolder { get; set; }
        public string FolderPath { get; set; }

        private Brush? _badgeBrush;
        public Brush? BadgeBrush => _badgeBrush;
        public Visibility BadgeVisibility => _badgeBrush == null ? Visibility.Collapsed : Visibility.Visible;
        internal void SetBadge(Brush? b) {
            if (ReferenceEquals(_badgeBrush, b)) return;
            _badgeBrush = b;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(BadgeBrush)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(BadgeVisibility)));
        }

        // Second slot: round badge on the icon's top-right corner (ItemBadge.Shape = "dot"), e.g. notifications.
        private Brush? _dotBrush;
        public Brush? DotBrush => _dotBrush;
        public Visibility DotVisibility => _dotBrush == null ? Visibility.Collapsed : Visibility.Visible;
        internal void SetDotBadge(Brush? b) {
            if (ReferenceEquals(_dotBrush, b)) return;
            _dotBrush = b;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DotBrush)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DotVisibility)));
        }
        // True while an extension popup (nested group / folder) opened from this item is showing: the item keeps its highlight.
        private bool _subOpen;
        public bool SubOpen {
            get => _subOpen;
            set {
                if (_subOpen == value) return;
                _subOpen = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SubOpen)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HotVisibility)));
            }
        }
        private bool _menuOpen;
        public bool MenuOpen {
            get => _menuOpen;
            set {
                if (_menuOpen == value) return;
                _menuOpen = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(MenuOpen)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HotVisibility)));
            }
        }
        public Visibility HotVisibility => _subOpen || _menuOpen ? Visibility.Visible : Visibility.Collapsed;

    }

    public sealed partial class PopupWindow : Window {
        // Set per group by ApplyIconSize (Small / Normal / Large)
        private int BUTTON_SIZE = 40;
        private int BUTTON_SIZE_WITH_LABEL = 56;
        private int BUTTON_HEIGHT_HORIZONTAL_LABEL = 40;
        private int BUTTON_WIDTH_HORIZONTAL_LABEL = 180;
        private int ICON_SIZE = 24;
        private string _iconSizeName = "Normal";
        [StructLayout(LayoutKind.Sequential)]
        private struct WINDOWPOS { public IntPtr hwnd, hwndInsertAfter; public int x, y, cx, cy; public uint flags; }
        // Returns true when the size changed, so the item templates must be rebuilt
        private bool ApplyIconSize(string name) {
            name = string.IsNullOrEmpty(name) ? "Normal" : name;
            if (name == _iconSizeName) return false;
            var m = IconMetrics.For(name);
            BUTTON_SIZE = m.Button;
            BUTTON_SIZE_WITH_LABEL = m.ButtonLabel;
            BUTTON_HEIGHT_HORIZONTAL_LABEL = m.HeightH;
            BUTTON_WIDTH_HORIZONTAL_LABEL = m.WidthH;
            ICON_SIZE = m.Icon;
            _iconSizeName = name;
            return true;
        }
        private const int BUTTON_MARGIN = 4;
        private const int DEFAULT_LABEL_SIZE = 12;
        private const string DEFAULT_LABEL_POSITION = "Bottom";
        private bool _hasBeenLoaded = false;

        private IntPtr _hwnd;
        private IntPtr _oldWndProc;
        private NativeMethods.WndProcDelegate _newWndProc;

        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions {
            PropertyNameCaseInsensitive = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };

        private readonly WindowHelper _windowHelper;
        private ObservableCollection<PopupItem> PopupItems = new ObservableCollection<PopupItem>();
        private Dictionary<string, GroupData> _groups;
        private GridView _gridView;
        private PopupItem _clickedItem;
        private int _groupId;
        internal string _groupFilter = null;
        private NativeMethods.POINT? _receivedCursorPos;
        private string _json = "";
        private bool _anyGroupDisplayed;
        private DataTemplate _itemTemplate;
        private DataTemplate _itemTemplateWithLabel;
        private DataTemplate _itemTemplateHorizontalLabel;
        // Bar under the icon (default ItemBadge shape), e.g. a running indicator.
        private const string BadgeDot = @"<Border Width=""6"" Height=""3"" CornerRadius=""1.5"" VerticalAlignment=""Bottom"" HorizontalAlignment=""Center""
    Margin=""0,0,0,1"" IsHitTestVisible=""False"" Visibility=""{Binding BadgeVisibility}"" Background=""{Binding BadgeBrush}""/>";
        // Round badge on the icon's top-right corner (ItemBadge.Shape = "dot"), as in 1.6.0.
        private static string NotifDotXaml(string margin) =>
            $@"<Ellipse Width=""9"" Height=""9"" Fill=""{{Binding DotBrush}}"" Stroke=""#B0000000"" StrokeThickness=""1""
                     HorizontalAlignment=""Right"" VerticalAlignment=""Top"" Margin=""{margin}""
                     IsHitTestVisible=""False"" Visibility=""{{Binding DotVisibility}}"" />";
        // Arrow chip on the icon's bottom-right corner: marks an item that opens a subgroup.
        private const string SubgroupChip = @"<Border Width=""13"" Height=""13"" CornerRadius=""4"" HorizontalAlignment=""Right"" VerticalAlignment=""Bottom""
    Margin=""0,0,-4,-3"" IsHitTestVisible=""False"" Visibility=""{Binding SubgroupVisibility}"" Background=""{ThemeResource AccentFillColorDefaultBrush}"">
    <FontIcon Glyph=""&#xE76C;"" FontSize=""8"" Foreground=""{ThemeResource TextOnAccentFillColorPrimaryBrush}""/>
</Border>";
        private const string HotBg = @"<Border Visibility=""{Binding HotVisibility}"" CornerRadius=""5"" Margin=""-4"" Background=""{ThemeResource SubtleFillColorSecondaryBrush}"" IsHitTestVisible=""False""/>";
        private ItemsPanelTemplate _panelTemplate;
        private ItemsPanelTemplate _panelTemplateWithLabel;
        private ItemsPanelTemplate _panelTemplateHorizontalLabel;
        private const string ClickTarget = "popup.item.click";
        private string _sortMode = "Manual";
        private bool _showLabels = false;
        private bool _showTooltips = true;
        private int _labelSize = DEFAULT_LABEL_SIZE;
        private string _labelPosition = DEFAULT_LABEL_POSITION;
        private int _currentColumns = 1;

        private string _originalIconPath;
        private string _iconWithBackgroundPath;
        private string iconGroup;
        private static string _cachedAppFolderPath;
        private static string _cachedLastOpenPath;
        private UISettings _uiSettings;
        private bool _isUISettingsSubscribed = false;


        private CancellationTokenSource _iconLoadCts = new CancellationTokenSource();
        private readonly List<Task> _backgroundTasks = new List<Task>();

        private bool useFileMode = false;
        private NativeMethods.SubclassProc _subclassProc;
        private const int SUBCLASS_ID = 1;
        private readonly Dictionary<string, PopupWindow> _openSubPopups = new Dictionary<string, PopupWindow>();
        private PopupWindow _parentPopup = null;
        private Storyboard _entranceStoryboard;
        private bool _entranceStarted = false;
        private bool _wasLaunchedFromTaskbar = false;
        private readonly object _zLock = new();
        private int _isLoadingConfig = 0;
        private bool _isFlyoutOpen = false;
        private bool _isClosing = false;
        private string _openSource;
        private NativeMethods.POINT? _openAnchor;
        private bool _openWasClick;
        private TaskCompletionSource<bool> _closeTcs;
        private readonly CancellationTokenSource _windowCts = new CancellationTokenSource();
        private static readonly SemaphoreSlim _iconLoadSemaphore = new SemaphoreSlim(6, 6);
        private static BitmapImage _placeholderIcon;

        private static NativeMethods.POINT _lastClickPos;
        private static IntPtr _mouseHookHandle;
        private static NativeMethods.LowLevelMouseProc _mouseHookProc;
        private static Thread _mouseHookThread;

        private static bool _isPopupCurrentlyOpen = false;
        private static int _openSeq;
        private int _slideSeq;
        private static DateTime _lastHiddenAt = DateTime.MinValue;
        private const int SLIDE_EXTRA_OFFSET = 60;
        private bool _cardLayoutActive;
        private static bool _extActionsHooked;
        private static DateTime _lastClickAt = DateTime.MinValue;
        public PopupWindow(string groupFilter = null) {
            InitializeComponent();
            _unfollowDirection = Loc.FollowDirection(MainGrid);

            StartMouseHook();
            _groupFilter = groupFilter;
            this.Title = "Popup Window";

            _windowHelper = new WindowHelper(this);
            ApplyDwmAcrylic();
            MainGrid.Loaded += (_, _) => ApplyDwmAcrylic();
            MainGrid.ActualThemeChanged += (_, _) => ApplyDwmAcrylic();
            _windowHelper.IsMaximizable = false;
            _windowHelper.IsMinimizable = false;
            _windowHelper.IsResizable = true;
            _windowHelper.HasBorder = true;
            _windowHelper.HasTitleBar = false;
            _windowHelper.IsAlwaysOnTop = true;


            NativeMethods.PositionWindowOffScreen(this.GetWindowHandle());
            var initial = GetOffscreenSize();
            this.AppWindow.Resize(initial);
            this.Hide();
            int disableTransitions = 1;
            NativeMethods.DwmSetWindowAttribute(this.GetWindowHandle(),
                NativeMethods.DWMWA_TRANSITIONS_FORCEDISABLED, ref disableTransitions, sizeof(int));
            InitializeTemplates();
            SetWindowIcon();

            if (!useFileMode) {
                _hwnd = WindowNative.GetWindowHandle(this);
                SubclassWindow();
            }

            //try { this.AppWindow.IsShownInSwitchers = false; } catch (NotImplementedException) { }
            this.Activated += Window_Activated;
            MainGrid.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnAnyPointerPressed), true);
            HookExtensionActions();
            ScrollView.SizeChanged += (_, _) => FitGridHeight();
            AddSearchHotkey();
        }
        // Ctrl+F opens the search, also in popups without a header
        private void AddSearchHotkey() {
            var accelerator = new Microsoft.UI.Xaml.Input.KeyboardAccelerator {
                Modifiers = Windows.System.VirtualKeyModifiers.Control,
                Key = Windows.System.VirtualKey.F
            };
            accelerator.Invoked += (_, args) => {
                if (_gridView == null) return;
                args.Handled = true;
                ShowSearch();
            };
            MainGrid.KeyboardAccelerators.Add(accelerator);
            // otherwise a "Ctrl+F" tooltip follows the pointer over the whole popup
            MainGrid.KeyboardAcceleratorPlacementMode = Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Hidden;
        }
        private void HookExtensionActions() {
            if (_extActionsHooked) return;
            _extActionsHooked = true;
            ExtensionManager.ActionRequested += (extId, action, a, b) =>
       DispatcherQueue.TryEnqueue(() => HandleExtensionAction(extId, action, a, b));
        }

        private bool _switchersHidden;
        private void HideFromSwitchers() {
            if (_switchersHidden) return;
            try { this.AppWindow.IsShownInSwitchers = false; _switchersHidden = true; }   // PopupWindow: this.AppWindow.IsShownInSwitchers
            catch (NotImplementedException ex) { System.Diagnostics.Debug.WriteLine($"IsShownInSwitchers: {ex.Message}"); }   // tried again on the next activation
        }
        private void HandleExtensionAction(string extId, string action, string a, string b) {
            if (action == "close") {
                var host = RootHost ?? this;
                host.DispatcherQueue.TryEnqueue(() => host.CloseAllPopups());
                return;
            }
            if (action == "opengroup" || action == "clickgroup") {
                NativeMethods.POINT? at = null;
                var p = b?.Split(',');
                if (p is { Length: 2 } && int.TryParse(p[0].Trim(), out int x) && int.TryParse(p[1].Trim(), out int y))
                    at = new NativeMethods.POINT { X = x, Y = y };
                _ = OpenGroupAtAsync(a, at, fromClick: action == "clickgroup", source: extId);
                return;
            }
            OnNestedAction(action, a, b);
        }
        internal async Task PreloadSubgroupsAsync(CancellationToken token = default) {
            try {
                if (_groups == null || string.IsNullOrEmpty(_groupFilter)) return;

                // Find current group's items
                var match = _groups.FirstOrDefault(g =>
                    g.Value.GroupName.Equals(_groupFilter, StringComparison.OrdinalIgnoreCase));
                if (match.Key == null) return;

                // Collect subgroup names from path entries
                var subgroupNames = new List<string>();
                foreach (var pathEntry in match.Value.Path) {
                    string path = pathEntry.Key;
                    if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) {
                        try {
                            IWshShell shell = new WshShell();
                            IWshShortcut shortcut = (IWshShortcut)shell.CreateShortcut(path);
                            string comment = shortcut.Description;
                            if (!string.IsNullOrEmpty(comment) &&
                                comment.EndsWith("- AppGroup Shortcut", StringComparison.OrdinalIgnoreCase)) {
                                string subgroupName = comment.Replace("- AppGroup Shortcut", "").Trim();
                                subgroupNames.Add(subgroupName);
                            }
                        }
                        catch (Exception ex) {
                            Debug.WriteLine($"PreloadSubgroups shortcut read error: {ex.Message}");
                        }
                    }
                }

                // Warm icon cache for each subgroup (background only, no UI)
                foreach (string subgroupName in subgroupNames) {
                    if (token.IsCancellationRequested) return;

                    var subMatch = _groups.FirstOrDefault(g =>
                        g.Value.GroupName.Equals(subgroupName, StringComparison.OrdinalIgnoreCase));
                    if (subMatch.Key == null) continue;

                    foreach (var path in subMatch.Value.Path.Keys) {
                        if (token.IsCancellationRequested) return;
                        string p = path;
                        _ = Task.Run(() => IconCache.GetIconPathAsync(p), token);
                    }
                }
            }
            catch (Exception ex) {
                Debug.WriteLine($"PreloadSubgroupsAsync error: {ex.Message}");
            }
        }
        internal async Task PreloadLastGroupAsync() {
            try {
                string configPath = JsonConfigHelper.GetDefaultConfigPath();
                _groups = await Task.Run(() => {
                    string json = JsonConfigHelper.ReadJsonFromFile(configPath);
                    return JsonSerializer.Deserialize<Dictionary<string, GroupData>>(json, JsonOptions);
                });
                if (_groups == null || string.IsNullOrEmpty(_groupFilter)) return;

                var match = _groups.FirstOrDefault(g =>
                    g.Value.GroupName.Equals(_groupFilter, StringComparison.OrdinalIgnoreCase));
                if (match.Key == null) return;

                // Existing: warm main group icons
                foreach (var path in match.Value.Path.Keys) {
                    string p = path;
                    _ = Task.Run(() => IconCache.GetIconPathAsync(p));
                }

                // New: warm subgroup icons
                await PreloadSubgroupsAsync();
            }
            catch (Exception ex) {
                Debug.WriteLine($"PreloadLastGroupAsync error: {ex.Message}");
            }
        }
        // Windows holds every mouse event until the thread that installed a low-level hook has handled it,
        // so the hook gets its own thread: a busy UI thread must not make the mouse stutter.
        private static void StartMouseHook() {
            if (_mouseHookThread != null) return;
            _mouseHookThread = new Thread(() => {
                _mouseHookProc = MouseHookCallback;
                _mouseHookHandle = NativeMethods.SetWindowsHookEx(
                    NativeMethods.WH_MOUSE_LL,
                    _mouseHookProc,
                    NativeMethods.GetModuleHandle(null),
                    0);
                if (_mouseHookHandle == IntPtr.Zero) {
                    Debug.WriteLine($"Mouse hook failed: {Marshal.GetLastWin32Error()}");
                    return;
                }
                // The callback is delivered through this message loop; it runs until the process exits.
                while (GetMessage(out _, IntPtr.Zero, 0, 0) > 0) { }
            }) { IsBackground = true, Name = "MouseHook", Priority = ThreadPriority.AboveNormal };
            _mouseHookThread.Start();
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct HookThreadMessage {
            public IntPtr hwnd;
            public uint message;
            public IntPtr wParam;
            public IntPtr lParam;
            public uint time;
            public NativeMethods.POINT pt;
        }
        [DllImport("user32.dll", EntryPoint = "GetMessageW")]
        private static extern int GetMessage(out HookThreadMessage msg, IntPtr hWnd, uint min, uint max);

        private static IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam) {
            if (nCode >= 0 && wParam == (IntPtr)NativeMethods.WM_LBUTTONDOWN) {
                var hook = Marshal.PtrToStructure<NativeMethods.MSLLHOOKSTRUCT>(lParam);
                _lastClickPos = hook.pt;
                _lastClickAt = DateTime.Now;
            }
            return NativeMethods.CallNextHookEx(_mouseHookHandle, nCode, wParam, lParam);
        }
        private SizeInt32 GetOffscreenSize() {
            var w = DisplayArea.Primary.WorkArea;
            return new SizeInt32(w.Width, w.Height);
        }

        private void AnimateWindowSlideUp(IntPtr hWnd, bool isSubPopup = false, Action onComplete = null, NativeMethods.POINT? cursorOverride = null) {
            // Increment and NOTOPMOST are one step under the lock, so an older slide-up that already
            // passed its check cannot set TOPMOST after this NOTOPMOST.
            int slideSeq;
            lock (_zLock) {
                slideSeq = Interlocked.Increment(ref _slideSeq);
                if (!isSubPopup)
                    NativeMethods.SetWindowPos(hWnd, NativeMethods.HWND_NOTOPMOST, 0, 0, 0, 0,
                        NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
            }

            NativeMethods.GetWindowRect(hWnd, out NativeMethods.RECT rect);
            int finalX = rect.left;
            int finalY = rect.top;
            int windowWidth = rect.right - rect.left;
            int windowHeight = rect.bottom - rect.top;

            NativeMethods.POINT cursor = cursorOverride.HasValue
                ? cursorOverride.Value
                : (NativeMethods.GetCursorPos(out var p) ? p : default);

            IntPtr monitor = NativeMethods.MonitorFromPoint(cursor, NativeMethods.MONITOR_DEFAULTTONEAREST);
            var mi = new NativeMethods.MONITORINFO {
                cbSize = (uint)Marshal.SizeOf<NativeMethods.MONITORINFO>()
            };
            NativeMethods.GetMonitorInfo(monitor, ref mi);

            bool workEqualsMonitor =
                mi.rcWork.top == mi.rcMonitor.top && mi.rcWork.bottom == mi.rcMonitor.bottom &&
                mi.rcWork.left == mi.rcMonitor.left && mi.rcWork.right == mi.rcMonitor.right;

            int startX = finalX;
            int startY = finalY;

            if (!workEqualsMonitor) {
                if (mi.rcWork.left > mi.rcMonitor.left) startX = finalX - windowWidth;
                else if (mi.rcWork.right < mi.rcMonitor.right) startX = finalX + windowWidth;
                else if (mi.rcWork.top > mi.rcMonitor.top) startY = finalY - windowHeight;
                else startY = finalY + windowHeight + SLIDE_EXTRA_OFFSET;
            }
            else {
                startY = finalY + windowHeight + SLIDE_EXTRA_OFFSET;
            }

            NativeMethods.SetWindowPos(hWnd, IntPtr.Zero, startX, startY, 0, 0,
                NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
            NativeMethods.ShowWindow(hWnd, NativeMethods.SW_SHOWNOACTIVATE);
            Debug.WriteLine($"[Slide] topmost={IsTopmost(hWnd)} isForeground={NativeMethods.GetForegroundWindow() == hWnd}");

            const int durationMs = 200;
            var clock = Stopwatch.StartNew();
            int lastX = startX;
            int lastY = startY;

            var cts = _windowCts;
            _ = Task.Run(() => {
                Thread.CurrentThread.Priority = ThreadPriority.Highest;
                bool earlyTriggered = false;

                while (true) {
                    if (cts.IsCancellationRequested || slideSeq != Volatile.Read(ref _slideSeq)) break;

                    // time based: a late frame skips ahead instead of stretching the slide
                    double t = Math.Min(1.0, clock.Elapsed.TotalMilliseconds / durationMs);
                    double ease = 1 - Math.Pow(1 - t, 3);

                    int currentX = (int)Math.Round(startX + (finalX - startX) * ease);
                    int currentY = (int)Math.Round(startY + (finalY - startY) * ease);

                    if (t >= 1) {
                        currentX = finalX;
                        currentY = finalY;
                    }

                    if (currentX != lastX || currentY != lastY) {
                        NativeMethods.SetWindowPos(hWnd, IntPtr.Zero, currentX, currentY, 0, 0,
                            NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
                        NativeMethods.DwmFlush();
                        lastX = currentX;
                        lastY = currentY;
                    }
                    else {
                        NativeMethods.DwmFlush();
                    }
                    double remainingDistance = Math.Sqrt(
                        Math.Pow(finalX - currentX, 2) +
                        Math.Pow(finalY - currentY, 2)
                    );

                    double totalDistance = Math.Sqrt(
                        Math.Pow(finalX - startX, 2) +
                        Math.Pow(finalY - startY, 2)
                    );
                    double triggerDistancePx = totalDistance * 0.1;

                    if (!earlyTriggered && remainingDistance <= triggerDistancePx) {
                        earlyTriggered = true;
                        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.High, () => {
                            onComplete?.Invoke();
                        });
                    }

                    if (t >= 1) {
                        if (!isSubPopup)
                            lock (_zLock) {
                                if (!cts.IsCancellationRequested && slideSeq == Volatile.Read(ref _slideSeq))
                                    NativeMethods.SetWindowPos(hWnd, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0,
                                        NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
                            }
                        break;
                    }
                }
            });
        }
        private static BitmapImage GetOrCreatePlaceholder() {
            if (_placeholderIcon != null) return _placeholderIcon;

            _placeholderIcon = new BitmapImage();
            return _placeholderIcon;
        }

        private void AnimateWindowSlideDown(IntPtr hWnd, Action onComplete) {
            Trace("slide-down-start");

            // Cancel any slide-up and remove TOPMOST atomically. After this, a slide-up
            // that is still on its last iteration fails the check and can't restore TOPMOST.
            lock (_zLock) {
                Interlocked.Increment(ref _slideSeq);
                NativeMethods.SetWindowPos(hWnd, NativeMethods.HWND_NOTOPMOST, 0, 0, 0, 0,
                    NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
            }

            NativeMethods.GetWindowRect(hWnd, out NativeMethods.RECT rect);
            int startX = rect.left;
            int startY = rect.top;
            int windowWidth = rect.right - rect.left;
            int windowHeight = rect.bottom - rect.top;

            NativeMethods.GetCursorPos(out NativeMethods.POINT cursor);
            IntPtr monitor = NativeMethods.MonitorFromPoint(cursor, NativeMethods.MONITOR_DEFAULTTONEAREST);
            var mi = new NativeMethods.MONITORINFO {
                cbSize = (uint)Marshal.SizeOf<NativeMethods.MONITORINFO>()
            };
            NativeMethods.GetMonitorInfo(monitor, ref mi);

            bool workEqualsMonitor =
                mi.rcWork.top == mi.rcMonitor.top && mi.rcWork.bottom == mi.rcMonitor.bottom &&
                mi.rcWork.left == mi.rcMonitor.left && mi.rcWork.right == mi.rcMonitor.right;

            int endX = startX, endY = startY;
            if (!workEqualsMonitor) {
                if (mi.rcWork.left > mi.rcMonitor.left) endX = startX - windowWidth;
                else if (mi.rcWork.right < mi.rcMonitor.right) endX = startX + windowWidth;
                else if (mi.rcWork.top > mi.rcMonitor.top) endY = startY - windowHeight;
                else endY = startY + windowHeight + SLIDE_EXTRA_OFFSET;
            }
            else {
                endY = startY + windowHeight + SLIDE_EXTRA_OFFSET;
            }

            var tray = NativeMethods.FindWindow("Shell_TrayWnd", null);
            // Debug.WriteLine($"[Down] popupTopmost={IsTopmost(hWnd)} trayTopmost={IsTopmost(tray)}");

            int intervalMs = GetRefreshIntervalMs(hWnd);
            int durationMs = 150;
            int steps = Math.Max(1, durationMs / intervalMs);
            int currentStep = 0;
            var cts = _windowCts;

            System.Threading.Timer timer = null;
            int done = 0;
            timer = new System.Threading.Timer(_ => {
                if (cts.IsCancellationRequested) { onComplete?.Invoke(); timer?.Dispose(); return; }
                currentStep++;
                double t = Math.Min(1.0, (double)currentStep / steps);   // overlapping ticks must not pass 1 (Sqrt gives NaN)
                double ease = 1 - Math.Sqrt(1 - Math.Pow(t, 2));
                int currentX = (int)(startX + (endX - startX) * ease);
                int currentY = (int)(startY + (endY - startY) * ease);
                NativeMethods.SetWindowPos(hWnd, IntPtr.Zero, currentX, currentY, 0, 0,
                    NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);

                if (currentStep >= steps) {
                    if (Interlocked.Exchange(ref done, 1) == 0) onComplete?.Invoke();
                    timer?.Dispose();
                }
            }, null, intervalMs, intervalMs);
        }

        private DispatcherQueueTimer? _badgeTimer;
        private static readonly Dictionary<string, Brush> _badgeBrushes = new(StringComparer.OrdinalIgnoreCase);
        private const string BadgeTarget = "popup.item";

        private void StartBadgeRefresh() {
            if (!ExtensionManager.HasDecorators(BadgeTarget)) return;
            _ = RefreshBadgesAfterShownAsync(_iconLoadCts.Token);   // was: RefreshBadges();
            if (_badgeTimer == null) {
                _badgeTimer = DispatcherQueue.CreateTimer();
                _badgeTimer.Interval = TimeSpan.FromSeconds(2);
                _badgeTimer.Tick += (_, _) => {
                    if (_windowCts.IsCancellationRequested) { _badgeTimer?.Stop(); return; }
                    if (!this.AppWindow.IsVisible) return;                      // hidden: skip, do not poll
                    if (!ExtensionManager.HasDecorators(BadgeTarget)) {         // disabled meanwhile: clear and stop
                        foreach (var i in PopupItems) { i.SetBadge(null); i.SetDotBadge(null); }
                        _badgeTimer?.Stop(); return;
                    }
                    RefreshBadges();
                };
            }
            if (!_badgeTimer.IsRunning) _badgeTimer.Start();
        }

        private async Task RefreshBadgesAfterShownAsync(CancellationToken token) {
            if (PopupItems.Count == 0) return;
            await _windowShown.Task;
            await _slideTask;
            await Task.Delay(250);   // let the content animation finish (my estimate)
            if (!token.IsCancellationRequested) RefreshBadges();
        }

        private void RefreshBadges() {
            try {
                var items = PopupItems.ToList();
                if (items.Count == 0) return;
                var infos = items.Select(i => new ItemInfo(i.Path, i.Args, i.Name, i.IsFolder,
                    i.IsSubgroup, i.SubgroupName, _groupFilter)).ToList();
                var badges = ExtensionManager.GetItemBadges(BadgeTarget, infos);
                bool dark = (Content as FrameworkElement)?.ActualTheme != ElementTheme.Light;
                for (int i = 0; i < items.Count; i++) {
                    items[i].SetBadge(badges.Bar[i] is { } b ? BrushFor(b.Color, dark) : null);
                    items[i].SetDotBadge(badges.Dot[i] is { } d ? BrushFor(d.Color, dark) : null);
                }

            }
            catch (Exception ex) { Debug.WriteLine($"Badges: {ex.Message}"); }
        }

        private static Brush BrushFor(string color, bool dark) {
            bool auto = color.Equals("auto", StringComparison.OrdinalIgnoreCase);
            string key = auto ? (dark ? "auto-dark" : "auto-light") : color;
            if (_badgeBrushes.TryGetValue(key, out var cached)) return cached;
            Windows.UI.Color c;
            if (auto)
                c = dark ? Windows.UI.Color.FromArgb(255, 154, 154, 154) : Windows.UI.Color.FromArgb(255, 95, 95, 95);
            else if (color.Equals("accent", StringComparison.OrdinalIgnoreCase))
                c = new Windows.UI.ViewManagement.UISettings().GetColorValue(Windows.UI.ViewManagement.UIColorType.Accent);
            else {
                var h = color.TrimStart('#');
                if (h.Length == 6) h = "FF" + h;
                c = h.Length == 8 && uint.TryParse(h, System.Globalization.NumberStyles.HexNumber, null, out var v)
                    ? Windows.UI.Color.FromArgb((byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v)
                    : Windows.UI.Color.FromArgb(255, 128, 128, 128);
            }
            return _badgeBrushes[key] = new SolidColorBrush(c);
        }
        private int GetRefreshIntervalMs(IntPtr hWnd) {
            try {
                IntPtr monitor = NativeMethods.MonitorFromWindow(hWnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
                NativeMethods.MONITORINFOEX monitorInfo = new NativeMethods.MONITORINFOEX();
                monitorInfo.cbSize = Marshal.SizeOf(typeof(NativeMethods.MONITORINFOEX));
                NativeMethods.GetMonitorInfo(monitor, ref monitorInfo);
                NativeMethods.DEVMODE devMode = new NativeMethods.DEVMODE();
                devMode.dmSize = (short)Marshal.SizeOf(typeof(NativeMethods.DEVMODE));
                if (NativeMethods.EnumDisplaySettings(monitorInfo.szDevice, -1, ref devMode)) {
                    int refreshRate = (int)devMode.dmDisplayFrequency;
                    if (refreshRate > 0) return 1000 / refreshRate;
                }
            }
            catch { }
            return 16;
        }

        private void UiSettings_ColorValuesChanged(UISettings sender, object args) {
            DispatcherQueue.TryEnqueue(() => UpdateMainGridBackground(sender));
        }

        private bool IsAlreadyOpenInChain(string groupName) {
            foreach (var sub in _openSubPopups.Values) {
                if (sub._groupFilter?.Equals(groupName, StringComparison.OrdinalIgnoreCase) == true) return true;
                if (sub.IsAlreadyOpenInChain(groupName)) return true;
            }
            return false;
        }

        private void SubclassWindow() {
            try {
                _subclassProc = new NativeMethods.SubclassProc(SubclassProc);
                bool success = NativeMethods.SetWindowSubclass(_hwnd, _subclassProc, SUBCLASS_ID, IntPtr.Zero);
                Debug.WriteLine(success ? "Window subclassed successfully" : $"Failed to subclass window. Error: {Marshal.GetLastWin32Error()}");
            }
            catch (Exception ex) {
                Debug.WriteLine($"Failed to subclass window: {ex.Message}");
            }
        }

        private IntPtr SubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, IntPtr uIdSubclass, IntPtr dwRefData) {
            if (msg == 0x0231) {
                DispatcherQueue.TryEnqueue(() => {
                    RemoveSearchFocus();
                });
            }
            if (msg == 0x0014 /* WM_ERASEBKGND */) {
                EraseToAcrylic(hWnd, wParam);
                return (IntPtr)1;
            }
            //if (msg == 0x0047 /* WM_WINDOWPOSCHANGED */) {
            //    var wp = Marshal.PtrToStructure<WINDOWPOS>(lParam);
            //    if (wp.x < 100 && wp.y < 100 && this.AppWindow.IsVisible)
            //        Debug.WriteLine($"[WP] {DateTime.Now:ss.fff} x={wp.x} y={wp.y} {wp.cx}x{wp.cy} flags=0x{wp.flags:X} group={_groupFilter} items={PopupItems.Count}\n{Environment.StackTrace}");
            //}
            //else if (msg == 0x0018 /* WM_SHOWWINDOW */ && wParam != IntPtr.Zero)
            //    Debug.WriteLine($"[SHOW] {DateTime.Now:ss.fff} group={_groupFilter} items={PopupItems.Count}\n{Environment.StackTrace}");
            if (msg == NativeMethods.WM_COPYDATA) {
                try {
                    NativeMethods.COPYDATASTRUCT cds = (NativeMethods.COPYDATASTRUCT)Marshal.PtrToStructure(
                        lParam, typeof(NativeMethods.COPYDATASTRUCT));
                    if (cds.dwData == (IntPtr)100) {
                        string raw = Marshal.PtrToStringUni(cds.lpData);
                        string groupName = raw;
                        NativeMethods.POINT? parsedClickPos = null;

                        int sep = raw.IndexOf('|');
                        if (sep >= 0) {
                            groupName = raw.Substring(0, sep);
                            string posStr = raw.Substring(sep + 1);
                            var parts = posStr.Split(',');
                            if (parts.Length == 2 && int.TryParse(parts[0], out int x) && int.TryParse(parts[1], out int y))
                                parsedClickPos = new NativeMethods.POINT { X = x, Y = y };
                        }
                        //                   this.DispatcherQueue.TryEnqueue(async () => {
                        //                       if (_parentPopup == null) RootHost = this;
                        //                       bool sameGroupAsCurrent = string.Equals(_groupFilter, groupName, StringComparison.OrdinalIgnoreCase);
                        //                       bool closedByThisClick = _lastClickAt != DateTime.MinValue
                        //&& _lastHiddenAt >= _lastClickAt - TimeSpan.FromMilliseconds(50);
                        //                       if (sameGroupAsCurrent &&
                        //                           (_isPopupCurrentlyOpen || _isClosing || closedByThisClick)) {
                        //                           return; // same group, open, closing, or closed by this very click: ignore
                        //                       }
                        //                       // NEW: another group's popup may still be closing (the taskbar click deactivated it).
                        //                       // Its cleanup clears items and _groups, so let it finish first. Capped at ~600 ms.
                        //                       for (int i = 0; i < 30 && _isClosing; i++) await Task.Delay(20);

                        //                       _groupFilter = groupName;
                        //                       _receivedCursorPos = parsedClickPos ?? _lastClickPos;
                        //                       int seq = ++_openSeq;
                        //                       NativeMethods.ForceForegroundWindow(this.GetWindowHandle());

                        //                       await LoadConfiguration();

                        //                       _isLoaded = true;
                        //                       _hasBeenLoaded = true;

                        //                       await Task.Delay(250);
                        //                       if (seq != _openSeq) return;   // a newer click took over; its own check handles focus
                        //                       if (_parentPopup == null && _isPopupCurrentlyOpen && !_isClosing && !_folderOpening &&
                        //                           !IsAnywhereInChain(NativeMethods.GetForegroundWindow()))
                        //                           CloseAllPopups();
                        //                   });


                        this.DispatcherQueue.TryEnqueue(async () => await OpenGroupAtAsync(groupName, parsedClickPos, fromClick: true));
                    }
                }
                catch (Exception ex) {
                    Debug.WriteLine($"Error in WM_COPYDATA handler: {ex.Message}");
                }
            }
            return NativeMethods.DefSubclassProc(hWnd, msg, wParam, lParam);
        }

        [Conditional("DEBUG")]
        private void Trace(string tag) {
            NativeMethods.GetWindowRect(this.GetWindowHandle(), out var r);
            File.AppendAllText(Path.Combine(Path.GetTempPath(), "appgroup_perf.log"),
    $"[T {DateTime.Now:ss.fff}] {tag} group={_groupFilter}\n");
        }
        private static readonly SemaphoreSlim _openGate = new(1, 1);

        private int _openRequest;   // bumped on every request; only the newest waiting one runs

        internal async Task OpenGroupAtAsync(string groupName, NativeMethods.POINT? at, bool fromClick, string source = "pinned") {
            int request = Interlocked.Increment(ref _openRequest);
            await _openGate.WaitAsync();
            bool held = true;
            void Release() { if (held) { held = false; _openGate.Release(); } }
            try {
                if (request != Volatile.Read(ref _openRequest)) return;   // a newer press came in while waiting
                await OpenGroupAtCoreAsync(groupName, at, fromClick, source, Release);
            }
            finally { Release(); }
        }
        internal async Task OpenGroupAtCoreAsync(string groupName, NativeMethods.POINT? at, bool fromClick, string source = "pinned", Action releaseGate = null) {
            Trace("open-enter " + groupName);
            if (_parentPopup == null) RootHost = this;
            bool sameGroupAsCurrent = string.Equals(_groupFilter, groupName, StringComparison.OrdinalIgnoreCase);
            // same place on screen = same anchor (a pinned click and a hotkey aimed at that icon match; the tray does not)
            var newPt = at ?? _lastClickPos;
            bool sameSource = _openAnchor.HasValue &&
                Math.Abs(_openAnchor.Value.X - newPt.X) < 60 && Math.Abs(_openAnchor.Value.Y - newPt.Y) < 60;

            // same group, same source, hotkey/extension press: toggle closed
            if (!fromClick && sameGroupAsCurrent && _isPopupCurrentlyOpen && !_isClosing) {
                CloseAllPopups();
                return;
            }

            bool closedByThisClick = fromClick && sameSource && _lastClickAt != DateTime.MinValue
                && _lastHiddenAt >= _lastClickAt - TimeSpan.FromMilliseconds(50);
            if (sameGroupAsCurrent && sameSource && (_isPopupCurrentlyOpen || _isClosing || closedByThisClick)) return;

            // different group or different source while open: close the old one first
            if ((!sameGroupAsCurrent || !sameSource) && _isPopupCurrentlyOpen && !_isClosing) {
                bool extensionOpen = ExtensionManager.HasWindow;   // read before closing
                CloseAllPopups();
                // _closeTcs only tracks this window. An extension window (folder popup) slides down on its own (150 ms).
                if (extensionOpen) await Task.Delay(200);
            }

            // A close may already be running (a toggle or an earlier hotkey). Its slide-down timer would hide and park
            // the window after the new popup starts opening, so wait until it has finished.
            var closing = _closeTcs?.Task;
            if (closing != null && !closing.IsCompleted) await Task.WhenAny(closing, Task.Delay(500));
            Trace("after-close-wait");
            for (int i = 0; i < 30 && _isClosing; i++) await Task.Delay(20);

            _groupFilter = groupName;
            _openSource = source;
            _openWasClick = fromClick;
            _ = Task.Run(() => Program.RecordLastGroup(groupName));
            // Pinned-icon click: no point was sent, so snap the raw click to the center of the group's taskbar button
            Task<NativeMethods.POINT?> locate = null;
            if (fromClick && at == null && _parentPopup == null && IsPointOnTaskbar(_lastClickPos)) {
                var click = _lastClickPos;
                locate = Task.Run(() => {
                    try {
                        return TaskbarButtonLocator.TryFind(groupName, click.X, click.Y, out int sx, out int sy)
                            ? new NativeMethods.POINT { X = sx, Y = sy }
                            : (NativeMethods.POINT?)null;
                    }
                    catch { return (NativeMethods.POINT?)null; }
                });
            }
            int seq = ++_openSeq;

            var tray = NativeMethods.FindWindow("Shell_TrayWnd", null);
            if (tray != IntPtr.Zero) NativeMethods.ForceForegroundWindow(tray);
            await Task.Delay(30);
            // before our window is activated: Window_Activated can start loading, and it needs the position
            Trace("delay-done");                      // new
            if (locate != null) at = await locate;
            Trace("located");                         // new

            _receivedCursorPos = at ?? _lastClickPos;
            _openAnchor = at ?? _lastClickPos;
            NativeMethods.ForceForegroundWindow(this.GetWindowHandle());
            Trace("after-force-fg");
            await LoadConfiguration();

            _isLoaded = true;
            _hasBeenLoaded = true;
            TakeKeyboardFocus();

            releaseGate?.Invoke();   // the open is done; the focus check below must not block the next press

            await Task.Delay(250);
            if (seq != _openSeq) return;
            // again, once the slide-up is over; never pull focus back from another window
            if (NativeMethods.GetForegroundWindow() == this.GetWindowHandle()) TakeKeyboardFocus();
            if (_parentPopup == null && _isPopupCurrentlyOpen && !_isClosing && !_folderOpening &&
                !IsAnywhereInChain(NativeMethods.GetForegroundWindow()))
                CloseAllPopups();
        }
        // The popup is shown without activation, so keys (Ctrl+F) would not reach it until it is clicked
        private void TakeKeyboardFocus() {
            if (!_isPopupCurrentlyOpen || _isClosing) return;
            var hwnd = this.GetWindowHandle();
            NativeMethods.ForceForegroundWindow(hwnd);
            // WinUI reads keys through a child window. The popup is usually foreground already, so nothing
            // above moves Win32 focus into that child the way a click does.
            var bridge = NativeMethods.FindWindowEx(hwnd, IntPtr.Zero, "Microsoft.UI.Content.DesktopChildSiteBridge", null);
            if (bridge != IntPtr.Zero) NativeMethods.SetFocus(bridge);
            MainGrid.IsTabStop = true;   // something to focus that draws no focus rectangle
            bool focused = MainGrid.Focus(FocusState.Programmatic);
            Debug.WriteLine($"[Focus] bridge={bridge != IntPtr.Zero} xaml={focused} foreground={NativeMethods.GetForegroundWindow() == hwnd}");
        }
        private static bool IsPointOnTaskbar(NativeMethods.POINT p) {
            foreach (var cls in new[] { "Shell_TrayWnd", "Shell_SecondaryTrayWnd" }) {
                IntPtr h = IntPtr.Zero;
                while ((h = NativeMethods.FindWindowEx(IntPtr.Zero, h, cls, null)) != IntPtr.Zero)
                    if (NativeMethods.GetWindowRect(h, out var r) &&
                        p.X >= r.left && p.X < r.right && p.Y >= r.top && p.Y < r.bottom)
                        return true;
            }
            return false;
        }
        private void UpdateMainGridBackground(UISettings uiSettings) {
            var settings = SettingsHelper.GetCurrentSettings();
            string popupTheme = settings?.PopupTheme ?? "WindowsMode";

            // Accent color only applies to WindowsMode (it's a Windows/taskbar-level setting)
            if (popupTheme == "WindowsMode"
       && settings.PopupAccentBackground
       && IsAccentColorOnStartTaskbarEnabled()) {
                if (Content is FrameworkElement rootElement)
                    rootElement.RequestedTheme = ElementTheme.Dark;
                ApplyCardBrush(ElementTheme.Dark);
                string accentResourceKey = "SystemAccentColorDark2";
                if (Application.Current.Resources.TryGetValue(accentResourceKey, out object accentColor)) {
                    MainGrid.Background = new Microsoft.UI.Xaml.Media.AcrylicBrush {
                        TintColor = (Windows.UI.Color)accentColor,
                        TintOpacity = 0.8,
                        FallbackColor = (Windows.UI.Color)accentColor
                    };
                }
                return;
            }

            MainGrid.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);   // looks like none, but still gets clicks

            ElementTheme resolvedTheme = popupTheme switch {
                "Light" => ElementTheme.Light,
                "Dark" => ElementTheme.Dark,
                "AppMode" => ResolveAppModeTheme(),
                _ => ResolveWindowsModeTheme()
            };

            if (Content is FrameworkElement root)
                root.RequestedTheme = resolvedTheme;
            ApplyCardBrush(resolvedTheme);
        }

        private ElementTheme ResolveWindowsModeTheme() {
            // Follows Windows mode (taskbar/start menu) — SystemUsesLightTheme
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key != null) {
                object value = key.GetValue("SystemUsesLightTheme");
                bool isLight = value != null && (int)value == 1;
                return isLight ? ElementTheme.Light : ElementTheme.Dark;
            }
            return ElementTheme.Default;
        }

        private ElementTheme ResolveAppModeTheme() {
            // Follows app mode (programs) — AppsUseLightTheme
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key != null) {
                object value = key.GetValue("AppsUseLightTheme");
                bool isLight = value != null && (int)value == 1;
                return isLight ? ElementTheme.Light : ElementTheme.Dark;
            }
            return ElementTheme.Default;
        }

        private bool IsAccentColorOnStartTaskbarEnabled() {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key != null) {
                object value = key.GetValue("ColorPrevalence");
                if (value != null && (int)value == 1) return true;
            }
            return false;
        }

        private void InitializeTemplates() {
            int iconPad = (BUTTON_SIZE - ICON_SIZE) / 2;

            _itemTemplate = (DataTemplate)XamlReader.Load(
                $@"<DataTemplate xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation""
    xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml"">
    <Grid VerticalAlignment=""Center"" HorizontalAlignment=""Center"" UseLayoutRounding=""True""
          Width=""{BUTTON_SIZE}"" Height=""{BUTTON_SIZE}""
 Background=""Transparent""
          ToolTipService.ToolTip=""{{Binding TipText}}"">
{HotBg}
        <Grid Width=""{ICON_SIZE}"" Height=""{ICON_SIZE}"" VerticalAlignment=""Center"" HorizontalAlignment=""Center"" Margin=""{iconPad}"">
            <Image Source=""{{Binding Icon}}"" Stretch=""Uniform"" />
            {SubgroupChip}
        </Grid>
  {BadgeDot}
    {NotifDotXaml("0,5,5,0")} 
</Grid>
</DataTemplate>");
            int EFFECTIVE_BUTTON_WIDTH = BUTTON_SIZE + (BUTTON_MARGIN * 2);
            _panelTemplate = (ItemsPanelTemplate)XamlReader.Load(
                $@"<ItemsPanelTemplate xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation""
                xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml"">
                <ItemsWrapGrid CacheLength=""0"" Orientation=""Horizontal""
                              ItemWidth=""{EFFECTIVE_BUTTON_WIDTH}"" ItemHeight=""{EFFECTIVE_BUTTON_WIDTH}""
                              HorizontalAlignment=""Center"" VerticalAlignment=""Center""/>
            </ItemsPanelTemplate>");
        }


        private PopupItem _extItem;   // the item whose extension popup is open
        private PopupItem _extClosedItem;      // the item whose extension popup was just closed
        private DateTime _extClosedAt = DateTime.MinValue;
        private void SetExtItem(PopupItem item) {
            if (item == null && _extItem != null) { _extClosedItem = _extItem; _extClosedAt = DateTime.Now; }
            if (_extItem != null) _extItem.SubOpen = false;
            _extItem = item;
            if (item != null) item.SubOpen = true;
        }

        // True when the click that is being handled is the one that just closed this item's popup: it must not reopen it.
        private bool ClosedByThisClick(PopupItem item) {
            if (item == null || !ReferenceEquals(item, _extClosedItem) || _lastClickAt == DateTime.MinValue) return false;
            bool yes = (_extClosedAt - _lastClickAt).TotalMilliseconds > -50 && (DateTime.Now - _extClosedAt).TotalMilliseconds < 3000;
            _extClosedItem = null;
            return yes;
        }

        // Any press inside this window closes the open extension popup (same as NestedGroups).
        private void OnAnyPointerPressed(object sender, PointerRoutedEventArgs e) {
            if (_extItem == null) return;
            ExtensionManager.CloseAll();
            SetExtItem(null);
        }
        private void CreateLabelTemplates(int fontSize) {
            int EFFECTIVE_BUTTON_WIDTH_WITH_LABEL = BUTTON_SIZE_WITH_LABEL + (BUTTON_MARGIN * 2);
            _itemTemplateWithLabel = (DataTemplate)XamlReader.Load(
                $@"<DataTemplate xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation""
    xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml"">
<Grid VerticalAlignment=""Center"" HorizontalAlignment=""Center""
      Width=""{BUTTON_SIZE_WITH_LABEL}"" Height=""{BUTTON_SIZE_WITH_LABEL}""
      Background=""Transparent"" ToolTipService.ToolTip=""{{Binding TipText}}"">
    {HotBg}
    <StackPanel VerticalAlignment=""Center"" HorizontalAlignment=""Center""
                Width=""{BUTTON_SIZE_WITH_LABEL}"" Height=""{BUTTON_SIZE_WITH_LABEL}"">
        <Grid Width=""{ICON_SIZE}"" Height=""{ICON_SIZE}"" HorizontalAlignment=""Center"" Margin=""4,6,4,2"">
            <Image Source=""{{Binding Icon}}"" Stretch=""Uniform"" />
            {SubgroupChip}
        </Grid>
        <TextBlock Text=""{{Binding ToolTip}}"" FontSize=""{fontSize}""
                   TextTrimming=""CharacterEllipsis"" TextAlignment=""Center""
                   HorizontalAlignment=""Center"" MaxWidth=""{BUTTON_SIZE_WITH_LABEL - 4}"" Opacity=""0.9"" />
    </StackPanel>
    {BadgeDot}
    {NotifDotXaml("0,3,13,0")}
</Grid>
</DataTemplate>");

            _panelTemplateWithLabel = (ItemsPanelTemplate)XamlReader.Load(
                $@"<ItemsPanelTemplate xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation""
                xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml"">
                <ItemsWrapGrid CacheLength=""0"" Orientation=""Horizontal""
                              ItemWidth=""{EFFECTIVE_BUTTON_WIDTH_WITH_LABEL}""
                              ItemHeight=""{EFFECTIVE_BUTTON_WIDTH_WITH_LABEL}""
                              HorizontalAlignment=""Center"" VerticalAlignment=""Center""/>
            </ItemsPanelTemplate>");
            int EFFECTIVE_BUTTON_HEIGHT_HORIZONTAL = BUTTON_HEIGHT_HORIZONTAL_LABEL + (BUTTON_MARGIN * 2);
            _itemTemplateHorizontalLabel = (DataTemplate)XamlReader.Load(
                $@"<DataTemplate xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation""
xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml"">
<Grid Width=""{BUTTON_WIDTH_HORIZONTAL_LABEL}"" Height=""{BUTTON_HEIGHT_HORIZONTAL_LABEL}""
      Background=""Transparent"" ToolTipService.ToolTip=""{{Binding TipText}}"">
    {HotBg}
    <StackPanel Orientation=""Horizontal"" VerticalAlignment=""Center"" HorizontalAlignment=""Left"">
        <Grid Height=""{BUTTON_HEIGHT_HORIZONTAL_LABEL}"">
            <Grid Width=""{ICON_SIZE}"" Height=""{ICON_SIZE}"" VerticalAlignment=""Center"" Margin=""8,0,8,0"">
            <Image Source=""{{Binding Icon}}"" Stretch=""Uniform"" />
            {SubgroupChip}
        </Grid>
            {BadgeDot}
    {NotifDotXaml("0,5,5,0")}
        </Grid>
        <TextBlock Text=""{{Binding ToolTip}}"" FontSize=""{fontSize}""
                   TextTrimming=""CharacterEllipsis"" VerticalAlignment=""Center""
                   Margin=""5,0,0,0""
                   MaxWidth=""{BUTTON_WIDTH_HORIZONTAL_LABEL - ICON_SIZE - 12 - 6}"" Opacity=""0.9"" />
    </StackPanel>
</Grid>
</DataTemplate>");

            _panelTemplateHorizontalLabel = (ItemsPanelTemplate)XamlReader.Load(
                $@"<ItemsPanelTemplate xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation""
                xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml"">
                <ItemsWrapGrid CacheLength=""0"" Orientation=""Horizontal""
                              ItemWidth=""{BUTTON_WIDTH_HORIZONTAL_LABEL + (BUTTON_MARGIN * 2)}""
                              ItemHeight=""{EFFECTIVE_BUTTON_HEIGHT_HORIZONTAL}""
                              HorizontalAlignment=""Left"" VerticalAlignment=""Center""/>
            </ItemsPanelTemplate>");
        }

        private DateTime _lastConfigLoad = DateTime.MinValue;
        private DateTime _lastDirectOpenAt = DateTime.MinValue;
        private string _lastDirectGroup;

        private async Task LoadConfiguration() {

            if (Interlocked.CompareExchange(ref _isLoadingConfig, 1, 0) != 0) return;
            try {
                string configPath = JsonConfigHelper.GetDefaultConfigPath();

                _groups = await Task.Run(() => {
                    string json = JsonConfigHelper.ReadJsonFromFile(configPath);
                    return JsonSerializer.Deserialize<Dictionary<string, GroupData>>(json, JsonOptions);
                });
                _lastConfigLoad = File.GetLastWriteTime(configPath);

                if (_groups != null) {
                    if (_parentPopup == null && !string.IsNullOrEmpty(_groupFilter)) {
                        var single = _groups.FirstOrDefault(g =>
                            g.Value.GroupName.Equals(_groupFilter, StringComparison.OrdinalIgnoreCase)).Value;
                        // The extension that handles folders decides whether this group opens a folder directly (IGroupOpenHandler).
                        string folder = single == null ? null : ExtensionManager.DirectTarget(single.GroupName);
                        if (folder != null) {
                            // LoadConfiguration can run twice for one open (WM_COPYDATA + Activated). Only that case is a duplicate:
                            // the same group, still open, within a second. A different group, or a reopen after a close, must go through.
                            bool duplicate = _isPopupCurrentlyOpen
                                && string.Equals(_lastDirectGroup, single.GroupName, StringComparison.OrdinalIgnoreCase)
                                && (DateTime.Now - _lastDirectOpenAt).TotalMilliseconds <= 1000;
                            if (!duplicate) {
                                _lastDirectOpenAt = DateTime.Now;
                                _lastDirectGroup = single.GroupName;
                                if (ExtensionManager.CanHandle("folder")) {
                                    _wasLaunchedFromTaskbar = false;
                                    _isPopupCurrentlyOpen = true;
                                    var at = _receivedCursorPos ?? _lastClickPos;
                                    _receivedCursorPos = null;
                                    OpenFolderPopup(folder, at, single);
                                }
                                else {
                                    TryLaunchApp(folder, "");
                                }
                            }
                            return;
                        }
                    }
                    var timer = Stopwatch.StartNew();
                    var show = await InitializeWindow();
                    bool drawFirst = false;
                    Debug.WriteLine($"[Perf] init {timer.ElapsedMilliseconds}ms");
                    try {
                        await CreateDynamicContent();
                        Trace("content-done");
                        Debug.WriteLine($"[Perf] content {timer.ElapsedMilliseconds}ms");

                        if (!string.IsNullOrEmpty(_groupFilter)) {
                            var filteredGroup = _groups.FirstOrDefault(g =>
                                g.Value.GroupName.Equals(_groupFilter, StringComparison.OrdinalIgnoreCase));
                            if (filteredGroup.Key != null) {
                                string headerPosition = filteredGroup.Value.HeaderPosition ?? "Top";
                                string layout = filteredGroup.Value.Layout ?? "Default";
                                _isCardLayout = (layout == "Card");
                                bool groupHeader = filteredGroup.Value.GroupHeader;

                                ApplyGroupLayout(headerPosition, layout, groupHeader);
                            }
                        }
                        // without the content animation, have the grid in the first frame instead of popping in mid-slide
                        drawFirst = !(await SettingsHelper.LoadSettingsAsync()).EnableContentSlideAnimation;
                        if (drawFirst) GridPanel.Opacity = 1;
                        MainGrid.UpdateLayout();   // create the item containers now, not during the slide
                        Trace("layout-done");
                        Trace($"built {(_gridView?.ItemsPanelRoot as Panel)?.Children.Count} of {PopupItems.Count}, capped={_heightCapped}");   // new
                        await ElementCompositionPreview.GetElementVisual(MainGrid).Compositor.RequestCommitAsync();
                        Trace("layout-commit");    // new
                        Debug.WriteLine($"[Perf] layout {timer.ElapsedMilliseconds}ms, {PopupItems.Count} items, {(_gridView?.ItemsPanelRoot as Panel)?.Children.Count} built, max height {_gridView?.MaxHeight:0}");
                    }
                    finally {
                        // skip if the popup was closed while the content was being built
                        if (!_disposed && (_parentPopup != null || _isPopupCurrentlyOpen)) {
                            // A hidden window has drawn nothing yet: show it cloaked (invisible) until it has,
                            // or the slide starts on a blurry frame. Same as the folder popup.
                            var hwnd = this.GetWindowHandle();
                            SetCloak(hwnd, true);
                            NativeMethods.ShowWindow(hwnd, NativeMethods.SW_SHOWNOACTIVATE);
                            await ElementCompositionPreview.GetElementVisual(MainGrid).Compositor.RequestCommitAsync();
                            Trace("cloaked-commit");   // new
                            //await Task.Delay(30);
                            Trace("before-slide");     // new
                            if (!_disposed && (_parentPopup != null || _isPopupCurrentlyOpen)) {   // not closed meanwhile
                                show();
                                Trace("shown");
                                RefreshFrame();
                                _windowShown.TrySetResult();
                            }
                            else this.Hide();
                            SetCloak(hwnd, false);
                        }
                    }
                }
            }
            catch (Exception ex) {
                Debug.WriteLine($"Error loading configuration: {ex.Message}");
            }
            finally {
                Interlocked.Exchange(ref _isLoadingConfig, 0);
            }
        }
        private static void SetCloak(IntPtr hWnd, bool on) {
            int value = on ? 1 : 0;
            NativeMethods.DwmSetWindowAttribute(hWnd, 13 /* DWMWA_CLOAK */, ref value, sizeof(int));
        }

        private async Task CreateDynamicContent() {
            UnsubscribeGridViewHandlers();
            PopupItems.Clear();
            GridPanel.Children.Clear();
            HeaderText.Text = "";
            ResetSearch();   // the window is reused: every open starts without a search
            _anyGroupDisplayed = false;
            GridPanel.RenderTransform = null;
            GridPanel.Opacity = 0;
            _iconLoadCts.Cancel();
            _iconLoadCts = new CancellationTokenSource();
            _badgeTimer?.Stop();
            // Fix: snapshot _groups locally. The field can be nulled by a concurrent
            // deactivation/cleanup (queued via DispatcherQueue) while this loop is
            // suspended at the `await LoadGridItems` below, during rapid open/close.
            var groupsSnapshot = _groups;
            if (groupsSnapshot == null) return;

            foreach (var group in groupsSnapshot) {
                if (_groupFilter != null && !group.Value.GroupName.Equals(_groupFilter, StringComparison.OrdinalIgnoreCase))
                    continue;

                _anyGroupDisplayed = true;

                if (group.Value.GroupHeader) {
                    Header.Visibility = Visibility.Visible;
                    HeaderText.Text = group.Value.GroupName;
                    ScrollView.Margin = new Thickness(0, 0, 0, 5);
                }
                else {
                    Header.Visibility = Visibility.Collapsed;
                    ScrollView.Margin = new Thickness(0, 5, 0, 5);
                }
                HeaderEditButton.Visibility = group.Value.GroupHeader ? Visibility.Visible : Visibility.Collapsed;

                // Hidden, not collapsed: it keeps its space, so the header (and the popup height) stays the same.
                bool editButton = group.Value.GroupHeader && group.Value.ShowEditButton;
                _editButtonShown = editButton;
                HeaderEditButton.Opacity = editButton ? 1 : 0;
                HeaderEditButton.IsHitTestVisible = editButton;
                HeaderEditButton.IsTabStop = editButton;
                // the box sits inside the header when both are set to the same side
                string headerSide = group.Value.HeaderPosition ?? "Top";
                _searchSide = group.Value.SearchPosition is "Top" or "Bottom" ? group.Value.SearchPosition : headerSide;
                _searchInHeader = group.Value.GroupHeader && _searchSide == headerSide;
                bool searchButton = group.Value.GroupHeader && group.Value.ShowSearchButton;
                HeaderSearchButton.Opacity = searchButton ? 1 : 0;   // keeps its space, like the edit button
                HeaderSearchButton.IsHitTestVisible = HeaderSearchButton.IsTabStop = searchButton;
                _showTooltips = group.Value.ShowTooltips;

                bool useHorizontalLabels = _showLabels && _labelPosition == "Right";
                DataTemplate selectedItemTemplate;
                ItemsPanelTemplate selectedPanelTemplate;

                if (useHorizontalLabels) {
                    selectedItemTemplate = _itemTemplateHorizontalLabel;
                    selectedPanelTemplate = _panelTemplateHorizontalLabel;
                }
                else if (_showLabels) {
                    selectedItemTemplate = _itemTemplateWithLabel;
                    selectedPanelTemplate = _panelTemplateWithLabel;
                }
                else {
                    selectedItemTemplate = _itemTemplate;
                    selectedPanelTemplate = _panelTemplate;
                }

                _gridView = new GridView {
                    SelectionMode = ListViewSelectionMode.None,
                    IsItemClickEnabled = true,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    CanDragItems = true,
                    CanReorderItems = _sortMode != "Alphabetical",   // changed from: true
                    AllowDrop = true,
                    ItemTemplate = selectedItemTemplate,
                    ItemsPanel = selectedPanelTemplate,
                    ItemContainerStyle = GetGridItemStyle(),
                };

                _gridView.ItemContainerTransitions = new TransitionCollection {
            new RepositionThemeTransition { IsStaggeringEnabled = false }
        };
                _gridView.RightTapped += GridView_RightTapped;
                _gridView.DragItemsCompleted += GridView_DragItemsCompleted;
                _gridView.ItemClick += GridView_ItemClick;
                HookPressAnimation(_gridView);
                // tag subgroup items so the Hover Open extension can find them; set on every reuse of a container
                _gridView.ContainerContentChanging += (_, e) => Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(
                    e.ItemContainer, e.Item is PopupItem { IsSubgroup: true } ? "AppGroupSubgroup" : "");

                var currentGridView = _gridView;
                await LoadGridItems(group.Value.Path);
                if (currentGridView == null) return;

                currentGridView.ItemsSource = PopupItems;
                Trace("source-set");   // new
                _gridView = currentGridView;
                FitGridHeight();   // before the first layout, or every item gets built
                GridPanel.Children.Add(currentGridView);
                Trace("grid-added");   // new

                if (!_anyGroupDisplayed) {
                    GridPanel.Children.Add(new TextBlock {
                        Text = Loc.T("PopupNoGroupMatch", _groupFilter),
                        Margin = new Thickness(10),
                        TextWrapping = TextWrapping.Wrap,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        TextAlignment = TextAlignment.Center
                    });
                    this.AppWindow.Resize(new SizeInt32(250, 120));
                }
            }
            StartBadgeRefresh();
            Trace("badges-done");
        }

        //        private async Task CreateDynamicContent() {
        //            UnsubscribeGridViewHandlers();
        //            PopupItems.Clear();
        //            GridPanel.Children.Clear();
        //            HeaderText.Text = "";
        //            ResetSearch();   // the window is reused: every open starts without a search
        //            _anyGroupDisplayed = false;
        //            GridPanel.RenderTransform = null;
        //            GridPanel.Opacity = 0;
        //            _iconLoadCts.Cancel();
        //            _iconLoadCts = new CancellationTokenSource();

        //            // Fix: snapshot _groups locally. The field can be nulled by a concurrent
        //            // deactivation/cleanup (queued via DispatcherQueue) while this loop is
        //            // suspended at the `await LoadGridItems` below, during rapid open/close.
        //            var groupsSnapshot = _groups;
        //            if (groupsSnapshot == null) return;

        //            foreach (var group in groupsSnapshot) {
        //                if (_groupFilter != null && !group.Value.GroupName.Equals(_groupFilter, StringComparison.OrdinalIgnoreCase))
        //                    continue;

        //                _anyGroupDisplayed = true;

        //                if (group.Value.GroupHeader) {
        //                    Header.Visibility = Visibility.Visible;
        //                    HeaderText.Text = group.Value.GroupName;
        //                    ScrollView.Margin = new Thickness(0, 0, 0, 5);
        //                }
        //                else {
        //                    Header.Visibility = Visibility.Collapsed;
        //                    ScrollView.Margin = new Thickness(0, 5, 0, 5);
        //                }
        //                HeaderEditButton.Visibility = group.Value.GroupHeader ? Visibility.Visible : Visibility.Collapsed;

        //                // Hidden, not collapsed: it keeps its space, so the header (and the popup height) stays the same.
        //                bool editButton = group.Value.GroupHeader && group.Value.ShowEditButton;
        //                _editButtonShown = editButton;
        //                HeaderEditButton.Opacity = editButton ? 1 : 0;
        //                HeaderEditButton.IsHitTestVisible = editButton;
        //                HeaderEditButton.IsTabStop = editButton;
        //                // the box sits inside the header when both are set to the same side
        //                string headerSide = group.Value.HeaderPosition ?? "Top";
        //                _searchSide = group.Value.SearchPosition is "Top" or "Bottom" ? group.Value.SearchPosition : headerSide;
        //                _searchInHeader = group.Value.GroupHeader && _searchSide == headerSide;
        //                bool searchButton = group.Value.GroupHeader && group.Value.ShowSearchButton;
        //                HeaderSearchButton.Opacity = searchButton ? 1 : 0;   // keeps its space, like the edit button
        //                HeaderSearchButton.IsHitTestVisible = HeaderSearchButton.IsTabStop = searchButton;
        //                _showTooltips = group.Value.ShowTooltips;

        //                bool useHorizontalLabels = _showLabels && _labelPosition == "Right";
        //                DataTemplate selectedItemTemplate;
        //                ItemsPanelTemplate selectedPanelTemplate;

        //                if (useHorizontalLabels) {
        //                    selectedItemTemplate = _itemTemplateHorizontalLabel;
        //                    selectedPanelTemplate = _panelTemplateHorizontalLabel;
        //                }
        //                else if (_showLabels) {
        //                    selectedItemTemplate = _itemTemplateWithLabel;
        //                    selectedPanelTemplate = _panelTemplateWithLabel;
        //                }
        //                else {
        //                    selectedItemTemplate = _itemTemplate;
        //                    selectedPanelTemplate = _panelTemplate;
        //                }

        //                _gridView = new GridView {
        //                    SelectionMode = ListViewSelectionMode.None,
        //                    IsItemClickEnabled = true,
        //                    HorizontalAlignment = HorizontalAlignment.Left,
        //                    CanDragItems = true,
        //                    CanReorderItems = _sortMode != "Alphabetical",   // changed from: true
        //                    AllowDrop = true,
        //                    ItemTemplate = selectedItemTemplate,
        //                    ItemsPanel = selectedPanelTemplate,
        //                    ItemContainerStyle = GetGridItemStyle(),
        //                };
        //                //_gridView.ItemContainerTransitions = null;
        //                //_gridView.Transitions = null;

        //                _gridView.ItemContainerTransitions = new TransitionCollection {
        //    new RepositionThemeTransition { IsStaggeringEnabled = false }
        //};
        //                _gridView.RightTapped += GridView_RightTapped;
        //                _gridView.DragItemsCompleted += GridView_DragItemsCompleted;
        //                _gridView.ItemClick += GridView_ItemClick;

        //                var currentGridView = _gridView;
        //                await LoadGridItems(group.Value.Path);
        //                if (currentGridView == null) return;

        //                currentGridView.ItemsSource = PopupItems;
        //                _gridView = currentGridView;
        //                FitGridHeight();   // before the first layout, or every item gets built
        //                GridPanel.Children.Add(currentGridView);

        //                if (!_anyGroupDisplayed) {
        //                    GridPanel.Children.Add(new TextBlock {
        //                        Text = Loc.T("PopupNoGroupMatch", _groupFilter),
        //                        Margin = new Thickness(10),
        //                        TextWrapping = TextWrapping.Wrap,
        //                        HorizontalAlignment = HorizontalAlignment.Center,
        //                        TextAlignment = TextAlignment.Center
        //                    });
        //                    this.AppWindow.Resize(new SizeInt32(250, 120));
        //                }
        //            }
        //            StartBadgeRefresh();
        //        }


        // A ScrollViewer offers unlimited height, so the GridView would build every item. In a full-height popup
        // it is limited to the visible space: it then scrolls itself and only builds the items near view.
        private void FitGridHeight() {
            if (_gridView == null || !_heightCapped) return;
            double around = GridPanel.Margin.Top + GridPanel.Margin.Bottom + GridPanel.Padding.Top + GridPanel.Padding.Bottom
                + ScrollView.BorderThickness.Top + ScrollView.BorderThickness.Bottom;
            double space = ScrollView.ActualHeight - Math.Max(0, around);
            if (space > 0) _gridView.MaxHeight = space;
        }

        private static ScrollViewer InnerScrollViewer(DependencyObject parent) {
            for (int i = 0; parent != null && i < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(parent); i++) {
                var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(parent, i);
                if ((child as ScrollViewer ?? InnerScrollViewer(child)) is { } found) return found;
            }
            return null;
        }

        private void UnsubscribeGridViewHandlers() {
            if (_gridView != null) {
                _gridView.RightTapped -= GridView_RightTapped;
                _gridView.DragItemsCompleted -= GridView_DragItemsCompleted;
                _gridView.ItemClick -= GridView_ItemClick;
            }
        }

        // private async Task InitializeWindow() {
        //     int maxPathItems = 1;
        //     int maxColumns = 1;
        //     bool groupHeader = false;
        //     string headerPosition = "top";
        //     string layout = "Default";
        //     _showLabels = false;
        //     _labelSize = DEFAULT_LABEL_SIZE;
        //     _labelPosition = DEFAULT_LABEL_POSITION;
        //     _currentColumns = 1;

        //     if (!string.IsNullOrEmpty(_groupFilter) && _groups.Values.Any(g =>
        //         g.GroupName.Equals(_groupFilter, StringComparison.OrdinalIgnoreCase))) {
        //         var filteredGroup = _groups.FirstOrDefault(g =>
        //             g.Value.GroupName.Equals(_groupFilter, StringComparison.OrdinalIgnoreCase));

        //         maxPathItems = filteredGroup.Value.Path.Count;
        //         maxColumns = filteredGroup.Value.GroupCol;
        //         groupHeader = filteredGroup.Value.GroupHeader;
        //         iconGroup = filteredGroup.Value.GroupIcon;
        //         _showLabels = filteredGroup.Value.ShowLabels;
        //         _labelSize = filteredGroup.Value.LabelSize > 0 ? filteredGroup.Value.LabelSize : DEFAULT_LABEL_SIZE;
        //         _labelPosition = filteredGroup.Value.LabelPosition ?? DEFAULT_LABEL_POSITION;
        //         _currentColumns = maxColumns;
        //         headerPosition = filteredGroup.Value.HeaderPosition ?? "Top";
        //         layout = filteredGroup.Value.Layout ?? "Default";
        //         _sortMode = filteredGroup.Value.SortMode ?? "Manual";

        //         if (_showLabels) CreateLabelTemplates(_labelSize);
        //         if (!int.TryParse(filteredGroup.Key, out _groupId))
        //             Debug.WriteLine($"Error: Group key '{filteredGroup.Key}' is not a valid integer ID");
        //     }
        //     else {
        //         foreach (var group in _groups.Values) {
        //             maxPathItems = Math.Max(maxPathItems, group.Path.Count);
        //             maxColumns = Math.Max(maxColumns, group.GroupCol);
        //         }
        //         _currentColumns = maxColumns;
        //     }

        //     //DispatcherQueue.TryEnqueue(() => ApplyGroupLayout(headerPosition, layout, groupHeader));
        //     ApplyGroupLayout(headerPosition, layout, groupHeader);
        //     MainGrid.UpdateLayout();
        //     bool useHorizontalLabels = _showLabels && _labelPosition == "Right";
        //     int buttonWidth = useHorizontalLabels ? BUTTON_WIDTH_HORIZONTAL_LABEL
        //         : _showLabels ? BUTTON_SIZE_WITH_LABEL : BUTTON_SIZE;
        //     int buttonHeight = useHorizontalLabels ? BUTTON_HEIGHT_HORIZONTAL_LABEL
        //         : _showLabels ? BUTTON_SIZE_WITH_LABEL : BUTTON_SIZE;

        //     int numberOfRows = (int)Math.Ceiling((double)maxPathItems / maxColumns);
        //     int dynamicWidth = maxColumns * (buttonWidth + BUTTON_MARGIN * 2);
        //     if (groupHeader && maxColumns < 2 && !useHorizontalLabels)
        //         dynamicWidth = 2 * (buttonWidth + BUTTON_MARGIN * 2);
        //     if (useHorizontalLabels)
        //         dynamicWidth = Math.Max(dynamicWidth, BUTTON_WIDTH_HORIZONTAL_LABEL + (BUTTON_MARGIN * 2));

        //     int dynamicHeight = numberOfRows * (buttonHeight + BUTTON_MARGIN * 2);
        //     NativeMethods.POINT? dpiTargetPoint = _parentPopup != null
        //? _lastClickPos
        //: (_receivedCursorPos ?? (NativeMethods.GetCursorPos(out var liveCursor) ? liveCursor : (NativeMethods.POINT?)null));

        //     var displayInfo = GetDisplayInformation(dpiTargetPoint);
        //     float scaleFactor = displayInfo.Item1;

        //     int scaledWidth = (int)(dynamicWidth * scaleFactor);
        //     int scaledHeight = (int)(dynamicHeight * scaleFactor);
        //     if (groupHeader) scaledHeight += 40;

        //     int finalWidth = scaledWidth + 30;
        //     int finalHeight = scaledHeight + 20;
        //     if (layout == "Card" && groupHeader) finalHeight += 15;

        //     int screenHeight = (int)DisplayArea.Primary.WorkArea.Height;
        //     int maxAllowedHeight = screenHeight - 30;
        //     if (finalHeight > maxAllowedHeight) finalHeight = maxAllowedHeight;

        //     NativeMethods.PositionWindowOffScreen(this.GetWindowHandle());
        //     _windowHelper.SetSize(finalWidth, finalHeight);
        //     MainGrid.UpdateLayout(); // force XAML layout pass synchronously


        //     var compositor = ElementCompositionPreview.GetElementVisual(MainGrid).Compositor;
        //     await compositor.RequestCommitAsync();
        //     _windowHelper.IsAlwaysOnTop = true;
        //     if (_parentPopup == null) _isPopupCurrentlyOpen = true;
        //     if (_parentPopup != null) {
        //         PositionSubPopupNearParent();
        //         MainGrid.UpdateLayout();
        //         NativeMethods.ShowWindow(this.GetWindowHandle(), NativeMethods.SW_SHOWNOACTIVATE);

        //     }
        //     else if (IsLaunchedFromTaskbar(_receivedCursorPos)) {
        //         _wasLaunchedFromTaskbar = true;
        //         NativeMethods.PositionWindowOffScreenBelow(this.GetWindowHandle());
        //         MainGrid.UpdateLayout();

        //         NativeMethods.PositionWindowAboveTaskbar(this.GetWindowHandle(), show: false, cursorOverride: _receivedCursorPos);

        //         var settings = await SettingsHelper.LoadSettingsAsync();
        //         if (settings.EnableWindowSlideAnimation) {
        //             AnimateWindowSlideUp(this.GetWindowHandle(), isSubPopup: false, onComplete: null, cursorOverride: _receivedCursorPos);
        //         }
        //         else {
        //             NativeMethods.ShowWindow(this.GetWindowHandle(), NativeMethods.SW_SHOWNOACTIVATE);
        //         }
        //         _receivedCursorPos = null;
        //         return;
        //     }
        //     else {
        //         _wasLaunchedFromTaskbar = false;
        //         NativeMethods.PositionWindowAboveTaskbar(this.GetWindowHandle(), show: false, cursorOverride: _receivedCursorPos);
        //         NativeMethods.ShowWindow(this.GetWindowHandle(), NativeMethods.SW_SHOWNOACTIVATE);
        //         _receivedCursorPos = null;
        //     }



        //     //DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Normal, TriggerContentAnimation);


        // }

        private async Task<Action> InitializeWindow() {
            Trace("init-start");
            var settings = await SettingsHelper.LoadSettingsAsync();
            int maxPathItems = 1;
            int maxColumns = 1;
            bool groupHeader = false;
            string headerPosition = "top";
            string layout = "Default";
            _showLabels = false;
            _labelSize = DEFAULT_LABEL_SIZE;
            _labelPosition = DEFAULT_LABEL_POSITION;
            _currentColumns = 1;
            var filteredGroup = _groups.FirstOrDefault(g =>
    g.Value.GroupName.Equals(_groupFilter, StringComparison.OrdinalIgnoreCase));
            bool foundGroup = !string.IsNullOrEmpty(_groupFilter) && filteredGroup.Key != null;


            if (!string.IsNullOrEmpty(_groupFilter)) {
                foreach (var kvp in _groups) {
                    if (kvp.Value.GroupName.Equals(_groupFilter, StringComparison.OrdinalIgnoreCase)) {
                        filteredGroup = kvp;
                        foundGroup = true;
                        break;
                    }
                }
            }

            if (foundGroup) {
                maxPathItems = filteredGroup.Value.Path.Count;
                maxColumns = JsonConfigHelper.ResolveColumns(filteredGroup.Value.GroupCol, maxPathItems);
                groupHeader = filteredGroup.Value.GroupHeader;
                iconGroup = filteredGroup.Value.GroupIcon;
                _showLabels = filteredGroup.Value.ShowLabels;
                _labelSize = filteredGroup.Value.LabelSize > 0 ? filteredGroup.Value.LabelSize : DEFAULT_LABEL_SIZE;
                _labelPosition = filteredGroup.Value.LabelPosition ?? DEFAULT_LABEL_POSITION;
                _currentColumns = maxColumns;
                headerPosition = filteredGroup.Value.HeaderPosition ?? "Top";
                layout = filteredGroup.Value.Layout ?? "Default";
                _sortMode = filteredGroup.Value.SortMode ?? "Manual";
                if (ApplyIconSize(filteredGroup.Value.IconSize)) InitializeTemplates();
                if (_showLabels) CreateLabelTemplates(_labelSize);
                if (!int.TryParse(filteredGroup.Key, out _groupId))
                    Debug.WriteLine($"Error: Group key '{filteredGroup.Key}' is not a valid integer ID");
            }
            else {
                if (ApplyIconSize("Normal")) InitializeTemplates();
                foreach (var group in _groups.Values) {
                    maxPathItems = Math.Max(maxPathItems, group.Path.Count);
                    maxColumns = Math.Max(maxColumns, JsonConfigHelper.ResolveColumns(group.GroupCol, group.Path.Count));
                }
                _currentColumns = maxColumns;
            }

            //DispatcherQueue.TryEnqueue(() => ApplyGroupLayout(headerPosition, layout, groupHeader));
            _beforeSearch = null;   // the popup is being sized afresh
            ApplyGroupLayout(headerPosition, layout, groupHeader);
            MainGrid.UpdateLayout();
            bool useHorizontalLabels = _showLabels && _labelPosition == "Right";
            int buttonWidth = useHorizontalLabels ? BUTTON_WIDTH_HORIZONTAL_LABEL
                : _showLabels ? BUTTON_SIZE_WITH_LABEL : BUTTON_SIZE;
            int buttonHeight = useHorizontalLabels ? BUTTON_HEIGHT_HORIZONTAL_LABEL
                : _showLabels ? BUTTON_SIZE_WITH_LABEL : BUTTON_SIZE;

            int numberOfRows = (int)Math.Ceiling((double)maxPathItems / maxColumns);
            int dynamicWidth = maxColumns * (buttonWidth + BUTTON_MARGIN * 2);
            if (groupHeader && maxColumns < 2 && !useHorizontalLabels)
                dynamicWidth = 2 * (buttonWidth + BUTTON_MARGIN * 2);
            if (useHorizontalLabels)
                dynamicWidth = Math.Max(dynamicWidth, BUTTON_WIDTH_HORIZONTAL_LABEL + (BUTTON_MARGIN * 2));

            int dynamicHeight = numberOfRows * (buttonHeight + BUTTON_MARGIN * 2);
            NativeMethods.POINT? dpiTargetPoint = _parentPopup != null
        ? _lastClickPos
        : (_receivedCursorPos ?? (NativeMethods.GetCursorPos(out var liveCursor) ? liveCursor : (NativeMethods.POINT?)null));

            var displayInfo = GetDisplayInformation(dpiTargetPoint);
            float scaleFactor = displayInfo.Item1;

            int scaledWidth = (int)(dynamicWidth * scaleFactor);
            int scaledHeight = (int)(dynamicHeight * scaleFactor);
            if (groupHeader) scaledHeight += (int)(40 * scaleFactor);

            int finalWidth = scaledWidth + (int)(30 * scaleFactor);
            int finalHeight = scaledHeight + (int)(20 * scaleFactor);
            if (layout == "Card" && groupHeader) finalHeight += (int)(15 * scaleFactor);
            int screenHeight = (int)DisplayArea.Primary.WorkArea.Height;
            int maxAllowedHeight = screenHeight - 30;
            _heightCapped = finalHeight > maxAllowedHeight;
            if (_heightCapped) finalHeight = maxAllowedHeight;

            NativeMethods.PositionWindowOffScreen(this.GetWindowHandle());
            _windowHelper.SetSize(finalWidth, finalHeight);
            MainGrid.UpdateLayout(); // force XAML layout pass synchronously


            var compositor = ElementCompositionPreview.GetElementVisual(MainGrid).Compositor;
            Trace("before-commit");
            await compositor.RequestCommitAsync();
            Trace("after-commit");
            NativeMethods.PositionWindowOffScreen(this.GetWindowHandle());
            if (dpiTargetPoint.HasValue)
                NativeMethods.MoveWindowToMonitorOf(this.GetWindowHandle(), dpiTargetPoint.Value);
            Trace("after-move-monitor");
            _windowHelper.SetSize(finalWidth, finalHeight);
            _windowHelper.IsAlwaysOnTop = true;
            Trace("before-show");
            if (_parentPopup == null) _isPopupCurrentlyOpen = true;
            // Shown by the caller once the items exist: SetWindowPos from the slide thread waits for the
            // UI thread, so building the grid during the slide makes it stutter.
            return () => {
                _slideTask = Task.CompletedTask;   // paths without a slide don't wait
                //  Debug.WriteLine($"[Init] pos={(_receivedCursorPos.HasValue ? $"{_receivedCursorPos.Value.X},{_receivedCursorPos.Value.Y}" : "null")} fromTaskbar={IsLaunchedFromTaskbar(_receivedCursorPos)} autoHide={NativeMethods.IsTaskbarAutoHide()}");
                if (_parentPopup != null) {
                    PositionSubPopupNearParent();
                    MainGrid.UpdateLayout();
                    NativeMethods.ShowWindow(this.GetWindowHandle(), NativeMethods.SW_SHOWNOACTIVATE);

                }
                else if (IsLaunchedFromTaskbar(_receivedCursorPos)) {
                    _wasLaunchedFromTaskbar = true;

                    //NativeMethods.PositionWindowOffScreenBelow(this.GetWindowHandle());
                    MainGrid.UpdateLayout();

                    _windowHelper.SetSize(finalWidth, finalHeight);
                    NativeMethods.PositionWindowAboveTaskbar(this.GetWindowHandle(), show: false, cursorOverride: _receivedCursorPos);

                    if (settings.EnableWindowSlideAnimation) {
                        var slid = new TaskCompletionSource();
                        _slideTask = slid.Task;
                        AnimateWindowSlideUp(this.GetWindowHandle(), isSubPopup: false,
                            onComplete: () => slid.TrySetResult(), cursorOverride: _receivedCursorPos);
                    }
                    else {
                        NativeMethods.ShowWindow(this.GetWindowHandle(), NativeMethods.SW_SHOWNOACTIVATE);
                    }
                    //_receivedCursorPos = null;
                    return;
                }
                else {
                    _wasLaunchedFromTaskbar = false;
                    NativeMethods.PositionWindowAboveTaskbar(this.GetWindowHandle(), show: false, cursorOverride: _receivedCursorPos);
                    NativeMethods.ShowWindow(this.GetWindowHandle(), NativeMethods.SW_SHOWNOACTIVATE);
                    //_receivedCursorPos = null;
                }
            };
        }
        // A window filled while hidden can show a light strip at the top until it is resized: resize 1px and back.
        private void RefreshFrame() {
            var hwnd = this.GetWindowHandle();
            if (!NativeMethods.GetWindowRect(hwnd, out var r)) return;
            int width = r.right - r.left, height = r.bottom - r.top;
            const uint flags = NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE;
            NativeMethods.SetWindowPos(hwnd, IntPtr.Zero, 0, 0, width, height + 1, flags);
            NativeMethods.SetWindowPos(hwnd, IntPtr.Zero, 0, 0, width, height, flags);
        }
        private void HideAndResetSize() {
            Trace("hide-reset");
            this.Hide();
            var offscreen = GetOffscreenSize();
            _windowHelper.SetSize(offscreen.Width, offscreen.Height);
            NativeMethods.PositionWindowOffScreen(this.GetWindowHandle());
            ClearContent();
        }

        private void ClearContent() {
            UnsubscribeGridViewHandlers();
            _iconLoadCts.Cancel();
            _iconLoadCts = new CancellationTokenSource();
            PopupItems.Clear();
            GridPanel.Children.Clear();
            GridPanel.Opacity = 0;
            Header.Visibility = Visibility.Collapsed;
            HeaderText.Text = "";
            _anyGroupDisplayed = false;
        }
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern int GetWindowLongW(IntPtr hWnd, int nIndex);
        private static bool IsTopmost(IntPtr h) => (GetWindowLongW(h, -20) & 0x8) != 0;
        private void TriggerContentAnimation() {
            GridPanel.Opacity = 1;
            NativeMethods.GetCursorPos(out NativeMethods.POINT cursor);
            IntPtr monitor = NativeMethods.MonitorFromPoint(cursor, NativeMethods.MONITOR_DEFAULTTONEAREST);
            var mi = new NativeMethods.MONITORINFO {
                cbSize = (uint)Marshal.SizeOf<NativeMethods.MONITORINFO>()
            };
            NativeMethods.GetMonitorInfo(monitor, ref mi);

            bool workEqualsMonitor =
                mi.rcWork.top == mi.rcMonitor.top && mi.rcWork.bottom == mi.rcMonitor.bottom &&
                mi.rcWork.left == mi.rcMonitor.left && mi.rcWork.right == mi.rcMonitor.right;

            bool slideOnX = false;

            double slideFrom = 40;

            if (_parentPopup != null) {
                if (!workEqualsMonitor) {
                    if (mi.rcWork.left > mi.rcMonitor.left) { slideOnX = true; slideFrom = -40; }
                    else if (mi.rcWork.right < mi.rcMonitor.right) { slideOnX = true; slideFrom = 40; }
                    else if (mi.rcWork.top > mi.rcMonitor.top) { slideOnX = false; slideFrom = -40; }
                    else { slideOnX = false; slideFrom = 40; }
                }
                else { slideOnX = false; slideFrom = 40; }
            }
            else {
                bool fromTaskbar = IsLaunchedFromTaskbar();
                if (!fromTaskbar) { slideOnX = false; slideFrom = 40; }
                else if (!workEqualsMonitor) {
                    if (mi.rcWork.left > mi.rcMonitor.left) { slideOnX = true; slideFrom = -40; }
                    else if (mi.rcWork.right < mi.rcMonitor.right) { slideOnX = true; slideFrom = 40; }
                    else if (mi.rcWork.top > mi.rcMonitor.top) { slideOnX = false; slideFrom = -40; }
                    else { slideOnX = false; slideFrom = 40; }
                }
            }

            var transform = new Microsoft.UI.Xaml.Media.TranslateTransform {
                X = slideOnX ? slideFrom : 0,
                Y = slideOnX ? 0.5 : slideFrom
            };
            GridPanel.RenderTransform = transform;

            var sb = new Storyboard();
            var slideAnim = new DoubleAnimation {
                From = slideFrom,
                To = slideOnX ? 0 : 0.5,
                Duration = new Duration(TimeSpan.FromMilliseconds(350)),
                EasingFunction = new CircleEase { EasingMode = EasingMode.EaseOut }
            };
            Storyboard.SetTarget(slideAnim, transform);
            Storyboard.SetTargetProperty(slideAnim, slideOnX ? "X" : "Y");

            var fadeAnim = new DoubleAnimation {
                From = 0,
                To = 1,
                Duration = new Duration(TimeSpan.FromMilliseconds(150))
            };
            Storyboard.SetTarget(fadeAnim, GridPanel);
            Storyboard.SetTargetProperty(fadeAnim, "Opacity");

            sb.Children.Add(slideAnim);
            sb.Children.Add(fadeAnim);
            _entranceStoryboard = sb;
            _entranceStarted = true;
            sb.Completed += (s, e) => {
                GridPanel.RenderTransform = null;
            };

            sb.Begin();
        }
        private void StopEntranceStoryboard() {

            if (_entranceStarted && _entranceStoryboard != null) {
                try { _entranceStoryboard.Stop(); } catch { }
                _entranceStoryboard = null;
                _entranceStarted = false;
            }
        }

        private void PositionSubPopupNearParent() {
            try {
                if (!NativeMethods.GetWindowRect(this.GetWindowHandle(), out NativeMethods.RECT wr)) return;
                int subWidth = wr.right - wr.left;
                int subHeight = wr.bottom - wr.top;

                // Use last click position instead of live cursor
                NativeMethods.POINT cursor = _lastClickPos;

                IntPtr monitor = NativeMethods.MonitorFromPoint(cursor, NativeMethods.MONITOR_DEFAULTTONEAREST);
                var mi = new NativeMethods.MONITORINFO { cbSize = (uint)Marshal.SizeOf<NativeMethods.MONITORINFO>() };
                NativeMethods.GetMonitorInfo(monitor, ref mi);

                bool workEqualsMonitor =
                    mi.rcWork.top == mi.rcMonitor.top && mi.rcWork.bottom == mi.rcMonitor.bottom &&
                    mi.rcWork.left == mi.rcMonitor.left && mi.rcWork.right == mi.rcMonitor.right;

                bool taskbarOnTop = !workEqualsMonitor && mi.rcWork.top > mi.rcMonitor.top;
                bool taskbarOnLeft = !workEqualsMonitor && mi.rcWork.left > mi.rcMonitor.left;
                bool taskbarOnRight = !workEqualsMonitor && mi.rcWork.right < mi.rcMonitor.right;

                int x, y;
                if (taskbarOnLeft) {
                    x = cursor.X + 10;
                    if (x + subWidth > mi.rcWork.right) x = cursor.X - subWidth - 10;
                    y = cursor.Y - subHeight / 2;
                }
                else if (taskbarOnRight) {
                    x = cursor.X - subWidth - 10;
                    if (x < mi.rcWork.left) x = cursor.X + 10;
                    y = cursor.Y - subHeight / 2;
                }
                else if (taskbarOnTop) {
                    x = cursor.X - subWidth / 2;
                    y = cursor.Y + 10;
                    if (y + subHeight > mi.rcWork.bottom) y = mi.rcWork.bottom - subHeight;
                }
                else {
                    x = cursor.X - subWidth / 2;
                    y = cursor.Y - subHeight - 10;
                    if (y < mi.rcWork.top) y = mi.rcWork.top;
                }

                x = Math.Max(mi.rcWork.left, Math.Min(x, mi.rcWork.right - subWidth));
                y = Math.Max(mi.rcWork.top, Math.Min(y, mi.rcWork.bottom - subHeight));

                NativeMethods.SetWindowPos(this.GetWindowHandle(), IntPtr.Zero, x, y, 0, 0,
                    NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
            }
            catch (Exception ex) {
                Debug.WriteLine($"PositionSubPopupNearParent error: {ex.Message}");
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

        private string _currentGridIconPath;

        private async Task CreateGridIconFromReorder(string groupName, IList<PopupItem> items) {
            try {
                if (items == null || !items.Any()) return;

                var filteredGroup = _groups.FirstOrDefault(g =>
                    g.Value.GroupName.Equals(groupName, StringComparison.OrdinalIgnoreCase));
                if (filteredGroup.Key == null) return;

                string currentIcon = filteredGroup.Value.GroupIcon;
                if (!currentIcon.Contains("grid")) return;

                int gridSize = currentIcon.Contains("grid3") ? 3 : 2;
                var gridItems = items.Take(gridSize * gridSize).Select(item => new ExeFileModel {
                    FileName = item.Name,
                    FilePath = item.Path,
                    Icon = item.Icon?.UriSource?.LocalPath ?? "",
                    Tooltip = item.ToolTip,
                    Args = item.Args,
                    IconPath = item.CustomIconPath
                }).ToList();

                IconHelper iconHelper = new IconHelper();
                string newGridIconPath = await iconHelper.CreateGridIconForPopupAsync(gridItems, gridSize, groupName);

                if (!string.IsNullOrEmpty(newGridIconPath)) {
                    _currentGridIconPath = newGridIconPath;
                    await UpdateShortcutAndConfig(groupName, items, newGridIconPath, gridSize);
                }
            }
            catch (Exception ex) {
                Debug.WriteLine($"Error creating grid icon: {ex.Message}");
            }
        }

        private async Task UpdateShortcutAndConfig(string groupName, IList<PopupItem> items, string newIconPath, int gridSize) {
            try {
                string groupsFolder = Path.Combine(AppPaths.BaseDataPath, "Groups");
                string groupFolder = Path.Combine(groupsFolder, groupName);
                if (!Directory.Exists(groupFolder)) return;

                string shortcutPath = Path.Combine(groupFolder, $"{groupName}.lnk");
                if (File.Exists(shortcutPath)) {
                    IWshShell wshShell = new WshShell();
                    IWshShortcut shortcut = (IWshShortcut)wshShell.CreateShortcut(shortcutPath);
                    shortcut.IconLocation = newIconPath;
                    shortcut.Save();
                }

                await UpdateJsonConfiguration(groupName, items, newIconPath, gridSize);

                bool isPinned = await TaskbarManager.IsShortcutPinnedToTaskbar(groupName);
                if (isPinned) {
                    await TaskbarManager.UpdateTaskbarShortcutIcon(groupName, newIconPath);
                    TaskbarManager.TryRefreshTaskbarWithoutRestartAsync();
                }
            }
            catch (Exception ex) {
                Debug.WriteLine($"Error updating shortcut and config: {ex.Message}");
            }
        }

        private void ApplyCardBrush(ElementTheme theme) {
            if (!_cardLayoutActive) return;

            bool isDark = theme == ElementTheme.Dark ||
                (theme == ElementTheme.Default && Application.Current.RequestedTheme == ApplicationTheme.Dark);

            // CardBackgroundFillColorDefault: Light=#B3FFFFFF, Dark=#0DFFFFFF
            ScrollView.Background = new SolidColorBrush(isDark
                ? Windows.UI.Color.FromArgb(13, 255, 255, 255)
                : Windows.UI.Color.FromArgb(179, 255, 255, 255));

            // CardStrokeColorDefault: Light=#0F000000, Dark=#19000000
            ScrollView.BorderBrush = new SolidColorBrush(isDark
                ? Windows.UI.Color.FromArgb(25, 0, 0, 0)
                : Windows.UI.Color.FromArgb(15, 0, 0, 0));
        }
        private const double EDGE_GAP = 10;
        private bool _heightCapped;   // the items do not all fit on screen
        private void ApplyGroupLayout(string headerPosition, string layout, bool groupHeader = false) {
            if (!groupHeader) layout = "Default";

            _cardLayoutActive = layout == "Card";
            if (_cardLayoutActive) {
                ApplyCardBrush((Content as FrameworkElement)?.RequestedTheme ?? ElementTheme.Default);
                ScrollView.BorderThickness = new Thickness(0, 0, 0, 1);
            }
            else {
                ScrollView.Background = null;
                ScrollView.BorderBrush = null;
                ScrollView.BorderThickness = new Thickness(0);
            }

            var headerParent = Header.Parent as FrameworkElement;
            if (headerPosition == "Top") {
                Grid.SetRow(ScrollView, 2);
                if (headerParent != null) Grid.SetRow(headerParent, 1);
                //Header.Background = new SolidColorBrush(Microsoft.UI.Colors.Red);
                MainGrid.RowDefinitions[1].Height = GridLength.Auto;
                MainGrid.RowDefinitions[2].Height = new GridLength(1, GridUnitType.Star);
                MainGrid.Margin = groupHeader ? new Thickness(0, 0, -1, -5) : new Thickness(0, -10, -1, -10);
                Header.Margin = layout == "Card" ? new Thickness(15, 5, 5, 5) : new Thickness(10, 5, 5, -5);
                HeaderSearchButton.Padding = HeaderEditButton.Padding = layout == "Card" ? new Thickness(10) : new Thickness(7);
                GridPanel.Padding = groupHeader ? new Thickness(0) : new Thickness(0, 10, 0, 15);
                GridPanel.Margin = layout == "Card" ? new Thickness(0, 0, -5, -15) : new Thickness(0, -5, -5, -25);
            }
            else {
                Grid.SetRow(ScrollView, 1);
                //Header.Background = new SolidColorBrush(Microsoft.UI.Colors.Blue);
                if (headerParent != null) Grid.SetRow(headerParent, 2);
                MainGrid.RowDefinitions[1].Height = new GridLength(1, GridUnitType.Star);
                MainGrid.RowDefinitions[2].Height = GridLength.Auto;
                MainGrid.Margin = groupHeader ? new Thickness(0, 0, -1, 0) : new Thickness(0, -10, -1, -10);
                Header.Margin = layout == "Card" ? new Thickness(15, 1, 5, 5) : new Thickness(10, -5, 5, 5);
                HeaderSearchButton.Padding = HeaderEditButton.Padding = layout == "Card" ? new Thickness(10) : new Thickness(7);
                // without a header, space the icons the same as with the position set to Top
                GridPanel.Padding = groupHeader ? new Thickness(0) : new Thickness(0, 10, 0, 15);
                GridPanel.Margin = groupHeader ? new Thickness(0, 0, -5, -15) : new Thickness(0, -5, -5, -25);
            }

            // A full-height popup has no spare space around the centered grid, so the negative margins
            // that trim it would put the items against the edges. The space is added inside the ScrollView:
            // outside it, it shows as a bar next to the card's background.
            ScrollView.VerticalScrollBarVisibility = _heightCapped ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
            if (_heightCapped) {
                if (groupHeader && !_cardLayoutActive)
                    Header.Margin = headerPosition == "Top" ? new Thickness(10, 8, 5, 0) : new Thickness(10, 2, 5, 8);
                if (!groupHeader) {
                    MainGrid.Margin = new Thickness(0, 0, -1, 0);
                    GridPanel.Margin = new Thickness(0, -5, -5, -10);
                }
                else if (headerPosition != "Top") {
                    GridPanel.Margin = new Thickness(0, 0, -5, 0);   // the -15 would clip the bottom gap
                    GridPanel.Padding = new Thickness(0, EDGE_GAP, 0, 0);
                }
                else {
                    MainGrid.Margin = new Thickness(0, 0, -1, 0);
                    GridPanel.Margin = new Thickness(0, 0, -5, 0);
                    GridPanel.Padding = new Thickness(0, 0, 0, EDGE_GAP);
                }
            }
        }


        private async Task UpdateJsonConfiguration(string groupName, IList<PopupItem> items, string newIconPath, int gridSize) {
            try {
                var filteredGroup = _groups.FirstOrDefault(g =>
                    g.Value.GroupName.Equals(groupName, StringComparison.OrdinalIgnoreCase));
                if (filteredGroup.Key == null) return;
                if (!int.TryParse(filteredGroup.Key, out int groupId)) return;

                Dictionary<string, (string tooltip, string args, string icon)> reorderedPaths =
                    items.ToDictionary(
                        item => item.Path,
                        item => (item.ToolTip, item.Args, item.CustomIconPath ?? ""));

                JsonConfigHelper.AddGroupToJson(
       JsonConfigHelper.GetDefaultConfigPath(),
       groupId, filteredGroup.Value.GroupName, filteredGroup.Value.GroupHeader,
       newIconPath, filteredGroup.Value.GroupCol,
       filteredGroup.Value.ShowLabels,
       filteredGroup.Value.LabelSize > 0 ? filteredGroup.Value.LabelSize : DEFAULT_LABEL_SIZE,
       filteredGroup.Value.LabelPosition ?? DEFAULT_LABEL_POSITION,
       filteredGroup.Value.HeaderPosition ?? "Top",
       filteredGroup.Value.Layout ?? "Default",
       filteredGroup.Value.ShowOnTray,
       filteredGroup.Value.SortMode ?? "Manual",
       reorderedPaths,
     iconSize: filteredGroup.Value.IconSize, openDirectly: filteredGroup.Value.OpenDirectly,
     showTooltips: filteredGroup.Value.ShowTooltips, showEditButton: filteredGroup.Value.ShowEditButton,
     searchPosition: filteredGroup.Value.SearchPosition ?? "Header", showSearchButton: filteredGroup.Value.ShowSearchButton);

                string configPath = JsonConfigHelper.GetDefaultConfigPath();
                _json = JsonConfigHelper.ReadJsonFromFile(configPath);
                _groups = JsonSerializer.Deserialize<Dictionary<string, GroupData>>(_json, JsonOptions);
            }
            catch (Exception ex) {
                Debug.WriteLine($"Error updating JSON configuration: {ex.Message}");
            }
        }
        private async void GridView_DragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args) {
            try {
                if (_groups == null || string.IsNullOrEmpty(_groupFilter)) return;

                var filteredGroup = _groups.FirstOrDefault(g =>
                    g.Value.GroupName.Equals(_groupFilter, StringComparison.OrdinalIgnoreCase));
                if (filteredGroup.Key == null) return;

                Dictionary<string, (string tooltip, string args, string icon)> newPathOrder =
                    PopupItems.ToDictionary(
                        item => item.Path,
                        item => (item.ToolTip, item.Args, item.CustomIconPath ?? ""));

                if (!int.TryParse(filteredGroup.Key, out int groupId)) return;

                string currentIcon = filteredGroup.Value.GroupIcon;
                if (currentIcon.Contains("grid")) {
                    await CreateGridIconFromReorder(_groupFilter, PopupItems);
                }
                else {
                    JsonConfigHelper.AddGroupToJson(
      JsonConfigHelper.GetDefaultConfigPath(),
      groupId, filteredGroup.Value.GroupName, filteredGroup.Value.GroupHeader,
      filteredGroup.Value.GroupIcon, filteredGroup.Value.GroupCol,
      filteredGroup.Value.ShowLabels,
      filteredGroup.Value.LabelSize > 0 ? filteredGroup.Value.LabelSize : DEFAULT_LABEL_SIZE,
      filteredGroup.Value.LabelPosition ?? DEFAULT_LABEL_POSITION,
      filteredGroup.Value.HeaderPosition ?? "Top",
      filteredGroup.Value.Layout ?? "Default",
      filteredGroup.Value.ShowOnTray,
      filteredGroup.Value.SortMode ?? "Manual",
      newPathOrder,
     iconSize: filteredGroup.Value.IconSize, openDirectly: filteredGroup.Value.OpenDirectly,
     showTooltips: filteredGroup.Value.ShowTooltips, showEditButton: filteredGroup.Value.ShowEditButton,
     searchPosition: filteredGroup.Value.SearchPosition ?? "Header", showSearchButton: filteredGroup.Value.ShowSearchButton);
                }

                _json = File.ReadAllText(JsonConfigHelper.GetDefaultConfigPath());
            }
            catch (Exception ex) {
                Debug.WriteLine($"Error in GridView_DragItemsCompleted: {ex.Message}");
                ShowErrorDialog(Loc.T("PopupSaveOrderFailed", ex.Message));
            }
        }

        private string GetDisplayNameBackground(string filePath) {
            if (string.IsNullOrEmpty(filePath)) return "Unknown";
            if (Path.GetExtension(filePath).ToLower() == ".exe") {
                try {
                    var versionInfo = System.Diagnostics.FileVersionInfo.GetVersionInfo(filePath);
                    if (!string.IsNullOrEmpty(versionInfo.FileDescription)) return versionInfo.FileDescription;
                }
                catch { }
            }
            return JsonConfigHelper.GetItemName(filePath);
        }

        // UI thread only, so no lock
        private static readonly Dictionary<string, (DateTime Stamp, string Comment)> _commentCache =
            new(StringComparer.OrdinalIgnoreCase);

        private TaskCompletionSource _windowShown = new();
        private Task _slideTask = Task.CompletedTask;   // done when the window slide is nearly finished
        private async Task LoadGridItems(Dictionary<string, PathData> pathsWithProperties) {
            // Fix: WshShell/IWshShortcut is a COM automation object. Reading it from a
            // Task.Run thread-pool thread (MTA, uninitialized apartment) intermittently
            // fails, which silently left IsSubgroup=false and made nested-group icons
            // launch as a regular app instead of opening the sub-popup. Read shortcut
            // comments here on the calling (UI) thread instead, before handing off to
            // Task.Run for the rest of the item-building work.
            bool folderSupport = ExtensionManager.CanHandle("folder");
            var subgroupInfo = new Dictionary<string, (bool isSubgroup, string subgroupName)>();
            var folderInfo = new Dictionary<string, string>();
            foreach (var path in pathsWithProperties.Keys) {
                if (folderSupport && (Directory.Exists(path) || ShellPlaces.IsPlace(path))) { folderInfo[path] = path; continue; }
                if (!path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) continue;
                try {
                    // read again only when the .lnk file changes
                    var stamp = File.GetLastWriteTimeUtc(path);
                    if (!_commentCache.TryGetValue(path, out var cached) || cached.Stamp != stamp) {
                        IWshShell shell = new WshShell();
                        IWshShortcut shortcut = (IWshShortcut)shell.CreateShortcut(path);
                        cached = (stamp, shortcut.Description);
                        _commentCache[path] = cached;
                    }
                    // A shortcut to a folder is just a shortcut: it launches, it does not open the folder popup.
                    string comment = cached.Comment;
                    if (!string.IsNullOrEmpty(comment) &&
                        comment.EndsWith("- AppGroup Shortcut", StringComparison.OrdinalIgnoreCase)) {
                        subgroupInfo[path] = (true, comment.Replace("- AppGroup Shortcut", "").Trim());
                    }
                }
                catch (Exception ex) {
                    Debug.WriteLine($"Failed to read shortcut comment of {path}: {ex.Message}");
                    _commentCache[path] = (File.GetLastWriteTimeUtc(path), null);   // don't retry until the file changes
                }
            }

            Trace("comments-done");   // new
            var items = await Task.Run(() => {
                var result = new List<PopupItem>();
                foreach (var pathEntry in pathsWithProperties) {
                    string path = pathEntry.Key;
                    PathData properties = pathEntry.Value;
                    string tooltip = !string.IsNullOrEmpty(properties.Tooltip)
                        ? properties.Tooltip : GetDisplayNameBackground(path);
                    string customIconPath = !string.IsNullOrEmpty(properties.Icon) ? properties.Icon : null;

                    var popupItem = new PopupItem {
                        Path = path,
                        Name = JsonConfigHelper.GetItemName(path),
                        ToolTip = tooltip,
                        TipText = _showTooltips ? tooltip : null,
                        Icon = null,
                        Args = properties.Args ?? "",
                        IconPath = customIconPath,
                        CustomIconPath = customIconPath
                    };

                    if (subgroupInfo.TryGetValue(path, out var info)) {
                        popupItem.IsSubgroup = info.isSubgroup;
                        popupItem.SubgroupName = info.subgroupName;
                    }
                    if (folderInfo.TryGetValue(path, out var fp)) { popupItem.IsFolder = true; popupItem.FolderPath = fp; }
                    result.Add(popupItem);
                }
                if (_sortMode == "Alphabetical")
                    result = result.OrderBy(i => i.ToolTip, StringComparer.OrdinalIgnoreCase).ToList();

                return result;
            });

            Trace("items-built");   // new
            _windowShown = new TaskCompletionSource();
            var shown = _windowShown.Task;
            var loadToken = _iconLoadCts.Token;
            var placeholder = GetOrCreatePlaceholder();

            foreach (var item in items) {
                if (loadToken.IsCancellationRequested) break;
                item.Icon = _bitmapCache.TryGetValue(IconKey(item), out var c) ? c.Bmp : placeholder;
                PopupItems.Add(item);
            }

            Trace("items-added");   // new
            int total = items.Count;
            if (total == 0) {
                GridPanel.Opacity = 1;
                return;
            }

            _ = RevealGridAsync(shown, loadToken);
            foreach (var item in items)
                _ = Task.Run(() => LoadIconAsync(item, item.Path, loadToken));
        }
        //private async Task LoadGridItems(Dictionary<string, PathData> pathsWithProperties) {
        //    // Fix: WshShell/IWshShortcut is a COM automation object. Reading it from a
        //    // Task.Run thread-pool thread (MTA, uninitialized apartment) intermittently
        //    // fails, which silently left IsSubgroup=false and made nested-group icons
        //    // launch as a regular app instead of opening the sub-popup. Read shortcut
        //    // comments here on the calling (UI) thread instead, before handing off to
        //    // Task.Run for the rest of the item-building work.
        //    bool folderSupport = ExtensionManager.CanHandle("folder");
        //    var subgroupInfo = new Dictionary<string, (bool isSubgroup, string subgroupName)>();
        //    var folderInfo = new Dictionary<string, string>();
        //    foreach (var path in pathsWithProperties.Keys) {
        //        if (folderSupport && (Directory.Exists(path) || ShellPlaces.IsPlace(path))) { folderInfo[path] = path; continue; }
        //        if (!path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) continue;
        //        try {
        //            // read again only when the .lnk file changes
        //            var stamp = File.GetLastWriteTimeUtc(path);
        //            if (!_commentCache.TryGetValue(path, out var cached) || cached.Stamp != stamp) {
        //                IWshShell shell = new WshShell();
        //                IWshShortcut shortcut = (IWshShortcut)shell.CreateShortcut(path);
        //                cached = (stamp, shortcut.Description);
        //                _commentCache[path] = cached;
        //            }
        //            // A shortcut to a folder is just a shortcut: it launches, it does not open the folder popup.
        //            string comment = cached.Comment;
        //            if (!string.IsNullOrEmpty(comment) &&
        //                comment.EndsWith("- AppGroup Shortcut", StringComparison.OrdinalIgnoreCase)) {
        //                subgroupInfo[path] = (true, comment.Replace("- AppGroup Shortcut", "").Trim());
        //            }
        //        }
        //        catch (Exception ex) {
        //            Debug.WriteLine($"Failed to read shortcut comment of {path}: {ex.Message}");
        //            _commentCache[path] = (File.GetLastWriteTimeUtc(path), null);   // don't retry until the file changes
        //        }
        //    }

        //    var items = await Task.Run(() => {
        //        var result = new List<PopupItem>();
        //        foreach (var pathEntry in pathsWithProperties) {
        //            string path = pathEntry.Key;
        //            PathData properties = pathEntry.Value;
        //            string tooltip = !string.IsNullOrEmpty(properties.Tooltip)
        //                ? properties.Tooltip : GetDisplayNameBackground(path);
        //            string customIconPath = !string.IsNullOrEmpty(properties.Icon) ? properties.Icon : null;

        //            var popupItem = new PopupItem {
        //                Path = path,
        //                Name = JsonConfigHelper.GetItemName(path),
        //                ToolTip = tooltip,
        //                TipText = _showTooltips ? tooltip : null,
        //                Icon = null,
        //                Args = properties.Args ?? "",
        //                IconPath = customIconPath,
        //                CustomIconPath = customIconPath
        //            };

        //            if (subgroupInfo.TryGetValue(path, out var info)) {
        //                popupItem.IsSubgroup = info.isSubgroup;
        //                popupItem.SubgroupName = info.subgroupName;
        //            }
        //            if (folderInfo.TryGetValue(path, out var fp)) { popupItem.IsFolder = true; popupItem.FolderPath = fp; }
        //            result.Add(popupItem);
        //        }
        //        if (_sortMode == "Alphabetical")
        //            result = result.OrderBy(i => i.ToolTip, StringComparer.OrdinalIgnoreCase).ToList();

        //        return result;
        //    });

        //    //private async Task LoadGridItems(Dictionary<string, PathData> pathsWithProperties) {
        //    //    var items = await Task.Run(() => {
        //    //        var result = new List<PopupItem>();
        //    //        foreach (var pathEntry in pathsWithProperties) {
        //    //            string path = pathEntry.Key;
        //    //            PathData properties = pathEntry.Value;
        //    //            string tooltip = !string.IsNullOrEmpty(properties.Tooltip)
        //    //                ? properties.Tooltip : GetDisplayNameBackground(path);
        //    //            string customIconPath = !string.IsNullOrEmpty(properties.Icon) ? properties.Icon : null;

        //    //            var popupItem = new PopupItem {
        //    //                Path = path,
        //    //                Name = Path.GetFileNameWithoutExtension(path),
        //    //                ToolTip = tooltip,
        //    //                Icon = null,
        //    //                Args = properties.Args ?? "",
        //    //                IconPath = customIconPath,
        //    //                CustomIconPath = customIconPath
        //    //            };

        //    //            if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) {
        //    //                try {
        //    //                    IWshShell shell = new WshShell();
        //    //                    IWshShortcut shortcut = (IWshShortcut)shell.CreateShortcut(path);
        //    //                    string comment = shortcut.Description;
        //    //                    if (!string.IsNullOrEmpty(comment) &&
        //    //                        comment.EndsWith("- AppGroup Shortcut", StringComparison.OrdinalIgnoreCase)) {
        //    //                        popupItem.IsSubgroup = true;
        //    //                        popupItem.SubgroupName = comment.Replace("- AppGroup Shortcut", "").Trim();
        //    //                    }
        //    //                }
        //    //                catch (Exception ex) {
        //    //                    Debug.WriteLine($"Failed to read shortcut comment: {ex.Message}");
        //    //                }
        //    //            }



        //    //            result.Add(popupItem);
        //    //        }
        //    //        if (_sortMode == "Alphabetical")
        //    //            result = result.OrderBy(i => i.ToolTip, StringComparer.OrdinalIgnoreCase).ToList();

        //    //        return result;
        //    //    });

        //    _windowShown = new TaskCompletionSource();
        //    var shown = _windowShown.Task;
        //    var loadToken = _iconLoadCts.Token;
        //    var placeholder = GetOrCreatePlaceholder();

        //    foreach (var item in items) {
        //        if (loadToken.IsCancellationRequested) break;
        //        item.Icon = _bitmapCache.TryGetValue(IconKey(item), out var c) ? c.Bmp : placeholder;
        //        PopupItems.Add(item);
        //    }

        //    int total = items.Count;
        //    if (total == 0) {
        //        GridPanel.Opacity = 1;
        //        return;
        //    }


        //    _ = RevealGridAsync(shown, loadToken);
        //    foreach (var item in items)
        //        _ = LoadIconAsync(item, item.Path, loadToken);
        //}

        private async Task RevealGridAsync(Task shown, CancellationToken token) {
            await shown;
            var settings = await SettingsHelper.LoadSettingsAsync();
            if (settings.EnableContentSlideAnimation) await _slideTask;
            if (token.IsCancellationRequested) return;
            if (settings.EnableContentSlideAnimation) TriggerContentAnimation();
            else GridPanel.Opacity = 1;
        }

        private static readonly ConcurrentDictionary<(string, string, int), (string IconPath, DateTime Stamp, BitmapImage Bmp)> _bitmapCache = new();
        private (string, string, int) IconKey(PopupItem item) => (item.Path, item.CustomIconPath ?? "", ICON_SIZE);

        private async Task LoadIconAsync(PopupItem item, string path, CancellationToken token) {
            await _iconLoadSemaphore.WaitAsync(token).ConfigureAwait(false);
            try {
                if (token.IsCancellationRequested) return;

                // Resolve icon file path (background thread work)
                string iconPath;
                string customIcon = string.IsNullOrWhiteSpace(item.CustomIconPath) ? null : item.CustomIconPath;
                if (customIcon != null && File.Exists(customIcon)) {
                    iconPath = customIcon;
                }
                else if (item.IsFolder) {
                    iconPath = await IconCache.GetFolderIconPathAsync(item.FolderPath).ConfigureAwait(false);
                }
                else {
                    iconPath = Path.GetExtension(path).Equals(".url", StringComparison.OrdinalIgnoreCase)
                        ? await IconHelper.GetUrlFileIconAsync(path).ConfigureAwait(false)
                        : await IconCache.GetIconPathAsync(path).ConfigureAwait(false);
                }

                if (token.IsCancellationRequested) return;
                if (string.IsNullOrEmpty(iconPath) || !File.Exists(iconPath)) return;

                var key = IconKey(item);
                var stamp = File.GetLastWriteTimeUtc(iconPath);
                if (_bitmapCache.TryGetValue(key, out var cached) && cached.IconPath == iconPath && cached.Stamp == stamp) {
                    DispatcherQueue.TryEnqueue(() => { if (!token.IsCancellationRequested) item.Icon = cached.Bmp; });
                    return;
                }

                // Decode image bytes on background thread
                byte[] imageBytes = await Task.Run(() => File.ReadAllBytes(iconPath), token).ConfigureAwait(false);
                if (token.IsCancellationRequested) return;

                // BitmapImage must be created on UI thread, but we minimise work there
                DispatcherQueue.TryEnqueue(async () => {
                    if (token.IsCancellationRequested) return;
                    try {
                        using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
                        using var writer = new Windows.Storage.Streams.DataWriter(stream);
                        writer.WriteBytes(imageBytes);
                        await writer.StoreAsync();
                        await writer.FlushAsync();
                        stream.Seek(0);

                        var bmp = new BitmapImage();
                        bmp.DecodePixelWidth = ICON_SIZE * 2;
                        bmp.DecodePixelHeight = ICON_SIZE * 2;
                        await bmp.SetSourceAsync(stream);

                        if (!token.IsCancellationRequested) {
                            item.Icon = bmp;
                            _bitmapCache[key] = (iconPath, stamp, bmp);
                        }
                    }
                    catch (Exception ex) {
                        Debug.WriteLine($"BitmapImage decode error for {path}: {ex.Message}");
                    }
                });
            }
            catch (OperationCanceledException) { /* expected on close */ }
            catch (Exception ex) {
                Debug.WriteLine($"Error loading icon for {path}: {ex.Message}");
            }
            finally {
                _iconLoadSemaphore.Release();
            }
        }


        private System.Threading.Timer _focusTimer = null;
        private DateTime _lastSubPopupOpenTime = DateTime.MinValue;

        //private void OpenSubPopup(string groupName) {
        //    var clickPos = _lastClickPos;
        //    if (_openSubPopups.TryGetValue(groupName, out var existing)) {
        //        NativeMethods.PositionWindowOffScreen(existing.GetWindowHandle());
        //        existing.Hide();
        //        existing._openSubPopups.Clear();
        //        existing._isLoaded = false;
        //        existing._parentPopup = null;
        //        _openSubPopups.Remove(groupName);
        //    }

        //    var subPopup = new PopupWindow(groupName);

        //    subPopup._parentPopup = this;
        //    subPopup._receivedCursorPos = clickPos;
        //    _openSubPopups[groupName] = subPopup;

        //    int disableTransitions = 1;
        //    NativeMethods.DwmSetWindowAttribute(subPopup.GetWindowHandle(),
        //        NativeMethods.DWMWA_TRANSITIONS_FORCEDISABLED,
        //        ref disableTransitions, sizeof(int));

        //    UpdateLastOpenTime();

        //    var root = this;
        //    while (root._parentPopup != null) root = root._parentPopup;
        //    root._focusTimer?.Dispose();
        //    root._focusTimer = null;
        //    root.StartFocusTimer();

        //    subPopup.Activate();
        //}
        private async void OpenSubPopup(string groupName) {
            var clickPos = _lastClickPos;

            if (_openSubPopups.TryGetValue(groupName, out var existing)) {
                existing.DisposeSubPopup();
                _openSubPopups.Remove(groupName);
            }

            var subPopup = new PopupWindow(groupName);
            subPopup._parentPopup = this;
            subPopup._receivedCursorPos = clickPos;
            _openSubPopups[groupName] = subPopup;

            NativeMethods.PositionWindowOffScreen(subPopup.GetWindowHandle());



            var settings = await SettingsHelper.LoadSettingsAsync();
            if (subPopup._disposed) return;   // closed while the settings were loading
            if (!settings.EnableWindowSlideAnimation || !_wasLaunchedFromTaskbar) {
                int disableTransitions = 1;
                NativeMethods.DwmSetWindowAttribute(subPopup.GetWindowHandle(),
                    NativeMethods.DWMWA_TRANSITIONS_FORCEDISABLED,
                    ref disableTransitions, sizeof(int));
            }




            UpdateLastOpenTime();

            var root = this;
            while (root._parentPopup != null) root = root._parentPopup;
            root._focusTimer?.Dispose();
            root._focusTimer = null;
            root.StartFocusTimer();

            // Pre-load config, then activate
            subPopup.DispatcherQueue.TryEnqueue(async () => {
                try {
                    if (subPopup._disposed) return;
                    await subPopup.LoadConfigurationForSubPopup();
                    if (!subPopup._disposed) subPopup.Activate();
                }
                catch (Exception ex) { Debug.WriteLine($"Sub-popup open failed: {ex.Message}"); }
            });
        }
        internal async Task LoadConfigurationForSubPopup() {
            _isLoaded = true;
            _hasBeenLoaded = true;
            await LoadConfiguration();
        }
        private void UpdateLastOpenTime() {
            _lastSubPopupOpenTime = DateTime.Now;
            _parentPopup?.UpdateLastOpenTime();
        }

        private bool IsLaunchedFromTaskbar(NativeMethods.POINT? cursorOverride = null) {
            NativeMethods.POINT cursor;
            if (cursorOverride.HasValue)
                cursor = cursorOverride.Value;
            else if (!NativeMethods.GetCursorPos(out cursor))
                return false;

            IntPtr monitor = NativeMethods.MonitorFromPoint(cursor, NativeMethods.MONITOR_DEFAULTTONEAREST);
            var mi = new NativeMethods.MONITORINFO { cbSize = (uint)Marshal.SizeOf<NativeMethods.MONITORINFO>() };
            NativeMethods.GetMonitorInfo(monitor, ref mi);

            bool workEqualsMonitor =
                mi.rcWork.top == mi.rcMonitor.top && mi.rcWork.bottom == mi.rcMonitor.bottom &&
                mi.rcWork.left == mi.rcMonitor.left && mi.rcWork.right == mi.rcMonitor.right;

            if (workEqualsMonitor) return NativeMethods.IsTaskbarAutoHide();

            int taskbarThickness = 60;

            if (mi.rcWork.bottom < mi.rcMonitor.bottom) {
                int taskbarTop = mi.rcWork.bottom;
                int taskbarBottom = mi.rcMonitor.bottom;
                return cursor.Y >= taskbarTop && cursor.Y <= taskbarBottom;
            }

            if (mi.rcWork.top > mi.rcMonitor.top) return cursor.Y < mi.rcWork.top + taskbarThickness;
            if (mi.rcWork.left > mi.rcMonitor.left) return cursor.X < mi.rcWork.left + taskbarThickness;
            if (mi.rcWork.right < mi.rcMonitor.right) return cursor.X > mi.rcWork.right - taskbarThickness;
            return false;
        }

        private void StartFocusTimer() {
            if (_parentPopup != null) { _parentPopup.StartFocusTimer(); return; }

            var old = Interlocked.Exchange(ref _focusTimer, null);
            old?.Dispose();

            var windowCts = _windowCts; // capture so callback doesn't touch disposed object
            System.Threading.Timer newTimer = null;
            newTimer = new System.Threading.Timer(_ => {
                if (windowCts.IsCancellationRequested) { newTimer?.Dispose(); return; }
                if (_folderOpening) return;
                if (ExtensionManager.IsFlyoutOpen) return;
                if ((DateTime.Now - _lastSubPopupOpenTime).TotalMilliseconds < 400) return;

                IntPtr foreground = NativeMethods.GetForegroundWindow();
                bool isInChain = IsAnywhereInChain(foreground);
                if (!isInChain) {
                    DispatcherQueue.TryEnqueue(() => {
                        if (windowCts.IsCancellationRequested) return;
                        StopFocusTimer();
                        ExtensionManager.CloseAll();
                        CloseAllChildrenRecursive(_openSubPopups);
                        _openSubPopups.Clear();
                        _isLoaded = false;
                        _isPopupCurrentlyOpen = false;
                        _lastHiddenAt = DateTime.Now;
                        // Published like CloseAllPopups does, so OpenGroupAtCoreAsync waits for this close
                        // instead of opening while the slide-down is still running.
                        _closeTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                        var settings = SettingsHelper.GetCurrentSettings();

                        if (_wasLaunchedFromTaskbar && settings.EnableWindowSlideAnimation) {
                            AnimateWindowSlideDown(this.GetWindowHandle(), () => {
                                DispatcherQueue.TryEnqueue(() => {
                                    HideAndResetSize();
                                    NativeMethods.PositionWindowOffScreen(this.GetWindowHandle());
                                    _closeTcs?.TrySetResult(true);
                                });
                            });
                        }
                        else {
                            StopEntranceStoryboard();
                            HideAndResetSize();
                            var offscreen = GetOffscreenSize();
                            _windowHelper.SetSize(offscreen.Width, offscreen.Height);
                            NativeMethods.PositionWindowOffScreen(this.GetWindowHandle());
                            _closeTcs?.TrySetResult(true);
                        }
                    });
                }
                else if (ExtensionManager.HasWindow) {
                    DispatcherQueue.TryEnqueue(ExtensionManager.Tick);

                }
            }, null, 50, 50);

            Interlocked.Exchange(ref _focusTimer, newTimer);
        }
        private bool IsAnywhereInChain(IntPtr hwnd) {
            if (this.GetWindowHandle() == hwnd) return true;
            if (ExtensionManager.ContainsWindow(hwnd)) return true;
            foreach (var sub in _openSubPopups.Values)
                if (sub.IsAnywhereInChain(hwnd)) return true;
            return false;
        }

        private readonly Action _unfollowDirection;
        private bool _disposed;

        // Sub-popups only: the root popup is reused, a sub-popup is created per open and must be closed.
        private void DisposeSubPopup() {
            if (_disposed) return;
            _disposed = true;

            foreach (var child in _openSubPopups.Values.ToList()) child.DisposeSubPopup();
            _openSubPopups.Clear();

            _windowCts.Cancel();
            _badgeTimer?.Stop();
            StopEntranceStoryboard();
            CleanupUISettings();
            Activated -= Window_Activated;

            NativeMethods.PositionWindowOffScreen(this.GetWindowHandle());
            this.Hide();
            ClearContent();
            _parentPopup = null;

            // Deferred: this can run inside one of this window's own event handlers
            DispatcherQueue.TryEnqueue(() => {
                try {
                    _unfollowDirection();
                    if (_subclassProc != null)
                        NativeMethods.RemoveWindowSubclass(_hwnd, _subclassProc, (IntPtr)SUBCLASS_ID);
                    _windowHelper.Detach();
                    Close();
                }
                catch (Exception ex) { Debug.WriteLine($"Sub-popup close failed: {ex.Message}"); }
            });
        }

        private void CloseAllChildrenRecursive(Dictionary<string, PopupWindow> subs) {
            SetExtItem(null);
            ExtensionManager.CloseAll();
            foreach (var sub in subs.Values.ToList()) {
                CloseAllChildrenRecursive(sub._openSubPopups);
                sub.DisposeSubPopup();
            }
        }

        private void StopFocusTimer() {
            if (_parentPopup != null) { _parentPopup.StopFocusTimer(); return; }
            var t = Interlocked.Exchange(ref _focusTimer, null);
            t?.Dispose();
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool ClientToScreen(IntPtr hWnd, ref NativeMethods.POINT p);

        // Screen rectangle (physical pixels) of an item's cell in this popup; empty when it can't be found.
        private RectInt32 GetItemScreenRect(PopupItem item) {
            try {
                if (item == null || _gridView == null) return default;
                if (_gridView.ContainerFromItem(item) is not FrameworkElement fe || fe.XamlRoot == null) return default;
                var tl = fe.TransformToVisual(null).TransformPoint(new Windows.Foundation.Point(0, 0));
                double s = fe.XamlRoot.RasterizationScale;
                var origin = new NativeMethods.POINT();                       // client area origin on screen
                if (!ClientToScreen(this.GetWindowHandle(), ref origin)) return default;
                return new RectInt32(origin.X + (int)Math.Round(tl.X * s), origin.Y + (int)Math.Round(tl.Y * s),
                                     (int)Math.Round(fe.ActualWidth * s), (int)Math.Round(fe.ActualHeight * s));
            }
            catch { return default; }
        }
        private async void OpenNestedGroup(PopupItem item) {
            var click = _lastClickPos;
            if (!ExtensionManager.CanHandle("group")) {
                CloseAllPopups();
                TryLaunchApp(item.Path, item.Args);
                return;
            }
            var theme = (Content as FrameworkElement)?.RequestedTheme ?? ElementTheme.Default;

            SetExtItem(item);                                   // NEW: keep this item highlighted
            UpdateLastOpenTime();
            StopFocusTimer();
            StartFocusTimer();

            string json = await BuildNestedPayloadAsync(item.SubgroupName);
            bool shown = await ExtensionManager.ShowAsync(new ShowRequest {
                Kind = "group",
                Json = json,
                Target = item.SubgroupName,
                X = click.X,
                Y = click.Y,
                Anchor = GetItemScreenRect(item)          // NEW: the clicked icon, so the popup opens above it
            }, theme);

            if (!shown) {
                SetExtItem(null);                               // NEW
                CloseAllPopups();
                TryLaunchApp(item.Path, item.Args);
                return;
            }

            if (!_isPopupCurrentlyOpen) { ExtensionManager.CloseAll(); SetExtItem(null); }   // CHANGED
            else UpdateLastOpenTime();
        }
        private void OnNestedAction(string action, string path, string args) {
            switch (action) {
                case "launch": CloseAllPopups(); TryLaunchApp(path, args); break;   // left click
                case "open": TryLaunchApp(path, args); break;                       // menu
                case "admin": TryRunAsAdmin(path, args); break;
                case "location": OpenFileLocation(path); break;
                case "folder": OpenFolderPopup(path); break;
                case "edit": {
                        try {
                            int id = JsonConfigHelper.FindKeyByGroupName(path);   // reads groups.json, works with the popup closed
                            new EditGroupHelper("Edit Group", id).Activate();
                        }
                        catch (Exception ex) { Debug.WriteLine($"edit '{path}': {ex.Message}"); }
                        break;
                    }
                case "launchall": _ = JsonConfigHelper.LaunchAll(path); break;
                case "reorder": _ = SaveNestedOrderAsync(path, args.Split('\n', StringSplitOptions.RemoveEmptyEntries)); break;
            }
        }

        private string GetNestedAccent() {
            var s = SettingsHelper.GetCurrentSettings();
            if ((s?.PopupTheme ?? "WindowsMode") == "WindowsMode" && s != null && s.PopupAccentBackground &&
                IsAccentColorOnStartTaskbarEnabled() &&
                Application.Current.Resources.TryGetValue("SystemAccentColorDark2", out object o) && o is Windows.UI.Color c)
                return $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";
            return null;
        }

        private static async Task<string> ResolveNestedIconAsync(string kind, string target, string path, string custom) {
            await _iconLoadSemaphore.WaitAsync();
            try {
                if (!string.IsNullOrWhiteSpace(custom) && File.Exists(custom)) return custom;
                if (kind == "folder") return await IconCache.GetFolderIconPathAsync(target);
                return Path.GetExtension(path).Equals(".url", StringComparison.OrdinalIgnoreCase)
                    ? await IconHelper.GetUrlFileIconAsync(path)
                    : await IconCache.GetIconPathAsync(path);
            }
            catch { return null; }
            finally { _iconLoadSemaphore.Release(); }
        }

        // One JSON with the opened group plus every group reachable from it (visited-set = cycle safe).
        private async Task<string> BuildNestedPayloadAsync(string rootName) {
            string configPath = JsonConfigHelper.GetDefaultConfigPath();
            _groups = await Task.Run(() => JsonSerializer.Deserialize<Dictionary<string, GroupData>>(
                JsonConfigHelper.ReadJsonFromFile(configPath), JsonOptions));
            var settings = await SettingsHelper.LoadSettingsAsync();
            bool folderSupport = ExtensionManager.CanHandle("folder");

            var built = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            var queue = new Queue<string>();
            queue.Enqueue(rootName);

            while (queue.Count > 0) {
                string name = queue.Dequeue();
                if (built.ContainsKey(name)) continue;
                var group = _groups?.Values.FirstOrDefault(g => g.GroupName.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (group == null) continue;

                var rows = new List<(string FilePath, PathData Data, string Kind, string Target, string Tooltip)>();
                foreach (var kv in group.Path ?? new Dictionary<string, PathData>()) {
                    string kind = "app", target = kv.Key;
                    if (folderSupport && (Directory.Exists(kv.Key) || ShellPlaces.IsPlace(kv.Key))) kind = "folder";
                    else if (kv.Key.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) {
                        try {   // COM: stay on the UI thread, as in LoadGridItems
                            var sc = (IWshShortcut)new WshShell().CreateShortcut(kv.Key);
                            string comment = sc.Description;
                            if (!string.IsNullOrEmpty(comment) &&
                                comment.EndsWith("- AppGroup Shortcut", StringComparison.OrdinalIgnoreCase)) {
                                kind = "group"; target = comment.Replace("- AppGroup Shortcut", "").Trim();
                                queue.Enqueue(target);
                            }
                        }
                        catch (Exception ex) { Debug.WriteLine($"Nested shortcut read: {ex.Message}"); }
                    }
                    string tip = !string.IsNullOrEmpty(kv.Value.Tooltip) ? kv.Value.Tooltip : GetDisplayNameBackground(kv.Key);
                    rows.Add((kv.Key, kv.Value, kind, target, tip));
                }
                if (group.SortMode == "Alphabetical")
                    rows = rows.OrderBy(r => r.Tooltip, StringComparer.OrdinalIgnoreCase).ToList();

                var items = await Task.WhenAll(rows.Select(async r => new {
                    path = r.FilePath,
                    tooltip = r.Tooltip,
                    args = r.Data.Args ?? "",
                    kind = r.Kind,
                    target = r.Target,
                    iconPath = await ResolveNestedIconAsync(r.Kind, r.Target, r.FilePath, r.Data.Icon)
                }));

                built[group.GroupName] = new {
                    name = group.GroupName,
                    showHeader = group.GroupHeader,
                    columns = JsonConfigHelper.ResolveColumns(group.GroupCol, group.Path.Count),
                    showLabels = group.ShowLabels,
                    labelSize = group.LabelSize > 0 ? group.LabelSize : DEFAULT_LABEL_SIZE,
                    labelPosition = group.LabelPosition ?? DEFAULT_LABEL_POSITION,
                    headerPosition = group.HeaderPosition ?? "Top",
                    layout = group.Layout ?? "Default",
                    iconSize = group.IconSize ?? "Normal",
                    canReorder = group.SortMode != "Alphabetical",
                    showTooltips = group.ShowTooltips,
                    showEditButton = group.ShowEditButton,
                    showSearchButton = group.ShowSearchButton,
                    searchPosition = group.SearchPosition,
                    items
                };
            }

            var root = _groups?.Values.FirstOrDefault(g => g.GroupName.Equals(_groupFilter, StringComparison.OrdinalIgnoreCase));

            return JsonSerializer.Serialize(new {
                groups = built,
                root = _groupFilter,                 // the main group this chain was opened from
                contentSlide = settings.EnableContentSlideAnimation,
                launchAll = settings.EnableLaunchAll,
                accent = GetNestedAccent(),
                main = new {
                    iconSize = _iconSizeName,
                    showLabels = _showLabels,
                    labelSize = _labelSize,
                    labelPosition = _labelPosition,
                    columns = root == null ? 0 : JsonConfigHelper.ResolveColumns(root.GroupCol, root.Path?.Count ?? 0),   // 0 = unknown
                    showHeader = root?.GroupHeader ?? false,
                    headerPosition = root?.HeaderPosition,
                    layout = root?.Layout,
                    sortMode = root?.SortMode
                }
            });
        }
        private static Style _gridItemStyle;
        private static Style GetGridItemStyle() {
            if (_gridItemStyle != null) return _gridItemStyle;
            var style = new Style(typeof(GridViewItem));
            if (Application.Current.Resources.TryGetValue("DefaultGridViewItemStyle", out object o) && o is Style basedOn)
                style.BasedOn = basedOn;
            style.Setters.Add(new Setter(FrameworkElement.MinWidthProperty, 0.0));
            style.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 0.0));
            return _gridItemStyle = style;
        }

        private async Task SaveNestedOrderAsync(string groupName, string[] orderedPaths) {
            try {
                var match = _groups?.FirstOrDefault(g => g.Value.GroupName.Equals(groupName, StringComparison.OrdinalIgnoreCase));
                if (match?.Key == null || !int.TryParse(match.Value.Key, out int groupId)) return;
                var g = match.Value.Value;

                var items = orderedPaths.Where(p => g.Path.ContainsKey(p)).Select(p => {
                    var d = g.Path[p];
                    return new PopupItem {
                        Path = p,
                        Name = JsonConfigHelper.GetItemName(p),
                        ToolTip = !string.IsNullOrEmpty(d.Tooltip) ? d.Tooltip : GetDisplayNameBackground(p),
                        Args = d.Args ?? "",
                        CustomIconPath = string.IsNullOrEmpty(d.Icon) ? null : d.Icon
                    };
                }).ToList();

                if (g.GroupIcon.Contains("grid")) {
                    await CreateGridIconFromReorder(groupName, items);
                }
                else {
                    var order = items.ToDictionary(i => i.Path, i => (i.ToolTip, i.Args, i.CustomIconPath ?? ""));
                    JsonConfigHelper.AddGroupToJson(
      JsonConfigHelper.GetDefaultConfigPath(), groupId, g.GroupName, g.GroupHeader, g.GroupIcon, g.GroupCol,
      g.ShowLabels, g.LabelSize > 0 ? g.LabelSize : DEFAULT_LABEL_SIZE,
      g.LabelPosition ?? DEFAULT_LABEL_POSITION, g.HeaderPosition ?? "Top", g.Layout ?? "Default",
    g.ShowOnTray, g.SortMode ?? "Manual", order, iconSize: g.IconSize, openDirectly: g.OpenDirectly,
    showTooltips: g.ShowTooltips, showEditButton: g.ShowEditButton,
    searchPosition: g.SearchPosition ?? "Header", showSearchButton: g.ShowSearchButton);
                }
            }
            catch (Exception ex) {
                Debug.WriteLine($"SaveNestedOrderAsync: {ex.Message}");
                ShowErrorDialog(Loc.T("PopupSaveOrderFailed", ex.Message));
            }
        }
        // ── search ──
        private void Search_Click(object sender, RoutedEventArgs e) => ShowSearch();

        // Set while the search is open or closing: what the popup is resized from and to
        private (RectInt32 Window, RectInt32 Expanded, Thickness Margin, Thickness RowMargin,
            bool AddedRow, bool HeaderOff, bool AnchorBottom, int Columns, double RowHeight, double Overflow)? _beforeSearch;

        private const double SEARCH_ANIM_MS = 200;
        private const double SEARCH_SLIDE_PX = 16;
        private const double SEARCH_SIDE_GAP = 5;   // space left and right of the open search box
        private Thickness _headerMargin;            // header margin before the search opened
        private readonly TranslateTransform _searchSlide = new();
        private readonly Stopwatch _searchClock = new();
        private bool _searchOpen;            // where the search is heading
        private bool _searchAnimating;
        private double _searchProgress;      // 0 = closed, 1 = open
        private double _searchFrom;
        private double _fit;                 // physical pixels removed because fewer items match
        private double _fitFrom;
        private double _fitTarget;
        private bool _editButtonShown;       // the group's setting for the header edit button
        private string _searchSide = "Top";      // where the box opens: "Top" or "Bottom"
        private bool _searchInHeader;
        private Thickness _scrollMargin;         // item area margin before the search opened
        private const double SEARCH_BOX_HEIGHT = 28;
        private bool SearchInHeader => _searchInHeader;

        private void PrepareSearchResize() {
            if (_beforeSearch != null) return;   // reopened while closing
            _headerMargin = Header.Margin;
            var window = this.AppWindow;
            var old = new RectInt32(window.Position.X, window.Position.Y, window.Size.Width, window.Size.Height);
            double scale = MainGrid.XamlRoot.RasterizationScale;
            var area = DisplayArea.GetFromWindowId(window.Id, DisplayAreaFallback.Nearest).WorkArea;
            // keep the edge nearest the screen edge fixed, so a popup above the taskbar stays on it
            bool anchorBottom = old.Y + old.Height / 2 > area.Y + area.Height / 2;

            var panel = _gridView?.ItemsPanelRoot as ItemsWrapGrid;
            // count what fits on screen: a headered one-column popup is wide enough for two
            int columns = panel == null ? 1 : Math.Max(1, (int)(old.Width / scale / panel.ItemWidth));
            double rowHeight = panel == null ? 0 : panel.ItemHeight * scale;
            double overflow = (ScrollView.ScrollableHeight + (InnerScrollViewer(_gridView)?.ScrollableHeight ?? 0)) * scale;   // capped at screen height

            var expanded = old;
            bool addRow = !SearchInHeader;   // inside the header, the box simply takes the title's place
            bool headerOff = Header.Visibility != Visibility.Visible;
            var rowMargin = new Thickness();
            if (addRow) {
                double extra;
                if (headerOff) {
                    rowMargin = new Thickness(0, 5, 0, 5);
                    // the header-off margins also collapse while the box opens
                    extra = 45;
                }
                else {
                    // One height for both sides, the one a bottom header has: a top Card header has 4 more
                    // margin, which made a bottom search row look heavier than a top one.
                    double headerTotal = Header.ActualHeight + _headerMargin.Top + _headerMargin.Bottom;
                    double rowTotal = Math.Max(SEARCH_BOX_HEIGHT + 10, Header.ActualHeight + (_cardLayoutActive ? 6 : 0));
                    double half = (rowTotal - SEARCH_BOX_HEIGHT) / 2;
                    rowMargin = new Thickness(0, half, 0, half);
                    // MainGrid's negative bottom margin would cut off the space under a bottom box
                    double cut = _searchSide == "Bottom" ? Math.Max(0, -MainGrid.Margin.Bottom) : 0;
                    extra = rowTotal - headerTotal + cut;
                    _headerHeight = Header.ActualHeight;
                    _scrollMargin = ScrollView.Margin;
                }
                // a one-column popup is too narrow to type in
                int width = headerOff ? Math.Max(old.Width, (int)(160 * scale)) : old.Width;
                int height = old.Height + (int)(extra * scale);
                // a wider window wraps the items into fewer rows, so fit the height to those rows
                if (panel != null && width > old.Width) {
                    int wider = Math.Max(columns, (int)(width / scale / panel.ItemWidth));
                    double saved = (Rows(PopupItems.Count, columns) - Rows(PopupItems.Count, wider)) * rowHeight;
                    height -= (int)Math.Max(0, saved - overflow);
                    overflow = Math.Max(0, overflow - saved);
                    columns = wider;
                }
                // same limit as InitializeWindow: a full popup does not grow, the items make room and scroll
                int maxHeight = Math.Max(old.Height, area.Height - 30);
                if (height > maxHeight) {
                    overflow += height - maxHeight;
                    height = maxHeight;
                }
                int y = anchorBottom ? old.Y + old.Height - height : old.Y;
                int x = Math.Max(area.X, Math.Min(old.X - (width - old.Width) / 2, area.X + area.Width - width));
                expanded = new RectInt32(x, y, width, height);

                Grid.SetRow(SearchHost, _searchSide == "Top" ? 0 : 3);
                SearchHost.Height = 0;
                SearchHost.Visibility = Visibility.Visible;
            }

            _beforeSearch = (old, expanded, MainGrid.Margin, rowMargin, addRow, headerOff, anchorBottom, columns, rowHeight, overflow);
        }

        private double _headerHeight;

        // One box, moved between the header and its own row
        private void PlaceSearchBox() {
            Panel target = SearchInHeader ? Header : SearchHost;
            if (SearchBox.Parent == target) return;
            (SearchBox.Parent as Panel)?.Children.Remove(SearchBox);
            if (SearchInHeader) Header.Children.Insert(1, SearchBox);   // under the buttons
            else SearchHost.Children.Add(SearchBox);
        }

        private static int Rows(int items, int columns) => (items + columns - 1) / columns;

        // Height to remove so the popup fits the current matches (one row stays when nothing matches)
        private double SearchFit() {
            if (!_searchOpen || _beforeSearch is not { } b || SearchBox.Text.Trim().Length == 0) return 0;
            int matches = Math.Max(1, SearchMatches().Count);
            double saved = (Rows(PopupItems.Count, b.Columns) - Rows(matches, b.Columns)) * b.RowHeight;
            return Math.Max(0, saved - b.Overflow);
        }

        private void RemoveSearchFocus() {
            if (SearchBox.FocusState == FocusState.Unfocused)
                return;

            MainGrid.IsTabStop = true;
            MainGrid.Focus(FocusState.Programmatic);
        }

        // The box, title, header and window size all follow p.
        private void ApplySearchProgress(double p) {
            _searchProgress = p;
            SearchBox.Opacity = p;
            _searchSlide.X = (1 - p) * SEARCH_SLIDE_PX;
            if (SearchInHeader) {
                HeaderText.Opacity = 1 - p;
                HeaderEditButton.Opacity = _editButtonShown ? 1 - p : 0;   // keeps its space, so the header height holds
            }

            if (_beforeSearch is not { } b) return;
            // +1: MainGrid's right margin puts its edge 1px outside the window
            if (SearchInHeader) {
                var m = _headerMargin;
                Header.Margin = new Thickness(m.Left + (SEARCH_SIDE_GAP - m.Left) * p, m.Top,
                    m.Right + (SEARCH_SIDE_GAP + 1 - m.Right) * p, m.Bottom);
            }

            if (b.AddedRow) {
                SearchHost.Height = SEARCH_BOX_HEIGHT * p;
                SearchHost.Margin = new Thickness(SEARCH_SIDE_GAP, b.RowMargin.Top * p,
                    SEARCH_SIDE_GAP + 1, b.RowMargin.Bottom * p);
                if (!b.HeaderOff) {   // the header makes way for the search box
                    var m = _headerMargin;
                    Header.Height = _headerHeight * (1 - p);
                    Header.Opacity = 1 - p;
                    Header.IsHitTestVisible = false;
                    Header.Margin = new Thickness(m.Left, m.Top * (1 - p), m.Right, m.Bottom * (1 - p));
                    var s = _scrollMargin;
                    // no extra margin on either side: one would add to the space around the search row
                    ScrollView.Margin = new Thickness(s.Left, s.Top * (1 - p), s.Right, s.Bottom * (1 - p));
                    if (_searchSide == "Bottom")
                        MainGrid.Margin = new Thickness(b.Margin.Left, b.Margin.Top, b.Margin.Right,
                            b.Margin.Bottom * (1 - p));
                }
                if (b.HeaderOff)   // towards (0,0,-1,0): the header-off margins would clip the row
                    MainGrid.Margin = new Thickness(b.Margin.Left, b.Margin.Top * (1 - p),
                        b.Margin.Right + (-1 - b.Margin.Right) * p, b.Margin.Bottom * (1 - p));
            }

            int Lerp(int from, int to) => (int)Math.Round(from + (to - from) * p);
            var rect = new RectInt32(Lerp(b.Window.X, b.Expanded.X), Lerp(b.Window.Y, b.Expanded.Y),
                Lerp(b.Window.Width, b.Expanded.Width), Lerp(b.Window.Height, b.Expanded.Height));
            if (b.AnchorBottom)   // derive Y from the bottom edge, so rounding cannot make it jitter
                rect.Y = Lerp(b.Window.Y + b.Window.Height, b.Expanded.Y + b.Expanded.Height) - rect.Height;
            int fit = (int)Math.Round(_fit);
            rect.Height -= fit;
            if (b.AnchorBottom) rect.Y += fit;
            var window = this.AppWindow;
            bool changed = window.Position.X != rect.X || window.Position.Y != rect.Y
                || window.Size.Width != rect.Width || window.Size.Height != rect.Height;
            if (changed && window.IsVisible && !_isClosing &&
     (_parentPopup != null || _isPopupCurrentlyOpen)) {
                if (!_searchOpen)
                    RemoveSearchFocus();

                window.MoveAndResize(rect);
                MainGrid.UpdateLayout();
            }
        }

        private void AnimateSearch(bool open) {
            _searchOpen = open;
            SearchBox.IsReadOnly = !open;
            StartSearchAnimation();
        }

        // Moves from wherever things are now to the latest targets
        private void StartSearchAnimation() {
            _searchFrom = _searchProgress;
            _fitFrom = _fit;
            _fitTarget = SearchFit();
            if (!new UISettings().AnimationsEnabled) {   // Windows "Animation effects" is off
                StopSearchAnimation();
                _fit = _fitTarget;
                ApplySearchProgress(_searchOpen ? 1 : 0);
                if (!_searchOpen) FinishCloseSearch();
                return;
            }
            _searchClock.Restart();
            if (_searchAnimating) return;
            _searchAnimating = true;
            Microsoft.UI.Xaml.Media.CompositionTarget.Rendering += SearchFrame;
        }

        private void SearchFrame(object sender, object e) {
            double t = Math.Min(1, _searchClock.Elapsed.TotalMilliseconds / SEARCH_ANIM_MS);
            double eased = 1 - Math.Pow(1 - t, 3);
            double target = _searchOpen ? 1 : 0;
            _fit = _fitFrom + (_fitTarget - _fitFrom) * eased;
            ApplySearchProgress(_searchFrom + (target - _searchFrom) * eased);
            if (t < 1) return;
            StopSearchAnimation();
            if (!_searchOpen) FinishCloseSearch();
        }

        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hWnd, out NativeMethods.RECT rect);
        [DllImport("user32.dll")] private static extern int FillRect(IntPtr hdc, ref NativeMethods.RECT rect, IntPtr brush);
        [DllImport("gdi32.dll")] private static extern IntPtr GetStockObject(int index);
        [DllImport("user32.dll")] private static extern int SetWindowCompositionAttribute(IntPtr hWnd, ref CompositionAttributeData data);

        [StructLayout(LayoutKind.Sequential)]
        private struct AccentPolicy { public int State; public int Flags; public uint GradientColor; public int AnimationId; }

        [StructLayout(LayoutKind.Sequential)]
        private struct CompositionAttributeData { public int Attribute; public IntPtr Data; public int Size; }

        // Drawn by Windows, so it covers the whole window also mid-resize.
        private void ApplyDwmAcrylic() {
            bool dark = MainGrid.ActualTheme != ElementTheme.Light;
            var accent = new AccentPolicy {
                State = 4,   // ACCENT_ENABLE_ACRYLICBLURBEHIND
                Flags = 2,
                GradientColor = dark ? 0xE6202020u : 0xE6F3F3F3u   // AABBGGRR
            };
            var data = new CompositionAttributeData { Attribute = 19 /* WCA_ACCENT_POLICY */, Size = Marshal.SizeOf<AccentPolicy>() };
            data.Data = Marshal.AllocHGlobal(data.Size);
            Marshal.StructureToPtr(accent, data.Data, false);
            SetWindowCompositionAttribute(this.GetWindowHandle(), ref data);
            Marshal.FreeHGlobal(data.Data);
        }

        // GDI black has zero alpha, so the acrylic shows through it
        private void EraseToAcrylic(IntPtr hWnd, IntPtr hdc) {
            if (GetClientRect(hWnd, out var rect))
                FillRect(hdc, ref rect, GetStockObject(4 /* BLACK_BRUSH */));
        }

        private void StopSearchAnimation() {
            if (!_searchAnimating) return;
            _searchAnimating = false;
            Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= SearchFrame;
        }

        private void ShowSearch() {
            if (_searchOpen) {   // hotkey pressed again
                SearchBox.Focus(FocusState.Programmatic);
                SearchBox.SelectAll();
                return;
            }
            PlaceSearchBox();
            PrepareSearchResize();
            Grid.SetColumnSpan(SearchBox, 3);   // in the header: also covers the buttons' spots
            if (SearchInHeader) HeaderEditButton.IsHitTestVisible = HeaderEditButton.IsTabStop = false;
            SearchBox.RenderTransform = _searchSlide;
            SearchBox.Opacity = _searchProgress;
            SearchBox.Visibility = Visibility.Visible;
            SearchBox.PlaceholderText = Loc.T("EditDlgSearch");
            if (SearchInHeader) HeaderSearchButton.Visibility = Visibility.Collapsed;
            AnimateSearch(open: true);
            NativeMethods.SetForegroundWindow(this.GetWindowHandle());   // the popup is shown without focus
            SearchBox.Focus(FocusState.Programmatic);
        }

        private void CloseSearch() {
            if (!_searchOpen) return;

            _searchOpen = false;

            RemoveSearchFocus();

            SearchBox.Text = "";
            ApplySearch();

            AnimateSearch(open: false);
        }

        private void FinishCloseSearch() {
            SearchBox.Visibility = Visibility.Collapsed;
            HeaderSearchButton.Visibility = Visibility.Visible;
            HeaderEditButton.IsHitTestVisible = HeaderEditButton.IsTabStop = _editButtonShown;
            if (_beforeSearch is not { } before) return;
            _beforeSearch = null;
            if (!before.AddedRow) return;
            SearchHost.Visibility = Visibility.Collapsed;
            if (before.HeaderOff) MainGrid.Margin = before.Margin;
            else {
                Header.Height = double.NaN;
                Header.Opacity = 1;
                Header.IsHitTestVisible = true;
                Header.Margin = _headerMargin;
                ScrollView.Margin = _scrollMargin;
                MainGrid.Margin = before.Margin;
            }
        }

        // Instant, and leaves the window alone: used when the popup is rebuilt for a new open
        private void ResetSearch() {
            StopSearchAnimation();
            _searchOpen = false;
            _searchProgress = 0;
            _fit = _fitTarget = 0;
            _beforeSearch = null;
            SearchBox.Text = "";
            SearchBox.Visibility = Visibility.Collapsed;
            HeaderText.Opacity = 1;
            HeaderEditButton.Opacity = _editButtonShown ? 1 : 0;
            HeaderEditButton.IsHitTestVisible = HeaderEditButton.IsTabStop = _editButtonShown;
            HeaderSearchButton.Visibility = Visibility.Visible;
            SearchHost.Visibility = Visibility.Collapsed;
            SearchEmptyView.Visibility = Visibility.Collapsed;
            Header.Height = double.NaN;
            Header.Opacity = 1;
            Header.IsHitTestVisible = true;
        }

        // An unused search bar turns back into the icon
        private void CloseSearchIfEmpty() {
            if (_searchOpen && SearchBox.Text.Trim().Length == 0) CloseSearch();
        }

        private void SearchBox_LostFocus(object sender, RoutedEventArgs e) => CloseSearchIfEmpty();


        // Clicking blank space doesn't move focus, so it is handled here (the search box keeps its own clicks)
        private void MainGrid_PointerPressed(object sender, PointerRoutedEventArgs e) => CloseSearchIfEmpty();

        private List<PopupItem> SearchMatches() {
            string q = SearchBox.Text.Trim();
            return PopupItems.Where(i => q.Length == 0
                || (i.Name?.Contains(q, StringComparison.CurrentCultureIgnoreCase) ?? false)
                || (i.ToolTip?.Contains(q, StringComparison.CurrentCultureIgnoreCase) ?? false)).ToList();
        }

        private void ApplySearch() {
            if (_gridView?.ItemsSource == null) return;
            bool searching = SearchBox.Text.Trim().Length > 0;
            var matches = searching ? SearchMatches() : null;
            _gridView.ItemsSource = searching ? matches : PopupItems;
            Grid.SetRow(SearchEmptyView, Grid.GetRow(ScrollView));
            SearchEmptyView.Visibility = matches?.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            // reordering saves the whole list, so it is off while only part of it is shown
            _gridView.CanReorderItems = _gridView.CanDragItems && !searching && _sortMode != "Alphabetical";
        }

        private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) {
            if (!_searchOpen) return;   // closing clears the text too, and is already handled
            ApplySearch();
            if (Math.Abs(SearchFit() - _fitTarget) > 0.5) StartSearchAnimation();
        }

        private void SearchBox_KeyDown(object sender, KeyRoutedEventArgs e) {
            if (e.Key == Windows.System.VirtualKey.Escape) {
                e.Handled = true;
                CloseSearch();
            }
            else if (e.Key == Windows.System.VirtualKey.Enter && SearchBox.Text.Trim().Length > 0) {
                e.Handled = true;
                var first = SearchMatches().FirstOrDefault();
                if (first != null) OpenItem(first);
            }
        }

        private void GridView_ItemClick(object sender, ItemClickEventArgs e) {
            if (e.ClickedItem is PopupItem popupItem) OpenItem(popupItem);
        }

        private void OpenItem(PopupItem popupItem) {
            if ((popupItem.IsSubgroup || popupItem.IsFolder) && ClosedByThisClick(popupItem)) return;
            if (popupItem.IsSubgroup && ExtensionManager.CanHandle("group")) {
                OpenNestedGroup(popupItem);
            }
            else if (popupItem.IsFolder) {
                OpenFolderPopup(popupItem.FolderPath, from: popupItem);
            }
            else {
                var root = this;
                while (root._parentPopup != null) root = root._parentPopup;

                string capturedPath = popupItem.Path;
                string capturedArgs = popupItem.Args;
                var info = new ItemInfo(popupItem.Path, popupItem.Args, popupItem.Name, popupItem.IsFolder,
                    popupItem.IsSubgroup, popupItem.SubgroupName, _groupFilter);

                root.DispatcherQueue.TryEnqueue(() => {
                    root.CloseAllPopups();
                    bool handled = ExtensionManager.TryHandleItemClick(ClickTarget, info);
                    Debug.WriteLine($"ItemClick '{info.Path}' handled={handled}");
                    if (!handled)
                        TryLaunchApp(capturedPath, capturedArgs);
                });

                if (_parentPopup != null) this.Hide();
            }
        }

        private static PopupWindow RootHost;
        private static bool _folderOpening;
        // Appearance the folder extension can follow ("Follow main popup"): the group opened directly, else the popup chain's root.
        private static string BuildAppearanceJson(PopupWindow root, GroupData group) {
            // Not opened directly: the group the root popup shows (all of its customization), if there is one
            if (group == null && root._groups != null && !string.IsNullOrEmpty(root._groupFilter))
                group = root._groups.Values.FirstOrDefault(g => g.GroupName.Equals(root._groupFilter, StringComparison.OrdinalIgnoreCase));

            var main = group != null
                ? new {
                    iconSize = group.IconSize ?? "Normal",
                    showLabels = group.ShowLabels,
                    labelSize = group.LabelSize > 0 ? group.LabelSize : DEFAULT_LABEL_SIZE,
                    labelPosition = group.LabelPosition ?? DEFAULT_LABEL_POSITION,
                    columns = JsonConfigHelper.ResolveColumns(group.GroupCol, group.Path.Count),
                    showHeader = group.GroupHeader,
                    headerPosition = group.HeaderPosition ?? "Top",
                    layout = group.Layout ?? "Default",
                    showTooltips = group.ShowTooltips,
                    showEditButton = group.ShowEditButton,
                    showSearchButton = group.ShowSearchButton,
                    searchPosition = group.SearchPosition
                }
                : new {
                    iconSize = root._iconSizeName,
                    showLabels = root._showLabels,
                    labelSize = root._labelSize,
                    labelPosition = root._labelPosition,
                    columns = root._currentColumns,
                    showHeader = false,
                    headerPosition = "Top",
                    layout = "Default",
                    showTooltips = true,
                    showEditButton = true,
                    showSearchButton = true,
                    searchPosition = "Header"
                };
            return JsonSerializer.Serialize(new { main, root = group?.GroupName });   // root: the main group this chain was opened from (null on Home)
        }

        private async void OpenFolderPopup(string path, NativeMethods.POINT? at = null, GroupData group = null, PopupItem from = null) {
            var root = this;
            while (root._parentPopup != null) root = root._parentPopup;
            RootHost = root;

            if (!ExtensionManager.CanHandle("folder")) {
                if (at.HasValue) _isPopupCurrentlyOpen = false;
                TryLaunchApp(path, "");
                return;
            }
            var theme = (root.Content as FrameworkElement)?.RequestedTheme ?? ElementTheme.Default;
            string json = BuildAppearanceJson(root, group);

            RectInt32 anchor; PointInt32 cur;
            if (at.HasValue) {
                anchor = new RectInt32(at.Value.X, at.Value.Y, 1, 1);
                cur = new PointInt32(at.Value.X, at.Value.Y);
            }
            else {
                var itemRect = GetItemScreenRect(from);   // same anchor OpenNestedGroup uses
                if (itemRect.Width > 0 && itemRect.Height > 0) {
                    anchor = itemRect;
                }
                else {
                    NativeMethods.GetWindowRect(this.GetWindowHandle(), out var r);
                    anchor = new RectInt32(r.left, r.top, r.right - r.left, r.bottom - r.top);
                }
                cur = new PointInt32(_lastClickPos.X, _lastClickPos.Y);
            }

            if (from != null) SetExtItem(from);

            _folderOpening = true;
            try {
                UpdateLastOpenTime();
                root.StopFocusTimer();
                root.StartFocusTimer();

                bool shown = at.HasValue
                    ? await ExtensionManager.ShowAsync(new ShowRequest {
                        Kind = "folder",
                        Json = json,
                        Target = path,
                        X = at.Value.X,
                        Y = at.Value.Y,
                        Place = h => NativeMethods.PositionWindowAboveTaskbar(h, show: false, cursorOverride: at)
                    }, theme)
                    : await ExtensionManager.ShowAsync(new ShowRequest {
                        Kind = "folder",
                        Json = json,
                        Target = path,
                        Anchor = anchor,
                        X = cur.X,
                        Y = cur.Y
                    }, theme);

                if (!shown) {
                    SetExtItem(null);
                    if (at.HasValue) _isPopupCurrentlyOpen = false;
                    TryLaunchApp(path, "");
                    return;
                }

                if (!_isPopupCurrentlyOpen) { ExtensionManager.CloseAll(); SetExtItem(null); }
                else UpdateLastOpenTime();
            }
            finally {
                _folderOpening = false;
            }
        }
        internal async void CloseAllPopups() {
            SetExtItem(null);
            _closeTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Debug.WriteLine($"[Close] wasFromTaskbar={_wasLaunchedFromTaskbar}");
            StopFocusTimer();
            ExtensionManager.CloseAll();
            CloseAllChildrenRecursive(_openSubPopups);
            _openSubPopups.Clear();
            _isLoaded = false;
            _isPopupCurrentlyOpen = false;
            _lastHiddenAt = DateTime.Now;

            var settings = await SettingsHelper.LoadSettingsAsync();
            if (_wasLaunchedFromTaskbar && settings.EnableWindowSlideAnimation) {
                AnimateWindowSlideDown(this.GetWindowHandle(), () => {
                    DispatcherQueue.TryEnqueue(() => {
                        HideAndResetSize();
                        NativeMethods.PositionWindowOffScreen(this.GetWindowHandle());
                        _closeTcs?.TrySetResult(true);
                    });
                });
            }
            else {
                HideAndResetSize();
                NativeMethods.PositionWindowOffScreen(this.GetWindowHandle());
                _closeTcs?.TrySetResult(true);
            }
        }
        //private void GridView_ItemClick(object sender, ItemClickEventArgs e) {
        //    if (e.ClickedItem is PopupItem popupItem) {
        //        if (popupItem.IsSubgroup) {
        //            OpenSubPopup(popupItem.SubgroupName);
        //        }

        //        else {
        //            var root = this;
        //            while (root._parentPopup != null) root = root._parentPopup;

        //            string capturedPath = popupItem.Path;
        //            string capturedArgs = popupItem.Args;

        //            root.DispatcherQueue.TryEnqueue(async () => {
        //                root.StopFocusTimer();
        //                CloseAllChildrenRecursive(root._openSubPopups);
        //                root._openSubPopups.Clear();
        //                root._isLoaded = false;
        //                _isPopupCurrentlyOpen = false;
        //                _lastHiddenAt = DateTime.Now;
        //                var settings = await SettingsHelper.LoadSettingsAsync();
        //                if (root._wasLaunchedFromTaskbar && settings.EnableWindowSlideAnimation) {
        //                    root.AnimateWindowSlideDown(root.GetWindowHandle(), () => {
        //                        root.DispatcherQueue.TryEnqueue(() => {
        //                            root.HideAndResetSize();
        //                            NativeMethods.PositionWindowOffScreen(root.GetWindowHandle());
        //                        });
        //                    });
        //                }
        //                else {
        //                    root.Hide();
        //                    NativeMethods.PositionWindowOffScreen(root.GetWindowHandle());
        //                }

        //                TryLaunchApp(capturedPath, capturedArgs);
        //            });

        //            if (_parentPopup != null) this.Hide();
        //        }
        //    }
        //}

        private async void GridView_RightTapped(object sender, RightTappedRoutedEventArgs e) {
            var item = (e.OriginalSource as FrameworkElement)?.DataContext as PopupItem;
            if (item != null) await ShowItemMenuAsync(item, e);

        }

        private bool _isLoaded = false;
        private bool _isCardLayout;


        private async void Window_Activated(object sender, WindowActivatedEventArgs e) {
            if (e.WindowActivationState == WindowActivationState.Deactivated) {
                Trace("deactivated");
                if (_parentPopup != null) return;
                if (_focusTimer != null) return;
                if (_isClosing) return;
                if (!this.AppWindow.IsVisible) return;
                _isClosing = true;

                bool wasLoaded = _isLoaded;
                if (!_isFlyoutOpen)
                    _isLoaded = false;
                CleanupUISettings();

                if (_hasBeenLoaded && !string.IsNullOrEmpty(_groupFilter) && wasLoaded) {
                    var settings = await SettingsHelper.LoadSettingsAsync();

                    void DoCleanup() {

                        StopEntranceStoryboard();
                        _wasLaunchedFromTaskbar = false;
                        this.Hide();
                        var offscreen = GetOffscreenSize();
                        _windowHelper.IsAlwaysOnTop = false;

                        _windowHelper.SetSize(offscreen.Width, offscreen.Height);
                        NativeMethods.PositionWindowOffScreen(this.GetWindowHandle());



                        if (_parentPopup == null) {
                            _isPopupCurrentlyOpen = false;
                            _lastHiddenAt = DateTime.Now;
                        }
                        try {
                            UnsubscribeGridViewHandlers();
                            _iconLoadCts.Cancel();

                            PopupItems.Clear();
                            GridPanel.Children.Clear();
                            Header.Visibility = Visibility.Collapsed;
                            HeaderText.Text = "";
                            _anyGroupDisplayed = false;

                            for (int i = _backgroundTasks.Count - 1; i >= 0; i--) {
                                if (_backgroundTasks[i].IsCompleted) {
                                    _backgroundTasks[i].Dispose();
                                    _backgroundTasks.RemoveAt(i);
                                }
                            }

                            _groups = null;
                            _json = "";
                            _clickedItem = null;
                            _gridView = null;
                        }
                        catch (Exception ex) {
                            Debug.WriteLine($"UI cleanup error: {ex.Message}");
                        }
                        finally {
                            _isClosing = false;
                        }
                    }

                    this.DispatcherQueue.TryEnqueue(() => {
                        if (_wasLaunchedFromTaskbar && settings.EnableWindowSlideAnimation) {
                            AnimateWindowSlideDown(this.GetWindowHandle(), () => {
                                DispatcherQueue.TryEnqueue(DoCleanup);
                            });
                        }
                        else {
                            DoCleanup();
                        }
                    });

                    if (settings.UseGrayscaleIcon) {
                        var task = Task.Run(async () => {
                            try {
                                await TaskbarManager.UpdateTaskbarShortcutIcon(_groupFilter, iconGroup);
                                if (!string.IsNullOrEmpty(_iconWithBackgroundPath)) {
                                    IconHelper.RemoveBackgroundIcon(_iconWithBackgroundPath);
                                    _iconWithBackgroundPath = null;
                                }
                            }
                            catch (Exception ex) {
                                Debug.WriteLine($"Background cleanup error: {ex.Message}");
                            }
                        });
                        _backgroundTasks.Add(task);
                    }
                }
                else {
                    _isClosing = false;
                }
            }
            else if (e.WindowActivationState == WindowActivationState.CodeActivated ||
                     e.WindowActivationState == WindowActivationState.PointerActivated) {
                HideFromSwitchers();
                MainGrid.UpdateLayout();

                if (_isClosing) return;

                if (!_isLoaded && !_isFlyoutOpen && _isLoadingConfig == 0) {
                    await LoadConfiguration();
                    _isLoaded = true;
                    _hasBeenLoaded = true;
                }

                if (useFileMode) {
                    if (_cachedAppFolderPath == null) {
                        string appDataPath = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                        _cachedAppFolderPath = Path.Combine(appDataPath, "AppGroup");
                        _cachedLastOpenPath = Path.Combine(_cachedAppFolderPath, "lastOpen");
                    }
                    try {
                        if (File.Exists(_cachedLastOpenPath)) {
                            string fileGroupFilter = File.ReadAllText(_cachedLastOpenPath).Trim();
                            if (!string.IsNullOrEmpty(fileGroupFilter))
                                _groupFilter = fileGroupFilter;
                        }
                    }
                    catch (Exception ex) {
                        Debug.WriteLine($"Error reading group name from file: {ex.Message}");
                    }
                }

                if (!_isUISettingsSubscribed) {
                    _uiSettings ??= new UISettings();
                    _uiSettings.ColorValuesChanged += UiSettings_ColorValuesChanged;
                    _isUISettingsSubscribed = true;
                }

                UpdateMainGridBackground(_uiSettings);

                if ((_openSubPopups.Count > 0 || ExtensionManager.HasWindow) &&
      (DateTime.Now - _lastSubPopupOpenTime).TotalMilliseconds > 400) {
                    CloseAllChildrenRecursive(_openSubPopups);
                    _openSubPopups.Clear();
                }

                _ = this.DispatcherQueue.TryEnqueue(() => {
                    _ = Task.Run(async () => {
                        try { await UpdateTaskbarIcon(_groupFilter); }
                        catch (Exception ex) { Debug.WriteLine($"Background taskbar update error: {ex.Message}"); }
                    });
                });
            }
        }
        private void CleanupUISettings() {
            if (_isUISettingsSubscribed && _uiSettings != null) {
                _uiSettings.ColorValuesChanged -= UiSettings_ColorValuesChanged;
                _isUISettingsSubscribed = false;
            }
        }

        private async Task UpdateTaskbarIcon(string groupName) {
            var settings = await SettingsHelper.LoadSettingsAsync();
            try {
                string groupIcon = IconHelper.FindOrigIcon(iconGroup);
                _originalIconPath = groupIcon;

                if (!string.IsNullOrEmpty(_originalIconPath) && File.Exists(_originalIconPath) && settings.UseGrayscaleIcon) {
                    _iconWithBackgroundPath = await IconHelper.CreateBlackWhiteIconAsync(_originalIconPath);
                    await TaskbarManager.UpdateTaskbarShortcutIcon(groupName, _iconWithBackgroundPath);
                }
            }
            catch (Exception ex) {
                Console.WriteLine($"Error updating taskbar icon with background: {ex.Message}");
            }
        }

        private void TryLaunchApp(string path, string args) {
            try {
                AppLauncher.Launch(path, args);
            }
            catch (Exception ex) {
                Debug.WriteLine($"Failed to launch {path}: {ex.Message}");
                ShowErrorDialog(Loc.T("PopupLaunchFailed", path, ex.Message));
            }
        }

        //private void TryRunAsAdmin(string path, string args) {
        //    try {
        //        string workingDirectory = Path.GetDirectoryName(path);

        //        string psArgs = string.IsNullOrEmpty(args)
        //            ? $"-FilePath '{path.Replace("'", "''")}' -Verb RunAs"
        //            : $"-FilePath '{path.Replace("'", "''")}' -ArgumentList '{args.Replace("'", "''")}' -Verb RunAs";

        //        if (!string.IsNullOrEmpty(workingDirectory) && Directory.Exists(workingDirectory))
        //            psArgs += $" -WorkingDirectory '{workingDirectory.Replace("'", "''")}'";

        //        var psi = new System.Diagnostics.ProcessStartInfo {
        //            FileName = "powershell.exe",
        //            Arguments = $"-WindowStyle Hidden -Command \"Start-Process {psArgs}\"",
        //            UseShellExecute = false,
        //            CreateNoWindow = true
        //        };
        //        System.Diagnostics.Process.Start(psi)?.Close();
        //    }
        //    catch (Exception ex) {
        //        Debug.WriteLine($"Failed to run as admin {path}: {ex.Message}");
        //        ShowErrorDialog(Loc.T("PopupRunAdminFailed", path, ex.Message));
        //    }
        //}
        private void TryRunAsAdmin(string path, string args) {
            try {
                string? dir = Path.GetDirectoryName(path);
                var psi = new System.Diagnostics.ProcessStartInfo {
                    FileName = path,
                    Arguments = args,
                    Verb = "runas",
                    UseShellExecute = true,
                    WorkingDirectory = (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) ? dir : null
                };
                System.Diagnostics.Process.Start(psi)?.Close();
            }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) {
                // User cancelled the UAC prompt, nothing to report
            }
            catch (Exception ex) {
                Debug.WriteLine($"Failed to run as admin {path}: {ex.Message}");
                ShowErrorDialog(Loc.T("PopupRunAdminFailed", path, ex.Message));
            }
        }
        private void OpenFileLocation(string path) {
            try {
                string directory = Path.GetDirectoryName(path);
                if (Directory.Exists(directory))
                    System.Diagnostics.Process.Start("explorer.exe", directory);
                else
                    throw new Exception("Directory does not exist.");
            }
            catch (Exception ex) {
                Debug.WriteLine($"Failed to open file location {path}: {ex.Message}");
                ShowErrorDialog(Loc.T("PopupOpenLocationFailed", path, ex.Message));
            }
        }

        private void ShowErrorDialog(string message) {
            DialogService.ShowError(message);
        }

        //private MenuFlyout CreateItemFlyout() {
        //    MenuFlyout flyout = new MenuFlyout();

        //    var openItem = new MenuFlyoutItem { Text = "Open", Icon = new FontIcon { Glyph = "\ue8a7" } };
        //    openItem.Click += OpenItem_Click;
        //    flyout.Items.Add(openItem);

        //    var runAsAdminItem = new MenuFlyoutItem { Text = "Run as Administrator", Icon = new FontIcon { Glyph = "\uE7EF" } };
        //    runAsAdminItem.Click += RunAsAdminItem_Click;
        //    flyout.Items.Add(runAsAdminItem);

        //    var fileLocationItem = new MenuFlyoutItem { Text = "Open File Location", Icon = new FontIcon { Glyph = "\ued43" } };
        //    fileLocationItem.Click += OpenFileLocation_Click;
        //    flyout.Items.Add(fileLocationItem);

        //    flyout.Items.Add(new MenuFlyoutSeparator());

        //    var editItem = new MenuFlyoutItem { Text = "Edit this Group", Icon = new FontIcon { Glyph = "\ue70f" } };
        //    editItem.Click += EditGroup_Click;
        //    flyout.Items.Add(editItem);

        //    var launchAll = new MenuFlyoutItem { Text = "Launch All", Icon = new FontIcon { Glyph = "\ue8a9" } };
        //    launchAll.Click += launchAllGroup_Click;
        //    flyout.Items.Add(launchAll);

        //    return flyout;
        //}

        private async Task<MenuFlyout> CreateItemFlyoutAsync() {
            MenuFlyout flyout = new MenuFlyout();

            var openItem = new MenuFlyoutItem { Text = "Open", Icon = new FontIcon { Glyph = "\ue8a7" } };
            openItem.Click += OpenItem_Click;
            flyout.Items.Add(openItem);

            var runAsAdminItem = new MenuFlyoutItem { Text = "Run as Administrator", Icon = new FontIcon { Glyph = "\uE7EF" } };
            runAsAdminItem.Click += RunAsAdminItem_Click;
            flyout.Items.Add(runAsAdminItem);

            var fileLocationItem = new MenuFlyoutItem { Text = "Open File Location", Icon = new FontIcon { Glyph = "\ued43" } };
            fileLocationItem.Click += OpenFileLocation_Click;
            flyout.Items.Add(fileLocationItem);

            flyout.Items.Add(new MenuFlyoutSeparator());

            var editItem = new MenuFlyoutItem { Text = "Edit this Group", Icon = new FontIcon { Glyph = "\ue70f" } };
            editItem.Click += EditGroup_Click;
            flyout.Items.Add(editItem);

            var settings = await SettingsHelper.LoadSettingsAsync();
            if (settings.EnableLaunchAll) {
                var launchAll = new MenuFlyoutItem { Text = "Launch All", Icon = new FontIcon { Glyph = "\ue8a9" } };
                launchAll.Click += launchAllGroup_Click;
                flyout.Items.Add(launchAll);
            }

            return flyout;
        }
        private async void launchAllGroup_Click(object sender, RoutedEventArgs e) {
            if (!string.IsNullOrEmpty(_groupFilter)) {
                var matchingGroup = _groups?.Values.FirstOrDefault(g =>
                    g.GroupName.Equals(_groupFilter, StringComparison.OrdinalIgnoreCase));
                if (matchingGroup != null)
                    await JsonConfigHelper.LaunchAll(matchingGroup.GroupName);
            }
        }

        private void EditGroup_Click(object sender, RoutedEventArgs e) {
            EditGroupHelper editGroup = new EditGroupHelper("Edit Group", _groupId);
            editGroup.Activate();
        }

        private void OpenItem_Click(object sender, RoutedEventArgs e) {
            if (_clickedItem != null) TryLaunchApp(_clickedItem.Path, _clickedItem.Args);
        }

        private void RunAsAdminItem_Click(object sender, RoutedEventArgs e) {
            if (_clickedItem != null) TryRunAsAdmin(_clickedItem.Path, _clickedItem.Args);
        }

        private void OpenFileLocation_Click(object sender, RoutedEventArgs e) {
            if (_clickedItem != null) OpenFileLocation(_clickedItem.Path);
        }

        private string GetDisplayName(string filePath) {
            if (string.IsNullOrEmpty(filePath)) return "Unknown";
            string extension = Path.GetExtension(filePath).ToLower();
            if (string.IsNullOrEmpty(extension)) return JsonConfigHelper.GetItemName(filePath);
            if (extension == ".exe") {
                try {
                    var versionInfo = System.Diagnostics.FileVersionInfo.GetVersionInfo(filePath);
                    if (!string.IsNullOrEmpty(versionInfo.FileDescription)) return versionInfo.FileDescription;
                }
                catch { }
            }
            return JsonConfigHelper.GetItemName(filePath);
        }



        private Tuple<float, int, int> GetDisplayInformation(NativeMethods.POINT? targetPoint = null) {
            IntPtr monitor = targetPoint.HasValue
                ? NativeMethods.MonitorFromPoint(targetPoint.Value, NativeMethods.MONITOR_DEFAULTTONEAREST)
                : NativeMethods.MonitorFromWindow(WindowNative.GetWindowHandle(this), NativeMethods.MONITOR_DEFAULTTONEAREST);

            NativeMethods.GetDpiForMonitor(monitor, NativeMethods.MDT_EFFECTIVE_DPI, out uint dpiX, out _);
            float scaleFactor = dpiX / 96f;

            var monitorInfo = new NativeMethods.MONITORINFOEX { cbSize = Marshal.SizeOf(typeof(NativeMethods.MONITORINFOEX)) };
            NativeMethods.GetMonitorInfo(monitor, ref monitorInfo);
            int screenWidth = monitorInfo.rcMonitor.right - monitorInfo.rcMonitor.left;
            int screenHeight = monitorInfo.rcMonitor.bottom - monitorInfo.rcMonitor.top;
            return new Tuple<float, int, int>(scaleFactor, screenWidth, screenHeight);
        }
    }
}