using Microsoft.UI.Xaml;
using System;
using System.Runtime.InteropServices;
using WinRT.Interop;

namespace AppGroup {
    // Mica drawn by Windows, so it keeps up while the window is resized.
    // Below Windows 11 22H2 the window keeps the backdrop it already has.
    internal static class NativeMica {
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
        private const int DWMSBT_MAINWINDOW = 2;   // Mica

        [StructLayout(LayoutKind.Sequential)]
        private struct MARGINS { public int Left, Right, Top, Bottom; }

        [DllImport("dwmapi.dll")]
        private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS margins);

        public static void Apply(Window window, FrameworkElement root) {
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621)) return;

            var hwnd = WindowNative.GetWindowHandle(window);
            int type = DWMSBT_MAINWINDOW;
            if (NativeMethods.DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref type, sizeof(int)) != 0) return;

            window.SystemBackdrop = new WinUIEx.TransparentTintBackdrop();

            void Refresh() {
                int dark = root.ActualTheme != ElementTheme.Light ? 1 : 0;
                NativeMethods.DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
                var margins = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
                DwmExtendFrameIntoClientArea(hwnd, ref margins);
            }
            Refresh();
            root.ActualThemeChanged += (_, _) => Refresh();
            // TransparentTintBackdrop resets the margins when it connects, so set them again afterwards.
            window.Activated += (_, _) => window.DispatcherQueue.TryEnqueue(Refresh);
        }
    }
}