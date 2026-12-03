using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;

namespace AppGroup {
    /// <summary>
    /// Shows a notification badge on pinned group icons (and a dot on the
    /// matching app inside the popup) when an app in the group has notifications.
    ///
    /// Signals (all read-only):
    ///  1. Windows notification store (wpndatabase.db): toasts sitting in Action Center that
    ///     arrived after the app was last focused/launched, plus app badge counts.
    ///  2. Window titles of the app's processes (including hidden/tray windows), e.g.
    ///     "... - 3 new items - Slack" or "(3) Discord".
    ///
    /// Badges are drawn by <see cref="TaskbarBadgeOverlay"/> as small click-through windows over
    /// the pinned group's taskbar button; the pinned shortcuts themselves are never modified.
    /// </summary>
    public static class NotificationBadgeManager {
        // ---------------- public surface ----------------

        /// <summary>Raised (on a background thread) when per-item counts change.</summary>
        public static event Action Changed;

        public static int GetCountForItem(string itemPath) {
            if (string.IsNullOrEmpty(itemPath)) return 0;
            var snap = _itemCounts;
            return snap.TryGetValue(itemPath, out int c) ? c : 0;
        }

        public static void Start() {
            lock (_startLock) {
                if (_thread != null) return;
                try {
                    _instanceMutex = new Mutex(true, @"Local\AppGroup.NotificationBadges", out bool created);
                    if (!created) { Log("Another instance owns badges; not starting."); return; }
                }
                catch (Exception ex) { Log("Mutex error: " + ex.Message); return; }

                _stop = new ManualResetEventSlim(false);
                _thread = new Thread(WorkerLoop) { IsBackground = true, Name = "NotificationBadges" };
                _thread.SetApartmentState(ApartmentState.STA);
                _thread.Start();
            }
        }

        /// <summary>Stops the worker and removes the overlay badges. Safe to call more than once.</summary>
        public static void Shutdown() {
            try {
                if (_thread == null) return;
                _stop?.Set();
                // Restore on the worker (STA) thread if it is alive, otherwise do it here.
                if (!_thread.Join(4000)) Log("Worker did not exit in time");
            }
            catch (Exception ex) { Log("Shutdown error: " + ex.Message); }
        }

        /// <summary>Called when the user launches an item from a popup: treat its notifications as seen.</summary>
        public static void MarkItemSeen(string itemPath) {
            if (string.IsNullOrEmpty(itemPath)) return;
            lock (_pendingSeenLock) _pendingSeenItems.Add(itemPath);
            _wake?.Set();
        }

        /// <summary>Re-evaluate soon (e.g. after settings change).</summary>
        public static void Poke() => _wake?.Set();

        // ---------------- state ----------------

        private static readonly object _startLock = new object();
        private static Thread _thread;
        private static ManualResetEventSlim _stop;
        private static readonly AutoResetEvent _wake = new AutoResetEvent(false);
        private static Mutex _instanceMutex;

        private static volatile Dictionary<string, int> _itemCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private static readonly object _pendingSeenLock = new object();
        private static readonly HashSet<string> _pendingSeenItems = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private const int PollMs = 2500;
        private static string BadgeDir => Path.Combine(AppPaths.BaseDataPath, "Badges");
        private static string SeenPath => Path.Combine(BadgeDir, "seen.json");
        private static string LogPath => Path.Combine(BadgeDir, "badges.log");

        // config cache
        private static DateTime _configStamp = DateTime.MinValue;
        private static Dictionary<string, GroupData> _groups;
        private static readonly Dictionary<string, AppIdentity> _identityCache = new Dictionary<string, AppIdentity>(StringComparer.OrdinalIgnoreCase);

        // start-menu AUMID map: exe path -> AUMIDs
        private static Dictionary<string, HashSet<string>> _startMenuAumids;
        private static DateTime _startMenuScanAt = DateTime.MinValue;

        // seen tracking: identity key -> FILETIME (UTC) last focused / launched
        private static Dictionary<string, long> _lastSeen = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        private static bool _seenDirty;
        private static DateTime _seenSavedAt = DateTime.MinValue;


        private sealed class AppIdentity {
            public string Key;                                   // stable id for seen-tracking
            public HashSet<string> Aumids = new(StringComparer.OrdinalIgnoreCase);
            public HashSet<string> PackageFamilies = new(StringComparer.OrdinalIgnoreCase);
            public HashSet<string> ExePaths = new(StringComparer.OrdinalIgnoreCase);
            public HashSet<string> AumidPrefixes = new(StringComparer.OrdinalIgnoreCase);
            public string SubgroupName;                          // non-null => item is a nested group
            public bool IsEmpty => Aumids.Count == 0 && PackageFamilies.Count == 0 && ExePaths.Count == 0 && AumidPrefixes.Count == 0;
        }

