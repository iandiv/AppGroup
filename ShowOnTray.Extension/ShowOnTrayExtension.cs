#nullable enable
using AppGroup.Extensibility;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Diagnostics;
using Microsoft.UI.Xaml;
namespace ShowOnTray;

// Background extension: it handles no item kinds ("handles": []), so the host never calls ShowAsync.
// It is loaded at startup ("activation": "startup") and told about the groups through IGroupAware.
// Its "Show on Tray" toggle is a XAML element the host places in the editor (manifest "elements"); IElementAware wires it.
public sealed class ShowOnTrayExtension : IAppGroupExtension, IGroupAware, IElementAware
{
    private TrayManager? _tray;

    public event Action<string, string, string>? ActionRequested;

    public void Configure(HostSettings settings) => (_tray ??= CreateTray()).ShowLaunchAll = settings.LaunchAll;
    public Task ShowAsync(ShowRequest request) => Task.CompletedTask;

    // Background extension: the host calls this on disable / uninstall / exit, not when popups close.
    public void CloseAll() => _tray?.RemoveAll();

    public bool ContainsWindow(IntPtr hwnd) => false;
    public bool IsFlyoutOpen => false;

    public void GroupsChanged(IReadOnlyList<GroupInfo> groups) => (_tray ??= CreateTray()).Apply(groups);

    // The tray's context menu asks the host to edit a group or launch all of it ("edit", "launchall").
    private TrayManager CreateTray()
    {
        var t = new TrayManager();
        t.ActionRequested += (a, b, c) => ActionRequested?.Invoke(a, b, c);
        return t;
    }

    public void ElementCreated(string key, ElementContext ctx)
    {
        if (key != "showOnTrayToggle" || ctx.Root.FindName("Toggle") is not ToggleSwitch toggle) return;
        toggle.IsOn = ctx.GetValue("showOnTray") is true;                     // set before subscribing, so it does not write back
        toggle.Toggled += (_, _) => ctx.SetValue("showOnTray", toggle.IsOn);  // kept until the group is saved
    }
}