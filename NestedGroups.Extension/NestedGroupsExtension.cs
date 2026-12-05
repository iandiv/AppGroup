#nullable enable
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Windows.Graphics;
using AppGroup.Extensibility;

namespace NestedGroups;

public sealed class NestedGroupsExtension : IAppGroupExtension, IGroupAware, IElementAware
{
    private NestedGroupWindow? _w;

    public event Action<string, string, string>? ActionRequested;

    private NestedGroupWindow W
    {
        get
        {
            if (_w != null) return _w;
            _w = new NestedGroupWindow();
            _w.ActionRequested += (a, b, c) => ActionRequested?.Invoke(a, b, c);
            return _w;
        }
    }

    // Called by the host before every show, on the UI thread.
    public void Configure(HostSettings s)
    {
        W.ApplyTheme(s.Theme);
        SubGroupStore.Theme = s.Theme;   // the Sub Group tab preview follows it
    }

    // The host pushes every group (with its stored "subLooks" value and item paths) at startup and after each save.
    public void GroupsChanged(IReadOnlyList<GroupInfo> groups) => SubGroupStore.Update(groups);

    // Wires the "Sub groups" card the manifest places in the Customize dialog.
    public void ElementCreated(string key, ElementContext ctx)
    {
        if (key == "subGroups") SubGroupsElement.Wire(ctx);
    }

    public Task ShowAsync(ShowRequest r) => W.ShowAsync(r.Json ?? "", r.Target, r.X, r.Y, r.Anchor);   // Anchor: the host popup's clicked icon (empty from an older host)

    public void CloseAll() => _w?.CloseAll();
    public bool ContainsWindow(IntPtr h) => _w?.ContainsWindow(h) ?? false;
    public bool IsFlyoutOpen => NestedGroupWindow.IsFlyoutOpen;
}