        // ---------------- worker ----------------

        private static void WorkerLoop() {
            Log("Badge worker started");
            LoadSeen();
            while (true) {
                bool enabled = true;
                try {
                    enabled = SettingsHelper.GetCurrentSettings().ShowNotificationBadges;
                    Tick(enabled);
                }
                catch (Exception ex) {
                    Log("Tick error: " + ex);
                }
                if (_stop.IsSet) break;
                WaitHandle.WaitAny(new[] { _stop.WaitHandle, _wake }, PollMs);
                if (_stop.IsSet) break;
            }
            try { ClearTaskbar(); _overlay.Stop(); } catch (Exception ex) { Log("Overlay stop error: " + ex.Message); }
            SaveSeen(force: true);
            Log("Badge worker stopped");
        }

        private static void Tick(bool enabled) {
            if (!enabled) {
                ClearTaskbar();
                if (_itemCounts.Count > 0) { _itemCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase); Changed?.Invoke(); }
                return;
            }

            ReloadConfigIfChanged();
            if (_groups == null) return;
            if ((DateTime.UtcNow - _startMenuScanAt).TotalMinutes > 10 || _startMenuAumids == null) ScanStartMenu();

            // resolve every item first so focus tracking knows about all apps
            foreach (var g in _groups.Values)
                if (g?.Path != null) foreach (var p in g.Path.Keys) GetIdentity(p);

            var snapshot = CollectSignals();
            UpdateSeen(snapshot);

            // per-identity counts
            var identityCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var groupTotals = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var itemCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            foreach (var g in _groups.Values) {
                if (g?.GroupName == null) continue;
                groupTotals[g.GroupName] = ComputeGroupTotal(g.GroupName, snapshot, identityCounts, itemCounts,
                    new HashSet<string>(StringComparer.OrdinalIgnoreCase), new HashSet<string>(StringComparer.OrdinalIgnoreCase));
            }

            if (!DictEquals(itemCounts, _itemCounts)) {
                _itemCounts = itemCounts;
                try { Changed?.Invoke(); } catch { }
            }

            ApplyToTaskbar(groupTotals);
            SaveSeen(force: false);
        }

