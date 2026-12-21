#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;

namespace NotificationBadges;

internal sealed record GroupSnapshot(string Name, IReadOnlyList<string> Items);

internal static class BadgeLog
{
    private static readonly object Lock = new();

    public static string DataDir
    {
        get
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AppGroup.NotificationBadges");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static void Write(string msg)
    {
        Debug.WriteLine("[Badges] " + msg);
        try
        {
            lock (Lock)
            {
                string path = Path.Combine(DataDir, "badges.log");
                var fi = new FileInfo(path);
                if (fi.Exists && fi.Length > 256 * 1024) File.Move(path, path + ".old", true);
                File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {msg}{Environment.NewLine}");
            }
        }
        catch { }
    }
}

/// <summary>
/// Works out how many notifications each app (and each group) has.
///
/// Signals (all read-only):
///  1. Windows notification store (wpndatabase.db): toasts in Action Center that arrived after the app was last
///     focused or launched, plus app badge counts.
///  2. Window titles of the app's processes (including hidden / tray windows), e.g. "(3) Discord" or "3 new items".
///
/// One instance per run: <see cref="Start"/> creates the worker, <see cref="Stop"/> ends it and removes the overlay.
/// </summary>
internal sealed class BadgeEngine
{
    // ---------------- public surface (any thread) ----------------

    public int GetCountForItem(string itemPath)
    {
        if (string.IsNullOrEmpty(itemPath)) return 0;
        return _itemCounts.TryGetValue(itemPath, out int c) ? c : 0;
    }

    public void SetGroups(IReadOnlyList<GroupSnapshot> groups)
    {
        _groups = groups;
        _groupsChanged = true;
        _wake.Set();
    }

    public void SetOptions(bool taskbarBadges, bool popupDots)
    {
        _taskbarBadges = taskbarBadges;
        _popupDots = popupDots;
        _wake.Set();
    }

    public void MarkItemSeen(string itemPath)
    {
        if (string.IsNullOrEmpty(itemPath)) return;
        lock (_pendingSeenLock) _pendingSeenItems.Add(itemPath);
        _wake.Set();
    }

