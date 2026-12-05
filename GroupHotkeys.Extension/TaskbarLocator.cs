#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace GroupHotkeys;

internal enum LocateTarget { Taskbar, Tray, Cursor }

/// <summary>
/// Finds a group's pinned taskbar button through UI Automation and returns its center in screen pixels.
/// Call it from a worker thread: it makes cross-process calls into explorer.exe.
/// </summary>
internal static class TaskbarLocator
{
    private const int UIA_BoundingRectanglePropertyId = 30001, UIA_NamePropertyId = 30005;
    private const int TreeScope_Descendants = 4;
    private const uint MONITOR_DEFAULTTONEAREST = 2;

    public static bool TryFind(string groupName, IReadOnlyCollection<string> allGroups, LocateTarget target, int cursorX, int cursorY, out int x, out int y)
    {
        x = y = 0;
        var uia = (IUIAutomation)new CUIAutomation();
        var all = uia.CreateTrueCondition();
        var cache = uia.CreateCacheRequest();   // fetched with the elements, so reading them needs no further calls into explorer
        cache.AddProperty(UIA_NamePropertyId);
        cache.AddProperty(UIA_BoundingRectanglePropertyId);
        IntPtr cursorMonitor = MonitorFromPoint(new HotkeyWindow.POINT { X = cursorX, Y = cursorY }, MONITOR_DEFAULTTONEAREST);

        double bestCx = 0, bestCy = 0;
        int bestKey = int.MaxValue;

        foreach (var (hwnd, isOverflow) in Windows(target))
        {
            // The notification area (tray icons, clock) sits inside the main taskbar window.
            // Taskbar target: ignore it, so a "Show on Tray" icon with the same name is not picked.
            // Tray target: accept only it (the overflow flyout is entirely tray).
            RECT trayRect = default;
            bool haveTray = !isOverflow && GetTrayRect(hwnd, out trayRect);
            if (target == LocateTarget.Tray && !isOverflow && !haveTray) continue;

            int monitorPenalty = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST) == cursorMonitor ? 0 : 10;
            var arr = uia.ElementFromHandle(hwnd).FindAllBuildCache(TreeScope_Descendants, all, cache);
            int n = arr.Length;
            for (int i = 0; i < n; i++)
            {
                var el = arr.GetElement(i);
                if (el.GetCachedPropertyValue(UIA_NamePropertyId) is not string name) continue;
                int score = Score(name, groupName, allGroups);
                if (score < 0 || el.GetCachedPropertyValue(UIA_BoundingRectanglePropertyId) is not double[] r || r.Length != 4 || r[2] <= 0 || r[3] <= 0) continue;
                double cx = r[0] + r[2] / 2, cy = r[1] + r[3] / 2;
                bool inTray = isOverflow || (haveTray && cx >= trayRect.Left && cx <= trayRect.Right && cy >= trayRect.Top && cy <= trayRect.Bottom);
                if (inTray != (target == LocateTarget.Tray)) continue;
                int key = monitorPenalty + score;
                if (key >= bestKey) continue;
                bestKey = key;
                bestCx = cx;
                bestCy = cy;
            }
        }

