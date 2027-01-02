using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FolderPopup
{
    internal enum LabelPos { Right, Bottom }
    internal enum HeaderPos { Top, Bottom }
    internal enum ItemLayout { Default, Card }

    // Everything about how a folder popup looks. Built either from this extension's own settings
    // or from the main popup's appearance (FromMain), and read by FolderEntry and FolderPopupWindow.
    internal sealed record Look(
        int IconSize,              // px: Tiny 16, Small 20, Normal 24, Large 32
        bool ShowLabels,
        int LabelSize,             // px
        LabelPos LabelPosition,
        int Columns,
        bool ShowHeader,           // header text is the folder name
        HeaderPos HeaderPosition,
        ItemLayout Layout,
        string SortMode = FolderSort.Default)   // order of the items in the popup (see FolderSort)
    {
        public const int MaxColumns = 2;   // folder popups: 2 columns at most

        public bool ShowTooltips { get; init; } = true;
        public bool ShowEditButton { get; init; } = true;
        public bool ShowSearchButton { get; init; } = true;
        public string SearchPosition { get; init; }   // Top | Bottom, else the header's side

        // Same look as before the grid rewrite (the icon is 24 where it was 22).
        public static readonly Look Default =
            new(24, true, 12, LabelPos.Right, 1, false, HeaderPos.Top, ItemLayout.Default);

        // ── parsing ──────────────────────────────────────────────────────────

        // Copy of the host's IconMetrics table. Keep in sync with the host.
        public static int IconPx(string name) => (name ?? "").Trim().ToLowerInvariant() switch
        {
            "tiny" => 16,
            "small" => 20,
            "large" => 32,
            _ => 24
        };

        // The host may name more positions than this popup draws: Left counts as Right, Top as Bottom.
        public static LabelPos ParseLabelPos(string name) =>
            (name ?? "").Trim().ToLowerInvariant() is "bottom" or "top" ? LabelPos.Bottom : LabelPos.Right;

        public static HeaderPos ParseHeaderPos(string name) =>
            string.Equals((name ?? "").Trim(), "Bottom", StringComparison.OrdinalIgnoreCase) ? HeaderPos.Bottom : HeaderPos.Top;

        public static ItemLayout ParseLayout(string name) =>
            string.Equals((name ?? "").Trim(), "Card", StringComparison.OrdinalIgnoreCase) ? ItemLayout.Card : ItemLayout.Default;

        // The main popup's appearance. A field the host did not send keeps this extension's own value,
        // so an older host that sends only some fields still works.
        public static Look FromMain(MainDto m, Look own) => new(
            m.IconSize != null ? IconPx(m.IconSize) : own.IconSize,
            m.ShowLabels ?? own.ShowLabels,
            m.LabelSize is int ls && ls > 0 ? Math.Clamp(ls, 8, 28) : own.LabelSize,
            m.LabelPosition != null ? ParseLabelPos(m.LabelPosition) : own.LabelPosition,
            m.Columns is int c && c > 0 ? Math.Clamp(c, 1, MaxColumns) : own.Columns,
            m.ShowHeader ?? own.ShowHeader,
            m.HeaderPosition != null ? ParseHeaderPos(m.HeaderPosition) : own.HeaderPosition,
            m.Layout != null ? ParseLayout(m.Layout) : own.Layout)
        {
            ShowTooltips = m.ShowTooltips ?? true, ShowEditButton = m.ShowEditButton ?? true,
            ShowSearchButton = m.ShowSearchButton ?? true, SearchPosition = m.SearchPosition
        };

        // ── sizing (DIPs) ────────────────────────────────────────────────────

        // A plain full-width row: used for "(Empty)", "(Access denied)" and the Ctrl+click options view,
        // whatever the look is (an icon-only grid has no room for text).
        public Look Wide() => this with
        {
            ShowLabels = true,
            LabelPosition = LabelPos.Right,
            Columns = 1,
            Layout = ItemLayout.Default
        };

        // Card needs a header (as in the main popup): without one the layout is Default.
        public Look Normalized() => ShowHeader || Layout == ItemLayout.Default ? this : this with { Layout = ItemLayout.Default };

        // The main popup's Card header is taller (its edit button has 10 padding and the header 5 margin)
        public double HeaderHeight => Layout == ItemLayout.Card
            ? Math.Max(44.0, LabelSize * 2.4 + 10)
            : Math.Max(34.0, LabelSize * 2.4);

        // Size of one item and the margin around it. The slot on the grid is W + 2*M by H + 2*M.
        // Right labels with the default look give 36 high, 248 wide (260 window), as before.
        public (double W, double H, double M) Cell()
        {
            double m = 1;
            double line = Math.Ceiling(LabelSize * 1.4);
            double w, h;
            if (!ShowLabels)
            {
                w = IconSize + 28;
                h = IconSize + 24;
            }
            else if (LabelPosition == LabelPos.Right)
            {
                w = 248;
                h = Math.Max(36.0, Math.Max(IconSize + 14.0, LabelSize * 2.4));
            }
            else
            {
                w = Math.Max(76, IconSize + 44);
                h = IconSize + 26 + 2 * line;      // icon, gap, up to two lines of text
            }
            return (w, h, m);
        }
    }

    // The order of the items of a folder popup. "Folders first" is the order the popup always had.
    internal static class FolderSort
    {
        public const string FoldersFirst = "Folders first";
        public const string NameAZ = "Name (A-Z)";
        public const string NameZA = "Name (Z-A)";
        public const string Modified = "Date modified";
        public static readonly string[] Modes = { FoldersFirst, NameAZ, NameZA, Modified };

        // What a folder popup uses until the user picks something else.
        public const string Default = NameAZ;

        // A file is sorted by its name without the extension, as the popup shows it.
        private static string Key(string name, bool folder) => folder ? name : Path.GetFileNameWithoutExtension(name);

        public static List<T> Apply<T>(IEnumerable<T> items, string mode, Func<T, string> name, Func<T, bool> isFolder, Func<T, DateTime> time)
        {
            switch (mode)
            {
                case NameAZ: return items.OrderBy(i => Key(name(i), isFolder(i))).ToList();
                case NameZA: return items.OrderByDescending(i => Key(name(i), isFolder(i))).ToList();
                case Modified: return items.OrderByDescending(time).ToList();
                default:
                    var list = items.ToList();
                    var result = new List<T>(list.Count);
                    result.AddRange(list.Where(isFolder).OrderBy(i => name(i)));
                    result.AddRange(list.Where(i => !isFolder(i)).OrderBy(i => Key(name(i), false)));
                    return result;
            }
        }
    }
}