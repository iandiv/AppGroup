using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace HoverOpen;

// Snapshot of the pinned shortcuts for one visit to the taskbar.
internal sealed class TaskbarPins
{
    private readonly List<(string Name, string Path)> _groups = new();
    private readonly List<string> _others = new();
    public bool HasGroups => _groups.Count != 0;

    public void Add(string file, string target, string args, string[] groupNames)
    {
        string name = Path.GetFileNameWithoutExtension(file);
        string group = args.Length >= 2 && args[0] == '"' && args[^1] == '"' ? args[1..^1] : args;
        // AppGroup.exe can also be pinned directly or used by a separator (--silent).
        if (Path.GetFileName(target).Equals("AppGroup.exe", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(group) && !group.Equals("--silent", StringComparison.OrdinalIgnoreCase)
            && groupNames.Contains(group, StringComparer.OrdinalIgnoreCase))
            _groups.Add((group.Normalize(), file));
        else if (name.Length > 0)
            _others.Add(name.Normalize());
    }

    public string? Match(string label)
    {
        if (!HasGroups || string.IsNullOrWhiteSpace(label)) return null;
        label = label.Normalize();
        var best = Owner(label);
        if (best == null) return null;

        // HoverOpen sends a real click. Even if Explorer shortens "Work Hub"
        // to "Work", the presence of that other pin makes it unsafe to click.
        foreach (string other in _others)
            if (other.Contains(best.Value.Name, StringComparison.OrdinalIgnoreCase) || HasWholeName(label, other))
                return null;
        return best.Value.Path;
    }

    // The group a label belongs to: the longest group name found in it as a whole name, so the label
    // of "group test" is not also taken for the group "test". Null when none fits or two groups tie.
    private (string Name, string Path)? Owner(string label)
    {
        (string Name, string Path)? best = null;
        bool tie = false;
        foreach (var group in _groups)
        {
            if (!HasWholeName(label, group.Name)) continue;
            if (best == null || group.Name.Length > best.Value.Name.Length) { best = group; tie = false; }
            else if (group.Name.Length == best.Value.Name.Length) tie = true;
        }
        return tie ? null : best;
    }

    // Explorer may mirror a pin once on each taskbar. A second hit on one bar,
    // or a different matching label on any bar, could be a different app.
    // Check the raw labels, not Match(label): the latter can suppress a collision.
    public bool AllowsClick(string path, string label, string[][] bars)
    {
        if (string.IsNullOrEmpty(path) || Match(label) != path || bars.Length == 0) return false;
        string group = _groups.First(p => p.Path == path).Name;
        label = label.Normalize();
        bool seen = false;
        foreach (var bar in bars)
        {
            if (bar.Length == 0) return false;
            bool hit = false;
            foreach (string value in bar)
            {
                if (string.IsNullOrWhiteSpace(value)) return false;
                string text = value.Normalize();
                if (!HasWholeName(text, group)) continue;
                // A longer pinned group that contains this name ("group test" for "test") is another button.
                var owner = Owner(text);
                if (owner != null && owner.Value.Path != path) continue;
                if (hit || !text.Equals(label, StringComparison.OrdinalIgnoreCase)) return false;
                hit = seen = true;
            }
        }
        return seen;
    }

    private static bool HasWholeName(string label, string name)
    {
        int start = 0;
        while ((start = label.IndexOf(name, start, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            int end = start + name.Length;
            if ((start == 0 || !IsWordPart(label, start - 1)) &&
                (end == label.Length || !IsWordPart(label, end))) return true;
            start++;
        }
        return false;
    }

    // Check a full Unicode character on either side, including combining marks.
    private static bool IsWordPart(string text, int index)
    {
        if (char.IsLowSurrogate(text[index])) index--;
        var rune = Rune.GetRuneAt(text, index);
        return Rune.IsLetterOrDigit(rune) || Rune.GetUnicodeCategory(rune) is
            UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark;
    }
}