using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using System;
using System.ComponentModel;

namespace FolderPopup
{
    public class FolderEntry : INotifyPropertyChanged
    {
        public string Name { get; set; }
        public string FullPath { get; set; }
        public bool IsFolder { get; set; }
        internal byte[] Pidl { get; set; }          // virtual shell items: absolute PIDL, the reliable way to get their icon
        internal DateTime Modified { get; set; }   // for the "Date modified" sort
        public string Glyph { get; set; }

        // The look this item is drawn with. The window sets it for rows that are always plain (options, "(Empty)").
        internal Look Appearance { get; set; } = FolderSettings.Current;

        private bool Right => Appearance.ShowLabels && Appearance.LabelPosition == LabelPos.Right;

        // Sizes
        public double FontSize => Appearance.LabelSize;
        public double IconSize => Appearance.IconSize;
        public double GlyphSize => Math.Max(8, Appearance.IconSize * 0.6);
        public double ChevronSize => Math.Max(8, Appearance.LabelSize - 3);

        // Template layout: the icon and the label share a grid of 2 rows x 3 columns.
        // Right labels: icon | label | chevron on one row. Bottom labels: icon on top, label below, both centered.
        public int IconColSpan => Right ? 1 : 3;
        public int LabelRow => Right ? 0 : 1;
        public int LabelCol => Right ? 1 : 0;
        public int LabelColSpan => Right ? 1 : 3;
        public HorizontalAlignment IconHAlign => Right ? HorizontalAlignment.Left : HorizontalAlignment.Center;
        public Thickness IconMargin => Right ? new Thickness(0, 0, 8, 0) : new Thickness(0);
        public Thickness LabelMargin => Right ? new Thickness(8, 0, 0, 2) : new Thickness(0, 4, 0, 0);
        public Thickness ContentPadding => !Appearance.ShowLabels ? new Thickness(0)
                                         : Right ? new Thickness(10, 0, 8, 0)
                                         : new Thickness(4, 6, 4, 6);
        public TextAlignment LabelAlign => Right ? TextAlignment.Left : TextAlignment.Center;
        public TextWrapping LabelWrap => Right ? TextWrapping.NoWrap : TextWrapping.Wrap;
        public int LabelMaxLines => Right ? 1 : 2;

        public Visibility LabelVisibility => Appearance.ShowLabels ? Visibility.Visible : Visibility.Collapsed;
        // The chevron only fits the Right-label layout; elsewhere a folder is recognized by its icon.
        public Visibility ChevronVisibility => IsFolder && Right ? Visibility.Visible : Visibility.Collapsed;
        // Without labels the name is only available as a tooltip
        public object ToolTipText => Appearance.ShowLabels || !Appearance.ShowTooltips ? null : Name;

        private BitmapImage _icon;
        public BitmapImage Icon
        {
            get => _icon;
            set
            {
                _icon = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Icon)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IconVisibility)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(GlyphVisibility)));
            }
        }

        // True while this folder's subpopup is open
        private bool _subOpen;
        public bool SubOpen
        {
            get => _subOpen;
            set
            {
                if (_subOpen == value) return;
                _subOpen = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SubOpen)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IndicatorVisibility)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HotVisibility)));   // the highlight follows the subpopup
            }
        }

        // Blue bar: setting on AND the subpopup is showing
        public Visibility IndicatorVisibility =>
            _subOpen && FolderSettings.ShowIndicator ? Visibility.Visible : Visibility.Collapsed;

        // Hovered, or its subpopup is open (the window mirrors the grid's selection into this).
        // The highlight also stays while the subpopup is open (SubOpen), even if the pointer is on another item or in the subpopup.
        private bool _hot;
        public bool Hot
        {
            get => _hot;
            set
            {
                if (_hot == value) return;
                _hot = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HotVisibility)));
            }
        }
        public Visibility HotVisibility => _hot || _subOpen ? Visibility.Visible : Visibility.Collapsed;

        public Visibility IconVisibility => _icon != null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility GlyphVisibility => Visibility.Collapsed;
        public event PropertyChangedEventHandler PropertyChanged;
    }
}