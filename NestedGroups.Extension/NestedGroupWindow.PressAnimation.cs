using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System;
using System.Numerics;

namespace NestedGroups {
    // Taskbar-style click: the icon shrinks while pressed and grows back on release.
    public sealed partial class NestedGroupWindow {
        private void HookPressAnimation(GridView grid) {
            var pressed = new PointerEventHandler((s, e) => {
                if (e.GetCurrentPoint((UIElement)s).Properties.IsLeftButtonPressed) ScaleIcon(s, false);
            });
            var released = new PointerEventHandler((s, _) => ScaleIcon(s, true));

            grid.ContainerContentChanging += (_, e) => {
                var item = e.ItemContainer;
                if (item.Tag is "press") return;   // containers are reused: hook each one once
                item.Tag = "press";
                // handledEventsToo: GridViewItem marks press and release as handled
                item.AddHandler(UIElement.PointerPressedEvent, pressed, true);
                item.AddHandler(UIElement.PointerReleasedEvent, released, true);
                item.AddHandler(UIElement.PointerExitedEvent, released, true);
                item.AddHandler(UIElement.PointerCanceledEvent, released, true);
                item.AddHandler(UIElement.PointerCaptureLostEvent, released, true);
            };
        }

        private static void ScaleIcon(object container, bool release) {
            if (FindIcon((DependencyObject)container) is not { } icon) return;
            var visual = ElementCompositionPreview.GetElementVisual(icon);
            if (release && visual.Comment != "down") return;   // nothing was pressed
            visual.Comment = release ? "" : "down";
            visual.CenterPoint = new Vector3((float)icon.ActualWidth / 2, (float)icon.ActualHeight / 2, 0);

            // Measured from a recording of the Windows 11 taskbar: down to 81%, straight back to 100%, no overshoot.
            var compositor = visual.Compositor;
            var easing = release
                ? compositor.CreateCubicBezierEasingFunction(new Vector2(0.5f, 0f), new Vector2(0.2f, 1f))    // slow start, slow end
                : compositor.CreateCubicBezierEasingFunction(new Vector2(0f, 0f), new Vector2(0f, 1f));      // fast, then settles
            var a = compositor.CreateVector3KeyFrameAnimation();
            a.InsertKeyFrame(1f, release ? Vector3.One : new Vector3(0.81f, 0.81f, 1), easing);
            a.Duration = TimeSpan.FromMilliseconds(167);
            visual.StartAnimation("Scale", a);
        }

        // The grid that holds the icon image (and its subgroup chip), so both scale together.
        private static FrameworkElement FindIcon(DependencyObject node) {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++) {
                var child = VisualTreeHelper.GetChild(node, i);
                if (child is Image image) return VisualTreeHelper.GetParent(image) as FrameworkElement;
                if (FindIcon(child) is { } found) return found;
            }
            return null;
        }
    }
}
