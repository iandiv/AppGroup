#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace AppGroup;

// Finds a group's pinned taskbar button via UI Automation and returns its center in screen pixels.
// Call from a worker thread: it makes cross-process calls into explorer.exe.
internal static class TaskbarButtonLocator {
    private const int UIA_BoundingRectanglePropertyId = 30001, UIA_NamePropertyId = 30005;
    private const int TreeScope_Descendants = 4;
    private const uint MONITOR_DEFAULTTONEAREST = 2;

    public static bool TryFind(string groupName, int cursorX, int cursorY, out int x, out int y) {
        x = y = 0;
        var uia = (IUIAutomation)new CUIAutomation();
        var all = uia.CreateTrueCondition();
        IntPtr cursorMonitor = MonitorFromPoint(new PT { X = cursorX, Y = cursorY }, MONITOR_DEFAULTTONEAREST);

        double bestCx = 0, bestCy = 0;
        int bestKey = int.MaxValue;

        foreach (var hwnd in TaskbarWindows()) {
            bool haveTray = GetTrayRect(hwnd, out var trayRect);
            bool haveBar = GetWindowRect(hwnd, out var bar);
            int monitorPenalty = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST) == cursorMonitor ? 0 : 10;
            var arr = uia.ElementFromHandle(hwnd).FindAll(TreeScope_Descendants, all);
            int n = arr.Length;
            for (int i = 0; i < n; i++) {
                var el = arr.GetElement(i);
                if (el.GetCurrentPropertyValue(UIA_NamePropertyId) is not string name) continue;
                int score = Score(name, groupName);
                if (score < 0 || el.GetCurrentPropertyValue(UIA_BoundingRectanglePropertyId) is not double[] r
                    || r.Length != 4 || r[2] <= 0 || r[3] <= 0) continue;
                double cx = r[0] + r[2] / 2, cy = r[1] + r[3] / 2;
                // skip notification-area icons (for example a "Show on Tray" icon with the same name)
                if (haveTray && cx >= trayRect.Left && cx <= trayRect.Right && cy >= trayRect.Top && cy <= trayRect.Bottom) continue;
                // skip anything outside the taskbar itself (for example the button's tooltip)
                if (haveBar && (cx < bar.Left || cx >= bar.Right || cy < bar.Top || cy >= bar.Bottom)) continue;
                // the button that was actually clicked wins over same-prefix names ("Downloads" vs "Downloads (2)")
                bool hasClick = cursorX >= r[0] && cursorX < r[0] + r[2] && cursorY >= r[1] && cursorY < r[1] + r[3];
                int key = monitorPenalty + score - (hasClick ? 100 : 0);
                if (key >= bestKey) continue;
                bestKey = key; bestCx = cx; bestCy = cy;
            }
        }

        if (bestKey == int.MaxValue) return false;
        x = (int)Math.Round(bestCx);
        y = (int)Math.Round(bestCy);
        return true;
    }

    private static int Score(string name, string group) {
        name = name.Trim('\u00A0', ' ');
        if (name.Equals(group, StringComparison.OrdinalIgnoreCase)) return 0;
        if (name.StartsWith(group, StringComparison.OrdinalIgnoreCase) && !char.IsLetterOrDigit(name[group.Length])) return 1;
        return -1;
    }

    private static bool GetTrayRect(IntPtr taskbar, out RC rect) {
        rect = default;
        IntPtr tray = FindWindowEx(taskbar, IntPtr.Zero, "TrayNotifyWnd", null);
        return tray != IntPtr.Zero && GetWindowRect(tray, out rect);
    }

    private static IEnumerable<IntPtr> TaskbarWindows() {
        IntPtr main = FindWindow("Shell_TrayWnd", null);
        if (main != IntPtr.Zero) yield return main;
        IntPtr h = IntPtr.Zero;
        while ((h = FindWindowEx(IntPtr.Zero, h, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero) yield return h;
    }

    [StructLayout(LayoutKind.Sequential)] private struct RC { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct PT { public int X, Y; }

    [ComImport, Guid("ff48dba4-60ef-4201-aa87-54103eef594e")] private class CUIAutomation { }

    [ComImport, Guid("352ffba8-0973-437c-a61f-f64cafd81df9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationCondition { }

    [ComImport, Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomation {
        void CompareElements(); void CompareRuntimeIds(); void GetRootElement();
        IUIAutomationElement ElementFromHandle(IntPtr hwnd);
        void ElementFromPoint(); void GetFocusedElement(); void GetRootElementBuildCache();
        void ElementFromHandleBuildCache(); void ElementFromPointBuildCache(); void GetFocusedElementBuildCache();
        void CreateTreeWalker(); void ControlViewWalker(); void ContentViewWalker(); void RawViewWalker();
        void RawViewCondition(); void ControlViewCondition(); void ContentViewCondition(); void CreateCacheRequest();
        IUIAutomationCondition CreateTrueCondition();
    }

    [ComImport, Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationElement {
        void SetFocus(); void GetRuntimeId(); void FindFirst();
        IUIAutomationElementArray FindAll(int scope, IUIAutomationCondition condition);
        void FindFirstBuildCache(); void FindAllBuildCache(); void BuildUpdatedCache();
        [return: MarshalAs(UnmanagedType.Struct)] object GetCurrentPropertyValue(int propertyId);
    }

    [ComImport, Guid("14314595-b4bc-4055-95f2-58f2e42c9855"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationElementArray {
        int Length { get; }
        IUIAutomationElement GetElement(int index);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string cls, string? title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string? title);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RC rect);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(PT pt, uint flags);
}