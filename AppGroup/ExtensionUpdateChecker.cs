#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace AppGroup;

/// <summary>A newer release of an installed extension. AssetUrl is a GitHub download URL (a file path in Debug test mode).</summary>
internal sealed record ExtUpdate(string Id, string Name, string Current, string Latest, string AssetUrl);

/// <summary>An extension listed in the Browse tab: the newest release of one id. Title and Description come from the release (name, first line of its notes).</summary>
internal sealed record AvailableExt(string Id, string Title, string Description, string Version, string AssetUrl);

/// <summary>
/// Finds extension updates in the releases of the extension's repo (ExtensionEntry.Repo).
/// A release belongs to an extension when its tag is "agx-&lt;id&gt;-v&lt;version&gt;" and it has an .agx asset.
/// App releases (v1.2.0) and other extensions' releases are ignored.
/// The result is kept here (Pending / TryGet) so the Extensions page and the sidebar badge read the same data.
/// </summary>
internal static class ExtensionUpdateChecker {
    private sealed record Rel(string Tag, string? AssetUrl, string? Name = null, string? Summary = null);

    private static readonly HttpClient Http = Create();

    // SHA-256 that GitHub reports for each .agx release asset, by download URL (the asset "digest" field, when present).
    // Filled while the release list is read, used by DownloadAsync.
    private static readonly ConcurrentDictionary<string, string> _digests = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, (DateTime At, List<Rel> Items)> _cache = new(StringComparer.OrdinalIgnoreCase);

    // Last failure per repo (message for the Browse tab). Removed on the next success.
    private static readonly ConcurrentDictionary<string, string> _errors = new(StringComparer.OrdinalIgnoreCase);
    private static DateTime _lastForced;

    /// <summary>Least time between two forced (Retry) fetches. Keeps repeated clicks from using up GitHub's 60 calls per hour.</summary>
    public static readonly TimeSpan ForceCooldown = TimeSpan.FromSeconds(30);

    // The repo Browse lists: the host default, taken from ExtensionEntry so the literal lives in one place.
    private static readonly string DefaultRepo = new ExtensionEntry().Repo;

    private static volatile Dictionary<string, ExtUpdate> _available = new(StringComparer.OrdinalIgnoreCase);
    private static DateTime _lastCheck;
    private static int _checking;

    /// <summary>Raised (any thread) when the list of available updates was refreshed.</summary>
    public static event Action? Changed;

    private static HttpClient Create() {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        c.DefaultRequestHeaders.Add("User-Agent", "AppGroup-ExtensionUpdater");
        c.DefaultRequestHeaders.Add("Accept", "application/vnd.github+json");
        return c;
    }

