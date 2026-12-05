#nullable enable
using Microsoft.UI.Xaml.Media.Imaging;
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace FolderPopup;

// What the Folder tab preview needs from the machine: the desktop wallpaper (same lookup as the host's Group tab preview),
// the first items of a folder and their icons (through the extension's own IconCache).
internal static class PreviewAssets
{
    internal sealed record PreviewEntry(string Name, string? Path, bool IsFolder, DateTime Modified);

    // The preview shows this many items of the folder.
    public const int PreviewCount = 6;

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SystemParametersInfoPath(uint action, uint param, StringBuilder buffer, uint winIni);
    private const uint SPI_GETDESKWALLPAPER = 0x0073;

    private static BitmapImage? _wallpaper;
    private static string? _wallpaperKey;                       // path|lastWrite|size of the loaded picture
    private static readonly SemaphoreSlim _wallpaperLock = new(1, 1);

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
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"FolderPopup wallpaper: {ex.Message}"); return null; }
        finally { _wallpaperLock.Release(); }
    }
    private static string FolderName(string path)
    {
        string name = path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)
            ? Path.GetFileNameWithoutExtension(path) : Path.GetFileName(path);
        return string.IsNullOrEmpty(name) ? path : name;
    }

    // The items of a folder (files and folders, as the popup lists them), unsorted. The preview sorts them with the look's sort
    // order and keeps the first PreviewCount. Capped so a huge folder cannot stall the dialog. Empty when the folder cannot be read.
    public static Task<List<PreviewEntry>> ListAsync(string folder) => Task.Run(() =>
    {
        var list = new List<PreviewEntry>();

        string? sp = ShellSpace.IsParsing(folder) ? folder : ShellSpace.Resolve(folder);
        if (sp != null)
        {
            if (ShellSpace.List(sp) is { } r)
                foreach (var c in r.Items) list.Add(new PreviewEntry(c.Name, c.FullPath, c.IsFolder, c.Modified));
            return list;
        }
        try
        {
            foreach (var info in new DirectoryInfo(folder).EnumerateFileSystemInfos())
            {
                bool dir = (info.Attributes & FileAttributes.Directory) != 0;
                list.Add(new PreviewEntry(info.Name, info.FullName, dir, info.LastWriteTime));
                if (list.Count >= 3000) break;
            }
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"FolderPopup preview list: {ex.Message}"); }
        return list;
    });

    private static readonly Dictionary<string, BitmapImage> _icons = new(StringComparer.OrdinalIgnoreCase);
    private static readonly SemaphoreSlim _iconSem = new(3, 3);   // six items at once made IconCache's 2 s extraction time out

    private static async Task<BitmapImage?> FromBytesAsync(byte[]? bytes)
    {
        if (bytes == null) return null;
        var bmp = new BitmapImage();
        using var ms = new MemoryStream(bytes);
        using var ras = ms.AsRandomAccessStream();
        await bmp.SetSourceAsync(ras);
        return bmp;
    }

    // The icon of one item: through IconCache (the same icon the popup draws), else the shell's own icon for the path.
    // Null only when both fail: the preview keeps its placeholder then. Found icons are kept, so redrawing the preview does not reload them.
    // Call from the UI thread: the bitmap is created here.
    public static async Task<BitmapImage?> GetIconAsync(string? path, bool isFolder)
    {
        if (string.IsNullOrEmpty(path)) return null;
        string key = (isFolder ? "d|" : "f|") + path;
        if (_icons.TryGetValue(key, out var hit)) return hit;

        await _iconSem.WaitAsync();
        try
        {
            if (_icons.TryGetValue(key, out hit)) return hit;
            BitmapImage? bmp = null;
            try
            {
                string? png = isFolder ? await IconCache.GetFolderIconPathAsync(path) : await IconCache.GetIconPathAsync(path);
                if (!string.IsNullOrEmpty(png)) bmp = await IconCache.LoadImageFromPathAsync(png);
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"FolderPopup preview icon (cache): {ex.Message}"); }

            if (bmp == null)
            {
                try { bmp = await FromBytesAsync(await ShellIcon.GetPngAsync(path)); }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"FolderPopup preview icon (shell): {ex.Message}"); }
            }
            if (bmp != null) _icons[key] = bmp;
            return bmp;
        }
        finally { _iconSem.Release(); }
    }
}