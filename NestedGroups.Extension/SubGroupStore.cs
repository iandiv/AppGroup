#nullable enable
using AppGroup.Extensibility;
using Microsoft.UI.Xaml;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace NestedGroups;

// What the extension knows about groups, fed by IGroupAware.GroupsChanged (rebuilt on every call).
// Each group stores its own "subLooks" field: { "<ChildGroupName>": SubDto } = how each group inside it looks when opened from it.
internal static class SubGroupStore
{
    internal const string Key = "subLooks";
    internal const string AllKey = "*";   // "Apply to all groups": one shared look for every group inside the parent (a group name cannot contain "*")
    internal static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    internal sealed record PreviewItem(string Label, string? FilePath, string? IconFile);

    private sealed record Entry(GroupInfo Info, List<string> Children, Dictionary<string, SubDto> Looks);

    private static Dictionary<string, Entry> _byName = new(StringComparer.OrdinalIgnoreCase);
    private static Dictionary<int, Entry> _byId = new();

    public static void Update(IReadOnlyList<GroupInfo> groups)
    {
        var names = new HashSet<string>(groups.Select(g => g.Name), StringComparer.OrdinalIgnoreCase);
        var byName = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        var byId = new Dictionary<int, Entry>();
        foreach (var g in groups)
        {
            var kids = new List<string>();
            foreach (var path in g.Items)
                if (GroupNameOf(path) is { } n && names.Contains(n) && !n.Equals(g.Name, StringComparison.OrdinalIgnoreCase)
                    && !kids.Contains(n, StringComparer.OrdinalIgnoreCase))
                    kids.Add(n);
            var e = new Entry(g, kids, Parse(g.GetString(Key)));
            byName[g.Name] = e;
            byId[g.Id] = e;
        }
        _byName = byName;
        _byId = byId;
        HostIconCache.Locate(groups.Select(g => g.IconPath));   // finds the host's icon_cache.json from the group icons
    }

    // A group item is the shortcut Groups\<Name>\<Name>.lnk
    private static string? GroupNameOf(string path)
    {
        if (string.IsNullOrEmpty(path) || !path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return null;
        string stem = Path.GetFileNameWithoutExtension(path);
        string? dir = Path.GetFileName(Path.GetDirectoryName(path));
        return string.Equals(stem, dir, StringComparison.OrdinalIgnoreCase) ? stem : null;
    }

    internal static Dictionary<string, SubDto> Parse(string? text)
    {
        var d = new Dictionary<string, SubDto>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(text)) return d;
        try
        {
            var raw = JsonSerializer.Deserialize<Dictionary<string, SubDto>>(text, Json);
            if (raw != null) foreach (var kv in raw) if (kv.Value != null) d[kv.Key] = kv.Value;
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"NestedGroups subLooks: {ex.Message}"); }
        return d;
    }

    public static string? NameOf(int groupId) => _byId.TryGetValue(groupId, out var e) ? e.Info.Name : null;

    // Number of items in a group (apps, folders and groups), as the popup counts them.
    public static int ItemCountOf(string name) =>
        _byName.TryGetValue(name, out var e) ? e.Info.Items.Count() : 0;

    // The popup's theme as the host last reported it (NestedGroupsExtension.Configure), for the Sub Group tab preview.
    public static ElementTheme Theme { get; set; } = ElementTheme.Default;

    // Items of a group as the preview draws them: a group item shows that group's name and icon, anything else its file name.
    // (GroupInfo has paths only, so a custom tooltip or icon set on an item is not known here.)
    public static IReadOnlyList<PreviewItem> PreviewItemsOf(string name)
    {
        var list = new List<PreviewItem>();
        if (!_byName.TryGetValue(name, out var e)) return list;
        foreach (var path in e.Info.Items)
        {
            if (GroupNameOf(path) is { } g && _byName.TryGetValue(g, out var ge))
                list.Add(new PreviewItem(ge.Info.Name, path, ge.Info.IconPath));
            else
                list.Add(new PreviewItem(Directory.Exists(path) ? Path.GetFileName(path.TrimEnd('\\', '/')) : Path.GetFileNameWithoutExtension(path), path, null));
        }
        return list;
    }

    // The groups among a list of item paths (the editor's items as they are now, saved or not).
    public static IReadOnlyList<(string Name, string? Icon)> ChildrenOfPaths(IEnumerable<string> paths, string? self)
    {
        var list = new List<(string, string?)>();
        foreach (var path in paths)
            if (GroupNameOf(path) is { } n && _byName.TryGetValue(n, out var ge)
                && !n.Equals(self, StringComparison.OrdinalIgnoreCase)
                && !list.Any(k => k.Item1.Equals(ge.Info.Name, StringComparison.OrdinalIgnoreCase)))
                list.Add((ge.Info.Name, ge.Info.IconPath));
        return list;
    }

    public static IReadOnlyList<(string Name, string? Icon)> ChildrenOf(int groupId) =>
        _byId.TryGetValue(groupId, out var e)
            ? e.Children.Select(c => (c, _byName.TryGetValue(c, out var ce) ? ce.Info.IconPath : null)).ToList()
            : new List<(string, string?)>();

    // The choice saved in <parent> for <child>; null = none saved (use the parent's look).
    // The look entry that applies to <child>: the shared one when "Apply to all groups" is on, else the child's own (null = none saved).
    internal static SubDto? Effective(Dictionary<string, SubDto> looks, string child) =>
        looks.TryGetValue(AllKey, out var all) ? all
        : looks.TryGetValue(child, out var s) ? s : null;

    public static SubDto? EdgeFor(string? parent, string child) =>
        parent != null && _byName.TryGetValue(parent, out var e) ? Effective(e.Looks, child) : null;

    // The host does not say which group's popup was clicked, so the first level works it out from the groups that hold <child>.
    // One parent: its choice. Several: the only one that has a choice saved, else none (parent look).
    public static SubDto? GuessEdge(string child)
    {
        var parents = _byName.Values.Where(e => e.Children.Contains(child, StringComparer.OrdinalIgnoreCase)).ToList();
        if (parents.Count == 1) return EdgeFor(parents[0].Info.Name, child);
        var withLook = parents.Where(e => Effective(e.Looks, child) != null).ToList();
        return withLook.Count == 1 ? Effective(withLook[0].Looks, child) : null;
    }
}