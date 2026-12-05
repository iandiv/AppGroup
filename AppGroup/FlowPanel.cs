using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using Windows.Foundation;

namespace AppGroup;

/// <summary>
/// A horizontal panel that continues on the next line when its children do not fit the width
/// (a StackPanel would clip them). Used for the status badges next to an extension's name.
/// </summary>
public sealed class FlowPanel : Panel {
    public double HorizontalSpacing { get; set; }
    public double VerticalSpacing { get; set; }

    protected override Size MeasureOverride(Size available) {
        double x = 0, y = 0, lineH = 0, maxW = 0;
        bool any = false;
        foreach (var c in Children) {
            if (c.Visibility == Visibility.Collapsed) continue;
            c.Measure(new Size(available.Width, double.PositiveInfinity));
            var s = c.DesiredSize;
            if (x > 0 && x + s.Width > available.Width) {
                maxW = Math.Max(maxW, x - HorizontalSpacing);
                y += lineH + VerticalSpacing;
                x = 0; lineH = 0;
            }
            x += s.Width + HorizontalSpacing;
            lineH = Math.Max(lineH, s.Height);
            any = true;
        }
        if (!any) return new Size(0, 0);
        maxW = Math.Max(maxW, x - HorizontalSpacing);
        return new Size(maxW, y + lineH);
    }

    protected override Size ArrangeOverride(Size finalSize) {
        // First pass finds each line's height, second pass places the children (so Bottom/Center alignment works per line).
        double x = 0, y = 0, lineH = 0;
        int lineStart = 0;
        var items = new System.Collections.Generic.List<UIElement>();
        foreach (var c in Children) if (c.Visibility != Visibility.Collapsed) items.Add(c);

        void Place(int from, int to, double top, double height) {
            double px = 0;
            for (int i = from; i < to; i++) {
                var s = items[i].DesiredSize;
                items[i].Arrange(new Rect(px, top, s.Width, height));
                px += s.Width + HorizontalSpacing;
            }
        }

        for (int i = 0; i < items.Count; i++) {
            var s = items[i].DesiredSize;
            if (x > 0 && x + s.Width > finalSize.Width) {
                Place(lineStart, i, y, lineH);
                y += lineH + VerticalSpacing;
                x = 0; lineH = 0; lineStart = i;
            }
            x += s.Width + HorizontalSpacing;
            lineH = Math.Max(lineH, s.Height);
        }
        Place(lineStart, items.Count, y, lineH);
        foreach (var c in Children) if (c.Visibility == Visibility.Collapsed) c.Arrange(new Rect(0, 0, 0, 0));
        return finalSize;
    }
}