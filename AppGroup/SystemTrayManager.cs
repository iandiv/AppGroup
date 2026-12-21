using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace AppGroup {
    public class SystemTrayManager {
        private static IntPtr _hwnd = IntPtr.Zero;
        private static IntPtr _hIcon = IntPtr.Zero;
        private static IntPtr _hMenu = IntPtr.Zero;
        private static NativeMethods.WndProcDelegate _wndProcDelegate;
        private static Action _onShowCallback;
        private static Action _onExitCallback;
        private static bool _isInitialized = false;
        private static bool _isVisible = false;
        private static int WM_TASKBARCREATED;
        private const string WndClassName = "WinUI3AppGroupTrayWndClass";
        // Must differ from NativeMethods.ID_SHOW and ID_EXIT. Change them if either uses one of these values.
        private const int ID_RESTART = 4001;
        private const int ID_SETTINGS = 4002;
        private const int ID_EXTENSIONS = 4003;
        private const int ID_ABOUT = 4004;
        private const uint MF_SEPARATOR = 0x00000800;
        // Dark context menu. uxtheme exports these by ordinal only (undocumented by Microsoft).
        private const int APPMODE_ALLOWDARK = 1;   // follow the Windows app theme
        [DllImport("uxtheme.dll", EntryPoint = "#104")] private static extern void RefreshImmersiveColorPolicyState();
        [DllImport("uxtheme.dll", EntryPoint = "#135")] private static extern int SetPreferredAppMode(int mode);
        [DllImport("uxtheme.dll", EntryPoint = "#136")] private static extern void FlushMenuThemes();

        // ── Public API ────────────────────────────────────────────────────────

        public static void Initialize(Action showCallback, Action exitCallback) {
            _onShowCallback = showCallback;
            _onExitCallback = exitCallback;
            _isInitialized = true;
            Loc.LanguageChanged -= OnLanguageChanged;
            Loc.LanguageChanged += OnLanguageChanged;

            WM_TASKBARCREATED = NativeMethods.RegisterWindowMessage("TaskbarCreated");

            _ = InitializeBasedOnSettingsAsync();
        }

        private static async System.Threading.Tasks.Task InitializeBasedOnSettingsAsync() {
            try {
                var settings = await SettingsHelper.LoadSettingsAsync();
                if (settings.ShowSystemTrayIcon)
                    ShowSystemTray();
            }
            catch (Exception ex) {
                Debug.WriteLine($"Error loading settings for system tray: {ex.Message}");
                ShowSystemTray();
            }
        }

        public static void ShowSystemTray() {
            if (!_isInitialized) return;
            if (_isVisible) return;

            EnsureWindow();
            CreateTrayIcon();
            _isVisible = true;
        }

        public static void HideSystemTray() {
            if (!_isVisible) return;

            // Remove icon only — keep window alive so message pump stays intact
            var nid = new NativeMethods.NOTIFYICONDATA {
                cbSize = Marshal.SizeOf(typeof(NativeMethods.NOTIFYICONDATA)),
                hWnd = _hwnd,
                uID = 1
            };
            NativeMethods.Shell_NotifyIcon(NativeMethods.NIM_DELETE, ref nid);

            if (_hIcon != IntPtr.Zero) {
                NativeMethods.DestroyIcon(_hIcon);
                _hIcon = IntPtr.Zero;
            }

            if (_hMenu != IntPtr.Zero) {
                NativeMethods.DestroyMenu(_hMenu);
                _hMenu = IntPtr.Zero;
            }

            _isVisible = false;
        }

        public static void Cleanup() {
            HideSystemTray();

            if (_hwnd != IntPtr.Zero) {
                NativeMethods.DestroyWindow(_hwnd);
                _hwnd = IntPtr.Zero;
            }

            _isVisible = false;
        }

        public static void UpdateTooltip(string tooltip) {
            if (_hwnd == IntPtr.Zero || !_isVisible) return;

            var nid = new NativeMethods.NOTIFYICONDATA {
                cbSize = Marshal.SizeOf(typeof(NativeMethods.NOTIFYICONDATA)),
                hWnd = _hwnd,
                uID = 1,
                uFlags = NativeMethods.NIF_TIP,
                szTip = tooltip
            };
            NativeMethods.Shell_NotifyIcon(NativeMethods.NIM_MODIFY, ref nid);
        }

        // ── Window ────────────────────────────────────────────────────────────

        private static void EnsureWindow() {
            if (_hwnd != IntPtr.Zero) return;

            // Create delegate fresh — keep reference in static field to prevent GC
            _wndProcDelegate = new NativeMethods.WndProcDelegate(WndProc);

            var wc = new NativeMethods.WNDCLASSEX {
                cbSize = (uint)Marshal.SizeOf(typeof(NativeMethods.WNDCLASSEX)),
                style = 0,
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProcDelegate),
                cbClsExtra = 0,
                cbWndExtra = 0,
                hInstance = NativeMethods.GetModuleHandle(null),
                hIcon = IntPtr.Zero,
                hCursor = NativeMethods.LoadCursor(IntPtr.Zero, 32512u),
                hbrBackground = IntPtr.Zero,
                lpszMenuName = null,
                lpszClassName = WndClassName,
                hIconSm = IntPtr.Zero
            };

            NativeMethods.RegisterClassEx(ref wc);

            _hwnd = NativeMethods.CreateWindowEx(
                0, WndClassName, "WinUI3 AppGroup Tray Window",
                0, 0, 0, 0, 0,
                IntPtr.Zero, IntPtr.Zero,
                NativeMethods.GetModuleHandle(null), IntPtr.Zero);
        }

        // ── Icon & Menu ───────────────────────────────────────────────────────

        private static void CreateTrayIcon() {
            if (_hIcon == IntPtr.Zero) {
                int w = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXSMICON);
                int h = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYSMICON);

                string iconPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "AppGroup.ico");
                if (File.Exists(iconPath)) {
                    _hIcon = NativeMethods.LoadImage(IntPtr.Zero, iconPath,
                        NativeMethods.IMAGE_ICON, w, h, NativeMethods.LR_LOADFROMFILE);
                }
                if (_hIcon == IntPtr.Zero) {
                    _hIcon = NativeMethods.LoadImage(IntPtr.Zero, "#32516",
                        NativeMethods.IMAGE_ICON, w, h, 0);
                }
            }

            var nid = new NativeMethods.NOTIFYICONDATA {
                cbSize = Marshal.SizeOf(typeof(NativeMethods.NOTIFYICONDATA)),
                hWnd = _hwnd,
                uID = 1,
                uFlags = NativeMethods.NIF_MESSAGE | NativeMethods.NIF_ICON | NativeMethods.NIF_TIP,
                uCallbackMessage = NativeMethods.WM_TRAYICON,
                hIcon = _hIcon,
                szTip = "App Group"
            };

            bool ok = NativeMethods.Shell_NotifyIcon(NativeMethods.NIM_ADD, ref nid);
            if (!ok) {
                // May already exist — try modify
                NativeMethods.Shell_NotifyIcon(NativeMethods.NIM_MODIFY, ref nid);
            }

            if (_hMenu == IntPtr.Zero) BuildMenu();
        }

        // Show | Settings, Extensions, About | Restart, Exit
        private static void BuildMenu() {
            _hMenu = NativeMethods.CreatePopupMenu();
            NativeMethods.AppendMenu(_hMenu, 0, (uint)NativeMethods.ID_SHOW, Loc.T("TrayShow"));
            NativeMethods.AppendMenu(_hMenu, MF_SEPARATOR, 0, null);
            NativeMethods.AppendMenu(_hMenu, 0, (uint)ID_SETTINGS, Loc.T("TraySettings"));
            NativeMethods.AppendMenu(_hMenu, 0, (uint)ID_EXTENSIONS, Loc.T("TrayExtensions"));
            NativeMethods.AppendMenu(_hMenu, 0, (uint)ID_ABOUT, Loc.T("TrayAbout"));
            NativeMethods.AppendMenu(_hMenu, MF_SEPARATOR, 0, null);
            NativeMethods.AppendMenu(_hMenu, 0, (uint)ID_RESTART, Loc.T("TrayRestart"));
            NativeMethods.AppendMenu(_hMenu, 0, (uint)NativeMethods.ID_EXIT, Loc.T("TrayExit"));
        }

        // A native menu has no live text, so build it again in the new language.
        private static void OnLanguageChanged() {
            if (_hMenu == IntPtr.Zero) return;
            NativeMethods.DestroyMenu(_hMenu);
            BuildMenu();
        }

        // ── WndProc ───────────────────────────────────────────────────────────

        private static IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam) {
            if ((int)msg == WM_TASKBARCREATED && _isVisible) {
                // Explorer restarted — recreate icon
                _hIcon = IntPtr.Zero;
                CreateTrayIcon();
                return IntPtr.Zero;
            }

            switch (msg) {
                case NativeMethods.WM_TRAYICON:
                    HandleTrayIconMessage(lParam);
                    break;

                case NativeMethods.WM_COMMAND:
                    HandleMenuCommand(wParam.ToInt32() & 0xFFFF);
                    break;
            }

            return NativeMethods.DefWindowProc(hWnd, msg, wParam, lParam);
        }

        private static void HandleTrayIconMessage(IntPtr lParam) {
            switch (lParam.ToInt32()) {
                case (int)NativeMethods.WM_LBUTTONDBLCLK:
                    _onShowCallback?.Invoke();
                    break;

                case (int)NativeMethods.WM_RBUTTONUP:
                    ShowContextMenu();
                    break;
            }
        }

        private static void HandleMenuCommand(int command) {
            switch (command) {
                case NativeMethods.ID_SHOW:
                    _onShowCallback?.Invoke();
                    break;

                case NativeMethods.ID_EXIT:
                    _onExitCallback?.Invoke();
                    break;
                case ID_RESTART:
                    Restart();
                    break;
                case ID_SETTINGS:
                    ShowPage("settings");
                    break;
                case ID_EXTENSIONS:
                    ShowPage("extensions");
                    break;
                case ID_ABOUT:
                    ShowPage("about");
                    break;
            }
        }

        // Same channel as "Show": a message to the main window, which restores itself and navigates.
        private static void ShowPage(string page) {
            string pageName = page switch {
                "settings" => Loc.T("PageNameSettings"),
                "extensions" => Loc.T("PageNameExtensions"),
                "about" => Loc.T("PageNameAbout"),
                _ => page
            };
            try {
                IntPtr hwnd = NativeMethods.FindWindow(null, "App Group");
                if (hwnd != IntPtr.Zero)
                    NativeMethods.SendString(hwnd, "__SHOW_PAGE__|" + page);
                else
                    DialogService.ShowError(Loc.T("TrayPageUnavailable", pageName));
            }
            catch (Exception ex) {
                Debug.WriteLine($"Error showing page '{page}': {ex.Message}");
                DialogService.ShowError(Loc.T("TrayPageFailed", pageName, ex.Message));
            }
        }

        private static void Restart() {
            ExtensionsPage.RestartApp();
        }
        private static void ShowContextMenu() {
            if (_hMenu == IntPtr.Zero) return;

            // Re-read the theme on every right click, so switching light/dark needs no restart.
            SetPreferredAppMode(APPMODE_ALLOWDARK);
            RefreshImmersiveColorPolicyState();
            FlushMenuThemes();

            NativeMethods.GetCursorPos(out NativeMethods.POINT pt);
            NativeMethods.SetForegroundWindow(_hwnd);

            uint result = NativeMethods.TrackPopupMenu(
                _hMenu,
                NativeMethods.TPM_RETURNCMD | NativeMethods.TPM_RIGHTBUTTON,
                pt.X, pt.Y, 0, _hwnd, IntPtr.Zero);

            NativeMethods.PostMessage(_hwnd, NativeMethods.WM_NULL, IntPtr.Zero, IntPtr.Zero);

            if (result != 0)
                HandleMenuCommand((int)result);
        }
    }
}