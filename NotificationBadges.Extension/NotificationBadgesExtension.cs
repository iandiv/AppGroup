#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using AppGroup.Extensibility;

namespace NotificationBadges;

/// <summary>
/// Background extension (handles: []). The host pushes the group list through <see cref="GroupsChanged"/>;
/// a worker thread (<see cref="BadgeEngine"/>) polls notification signals and keeps two things up to date:
///  - a count badge over each pinned group's taskbar button (drawn by <see cref="TaskbarBadgeOverlay"/>),
///  - a per-item count that <see cref="GetBadges"/> turns into the dot in AppGroup's popup.
/// A left-click on a popup item marks that app's notifications as seen (<see cref="ItemClicked"/>).
/// </summary>
public sealed class NotificationBadgesExtension : IAppGroupExtension, IGroupAware, IItemDecorator, IItemClickObserver
{
    // Same red as the PR's popup dot.
    private static readonly ItemBadge DotBadge = new("#E22334") { Shape = "dot" };   // Shape "dot" puts it on the icon corner; the running indicator bar stays separate

    private readonly object _gate = new();
    private volatile BadgeEngine? _engine;      // written under _gate; read lock-free by GetBadges / ItemClicked
    private volatile bool _taskbarBadges = true;
    private volatile bool _popupDots = true;

    public event Action<string, string, string>? ActionRequested
    {
        add { }
        remove { }
    }

    // ---- IAppGroupExtension: nothing to show, no windows of our own ----

    public Task ShowAsync(ShowRequest request) => Task.CompletedTask;
    public bool ContainsWindow(IntPtr hwnd) => false;
    public bool IsFlyoutOpen => false;

    public void Configure(HostSettings settings)
    {
        try
        {
            bool taskbar = settings.GetBool("taskbarBadges", true);
            bool dots = settings.GetBool("popupDots", true);

            _taskbarBadges = taskbar;
            _popupDots = dots;

            var e = _engine;
            e?.SetOptions(taskbar, dots);
        }
        catch (Exception ex) { BadgeLog.Write("Configure: " + ex.Message); throw; }
    }

    /// <summary>
    /// Also runs on disable, uninstall and app exit, possibly off the UI thread. Removes every overlay window and
    /// forgets the groups, so nothing is recreated while the extension is off.
    /// </summary>
    public void CloseAll()
    {
        BadgeEngine? engine;
        lock (_gate)
        {
            engine = _engine;
            _engine = null;
        }
        engine?.Stop();   // destroys the overlay windows and puts the worker to rest
    }

    // ---- IGroupAware: replaces the PR's own reading of appgroups.json ----

    public void GroupsChanged(IReadOnlyList<GroupInfo> groups)
    {
        var snapshot = groups
            .Select(g => new GroupSnapshot(g.Name, g.Items.ToArray()))
            .ToArray();

        lock (_gate)
        {
            if (_engine == null)
            {
                var e = new BadgeEngine();
                e.SetOptions(_taskbarBadges, _popupDots);
                e.SetGroups(snapshot);
                _engine = e;
                e.Start();
            }
            else
            {
                _engine.SetGroups(snapshot);
            }
        }
    }

    // ---- IItemDecorator: the dot under an item in the popup (polled by the host about every 2 s) ----

    private string _lastBadgeLog = "";

    public ItemBadge?[] GetBadges(IReadOnlyList<ItemInfo> items)
    {
        var result = new ItemBadge?[items.Count];
        var e = _engine;
        if (e == null || !_popupDots)
        {
            LogBadges($"GetBadges: skipped (engine={(e == null ? "null" : "ok")}, popupDots={_popupDots}), items={items.Count}");
            return result;
        }
        int hits = 0;
        for (int i = 0; i < items.Count; i++)
            if (e.GetCountForItem(items[i].Path) > 0) { result[i] = DotBadge; hits++; }
        LogBadges($"GetBadges: items={items.Count}, withNotifications={hits}");
        return result;
    }

    // Logs only when the outcome changes, so badges.log does not fill up (the host polls every 2 s).
    private void LogBadges(string msg)
    {
        if (msg == _lastBadgeLog) return;
        _lastBadgeLog = msg;
        BadgeLog.Write(msg);
    }

    // ---- IItemClickObserver: launching an app from the popup counts as having seen its notifications ----

    public void ItemClicked(ItemInfo item) => _engine?.MarkItemSeen(item.Path);   // observers cannot stop the launch
}