        private static int ComputeGroupTotal(string groupName, Signals s, Dictionary<string, int> identityCounts,
                                             Dictionary<string, int> itemCounts, HashSet<string> visitingGroups, HashSet<string> countedIdentities) {
            if (!visitingGroups.Add(groupName)) return 0; // cycle guard
            var group = _groups.Values.FirstOrDefault(x => string.Equals(x?.GroupName, groupName, StringComparison.OrdinalIgnoreCase));
            if (group?.Path == null) return 0;

            int total = 0;
            foreach (var itemPath in group.Path.Keys) {
                var id = GetIdentity(itemPath);
                int itemCount;
                if (id.SubgroupName != null) {
                    // nested group: its own total, but don't double count apps already counted in this tree
                    itemCount = ComputeGroupTotal(id.SubgroupName, s, identityCounts, itemCounts, visitingGroups, countedIdentities);
                    total += itemCount;
                }
                else {
                    if (!identityCounts.TryGetValue(id.Key, out itemCount)) {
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

        private sealed class NotificationRow {
            public string PrimaryId;
            public string Type;
            public long Arrival;
            public int BadgeValue;
        }

        private sealed class WindowInfo {
            public uint Pid;
            public string ExePath;
            public string PackageFamily;
            public string Title;
        }

        private sealed class Signals {
            public List<NotificationRow> Rows = new();
            public List<WindowInfo> Windows = new();
            public WindowInfo Foreground;
        }

        private static Signals CollectSignals() {
            var s = new Signals();
            s.Rows = ReadNotificationStore();
            EnumerateWindows(s);
            return s;
        }

        private static int CountForIdentity(AppIdentity id, Signals s) {
            if (id.IsEmpty) return 0;
            int titleCount = 0, badgeCount = 0, toastCount = 0;

            foreach (var w in s.Windows) {
                if (!ProcessMatches(id, w)) continue;
                titleCount = Math.Max(titleCount, ParseTitleCount(w.Title));
            }

            _lastSeen.TryGetValue(id.Key, out long seen);
            foreach (var r in s.Rows) {
                if (!AumidMatches(id, r.PrimaryId)) continue;
                if (r.Type == "badge") badgeCount = Math.Max(badgeCount, r.BadgeValue);
                else if (r.Type == "toast" && r.Arrival > seen) toastCount++;
            }
            return Math.Max(titleCount, Math.Max(badgeCount, toastCount));
        }

        private static bool ProcessMatches(AppIdentity id, WindowInfo w) {
            if (w.ExePath == null) return false;
            if (id.ExePaths.Contains(w.ExePath)) return true;
            if (w.PackageFamily != null && id.PackageFamilies.Contains(w.PackageFamily)) {
                // same package: if the identity names specific exes, require the same file name
                if (id.ExePaths.Count == 0) return true;
                string name = Path.GetFileName(w.ExePath);
                return id.ExePaths.Any(p => string.Equals(Path.GetFileName(p), name, StringComparison.OrdinalIgnoreCase));
            }
            return false;
        }

        private static bool AumidMatches(AppIdentity id, string primaryId) {
            if (string.IsNullOrEmpty(primaryId)) return false;
            if (id.Aumids.Contains(primaryId)) return true;
            foreach (var p in id.AumidPrefixes) if (primaryId.StartsWith(p, StringComparison.OrdinalIgnoreCase)) return true;
            int bang = primaryId.IndexOf('!');
            if (bang > 0 && id.PackageFamilies.Contains(primaryId.Substring(0, bang))) return true;
            // unpackaged apps without an explicit AUMID are registered by (known-folder) path
            string asPath = NormalizeKnownFolderPath(primaryId);
            if (asPath != null && id.ExePaths.Contains(asPath)) return true;
            return false;
        }

        private static readonly Regex[] TitlePatterns = {
            new Regex(@"^\s*\((\d{1,4})\+?\)\s", RegexOptions.Compiled),                                                  // "(3) Discord"
            new Regex(@"\b(\d{1,4})\+?\s+(?:new|unread)\s+(?:items?|messages?|notifications?|mentions?|alerts?)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase), // "3 new items"
        };

        internal static int ParseTitleCount(string title) {
            if (string.IsNullOrWhiteSpace(title)) return 0;
            foreach (var re in TitlePatterns) {
                var m = re.Match(title);
                if (m.Success && int.TryParse(m.Groups[1].Value, out int n) && n > 0) return n;
            }
            return 0;
        }

        private static void UpdateSeen(Signals s) {
            long now = DateTime.UtcNow.ToFileTimeUtc();
            List<string> launched;
            lock (_pendingSeenLock) { launched = _pendingSeenItems.ToList(); _pendingSeenItems.Clear(); }
            foreach (var path in launched) {
                var id = GetIdentity(path);
                if (id.SubgroupName == null) { _lastSeen[id.Key] = now; _seenDirty = true; }
            }

            if (s.Foreground == null) return;
            foreach (var id in _identityCache.Values) {
                if (id.SubgroupName != null || id.IsEmpty) continue;
                if (ProcessMatches(id, s.Foreground)) { _lastSeen[id.Key] = now; _seenDirty = true; }
            }
        }

        // ---------------- identity resolution ----------------

        private static AppIdentity GetIdentity(string itemPath) {
            if (_identityCache.TryGetValue(itemPath, out var cached)) return cached;
            var id = ResolveIdentity(itemPath);
            _identityCache[itemPath] = id;
            return id;
        }

        private static AppIdentity ResolveIdentity(string itemPath) {
            var id = new AppIdentity { Key = itemPath };
            try {
                string target = itemPath;
                string args = "";
                if (itemPath.StartsWith("shell:AppsFolder\\", StringComparison.OrdinalIgnoreCase)) {
                    AddAumid(id, itemPath.Substring("shell:AppsFolder\\".Length));
                    return Finish(id);
                }

                if (itemPath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && File.Exists(itemPath)) {
                    var link = ShellLinkReader.Read(itemPath);
                    if (link != null) {
                        if (!string.IsNullOrEmpty(link.Description) &&
                            link.Description.EndsWith("- AppGroup Shortcut", StringComparison.OrdinalIgnoreCase)) {
                            id.SubgroupName = link.Description.Replace("- AppGroup Shortcut", "").Trim();
                            return id;
                        }
                        if (!string.IsNullOrEmpty(link.Aumid)) AddAumid(id, link.Aumid);
                        target = link.Target ?? "";
                        args = link.Arguments ?? "";
                        if (target.EndsWith("explorer.exe", StringComparison.OrdinalIgnoreCase)) {
                            var m = Regex.Match(args, @"shell:AppsFolder\\(\S+)", RegexOptions.IgnoreCase);
                            if (m.Success) AddAumid(id, m.Groups[1].Value.Trim('"'));
                            target = "";
                        }
                    }
                }

                if (!string.IsNullOrEmpty(target) && target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) {
                    string exe = Path.GetFullPath(Environment.ExpandEnvironmentVariables(target));
                    id.ExePaths.Add(exe);
                    string pfn = PackageFamilyFromPath(exe);
                    if (pfn != null) id.PackageFamilies.Add(pfn);
                    if (_startMenuAumids != null && _startMenuAumids.TryGetValue(exe, out var aumids))
                        foreach (var a in aumids) AddAumid(id, a);
                    // Edge site notifications (e.g. Gmail/Slack web) are posted under Edge's package identity.
                    if (Path.GetFileName(exe).Equals("msedge.exe", StringComparison.OrdinalIgnoreCase))
                        id.AumidPrefixes.Add("Microsoft.MicrosoftEdge.Stable_8wekyb3d8bbwe!");
                }
            }
            catch (Exception ex) {
                Log($"Identity error for {itemPath}: {ex.Message}");
            }
            return Finish(id);
        }

        private static void AddAumid(AppIdentity id, string aumid) {
            if (string.IsNullOrWhiteSpace(aumid)) return;
            id.Aumids.Add(aumid);
            int bang = aumid.IndexOf('!');
            if (bang > 0) id.PackageFamilies.Add(aumid.Substring(0, bang));
        }

        private static AppIdentity Finish(AppIdentity id) {
            // Use the most stable thing we know as the seen-tracking key.
            if (id.PackageFamilies.Count > 0) id.Key = "pkg:" + id.PackageFamilies.OrderBy(x => x).First();
            else if (id.ExePaths.Count > 0) id.Key = "exe:" + id.ExePaths.OrderBy(x => x).First();
            else if (id.Aumids.Count > 0) id.Key = "aumid:" + id.Aumids.OrderBy(x => x).First();
            return id;
        }

        internal static string PackageFamilyFromPath(string path) {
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

        private static readonly (string guid, Environment.SpecialFolder folder)[] KnownFolders = {
            ("{6D809377-6AF0-444B-8957-A3773F02200E}", Environment.SpecialFolder.ProgramFiles),
            ("{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}", Environment.SpecialFolder.ProgramFilesX86),
            ("{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}", Environment.SpecialFolder.System),
            ("{D65231B0-B2F1-4857-A4CE-A8E7C6EA7D27}", Environment.SpecialFolder.SystemX86),
            ("{F38BF404-1D43-42F2-9305-67DE0B28FC23}", Environment.SpecialFolder.Windows),
            ("{F1B32785-6FBA-4FCF-9D55-7B8E7F157091}", Environment.SpecialFolder.LocalApplicationData),
            ("{3EB685DB-65F9-4CF6-A03A-E3EF65729F3D}", Environment.SpecialFolder.ApplicationData),
            ("{5E6C858F-0E22-4760-9AFE-EA3317B67173}", Environment.SpecialFolder.UserProfile),
        };

        private static string NormalizeKnownFolderPath(string primaryId) {
            if (primaryId.Length > 2 && primaryId[1] == ':' && primaryId.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                return primaryId;
            if (!primaryId.StartsWith("{")) return null;
            foreach (var (guid, folder) in KnownFolders) {
                if (primaryId.StartsWith(guid, StringComparison.OrdinalIgnoreCase)) {
                    string basePath = Environment.GetFolderPath(folder);
                    return basePath + primaryId.Substring(guid.Length);
                }
            }
            return null;
        }

        private static void ScanStartMenu() {
            var map = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            var roots = new[] {
                Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
                Environment.GetFolderPath(Environment.SpecialFolder.Programs)
            };
            foreach (var root in roots) {
                if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;
                IEnumerable<string> files;
                try { files = Directory.EnumerateFiles(root, "*.lnk", SearchOption.AllDirectories); }
                catch { continue; }
                foreach (var f in files) {
                    try {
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

        private static void ReloadConfigIfChanged() {
            string path = JsonConfigHelper.GetDefaultConfigPath();
            if (!File.Exists(path)) { _groups = null; return; }
            var stamp = File.GetLastWriteTimeUtc(path);
            if (stamp == _configStamp && _groups != null) return;
            try {
                string json = File.ReadAllText(path);
                var opts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
                _groups = JsonSerializer.Deserialize<Dictionary<string, GroupData>>(json, opts);
                _configStamp = stamp;
                _identityCache.Clear();
            }
            catch (Exception ex) {
                Log("Config read error: " + ex.Message); // keep previous config (file may be mid-write)
            }
        }

        // ---------------- notification store ----------------

        private static List<NotificationRow> ReadNotificationStore() {
            var rows = new List<NotificationRow>();
            string db = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                                     @"Microsoft\Windows\Notifications\wpndatabase.db");
            if (!File.Exists(db)) return rows;

            IntPtr h = IntPtr.Zero, stmt = IntPtr.Zero;
            try {
                if (Sqlite.sqlite3_open_v2(Encoding.UTF8.GetBytes(db + "\0"), out h, Sqlite.SQLITE_OPEN_READONLY, IntPtr.Zero) != 0) return rows;
                Sqlite.sqlite3_busy_timeout(h, 500);
                const string sql = "SELECT h.PrimaryId, n.Type, n.ArrivalTime, n.ExpiryTime, n.Payload " +
                                   "FROM Notification n JOIN NotificationHandler h ON h.RecordId = n.HandlerId " +
                                   "WHERE n.Type IN ('toast','badge')";
                if (Sqlite.sqlite3_prepare16_v2(h, sql, -1, out stmt, IntPtr.Zero) != 0) return rows;
                long now = DateTime.UtcNow.ToFileTimeUtc();
                while (Sqlite.sqlite3_step(stmt) == Sqlite.SQLITE_ROW) {
                    var r = new NotificationRow {
                        PrimaryId = Marshal.PtrToStringUni(Sqlite.sqlite3_column_text16(stmt, 0)),
                        Type = Marshal.PtrToStringUni(Sqlite.sqlite3_column_text16(stmt, 1)),
                        Arrival = Sqlite.sqlite3_column_int64(stmt, 2),
                    };
                    long expiry = Sqlite.sqlite3_column_int64(stmt, 3);
                    if (r.Type == "toast" && expiry > 0 && expiry < now) continue;
                    if (r.Type == "badge") {
                        int len = Sqlite.sqlite3_column_bytes(stmt, 4);
                        IntPtr p = Sqlite.sqlite3_column_blob(stmt, 4);
                        string payload = (p != IntPtr.Zero && len > 0) ? Encoding.UTF8.GetString(ToBytes(p, len)) : "";
                        r.BadgeValue = ParseBadgeValue(payload);
                        if (r.BadgeValue <= 0) continue;
                    }
                    rows.Add(r);
                }
            }
            catch (Exception ex) {
                Log("Notification store read error: " + ex.Message);
            }
            finally {
                if (stmt != IntPtr.Zero) Sqlite.sqlite3_finalize(stmt);
                if (h != IntPtr.Zero) Sqlite.sqlite3_close_v2(h);
            }
            return rows;
        }

        private static byte[] ToBytes(IntPtr p, int len) { var b = new byte[len]; Marshal.Copy(p, b, 0, len); return b; }

        internal static int ParseBadgeValue(string payload) {
            var m = Regex.Match(payload ?? "", @"value\s*=\s*[""']([^""']*)[""']", RegexOptions.IgnoreCase);
            if (!m.Success) return 0;
            string v = m.Groups[1].Value.Trim();
            if (int.TryParse(v, out int n)) return Math.Max(0, n);
            if (v.Length == 0 || v.Equals("none", StringComparison.OrdinalIgnoreCase)) return 0;
            return 1; // glyph badge (newMessage, alert, attention, ...)
        }

        // ---------------- windows ----------------

        private static readonly Dictionary<uint, (string path, string pfn)> _pidCache = new();

        private static void EnumerateWindows(Signals s) {
            var seenPids = new HashSet<uint>();
            IntPtr fg = Native.GetForegroundWindow();
            Native.EnumWindows((hwnd, _) => {
                try {
                    Native.GetWindowThreadProcessId(hwnd, out uint pid);
                    if (pid == 0) return true;
                    int len = Native.GetWindowTextLength(hwnd);
                    bool isFg = hwnd == fg;
                    if (len <= 0 && !isFg) return true;
                    string title = "";
                    if (len > 0) {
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

            if (s.Foreground == null && fg != IntPtr.Zero) {
                Native.GetWindowThreadProcessId(fg, out uint fpid);
                var (path, pfn) = GetProcessInfo(fpid);
                s.Foreground = new WindowInfo { Pid = fpid, ExePath = path, PackageFamily = pfn, Title = "" };
            }
            foreach (var pid in _pidCache.Keys.Where(p => !seenPids.Contains(p)).ToList()) _pidCache.Remove(pid);
        }

        private static (string, string) GetProcessInfo(uint pid) {
            if (_pidCache.TryGetValue(pid, out var info)) return info;
            string path = null;
            IntPtr hp = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (hp != IntPtr.Zero) {
                try {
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

        private static IEnumerable<(string lnk, string groupName, string iconLocation)> EnumeratePinnedGroups() {
            if (!Directory.Exists(PinnedFolder)) yield break;
            foreach (var lnk in Directory.EnumerateFiles(PinnedFolder, "*.lnk")) {
                ShellLinkReader.LinkInfo info = null;
                try { info = ShellLinkReader.Read(lnk); } catch { }
                if (info == null || string.IsNullOrEmpty(info.Target)) continue;
                if (!Path.GetFileName(info.Target).Equals("AppGroup.exe", StringComparison.OrdinalIgnoreCase)) continue;
                string groupName = ExtractLastQuoted(info.Arguments);
                if (string.IsNullOrEmpty(groupName)) continue;
                yield return (lnk, groupName, info.IconPath);
            }
        }

        private static string ExtractLastQuoted(string args) {
            if (string.IsNullOrEmpty(args)) return null;
            int last = args.LastIndexOf('"');
            if (last <= 0) return null;
            int prev = args.LastIndexOf('"', last - 1);
            if (prev < 0) return null;
            return args.Substring(prev + 1, last - prev - 1);
        }

        private static readonly TaskbarBadgeOverlay _overlay = new TaskbarBadgeOverlay();
        private static bool _overlayStarted;
        private static string _lastOverlayState = "";

        /// <summary>Hands per-pin counts to the overlay that draws badges over the taskbar buttons.</summary>
        private static void ApplyToTaskbar(Dictionary<string, int> groupTotals) {
            if (!_overlayStarted) { _overlay.Start(); _overlayStarted = true; }

            var byPin = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var (lnk, groupName, _) in EnumeratePinnedGroups().ToList()) {
                var group = _groups.Values.FirstOrDefault(g => string.Equals(g?.GroupName, groupName, StringComparison.OrdinalIgnoreCase));
                if (group == null) continue;
                groupTotals.TryGetValue(group.GroupName, out int count);
                byPin[Path.GetFileNameWithoutExtension(lnk)] = count;
            }
            _overlay.Update(byPin);

            string state = string.Join(", ", byPin.Where(kv => kv.Value > 0).OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}={kv.Value}"));
            if (state != _lastOverlayState) { Log("Badges: " + (state.Length == 0 ? "(none)" : state)); _lastOverlayState = state; }
        }

        private static void ClearTaskbar() {
            if (_overlayStarted) _overlay.Update(new Dictionary<string, int>());
            if (_lastOverlayState != "") { Log("Badges: (none)"); _lastOverlayState = ""; }
        }

        // ---------------- persistence & logging ----------------

        private static void LoadSeen() {
            try {
                if (File.Exists(SeenPath))
                    _lastSeen = JsonSerializer.Deserialize<Dictionary<string, long>>(File.ReadAllText(SeenPath))
                                ?.ToDictionary(k => k.Key, v => v.Value, StringComparer.OrdinalIgnoreCase)
                                ?? new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            }
            catch { _lastSeen = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase); }
        }

        private static void SaveSeen(bool force) {
            if (!_seenDirty) return;
            if (!force && (DateTime.UtcNow - _seenSavedAt).TotalSeconds < 30) return;
            try {
                Directory.CreateDirectory(BadgeDir);
                string tmp = SeenPath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(_lastSeen));
                File.Move(tmp, SeenPath, true);
                _seenDirty = false;
                _seenSavedAt = DateTime.UtcNow;
            }
            catch { }
        }

        private static readonly object _logLock = new object();
        internal static void Log(string msg) {
            Debug.WriteLine("[Badges] " + msg);
            try {
                lock (_logLock) {
                    Directory.CreateDirectory(BadgeDir);
                    var fi = new FileInfo(LogPath);
                    if (fi.Exists && fi.Length > 256 * 1024) File.Move(LogPath, LogPath + ".old", true);
                    File.AppendAllText(LogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {msg}{Environment.NewLine}");
                }
            }
            catch { }
        }

        private static bool DictEquals(Dictionary<string, int> a, Dictionary<string, int> b) {
            if (a.Count != b.Count) return false;
            foreach (var kv in a) if (!b.TryGetValue(kv.Key, out int v) || v != kv.Value) return false;
            return true;
        }

        // ---------------- diagnostics ----------------

        /// <summary>AppGroup.exe --badge-diag : writes what the badge engine sees, changes nothing.</summary>
        public static string RunDiagnostics() {
            var sb = new StringBuilder();
            sb.AppendLine($"AppGroup notification badge diagnostics — {DateTime.Now}");
            sb.AppendLine($"Data folder: {AppPaths.BaseDataPath}");
            ReloadConfigIfChanged();
            ScanStartMenu();
            if (_groups == null) { sb.AppendLine("No appgroups.json found."); return sb.ToString(); }
            LoadSeen();
            var s = CollectSignals();
            sb.AppendLine($"Notification store rows (toast/badge): {s.Rows.Count}");
            foreach (var r in s.Rows) sb.AppendLine($"   {r.Type,-5} {r.PrimaryId}  arrived {DateTime.FromFileTimeUtc(r.Arrival).ToLocalTime()}{(r.Type == "badge" ? "  value=" + r.BadgeValue : "")}");
            sb.AppendLine($"Top-level windows with titles: {s.Windows.Count}; foreground: {s.Foreground?.ExePath}");
            foreach (var w in s.Windows.Where(w => ParseTitleCount(w.Title) > 0))
                sb.AppendLine($"   title count {ParseTitleCount(w.Title)}: \"{w.Title}\" ({w.ExePath})");
            sb.AppendLine();

            var identityCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var itemCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var g in _groups.Values) {
                int total = ComputeGroupTotal(g.GroupName, s, identityCounts, itemCounts,
                    new HashSet<string>(StringComparer.OrdinalIgnoreCase), new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                sb.AppendLine($"Group \"{g.GroupName}\" total={total}");
                foreach (var p in g.Path.Keys) {
                    var id = GetIdentity(p);
                    itemCounts.TryGetValue(p, out int c);
                    if (id.SubgroupName != null) { sb.AppendLine($"   [{c}] {p}  -> subgroup \"{id.SubgroupName}\""); continue; }
                    sb.AppendLine($"   [{c}] {p}");
                    sb.AppendLine($"        key={id.Key}");
                    if (id.Aumids.Count > 0) sb.AppendLine($"        aumids={string.Join(", ", id.Aumids)}");
                    if (id.PackageFamilies.Count > 0) sb.AppendLine($"        packages={string.Join(", ", id.PackageFamilies)}");
                    if (id.ExePaths.Count > 0) sb.AppendLine($"        exes={string.Join(", ", id.ExePaths)}");
                    var wins = s.Windows.Where(w => ProcessMatches(id, w)).Select(w => w.Title).Where(t => t.Length > 0).Distinct().Take(4).ToList();
                    if (wins.Count > 0) sb.AppendLine($"        windows: {string.Join(" | ", wins)}");
                }
            }
            sb.AppendLine();
            sb.AppendLine("Pinned group shortcuts:");
            foreach (var (lnk, groupName, icon) in EnumeratePinnedGroups()) sb.AppendLine($"   {Path.GetFileName(lnk)} -> \"{groupName}\" icon={icon}");
            sb.AppendLine("Taskbar buttons (UI Automation):");
            sb.Append(TaskbarBadgeOverlay.DescribeButtons());

            // Sample badge renders so the artwork can be checked.
            try {
                Directory.CreateDirectory(BadgeDir);
                foreach (int n in new[] { 1, 3, 10 })
                    foreach (double sc in new[] { 1.0, 1.25, 2.0 }) {
                        int dia = (int)Math.Round((n >= 10 ? 19 : 16) * sc);
                        using var bmp = BadgeRenderer.RenderBadge(dia, n, sc);
                        bmp.Save(Path.Combine(BadgeDir, $"diag_badge_{n}_{sc:0.00}.png"), ImageFormat.Png);
                    }
                sb.AppendLine($"Sample badges written to {BadgeDir}\\diag_badge_*.png");
            }
            catch (Exception ex) { sb.AppendLine("Sample render failed: " + ex.Message); }
            return sb.ToString();
        }

        // ---------------- interop ----------------

        private static class Native {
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

        /// <summary>Minimal binding to Windows' built-in SQLite (winsqlite3.dll) — no extra dependency.</summary>
        private static class Sqlite {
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

    /// <summary>Reads/writes .lnk files through the shell's own IShellLink (keeps every other property intact).</summary>
    internal static class ShellLinkReader {
        public sealed class LinkInfo {
            public string Target, Arguments, Description, IconPath, Aumid;
        }

        [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyStore {
            [PreserveSig] int GetCount(out uint c);
            [PreserveSig] int GetAt(uint i, out ShellInterop.PROPERTYKEY key);
            [PreserveSig] int GetValue(ref ShellInterop.PROPERTYKEY key, out PROPVARIANT pv);
            [PreserveSig] int SetValue(ref ShellInterop.PROPERTYKEY key, ref PROPVARIANT pv);
            [PreserveSig] int Commit();
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROPVARIANT {
            public ushort vt; public ushort r1, r2, r3; public IntPtr p; public IntPtr p2;
        }

        [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PROPVARIANT pv);

        public static LinkInfo Read(string lnkPath) {
            object obj = null;
            try {
                obj = new ShellInterop.CShellLink();
                var link = (ShellInterop.IShellLinkW)obj;
                ((ShellInterop.IPersistFile)obj).Load(lnkPath, 0 /*STGM_READ*/);
                var info = new LinkInfo();
                var sb = new StringBuilder(1024);
                try { link.GetPath(sb, sb.Capacity, IntPtr.Zero, 0); info.Target = sb.ToString(); } catch { }
                sb.Clear();
                try { link.GetArguments(sb, sb.Capacity); info.Arguments = sb.ToString(); } catch { }
                sb.Clear();
                try { link.GetDescription(sb, sb.Capacity); info.Description = sb.ToString(); } catch { }
                sb.Clear();
                try { link.GetIconLocation(sb, sb.Capacity, out _); info.IconPath = Environment.ExpandEnvironmentVariables(sb.ToString()); } catch { }
                try {
                    if (obj is IPropertyStore ps) {
                        var key = ShellInterop.PKEY_AppUserModel_ID;
                        if (ps.GetValue(ref key, out var pv) == 0) {
                            if (pv.vt == 31 /*VT_LPWSTR*/ && pv.p != IntPtr.Zero) info.Aumid = Marshal.PtrToStringUni(pv.p);
                            PropVariantClear(ref pv);
                        }
                    }
                }
                catch { }
                return info;
            }
            catch { return null; }
            finally { if (obj != null) Marshal.ReleaseComObject(obj); }
        }
    }

    /// <summary>Draws the red notification badge used by the taskbar overlay.</summary>
    internal static class BadgeRenderer {
        private static readonly Color BadgeRed = Color.FromArgb(255, 226, 35, 52);

        /// <param name="diameter">badge size in physical pixels</param>
        /// <param name="count">1-9 = number, 10 = "9+"</param>
        /// <param name="scale">monitor DPI scale (1.0 = 96 dpi)</param>
        public static Bitmap RenderBadge(int diameter, int count, double scale) {
            var bmp = new Bitmap(diameter, diameter, PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(bmp);
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.CompositingQuality = CompositingQuality.HighQuality;

            // thin dark ring separates the badge from whatever icon is underneath
            float ring = (float)Math.Max(1.0, scale);
            var outer = new RectangleF(0, 0, diameter, diameter);
            var inner = RectangleF.Inflate(outer, -ring, -ring);
            using (var ringBrush = new SolidBrush(Color.FromArgb(150, 0, 0, 0))) g.FillEllipse(ringBrush, outer);
            using (var red = new SolidBrush(BadgeRed)) g.FillEllipse(red, inner);

            string text = count >= 10 ? "9+" : Math.Max(1, count).ToString();
            float emPx = inner.Height * (text.Length > 1 ? 0.56f : 0.70f);
            using var family = new FontFamily("Segoe UI");
            using var path = new GraphicsPath();
            path.AddString(text, family, (int)FontStyle.Bold, emPx, PointF.Empty, StringFormat.GenericTypographic);
            // Centre the glyphs' actual outline, not the font's line box: digits have no descenders,
            // so line-box centring leaves them visibly low and off to one side.
            RectangleF glyphs = path.GetBounds();
            using (var m = new Matrix()) {
                m.Translate(inner.X + inner.Width / 2f - (glyphs.X + glyphs.Width / 2f),
                            inner.Y + inner.Height / 2f - (glyphs.Y + glyphs.Height / 2f));
                path.Transform(m);
            }
            g.FillPath(Brushes.White, path);
            return bmp;
        }
    }
}