        if (bestKey == int.MaxValue)
        {
            // Tray target, icon not visible: it is probably in the hidden-icons flyout, which has no UI
            // while closed. Anchor to the tray area instead (the chevron is at its start).
            if (target != LocateTarget.Tray) return false;
            IntPtr main = FindWindow("Shell_TrayWnd", null);
            if (main == IntPtr.Zero || !GetTrayRect(main, out var tr)) return false;
            int half = Math.Min(tr.Right - tr.Left, tr.Bottom - tr.Top) / 2;
            x = tr.Left + half;
            y = tr.Top + half;
            return true;
        }
        x = (int)Math.Round(bestCx);
        y = (int)Math.Round(bestCy);
        return true;
    }

    /// <summary>Center of the taskbar on the cursor's monitor: a fallback that still counts as "from the taskbar".</summary>
    public static bool TryTaskbarCenter(int cursorX, int cursorY, out int x, out int y)
    {
        x = y = 0;
        IntPtr mon = MonitorFromPoint(new HotkeyWindow.POINT { X = cursorX, Y = cursorY }, MONITOR_DEFAULTTONEAREST);
        foreach (var (hwnd, _) in Windows(LocateTarget.Taskbar))
        {
            if (MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST) != mon || !GetWindowRect(hwnd, out var r)) continue;
            x = (r.Left + r.Right) / 2;
            y = (r.Top + r.Bottom) / 2;
            return true;
        }
        return false;
    }

    // 0 = exact name, 1 = name followed by a separator (for example "Group - 2 running windows"), -1 = no match.
    // A button that a longer group name also fits belongs to that group: "Apps - Copy" is not a button of "Apps".
    private static int Score(string name, string group, IReadOnlyCollection<string> allGroups)
    {
        name = name.Trim('\u00A0', ' ');
        int score = NameScore(name, group);
        if (score < 0) return -1;
        foreach (var other in allGroups)
            if (other.Length > group.Length && NameScore(name, other) >= 0) return -1;
        return score;
    }

    private static int NameScore(string name, string group)
    {
        if (name.Equals(group, StringComparison.OrdinalIgnoreCase)) return 0;
        if (name.StartsWith(group, StringComparison.OrdinalIgnoreCase) && !char.IsLetterOrDigit(name[group.Length])) return 1;
        return -1;
    }

    private static bool GetTrayRect(IntPtr taskbar, out RECT rect)
    {
        rect = default;
        IntPtr tray = FindWindowEx(taskbar, IntPtr.Zero, "TrayNotifyWnd", null);
        return tray != IntPtr.Zero && GetWindowRect(tray, out rect);
    }

    private static IEnumerable<(IntPtr Hwnd, bool IsOverflow)> Windows(LocateTarget target)
    {
        IntPtr main = FindWindow("Shell_TrayWnd", null);
        if (main != IntPtr.Zero) yield return (main, false);
        if (target == LocateTarget.Tray)
        {
            // The hidden-icons flyout is its own window: Windows 10 and Windows 11. It only has content while open.
            foreach (var cls in new[] { "NotifyIconOverflowWindow", "TopLevelWindowForOverflowXamlIsland" })
            {
                IntPtr o = FindWindow(cls, null);
                if (o != IntPtr.Zero) yield return (o, true);
            }
            yield break;
        }
        IntPtr h = IntPtr.Zero;
        while ((h = FindWindowEx(IntPtr.Zero, h, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero) yield return (h, false);
    }

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }

    // ── COM: only the slots we call are named; the others keep the vtable order. ──

    [ComImport, Guid("ff48dba4-60ef-4201-aa87-54103eef594e")] private class CUIAutomation { }

    [ComImport, Guid("352ffba8-0973-437c-a61f-f64cafd81df9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationCondition { }

    [ComImport, Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomation
    {
        void CompareElements(); void CompareRuntimeIds(); void GetRootElement();                     // 3-5
        IUIAutomationElement ElementFromHandle(IntPtr hwnd);                                          // 6
        void ElementFromPoint(); void GetFocusedElement(); void GetRootElementBuildCache();           // 7-9
        void ElementFromHandleBuildCache(); void ElementFromPointBuildCache(); void GetFocusedElementBuildCache(); // 10-12
        void CreateTreeWalker(); void ControlViewWalker(); void ContentViewWalker(); void RawViewWalker();         // 13-16
        void RawViewCondition(); void ControlViewCondition(); void ContentViewCondition();                           // 17-19
        IUIAutomationCacheRequest CreateCacheRequest();                                               // 20
        IUIAutomationCondition CreateTrueCondition();                                                 // 21
    }

    [ComImport, Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationElement
    {
        void SetFocus(); void GetRuntimeId(); void FindFirst(); void FindAll();                       // 3-6
        void FindFirstBuildCache();                                                                   // 7
        IUIAutomationElementArray FindAllBuildCache(int scope, IUIAutomationCondition condition, IUIAutomationCacheRequest cacheRequest); // 8
        void BuildUpdatedCache(); void GetCurrentPropertyValue(); void GetCurrentPropertyValueEx();   // 9-11
        [return: MarshalAs(UnmanagedType.Struct)] object GetCachedPropertyValue(int propertyId);      // 12
    }

    [ComImport, Guid("b32a92b5-bc25-4078-9c08-d7ee95c48e03"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationCacheRequest
    {
        void AddProperty(int propertyId);                                                             // 3
    }

    [ComImport, Guid("14314595-b4bc-4055-95f2-58f2e42c9855"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationElementArray
    {
        int Length { get; }                                                                           // 3
        IUIAutomationElement GetElement(int index);                                                   // 4
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string cls, string? title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string? title);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(HotkeyWindow.POINT pt, uint flags);
}