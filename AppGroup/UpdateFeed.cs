#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AppGroup;

/// <summary>
/// Polls the project's small update feed (a Vercel route that caches GitHub's release list) and, only when the feed lists something newer
/// than what is installed and AppGroup does not know about it yet, runs the normal GitHub checks. The feed is a hint: no download link
/// is ever taken from it. If the feed cannot be reached, the normal GitHub checks run instead.
/// The poll sends If-None-Match, so an unchanged feed is a tiny 304 with no body.
/// </summary>
internal static class UpdateFeed {
    // The api/latest.js function on the project website.
    private const string FeedUrl = "https://appgroup.vercel.app/api/latest";

    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(15);

    private sealed record Feed(string? App, Dictionary<string, string>? Ext);

    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
    private static readonly HttpClient Http = Create();
    private static Feed? _last;      // the newest feed we read; re-checked on every tick, also when the server answers 304
    private static string? _etag;
    private static int _running;

    private static HttpClient Create() {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        c.DefaultRequestHeaders.Add("User-Agent", "AppGroup-UpdateFeed");
        return c;
    }

    /// <summary>One poll. Never throws. Does nothing when "check for updates on startup" is off.</summary>
    public static async Task PollAsync() {
        if (Interlocked.Exchange(ref _running, 1) == 1) return;
        try {
            if (!SettingsHelper.GetCurrentSettings().CheckForUpdatesOnStartup) return;

            Feed? feed;
            try { feed = await FetchAsync() ?? _last; }
            catch (Exception ex) {
                Debug.WriteLine($"Update feed: {ex.Message}");
                await ExtensionUpdateChecker.CheckAllAsync();   // throttled to once per 30 minutes
                await UpdateChecker.CheckForUpdatesAsync();
                return;
            }
            _last = feed;
            if (feed != null) await EvaluateAsync(feed);
        }
        catch (Exception ex) { Debug.WriteLine($"Update feed: {ex.Message}"); }
        finally { Interlocked.Exchange(ref _running, 0); }
    }

    // Returns null on 304 (nothing changed).
    private static async Task<Feed?> FetchAsync() {
        using var req = new HttpRequestMessage(HttpMethod.Get, FeedUrl);
        if (_etag != null) req.Headers.TryAddWithoutValidation("If-None-Match", _etag);
        using var resp = await Http.SendAsync(req);
        if (resp.StatusCode == HttpStatusCode.NotModified) return null;
        resp.EnsureSuccessStatusCode();
        var feed = JsonSerializer.Deserialize<Feed>(await resp.Content.ReadAsStringAsync(), Json)
                   ?? throw new JsonException("empty feed");
        _etag = resp.Headers.ETag?.ToString();
        return feed;
    }

    private static async Task EvaluateAsync(Feed f) {
        // AppGroup: lights the dot on About. The "update ready" dialog stays a launch-only thing.
        if (IsNewer(f.App, UpdateChecker.GetCurrentVersion()) && !Same(f.App, UpdateChecker.LastResult?.LatestVersion))
            await UpdateChecker.CheckForUpdatesAsync();

        // Extensions: the number on the Extensions item.
        bool ext = f.Ext?.Any(kv =>
            ExtensionManager.InstalledVersion(kv.Key) is { } cur && IsNewer(kv.Value, cur)
            && !(ExtensionUpdateChecker.TryGet(kv.Key, out var u) && Same(kv.Value, u.Latest))) == true;
        if (ext) await ExtensionUpdateChecker.CheckAllAsync(force: true);
    }

    // "1.2" and "1.2.0" are the same version, as in ExtensionUpdateChecker. A tag with a suffix (1.2.0-beta.1) does not parse: ignored here, the normal check still sees it.
    private static Version? Parse(string? s) =>
        Version.TryParse(s?.TrimStart('v', 'V'), out var v) ? new Version(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0)) : null;

    private static bool IsNewer(string? a, string? b) => Parse(a) is { } x && Parse(b) is { } y && x > y;
    private static bool Same(string? a, string? b) => Parse(a) is { } x && Parse(b) is { } y && x == y;
}
