#nullable enable
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace GroupHotkeys;

/// <summary>
/// A message-only window that owns the RegisterHotKey registrations. Create it, register, and unregister on the UI thread.
/// <see cref="Close"/> is the one member that is safe from any thread.
/// </summary>
internal sealed class HotkeyWindow
{
    private delegate IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    private const string ClassName = "AppGroup.GroupHotkeys.Window";
    private const uint WM_HOTKEY = 0x0312, WM_APP_CLOSE = 0x8001, MOD_NOREPEAT = 0x4000;
    private static readonly IntPtr HWND_MESSAGE = new(-3);

    private static readonly WndProc s_proc = Proc;          // static: the delegate must outlive every window
    private static readonly Dictionary<IntPtr, HotkeyWindow> s_windows = new();
    private static bool s_classRegistered;

    private readonly Action<string> _onHotkey;
    private readonly Dictionary<int, string> _ids = new();
    private readonly uint _thread = GetCurrentThreadId();
    private volatile IntPtr _hwnd;
    private int _next = 1;

    public HotkeyWindow(Action<string> onHotkey)
    {
        _onHotkey = onHotkey;
        IntPtr inst = GetModuleHandle(null);
        if (!s_classRegistered)
        {
            var wc = new WNDCLASSEX { cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(), lpfnWndProc = s_proc, hInstance = inst, lpszClassName = ClassName };
            if (RegisterClassEx(ref wc) == 0 && Marshal.GetLastWin32Error() != 1410 /* already exists */) throw new Win32Exception();
            s_classRegistered = true;
        }
        IntPtr h = CreateWindowEx(0, ClassName, "", 0, 0, 0, 0, 0, HWND_MESSAGE, IntPtr.Zero, inst, IntPtr.Zero);
        if (h == IntPtr.Zero) throw new Win32Exception();
        s_windows[h] = this;
        _hwnd = h;
    }

    /// <summary>False when another app already owns the combination.</summary>
    public bool Register(string groupName, HotkeySpec spec)
    {
        int id = _next++;
        if (!RegisterHotKey(_hwnd, id, spec.Mods | MOD_NOREPEAT, spec.Vk)) return false;
        _ids[id] = groupName;
        return true;
    }

    public void UnregisterAll()
    {
        foreach (var id in _ids.Keys) UnregisterHotKey(_hwnd, id);
        _ids.Clear();
    }

    /// <summary>Safe from any thread: UnregisterHotKey must run on the creating thread, so other threads post a message.</summary>
    public void Close()
    {
        IntPtr h = _hwnd;
        if (h == IntPtr.Zero) return;
        if (GetCurrentThreadId() == _thread) Destroy();
        else PostMessage(h, WM_APP_CLOSE, IntPtr.Zero, IntPtr.Zero);
    }

    private void Destroy()
    {
        IntPtr h = _hwnd;
        if (h == IntPtr.Zero) return;
        UnregisterAll();
        s_windows.Remove(h);
        _hwnd = IntPtr.Zero;
        DestroyWindow(h);
    }

    private static IntPtr Proc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (s_windows.TryGetValue(hwnd, out var w))
            {
                if (msg == WM_HOTKEY)
                {
                    if (w._ids.TryGetValue((int)wParam, out var name)) w._onHotkey(name);
                    return IntPtr.Zero;
                }
                if (msg == WM_APP_CLOSE) { w.Destroy(); return IntPtr.Zero; }
            }
        }
        catch (Exception ex) { Debug.WriteLine($"GroupHotkeys window: {ex.Message}"); }   // never throw into native code
        return DefWindowProc(hwnd, msg, wParam, lParam);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public uint cbSize, style;
        public WndProc lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground;
        public string? lpszMenuName, lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern ushort RegisterClassEx(ref WNDCLASSEX wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(uint exStyle, string cls, string name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr DefWindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint mods, uint vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
}