    public void Start()
    {
        if (_thread != null) return;
        _thread = new Thread(WorkerLoop) { IsBackground = true, Name = "NotificationBadges" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    /// <summary>Stops the worker and removes the overlay badges. Safe to call more than once, from any thread.</summary>
    public void Stop()
    {
        var t = _thread;
        if (t == null) return;
        _thread = null;
        _stop.Set();
        _wake.Set();
        if (!t.Join(3000)) BadgeLog.Write("Worker did not exit in time");
    }

    // ---------------- state ----------------

    private Thread? _thread;
    private readonly ManualResetEventSlim _stop = new(false);
    private readonly AutoResetEvent _wake = new(false);
    private Mutex? _instanceMutex;                       // created, owned and released on the worker thread

    private volatile IReadOnlyList<GroupSnapshot> _groups = Array.Empty<GroupSnapshot>();
    private volatile bool _groupsChanged = true;
    private volatile bool _taskbarBadges = true;
    private volatile bool _popupDots = true;
    private volatile Dictionary<string, int> _itemCounts = new(StringComparer.OrdinalIgnoreCase);

    private readonly object _pendingSeenLock = new();
    private readonly HashSet<string> _pendingSeenItems = new(StringComparer.OrdinalIgnoreCase);

    private const int PollMs = 2500;
    private static string SeenPath => Path.Combine(BadgeLog.DataDir, "seen.json");

    // everything below is touched by the worker thread only
    private IReadOnlyList<GroupSnapshot> _workGroups = Array.Empty<GroupSnapshot>();
    private readonly Dictionary<string, AppIdentity> _identityCache = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, HashSet<string>>? _startMenuAumids;
    private DateTime _startMenuScanAt = DateTime.MinValue;
    private Dictionary<string, long> _lastSeen = new(StringComparer.OrdinalIgnoreCase);   // identity key -> FILETIME (UTC) last focused / launched
    private bool _seenDirty;
    private DateTime _seenSavedAt = DateTime.MinValue;
    private readonly TaskbarBadgeOverlay _overlay = new();
    private bool _overlayStarted;
    private string _lastOverlayState = "";

    private sealed class AppIdentity
    {
        public string Key = "";                                   // stable id for seen-tracking
        public HashSet<string> Aumids = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> PackageFamilies = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> ExePaths = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> AumidPrefixes = new(StringComparer.OrdinalIgnoreCase);
        public string? SubgroupName;                              // non-null => item is a nested group
        public bool IsEmpty => Aumids.Count == 0 && PackageFamilies.Count == 0 && ExePaths.Count == 0 && AumidPrefixes.Count == 0;
    }

    // ---------------- worker ----------------

    private void WorkerLoop()
    {
        try
        {
            try
            {
                _instanceMutex = new Mutex(true, @"Local\AppGroup.NotificationBadges", out bool created);
                if (!created) { BadgeLog.Write("Another instance owns badges; not starting."); _instanceMutex.Dispose(); _instanceMutex = null; return; }
            }
            catch (Exception ex) { BadgeLog.Write("Mutex error: " + ex.Message); return; }

            BadgeLog.Write("Badge worker started");
            LoadSeen();
            while (true)
            {
                try
                {
                    Tick(_taskbarBadges || _popupDots);
                    if (TakeDiagnosticsRequest()) WriteDiagnostics();
                }
                catch (Exception ex) { BadgeLog.Write("Tick error: " + ex); }
                if (_stop.IsSet) break;
                WaitHandle.WaitAny(new[] { _stop.WaitHandle, (WaitHandle)_wake }, PollMs);
                if (_stop.IsSet) break;
            }
        }
        finally
        {
            try { ClearTaskbar(); _overlay.Stop(); } catch (Exception ex) { BadgeLog.Write("Overlay stop error: " + ex.Message); }
            try { SaveSeen(force: true); } catch { }
            if (_instanceMutex != null)
            {
                try { _instanceMutex.ReleaseMutex(); } catch { }
                _instanceMutex.Dispose();
                _instanceMutex = null;
            }
            BadgeLog.Write("Badge worker stopped");
        }
    }

    private void Tick(bool enabled)
    {
        if (!enabled)
        {
            ClearTaskbar();
            if (_itemCounts.Count > 0) _itemCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            return;
        }

        if (_groupsChanged)
        {
            _groupsChanged = false;
            _workGroups = _groups;
            _identityCache.Clear();
        }
        if (_workGroups.Count == 0) { ClearTaskbar(); return; }
        if ((DateTime.UtcNow - _startMenuScanAt).TotalMinutes > 10 || _startMenuAumids == null) ScanStartMenu();

        // resolve every item first so focus tracking knows about all apps
        foreach (var g in _workGroups)
            foreach (var p in g.Items) GetIdentity(p);

        var snapshot = CollectSignals();
        UpdateSeen(snapshot);

        var identityCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var groupTotals = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var itemCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var g in _workGroups)
        {
            groupTotals[g.Name] = ComputeGroupTotal(g.Name, snapshot, identityCounts, itemCounts,
                new HashSet<string>(StringComparer.OrdinalIgnoreCase), new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        }

        if (!DictEquals(itemCounts, _itemCounts)) _itemCounts = itemCounts;

        if (_taskbarBadges) ApplyToTaskbar(groupTotals); else ClearTaskbar();
        SaveSeen(force: false);
    }

    private int ComputeGroupTotal(string groupName, Signals s, Dictionary<string, int> identityCounts,
                                  Dictionary<string, int> itemCounts, HashSet<string> visitingGroups, HashSet<string> countedIdentities)
    {
        if (!visitingGroups.Add(groupName)) return 0; // cycle guard
        var group = _workGroups.FirstOrDefault(x => string.Equals(x.Name, groupName, StringComparison.OrdinalIgnoreCase));
        if (group == null) return 0;

        int total = 0;
        foreach (var itemPath in group.Items)
        {
            var id = GetIdentity(itemPath);
            int itemCount;
            if (id.SubgroupName != null)
            {
                // nested group: its own total, but don't double count apps already counted in this tree
                itemCount = ComputeGroupTotal(id.SubgroupName, s, identityCounts, itemCounts, visitingGroups, countedIdentities);
                total += itemCount;
            }
            else
            {
                if (!identityCounts.TryGetValue(id.Key, out itemCount))
                {
                    itemCount = CountForIdentity(id, s);
                    identityCounts[id.Key] = itemCount;
                }
                if (countedIdentities.Add(id.Key)) total += itemCount;
            }
            if (itemCount > 0) itemCounts[itemPath] = itemCount;
        }
        visitingGroups.Remove(groupName);
        return total;
    }

    // ---------------- signal collection ----------------

    private sealed class NotificationRow
    {
        public string? PrimaryId;
        public string? Type;
        public long Arrival;
        public int BadgeValue;
    }

    private sealed class WindowInfo
    {
        public uint Pid;
        public string? ExePath;
        public string? PackageFamily;
        public string Title = "";
    }

    private sealed class Signals
    {
        public List<NotificationRow> Rows = new();
        public List<WindowInfo> Windows = new();
        public WindowInfo? Foreground;
    }

    private Signals CollectSignals()
    {
        var s = new Signals();
        s.Rows = ReadNotificationStore();
        EnumerateWindows(s);
        return s;
    }

    private int CountForIdentity(AppIdentity id, Signals s)
    {
        if (id.IsEmpty) return 0;
        int titleCount = 0, badgeCount = 0, toastCount = 0;

        foreach (var w in s.Windows)
        {
            if (!ProcessMatches(id, w)) continue;
            titleCount = Math.Max(titleCount, ParseTitleCount(w.Title));
        }

        _lastSeen.TryGetValue(id.Key, out long seen);
        foreach (var r in s.Rows)
        {
            if (!AumidMatches(id, r.PrimaryId)) continue;
            if (r.Type == "badge") badgeCount = Math.Max(badgeCount, r.BadgeValue);
            else if (r.Type == "toast" && r.Arrival > seen) toastCount++;
        }
        return Math.Max(titleCount, Math.Max(badgeCount, toastCount));
    }

    private static bool ProcessMatches(AppIdentity id, WindowInfo w)
    {
        if (w.ExePath == null) return false;
        if (id.ExePaths.Contains(w.ExePath)) return true;
        if (w.PackageFamily != null && id.PackageFamilies.Contains(w.PackageFamily))
        {
            // same package: if the identity names specific exes, require the same file name
            if (id.ExePaths.Count == 0) return true;
            string name = Path.GetFileName(w.ExePath);
            return id.ExePaths.Any(p => string.Equals(Path.GetFileName(p), name, StringComparison.OrdinalIgnoreCase));
        }
        return false;
    }

    private static bool AumidMatches(AppIdentity id, string? primaryId)
    {
        if (string.IsNullOrEmpty(primaryId)) return false;
        if (id.Aumids.Contains(primaryId)) return true;
        foreach (var p in id.AumidPrefixes) if (primaryId.StartsWith(p, StringComparison.OrdinalIgnoreCase)) return true;
        int bang = primaryId.IndexOf('!');
        if (bang > 0 && id.PackageFamilies.Contains(primaryId.Substring(0, bang))) return true;
        // unpackaged apps without an explicit AUMID are registered by (known-folder) path
        string? asPath = NormalizeKnownFolderPath(primaryId);
        if (asPath != null && id.ExePaths.Contains(asPath)) return true;
        return false;
    }

    private static readonly Regex[] TitlePatterns =
    {
        new Regex(@"^\s*\((\d{1,4})\+?\)\s", RegexOptions.Compiled),                                                                                       // "(3) Discord"
        new Regex(@"\b(\d{1,4})\+?\s+(?:new|unread)\s+(?:items?|messages?|notifications?|mentions?|alerts?)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase), // "3 new items"
    };

    internal static int ParseTitleCount(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return 0;
        foreach (var re in TitlePatterns)
        {
            var m = re.Match(title);
            if (m.Success && int.TryParse(m.Groups[1].Value, out int n) && n > 0) return n;
        }
        return 0;
    }

    private void UpdateSeen(Signals s)
    {
        long now = DateTime.UtcNow.ToFileTimeUtc();
        List<string> launched;
        lock (_pendingSeenLock) { launched = _pendingSeenItems.ToList(); _pendingSeenItems.Clear(); }
        foreach (var path in launched)
        {
            var id = GetIdentity(path);
            if (id.SubgroupName == null) { _lastSeen[id.Key] = now; _seenDirty = true; }
        }

        if (s.Foreground == null) return;
        foreach (var id in _identityCache.Values)
        {
            if (id.SubgroupName != null || id.IsEmpty) continue;
            if (ProcessMatches(id, s.Foreground)) { _lastSeen[id.Key] = now; _seenDirty = true; }
        }
    }

    // ---------------- identity resolution ----------------

    private AppIdentity GetIdentity(string itemPath)
    {
        if (_identityCache.TryGetValue(itemPath, out var cached)) return cached;
        var id = ResolveIdentity(itemPath);
        _identityCache[itemPath] = id;
        return id;
    }

    private AppIdentity ResolveIdentity(string itemPath)
    {
        var id = new AppIdentity { Key = itemPath };
        try
        {
            string target = itemPath;
            string args = "";
            if (itemPath.StartsWith("shell:AppsFolder\\", StringComparison.OrdinalIgnoreCase))
            {
                AddAumid(id, itemPath.Substring("shell:AppsFolder\\".Length));
                return Finish(id);
            }

            if (itemPath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && File.Exists(itemPath))
            {
                var link = ShellLinkReader.Read(itemPath);
                if (link != null)
                {
                    if (!string.IsNullOrEmpty(link.Description) &&
                        link.Description.EndsWith("- AppGroup Shortcut", StringComparison.OrdinalIgnoreCase))
                    {
                        id.SubgroupName = link.Description.Replace("- AppGroup Shortcut", "").Trim();
                        return id;
                    }
                    if (!string.IsNullOrEmpty(link.Aumid)) AddAumid(id, link.Aumid);
                    target = link.Target ?? "";
                    args = link.Arguments ?? "";
                    if (target.EndsWith("explorer.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        var m = Regex.Match(args, @"shell:AppsFolder\\(\S+)", RegexOptions.IgnoreCase);
                        if (m.Success) AddAumid(id, m.Groups[1].Value.Trim('"'));
                        target = "";
                    }
                }
            }

            if (!string.IsNullOrEmpty(target) && target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                string exe = Path.GetFullPath(Environment.ExpandEnvironmentVariables(target));
                id.ExePaths.Add(exe);
                string? pfn = PackageFamilyFromPath(exe);
                if (pfn != null) id.PackageFamilies.Add(pfn);
                if (_startMenuAumids != null && _startMenuAumids.TryGetValue(exe, out var aumids))
                    foreach (var a in aumids) AddAumid(id, a);
                // Edge site notifications (e.g. Gmail/Slack web) are posted under Edge's package identity.
                if (Path.GetFileName(exe).Equals("msedge.exe", StringComparison.OrdinalIgnoreCase))
                    id.AumidPrefixes.Add("Microsoft.MicrosoftEdge.Stable_8wekyb3d8bbwe!");
            }
        }
        catch (Exception ex)
        {
            BadgeLog.Write($"Identity error for {itemPath}: {ex.Message}");
        }
        return Finish(id);
    }

    private static void AddAumid(AppIdentity id, string aumid)
    {
        if (string.IsNullOrWhiteSpace(aumid)) return;
        id.Aumids.Add(aumid);
        int bang = aumid.IndexOf('!');
        if (bang > 0) id.PackageFamilies.Add(aumid.Substring(0, bang));
    }

    private static AppIdentity Finish(AppIdentity id)
    {
        // Use the most stable thing we know as the seen-tracking key.
        if (id.PackageFamilies.Count > 0) id.Key = "pkg:" + id.PackageFamilies.OrderBy(x => x).First();
        else if (id.ExePaths.Count > 0) id.Key = "exe:" + id.ExePaths.OrderBy(x => x).First();
        else if (id.Aumids.Count > 0) id.Key = "aumid:" + id.Aumids.OrderBy(x => x).First();
        return id;
    }

    internal static string? PackageFamilyFromPath(string? path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        int i = path.IndexOf(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase);
        if (i < 0) return null;
        string rest = path.Substring(i + @"\WindowsApps\".Length);
        int slash = rest.IndexOf('\\');
        string folder = slash >= 0 ? rest.Substring(0, slash) : rest;
        var parts = folder.Split('_');
        if (parts.Length < 5) return null;
        string publisher = parts[parts.Length - 1];
        if (publisher.Length != 13) return null;
        return parts[0] + "_" + publisher;
    }

    private static readonly (string guid, Environment.SpecialFolder folder)[] KnownFolders =
    {
        ("{6D809377-6AF0-444B-8957-A3773F02200E}", Environment.SpecialFolder.ProgramFiles),
        ("{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}", Environment.SpecialFolder.ProgramFilesX86),
        ("{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}", Environment.SpecialFolder.System),
        ("{D65231B0-B2F1-4857-A4CE-A8E7C6EA7D27}", Environment.SpecialFolder.SystemX86),
        ("{F38BF404-1D43-42F2-9305-67DE0B28FC23}", Environment.SpecialFolder.Windows),
        ("{F1B32785-6FBA-4FCF-9D55-7B8E7F157091}", Environment.SpecialFolder.LocalApplicationData),
        ("{3EB685DB-65F9-4CF6-A03A-E3EF65729F3D}", Environment.SpecialFolder.ApplicationData),
        ("{5E6C858F-0E22-4760-9AFE-EA3317B67173}", Environment.SpecialFolder.UserProfile),
    };

    private static string? NormalizeKnownFolderPath(string primaryId)
    {
        if (primaryId.Length > 2 && primaryId[1] == ':' && primaryId.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            return primaryId;
        if (!primaryId.StartsWith("{")) return null;
        foreach (var (guid, folder) in KnownFolders)
        {
            if (primaryId.StartsWith(guid, StringComparison.OrdinalIgnoreCase))
            {
                string basePath = Environment.GetFolderPath(folder);
                return basePath + primaryId.Substring(guid.Length);
            }
        }
        return null;
    }

    private void ScanStartMenu()
    {
        var map = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
            Environment.GetFolderPath(Environment.SpecialFolder.Programs)
        };
        foreach (var root in roots)
        {
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(root, "*.lnk", SearchOption.AllDirectories); }
            catch { continue; }
            foreach (var f in files)
            {
                try
                {
                    var link = ShellLinkReader.Read(f);
                    if (link == null || string.IsNullOrEmpty(link.Aumid) || string.IsNullOrEmpty(link.Target)) continue;
                    string exe = Path.GetFullPath(Environment.ExpandEnvironmentVariables(link.Target));
                    if (!map.TryGetValue(exe, out var set)) map[exe] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    set.Add(link.Aumid);
                }
                catch { }
            }
        }
        bool firstScan = _startMenuAumids == null;
        _startMenuAumids = map;
        _startMenuScanAt = DateTime.UtcNow;
        if (!firstScan) _identityCache.Clear(); // pick up newly installed apps
    }

    // ---------------- notification store ----------------

    private List<NotificationRow> ReadNotificationStore()
    {
        var rows = new List<NotificationRow>();
        string db = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                                 @"Microsoft\Windows\Notifications\wpndatabase.db");
        if (!File.Exists(db)) return rows;

        IntPtr h = IntPtr.Zero, stmt = IntPtr.Zero;
        try
        {
            if (Sqlite.sqlite3_open_v2(Encoding.UTF8.GetBytes(db + "\0"), out h, Sqlite.SQLITE_OPEN_READONLY, IntPtr.Zero) != 0) return rows;
            Sqlite.sqlite3_busy_timeout(h, 500);
            const string sql = "SELECT h.PrimaryId, n.Type, n.ArrivalTime, n.ExpiryTime, n.Payload " +
                               "FROM Notification n JOIN NotificationHandler h ON h.RecordId = n.HandlerId " +
                               "WHERE n.Type IN ('toast','badge')";
            if (Sqlite.sqlite3_prepare16_v2(h, sql, -1, out stmt, IntPtr.Zero) != 0) return rows;
            long now = DateTime.UtcNow.ToFileTimeUtc();
            while (Sqlite.sqlite3_step(stmt) == Sqlite.SQLITE_ROW)
            {
                var r = new NotificationRow
                {
                    PrimaryId = Marshal.PtrToStringUni(Sqlite.sqlite3_column_text16(stmt, 0)),
                    Type = Marshal.PtrToStringUni(Sqlite.sqlite3_column_text16(stmt, 1)),
                    Arrival = Sqlite.sqlite3_column_int64(stmt, 2),
                };
                long expiry = Sqlite.sqlite3_column_int64(stmt, 3);
                if (r.Type == "toast" && expiry > 0 && expiry < now) continue;
                if (r.Type == "badge")
                {
                    int len = Sqlite.sqlite3_column_bytes(stmt, 4);
                    IntPtr p = Sqlite.sqlite3_column_blob(stmt, 4);
                    string payload = (p != IntPtr.Zero && len > 0) ? Encoding.UTF8.GetString(ToBytes(p, len)) : "";
                    r.BadgeValue = ParseBadgeValue(payload);
                    if (r.BadgeValue <= 0) continue;
                }
                rows.Add(r);
            }
        }
        catch (Exception ex)
        {
            BadgeLog.Write("Notification store read error: " + ex.Message);
        }
        finally
        {
            if (stmt != IntPtr.Zero) Sqlite.sqlite3_finalize(stmt);
            if (h != IntPtr.Zero) Sqlite.sqlite3_close_v2(h);
        }
        return rows;
    }

    private static byte[] ToBytes(IntPtr p, int len) { var b = new byte[len]; Marshal.Copy(p, b, 0, len); return b; }

    internal static int ParseBadgeValue(string? payload)
    {
        var m = Regex.Match(payload ?? "", @"value\s*=\s*[""']([^""']*)[""']", RegexOptions.IgnoreCase);
        if (!m.Success) return 0;
        string v = m.Groups[1].Value.Trim();
        if (int.TryParse(v, out int n)) return Math.Max(0, n);
        if (v.Length == 0 || v.Equals("none", StringComparison.OrdinalIgnoreCase)) return 0;
        return 1; // glyph badge (newMessage, alert, attention, ...)
    }

    // ---------------- windows ----------------

    private readonly Dictionary<uint, (string? path, string? pfn)> _pidCache = new();

    private void EnumerateWindows(Signals s)
    {
        var seenPids = new HashSet<uint>();
        IntPtr fg = Native.GetForegroundWindow();
        Native.EnumWindows((hwnd, _) =>
        {
            try
            {
                Native.GetWindowThreadProcessId(hwnd, out uint pid);
                if (pid == 0) return true;
                int len = Native.GetWindowTextLength(hwnd);
                bool isFg = hwnd == fg;
                if (len <= 0 && !isFg) return true;
                string title = "";
                if (len > 0)
                {
                    var sb = new StringBuilder(len + 1);
                    Native.GetWindowText(hwnd, sb, sb.Capacity);
                    title = sb.ToString();
                }
                seenPids.Add(pid);
                var (path, pfn) = GetProcessInfo(pid);
                var w = new WindowInfo { Pid = pid, ExePath = path, PackageFamily = pfn, Title = title };
                s.Windows.Add(w);
                if (isFg) s.Foreground = w;
            }
            catch { }
            return true;
        }, IntPtr.Zero);

        if (s.Foreground == null && fg != IntPtr.Zero)
        {
            Native.GetWindowThreadProcessId(fg, out uint fpid);
            var (path, pfn) = GetProcessInfo(fpid);
            s.Foreground = new WindowInfo { Pid = fpid, ExePath = path, PackageFamily = pfn, Title = "" };
        }
        foreach (var pid in _pidCache.Keys.Where(p => !seenPids.Contains(p)).ToList()) _pidCache.Remove(pid);
    }

    private (string? path, string? pfn) GetProcessInfo(uint pid)
    {
        if (_pidCache.TryGetValue(pid, out var info)) return info;
        string? path = null;
        IntPtr hp = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hp != IntPtr.Zero)
        {
            try
            {
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                if (Native.QueryFullProcessImageName(hp, 0, sb, ref size)) path = sb.ToString();
            }
            finally { Native.CloseHandle(hp); }
        }
        info = (path, PackageFamilyFromPath(path));
        _pidCache[pid] = info;
        return info;
    }

    // ---------------- taskbar shortcuts ----------------

    private static string PinnedFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");

    private static IEnumerable<(string lnk, string groupName, string? iconLocation)> EnumeratePinnedGroups()
    {
        if (!Directory.Exists(PinnedFolder)) yield break;
        foreach (var lnk in Directory.EnumerateFiles(PinnedFolder, "*.lnk"))
        {
            ShellLinkReader.LinkInfo? info = null;
            try { info = ShellLinkReader.Read(lnk); } catch { }
            if (info == null || string.IsNullOrEmpty(info.Target)) continue;
            if (!Path.GetFileName(info.Target).Equals("AppGroup.exe", StringComparison.OrdinalIgnoreCase)) continue;
            string? groupName = ExtractLastQuoted(info.Arguments);
            if (string.IsNullOrEmpty(groupName)) continue;
            yield return (lnk, groupName, info.IconPath);
        }
    }

    private static string? ExtractLastQuoted(string? args)
    {
        if (string.IsNullOrEmpty(args)) return null;
        int last = args.LastIndexOf('"');
        if (last <= 0) return null;
        int prev = args.LastIndexOf('"', last - 1);
        if (prev < 0) return null;
        return args.Substring(prev + 1, last - prev - 1);
    }

    /// <summary>Hands per-pin counts to the overlay that draws badges over the taskbar buttons.</summary>
    private void ApplyToTaskbar(Dictionary<string, int> groupTotals)
    {
        if (!_overlayStarted) { _overlay.Start(); _overlayStarted = true; }

        var byPin = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var (lnk, groupName, _) in EnumeratePinnedGroups().ToList())
        {
            var group = _workGroups.FirstOrDefault(g => string.Equals(g.Name, groupName, StringComparison.OrdinalIgnoreCase));
            if (group == null) continue;
            groupTotals.TryGetValue(group.Name, out int count);
            byPin[Path.GetFileNameWithoutExtension(lnk)] = count;
        }
        _overlay.Update(byPin);

        string state = string.Join(", ", byPin.Where(kv => kv.Value > 0).OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}={kv.Value}"));
        if (state != _lastOverlayState) { BadgeLog.Write("Badges: " + (state.Length == 0 ? "(none)" : state)); _lastOverlayState = state; }
    }

    private void ClearTaskbar()
    {
        if (_overlayStarted) _overlay.Update(new Dictionary<string, int>());
        if (_lastOverlayState != "") { BadgeLog.Write("Badges: (none)"); _lastOverlayState = ""; }
    }

    // ---------------- persistence ----------------

    private void LoadSeen()
    {
        try
        {
            string? file = File.Exists(SeenPath) ? SeenPath : FindLegacySeenFile();
            if (file != null)
                _lastSeen = JsonSerializer.Deserialize<Dictionary<string, long>>(File.ReadAllText(file))
                                ?.ToDictionary(k => k.Key, v => v.Value, StringComparer.OrdinalIgnoreCase)
                            ?? new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        }
        catch { _lastSeen = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase); }
    }

