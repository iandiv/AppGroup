using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Collections.Generic;
using System.ComponentModel;

namespace NestedGroups
{
    internal sealed class Payload
    {
        public Dictionary<string, GroupDto> Groups { get; set; } = new();
        public bool ContentSlide { get; set; } = true;
        public bool LaunchAll { get; set; }
        public string Accent { get; set; }          // "#AARRGGBB" or null
        public MainDto Main { get; set; }           // appearance of the popup the user opened from the taskbar (null on an older host)
        public string Root { get; set; }            // the main group the popup chain was opened from (null on an older host)
    }

    // Customize > Sub Group choice for one parent->child pair (stored by the extension as a per-group field). Mode: parent | custom | own.
    // The fields below Mode are used only in "custom" mode (settings for the child inside that parent).
    internal sealed class SubDto
    {
        public string Mode { get; set; } = "parent";
        public int Columns { get; set; } = 3;
        public bool ShowHeader { get; set; }
        public string HeaderPosition { get; set; } = "Top";
        public string Layout { get; set; } = "Default";
        public string IconSize { get; set; } = "Normal";
        public bool ShowLabels { get; set; }
        public int LabelSize { get; set; } = 12;
        public string LabelPosition { get; set; } = "Bottom";

        public string SortMode { get; set; } = "Manual";
        public bool ShowTooltips { get; set; } = true;
        public bool ShowEditButton { get; set; } = true;
        public bool ShowSearchButton { get; set; } = true;
        public string SearchPosition { get; set; }   // null = the header's side

        public SubDto Clone() => (SubDto)MemberwiseClone();
    }

    internal sealed class MainDto
    {
        public string IconSize { get; set; } = "Normal";
        public bool ShowLabels { get; set; }
        public int LabelSize { get; set; } = 12;
        public string LabelPosition { get; set; } = "Bottom";
        public int Columns { get; set; }            // 0 on an older host: the fields below are then ignored
        public bool ShowHeader { get; set; }
        public string HeaderPosition { get; set; }
        public string Layout { get; set; }
        public string SortMode { get; set; }
    }

    // Copy of the host's IconMetrics table (IconMetrics.cs). Keep in sync with the host.
    internal readonly record struct IconMetrics(int Icon, int Button, int ButtonLabel, int HeightH, int WidthH)
    {
        public static IconMetrics For(string name) => name switch
        {
            "Tiny" => new IconMetrics(16, 28, 44, 28, 160),
            "Small" => new IconMetrics(20, 34, 50, 34, 170),
            "Large" => new IconMetrics(32, 50, 68, 50, 200),
            _ => new IconMetrics(24, 40, 56, 40, 180)
        };
    }

    // What one window uses to draw its group: the parent's look, the values saved for this group inside its parent, or its own.
    internal readonly record struct Look(IconMetrics M, bool ShowLabels, int LabelSize, string LabelPosition,
                                         int Columns, bool ShowHeader, string HeaderPosition, string Layout,
                                         string SortMode = "Manual");

    internal sealed class GroupDto
    {
        public string Name { get; set; }
        public bool ShowHeader { get; set; }
        public int Columns { get; set; } = 1;
        public bool ShowLabels { get; set; }
        public int LabelSize { get; set; } = 12;
        public string LabelPosition { get; set; } = "Bottom";
        public string HeaderPosition { get; set; } = "Top";
        public string Layout { get; set; } = "Default";
        public string IconSize { get; set; } = "Normal";
        public bool CanReorder { get; set; } = true;
        public bool ShowTooltips { get; set; } = true;
        public bool ShowEditButton { get; set; } = true;
        public bool ShowSearchButton { get; set; } = true;
        public string SearchPosition { get; set; }
        public List<ItemDto> Items { get; set; } = new();
    }

    internal sealed class ItemDto
    {
        public string Path { get; set; }
        public string Tooltip { get; set; }
        public string Args { get; set; }
        public string Kind { get; set; }            // app | folder | group
        public string Target { get; set; }          // folder path or subgroup name
        public string IconPath { get; set; }
    }

    internal sealed class NestedItem : INotifyPropertyChanged
    {
        public string Path { get; set; }
        public string ToolTip { get; set; }
        public string TipText { get; set; }   // null when the group has tooltips off
        public string Args { get; set; }
        public string Kind { get; set; }
        public Visibility SubgroupVisibility => Kind == "group" ? Visibility.Visible : Visibility.Collapsed;
        public string Target { get; set; }
        public string IconPath { get; set; }
        private BitmapImage _icon;
        public BitmapImage Icon
        {
            get => _icon;
            set { if (_icon != value) { _icon = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Icon))); } }
        }

        // True while this item's sub group is open and the "Sub group at the side" setting is on: the item keeps its highlight.
        private bool _subOpen;
        public bool SubOpen
        {
            get => _subOpen;
            set
            {
                if (_subOpen == value) return;
                _subOpen = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SubOpen)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HotVisibility)));
            }
        }

        // True while this item's right-click menu is open: the pointer is on the menu, so the item's own hover state is gone
        // and the item keeps the highlight until the menu closes.
        private bool _menuOpen;
        public bool MenuOpen
        {
            get => _menuOpen;
            set
            {
                if (_menuOpen == value) return;
                _menuOpen = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(MenuOpen)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HotVisibility)));
            }
        }

        public Visibility HotVisibility => _subOpen || _menuOpen ? Visibility.Visible : Visibility.Collapsed;

        public event PropertyChangedEventHandler PropertyChanged;
    }
}