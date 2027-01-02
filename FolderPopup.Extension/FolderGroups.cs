#nullable enable
using AppGroup.Extensibility;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace FolderPopup
{
    // The look of one folder inside a group (stored in the group's "folderLooks" field, keyed by the folder's path).
    // Mode: custom (the values below; the default) | main (follow the main popup).
    internal sealed class FolderLookDto
    {
        public string Mode { get; set; } = "custom";
        public string IconSize { get; set; } = "Small";
        public bool ShowLabels { get; set; } = true;
        public int LabelSize { get; set; } = 12;
        public string LabelPosition { get; set; } = "Right";
        public int Columns { get; set; } = 1;
        public string Layout { get; set; } = "Default";
        public bool ShowHeader { get; set; }
        public string HeaderPosition { get; set; } = "Top";
        public string SortMode { get; set; } = FolderSort.Default;
        public bool ShowTooltips { get; set; } = true;
        public bool ShowEditButton { get; set; } = true;
        public bool ShowSearchButton { get; set; } = true;
        public string SearchPosition { get; set; }   // null = the header's side

        public bool IsCustom => string.Equals(Mode, "custom", StringComparison.OrdinalIgnoreCase);

        public FolderLookDto Clone() => (FolderLookDto)MemberwiseClone();
    }

    // What the extension knows about groups, fed by IGroupAware.GroupsChanged (rebuilt on every call).
    // Each group stores its own "folderLooks" field: { "<folder path>": FolderLookDto } = how each folder inside it looks when opened.
    internal static class FolderGroups
    {
        internal const string Key = "folderLooks";
        internal const string AllKey = "*";   // "Apply to all folders": one shared look for every folder in the group
        internal static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

        private static Dictionary<string, GroupInfo> _byName = new(StringComparer.OrdinalIgnoreCase);
        private static Dictionary<int, GroupInfo> _byId = new();

        public static void Update(IReadOnlyList<GroupInfo> groups)
        {
            var byName = new Dictionary<string, GroupInfo>(StringComparer.OrdinalIgnoreCase);
            var byId = new Dictionary<int, GroupInfo>();
            foreach (var g in groups) { byName[g.Name] = g; byId[g.Id] = g; }
            _byName = byName;
            _byId = byId;
        }

        // The group the popup chain was opened from (payload.root). Null when the host does not say (older host, Home).
        public static GroupInfo? Get(string? name) =>
            !string.IsNullOrEmpty(name) && _byName.TryGetValue(name, out var g) ? g : null;

        public static string? NameOf(int? groupId) => groupId is int id && _byId.TryGetValue(id, out var g) ? g.Name : null;

        // ── folder looks ──

        // The look entry that applies to <key>: the shared one when "Apply to all folders" is on, else the folder's own (null = none saved).
        internal static FolderLookDto? Effective(Dictionary<string, FolderLookDto> looks, string key) =>
            looks.TryGetValue(AllKey, out var all) ? all
            : looks.TryGetValue(key, out var d) ? d : null;

        internal static string Norm(string path) => (path ?? "").Trim().TrimEnd('\\', '/');

        internal static Dictionary<string, FolderLookDto> Parse(string? text)
        {
            var d = new Dictionary<string, FolderLookDto>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(text)) return d;
            try
            {
                var raw = JsonSerializer.Deserialize<Dictionary<string, FolderLookDto>>(text, Json);
                if (raw != null) foreach (var kv in raw) if (kv.Value != null) d[Norm(kv.Key)] = kv.Value;
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"FolderPopup folderLooks: {ex.Message}"); }
            return d;
        }

        internal static string Serialize(Dictionary<string, FolderLookDto> looks) => JsonSerializer.Serialize(looks, Json);

        internal static Look ToLook(FolderLookDto d) => new(
            Look.IconPx(d.IconSize),
            d.ShowLabels,
            Math.Clamp(d.LabelSize, 8, 28),
            Look.ParseLabelPos(d.LabelPosition),
            Math.Clamp(d.Columns, 1, Look.MaxColumns),
            d.ShowHeader,
            Look.ParseHeaderPos(d.HeaderPosition),
            Look.ParseLayout(d.Layout),
            FolderSort.Modes.Contains(d.SortMode) ? d.SortMode : FolderSort.Default)
        {
            ShowTooltips = d.ShowTooltips, ShowEditButton = d.ShowEditButton,
            ShowSearchButton = d.ShowSearchButton, SearchPosition = d.SearchPosition
        };

        // The look saved for <folder> in <root>: its own settings by default (nothing saved yet counts as custom with the default
        // values); null = the folder was set to follow the main popup.
        // The host does not always say which group's popup was clicked (taskbar click on a one-folder group): then the groups
        // that saved something for this folder are used. Exactly one custom look wins; nothing saved anywhere gives the default
        // custom look; anything else (set to follow main, or several different groups) follows the main popup.
        public static Look? CustomLookFor(GroupInfo? root, string folder)
        {
            string key = Norm(folder);
            if (root != null)
            {
                var d = Effective(Parse(root.GetString(Key)), key) ?? new FolderLookDto();
                return d.IsCustom ? ToLook(d) : null;
            }

            var hits = new List<FolderLookDto>();
            bool anySaved = false;
            foreach (var g in _byName.Values)
                if (Effective(Parse(g.GetString(Key)), key) is { } d)
                {
                    anySaved = true;
                    if (d.IsCustom) hits.Add(d);
                }
            if (!anySaved) return ToLook(new FolderLookDto());
            return hits.Count == 1 ? ToLook(hits[0]) : null;
        }

        // ── folders of a group ──

        // The folder an item stands for: the folder itself, or the target of a shortcut to a folder. Null for anything else.
        // The folder an item stands for: the folder itself. A shortcut (.lnk) to a folder is a shortcut, not a folder: null.
        internal static string? ResolveFolder(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            return Directory.Exists(path) ? Norm(path) : ShellSpace.Is(path) ? Norm(path) : null;
        }

        // How many items the group has (apps, folders and groups). <live> = the editor's items as they are now (saved or not).
        public static int ItemCountOf(int? groupId, string? live) =>
            live != null
                ? live.Split('\n', StringSplitOptions.RemoveEmptyEntries).Count(p => p.Trim().Length > 0)
                : groupId is int id && _byId.TryGetValue(id, out var g) ? g.Items.Count : 0;

        // The folders among the group's items. <live> = the editor's items as they are now (saved or not); without it the saved group is used.
        public static IReadOnlyList<string> FoldersOf(int? groupId, string? live)
        {
            IEnumerable<string> paths = live != null
                ? live.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                : groupId is int id && _byId.TryGetValue(id, out var g) ? g.Items : Enumerable.Empty<string>();
            var list = new List<string>();
            foreach (var p in paths)
                if (ResolveFolder(p.Trim()) is { } f && !list.Contains(f, StringComparer.OrdinalIgnoreCase)) list.Add(f);
            return list;
        }

        // Open directly: a group with exactly one item, a folder (or a shortcut to one), skips its popup on the taskbar,
        // unless this group's "openDirectly" field is off. Returns the folder to open, or null to show the group popup.
        public static string? DirectTarget(GroupInfo g)
        {
            if (!g.GetBool("openDirectly", true) || g.Items.Count != 1) return null;
            string p = g.Items[0];
            return Directory.Exists(p) || ShellSpace.Is(p) ? p : null;
        }
    }
}