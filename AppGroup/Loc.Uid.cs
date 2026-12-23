using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace AppGroup {
    // XAML side of Loc, used like x:Uid but it follows language changes:
    //   <TextBlock loc:Loc.Uid="SettingsAppTheme" />   (xmlns:loc="using:AppGroup")
    // Keys are "<Uid>.<Property>" in Languages/*.json, e.g. SettingsAppTheme.Text or ThemeLight.Content.
    // Supported: Text, Content, Header, PlaceholderText, Title, Description, ToolTip and AutomationName.
    public static partial class Loc {
        /// <summary>Layout direction of the current language (from _meta.direction). Set it on a window's root and on each dialog.</summary>
        public static FlowDirection Direction => IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

        /// <summary>Applies the direction now and again after every language change; the handler stops when the element unloads.</summary>
        public static Action FollowDirection(FrameworkElement root) {
            void Apply() => root.FlowDirection = Direction;
            Apply();
            Action handler = () => root.DispatcherQueue?.TryEnqueue(Apply);
            root.Loaded += (_, _) => { Loc.LanguageChanged -= handler; Loc.LanguageChanged += handler; };
            root.Unloaded += (_, _) => Loc.LanguageChanged -= handler;
            return () => Loc.LanguageChanged -= handler;   // for windows that close without raising Unloaded
        }

        public static readonly DependencyProperty UidProperty =
            DependencyProperty.RegisterAttached("Uid", typeof(string), typeof(Loc), new PropertyMetadata(null, OnUidChanged));

        public static string GetUid(DependencyObject d) => (string)d.GetValue(UidProperty);
        public static void SetUid(DependencyObject d, string value) => d.SetValue(UidProperty, value);

        private static readonly string[] TextProperties = { "Text", "Content", "Header", "PlaceholderText", "Title", "Description" };

        // Weak, so a closed page or window is not kept alive just because it once used a Uid.
        private static readonly List<WeakReference<DependencyObject>> _bound = new();
        private static readonly ConditionalWeakTable<DependencyObject, object> _tracked = new();
        private static readonly Dictionary<(Type, string), PropertyInfo?> _properties = new();

        private static void OnUidChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) {
            Apply(d);
            if (!_tracked.TryGetValue(d, out _)) {
                _tracked.Add(d, new object());
                _bound.Add(new WeakReference<DependencyObject>(d));
            }
        }

        // Called by SetLanguage, on the UI thread, before LanguageChanged is raised.
        static partial void ReapplyAll() {
            for (int i = _bound.Count - 1; i >= 0; i--) {
                if (_bound[i].TryGetTarget(out DependencyObject? d)) Apply(d);
                else _bound.RemoveAt(i);
            }
        }

        private static void Apply(DependencyObject d) {
            string? uid = GetUid(d);
            if (string.IsNullOrEmpty(uid)) return;
            try {
                foreach (string property in TextProperties) {
                    if (TryGet(uid + "." + property, out string value)) SetProperty(d, property, value);
                }
                if (TryGet(uid + ".ToolTip", out string tip)) ToolTipService.SetToolTip(d, tip);
                if (TryGet(uid + ".AutomationName", out string name)) AutomationProperties.SetName(d, name);
            }
            catch (Exception ex) {
                // e.g. an element owned by another UI thread: skip it, never break the language switch
                Debug.WriteLine($"Loc.Uid '{uid}' not applied: {ex.Message}");
            }
        }

        private static void SetProperty(DependencyObject d, string name, string value) {
            var key = (d.GetType(), name);
            if (!_properties.TryGetValue(key, out PropertyInfo? info)) {
                info = d.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
                _properties[key] = info;
            }
            // string (TextBlock.Text) or object (Button.Content, ComboBox.Header)
            if (info is { CanWrite: true } && info.PropertyType.IsAssignableFrom(typeof(string))) info.SetValue(d, value);
        }
    }
}
