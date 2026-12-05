#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace NestedGroups;

// Reads the host's own icon cache (icon_cache.json in the host's data folder, written by AppGroup.IconCache) so the preview shows
// the very icon the host extracted for an item: Store apps (package logo), shortcuts with their own icon, folders, .cpl, ...
// Entries are keyed like the host's IconCache does: "<path>|<last write ticks>|<size>" for a file, "<path>|<last write ticks>" for a folder.
// The host does not tell the extension where its data folder is, so it is found from the group icons the host reports
// (Groups\<name>\<name>\<icon>.ico sits inside it): the first folder above one of them that holds icon_cache.json.
internal static class HostIconCache
{
    private static string? _file;
    private static DateTime _stamp;
    private static Dictionary<string, string> _map = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object _lock = new();

    // Called with every GroupsChanged. A found location is kept.
    public static void Locate(IEnumerable<string?> hints)
    {
        lock (_lock)
        {
            if (_file != null && File.Exists(_file)) return;
            foreach (var hint in hints)
            {
                if (string.IsNullOrEmpty(hint)) continue;
                try
                {
                    string? dir = Path.GetDirectoryName(hint);
                    for (int i = 0; i < 6 && !string.IsNullOrEmpty(dir); i++, dir = Path.GetDirectoryName(dir))
                    {
                        string candidate = Path.Combine(dir, "icon_cache.json");
                        if (File.Exists(candidate)) { _file = candidate; _stamp = DateTime.MinValue; return; }
                    }
                }
                catch { }
            }
        }
    }

    private static void Reload()
    {
        if (_file == null) return;
        try
        {
            var stamp = File.GetLastWriteTimeUtc(_file);
            if (stamp == _stamp) return;
            using var fs = new FileStream(_file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);   // the host may be writing it
            var raw = JsonSerializer.Deserialize<Dictionary<string, string>>(fs);
            _map = raw != null ? new Dictionary<string, string>(raw, StringComparer.OrdinalIgnoreCase) : new(StringComparer.OrdinalIgnoreCase);
            _stamp = stamp;
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"NestedGroups host icon cache: {ex.Message}"); }
    }

    // The PNG the host extracted for this item, or null (not cached yet, or the cache was not found).
    public static string? Find(string path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        lock (_lock)
        {
            if (_file == null) return null;
            Reload();
            try
            {
                string key;
                if (Directory.Exists(path)) key = $"{path}|{new DirectoryInfo(path).LastWriteTimeUtc.Ticks}";
                else if (File.Exists(path)) { var fi = new FileInfo(path); key = $"{path}|{fi.LastWriteTimeUtc.Ticks}|{fi.Length}"; }
                else return null;
                return _map.TryGetValue(key, out var png) && !string.IsNullOrEmpty(png) && File.Exists(png) ? png : null;
            }
            catch { return null; }
        }
    }
}