    /// <summary>Picks up the "seen" timestamps the PR's built-in version kept, so upgrading does not bring back old badges.</summary>
    private static string? FindLegacySeenFile()
    {
        try
        {
            string? exeDir = Path.GetDirectoryName(Environment.ProcessPath);
            var candidates = new List<string>();
            if (exeDir != null) candidates.Add(Path.Combine(exeDir, "config", "Badges", "seen.json"));
            candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AppGroup", "Badges", "seen.json"));
            return candidates.FirstOrDefault(File.Exists);
        }
        catch { return null; }
    }

    private void SaveSeen(bool force)
    {
        if (!_seenDirty) return;
        if (!force && (DateTime.UtcNow - _seenSavedAt).TotalSeconds < 30) return;
        try
        {
            string tmp = SeenPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_lastSeen));
            File.Move(tmp, SeenPath, true);
            _seenDirty = false;
            _seenSavedAt = DateTime.UtcNow;
        }
        catch { }
    }

    private static bool DictEquals(Dictionary<string, int> a, Dictionary<string, int> b)
    {
        if (a.Count != b.Count) return false;
        foreach (var kv in a) if (!b.TryGetValue(kv.Key, out int v) || v != kv.Value) return false;
        return true;
    }

    // ---------------- diagnostics (replaces AppGroup.exe --badge-diag) ----------------

    // Not in the settings page on purpose: create an empty file named diag.request in BadgeLog.DataDir and the next poll writes the report (and deletes the file).
    private static bool TakeDiagnosticsRequest()
    {
        string path = Path.Combine(BadgeLog.DataDir, "diag.request");
        if (!File.Exists(path)) return false;
        try { File.Delete(path); } catch { }
        return true;
    }

    private void WriteDiagnostics()
    {
        string report;
        try { report = BuildDiagnostics(); }
        catch (Exception ex) { report = ex.ToString(); }
        try
        {
            File.WriteAllText(Path.Combine(BadgeLog.DataDir, "diag.txt"), report);
            BadgeLog.Write("Diagnostics written to " + Path.Combine(BadgeLog.DataDir, "diag.txt"));
        }
        catch (Exception ex) { BadgeLog.Write("Diagnostics write error: " + ex.Message); }
    }

    private string BuildDiagnostics()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"AppGroup notification badge diagnostics — {DateTime.Now}");
        sb.AppendLine($"Data folder: {BadgeLog.DataDir}");
        var groups = _groups;
        if (groups.Count == 0) { sb.AppendLine("The host has not sent any groups."); return sb.ToString(); }
        if (_groupsChanged) { _groupsChanged = false; _workGroups = groups; _identityCache.Clear(); }
        ScanStartMenu();
        var s = CollectSignals();
        sb.AppendLine($"Notification store rows (toast/badge): {s.Rows.Count}");
        foreach (var r in s.Rows)
            sb.AppendLine($"   {r.Type,-5} {r.PrimaryId}  arrived {DateTime.FromFileTimeUtc(r.Arrival).ToLocalTime()}{(r.Type == "badge" ? "  value=" + r.BadgeValue : "")}");
        sb.AppendLine($"Top-level windows with titles: {s.Windows.Count}; foreground: {s.Foreground?.ExePath}");
        foreach (var w in s.Windows.Where(w => ParseTitleCount(w.Title) > 0))
            sb.AppendLine($"   title count {ParseTitleCount(w.Title)}: \"{w.Title}\" ({w.ExePath})");
        sb.AppendLine();

        var identityCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var itemCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in _workGroups)
        {
            int total = ComputeGroupTotal(g.Name, s, identityCounts, itemCounts,
                new HashSet<string>(StringComparer.OrdinalIgnoreCase), new HashSet<string>(StringComparer.OrdinalIgnoreCase));
            sb.AppendLine($"Group \"{g.Name}\" total={total}");
            foreach (var p in g.Items)
            {
                var id = GetIdentity(p);
                itemCounts.TryGetValue(p, out int c);
                if (id.SubgroupName != null) { sb.AppendLine($"   [{c}] {p}  -> subgroup \"{id.SubgroupName}\""); continue; }
                sb.AppendLine($"   [{c}] {p}");
                sb.AppendLine($"        key={id.Key}");
                _lastSeen.TryGetValue(id.Key, out long seenAt);
                sb.AppendLine($"        last seen: {(seenAt == 0 ? "never" : DateTime.FromFileTimeUtc(seenAt).ToLocalTime().ToString())}");
                if (id.Aumids.Count > 0) sb.AppendLine($"        aumids={string.Join(", ", id.Aumids)}");
                if (id.PackageFamilies.Count > 0) sb.AppendLine($"        packages={string.Join(", ", id.PackageFamilies)}");
                if (id.ExePaths.Count > 0) sb.AppendLine($"        exes={string.Join(", ", id.ExePaths)}");
                var wins = s.Windows.Where(w => ProcessMatches(id, w)).Select(w => w.Title).Where(t => t.Length > 0).Distinct().Take(4).ToList();
                if (wins.Count > 0) sb.AppendLine($"        windows: {string.Join(" | ", wins)}");
            }
        }
        sb.AppendLine();
        sb.AppendLine("Pinned group shortcuts:");
        foreach (var (lnk, groupName, icon) in EnumeratePinnedGroups())
            sb.AppendLine($"   {Path.GetFileName(lnk)} -> \"{groupName}\" icon={icon}");
        sb.AppendLine("Taskbar buttons (UI Automation):");
        sb.Append(TaskbarBadgeOverlay.DescribeButtons());

        // Sample badge renders so the artwork can be checked.
        try
        {
            foreach (int n in new[] { 1, 3, 10 })
                foreach (double sc in new[] { 1.0, 1.25, 2.0 })
                {
                    int dia = (int)Math.Round((n >= 10 ? 19 : 16) * sc);
                    using var bmp = BadgeRenderer.RenderBadge(dia, n, sc);
                    bmp.Save(Path.Combine(BadgeLog.DataDir, $"diag_badge_{n}_{sc:0.00}.png"), ImageFormat.Png);
                }
            sb.AppendLine($"Sample badges written to {BadgeLog.DataDir}\\diag_badge_*.png");
        }
        catch (Exception ex) { sb.AppendLine("Sample render failed: " + ex.Message); }
        return sb.ToString();
    }

    // ---------------- interop ----------------

    private static class Native
    {
        public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr hWnd, StringBuilder sb, int max);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowTextLength(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        [DllImport("kernel32.dll", SetLastError = true)] public static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder sb, ref int size);
        [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr h);
    }

    /// <summary>Minimal binding to Windows' built-in SQLite (winsqlite3.dll, part of the OS) — no extra dependency.</summary>
    private static class Sqlite
    {
        public const int SQLITE_OPEN_READONLY = 0x1;
        public const int SQLITE_ROW = 100;
        [DllImport("winsqlite3.dll")] public static extern int sqlite3_open_v2(byte[] filename, out IntPtr db, int flags, IntPtr vfs);
        [DllImport("winsqlite3.dll")] public static extern int sqlite3_busy_timeout(IntPtr db, int ms);
        [DllImport("winsqlite3.dll", CharSet = CharSet.Unicode)] public static extern int sqlite3_prepare16_v2(IntPtr db, string sql, int nBytes, out IntPtr stmt, IntPtr tail);
        [DllImport("winsqlite3.dll")] public static extern int sqlite3_step(IntPtr stmt);
        [DllImport("winsqlite3.dll")] public static extern IntPtr sqlite3_column_text16(IntPtr stmt, int col);
        [DllImport("winsqlite3.dll")] public static extern long sqlite3_column_int64(IntPtr stmt, int col);
        [DllImport("winsqlite3.dll")] public static extern IntPtr sqlite3_column_blob(IntPtr stmt, int col);
        [DllImport("winsqlite3.dll")] public static extern int sqlite3_column_bytes(IntPtr stmt, int col);
        [DllImport("winsqlite3.dll")] public static extern int sqlite3_finalize(IntPtr stmt);
        [DllImport("winsqlite3.dll")] public static extern int sqlite3_close_v2(IntPtr db);
    }
}