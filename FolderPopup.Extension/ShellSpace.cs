#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace FolderPopup;

// A shell space is a .lnk whose target is a virtual shell folder (This PC, Control Panel, Network, Recycle Bin).
// Resolve() gives its parsing name ("::{CLSID}"); List() reads its children.
internal static class ShellSpace
{
    internal sealed record Child(string Name, string FullPath, bool IsFolder, DateTime Modified, byte[]? Pidl = null);

    private static readonly ConcurrentDictionary<string, string?> _parsing = new(StringComparer.OrdinalIgnoreCase);
    // Virtual item -> "opens and has children" (see List). Probing is slow-ish, so it is done once per item.
    private static readonly ConcurrentDictionary<string, bool> _probe = new(StringComparer.OrdinalIgnoreCase);

    [DllImport("shell32.dll")] private static extern int SHGetNameFromIDList(IntPtr pidl, uint sigdn, out IntPtr name);
    [DllImport("ole32.dll")] private static extern void CoTaskMemFree(IntPtr p);
    private const uint SIGDN_DESKTOPABSOLUTEPARSING = 0x80028000;

    public static bool IsParsing(string p) => p.StartsWith("::");

    // The absolute PIDL of a Shell.Application item. Some virtual items (installed programs, Fonts...) have a parsing name the
    // shell cannot bind again, so an icon asked by that name is empty; the PIDL always binds, it is what Explorer uses.
    [ComImport, Guid("B3A4B685-B685-4805-99D9-5DEAD2873236"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IParentAndItem
    {
        void SetParentAndItem(IntPtr pidlParent, IntPtr psf, IntPtr pidlChild);
        void GetParentAndItem(out IntPtr pidlParent, out IntPtr psf, out IntPtr pidlChild);
    }
    [DllImport("shell32.dll")] private static extern IntPtr ILCombine(IntPtr a, IntPtr b);
    [DllImport("shell32.dll")] private static extern uint ILGetSize(IntPtr pidl);
    [DllImport("shell32.dll")] private static extern void ILFree(IntPtr pidl);

    private static byte[]? TryGetPidl(object item)
    {
        IntPtr parent = IntPtr.Zero, sf = IntPtr.Zero, child = IntPtr.Zero, abs = IntPtr.Zero;
        try
        {
            if (item is not IParentAndItem pi) return null;
            pi.GetParentAndItem(out parent, out sf, out child);
            if (parent == IntPtr.Zero || child == IntPtr.Zero) return null;
            abs = ILCombine(parent, child);
            if (abs == IntPtr.Zero) return null;
            int n = (int)ILGetSize(abs);
            if (n <= 0) return null;
            var bytes = new byte[n];
            Marshal.Copy(abs, bytes, 0, n);
            return bytes;
        }
        catch { return null; }
        finally
        {
            if (abs != IntPtr.Zero) ILFree(abs);
            if (parent != IntPtr.Zero) ILFree(parent);
            if (child != IntPtr.Zero) ILFree(child);
            if (sf != IntPtr.Zero) Marshal.Release(sf);
        }
    }

    // Runs on an STA thread (shell COM), gives up after the timeout (Network can hang).
    private static T? OnSta<T>(Func<T?> f, int ms = 10000)
    {
        T? r = default;
        var t = new Thread(() => { try { r = f(); } catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"ShellSpace: {ex.Message}"); } }) { IsBackground = true };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return t.Join(ms) ? r : default;
    }

    // The parsing name a .lnk points to, or null when it is not a link to a virtual shell folder.
    public static string? Resolve(string lnk)
    {
        if (!lnk.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return null;
        return _parsing.GetOrAdd(lnk, k => OnSta(() =>
        {
            if (!File.Exists(k)) return null;
            var link = (ShellIcon.IShellLinkW)new ShellIcon.ShellLinkCoClass();
            try
            {
                ((System.Runtime.InteropServices.ComTypes.IPersistFile)link).Load(k, 0);
                link.GetIDList(out IntPtr pidl);
                if (pidl == IntPtr.Zero) return null;
                try
                {
                    if (SHGetNameFromIDList(pidl, SIGDN_DESKTOPABSOLUTEPARSING, out IntPtr s) != 0) return null;
                    try { var n = Marshal.PtrToStringUni(s); return n != null && IsParsing(n) ? n : null; }
                    finally { CoTaskMemFree(s); }
                }
                finally { CoTaskMemFree(pidl); }
            }
            finally { Marshal.ReleaseComObject(link); }
        }, 3000));
    }

    public static bool Is(string path) => Resolve(path) != null;

    // Children of a virtual shell folder. Null when it cannot be read.
    // Children of a virtual shell folder. Null when it cannot be read.
    public static (string Title, List<Child> Items)? List(string parsing) => OnSta<(string, List<Child>)?>(() =>
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
        dynamic folder = shell.NameSpace(parsing);
        if (folder == null) return null;

        var list = new List<Child>();
        var items = folder.Items();
        int count = items.Count;
        var total = System.Diagnostics.Stopwatch.StartNew();
        var probeClock = new System.Diagnostics.Stopwatch();   // counts probing time only
        for (int i = 0; i < count; i++)
        {
            dynamic item = items.Item(i);
            string name = item.Name, path = item.Path;
            if (string.IsNullOrWhiteSpace(name)) continue;   // nameless entries (hidden Control Panel items) show as blank rows
            bool real = !IsParsing(path) && (Directory.Exists(path) || File.Exists(path));
            bool isFolder = real ? Directory.Exists(path) : (bool)item.IsFolder;

            // Windows' own flag is not reliable for virtual items: Control Panel flags nearly every entry as a folder, applets
            // included (AutoPlay opens empty). A virtual item counts as a folder only when it opens and has children.
            // Cached results are always used. New probes stop after 500 ms per listing; the rest keep Windows' flag
            // and are probed the next time.
            if (!real && IsParsing(path))
            {
                if (_probe.TryGetValue(path, out bool opens))
                    isFolder = opens;
                else if (probeClock.ElapsedMilliseconds < 500)
                {
                    probeClock.Start();
                    try { dynamic sub = shell.NameSpace(path); opens = sub != null && (int)sub.Items().Count > 0; }
                    catch { opens = false; }
                    probeClock.Stop();
                    _probe[path] = opens;
                    isFolder = opens;
                }
            }
            DateTime mod = real ? (isFolder ? Directory.GetLastWriteTime(path) : File.GetLastWriteTime(path)) : DateTime.MinValue;
            // Any item that is not a real file or folder, whatever its Path looks like: the entries of Programs and Features
            // have no "::" parsing name at all, the PIDL is the only way to their icon.
            byte[]? pidl = !real ? TryGetPidl((object)item) : null;
            list.Add(new Child(name, path, isFolder, mod, pidl));
        }
        System.Diagnostics.Debug.WriteLine($"[Shell] {count} items, total {total.ElapsedMilliseconds} ms, probing {probeClock.ElapsedMilliseconds} ms");
        return ((string)folder.Title, list);
    });



}