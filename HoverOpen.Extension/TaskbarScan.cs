using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Accessibility;

namespace HoverOpen;

// A fresh scan for one impending taskbar click. No AutomationId or shell resolver.
internal static class TaskbarScan
{
    private const string AppButton = "Taskbar.TaskListButtonAutomationPeer";

    // Read each taskbar in one batch, as in RunningIndicator. Missing data vetoes
    // this hover. Do not retain the UI tree between hovers.
    internal static string[][] Read(IUIAutomation uia, IUIAutomationElement target, string label)
    {
        var primary = PInvoke.FindWindow("Shell_TrayWnd", null);
        if (primary.IsNull) return [];

        var cache = uia.CreateCacheRequest();
        var all = uia.CreateTrueCondition();
        try
        {
            cache.AddProperty(UIA_PROPERTY_ID.UIA_ControlTypePropertyId);
            cache.AddProperty(UIA_PROPERTY_ID.UIA_ClassNamePropertyId);
            cache.AddProperty(UIA_PROPERTY_ID.UIA_NamePropertyId);
            cache.AddProperty(UIA_PROPERTY_ID.UIA_IsOffscreenPropertyId);

            var bars = new List<string[]>();
            bool found = false;
            var handles = new HashSet<HWND>();
            foreach (string cls in new[] { "Shell_TrayWnd", "Shell_SecondaryTrayWnd" })
            {
                HWND h = HWND.Null;
                while (!(h = PInvoke.FindWindowEx(HWND.Null, h, cls, null)).IsNull)
                {
                    if (!handles.Add(h)) return [];  // Explorer changed underneath us
                    var names = ReadBar(h, uia, all, cache, target, label, ref found);
                    if (names.Length == 0) return [];
                    bars.Add(names);
                }
            }
            return found && handles.Contains(primary) ? bars.ToArray() : [];
        }
        finally
        {
            Marshal.ReleaseComObject(all);
            Marshal.ReleaseComObject(cache);
        }
    }

    private static string[] ReadBar(HWND bar, IUIAutomation uia, IUIAutomationCondition all,
        IUIAutomationCacheRequest cache, IUIAutomationElement target, string label, ref bool found)
    {
        var root = uia.ElementFromHandle(bar);
        IUIAutomationElementArray? items = null;
        try
        {
            items = root.FindAllBuildCache(TreeScope.TreeScope_Descendants, all, cache);
            var names = new List<string>();
            bool hasAppButton = false;
            int count = items.Length;
            for (int i = 0; i < count; i++)
            {
                var item = items.GetElement(i);
                try
                {
                    if (item.CachedControlType != UIA_CONTROLTYPE_ID.UIA_ButtonControlTypeId) continue;
                    string kind = TakeString(item.CachedClassName);
                    if (kind.StartsWith("SystemTray", StringComparison.OrdinalIgnoreCase)) continue;
                    if (kind.Contains("Overflow", StringComparison.OrdinalIgnoreCase) && !item.CachedIsOffscreen)
                        return []; // some app buttons may be missing

                    string name = TakeString(item.CachedName);
                    // The Windows 10 taskbar predates the Windows 11 XAML button class.
                    bool app = kind == AppButton || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);
                    hasAppButton |= app;
                    // Keep other named buttons as vetoes even if their class is unfamiliar.
                    if (app || !string.IsNullOrWhiteSpace(name)) names.Add(name);
                    if (app && name == label && uia.CompareElements(target, item))
                    {
                        if (found || item.CachedIsOffscreen) return [];
                        found = true;
                    }
                }
                finally { Marshal.ReleaseComObject(item); }
            }
            return hasAppButton ? names.ToArray() : [];
        }
        finally
        {
            if (items != null) Marshal.ReleaseComObject(items);
            Marshal.ReleaseComObject(root);
        }
    }

    private static string TakeString(BSTR value)
    {
        try { return value.ToString() ?? ""; }
        finally { PInvoke.SysFreeString(value); }
    }
}
