using AppGroup.Extensibility;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Runtime.Loader;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
namespace AppGroup;

internal sealed record ExtInstallResult(bool Success, string Message, bool RestartRequired = false, string Repo = "", string? Warning = null);
/// <summary>One release in an extension's manifest "changelog" (newest first).</summary>
internal sealed record ChangelogEntry(string Version, string? Date, string[] Changes);

internal sealed record ExtPackageInfo(string Id, string Name, string Description, string Version, string? IconPath,
                                      string Author = "", string Website = "",
                                      IReadOnlyList<ChangelogEntry>? Changelog = null,
                                      string? IconGlyph = null,
                                                                          string Repo = "",   // where this package's updates come from (manifest "repo", or the host default)
                                      string[]? Capabilities = null);
/// <summary>A per-group field an extension adds to the group editor. Type: "toggle" (bool), "choice" or "text" (string).</summary>
internal sealed record GroupField(string Key, string Type, string Label, string Description,
                                  object? Default, string[] Options, string? LegacyKey, bool Render = true);

/// <summary>One place an element goes. Slot: home.header, home.menu, editor.header, editor.footer, editor.customize, editor.item (the badge area of every item row in the group editor), or editor.tab.&lt;key&gt; for a tab the same extension declared in "tabs" (stored as editor.tab.&lt;extId&gt;.&lt;key&gt;). Align: "left", "center", "right" or "stretch"; null = the slot's default. "left" also picks the left lane in slots that have one.</summary>
internal sealed record ElementPlacement(string Slot, string Position, string? Anchor, int Order, string Orientation, string? Align = null);

/// <summary>A tab an extension adds to the Customize dialog ("tabs"). Slot is the internal slot its elements are placed in.
/// ShowWhen: "always", "hasItems" (the group has items), "hasGroups" (it holds another group) or "hasFolders" (it holds a folder).
/// Order: lower is further left. A tab without "order" goes after every tab that has one.
internal sealed record TabDef(string Key, string Title, string ShowWhen, string Slot, int? Order = null);
/// <summary>A XAML file an extension ships, and where it goes. RequiresGroup: never placed on Home.</summary>
internal sealed record ElementDef(string Key, string Xaml, bool RequiresGroup, List<ElementPlacement> Placements);

internal sealed class ExtensionEntry {
    public string Id = "", Dir = "", DllBase = "", Name = "", Description = "", Version = "";
    public string? IconPath;
    public string? IconGlyph;
    public string Author = "", Website = "";
    public bool Reviewed;   // bundled or downloaded from the official repo's releases; never read from the manifest
    public string Repo = "iandiv/AppGroup";   // where this extension's releases are published; manifest "repo" overrides it
    public List<ChangelogEntry> Changelog = new();
    public string[] Handles = Array.Empty<string>();
    public List<ExtensionSetting> Settings = new();
    public Dictionary<string, string> EnabledWhen = new();   // setting key -> manifest "enabledWhen" ("toggleKey" or "!toggleKey")
    public List<GroupField> GroupFields = new();
    public List<ElementDef> Elements = new();
    public List<TabDef> Tabs = new();
    public bool Startup;                       // manifest "activation": "startup" -> loaded at launch
    public bool Enabled = true;
    public IAppGroupExtension? Instance;
    public string DllPath => Path.Combine(Dir, DllBase + ".dll");
    public string SettingsFile => Path.Combine(ExtensionManager.UserRoot, Path.GetFileName(Dir), "settings.json");
    /// <summary>XAML/dependency resource folder. Next to the exe in portable mode, else under the user folder (the exe folder is read-only).</summary>
    public string ResDir => AppPaths.UsePortableMode
        ? Path.Combine(AppContext.BaseDirectory, DllBase)
        : Path.Combine(ExtensionManager.UserRoot, ".res", DllBase);
    /// <summary>Compiled XAML (.xbf) is always resolved next to the exe, so that folder exists there in non-portable mode too.</summary>
    public string ExeResDir => Path.Combine(AppContext.BaseDirectory, DllBase);
    public string[] Decorates = Array.Empty<string>();
    public string[] Intercepts = Array.Empty<string>();
    public string[] Observes = Array.Empty<string>();
    public string[] Capabilities = Array.Empty<string>();
}

internal static class ExtensionManager {
    /// <summary>Highest manifest "contract" number this host understands.</summary>
    public const int ContractVersion = 2;
    /// <summary>Name of the extension that was running when the last session died (it is now disabled). Null when nobody was blamed.</summary>
    public static string? BlamedName { get; private set; }
    /// <summary>Writable: settings.json, markers, logs and extensions installed from an .agx.</summary>
    public static string UserRoot => AppPaths.ExtensionDataPath;
    private static string Pending => Path.Combine(UserRoot, ".pending");

    private static volatile Dictionary<string, ExtensionEntry> _all = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, byte> _loadedIds = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Regex _idRx = new(@"^[A-Za-z0-9._-]+$");

    /// <summary>Raised after discovery data changed (install, uninstall). May fire on any thread.</summary>
    public static event Action? Changed;

    /// <summary>(extensionId, action, a, b). May fire on any thread; marshal to the UI thread before touching UI.</summary>
    public static event Action<string, string, string, string>? ActionRequested;

    // ───────────── protection: an extension runs in this process, so its errors must not take the app down ─────────────
    //
    // 1. Every host -> extension call goes through Safe / SafeDo: an exception is logged and counted.
    // 2. After MaxFaults errors the extension is disabled (saved in its settings.json). Re-enabling resets the count.
    // 3. InstallCrashGuards() attributes what escapes a try/catch (async void, event handlers, background tasks) to an extension.
    // 4. Active(): while the host is inside an extension call, a memory-mapped marker names it. If the process dies
    //    mid-call, the next start disables only that extension.
    // 5. A watchdog thread restarts the app when an extension call hangs the UI thread.
    // 6. Safe mode: if the last session did not exit cleanly and nobody can be blamed, no extension is loaded this session.

    private const int MaxFaults = 3;
    private static readonly ConcurrentDictionary<string, int> _faults = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, byte> _pendingRestart = new(StringComparer.OrdinalIgnoreCase);
    private static bool _guardsInstalled;

    /// <summary>Raised (any thread) when an extension was disabled after too many errors.</summary>
    public static event Action<string>? Faulted;
    public static bool IsFaulted(string id) => _faults.TryGetValue(id, out var n) && n >= MaxFaults;

    /// <summary>An update was installed over a DLL that is already loaded: the new version applies after a restart.</summary>
    public static bool IsPendingRestart(string id) => _pendingRestart.ContainsKey(id);

    /// <summary>True when the previous session ended without a clean Shutdown() and no extension could be blamed: extensions are not loaded this session.</summary>
    public static bool SafeMode { get; private set; }
    private static string RunningMarker => Path.Combine(UserRoot, ".running");
    private static string ActiveMarker => Path.Combine(UserRoot, ".active");

    // ── active scope: which extension is the host calling right now ──

    private static readonly List<string> _active = new();
    private static long _activeSince;
    private static string? _activeTrace;
    private static MemoryMappedViewAccessor? _marker;

    /// <summary>Disposing it ends the scope. A default(Scope) does nothing.</summary>
    internal readonly struct Scope : IDisposable {
        private readonly string? _id;
        public Scope(string id) { _id = id; }
        public void Dispose() {
            if (_id == null) return;
            lock (_active) {
                int i = _active.LastIndexOf(_id);
                if (i >= 0) _active.RemoveAt(i);
                Publish();
            }
        }
    }
    internal static string[] CapabilitiesOf(JsonObject n) {
        bool Has(string key, string value) => n[key]?.AsArray()
            .Any(x => string.Equals(x?.GetValue<string>(), value, StringComparison.OrdinalIgnoreCase)) == true;
        var list = new List<string>();
        if (Has("handles", "folder")) list.Add("Opens folders as a popup");
        if (Has("handles", "group")) list.Add("Opens nested groups as a popup");
        if (Has("decorates", "popup.item")) list.Add("Sees the path and arguments of every popup item");
        if (Has("intercepts", "popup.item.click")) list.Add("Can stop a click on a popup item from launching it");
        if (Has("observes", "popup.item.click")) list.Add("Is told when a popup item is clicked");
        if ((n["elements"]?.AsArray().Count ?? 0) > 0 || (n["tabs"]?.AsArray().Count ?? 0) > 0)
            list.Add("Adds its own interface inside AppGroup's windows");
        if (string.Equals(n["activation"]?.GetValue<string>(), "startup", StringComparison.OrdinalIgnoreCase)
            || (n["groupFields"]?.AsArray().Count ?? 0) > 0)
            list.Add("Runs in the background from startup");
        return list.ToArray();
    }
    /// <summary>Marks the extension as "being called". Nested scopes are fine: the innermost one is blamed after a crash.</summary>
    internal static Scope Active(ExtensionEntry e) {
        lock (_active) {
            _active.Add(e.Id);
            _activeSince = Environment.TickCount64;
            _activeTrace = Environment.StackTrace;
            Publish();
        }
        return new Scope(e.Id);
    }

    // Caller holds the _active lock. The length byte is written last, so a half-written id reads as "nothing active".
    private static void Publish() {
        try {
            if (_marker == null) return;
            if (_active.Count == 0) { _marker.Write(0, (byte)0); return; }
            var id = System.Text.Encoding.UTF8.GetBytes(_active[^1]);
            if (id.Length > 200) return;
            _marker.WriteArray(1, id, 0, id.Length);
            _marker.Write(0, (byte)id.Length);
        }
        catch { }
    }

    private static string? ReadActiveId() {   // startup only, before OpenMarker
        try {
            if (!File.Exists(ActiveMarker)) return null;
            var b = File.ReadAllBytes(ActiveMarker);
            if (b.Length < 2 || b[0] == 0 || b[0] > b.Length - 1) return null;
            return System.Text.Encoding.UTF8.GetString(b, 1, b[0]);
        }
        catch { return null; }
    }

