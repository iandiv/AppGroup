using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace AppGroup {
    public class UpdateChecker {
        private const string GITHUB_API_URL = "https://api.github.com/repos/iandiv/AppGroup/releases?per_page=30";
        private const string RELEASES_URL = "https://github.com/iandiv/AppGroup/releases/latest";
        private static readonly HttpClient _httpClient;
        private static readonly HttpClient _downloadClient;   // no overall timeout: an installer can take a while
        // Only app releases count (v1.2.0, 1.2.0, 1.2.0-beta.1). Extension releases (agx-<id>-v1.0.0) are skipped.
        private static readonly Regex AppTag = new(@"^[vV]?\d+\.\d+(\.\d+)?(-[0-9A-Za-z.]+)?$");

        public static UpdateInfo LastResult { get; private set; }   // last successful check, null until one runs
        public static event Action Changed;                          // raised (any thread) after a successful check
        public static bool IsDownloading { get; private set; }
        public static int DownloadPercent { get; private set; }
        public static string DownloadError { get; private set; }   // null unless the last download failed
        public static event Action DownloadChanged;                  // raised (any thread)

        /// <summary>Starts the download once; a second call while one runs does nothing. Exits the app on success.</summary>
        public static async Task StartDownloadAsync(UpdateInfo u) {
            if (IsDownloading) return;
            IsDownloading = true;
            DownloadPercent = 0;
            DownloadError = null;
            DownloadChanged?.Invoke();

            var progress = new Progress<int>(p => { DownloadPercent = p; DownloadChanged?.Invoke(); });
            string error = await DownloadAndRunAsync(u, progress);

            IsDownloading = false;
            if (error == null) { ExitApp(); return; }
            DownloadError = error;
            DownloadChanged?.Invoke();
            OpenReleasesPage(u.ReleaseUrl);   // fall back to the release page, as before
        }
        static UpdateChecker() {
            _httpClient = new HttpClient();
            _httpClient.DefaultRequestHeaders.Add("User-Agent", "AppGroup-UpdateChecker");
            _httpClient.DefaultRequestHeaders.Add("Accept", "application/vnd.github.v3+json");
            _httpClient.Timeout = TimeSpan.FromSeconds(10);

            _downloadClient = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            _downloadClient.DefaultRequestHeaders.Add("User-Agent", "AppGroup-UpdateChecker");
        }

        public class UpdateInfo {
            public bool UpdateAvailable { get; set; }
            public string CurrentVersion { get; set; } = "";
            public string LatestVersion { get; set; } = "";
            public string ReleaseUrl { get; set; } = "";
            public string DownloadUrl { get; set; } = "";   // the asset matching this install; empty if none matched
            public string DownloadSha256 { get; set; } = "";   // hex, from GitHub's asset "digest" when present
            public string ReleaseNotes { get; set; } = "";
            public string ErrorMessage { get; set; } = "";
        }

        /// <summary>
        /// Gets the current application version from the assembly
        /// </summary>
        public static string GetCurrentVersion() {
            try {
                var assembly = Assembly.GetExecutingAssembly();
                var version = assembly.GetName().Version;
                if (version != null) {
                    // Return major.minor.build format (e.g., "1.1.0")
                    Console.WriteLine($"{version.Major}.{version.Minor}.{version.Build}");
                    return $"{version.Major}.{version.Minor}.{version.Build}";
                }
            }
            catch (Exception ex) {
                Debug.WriteLine($"Error getting current version: {ex.Message}");
            }
            return "Unknown";
        }

        // Self-contained (Bundled) builds ship the .NET runtime next to the exe; framework-dependent builds don't.
        private static bool IsBundled() =>
            File.Exists(Path.Combine(AppContext.BaseDirectory, "System.Private.CoreLib.dll"));

        // Portable keeps its config next to the exe; the installer keeps it under LocalAppData (see AppPaths).
        private static bool IsPortable() => AppPaths.UsePortableMode;

        /// <summary>
        /// Checks GitHub for the latest release and compares with current version.
        /// A successful check is stored in LastResult; a failed one leaves it untouched.
        /// </summary>
        public static async Task<UpdateInfo> CheckForUpdatesAsync() {
            var info = await FetchAsync();
            if (string.IsNullOrEmpty(info.ErrorMessage)) {   // a failed check (offline, rate limit) must not clear the badge
                LastResult = info;
                Changed?.Invoke();
            }
            return info;
        }
        private static string DescribeFailure(HttpResponseMessage r) {
            bool limited = (int)r.StatusCode is 403 or 429
                && r.Headers.TryGetValues("X-RateLimit-Remaining", out var rem) && rem.First() == "0";
            if (!limited) return $"GitHub API returned {r.StatusCode}";

            if (r.Headers.TryGetValues("X-RateLimit-Reset", out var reset) && long.TryParse(reset.First(), out long secs))
                return $"GitHub rate limit reached. Try again after {DateTimeOffset.FromUnixTimeSeconds(secs).ToLocalTime():t}.";
            return "GitHub rate limit reached. Try again later.";
        }
        private static async Task<UpdateInfo> FetchAsync() {
            var updateInfo = new UpdateInfo {
                CurrentVersion = GetCurrentVersion()
            };

            try {
                var response = await _httpClient.GetAsync(GITHUB_API_URL);

                if (!response.IsSuccessStatusCode) {
                    updateInfo.ErrorMessage = DescribeFailure(response);
                    return updateInfo;
                }

                var jsonContent = await response.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(jsonContent);
                // The list is newest first: take the first published app release.
                JsonElement root = default;
                bool found = false;
                foreach (var r in doc.RootElement.EnumerateArray()) {
                    if (r.TryGetProperty("draft", out var d) && d.GetBoolean()) continue;
                    if (r.TryGetProperty("prerelease", out var p) && p.GetBoolean()) continue;
                    if (!AppTag.IsMatch(r.GetProperty("tag_name").GetString() ?? "")) continue;
                    root = r;
                    found = true;
                    break;
                }
                if (!found) return updateInfo;

                // Get the tag name (version)
                if (root.TryGetProperty("tag_name", out var tagElement)) {
                    var tagName = tagElement.GetString() ?? "";
                    // Remove 'v' prefix if present (e.g., "v1.2.0" -> "1.2.0")
                    updateInfo.LatestVersion = tagName.TrimStart('v', 'V');
                }

                // Get the release URL
                if (root.TryGetProperty("html_url", out var urlElement)) {
                    updateInfo.ReleaseUrl = urlElement.GetString() ?? RELEASES_URL;
                }
                else {
                    updateInfo.ReleaseUrl = RELEASES_URL;
                }

                // Get release notes (body)
                if (root.TryGetProperty("body", out var bodyElement)) {
                    updateInfo.ReleaseNotes = bodyElement.GetString() ?? "";
                }

                // Pick the asset that matches how this copy is installed:
                //   win-x64.zip / win-x64-Bundled.zip / win-x64-Setup.exe / win-x64-Bundled-Setup.exe
                string suffix = "win-x64" + (IsBundled() ? "-Bundled" : "") + (IsPortable() ? ".zip" : "-Setup.exe");
                if (root.TryGetProperty("assets", out var assets)) {
                    foreach (var a in assets.EnumerateArray()) {
                        if ((a.GetProperty("name").GetString() ?? "").EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) {
                            updateInfo.DownloadUrl = a.GetProperty("browser_download_url").GetString() ?? "";
                            if (a.TryGetProperty("digest", out var dg) && (dg.GetString() ?? "").StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                                updateInfo.DownloadSha256 = dg.GetString()!.Substring(7);
                            break;
                        }
                    }
                }

                // Compare versions
                updateInfo.UpdateAvailable = IsNewerVersion(updateInfo.CurrentVersion, updateInfo.LatestVersion);

                Debug.WriteLine($"Update check: Current={updateInfo.CurrentVersion}, Latest={updateInfo.LatestVersion}, UpdateAvailable={updateInfo.UpdateAvailable}, Asset={suffix} -> {updateInfo.DownloadUrl}");
            }
            catch (TaskCanceledException) {
                updateInfo.ErrorMessage = "Request timed out. Please check your internet connection.";
                Debug.WriteLine("Update check timed out");
            }
            catch (HttpRequestException ex) {
                updateInfo.ErrorMessage = "Unable to connect to GitHub. Please check your internet connection.";
                Debug.WriteLine($"HTTP error checking for updates: {ex.Message}");
            }
            catch (Exception ex) {
                updateInfo.ErrorMessage = $"Error checking for updates: {ex.Message}";
                Debug.WriteLine($"Error checking for updates: {ex.Message}");
            }

            return updateInfo;
        }

        /// <summary>
        /// True when this copy can update itself: installer copies run the installer, portable copies replace their own files
        /// (which needs write access to the app folder, so a portable copy in Program Files can't).
        /// </summary>
        public static bool CanSelfUpdate => !IsPortable() || AppDirWritable();

        private static bool AppDirWritable() {
            try {
                string probe = Path.Combine(AppContext.BaseDirectory, ".write_test_" + Guid.NewGuid().ToString("N"));
                File.WriteAllText(probe, "");
                File.Delete(probe);
                return true;
            }
            catch { return false; }
        }

        /// <summary>
        /// Portable update: unzip to a temp folder, then start a small script that waits for this process to exit,
        /// copies the new files over the app folder (never touching "config") and starts the app again.
        /// Returns an error message, or null when the script was started (the caller must exit the app).
        /// </summary>
        private static string ApplyPortableUpdate(string zip) {
            string appDir = AppContext.BaseDirectory.TrimEnd('\\');
            string exe = Environment.ProcessPath;
            string stage = Path.Combine(Path.GetTempPath(), "AppGroup_upd_" + Guid.NewGuid().ToString("N"));
            try {
                ZipFile.ExtractToDirectory(zip, stage);
                CleanTemp(Path.GetDirectoryName(zip));

                // The zip may hold the files directly or inside one folder.
                string exeName = Path.GetFileName(exe);
                string root = File.Exists(Path.Combine(stage, exeName)) ? stage
                    : Directory.GetDirectories(stage).FirstOrDefault(d => File.Exists(Path.Combine(d, exeName)));
                if (root == null) {
                    Directory.Delete(stage, true);
                    return "The update package does not contain AppGroup.";
                }

                static string Esc(string s) => s.Replace("%", "%%");   // % is special inside a batch file
                string bat = Path.Combine(Path.GetTempPath(), "AppGroup_upd_" + Guid.NewGuid().ToString("N") + ".bat");
                int pid = Environment.ProcessId;
                string script = $@"@echo off
chcp 65001 >nul
:wait
tasklist /FI ""PID eq {pid}"" /NH 2>nul | find ""{pid}"" >nul
if not errorlevel 1 (
  ping -n 2 127.0.0.1 >nul
  goto wait
)
robocopy ""{Esc(root)}"" ""{Esc(appDir)}"" /E /XD ""{Esc(Path.Combine(appDir, "config"))}"" /R:10 /W:1 /NFL /NDL /NJH /NJS /NP >nul
start """" ""{Esc(exe)}""
rd /s /q ""{Esc(stage)}""
del ""%~f0""
";
                File.WriteAllText(bat, script, new UTF8Encoding(false));
                Process.Start(new ProcessStartInfo {
                    FileName = "cmd.exe",
                    Arguments = $"/c \"\"{bat}\"\"",
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
                return null;
            }
            catch (Exception ex) {
                Debug.WriteLine($"Portable update: {ex.Message}");
                try { if (Directory.Exists(stage)) Directory.Delete(stage, true); } catch { }
                return "Could not prepare the update.";
            }
        }

        /// <summary>
        /// Downloads the installer to temp and starts it. Returns an error message, or null when the installer was started.
        /// progress reports 0..100 while downloading; it reports nothing when the size is unknown.
        /// The caller should exit the app afterwards so the installer can replace its files.
        /// </summary>
        public static async Task<string> DownloadAndRunAsync(UpdateInfo u, IProgress<int> progress = null) {
            const long MaxBytes = 500_000_000;
            if (!CanSelfUpdate) return "AppGroup can't write to its own folder.";
            if (string.IsNullOrEmpty(u?.DownloadUrl)) return "No installer was found for this version.";

            bool portable = IsPortable();
            string tmpDir = Path.Combine(Path.GetTempPath(), "AppGroup_upd_" + Guid.NewGuid().ToString("N"));
            try {
                var uri = new Uri(u.DownloadUrl);
                if (uri.Scheme != Uri.UriSchemeHttps || !uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase))
                    return "The update is not hosted on GitHub.";   // only the first URL is checked; GitHub then redirects to its CDN

                // The file keeps the release asset's own name (e.g. AppGroup-1.2.0-win-x64-Setup.exe);
                // the random part lives in the folder name, so two downloads can't collide.
                Directory.CreateDirectory(tmpDir);
                string tmp = Path.Combine(tmpDir, Path.GetFileName(uri.LocalPath));

                using var resp = await _downloadClient.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead);
                resp.EnsureSuccessStatusCode();
                long? total = resp.Content.Headers.ContentLength;
                if (total > MaxBytes) { CleanTemp(tmpDir); return "The update file is too large."; }

                using var sha = SHA256.Create();
                await using (var src = await resp.Content.ReadAsStreamAsync())
                await using (var fs = File.Create(tmp)) {
                    var buffer = new byte[81920];
                    long read = 0;
                    int last = -1, n;
                    while ((n = await src.ReadAsync(buffer)) > 0) {
                        await fs.WriteAsync(buffer.AsMemory(0, n));
                        sha.TransformBlock(buffer, 0, n, null, 0);
                        read += n;
                        if (read > MaxBytes) { fs.Close(); CleanTemp(tmpDir); return "The update file is too large."; }
                        if (total > 0) {
                            int pct = (int)(read * 100 / total.Value);
                            if (pct != last) { last = pct; progress?.Report(pct); }
                        }
                    }
                    sha.TransformFinalBlock(buffer, 0, 0);
                }

                // Checked only when GitHub gave a digest for the asset.
                if (u.DownloadSha256.Length > 0
                    && !Convert.ToHexString(sha.Hash!).Equals(u.DownloadSha256, StringComparison.OrdinalIgnoreCase)) {
                    CleanTemp(tmpDir);
                    return "The downloaded file does not match its checksum.";
                }

                if (portable) return ApplyPortableUpdate(tmp);

                Process.Start(new ProcessStartInfo { FileName = tmp, UseShellExecute = true });
                return null;   // the installer is running from tmpDir, so it can't be deleted yet
            }
            catch (Exception ex) {
                Debug.WriteLine($"App update download: {ex.Message}");
                CleanTemp(tmpDir);
                return "Could not download the update.";
            }
        }

        private static void CleanTemp(string dir) {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        }
        /// <summary>Exits the process after the installer was started. Shuts extensions down first so the next start isn't treated as a crash.</summary>
        public static void ExitApp() {
            try { ExtensionManager.Shutdown(); } catch { }
            Environment.Exit(0);
        }

        /// <summary>
        /// Compares two version strings to determine if the latest is newer
        /// </summary>
        private static bool IsNewerVersion(string current, string latest) {
            try {
                if (string.IsNullOrEmpty(current) || string.IsNullOrEmpty(latest)) {
                    return false;
                }

                // Strip pre-release suffixes (e.g., "1.2.0-beta.1" -> "1.2.0")
                var currentClean = StripPreReleaseSuffix(current);
                var latestClean = StripPreReleaseSuffix(latest);

                // Parse versions
                if (Version.TryParse(currentClean, out var currentVersion) &&
                    Version.TryParse(latestClean, out var latestVersion)) {
                    return latestVersion > currentVersion;
                }
            }
            catch (Exception ex) {
                Debug.WriteLine($"Error comparing versions: {ex.Message}");
            }
            return false;
        }

        /// <summary>
        /// Strips pre-release suffixes from version strings (e.g., "1.2.0-beta.1" -> "1.2.0")
        /// </summary>
        private static string StripPreReleaseSuffix(string version) {
            if (string.IsNullOrEmpty(version)) {
                return version;
            }

            var hyphenIndex = version.IndexOf('-');
            return hyphenIndex > 0 ? version[..hyphenIndex] : version;
        }

        /// <summary>
        /// Opens the releases page in the default browser
        /// </summary>
        public static void OpenReleasesPage(string url = "") {
            try {
                var targetUrl = string.IsNullOrEmpty(url) ? RELEASES_URL : url;
                Process.Start(new ProcessStartInfo {
                    FileName = targetUrl,
                    UseShellExecute = true
                });
            }
            catch (Exception ex) {
                Debug.WriteLine($"Error opening releases page: {ex.Message}");
            }
        }
    }
}