    // "1.2" and "1.2.0" are the same version here (System.Version would call them different).
    private static Version? Parse(string? s) =>
        Version.TryParse(s?.TrimStart('v', 'V'), out var v)
            ? new Version(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0))
            : null;

    /// <summary>True for an asset of a release in the official repo, which only maintainers publish.</summary>
    public static bool IsOfficial(string assetUrl) =>
        assetUrl.StartsWith($"https://github.com/{DefaultRepo}/releases/download/", StringComparison.OrdinalIgnoreCase);

    public static bool IsOlder(string? a, string? b) => Parse(a) is { } x && Parse(b) is { } y && x < y;
    public static bool IsSame(string? a, string? b) => Parse(a) is { } x && x == Parse(b);

    /// <summary>Every published version of this extension, newest first. Empty when none or when the list can't be read.</summary>
    public static async Task<IReadOnlyList<(string Version, string AssetUrl)>> ListVersionsAsync(ExtensionEntry e) {
        var found = new List<(string Version, string AssetUrl)>();
        string pattern = $@"^agx-{Regex.Escape(e.Id)}-v(?<v>\d+(\.\d+){{1,3}})";
        try {
#if DEBUG
            // Same local test folder as CheckAsync.
            if (Environment.GetEnvironmentVariable("AGX_UPDATE_DIR") is { Length: > 0 } dir && Directory.Exists(dir)) {
                foreach (var f in Directory.GetFiles(dir, "*.agx"))
                    if (Regex.Match(Path.GetFileName(f), pattern + @"\.agx$", RegexOptions.IgnoreCase) is { Success: true } m)
                        found.Add((m.Groups["v"].Value, f));
            }
            else
#endif
            if (e.Repo.Length > 0)
                foreach (var r in await ReleasesAsync(e.Repo))
                    if (r.AssetUrl != null && Regex.Match(r.Tag, pattern + "$", RegexOptions.IgnoreCase) is { Success: true } m)
                        found.Add((m.Groups["v"].Value, r.AssetUrl));
        }
        catch (Exception ex) { Debug.WriteLine($"Versions {e.Id}: {ex.Message}"); }
        return found.OrderByDescending(x => Parse(x.Version)).ToList();
    }

    // ───────────── what is available ─────────────

    // An entry drops out by itself once the installed version catches up (installed by hand, updated, or uninstalled).
    private static bool StillNewer(ExtUpdate u) =>
        ExtensionManager.InstalledVersion(u.Id) is { } cur
        && Parse(u.Latest) is { } latest
        && (Parse(cur) is not { } installed || latest > installed);

    /// <summary>Updates that are newer than what is installed.</summary>
    public static IReadOnlyList<ExtUpdate> Pending => _available.Values.Where(StillNewer).ToList();

    public static bool TryGet(string id, out ExtUpdate update) {
        if (_available.TryGetValue(id, out var u) && StillNewer(u)) { update = u; return true; }
        update = null!;
        return false;
    }

    /// <summary>
    /// Checks every installed extension. At most once per 30 minutes unless forced, and never two at the same time.
    /// Raises Changed when done. Does not look at the "check for updates" setting: the caller decides.
    /// </summary>
    public static async Task CheckAllAsync(bool force = false) {
        if (Interlocked.Exchange(ref _checking, 1) == 1) return;
        try {
            if (force) {   // the 30-minute repo cache would otherwise hand back the old release list
                if (DateTime.UtcNow - _lastForced < ForceCooldown) return;
                _lastForced = DateTime.UtcNow;
                _cache.Clear();
            }
            else if (DateTime.UtcNow - _lastCheck < TimeSpan.FromMinutes(30)) return;
            _lastCheck = DateTime.UtcNow;

            var found = new Dictionary<string, ExtUpdate>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in ExtensionManager.All.ToList()) {
                try { if (await CheckAsync(e) is { } u) found[e.Id] = u; }
                catch (Exception ex) { Debug.WriteLine($"Update check {e.Id}: {ex.Message}"); }
            }
            _available = found;
            Changed?.Invoke();
        }
        finally { Interlocked.Exchange(ref _checking, 0); }
    }

    /// <summary>
    /// Re-checks one extension (used right after an install). Reads the repo's cached release list, so it usually
    /// costs no GitHub call. Updates the same list as CheckAllAsync and raises Changed.
    /// </summary>
    public static async Task CheckOneAsync(string id) {
        if (ExtensionManager.Get(id) is not { } e) return;
        try {
            var u = await CheckAsync(e);
            var next = new Dictionary<string, ExtUpdate>(_available, StringComparer.OrdinalIgnoreCase);
            if (u != null) next[id] = u; else next.Remove(id);
            _available = next;
            Changed?.Invoke();
        }
        catch (Exception ex) { Debug.WriteLine($"Update check {id}: {ex.Message}"); }
    }

    // ───────────── GitHub ─────────────

    // One API call per repo, cached for 30 minutes (unauthenticated GitHub allows 60 calls per hour per IP).
    // A failure is cached too, so ten extensions in one repo do not make ten failing calls.
    private static async Task<List<Rel>> ReleasesAsync(string repo) {
        if (_cache.TryGetValue(repo, out var c) && DateTime.UtcNow - c.At < TimeSpan.FromMinutes(30)) return c.Items;
        try {
            using var resp = await Http.GetAsync($"https://api.github.com/repos/{repo}/releases?per_page=100");
            resp.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());

            var list = new List<Rel>();
            foreach (var r in doc.RootElement.EnumerateArray()) {
                if (r.GetProperty("draft").GetBoolean() || r.GetProperty("prerelease").GetBoolean()) continue;
                string? asset = null, digest = null;
                foreach (var a in r.GetProperty("assets").EnumerateArray())
                    if ((a.GetProperty("name").GetString() ?? "").EndsWith(".agx", StringComparison.OrdinalIgnoreCase)) {
                        asset = a.GetProperty("browser_download_url").GetString();
                        if (a.TryGetProperty("digest", out var dg) && dg.ValueKind == JsonValueKind.String
                            && (dg.GetString() ?? "").StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                            digest = dg.GetString()![7..];
                        break;
                    }
                if (asset != null) { if (digest != null) _digests[asset] = digest; else _digests.TryRemove(asset, out _); }
                list.Add(new Rel(r.GetProperty("tag_name").GetString() ?? "", asset, Text(r, "name"), FirstLine(Text(r, "body"))));
            }
            _cache[repo] = (DateTime.UtcNow, list);
            _errors.TryRemove(repo, out _);
            return list;
        }
        catch (Exception ex) {
            _cache[repo] = (DateTime.UtcNow, new List<Rel>());
            _errors[repo] = Describe(ex);
            throw;
        }
    }

    private static string? Text(JsonElement release, string name) =>
        release.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    // First non-empty line of the release notes, without markdown markers, cut to a card-sized length.
    private static string? FirstLine(string? body) {
        string text = Regex.Replace(body ?? "", "<!--.*?(-->|$)", "", RegexOptions.Singleline);   // hidden markers such as <!--agxrelease-->
        foreach (var raw in text.Split('\n')) {
            var line = raw.Trim().TrimStart('#', '-', '*', '>', ' ').Trim();
            if (line.Length == 0) continue;
            return line.Length > 140 ? line[..140].TrimEnd() + "…" : line;
        }
        return null;
    }

    private static readonly Regex TrailingVersion = new(@"\s+v?\d+(\.\d+){1,3}$", RegexOptions.IgnoreCase);

    // Release name without a trailing version ("Folder Popup v1.0.0" -> "Folder Popup"); falls back to the id.
    private static string TitleOf(Rel r, string fallback) {
        string name = r.Name?.Trim() ?? "";
        if (name.Length == 0 || name.Equals(r.Tag, StringComparison.OrdinalIgnoreCase)) return fallback;
        string cleaned = TrailingVersion.Replace(name, "").Trim();
        return cleaned.Length > 0 ? cleaned : fallback;
    }
    private static string Describe(Exception ex) => ex switch {
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.TooManyRequests }
            => Loc.T("ExtNetRateLimit"),
        HttpRequestException or TaskCanceledException => Loc.T("ExtNetNoConnection"),
        _ => Loc.T("ExtNetBadList")
    };

    /// <summary>
    /// The extensions published in the default repo: the newest release per id. Uses the same 30-minute cache as the update
    /// check, so opening the Browse tab right after startup costs no extra GitHub call. force = Retry: it bypasses the cache,
    /// but at most once per <see cref="ForceCooldown"/>; inside that time the cached result (or error) is returned again.
    /// </summary>
    public static async Task<(IReadOnlyList<AvailableExt> Items, string? Error)> ListAvailableAsync(bool force = false) {
        string repo = DefaultRepo;
        if (force && DateTime.UtcNow - _lastForced >= ForceCooldown) {
            _lastForced = DateTime.UtcNow;
            _cache.TryRemove(repo, out _);
        }

        List<Rel> releases;
        try { releases = await ReleasesAsync(repo); }
        catch (Exception ex) { Debug.WriteLine($"Browse {repo}: {ex.Message}"); releases = new List<Rel>(); }
        if (_errors.TryGetValue(repo, out var error)) return (Array.Empty<AvailableExt>(), error);   // also covers a cached failure

        var rx = new Regex(@"^agx-(?<id>[A-Za-z0-9._-]+)-v(?<v>\d+(\.\d+){1,3})$", RegexOptions.IgnoreCase);
        var best = new Dictionary<string, (Version V, string Text, Rel R)>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in releases) {
            var m = rx.Match(r.Tag);
            if (!m.Success || r.AssetUrl == null || Parse(m.Groups["v"].Value) is not { } v) continue;
            string id = m.Groups["id"].Value;
            if (!best.TryGetValue(id, out var b) || v > b.V) best[id] = (v, m.Groups["v"].Value, r);
        }

        var items = best.Select(kv => new AvailableExt(
                kv.Key,
             TitleOf(kv.Value.R, kv.Key),
                kv.Value.R.Summary ?? "",
                kv.Value.Text,
                kv.Value.R.AssetUrl!))
            .OrderBy(a => a.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return (items, null);
    }

    /// <summary>The newest release of this extension, or null when none is newer than the installed version.</summary>
    public static async Task<ExtUpdate?> CheckAsync(ExtensionEntry e) {
#if DEBUG
        // Test without GitHub: set the environment variable AGX_UPDATE_DIR to a folder holding files named
        // agx-<id>-v<version>.agx. Only exists in Debug builds.
        if (Environment.GetEnvironmentVariable("AGX_UPDATE_DIR") is { Length: > 0 } dir && Directory.Exists(dir)) {
            var rxLocal = new Regex($@"^agx-{Regex.Escape(e.Id)}-v(?<v>\d+(\.\d+){{1,3}})\.agx$", RegexOptions.IgnoreCase);
            Version? bestLocal = null;
            string? file = null;
            foreach (var f in Directory.GetFiles(dir, "*.agx")) {
                var m = rxLocal.Match(Path.GetFileName(f));
                if (m.Success && Parse(m.Groups["v"].Value) is { } v && (bestLocal == null || v > bestLocal)) { bestLocal = v; file = f; }
            }
            var curLocal = Parse(e.Version);
            if (bestLocal == null || file == null || (curLocal != null && bestLocal <= curLocal)) return null;
            return new ExtUpdate(e.Id, e.Name, e.Version, bestLocal.ToString(), file);
        }
#endif
        if (e.Repo.Length == 0) return null;

        var rx = new Regex($@"^agx-{Regex.Escape(e.Id)}-v(?<v>\d+(\.\d+){{1,3}})$", RegexOptions.IgnoreCase);
        var cur = Parse(e.Version);

        Version? best = null;
        string? url = null;
        foreach (var r in await ReleasesAsync(e.Repo)) {
            var m = rx.Match(r.Tag);
            if (!m.Success || r.AssetUrl == null || Parse(m.Groups["v"].Value) is not { } v) continue;
            if (best == null || v > best) { best = v; url = r.AssetUrl; }
        }
        if (best == null || url == null || (cur != null && best <= cur)) return null;
        return new ExtUpdate(e.Id, e.Name, e.Version, best.ToString(), url);
    }

    /// <summary>
    /// Downloads and verifies the package. Returns the temp .agx path, or null plus an error message.
    /// progress reports 0..100 while downloading; it reports nothing when the size is unknown.
    /// </summary>
    public static async Task<(string? Path, string? Error)> DownloadAsync(ExtUpdate u, IProgress<int>? progress = null) {
        const long MaxBytes = 50_000_000;
        string tmp = Path.Combine(Path.GetTempPath(), "AppGroup_upd_" + Guid.NewGuid().ToString("N") + ".agx");
        string? expected = null, actual = null;   // SHA-256 from GitHub's release data, and of the file we got
        try {
            bool local = false;
#if DEBUG
            local = File.Exists(u.AssetUrl);
#endif
            if (local) {
                File.Copy(u.AssetUrl, tmp, true);
                progress?.Report(100);
            }
            else {
                var uri = new Uri(u.AssetUrl);
                if (uri.Scheme != Uri.UriSchemeHttps || !uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase))
                    return (null, Loc.T("ExtDlNotGitHub"));   // only the first URL is checked; GitHub then redirects to its CDN

                using var resp = await Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead);
                resp.EnsureSuccessStatusCode();
                long? total = resp.Content.Headers.ContentLength;
                if (total > MaxBytes) return (null, Loc.T("ExtDlTooLarge"));

                _digests.TryGetValue(u.AssetUrl, out expected);
                using var sha = SHA256.Create();
                await using var src = await resp.Content.ReadAsStreamAsync();
                await using var fs = File.Create(tmp);
                var buffer = new byte[81920];
                long read = 0;
                int last = -1, n;
                while ((n = await src.ReadAsync(buffer)) > 0) {
                    await fs.WriteAsync(buffer.AsMemory(0, n));
                    sha.TransformBlock(buffer, 0, n, null, 0);
                    read += n;
                    if (read > MaxBytes) return (null, Loc.T("ExtDlTooLarge"));   // size was not announced
                    if (total > 0) {
                        int pct = (int)(read * 100 / total.Value);
                        if (pct != last) { last = pct; progress?.Report(pct); }
                    }
                }
                sha.TransformFinalBlock(buffer, 0, 0);
                actual = Convert.ToHexString(sha.Hash!);
            }

            // Checked only when GitHub gave a digest for the asset (older releases have none).
            // The file stream is closed by now, so a bad download can be deleted.
            if (expected != null && actual != null && !actual.Equals(expected, StringComparison.OrdinalIgnoreCase)) {
                try { File.Delete(tmp); } catch { }
                return (null, Loc.T("ExtDlChecksum"));
            }

            var pkg = ExtensionManager.ReadPackage(tmp);
            try { if (pkg?.IconPath != null) File.Delete(pkg.IconPath); } catch { }   // ReadPackage extracts the icon to temp
            string? bad =
                pkg == null ? Loc.T("ExtDlNotPackage")
                : !pkg.Id.Equals(u.Id, StringComparison.OrdinalIgnoreCase) ? Loc.T("ExtDlWrongExt")
                : Parse(pkg.Version) != Parse(u.Latest) ? Loc.T("ExtDlWrongVersion")
                : null;
            if (bad != null) { try { File.Delete(tmp); } catch { } return (null, bad); }
            return (tmp, null);
        }
        catch (Exception ex) {
            Debug.WriteLine($"Ext update download {u.Id}: {ex.Message}");
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            return (null, Loc.T("ExtCouldNotDownload"));
        }
    }
}