    private static void OpenMarker() {
        try {
            Directory.CreateDirectory(UserRoot);
            var fs = new FileStream(ActiveMarker, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite);
            fs.SetLength(256);
            var mmf = MemoryMappedFile.CreateFromFile(fs, null, 256, MemoryMappedFileAccess.ReadWrite,
                                                      HandleInheritability.None, leaveOpen: false);
            _marker = mmf.CreateViewAccessor(0, 256);
            _marker.Write(0, (byte)0);   // nothing active yet
        }
        catch (Exception ex) { Debug.WriteLine($"Active marker: {ex.Message}"); }
    }
    /// <summary>Reads which extension was active when the last session died, disables it, and starts a fresh marker.</summary>
    private static bool BlameActive() {
        try {
            string? id = ReadActiveId();
            OpenMarker();   // must come after the read: it resets the file
            if (id == null || !_all.TryGetValue(id, out var e)) return false;
            e.Enabled = false;
            WriteBool(e.SettingsFile, "enabled", false);
            BlamedName = string.IsNullOrWhiteSpace(e.Name) ? e.Id : e.Name;   // new
            Debug.WriteLine($"{e.Id}: disabled, the last session ended while it was running");
            return true;
        }
        catch { return false; }
    }

    internal static ExtensionEntry? Attribute(Exception ex) {
        if (ex is AggregateException agg)
            foreach (var inner in agg.InnerExceptions) if (Attribute(inner) is { } a) return a;
        foreach (var f in new StackTrace(ex, false).GetFrames() ?? Array.Empty<StackFrame>()) {
            var asm = f.GetMethod()?.DeclaringType?.Assembly;
            if (asm == null) continue;
            var hit = _all.Values.FirstOrDefault(x => x.Instance != null && x.Instance.GetType().Assembly == asm);
            if (hit != null) return hit;
        }
        return ex.InnerException != null ? Attribute(ex.InnerException) : null;
    }

    /// <summary>Counts an error for the extension and disables it after MaxFaults. Also callable from the host (e.g. ElementHost).</summary>
    public static void ReportFault(ExtensionEntry e, Exception ex) {
        Debug.WriteLine($"Fault {e.Id}: {ex}");
        if (_faults.AddOrUpdate(e.Id, 1, (_, n) => n + 1) < MaxFaults) return;
        if (!e.Enabled) return;
        e.Enabled = false;
        WriteBool(e.SettingsFile, "enabled", false);
        Faulted?.Invoke(e.Id);
        try { e.Instance?.CloseAll(); } catch { }
        DialogService.ShowNotice(Loc.T("ExtTurnedOffTitle"),
            Loc.T("ExtTurnedOffHeading", string.IsNullOrWhiteSpace(e.Name) ? e.Id : e.Name),
            Loc.T("ExtTurnedOffBody", MaxFaults));
        Debug.WriteLine($"{e.Id}: disabled after {MaxFaults} errors");
    }

    private static T Safe<T>(ExtensionEntry e, Func<T> call, T fallback) {
        try { using var scope = Active(e); return call(); }
        catch (Exception ex) { ReportFault(e, ex); return fallback; }
    }

    private static void SafeDo(ExtensionEntry e, Action call) {
        try { using var scope = Active(e); call(); }
        catch (Exception ex) { ReportFault(e, ex); }
    }

    /// <summary>Call once at startup, as early as possible. Attributes errors that no try/catch caught.</summary>
    public static void InstallCrashGuards() {
        if (_guardsInstalled) return;
        _guardsInstalled = true;
        // The runtime still ends the process after this one; it can only record who was to blame.
        AppDomain.CurrentDomain.UnhandledException += (_, e) => {
            try {
                File.AppendAllText(Path.Combine(UserRoot, "watchdog.log"),
     $"{DateTime.Now:HH:mm:ss.fff} UNHANDLED {e.ExceptionObject}{Environment.NewLine}");
            }
            catch { }

            Debug.WriteLine($"Unhandled: {e.ExceptionObject}");
            if (e.ExceptionObject is Exception ex && Attribute(ex) is { } x) {
                WriteBool(x.SettingsFile, "enabled", false);                 // persist before the process dies
                try { File.Delete(RunningMarker); } catch { }                // culprit known: next start is not safe mode
            }
        };
        TaskScheduler.UnobservedTaskException += (_, e) => {
            Debug.WriteLine($"Unobserved task: {e.Exception}");
            if (Attribute(e.Exception) is { } x) ReportFault(x, e.Exception);
            e.SetObserved();
        };
        if (Application.Current != null)
            Application.Current.UnhandledException += (_, e) => {
                Debug.WriteLine($"UI unhandled: {e.Exception}");
                if (Attribute(e.Exception) is { } x) ReportFault(x, e.Exception);
                e.Handled = true;  // swallows host errors too; use e.Handled = x != null to crash on host bugs instead.
            };
    }

    // ── hang watchdog ──
    // A hang cannot be caught on the UI thread, so another thread watches it. If an extension call has been
    // active for 10 s AND the UI thread has stopped pumping, that extension is disabled and the app restarts.

    private static long _beat = Environment.TickCount64;
    private static bool _watchdogStarted;

    private static void StartWatchdog() {   // UI thread
        if (_watchdogStarted) return;
        _watchdogStarted = true;

        var timer = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(1);
        timer.Tick += (_, _) => _beat = Environment.TickCount64;
        timer.Start();

        new Thread(() => {
            while (true) {
                Thread.Sleep(2000);
                if (Debugger.IsAttached) continue;   // a breakpoint inside an extension is not a hang
                string? id; long since;
                lock (_active) { id = _active.Count > 0 ? _active[^1] : null; since = _activeSince; }
                long now = Environment.TickCount64;
                if (id == null || now - since < 10_000 || now - _beat < 10_000) continue;

                if (_all.TryGetValue(id, out var e)) WriteBool(e.SettingsFile, "enabled", false);
                try { File.Delete(RunningMarker); } catch { }   // culprit known: next start is not safe mode
                try {
                    string all, trace;
                    lock (_active) { all = string.Join(",", _active); trace = _activeTrace ?? ""; }
                    File.AppendAllText(Path.Combine(UserRoot, "watchdog.log"),
                        $"{DateTime.Now:HH:mm:ss.fff} blamed={id} activeFor={now - since}ms uiSilent={now - _beat}ms stack=[{all}]{Environment.NewLine}{trace}{Environment.NewLine}");
                }
                catch { }
                RestartFromAnyThread();
            }
        }) { IsBackground = true, Name = "ExtWatchdog" }.Start();
    }

    private static void RestartFromAnyThread() {
        try {
            string exe = Environment.ProcessPath!;
            string Q(string s) => s.Replace("'", "''");
            Process.Start(new ProcessStartInfo("powershell.exe",
                $"-NoProfile -WindowStyle Hidden -Command \"Wait-Process -Id {Environment.ProcessId} -ErrorAction SilentlyContinue; " +
                $"Start-Process -FilePath '{Q(exe)}' -WorkingDirectory '{Q(Path.GetDirectoryName(exe)!)}'\"") {
                UseShellExecute = false,
                CreateNoWindow = true
            });
        }
        catch { }
        Environment.Exit(1);
    }

    // ───────────── discovery: manifests only, no DLL is loaded ─────────────
    public static ExtensionEntry? Get(string id) => _all.TryGetValue(id, out var e) ? e : null;
    /// <summary>Every discovered extension (a snapshot: Discover() replaces the dictionary instead of changing it).</summary>
    public static IReadOnlyCollection<ExtensionEntry> All => _all.Values;

    /// <summary>Call on the UI thread. Returns false when nothing handles the kind or the DLL failed to load.</summary>
    public static async Task<bool> ShowAsync(ShowRequest request, ElementTheme? theme = null) {
        var e = Find(request.Kind); if (e == null) return false;
        var x = Load(e); if (x == null) return false;
        try {
            Task t;
            // Only the synchronous part is scoped: the extension's continuations run later, and must not be blamed for other code.
            using (Active(e)) {
                x.Configure(BuildSettings(e, theme ?? App.CurrentTheme));
                t = x.ShowAsync(request);
            }
            await t;
        }
        catch (Exception ex) { Debug.WriteLine($"Show {e.Id}: {ex.Message}"); ReportFault(e, ex); }
        return true;
    }

    private static HostSettings BuildSettings(ExtensionEntry e, ElementTheme theme) {
        var s = SettingsHelper.GetCurrentSettings();
        return new HostSettings {
            WindowSlide = s.EnableWindowSlideAnimation,
            ContentSlide = s.EnableContentSlideAnimation,
            Theme = theme,
            LaunchAll = s.EnableLaunchAll,
            Own = e.Settings.Where(d => d.Type == "toggle").ToDictionary(d => d.Key, d => ReadBool(e.SettingsFile, d.Key, d.Default)),
            OwnValues = e.Settings.ToDictionary(d => d.Key, d => (object?)ReadValue(e.SettingsFile, d))
        };
    }
    // Written by InstallCore. It cannot come from a package (only "<dllBase>.*" files are copied there), and every install
    // removes it (RemoveFiles keeps only settings.json).
    private const string ReviewedMarker = ".reviewed";

