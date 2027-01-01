using Microsoft.UI.Xaml;
using System;
using System.Runtime.InteropServices;

namespace FolderPopup
{
    // Same backdrop as AppGroup's main popup: acrylic drawn by Windows.
    // The window's XAML must keep TransparentTintBackdrop.
    internal static class DwmAcrylic
    {
        public static void Attach(Window window, FrameworkElement root)
        {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
            SetWindowSubclass(hwnd, _eraseProc, (UIntPtr)0xACu, IntPtr.Zero);
            Apply(hwnd, root);
            root.Loaded += (_, _) => Apply(hwnd, root);
            root.ActualThemeChanged += (_, _) => Apply(hwnd, root);
        }

        private static void Apply(IntPtr hwnd, FrameworkElement root)
        {
            var accent = new AccentPolicy
            {
                State = 4,   // ACCENT_ENABLE_ACRYLICBLURBEHIND
                Flags = 2,
                GradientColor = root.ActualTheme != ElementTheme.Light ? 0xE6202020u : 0xE6F3F3F3u   // AABBGGRR
            };
            var data = new CompositionAttributeData { Attribute = 19 /* WCA_ACCENT_POLICY */, Size = Marshal.SizeOf<AccentPolicy>() };
            data.Data = Marshal.AllocHGlobal(data.Size);
            Marshal.StructureToPtr(accent, data.Data, false);
            SetWindowCompositionAttribute(hwnd, ref data);
            Marshal.FreeHGlobal(data.Data);
        }

        // A window filled while hidden can show a light strip at the top until it is resized: resize 1px and back
        // (same as PopupWindow.RefreshFrame).
        public static void Refresh(IntPtr hwnd)
        {
            if (!GetWindowRect(hwnd, out var r)) return;
            int width = r.Right - r.Left, height = r.Bottom - r.Top;
            const uint flags = 0x0002 | 0x0004 | 0x0010;   // NOMOVE | NOZORDER | NOACTIVATE
            SetWindowPos(hwnd, IntPtr.Zero, 0, 0, width, height + 1, flags);
            SetWindowPos(hwnd, IntPtr.Zero, 0, 0, width, height, flags);
        }

        // GDI black has zero alpha, so the acrylic shows through it
        private static readonly SubclassProc _eraseProc = (hWnd, msg, wParam, lParam, id, refData) =>
        {
            if (msg != 0x0014 /* WM_ERASEBKGND */) return DefSubclassProc(hWnd, msg, wParam, lParam);
            if (GetClientRect(hWnd, out var rect))
                FillRect(wParam, ref rect, GetStockObject(4 /* BLACK_BRUSH */));
            return (IntPtr)1;
        };

        private delegate IntPtr SubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, IntPtr refData);

        [StructLayout(LayoutKind.Sequential)]
        private struct AccentPolicy { public int State; public int Flags; public uint GradientColor; public int AnimationId; }
        [StructLayout(LayoutKind.Sequential)]
        private struct CompositionAttributeData { public int Attribute; public IntPtr Data; public int Size; }
        [StructLayout(LayoutKind.Sequential)]
        private struct Rect { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll")] private static extern int SetWindowCompositionAttribute(IntPtr hWnd, ref CompositionAttributeData data);
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hWnd, out Rect rect);
        [DllImport("user32.dll")] private static extern int FillRect(IntPtr hdc, ref Rect rect, IntPtr brush);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out Rect rect);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("gdi32.dll")] private static extern IntPtr GetStockObject(int index);
        [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(IntPtr hWnd, SubclassProc proc, UIntPtr id, IntPtr refData);
        [DllImport("comctl32.dll")] private static extern IntPtr DefSubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    }
}
