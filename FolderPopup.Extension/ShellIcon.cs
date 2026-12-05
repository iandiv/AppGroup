#nullable enable
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace FolderPopup;

// The icon Explorer shows for a path, through IShellItemImageFactory, as PNG bytes.
// Why: SHGetFileInfo returns a generic icon for some items (shortcuts to Store apps and folders, special folders, .cpl files),
// and a failed extraction left the preview with a placeholder glyph. The shell item API resolves all of these the way Explorer does.
// A shortcut is resolved to its target first, so the icon has no shortcut arrow (like the icons the host draws).
internal static class ShellIcon
{
    private const int SIIGBF_BIGGERSIZEOK = 0x1, SIIGBF_ICONONLY = 0x4;
    private static readonly Guid IidImageFactory = new("BCC18B79-BA16-442F-80C4-8A59C30C463B");

    [StructLayout(LayoutKind.Sequential)] private struct SIZE { public int cx, cy; }

    [ComImport, Guid("BCC18B79-BA16-442F-80C4-8A59C30C463B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr phbm);
    }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IShellLinkW
    {
        void GetPath([MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int cch, IntPtr pfd, uint flags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
        void GetArguments([MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
        void GetHotkey(out ushort hotkey);
        void SetHotkey(ushort hotkey);
        void GetShowCmd(out int showCmd);
        void SetShowCmd(int showCmd);
        void GetIconLocation([MarshalAs(UnmanagedType.LPWStr)] StringBuilder iconPath, int cch, out int icon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string iconPath, int icon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pathRel, uint reserved);
        void Resolve(IntPtr hwnd, uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")] internal class ShellLinkCoClass { }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr pbc, ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory ppv);
    [DllImport("shell32.dll", PreserveSig = true)]
    private static extern int SHCreateItemFromIDList(IntPtr pidl, ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory ppv);
    [DllImport("ole32.dll")] private static extern void CoTaskMemFree(IntPtr p);

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAP { public int bmType, bmWidth, bmHeight, bmWidthBytes; public ushort bmPlanes, bmBitsPixel; public IntPtr bmBits; }
    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize; public int biWidth, biHeight; public ushort biPlanes, biBitCount;
        public uint biCompression, biSizeImage; public int biXPelsPerMeter, biYPelsPerMeter; public uint biClrUsed, biClrImportant;
    }
    [DllImport("gdi32.dll", EntryPoint = "GetObjectW")] private static extern int GetObject(IntPtr h, int cb, out BITMAP bm);
    [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr hdc, IntPtr hbm, uint start, uint lines, byte[]? bits, ref BITMAPINFOHEADER bi, uint usage);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr o);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);

    // null = the shell had no icon, or the item is a shortcut with an icon of its own (the caller's other ways read that one).
    public static Task<byte[]?> GetPngAsync(string path, int size = 64, byte[]? pidl = null)
    {
        var tcs = new TaskCompletionSource<byte[]?>();
        var t = new Thread(() =>
        {
            try { tcs.SetResult(Get(path, size, pidl)); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"ShellIcon '{path}': {ex.Message}"); tcs.SetResult(null); }
        })
        { IsBackground = true };
        t.SetApartmentState(ApartmentState.STA);   // shell handlers expect an STA
        t.Start();
        return tcs.Task;
    }

    // The item bound from its PIDL (what the listing gave us), not from a parsing name the shell may not resolve again.
    private static byte[]? FromPidl(byte[] pidl, int size)
    {
        IntPtr p = Marshal.AllocCoTaskMem(pidl.Length);
        IShellItemImageFactory? factory = null;
        try
        {
            Marshal.Copy(pidl, 0, p, pidl.Length);
            var iid = IidImageFactory;
            if (SHCreateItemFromIDList(p, ref iid, out factory) != 0 || factory == null) return null;
            return Render(factory, size);
        }
        finally
        {
            if (factory != null) Marshal.ReleaseComObject(factory);
            Marshal.FreeCoTaskMem(p);
        }
    }

    // Icon only first; some items (Fonts...) have no icon-only image but do answer without that flag.
    private static byte[]? Render(IShellItemImageFactory factory, int size)
    {
        foreach (int flags in new[] { SIIGBF_ICONONLY | SIIGBF_BIGGERSIZEOK, SIIGBF_BIGGERSIZEOK })
        {
            if (factory.GetImage(new SIZE { cx = size, cy = size }, flags, out IntPtr hbm) != 0 || hbm == IntPtr.Zero) continue;
            try { var png = ToPng(hbm); if (png != null) return png; }
            finally { DeleteObject(hbm); }
        }
        return null;
    }

    private static byte[]? Get(string path, int size, byte[]? itemPidl = null)
    {
        if (itemPidl is { Length: > 0 } && FromPidl(itemPidl, size) is { } fromPidl) return fromPidl;
        if (string.IsNullOrEmpty(path)) return null;
        IShellItemImageFactory? factory = null;
        try
        {
            if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && File.Exists(path))
            {
                var link = (IShellLinkW)new ShellLinkCoClass();
                try
                {
                    ((System.Runtime.InteropServices.ComTypes.IPersistFile)link).Load(path, 0);
                    var sb = new StringBuilder(520);
                    link.GetIconLocation(sb, sb.Capacity, out _);
                    if (sb.Length > 0) return null;   // the shortcut has an icon of its own: the shell icon of the .lnk is that one

                    link.GetIDList(out IntPtr pidl);
                    if (pidl != IntPtr.Zero)
                    {
                        try { var iid = IidImageFactory; SHCreateItemFromIDList(pidl, ref iid, out factory); }
                        finally { CoTaskMemFree(pidl); }
                    }
                }
                finally { Marshal.ReleaseComObject(link); }
            }
            else
            {
                var iid = IidImageFactory;
                SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out factory);
            }
            if (factory == null) return null;

            return Render(factory, size);
        }
        finally { if (factory != null) Marshal.ReleaseComObject(factory); }
    }

    // The HBITMAP is 32 bit with premultiplied alpha: read it top-down, undo the premultiplication, save as PNG.
    private static byte[]? ToPng(IntPtr hbm)
    {
        if (GetObject(hbm, Marshal.SizeOf<BITMAP>(), out BITMAP bm) == 0 || bm.bmWidth <= 0 || bm.bmHeight <= 0) return null;
        int w = bm.bmWidth, h = bm.bmHeight;
        var bi = new BITMAPINFOHEADER { biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
        var px = new byte[w * h * 4];
        IntPtr dc = GetDC(IntPtr.Zero);
        try { if (GetDIBits(dc, hbm, 0, (uint)h, px, ref bi, 0) == 0) return null; }
        finally { ReleaseDC(IntPtr.Zero, dc); }

        bool anyAlpha = false, anyColor = false;
        for (int i = 0; i < px.Length; i += 4)
        {
            if (px[i + 3] != 0) anyAlpha = true;
            if ((px[i] | px[i + 1] | px[i + 2]) != 0) anyColor = true;
        }
        if (!anyAlpha && !anyColor) return null;   // empty image
        for (int i = 0; i < px.Length; i += 4)
        {
            byte a = px[i + 3];
            if (!anyAlpha) px[i + 3] = 255;   // an icon without alpha data: opaque where it has color
            else if (a > 0 && a < 255)
            {
                px[i] = (byte)Math.Min(255, px[i] * 255 / a);
                px[i + 1] = (byte)Math.Min(255, px[i + 1] * 255 / a);
                px[i + 2] = (byte)Math.Min(255, px[i + 2] * 255 / a);
            }
        }

        using var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (int y = 0; y < h; y++)
                Marshal.Copy(px, y * w * 4, IntPtr.Add(data.Scan0, y * data.Stride), w * 4);
        }
        finally { bmp.UnlockBits(data); }
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return ms.ToArray();
    }
}