    public static IReadOnlyCollection<ExtensionEntry> Discover() {
        var previous = _all;
        var fresh = new Dictionary<string, ExtensionEntry>(StringComparer.OrdinalIgnoreCase);

        SeedShipped();   // pre-installed extensions are installed into UserRoot once, so every extension is installed the same way
        var dirs = new[] { UserRoot }.Where(Directory.Exists).SelectMany(r => Directory.GetDirectories(r)).ToList();
        {
            foreach (var dir in dirs) {
                if (Path.GetFileName(dir).StartsWith('.')) continue;
                var mf = Directory.GetFiles(dir, "*.Extension.json").FirstOrDefault();
                if (mf == null) continue;
                string dllBase = Path.GetFileNameWithoutExtension(mf);          // e.g. "FolderPopup.Extension"
                if (!File.Exists(Path.Combine(dir, dllBase + ".dll"))) continue;
                try {
                    var n = JsonNode.Parse(File.ReadAllText(mf))!.AsObject();
                    if ((n["contract"]?.GetValue<int>() ?? 1) > ContractVersion) continue;   // needs a newer host

                    var e = new ExtensionEntry {
                        Dir = dir,
                        DllBase = dllBase,
                        Id = n["id"]!.GetValue<string>(),
                        Name = n["name"]?.GetValue<string>() ?? Path.GetFileName(dir),
                        Description = n["description"]?.GetValue<string>() ?? "",
                        Version = n["version"]?.GetValue<string>() ?? "",
                        Handles = n["handles"]?.AsArray().Select(x => x!.GetValue<string>()).ToArray()
                                  ?? Array.Empty<string>(),
                    };
                    e.Author = n["author"]?.GetValue<string>() ?? "";
                    e.Website = n["website"]?.GetValue<string>() ?? "";
                    e.Reviewed = File.Exists(Path.Combine(dir, ReviewedMarker));
                    string repo = n["repo"]?.GetValue<string>() ?? "";
                    if (Regex.IsMatch(repo, @"^[A-Za-z0-9._-]+/[A-Za-z0-9._-]+$")) e.Repo = repo;
                    e.Changelog = ParseChangelog(n["changelog"]);
                    SeedSettings(e);
                    e.Enabled = ReadBool(e.SettingsFile, "enabled", true);
                    e.IconGlyph = n["iconGlyph"]?.GetValue<string>();
                    var icon = n["icon"]?.GetValue<string>() ?? dllBase + ".png";   // same default as the old bridges

                    if (File.Exists(Path.Combine(dir, icon))) e.IconPath = Path.Combine(dir, icon);

                    foreach (var s in n["settings"]?.AsArray() ?? new JsonArray()) {
                        var setting = ParseSetting(s);   // a missing "key" throws: the whole manifest is skipped, as before
                        if (setting == null) continue;
                        e.Settings.Add(setting);
                        string when = s!["enabledWhen"]?.GetValue<string>()?.Trim() ?? "";
                        if (when.Length > 0) e.EnabledWhen[setting.Key] = when;
                    }

                    e.Startup = string.Equals(n["activation"]?.GetValue<string>(), "startup", StringComparison.OrdinalIgnoreCase);
                    e.Decorates = n["decorates"]?.AsArray().Select(x => x!.GetValue<string>().ToLowerInvariant())
                  .Where(t => { bool ok = _decorateTargets.Contains(t); if (!ok) Debug.WriteLine($"Decorates {e.Id}: unknown target '{t}'"); return ok; })
                  .ToArray() ?? Array.Empty<string>();
                    e.Intercepts = n["intercepts"]?.AsArray().Select(x => x!.GetValue<string>().ToLowerInvariant())
                    .Where(t => { bool ok = _interceptTargets.Contains(t); if (!ok) Debug.WriteLine($"Intercepts {e.Id}: unknown target '{t}'"); return ok; })
                    .ToArray() ?? Array.Empty<string>();
                    e.Observes = n["observes"]?.AsArray().Select(x => x!.GetValue<string>().ToLowerInvariant())
                    .Where(t => { bool ok = _interceptTargets.Contains(t); if (!ok) Debug.WriteLine($"Observes {e.Id}: unknown target '{t}'"); return ok; })
                    .ToArray() ?? Array.Empty<string>();

                    e.Capabilities = CapabilitiesOf(n);
                    foreach (var g in n["groupFields"]?.AsArray() ?? new JsonArray()) {
                        string key = g!["key"]!.GetValue<string>();
                        string type = (g["type"]?.GetValue<string>() ?? "toggle").ToLowerInvariant();
                        if (type is not ("toggle" or "choice" or "text")) continue;   // unknown type: skip it
                        var options = g["options"]?.AsArray().Select(x => x!.GetValue<string>()).ToArray() ?? Array.Empty<string>();
                        object? def = type == "toggle" ? g["default"]?.GetValue<bool>() ?? false
                                    : g["default"]?.GetValue<string>() ?? (type == "choice" && options.Length > 0 ? options[0] : "");
                        e.GroupFields.Add(new GroupField(key, type, g["label"]?.GetValue<string>() ?? key,
                            g["description"]?.GetValue<string>() ?? "", def, options, g["legacyKey"]?.GetValue<string>(),
                            g["render"]?.GetValue<bool>() ?? true));
                    }

                    foreach (var t in n["tabs"]?.AsArray() ?? new JsonArray()) {   // before "elements": a placement may name one of these tabs
                        var tab = ParseTab(e, t);
                        if (tab != null) e.Tabs.Add(tab);
                    }

                    foreach (var el in n["elements"]?.AsArray() ?? new JsonArray()) {
                        var def = ParseElement(e, el);
                        if (def != null) e.Elements.Add(def);
                    }

                    if (previous.TryGetValue(e.Id, out var old)) e.Instance = old.Instance;   // keep loaded instance
                    fresh[e.Id] = e;
                }
                catch (Exception ex) { Debug.WriteLine($"Manifest {mf}: {ex.Message}"); }
            }
        }

        _all = fresh;
        return fresh.Values;
    }

    // ───────────── changelog ─────────────
    //
    //   "changelog": [ { "version": "1.0.5", "date": "2026-11-11", "changes": [ "text", ... ] }, ... ]   newest first
    //
    // A bad entry is skipped; it never stops the rest of the manifest.

    private static List<ChangelogEntry> ParseChangelog(JsonNode? n) {
        var list = new List<ChangelogEntry>();
        if (n is not JsonArray arr) return list;
        foreach (var c in arr) {
            try {
                string v = c?["version"]?.GetValue<string>() ?? "";
                var changes = c?["changes"]?.AsArray().Select(x => x?.GetValue<string>() ?? "").Where(s => s.Length > 0).ToArray()
                              ?? Array.Empty<string>();
                if (v.Length == 0 || changes.Length == 0) continue;
                list.Add(new ChangelogEntry(v, c?["date"]?.GetValue<string>(), changes));
            }
            catch (Exception ex) { Debug.WriteLine($"Changelog entry: {ex.Message}"); }
        }
        return list;
    }

    /// <summary>What the install dialog shows: only the changelog entry of the version being installed. None if that version has no entry.</summary>
    public static IReadOnlyList<ChangelogEntry> ChangesFor(IReadOnlyList<ChangelogEntry> log, string? target) {
        static bool Parse(string? s, out Version v) => Version.TryParse(s?.TrimStart('v', 'V'), out v!);
        if (!Parse(target, out var tgt)) return Array.Empty<ChangelogEntry>();
        return log.Where(c => Parse(c.Version, out var v) && v == tgt).ToList();
    }

    // ───────────── elements: XAML an extension places in the UI ─────────────
    //
    //   "elements": [ { "key", "xaml", "requires": "group",
    //                   "placements": [ { "slot", "position", "anchor", "order", "orientation", "align" } ] } ]
    //
    // "align": "left" | "center" | "right" | "stretch"; omitted/unknown = null = the slot's default.
    // Vertical areas apply it as the element's HorizontalAlignment; "left" picks the left lane in slots that have one.
    // "editor.item" is a horizontal strip after the item's name in each row: one copy of the element per row, with ElementContext.Item set.
    // A bad element or placement is skipped and logged; it never stops the rest of the manifest.

    private static readonly HashSet<string> _slots = new(StringComparer.OrdinalIgnoreCase)
      { "home.header", "home.menu", "editor.header", "editor.footer", "editor.customize", "editor.item" };
    private static readonly string[] _tabShowWhen = { "always", "hasItems", "hasGroups", "hasFolders" };
    private const string TabSlotPrefix = "editor.tab.";

    //   "tabs": [ { "key", "title", "showWhen", "order" } ]   -> a tab in the Customize dialog; its elements use "slot": "editor.tab.<key>".

    private static TabDef? ParseTab(ExtensionEntry e, JsonNode? n) {
        try {
            string key = n?["key"]?.GetValue<string>() ?? "";
            string title = n?["title"]?.GetValue<string>() ?? "";
            if (key.Length == 0 || !key.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') || e.Tabs.Any(x => x.Key == key)) {
                Debug.WriteLine($"Tab {e.Id}: missing, invalid or duplicate key '{key}' (letters, digits and '-' only)");
                return null;
            }
            if (string.IsNullOrWhiteSpace(title)) { Debug.WriteLine($"Tab {e.Id}/{key}: missing title"); return null; }
            string asked = n?["showWhen"]?.GetValue<string>() ?? "always";
            string? when = _tabShowWhen.FirstOrDefault(x => x.Equals(asked, StringComparison.OrdinalIgnoreCase));
            if (when == null) { Debug.WriteLine($"Tab {e.Id}/{key}: unknown showWhen '{asked}', using 'always'"); when = "always"; }
            // The slot carries the extension id, so two extensions that use the same key get separate tabs.
            return new TabDef(key, title.Trim(), when, $"{TabSlotPrefix}{e.Id}.{key}".ToLowerInvariant(),   // lowercase like every placement slot
      n?["order"]?.GetValue<int>());   // null when omitted: sorts last
        }
        catch (Exception ex) { Debug.WriteLine($"Tab {e.Id}: {ex.Message}"); return null; }
    }

