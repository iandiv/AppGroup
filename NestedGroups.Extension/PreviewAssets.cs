#nullable enable
using Microsoft.UI.Xaml.Media.Imaging;
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.Storage.FileProperties;

namespace NestedGroups;

// What the Sub Group preview needs from the machine: the desktop wallpaper (same lookup as the host's Group tab preview)
// and the icon of each item. The extension gets item paths only, so icons are read from the paths here and cached.
internal static class PreviewAssets
{
    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SystemParametersInfoPath(uint action, uint param, StringBuilder buffer, uint winIni);
    private const uint SPI_GETDESKWALLPAPER = 0x0073;

    private static BitmapImage? _wallpaper;
    private static string? _wallpaperKey;                       // path|lastWrite|size of the loaded picture
    private static readonly SemaphoreSlim _wallpaperLock = new(1, 1);

    private static readonly Dictionary<string, BitmapImage> _icons = new(StringComparer.OrdinalIgnoreCase);
    private static readonly SemaphoreSlim _iconSem = new(4, 4);

    private static string? FindWallpaperPath()
    {
        try
        {
            var sb = new StringBuilder(520);
            if (SystemParametersInfoPath(SPI_GETDESKWALLPAPER, (uint)sb.Capacity, sb, 0))
            {
                string path = sb.ToString();
                if (!string.IsNullOrEmpty(path) && File.Exists(path)) return path;
            }
        }
        catch { }
        // Slideshow / spotlight: Windows keeps the current picture here.
        string transcoded = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            @"Microsoft\Windows\Themes\TranscodedWallpaper");
        return File.Exists(transcoded) ? transcoded : null;
    }

    // null = no picture wallpaper (solid color). Re-checked on every call; the bitmap is reloaded only when the file changed.
    public static async Task<BitmapImage?> GetWallpaperAsync()
    {
        await _wallpaperLock.WaitAsync();
        try
        {
            string? path = FindWallpaperPath();
            if (path == null) { _wallpaper = null; _wallpaperKey = null; return null; }

            var fi = new FileInfo(path);
            string key = $"{path}|{fi.LastWriteTimeUtc.Ticks}|{fi.Length}";
            if (key != _wallpaperKey || _wallpaper == null)
            {
                var bmp = new BitmapImage { DecodePixelWidth = 800 };
                using var fs = File.OpenRead(path);
                using var ras = fs.AsRandomAccessStream();   // stream load: TranscodedWallpaper has no extension
                await bmp.SetSourceAsync(ras);
                _wallpaper = bmp;
                _wallpaperKey = key;
            }
            return _wallpaper;
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"NestedGroups wallpaper: {ex.Message}"); return null; }
        finally { _wallpaperLock.Release(); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileInfoW
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
    }

    // The host's NativeMethods.SHGetFileInfo is the ANSI entry point; this one handles any path.
    [DllImport("shell32.dll", EntryPoint = "SHGetFileInfoW", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfoW(string path, uint attrs, ref ShFileInfoW info, uint size, uint flags);
    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);
    private const uint SHGFI_ICON = 0x100, SHGFI_SYSICONINDEX = 0x4000;

    private static byte[] IconToPng(IntPtr hIcon)
    {
        using var icon = System.Drawing.Icon.FromHandle(hIcon);
        using var bmp = icon.ToBitmap();
        using var ms = new MemoryStream();
        bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
        return ms.ToArray();
    }

    // The shell's 32 px icon of a path (app, folder or shortcut), as PNG bytes.
    private static byte[]? LargeIconPng(string path)
    {
        var info = new ShFileInfoW();
        if (SHGetFileInfoW(path, 0, ref info, (uint)Marshal.SizeOf<ShFileInfoW>(), SHGFI_ICON) == IntPtr.Zero || info.hIcon == IntPtr.Zero) return null;
        try { return IconToPng(info.hIcon); }
        finally { DestroyIcon(info.hIcon); }
    }

    // The same from the system image list, 48 px.
    private static byte[]? ExtraLargeIconPng(string path)
    {
        var info = new ShFileInfoW();
        if (SHGetFileInfoW(path, 0, ref info, (uint)Marshal.SizeOf<ShFileInfoW>(), SHGFI_SYSICONINDEX) == IntPtr.Zero) return null;
        var iid = new Guid("46EB5926-582E-4017-9FDF-E8998DAA0950");   // IImageList
        if (NativeMethods.SHGetImageList(0x2 /* SHIL_EXTRALARGE */, ref iid, out var list) != 0 || list == null) return null;
        IntPtr hIcon = IntPtr.Zero;
        if (list.GetIcon(info.iIcon, 1 /* ILD_TRANSPARENT */, ref hIcon) != 0 || hIcon == IntPtr.Zero) return null;
        try { return IconToPng(hIcon); }
        finally { DestroyIcon(hIcon); }
    }

    private static async Task<BitmapImage?> FromBytesAsync(byte[]? bytes)
    {
        if (bytes == null) return null;
        var bmp = new BitmapImage();
        using var ms = new MemoryStream(bytes);
        using var ras = ms.AsRandomAccessStream();
        await bmp.SetSourceAsync(ras);
        return bmp;
    }

    private static async Task<BitmapImage?> ThumbnailAsync(string path)
    {
        var bmp = new BitmapImage();
        if (Directory.Exists(path))
        {
            var folder = await StorageFolder.GetFolderFromPathAsync(path);
            using var thumb = await folder.GetThumbnailAsync(ThumbnailMode.SingleItem, 64);
            if (thumb == null) return null;
            await bmp.SetSourceAsync(thumb);
        }
        else
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            using var thumb = await file.GetThumbnailAsync(ThumbnailMode.SingleItem, 64);
            if (thumb == null) return null;
            await bmp.SetSourceAsync(thumb);
        }
        return bmp;
    }

    // iconFile = a picture to use as is (a group's icon); otherwise the shell icon of filePath (app, folder or shortcut).
    // Each way is tried in turn. Image is null when none worked; Error then says why (the preview shows it as a tooltip).
    public static async Task<(BitmapImage? Image, string? Error)> GetIconAsync(string? filePath, string? iconFile)
    {
        string? key = !string.IsNullOrEmpty(iconFile) ? iconFile : filePath;
        if (string.IsNullOrEmpty(key)) return (null, "no path");
        if (_icons.TryGetValue(key, out var hit)) return (hit, null);

        await _iconSem.WaitAsync();
        try
        {
            if (_icons.TryGetValue(key, out hit)) return (hit, null);
            var errors = new List<string>();

            async Task<BitmapImage?> Try(string what, Func<Task<BitmapImage?>> load)
            {
                try
                {
                    var b = await load();
                    if (b == null) errors.Add($"{what}: no icon");
                    return b;
                }
                catch (Exception ex) { errors.Add($"{what}: {ex.Message}"); return null; }
            }

            BitmapImage? bmp = null;
            if (!string.IsNullOrEmpty(iconFile) && File.Exists(iconFile))
                bmp = await Try("icon file", async () => await FromBytesAsync(await Task.Run(() => File.ReadAllBytes(iconFile))));
            if (bmp == null && !string.IsNullOrEmpty(filePath))
            {
                if (!File.Exists(filePath) && !Directory.Exists(filePath)) errors.Add("path not found");
                else
                {
                    // A place (This PC, Recycle Bin...): the host saved its icon next to the shortcut as Places\<Name>.png
                    if (filePath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)
                        && string.Equals(Path.GetFileName(Path.GetDirectoryName(filePath)), "Places", StringComparison.OrdinalIgnoreCase)
                        && Path.ChangeExtension(filePath, ".png") is { } placePng && File.Exists(placePng))
                        bmp = await Try("place icon", async () => await FromBytesAsync(await Task.Run(() => File.ReadAllBytes(placePng))));

                    if (bmp == null && HostIconCache.Find(filePath) is { } hostPng)
                        bmp = await Try("host icon cache", async () => await FromBytesAsync(await Task.Run(() => File.ReadAllBytes(hostPng))));

                    bmp ??= await Try("shell item icon", async () => await FromBytesAsync(await ShellIcon.GetPngAsync(filePath)));
                    bmp ??= await Try("48 px shell icon", () => FromBytesAsync(ExtraLargeIconPng(filePath)));
                    bmp ??= await Try("32 px shell icon", () => FromBytesAsync(LargeIconPng(filePath)));
                    bmp ??= await Try("thumbnail", () => ThumbnailAsync(filePath));
                }
            }

            if (bmp != null) _icons[key] = bmp;
            return (bmp, errors.Count == 0 ? null : string.Join("; ", errors));
        }
        finally { _iconSem.Release(); }
    }
}