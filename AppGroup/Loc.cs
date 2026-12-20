using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace AppGroup {
    /// <summary>One selectable UI language, read from the "_meta" block of its Languages/&lt;tag&gt;.json.</summary>
    public sealed record LanguageInfo(string Tag, string Name, bool IsRtl, bool IsDraft);

    /// <summary>
    /// Runtime localization. English is embedded in the exe and is always the fallback; every other language is a
    /// Languages/&lt;tag&gt;.json next to the exe, so a new language needs no code change.
    /// Call <see cref="Init"/> once at process start. Call <see cref="SetLanguage"/> on the UI thread to switch live.
    /// </summary>
    public static partial class Loc {
        public const string SystemChoice = "System";
        public const string EnvVar = "APPGROUP_LANG";   // testing override, wins over the saved choice
        private const string FallbackTag = "en";
        private const string EmbeddedEnglish = "AppGroup.Languages.en.json";

        private sealed record Parsed(string Name, bool IsRtl, bool IsDraft, Dictionary<string, string> Strings);

        private static Dictionary<string, string> _fallback = new(StringComparer.Ordinal);
        private static Dictionary<string, string> _current = new(StringComparer.Ordinal);

        public static string CurrentTag { get; private set; } = FallbackTag;
        public static bool IsRtl { get; private set; }

        /// <summary>Raised on the thread that called <see cref="SetLanguage"/>, after every bound element was refreshed.</summary>
        public static event Action? LanguageChanged;

        // Folder with the non-English files. Settable so tests can point it elsewhere.
        internal static string LanguagesDir { get; set; } = Path.Combine(AppContext.BaseDirectory, "Languages");

        /// <summary>Picks the language for this process: APPGROUP_LANG, then the saved choice, then the Windows UI language, then English.</summary>
        public static void Init(string? savedChoice) {
            _fallback = LoadEnglish()?.Strings ?? new Dictionary<string, string>(StringComparer.Ordinal);
            Load(Resolve(savedChoice));
        }

        /// <summary>Switches language now. Must run on the UI thread: it refreshes every element that uses Loc.Uid.</summary>
        public static void SetLanguage(string? choice) {
            Load(Resolve(choice));
            ReapplyAll();
            LanguageChanged?.Invoke();
        }

        // Implemented in Loc.Uid.cs (needs WinUI); absent in the test build.
        static partial void ReapplyAll();

        public static string T(string key) => TryGet(key, out string value) ? value : key;

        public static string T(string key, params object[] args) {
            string format = T(key);
            try { return string.Format(CultureInfo.CurrentCulture, format, args); }
            catch (FormatException) { return format; }   // a bad placeholder in a translation must not crash the UI
        }

        /// <summary>Every language that can be selected, English included, sorted by tag.</summary>
        public static IReadOnlyList<LanguageInfo> GetAvailableLanguages() {
            var list = new List<LanguageInfo>();
            foreach (var (tag, path) in AvailableFiles().OrderBy(f => f.Key, StringComparer.OrdinalIgnoreCase)) {
                Parsed? p = path == null ? LoadEnglish() : ParseFile(tag, path);
                if (p != null) list.Add(new LanguageInfo(tag, p.Name, p.IsRtl, p.IsDraft));
            }
            return list;
        }

        internal static bool TryGet(string key, out string value) {
            if (_current.TryGetValue(key, out string? v) && !string.IsNullOrEmpty(v)) { value = v; return true; }
            if (_fallback.TryGetValue(key, out v) && !string.IsNullOrEmpty(v)) { value = v; return true; }   // missing or empty -> English
            value = "";
            return false;
        }

        // ───────────── choosing a language ─────────────

        internal static (string Tag, string? Path) Resolve(string? savedChoice) {
            var files = AvailableFiles();
            bool system = string.IsNullOrWhiteSpace(savedChoice) || savedChoice.Equals(SystemChoice, StringComparison.OrdinalIgnoreCase);
            string?[] candidates = {
                Environment.GetEnvironmentVariable(EnvVar),
                system ? null : savedChoice,
                CultureInfo.CurrentUICulture.Name
            };
            foreach (string? candidate in candidates) {
                if (string.IsNullOrWhiteSpace(candidate)) continue;
                string? tag = Match(candidate.Trim(), files.Keys);
                if (tag != null) return (tag, files[tag]);
            }
            return (FallbackTag, null);
        }

        // exact tag -> drop subtags (pt-PT -> pt) -> any region of the same language (pt-AO -> pt-BR) -> null
        private static string? Match(string tag, IEnumerable<string> available) {
            var set = new HashSet<string>(available, StringComparer.OrdinalIgnoreCase);
            tag = Alias(tag.Replace('_', '-'));
            for (string t = tag; ; ) {
                if (set.TryGetValue(t, out string? actual)) return actual;
                int i = t.LastIndexOf('-');
                if (i < 0) break;
                t = t.Substring(0, i);
            }
            string lang = tag.Split('-')[0];
            return set.OrderBy(a => a, StringComparer.OrdinalIgnoreCase)
                      .FirstOrDefault(a => a.Split('-')[0].Equals(lang, StringComparison.OrdinalIgnoreCase));
        }

        // Windows and file names disagree on a few tags: zh-Hans/zh-Hant, and old ISO codes.
        private static string Alias(string tag) {
            string lower = tag.ToLowerInvariant();
            string lang = lower.Split('-')[0];
            if (lang == "zh") {
                bool traditional = lower.Contains("-hant") || lower.EndsWith("-tw") || lower.EndsWith("-hk") || lower.EndsWith("-mo");
                return traditional ? "zh-TW" : "zh-CN";
            }
            return lang switch { "iw" => "he", "in" => "id", "tl" => "fil", "no" or "nn" => "nb", _ => tag };
        }

        // tag -> file path. English is embedded, so its path is null and it is always present.
        private static Dictionary<string, string?> AvailableFiles() {
            var files = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase) { [FallbackTag] = null };
            try {
                if (Directory.Exists(LanguagesDir)) {
                    foreach (string path in Directory.EnumerateFiles(LanguagesDir, "*.json")) {
                        string tag = Alias(Path.GetFileNameWithoutExtension(path));
                        if (!tag.Equals(FallbackTag, StringComparison.OrdinalIgnoreCase)) files[tag] = path;
                    }
                }
            }
            catch (Exception ex) { Debug.WriteLine($"Loc: cannot list {LanguagesDir}: {ex.Message}"); }
            return files;
        }

        private static void Load(string tag, string? path) {
            Parsed? parsed = path == null ? null : ParseFile(tag, path);
            if (parsed == null) {   // English, or a missing/broken file: fall back to English
                tag = FallbackTag;
                parsed = LoadEnglish();
            }
            _current = tag == FallbackTag ? _fallback : parsed!.Strings;
            CurrentTag = tag;
            IsRtl = parsed?.IsRtl ?? false;
        }

        private static void Load((string Tag, string? Path) choice) => Load(choice.Tag, choice.Path);

        // ───────────── reading files ─────────────

        private static Parsed? LoadEnglish() {
            try {
                using Stream? stream = typeof(Loc).Assembly.GetManifestResourceStream(EmbeddedEnglish);
                if (stream == null) return null;
                using var reader = new StreamReader(stream);
                return Parse(FallbackTag, reader.ReadToEnd());
            }
            catch (Exception ex) {
                Debug.WriteLine($"Loc: cannot read embedded English: {ex.Message}");
                return null;
            }
        }

        private static Parsed? ParseFile(string tag, string path) {
            try { return Parse(tag, File.ReadAllText(path)); }
            catch (Exception ex) {
                Debug.WriteLine($"Loc: cannot read {path}: {ex.Message}");
                return null;
            }
        }

        private static Parsed? Parse(string tag, string json) {
            try {
                using JsonDocument doc = JsonDocument.Parse(json, new JsonDocumentOptions {
                    AllowTrailingCommas = true,
                    CommentHandling = JsonCommentHandling.Skip
                });
                string name = tag;
                bool rtl = false, draft = true;   // a file that does not say it was reviewed counts as a draft
                var strings = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (JsonProperty p in doc.RootElement.EnumerateObject()) {
                    if (p.Name == "_meta" && p.Value.ValueKind == JsonValueKind.Object) {
                        if (p.Value.TryGetProperty("name", out JsonElement n) && n.ValueKind == JsonValueKind.String) name = n.GetString() ?? tag;
                        if (p.Value.TryGetProperty("direction", out JsonElement d) && d.ValueKind == JsonValueKind.String) rtl = string.Equals(d.GetString(), "rtl", StringComparison.OrdinalIgnoreCase);
                        if (p.Value.TryGetProperty("status", out JsonElement s) && s.ValueKind == JsonValueKind.String) draft = !string.Equals(s.GetString(), "reviewed", StringComparison.OrdinalIgnoreCase);
                    }
                    else if (p.Value.ValueKind == JsonValueKind.String) {
                        strings[p.Name] = p.Value.GetString() ?? "";
                    }
                }
                return new Parsed(name, rtl, draft, strings);
            }
            catch (Exception ex) {
                Debug.WriteLine($"Loc: invalid language file '{tag}': {ex.Message}");
                return null;
            }
        }
    }
}