    /// <summary>The Customize-dialog tabs of enabled extensions: by "order", then extension id, then declaration order. None in safe mode.</summary>
    public static IReadOnlyList<(ExtensionEntry Ext, TabDef Tab)> Tabs() =>
        SafeMode ? new List<(ExtensionEntry, TabDef)>() :
        _all.Values.Where(x => x.Enabled).SelectMany(x => x.Tabs.Select(t => (Ext: x, Tab: t)))
           .OrderBy(t => t.Tab.Order.HasValue ? 0 : 1)
.ThenBy(t => t.Tab.Order ?? 0)
.ThenBy(t => t.Ext.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();
    private static readonly HashSet<string> _positions = new(StringComparer.OrdinalIgnoreCase)
        { "start", "end", "before", "after" };

    private static ElementDef? ParseElement(ExtensionEntry e, JsonNode? n) {
        try {
            string key = n?["key"]?.GetValue<string>() ?? "";
            string xaml = n?["xaml"]?.GetValue<string>() ?? "";
            if (key.Length == 0 || e.Elements.Any(x => x.Key == key)) {
                Debug.WriteLine($"Element {e.Id}: missing or duplicate key '{key}'");
                return null;
            }
            // The installer only copies <dllBase>.* files, and the file must sit in the extension folder.
            if (xaml.Length == 0 || xaml != Path.GetFileName(xaml) || !xaml.StartsWith(e.DllBase + ".", StringComparison.OrdinalIgnoreCase)) {
                Debug.WriteLine($"Element {e.Id}/{key}: xaml must be a file name starting with '{e.DllBase}.'");
                return null;
            }

            bool needsGroup = string.Equals(n?["requires"]?.GetValue<string>(), "group", StringComparison.OrdinalIgnoreCase);
            var placements = new List<ElementPlacement>();
            foreach (var p in n?["placements"]?.AsArray() ?? new JsonArray()) {
                string slot = p?["slot"]?.GetValue<string>() ?? "";
                if (slot.StartsWith(TabSlotPrefix, StringComparison.OrdinalIgnoreCase)) {
                    // "editor.tab.<key>" names one of this extension's own tabs; it is stored under the tab's internal slot.
                    string tabKey = slot.Substring(TabSlotPrefix.Length);
                    var tab = e.Tabs.FirstOrDefault(t => t.Key == tabKey);
                    if (tab == null) { Debug.WriteLine($"Element {e.Id}/{key}: no tab '{tabKey}' declared in \"tabs\""); continue; }
                    slot = tab.Slot;
                }
                else if (!_slots.Contains(slot)) { Debug.WriteLine($"Element {e.Id}/{key}: unknown slot '{slot}'"); continue; }
                string position = (p?["position"]?.GetValue<string>() ?? "end").ToLowerInvariant();
                if (!_positions.Contains(position)) { Debug.WriteLine($"Element {e.Id}/{key}: unknown position '{position}'"); continue; }
                if (needsGroup && slot.StartsWith("home.", StringComparison.OrdinalIgnoreCase)) {
                    Debug.WriteLine($"Element {e.Id}/{key}: requires a group, so it is not placed in '{slot}'");
                    continue;
                }
                string orientation = string.Equals(p?["orientation"]?.GetValue<string>(), "vertical", StringComparison.OrdinalIgnoreCase)
                    ? "vertical" : "inline";
                string? align = p?["align"]?.GetValue<string>()?.ToLowerInvariant();
                if (align is not ("left" or "center" or "right" or "stretch")) align = null;   // omitted/unknown: the slot's default
                placements.Add(new ElementPlacement(slot.ToLowerInvariant(), position, p?["anchor"]?.GetValue<string>(),
                    p?["order"]?.GetValue<int>() ?? 0, orientation, align));
            }
            if (placements.Count == 0) { Debug.WriteLine($"Element {e.Id}/{key}: no valid placements"); return null; }
            return new ElementDef(key, xaml, needsGroup, placements);
        }
        catch (Exception ex) { Debug.WriteLine($"Element {e.Id}: {ex.Message}"); return null; }
    }

    /// <summary>Placements in one slot, for enabled extensions: by "order", then load order. None in safe mode.</summary>
    public static IReadOnlyList<(ExtensionEntry Ext, ElementDef Element, ElementPlacement Placement)> Elements(string slot) =>
        SafeMode ? new List<(ExtensionEntry, ElementDef, ElementPlacement)>() :
        _all.Values.Where(x => x.Enabled)
            .SelectMany(x => x.Elements.SelectMany(d => d.Placements
                .Where(p => p.Slot == slot)
                .Select(p => (Ext: x, Element: d, Placement: p))))
            .OrderBy(t => t.Placement.Order)
            .ToList();

    /// <summary>The loaded extension (loads its DLL on first use). Null when disabled, in safe mode, or it failed to load.</summary>
    public static IAppGroupExtension? InstanceOf(ExtensionEntry e) => e.Enabled ? Load(e) : null;

    // ───────────── lazy load ─────────────

    // ───────────── dependencies ─────────────
    //
    // An extension's extra DLLs live in <AppBase>\<AssemblyName>\ (the resources folder the installer copies).
    // The default load context does not look there, so this handler does. It runs only when the runtime could NOT
    // find an assembly itself, so it never replaces anything the host or .NET already provides.

    private static int _resolverInstalled;

    private static void EnsureDependencyResolver() {
        if (Interlocked.Exchange(ref _resolverInstalled, 1) == 0)
            AssemblyLoadContext.Default.Resolving += ResolveDependency;
    }

    private static Assembly? ResolveDependency(AssemblyLoadContext ctx, AssemblyName name) {
        try {
            string? simple = name.Name;
            if (string.IsNullOrEmpty(simple) || simple != Path.GetFileName(simple)) return null;   // plain names only
            if (!string.IsNullOrEmpty(name.CultureName) && name.CultureName != "neutral") return null;   // no satellite assemblies

            // The host wins: if this name is already loaded, do not load a second copy.
            foreach (var a in ctx.Assemblies)
                if (string.Equals(a.GetName().Name, simple, StringComparison.OrdinalIgnoreCase)) return null;

            foreach (var e in _all.Values) {
                string path = Path.Combine(e.ResDir, simple + ".dll");
                if (!File.Exists(path)) continue;
                var found = AssemblyName.GetAssemblyName(path).Version;
                if (name.Version != null && found != null && found < name.Version) continue;   // too old for the caller
                return ctx.LoadFromAssemblyPath(path);
            }
        }
        catch (Exception ex) { Debug.WriteLine($"Dependency {name.Name}: {ex.Message}"); }
        return null;
    }

    private static IAppGroupExtension? Load(ExtensionEntry e) {
        if (e.Instance != null) return e.Instance;
        if (SafeMode) return null;   // last session did not exit cleanly: load nothing until a clean run
        try {
            using var scope = Active(e);
            EnsureDependencyResolver();
            var type = Assembly.LoadFrom(e.DllPath).GetExportedTypes()
                .First(t => typeof(IAppGroupExtension).IsAssignableFrom(t) && !t.IsAbstract);
            var inst = (IAppGroupExtension)Activator.CreateInstance(type)!;   // needs a parameterless constructor
            inst.ActionRequested += (a, b, c) => ActionRequested?.Invoke(e.Id, a, b, c);
            _loadedIds[e.Id] = 0;
            return e.Instance = inst;
        }
        catch (Exception ex) { Debug.WriteLine($"Load {e.Id}: {ex}"); ReportFault(e, ex); return null; }
    }
    private static readonly HashSet<string> _decorateTargets = new(StringComparer.OrdinalIgnoreCase) { "popup.item" };

    private static IEnumerable<ExtensionEntry> Decorators(string target) =>
        SafeMode ? Enumerable.Empty<ExtensionEntry>()
                 : _all.Values.Where(e => e.Enabled && e.Decorates.Contains(target, StringComparer.OrdinalIgnoreCase))
                              .OrderBy(e => e.Id, StringComparer.OrdinalIgnoreCase);   // fixed order: the winner of a shared badge slot is the same on every machine

    public static bool HasDecorators(string target) => Decorators(target).Any();

    /// <summary>
    /// Asks every enabled decorator of the target. There are two slots per item: the bar under the icon (the default shape)
    /// and the round dot on the icon's corner (a badge with <c>Shape = "dot"</c>). In each slot the first non-null badge wins, in extension id order,
    /// so a running indicator and a notification badge no longer hide each other.
    /// </summary>
    public static (ItemBadge?[] Bar, ItemBadge?[] Dot) GetItemBadges(string target, IReadOnlyList<ItemInfo> items) {
        var bar = new ItemBadge?[items.Count];
        var dot = new ItemBadge?[items.Count];
        foreach (var e in Decorators(target).ToList()) {
            if (InstanceOf(e) is not IItemDecorator d) continue;
            var res = Safe(e, () => d.GetBadges(items), (ItemBadge?[]?)null);
            if (res == null) continue;
            for (int i = 0; i < items.Count && i < res.Length; i++) {
                var b = res[i];
                if (b == null) continue;
                if (string.Equals(b.Shape, "dot", StringComparison.OrdinalIgnoreCase)) dot[i] ??= b;
                else bar[i] ??= b;
            }
        }
        return (bar, dot);
    }

    private static readonly HashSet<string> _interceptTargets = new(StringComparer.OrdinalIgnoreCase) { "popup.item.click" };

    /// <summary>
    /// Tells every enabled observer about the click (none can stop it), then asks the interceptors: the first one that returns true wins and the host must not launch.
    /// Both are called in extension id order. Returns true if an interceptor handled the click. Call on the UI thread.
    /// </summary>
    public static bool TryHandleItemClick(string target, ItemInfo item) {
        if (SafeMode) return false;

        foreach (var e in _all.Values.Where(x => x.Enabled && x.Observes.Contains(target, StringComparer.OrdinalIgnoreCase))
                                     .OrderBy(x => x.Id, StringComparer.OrdinalIgnoreCase).ToList()) {
            var inst = InstanceOf(e);
            if (inst is not IItemClickObserver o) continue;
            SafeDo(e, () => { inst.Configure(BuildSettings(e, App.CurrentTheme)); o.ItemClicked(item); });
        }

        var list = _all.Values.Where(x => x.Enabled && x.Intercepts.Contains(target, StringComparer.OrdinalIgnoreCase))
                              .OrderBy(x => x.Id, StringComparer.OrdinalIgnoreCase).ToList();
        Debug.WriteLine($"TryHandleItemClick: {list.Count} interceptor(s)");
        foreach (var e in list) {
            var x = InstanceOf(e);
            Debug.WriteLine($"  {e.Id}: isHandler={x is IItemClickHandler} dll={x?.GetType().Assembly.Location} " +
                  $"ifaces={string.Join(",", x?.GetType().GetInterfaces().Select(i => i.Name) ?? Array.Empty<string>())}");
            if (x is not IItemClickHandler h) continue;
            if (Safe(e, () => { x.Configure(BuildSettings(e, App.CurrentTheme)); return h.ItemClicked(item); }, false)) return true;
        }
        return false;
    }
    // ───────────── routing by item kind ─────────────

    private static ExtensionEntry? Find(string kind) =>
        _all.Values.FirstOrDefault(e => e.Enabled && e.Handles.Contains(kind, StringComparer.OrdinalIgnoreCase));

    public static bool CanHandle(string kind) => !SafeMode && Find(kind) != null;

    // ───────────── window queries (focus handling, timers) ─────────────

    // Only popup extensions (manifest "handles" not empty) take part. A background extension, such as the
    // tray icons, must not be closed when a popup closes, and must not count as "a popup window exists".
    private static IEnumerable<ExtensionEntry> PopupExts => _all.Values.Where(e => e.Handles.Length > 0);

    public static void CloseAll() { foreach (var e in PopupExts.ToList()) SafeDo(e, () => e.Instance?.CloseAll()); }
    public static bool ContainsWindow(IntPtr hwnd) => PopupExts.ToList().Any(e => Safe(e, () => e.Instance?.ContainsWindow(hwnd) == true, false));
    public static bool IsFlyoutOpen => PopupExts.ToList().Any(e => Safe(e, () => e.Instance?.IsFlyoutOpen == true, false));
    /// <summary>Old "HasWindow": an enabled popup extension has been loaded (its window exists).</summary>
    public static bool HasWindow => PopupExts.Any(e => e.Enabled && e.Instance != null);
    public static void Tick() { foreach (var e in PopupExts.ToList()) SafeDo(e, () => (e.Instance as ITickable)?.Tick()); }

    // ───────────── settings: the host owns settings.json ─────────────

    public static void SetEnabled(string id, bool value) {
        if (SafeMode) return;   // nothing is loaded this session: the toggles are locked until a clean start
        if (!_all.TryGetValue(id, out var e)) return;
        e.Enabled = value;
        WriteBool(e.SettingsFile, "enabled", value);
        if (!value) SafeDo(e, () => e.Instance?.CloseAll());   // background extensions remove what they added here
        else {
            _faults.TryRemove(id, out _);                      // a fresh start: forget earlier errors
            PushGroups(e);                                     // re-enabled: tell it about the groups again
        }
    }

    public static void SetSetting(string id, string key, bool value) => SetValue(id, key, value);

    public static bool GetSetting(ExtensionEntry e, ExtensionSetting d) => ReadBool(e.SettingsFile, d.Key, d.Default);
    // ───────────── typed settings ─────────────
    //
    //   "settings": [
    //     { "key": "on",    "type": "toggle", "default": true },
    //     { "key": "delay", "type": "int",    "default": 400, "min": 100, "max": 1500, "step": 50, "unit": "ms" },
    //     { "key": "name",  "type": "text",   "default": "", "category": "Appearance", "row": "size" },
    //     { "key": "mode",  "type": "choice", "options": [ "a", "b" ], "default": "a" }
    //   ]
    //
    // No "type" = "toggle" (so every contract 1 manifest keeps working; its "default" is true when omitted).
    // A bad value in settings.json, or an out-of-range one, reads as the default / is clamped.
    // An unknown type, a "choice" without options or an "int" with min > max skips that setting (logged).

    private static ExtensionSetting? ParseSetting(JsonNode? s) {
        var parsed = ParseSettingCore(s);
        if (parsed == null) return null;
        string category = s!["category"]?.GetValue<string>()?.Trim() ?? "";
        string row = s["row"]?.GetValue<string>()?.Trim() ?? "";
        return parsed with { Category = category, Row = row };
    }

    private static ExtensionSetting? ParseSettingCore(JsonNode? s) {
        string key = s!["key"]!.GetValue<string>();
        string label = s["label"]?.GetValue<string>() ?? key;
        string desc = s["description"]?.GetValue<string>() ?? "";
        string type = (s["type"]?.GetValue<string>() ?? "toggle").ToLowerInvariant();

        switch (type) {
            case "toggle":
                return new ExtensionSetting(key, label, desc, s["default"]?.GetValue<bool>() ?? true);

            case "int": {
                    int min = s["min"]?.GetValue<int>() ?? int.MinValue;
                    int max = s["max"]?.GetValue<int>() ?? int.MaxValue;
                    if (min > max) { Debug.WriteLine($"Setting {key}: min is above max"); return null; }
                    int step = Math.Max(1, s["step"]?.GetValue<int>() ?? 1);
                    int def = Math.Clamp(s["default"]?.GetValue<int>() ?? 0, min, max);
                    return new ExtensionSetting(key, label, desc, false, "int", def, min, max, step, s["unit"]?.GetValue<string>() ?? "");
                }

            case "text":
                return new ExtensionSetting(key, label, desc, false, "text", s["default"]?.GetValue<string>() ?? "");

            case "choice": {
                    var options = s["options"]?.AsArray().Select(x => x!.GetValue<string>()).ToArray() ?? Array.Empty<string>();
                    if (options.Length == 0) { Debug.WriteLine($"Setting {key}: a choice needs options"); return null; }
                    string def = s["default"]?.GetValue<string>() ?? options[0];
                    if (!options.Contains(def)) def = options[0];
                    return new ExtensionSetting(key, label, desc, false, "choice", def, Options: options);
                }

            default:
                Debug.WriteLine($"Setting {key}: unknown type '{type}'");
                return null;
        }
    }
    /// <summary>
    /// False when the setting's manifest "enabledWhen" says it does not apply: "followMain" = enabled while that toggle is on,
    /// "!followMain" = enabled while it is off. A missing or unknown toggle key counts as enabled.
    /// </summary>
    public static bool IsSettingEnabled(ExtensionEntry e, ExtensionSetting d) {
        if (!e.EnabledWhen.TryGetValue(d.Key, out var when)) return true;
        bool negate = when.StartsWith('!');
        string key = (negate ? when[1..] : when).Trim();
        var dep = e.Settings.FirstOrDefault(x => x.Key == key && x.Type == "toggle");
        if (dep == null) return true;
        return (bool)ReadValue(e.SettingsFile, dep) != negate;
    }

    public static object DefaultOf(ExtensionSetting d) => d.Type == "toggle" ? d.Default : d.DefaultValue!;
    /// <summary>The stored value of a setting: bool, int or string by its type. The default when nothing valid is stored.</summary>
    public static object GetValue(ExtensionEntry e, ExtensionSetting d) => ReadValue(e.SettingsFile, d);

    private static object ReadValue(string file, ExtensionSetting d) {
        try {
            var n = (File.Exists(file) ? JsonNode.Parse(File.ReadAllText(file)) as JsonObject : null)?[d.Key];
            if (n == null) return DefaultOf(d);
            switch (d.Type) {
                case "toggle": return n.GetValue<bool>();
                case "int": return Math.Clamp(n.GetValue<int>(), d.Min, d.Max);
                case "choice": {
                        string c = n.GetValue<string>();
                        return d.Options!.Contains(c) ? c : DefaultOf(d);
                    }
                default: return n.GetValue<string>();
            }
        }
        catch (Exception ex) { Debug.WriteLine($"Setting {d.Key}: {ex.Message}"); return DefaultOf(d); }
    }

    /// <summary>
    /// Saves one setting (bool for "toggle", int for "int", string for "text" and "choice"). An int is clamped to its range.
    /// An unknown key, a wrong type or a choice that is not an option is refused (false). If the extension is loaded and
    /// enabled, it gets <c>Configure</c> with the new values right away. Call on the UI thread.
    /// </summary>
    public static bool SetValue(string id, string key, object value) {
        if (!_all.TryGetValue(id, out var e)) return false;
        var d = e.Settings.FirstOrDefault(x => x.Key == key);
        if (d == null) return false;

        JsonNode? node = d.Type switch {
            "toggle" when value is bool b => JsonValue.Create(b),
            "int" when value is int i => JsonValue.Create(Math.Clamp(i, d.Min, d.Max)),
            "text" when value is string t => JsonValue.Create(t),
            "choice" when value is string c && d.Options!.Contains(c) => JsonValue.Create(c),
            _ => null
        };
        if (node == null) { Debug.WriteLine($"{id}: SetValue('{key}') refused: not a valid {d.Type} value"); return false; }

        var root = ReadRoot(e.SettingsFile);
        root[key] = node;
        WriteRoot(e.SettingsFile, root);

        if (e.Enabled && e.Instance is { } x)
            SafeDo(e, () => x.Configure(BuildSettings(e, App.CurrentTheme)));
        return true;
    }
    private static bool ReadBool(string file, string key, bool fallback) {
        try {
            if (!File.Exists(file)) return fallback;
            return (JsonNode.Parse(File.ReadAllText(file)) as JsonObject)?[key]?.GetValue<bool>() ?? fallback;
        }
        catch { return fallback; }
    }

    private static void WriteBool(string file, string key, bool value) {
        try {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var n = File.Exists(file) ? JsonNode.Parse(File.ReadAllText(file)) as JsonObject ?? new JsonObject() : new JsonObject();
            n[key] = value;
            File.WriteAllText(file, n.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) { Debug.WriteLine($"Write {key}: {ex.Message}"); }
    }

    // ───────────── group fields (UI an extension adds to the group editor) + group notifications ─────────────
    //
    // Values live in the extension's settings.json (host-owned, kept on update):
    //   { "enabled": true, "groups": { "12": { "showOnTray": true } } }
    // A field with "legacyKey" falls back to that key in groups.json until a value is saved,
    // so features moved out of the host keep the values users already set.

    /// <summary>Fields of enabled extensions, for the group editor's "Others" section.</summary>
    public static IReadOnlyList<(ExtensionEntry Ext, GroupField Field)> GroupFields() =>
        _all.Values.Where(e => e.Enabled).SelectMany(e => e.GroupFields.Select(f => (e, f))).ToList();

    public static object? GetGroupValue(ExtensionEntry e, GroupField f, int groupId) =>
        GroupValueCore(f, groupId, ReadRoot(e.SettingsFile), ReadConfig());

    private static object? GroupValueCore(GroupField f, int groupId, JsonObject store, JsonObject? config) {
        try {
            var n = store["groups"]?[groupId.ToString()]?[f.Key];
            if (n != null) return FromNode(n, f);
            if (f.LegacyKey != null && config?[groupId.ToString()]?[f.LegacyKey] is JsonNode legacy) return FromNode(legacy, f);
        }
        catch (Exception ex) { Debug.WriteLine($"Group value {f.Key}: {ex.Message}"); }
        return f.Default;
    }

    /// <summary>A value by the field key the extension declared in "groupFields" (what an element reads). Null if undeclared.</summary>
    public static object? GetGroupValue(ExtensionEntry e, string key, int groupId) {
        var f = e.GroupFields.FirstOrDefault(x => x.Key == key);
        if (f == null) { Debug.WriteLine($"{e.Id}: '{key}' is not declared in groupFields"); return null; }
        return GetGroupValue(e, f, groupId);
    }

    public static bool HasGroupField(ExtensionEntry e, string key) => e.GroupFields.Any(f => f.Key == key);

    private static object FromNode(JsonNode n, GroupField f) => f.Type == "toggle" ? n.GetValue<bool>() : n.GetValue<string>();

    /// <summary>Saves one group's values for one extension (bool for toggles, string otherwise).</summary>
    public static void SetGroupValues(string extId, int groupId, IReadOnlyDictionary<string, object?> values) {
        if (!_all.TryGetValue(extId, out var e)) return;
        var root = ReadRoot(e.SettingsFile);
        var groups = root["groups"] as JsonObject;
        if (groups == null) root["groups"] = groups = new JsonObject();
        var g = groups[groupId.ToString()] as JsonObject;
        if (g == null) groups[groupId.ToString()] = g = new JsonObject();
        foreach (var kv in values) {
            if (kv.Value is bool b) g[kv.Key] = JsonValue.Create(b);
            else if (kv.Value is string s) g[kv.Key] = JsonValue.Create(s);
        }
        WriteRoot(e.SettingsFile, root);
    }

    /// <summary>Call on the UI thread after groups changed (saved, deleted...). Tells every group-aware extension.</summary>
    public static void NotifyGroupsChanged() { foreach (var e in _all.Values.Where(x => x.Enabled).ToList()) PushGroups(e); }

    /// <summary>
    /// Call exactly once, as early as possible (before any window or preload can touch an extension): decides
    /// safe mode and blames the extension that was running when the last session died, if any.
    /// If the last session left its marker behind and nobody can be blamed, this session runs in safe mode.
    /// </summary>
    public static void Prepare() {
        bool dirty = File.Exists(RunningMarker);
        try { Directory.CreateDirectory(UserRoot); File.WriteAllText(RunningMarker, ""); }
        catch (Exception ex) { Debug.WriteLine($"Running marker: {ex.Message}"); }

        if (_all.Count == 0) Discover();          // must come first: BlameActive needs _all
        bool culprit = BlameActive();
        SafeMode = dirty && !culprit;             // global safe mode only when nobody can be blamed
        if (SafeMode) Debug.WriteLine("Extensions: unclean exit, culprit unknown, safe mode.");
    }

    /// <summary>Call once at startup (UI thread) after settings and the theme are loaded: sends the groups and starts the hang watchdog.</summary>
    public static void Startup() {
        NotifyGroupsChanged();
        StartWatchdog();

    }

    /// <summary>Call when the app exits: lets every loaded extension remove what it added, and clears the markers.</summary>
    public static void Shutdown() {
        foreach (var e in _all.Values) { try { e.Instance?.CloseAll(); } catch { } }
        try { if (File.Exists(RunningMarker)) File.Delete(RunningMarker); } catch { }
        try { lock (_active) { _active.Clear(); _marker?.Write(0, (byte)0); } } catch { }   // a clean exit never blames anyone
    }

    // One group as an extension sees it (IGroupAware, IGroupOpenHandler).
    private static GroupInfo ToGroupInfo(ExtensionEntry e, int id, string name, JsonNode? node, JsonObject store, JsonObject config) => new GroupInfo {
        Id = id,
        Name = name,
        IconPath = node?["groupIcon"]?.GetValue<string>(),
        Items = (node?["path"] as JsonObject)?.Select(p => p.Key).ToArray() ?? Array.Empty<string>(),
        Values = e.GroupFields.ToDictionary(
            f => f.Key,
            f => GroupValueCore(f, id, store, config))
    };

    /// <summary>Asks the extension that handles "folder" whether this group opens one folder directly (IGroupOpenHandler) instead of showing
    /// its popup. Returns the folder path, or null to show the group popup: no such extension, it does not implement the interface, or it said no.</summary>
    public static string? DirectTarget(string groupName) {
        var e = Find("folder"); if (e == null) return null;
        if (Load(e) is not IGroupOpenHandler handler) return null;
        try {
            var config = ReadConfig(); if (config == null) return null;
            var store = ReadRoot(e.SettingsFile);
            foreach (var kv in config) {
                if (!int.TryParse(kv.Key, out int id)) continue;
                string? name = kv.Value?["groupName"]?.GetValue<string>();
                if (string.IsNullOrWhiteSpace(name) || !name.Equals(groupName, StringComparison.OrdinalIgnoreCase)) continue;
                using (Active(e)) return handler.DirectTarget(ToGroupInfo(e, id, name, kv.Value, store, config));
            }
        }
        catch (Exception ex) { Debug.WriteLine($"DirectTarget {e.Id}: {ex.Message}"); ReportFault(e, ex); }
        return null;
    }

    private static void PushGroups(ExtensionEntry e) {
        if (!e.Startup && e.GroupFields.Count == 0) return;

        var x = Load(e);

        var asyncAware = x as IAsyncGroupAware;   // preferred when a class implements both
        var aware = x as IGroupAware;
        if (asyncAware == null && aware == null) return;

        try {
            var config = ReadConfig();
            if (config == null) return;

            var store = ReadRoot(e.SettingsFile);

            var list = new List<GroupInfo>();
            var ids = new HashSet<string>();

            foreach (var kv in config) {
                if (!int.TryParse(kv.Key, out int id)) continue;

                string? name = kv.Value?["groupName"]?.GetValue<string>();
                if (string.IsNullOrWhiteSpace(name)) continue;

                ids.Add(kv.Key);

                list.Add(ToGroupInfo(e, id, name, kv.Value, store, config));
            }

            PruneGroupValues(e, store, ids);

            if (asyncAware != null) { _ = PushGroupsAsync(e, x!, asyncAware, list); return; }

            using (Active(e)) {
                x!.Configure(BuildSettings(e, App.CurrentTheme));
                aware!.GroupsChanged(list);
            }
        }
        catch (Exception ex) {
            Debug.WriteLine($"Groups {e.Id}: {ex.Message}");
            ReportFault(e, ex);
        }
    }

    // IAsyncGroupAware: one call per extension at a time. A push that arrives while one is running replaces any push already
    // waiting (each call carries the whole list, so only the newest matters) and starts when the running call finishes.
    // PushGroups runs on the UI thread, so the state below needs no lock.
    private sealed class GroupPushState { public bool Running; public IReadOnlyList<GroupInfo>? Waiting; }
    private static readonly Dictionary<string, GroupPushState> _groupPushes = new(StringComparer.OrdinalIgnoreCase);
    private static readonly TimeSpan GroupPushTimeout = TimeSpan.FromSeconds(30);

    private static async Task PushGroupsAsync(ExtensionEntry e, IAppGroupExtension x, IAsyncGroupAware aware, IReadOnlyList<GroupInfo> list) {
        if (!_groupPushes.TryGetValue(e.Id, out var state)) _groupPushes[e.Id] = state = new GroupPushState();
        if (state.Running) { state.Waiting = list; return; }

        state.Running = true;
        try {
            IReadOnlyList<GroupInfo>? next = list;
            while (next != null && e.Enabled) {
                state.Waiting = null;
                try {
                    Task call;
                    // Only the synchronous start of the call is "active". The scope must not stay open across the await:
                    // the crash blame and the hang watchdog read it, and the UI thread is free again while the extension waits.
                    using (Active(e)) {
                        x.Configure(BuildSettings(e, App.CurrentTheme));
                        call = aware.GroupsChangedAsync(next);
                    }
                    await call.WaitAsync(GroupPushTimeout);
                }
                catch (TimeoutException) {
                    ReportFault(e, new TimeoutException($"GroupsChangedAsync did not finish in {GroupPushTimeout.TotalSeconds:0} seconds."));
                }
                catch (Exception ex) {
                    Debug.WriteLine($"Groups {e.Id}: {ex.Message}");
                    ReportFault(e, ex);
                }
                next = state.Waiting;
            }
        }
        finally { state.Running = false; state.Waiting = null; }
    }

    // A deleted group's values must not be inherited by a later group that reuses its id.
    private static void PruneGroupValues(ExtensionEntry e, JsonObject store, HashSet<string> liveIds) {
        if (store["groups"] is not JsonObject groups) return;
        var gone = groups.Select(kv => kv.Key).Where(k => !liveIds.Contains(k)).ToList();
        if (gone.Count == 0) return;
        foreach (var k in gone) groups.Remove(k);
        WriteRoot(e.SettingsFile, store);
    }

    /// <summary>
    /// Group ids are positions in groups.json, so a reorder renumbers every group. This moves each
    /// extension's stored per-group values from the old ids to the new ones (a group missing from the map
    /// is gone, and its values are dropped). Call right after groups.json was rewritten, then NotifyGroupsChanged().
    /// </summary>
    public static void RemapGroupIds(IReadOnlyDictionary<int, int> oldToNew) {
        if (oldToNew.Count == 0 || oldToNew.All(kv => kv.Key == kv.Value)) return;
        foreach (var e in _all.Values) {
            try {
                var root = ReadRoot(e.SettingsFile);
                if (root["groups"] is not JsonObject groups || groups.Count == 0) continue;
                var moved = new JsonObject();
                foreach (var kv in oldToNew)
                    if (groups[kv.Key.ToString()] is JsonNode v) moved[kv.Value.ToString()] = v.DeepClone();
                root["groups"] = moved;
                WriteRoot(e.SettingsFile, root);
            }
            catch (Exception ex) { Debug.WriteLine($"Remap {e.Id}: {ex.Message}"); }
        }
    }

    /// <summary>A duplicated group starts with a copy of its source's per-group values in every extension. Call after groups.json has the new group, then NotifyGroupsChanged().</summary>
    public static void CopyGroupValues(int fromId, int toId) {
        foreach (var e in _all.Values) {
            try {
                var root = ReadRoot(e.SettingsFile);
                if (root["groups"] is not JsonObject groups || groups[fromId.ToString()] is not JsonNode src) continue;
                groups[toId.ToString()] = src.DeepClone();
                WriteRoot(e.SettingsFile, root);
            }
            catch (Exception ex) { Debug.WriteLine($"Copy {e.Id}: {ex.Message}"); }
        }
    }

    private static JsonObject? ReadConfig() {
        try {
            string path = JsonConfigHelper.GetDefaultConfigPath();
            return File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path)) as JsonObject : null;
        }
        catch (Exception ex) { Debug.WriteLine($"Read groups: {ex.Message}"); return null; }
    }

