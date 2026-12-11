using System.Diagnostics;
using System.Linq;

namespace AppGroup {
    // XAML elements extensions place on the Home page ("home.header", the button strip next to the group count).
    // There is no group here: ElementContext.GroupId is null and GetValue / SetValue do nothing.
    public sealed partial class HomePage {
        private readonly ElementHost _elementHost = new();
        private bool _elementSlotsRegistered;

        private void BuildExtensionElements() {
            Debug.WriteLine($"[ext] SafeMode={ExtensionManager.SafeMode} " +
    $"menuElements={ExtensionManager.Elements("home.menu").Count} " +
    $"discovered={string.Join(",", ExtensionManager.Discover().Select(x => $"{x.Id}:{x.Enabled}:{x.Elements.Count}"))} " +
    $"userRoot={ExtensionManager.UserRoot}");
            if (!_elementSlotsRegistered) {
                // HomeHeaderHost = right strip (default). HomeHeaderLeftHost = beside the group count ("align": "left").
                _elementHost.Register("home.header", HomeHeaderHost, left: HomeHeaderLeftHost);
                _elementHost.RegisterMenu("home.menu", MoreMenu);   // the 3-dots menu: elements are menu items
                _elementSlotsRegistered = true;
            }
            var built = _elementHost.Build();
            _elementHost.RaiseCreated(built, null,
                (b, key) => null,
                (b, key, value) => Debug.WriteLine($"{b.Ext.Id}: SetValue('{key}') ignored, no group in {b.Slot}"),
            (title, body, showClose, owner) => ElementHost.ShowDialogAsync(this.XamlRoot, title, body, showClose, owner));
        }
    }
}