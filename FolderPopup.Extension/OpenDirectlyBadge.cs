#nullable enable
using AppGroup.Extensibility;
using Microsoft.UI.Xaml;

namespace FolderPopup;

// The "opens directly" badge the group editor shows after the name of an item row (slot "editor.item").
// The host builds one copy per row and again whenever the items change, so this reads the state each time and keeps nothing.
// Same rule as FolderGroups.DirectTarget (what the taskbar click does): the group has exactly one item, that item is a folder or a
// shortcut to one, and the group's "openDirectly" field is on (this edit's value if the Folder tab changed it, else the saved one).
internal static class OpenDirectlyBadge
{
    public static void Wire(ElementContext ctx)
    {
        bool show = false;
        if (ctx.Item is { Count: 1, IsFolder: true } item
      && (ctx.GetValue("openDirectly") is bool on ? on : true))
            show = true;

        ctx.Root.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }
}