    // A settings.json shipped in an extension's own folder (e.g. HoverOpen "enabled": false) is the starting
    // point until the user has their own in UserRoot. Copied once; the user's file is never overwritten.
    private static void SeedSettings(ExtensionEntry e) {
        string shipped = Path.Combine(e.Dir, "settings.json");
        if (File.Exists(e.SettingsFile) || !File.Exists(shipped)) return;
        try {
            Directory.CreateDirectory(Path.GetDirectoryName(e.SettingsFile)!);
            File.Copy(shipped, e.SettingsFile);
        }
        catch (Exception ex) { Debug.WriteLine($"Seed {e.Id}: {ex.Message}"); }
    }

    private static JsonObject ReadRoot(string file) {
        try { return File.Exists(file) ? JsonNode.Parse(File.ReadAllText(file)) as JsonObject ?? new JsonObject() : new JsonObject(); }
        catch { return new JsonObject(); }
    }

    private static void WriteRoot(string file, JsonObject root) {
        try {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) { Debug.WriteLine($"Write {file}: {ex.Message}"); }
    }

    // ───────────── pre-installed extensions ─────────────
    //
    // The extensions that ship with AppGroup are embedded in AppGroup.exe as zips with the .agx layout (AppGroup.csproj, EmbedExtensions),
    // so no Extension folder sits next to the exe. The first Discover installs them with InstallCore, exactly like "Install from file",
    // into UserRoot (config\Extension in portable mode, %LocalAppData%\AppGroup\Extension otherwise). After that they load, update and
    // uninstall like any other extension. .seeded\<id> records an id that was installed, so an extension the user uninstalled is not
    // installed again at the next start. A newer shipped version replaces the installed one (settings.json is kept).

