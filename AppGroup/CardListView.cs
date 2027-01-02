using Microsoft.UI.Xaml.Controls;
using System;
using Windows.Foundation;

namespace AppGroup {
    // Sizes the card columns during layout. Doing it from SizeChanged is one pass late: the old
    // ItemWidth no longer fits the new width, and the cards drop to a single column.
    public class CardListView : ListView {
        private const double MinCardWidth = 287;   // list-sized group icon + 7 small icons

        protected override Size MeasureOverride(Size availableSize) {
            double width = availableSize.Width - Padding.Left - Padding.Right;
            if (ItemsPanelRoot is ItemsWrapGrid grid && width > 0 && !double.IsInfinity(width)) {
                int columns = width >= 2 * MinCardWidth ? 2 : 1;
                grid.ItemWidth = Math.Floor((width - 1) / columns);   // 1px spare, so rounding cannot wrap a column
            }
            return base.MeasureOverride(availableSize);
        }
    }
}