    private const string SeedPrefix = "AppGroup.Ext.";
    private static readonly string[] _disabledByDefault = { "HoverOpen" };   // ship turned off; the user switches them on
    private static readonly object _seedLock = new();
    private static bool _seeded;
    private static string SeededDir => Path.Combine(UserRoot, ".seeded");

    private static void SeedShipped() {
        lock (_seedLock) { if (_seeded) return; _seeded = true; }
        var asm = typeof(ExtensionManager).Assembly;
        foreach (var res in asm.GetManifestResourceNames()
                     .Where(r => r.StartsWith(SeedPrefix, StringComparison.Ordinal) && r.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))) {
            string tmp = Path.Combine(Path.GetTempPath(), "AppGroup_seed_" + Guid.NewGuid().ToString("N") + ".agx");
            ExtPackageInfo? pkg = null;
            try {
                using (var rs = asm.GetManifestResourceStream(res)!)
                using (var fs = File.Create(tmp)) rs.CopyTo(fs);
                pkg = ReadPackage(tmp);
                if (pkg == null) { Debug.WriteLine($"Seed {res}: not a valid package"); continue; }

                string id = pkg.Id;
                string marker = Path.Combine(SeededDir, id);
                string target = Path.Combine(UserRoot, id);
                // The folder alone does not mean "installed": it also holds settings.json when the extension was removed or never installed.
                var installedMf = Directory.Exists(target) ? Directory.GetFiles(target, "*.Extension.json").FirstOrDefault() : null;
                bool fresh = installedMf == null;
#if DEBUG
                // Debug builds only: always reinstall the embedded copy, so a rebuild at the same version is picked up (settings.json is kept).
                // Release builds keep the rule below: only a newer shipped version replaces the installed one, and an uninstalled extension stays removed.
#else
                if (!fresh) {
                    // Installed before the marker existed: mark it only if its DLL is exactly the shipped one.
                    if (SameAsShipped(tmp, installedMf!)) File.WriteAllBytes(Path.Combine(target, ReviewedMarker), Array.Empty<byte>());
                    // The marker holds the last shipped version seen, so a version the user downgraded to is not replaced again.
                    string seen = File.Exists(marker) ? File.ReadAllText(marker) : "";
                    Directory.CreateDirectory(SeededDir);   // already installed (maybe updated from GitHub): uninstalling it must not bring the shipped copy back
                    File.WriteAllText(marker, pkg.Version);
                    if (seen == pkg.Version) continue;
                    string? cur = JsonNode.Parse(File.ReadAllText(installedMf!))?["version"]?.GetValue<string>();
                    if (!(Version.TryParse(pkg.Version, out var vs) && (!Version.TryParse(cur, out var vc) || vs > vc))) continue;   // not newer
                }
                else if (File.Exists(marker)) { Debug.WriteLine($"Seed {id}: skipped, it was uninstalled earlier (.seeded marker)"); continue; }   // the user uninstalled it
#endif

                var r = InstallCore(tmp, null, reviewed: true);
                if (!r.Success) { Debug.WriteLine($"Seed {id}: {r.Message}"); continue; }
                Directory.CreateDirectory(SeededDir);
                File.WriteAllText(marker, pkg.Version);

                string settings = Path.Combine(target, "settings.json");
                if (fresh && !File.Exists(settings) && _disabledByDefault.Contains(id, StringComparer.OrdinalIgnoreCase))
                    File.WriteAllText(settings, "{ \"enabled\": false, \"groups\": {} }");
            }
            catch (Exception ex) { Debug.WriteLine($"Seed {res}: {ex.Message}"); }
            finally {
                try { File.Delete(tmp); } catch { }
                try { if (pkg?.IconPath != null) File.Delete(pkg.IconPath); } catch { }
            }
        }
    }

    private static bool SameAsShipped(string agxPath, string installedManifest) {
        using var zip = ZipFile.OpenRead(agxPath);
        if (FindDll(zip) is not { } name || Entry(zip, name) is not { } entry) return false;
        string installed = Path.ChangeExtension(installedManifest, ".dll");
        if (!File.Exists(installed)) return false;
        using var shipped = entry.Open();
        using var current = File.OpenRead(installed);
        return SHA256.HashData(shipped).AsSpan().SequenceEqual(SHA256.HashData(current));
    }

    // ───────────── file removal (a loaded DLL can be moved but not deleted) ─────────────

    private static void RemoveFiles(string dir, bool keepSettings) {
        if (!Directory.Exists(dir)) return;
        foreach (var f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories)) {
            if (keepSettings && Path.GetFileName(f).Equals("settings.json", StringComparison.OrdinalIgnoreCase)) continue;
            try { File.Delete(f); }
            catch {
                try {
                    Directory.CreateDirectory(Pending);
                    File.Move(f, Path.Combine(Pending, Guid.NewGuid().ToString("N") + "_" + Path.GetFileName(f)), true);
                }
                catch { }
            }
        }
        if (!keepSettings) TryDeleteDir(dir);
    }

    private static void TryDeleteDir(string dir) {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
    }

    /// <summary>Call once at startup.</summary>
    public static void CleanupPending() => TryDeleteDir(Pending);

    /// <summary>
    /// Copies src into dst. Returns true if a file in dst was in use (a loaded dependency DLL) and had to be renamed aside,
    /// which means the old version stays loaded until AppGroup restarts.
    /// </summary>
    private static bool CopyDir(string src, string dst, string? skipTopLevel = null) {
        bool movedAside = false;
        Directory.CreateDirectory(dst);
        // Leftovers from an earlier update. They delete fine once the process that had them loaded is gone.
        foreach (var old in Directory.GetFiles(dst, "*.old")) { try { File.Delete(old); } catch { } }
        foreach (var f in Directory.GetFiles(src)) movedAside |= CopyFileReplacing(f, Path.Combine(dst, Path.GetFileName(f)));
        foreach (var d in Directory.GetDirectories(src)) {
            var name = Path.GetFileName(d);
            if (skipTopLevel != null && name.Equals(skipTopLevel, StringComparison.OrdinalIgnoreCase)) continue;
            movedAside |= CopyDir(d, Path.Combine(dst, name));
        }
        return movedAside;
    }

    private static bool SameFile(string a, string b) {
        try { return File.Exists(b) && new FileInfo(a).Length == new FileInfo(b).Length && File.ReadAllBytes(a).AsSpan().SequenceEqual(File.ReadAllBytes(b)); }
        catch { return false; }
    }

    /// <summary>
    /// Windows refuses to overwrite or delete a DLL that is loaded, but it allows renaming it. So a locked file is renamed
    /// to "Name.dll.xxxxxxxx.old" and the new one is copied under the real name. Returns true when that happened.
    /// </summary>
    private static bool CopyFileReplacing(string from, string to) {
        try { File.Copy(from, to, true); return false; }
        catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) && File.Exists(to)) {
            File.Move(to, to + "." + Guid.NewGuid().ToString("N")[..8] + ".old");
            File.Copy(from, to, true);
            return true;
        }
    }

    // ───────────── uninstall ─────────────

    // True when the folder is gone, or only empty folders remain (no file of the extension is left).
    private static bool NothingLeft(string dir) {
        try { return !Directory.Exists(dir) || !Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Any(); }
        catch { return false; }
    }


    /// <summary>Call on the UI thread (it closes the extension's windows first).</summary>
    public static async Task<bool> UninstallAsync(string id, IProgress<(int Percent, string Text)>? progress = null) {
        if (!_all.TryGetValue(id, out var e)) return false;
        progress?.Report((10, Loc.T("ExtProgClosing")));
        SafeDo(e, () => e.Instance?.CloseAll());

        string dir = e.Dir;
        string res = e.ResDir;   // XAML/dependency resource folder
        bool ok = await Task.Run(() => {
            try {
                progress?.Report((40, Loc.T("ExtProgRemovingFiles")));
                RemoveFiles(dir, keepSettings: false);
                TryDeleteDir(res);
                if (!AppPaths.UsePortableMode) TryDeleteDir(e.ExeResDir);   // compiled XAML next to the exe: may be read-only (Program Files), then it stays
                progress?.Report((100, Loc.T("ExtProgDone")));
            }
            catch (Exception ex) { Debug.WriteLine($"Uninstall {id}: {ex.Message}"); }
            // An empty folder left behind (another program has it as its current directory) is not a failed uninstall.
            return NothingLeft(dir);
        });

        Discover();
        Changed?.Invoke();
        return ok;
    }

    // ───────────── install / update from an .agx (zip) ─────────────

    private static string? FindDll(ZipArchive zip) =>
        zip.Entries.Select(e => e.FullName.Replace('\\', '/'))
           .Where(n => n.EndsWith(".Extension.dll", StringComparison.OrdinalIgnoreCase))
           .OrderBy(n => n.Length).FirstOrDefault();

    private static ZipArchiveEntry? Entry(ZipArchive zip, string path) =>
        zip.Entries.FirstOrDefault(e => e.FullName.Replace('\\', '/').Equals(path, StringComparison.OrdinalIgnoreCase));

    /// <summary>Reads name/version/description (and extracts the icon to a temp file) without installing. Null = invalid package.</summary>
    public static ExtPackageInfo? ReadPackage(string agxPath) {
        try {
            using var zip = ZipFile.OpenRead(agxPath);
            var dll = FindDll(zip); if (dll == null) return null;
            string prefix = dll[..(dll.LastIndexOf('/') + 1)];
            string dllBase = Path.GetFileNameWithoutExtension(dll);

            var mf = Entry(zip, prefix + dllBase + ".json"); if (mf == null) return null;
            JsonObject n;
            using (var r = new StreamReader(mf.Open())) n = JsonNode.Parse(r.ReadToEnd())!.AsObject();

            string id = n["id"]?.GetValue<string>() ?? "";
            if (!_idRx.IsMatch(id)) return null;

            string icon = n["icon"]?.GetValue<string>() ?? dllBase + ".png";
            string? iconPath = null;
            var ic = Entry(zip, prefix + icon);
            if (ic != null) {
                iconPath = Path.Combine(Path.GetTempPath(), "AppGroup_icon_" + Guid.NewGuid().ToString("N") + Path.GetExtension(icon));
                ic.ExtractToFile(iconPath, true);
            }
            return new ExtPackageInfo(id,
                n["name"]?.GetValue<string>() ?? id,
                n["description"]?.GetValue<string>() ?? "",
                n["version"]?.GetValue<string>() ?? "",
                iconPath,
                n["author"]?.GetValue<string>() ?? "",
                n["website"]?.GetValue<string>() ?? "",
                 ParseChangelog(n["changelog"]),
                IconGlyph: n["iconGlyph"]?.GetValue<string>(),
                Repo: Regex.IsMatch(n["repo"]?.GetValue<string>() ?? "", @"^[A-Za-z0-9._-]+/[A-Za-z0-9._-]+$")
                                      ? n["repo"]!.GetValue<string>() : new ExtensionEntry().Repo,
                Capabilities: CapabilitiesOf(n));
        }
        catch (Exception ex) { Debug.WriteLine($"ReadPackage: {ex.Message}"); return null; }
    }

    public static string? InstalledVersion(string id) => _all.TryGetValue(id, out var e) ? e.Version : null;

    public static async Task<ExtInstallResult> InstallAsync(string agxPath, IProgress<(int Percent, string Text)>? progress = null, bool reviewed = false) {
        var result = await Task.Run(() => InstallCore(agxPath, progress, reviewed));
        if (result.Success) {
            Discover();
            // Start what is not loaded yet, same as SetEnabled(true) does. A loaded extension keeps the
            // old DLL until restart (RestartRequired), so it is skipped here.
            if (!result.RestartRequired && !SafeMode)
                foreach (var e in _all.Values.Where(x => x.Enabled && x.Instance == null).ToList())
                    PushGroups(e);
            Changed?.Invoke();
        }
        return result;
    }
    private static ExtInstallResult InstallCore(string agxPath, IProgress<(int Percent, string Text)>? progress, bool reviewed = false) {
        string temp = Path.Combine(Path.GetTempPath(), "AppGroup_ext_" + Guid.NewGuid().ToString("N"));
        try {
            progress?.Report((5, Loc.T("ExtProgReading")));
            string prefix, dllBase;
            using (var zip = ZipFile.OpenRead(agxPath)) {
                var dll = FindDll(zip);
                if (dll == null) return new ExtInstallResult(false, Loc.T("ExtErrNoDll"));
                prefix = dll[..(dll.LastIndexOf('/') + 1)];
                dllBase = Path.GetFileNameWithoutExtension(dll);

                var entries = zip.Entries.Where(e => !string.IsNullOrEmpty(e.Name)).ToList();
                string root = Path.GetFullPath(temp) + Path.DirectorySeparatorChar;
                for (int i = 0; i < entries.Count; i++) {
                    string dest = Path.GetFullPath(Path.Combine(temp, entries[i].FullName));
                    if (!dest.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Package contains an invalid path.");   // zip-slip guard
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    entries[i].ExtractToFile(dest, true);
                    progress?.Report((10 + 50 * (i + 1) / entries.Count, Loc.T("ExtProgExtracting")));
                }
            }

            string src = Path.Combine(temp, prefix.Replace('/', Path.DirectorySeparatorChar));
            string manifest = Path.Combine(src, dllBase + ".json");
            if (!File.Exists(manifest)) return new ExtInstallResult(false, Loc.T("ExtErrNoManifest"));

            var n = JsonNode.Parse(File.ReadAllText(manifest))!.AsObject();
            string id = n["id"]?.GetValue<string>() ?? "";
            if (!_idRx.IsMatch(id)) return new ExtInstallResult(false, Loc.T("ExtErrBadId"));
            if ((n["contract"]?.GetValue<int>() ?? 1) > ContractVersion)
                return new ExtInstallResult(false, Loc.T("ExtErrNeedsNewer"));

            // Compiled XAML (.xbf) is resolved only next to the exe. Portable: the resources copy below puts it there. Otherwise place it there now.
            // When the exe folder is read-only (Program Files) that works only if the same files are already there (the build put them there).
            string xres = Path.Combine(src, dllBase);
            if (!AppPaths.UsePortableMode && Directory.Exists(xres))
                foreach (var f in Directory.GetFiles(xres, "*.xbf", SearchOption.AllDirectories)) {
                    string dest = Path.Combine(AppContext.BaseDirectory, dllBase, Path.GetRelativePath(xres, f));
                    try {
                        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                        File.Copy(f, dest, true);
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) {
                        if (!SameFile(f, dest))
                            return new ExtInstallResult(false, Loc.T("ExtErrXamlWindows"));
                    }
                    File.Delete(f);   // the temp copy only: it must not also land in the user resources folder
                }

            string target = Path.Combine(UserRoot, id);
            string resTarget = AppPaths.UsePortableMode ? Path.Combine(AppContext.BaseDirectory, dllBase) : Path.Combine(UserRoot, ".res", dllBase);
            bool wasInstalled = Directory.Exists(target);
            bool inUse = _loadedIds.ContainsKey(id);       // DLL already loaded in this process

            if (wasInstalled) {
                progress?.Report((65, Loc.T("ExtProgRemovingOld")));
                RemoveFiles(target, keepSettings: true);   // update: keep settings.json
                TryDeleteDir(resTarget);                   // old XAML resources must not linger
            }

            progress?.Report((75, Loc.T("ExtProgCopying")));
            Directory.CreateDirectory(target);
            foreach (var f in Directory.GetFiles(src, dllBase + ".*")) {
                if (f.EndsWith(".deps.json", StringComparison.OrdinalIgnoreCase)) continue;
                File.Copy(f, Path.Combine(target, Path.GetFileName(f)), true);
            }

            progress?.Report((90, Loc.T("ExtProgCopyingRes")));
            string res = Path.Combine(src, dllBase);
            if (Directory.Exists(res) && CopyDir(res, resTarget, "runtimes"))
                inUse = true;                              // a loaded dependency DLL was replaced: the old one stays loaded until restart

            // Files the installer does not take. Say so, so an author does not lose a dependency silently.
            var skipped = new List<string>();
            foreach (var f in Directory.GetFiles(src, "*.dll")) {
                string fn = Path.GetFileName(f);
                if (!fn.StartsWith(dllBase + ".", StringComparison.OrdinalIgnoreCase)) skipped.Add(fn);   // beside the DLL: not installed
            }
            int nativeCount = 0;
            string runtimesDir = Path.Combine(res, "runtimes");
            if (Directory.Exists(runtimesDir))
                foreach (var f in Directory.GetFiles(runtimesDir, "*", SearchOption.AllDirectories)) {
                    if (Path.GetFileName(f).Equals("WebView2Loader.dll", StringComparison.OrdinalIgnoreCase)) continue;
                    // Only Windows builds (win-x64, win-arm64, win10-x64...) matter here. linux-*, osx-* and the rest never load on Windows.
                    string rid = Path.GetRelativePath(runtimesDir, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
                    if (rid.StartsWith("win", StringComparison.OrdinalIgnoreCase)) nativeCount++;
                }
            bool strayDlls = skipped.Count > 0;
            if (nativeCount > 0)   // one entry however many Windows platforms the package carries
                skipped.Add(nativeCount == 1 ? Loc.T("ExtWarnRuntimesOne") : Loc.T("ExtWarnRuntimesMany", nativeCount));
            string? warning = null;
            if (skipped.Count > 0) {
                warning = Loc.T("ExtWarnNotInstalled", string.Join(", ", skipped.Take(4)) + (skipped.Count > 4 ? " " + Loc.T("ExtWarnAndMore", skipped.Count - 4) : ""));
                if (strayDlls) warning += " " + Loc.T("ExtWarnStrayDlls");
                if (nativeCount > 0) warning += " " + Loc.T("ExtWarnNative");
            }

            if (reviewed) File.WriteAllBytes(Path.Combine(target, ReviewedMarker), Array.Empty<byte>());

            progress?.Report((100, Loc.T("ExtProgDone")));
            string name = n["name"]?.GetValue<string>() ?? id;
            string msg = inUse ? (wasInstalled ? Loc.T("ExtMsgUpdatedRestart", name) : Loc.T("ExtMsgInstalledRestart", name))
                       : wasInstalled ? Loc.T("ExtMsgUpdated", name)
                       : Loc.T("ExtMsgInstalled", name);
            if (inUse) _pendingRestart[id] = 0;   // the old DLL is still loaded; the new one applies after a restart
            return new ExtInstallResult(true, msg, inUse, Warning: warning);
        }
        catch (Exception ex) { Debug.WriteLine($"Install: {ex}"); return new ExtInstallResult(false, ex.Message); }
        finally { try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch { } }
    }
}