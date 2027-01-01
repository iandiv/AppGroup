using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Windows.Graphics;

namespace FolderPopup
{

    // Host API used by AppGroup (through FolderPopupExtension.cs).
    // Same class as FolderPopupWindow.xaml.cs, split into its own file.
    public sealed partial class FolderPopupWindow
    {

        private static ElementTheme _hostTheme = ElementTheme.Default;

        public static bool IsFlyoutOpen => _flyoutOpen;

        public bool HostManaged { get; set; }

        // Click position given by AppGroup. GetContentHeight() uses it to keep the window above the cursor.
        private NativeMethods.POINT? _hostCursor;

        // Completes when the running direct-mode slide-down has finished (set in CloseAllAnimated).
        private TaskCompletionSource<bool>? _slideDownTcs;

        // A new show must not change the items or the size of a window that is still sliding out.
        private async Task WaitForSlideDownAsync()
        {
            var t = _slideDownTcs?.Task;
            if (t != null && !t.IsCompleted) await Task.WhenAny(t, Task.Delay(500));
        }

        public event Action? CloseRequested;
        public event Action<string>? EditRequested;

        public bool ContainsWindow(IntPtr h) => IsAnywhereInChain(h);

        public void ApplyTheme(ElementTheme t)
        {
            _hostTheme = t;
            if (Content is FrameworkElement fe) fe.RequestedTheme = t;
        }

        // Called by AppGroup's 50 ms timer on the UI thread.
        // Sub-popups no longer close just because the cursor is outside the windows;
        // they close only when another item is hovered (see ItemGrid_PointerEntered).
        public void Tick() { }

        // Placed like AppGroup's sub-popup (PositionSubPopupNearParent): next to the click position,
        // on the side away from the taskbar. The height is forced to fit the space between the click
        // and the screen edge, so a long list never covers the cursor or the taskbar.
        // 'anchor' is kept so the call signature does not change; it is not used.
        public async Task ShowBesideAsync(string folderPath, RectInt32 anchor, PointInt32 cursor)
        {
            // Same guard as ShowDirectAsync: CloseAllAnimated bumps _showSeq, so a close (or a newer show)
            // that arrives while the folder is loading makes this call stop instead of showing a window nobody wants.
            int seq = ++_showSeq;
            await WaitForSlideDownAsync();
            if (seq != _showSeq) return;   // a newer show or a close came in while waiting
            _isClosing = false;
            _hostCursor = new NativeMethods.POINT { X = cursor.X, Y = cursor.Y };   // set before LoadFolder
            CloseChildRecursive();
            NativeMethods.PositionWindowOffScreen(_hwnd);

            await LoadFolder(folderPath);
            if (seq != _showSeq) return;   // closed or replaced while loading: stay hidden

            // land the hidden window on the click's monitor, then size it at that monitor's DPI
            NativeMethods.SetWindowPos(_hwnd, IntPtr.Zero, cursor.X, cursor.Y, 0, 0,
                NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
            ResizeToFit();

            NativeMethods.GetWindowRect(_hwnd, out NativeMethods.RECT wr);
            int w = wr.right - wr.left;
            int h = wr.bottom - wr.top;

            // Opened from an icon of the host popup: stay clear of the icon's edge facing the popup, not the cursor
            // (same as NestedGroups' PositionNearClick). Without an anchor, fall back to the cursor.
            bool hasAnchor = anchor.Width > 0 && anchor.Height > 0;
            var c = hasAnchor
                ? new NativeMethods.POINT { X = anchor.X + anchor.Width / 2, Y = anchor.Y + anchor.Height / 2 }
                : new NativeMethods.POINT { X = cursor.X, Y = cursor.Y };

            IntPtr monitor = NativeMethods.MonitorFromPoint(c, NativeMethods.MONITOR_DEFAULTTONEAREST);
            var mi = new NativeMethods.MONITORINFO { cbSize = (uint)Marshal.SizeOf<NativeMethods.MONITORINFO>() };
            NativeMethods.GetMonitorInfo(monitor, ref mi);

            bool workEqualsMonitor =
                mi.rcWork.top == mi.rcMonitor.top && mi.rcWork.bottom == mi.rcMonitor.bottom &&
                mi.rcWork.left == mi.rcMonitor.left && mi.rcWork.right == mi.rcMonitor.right;

            bool taskbarOnTop = !workEqualsMonitor && mi.rcWork.top > mi.rcMonitor.top;
            bool taskbarOnLeft = !workEqualsMonitor && mi.rcWork.left > mi.rcMonitor.left;
            bool taskbarOnRight = !workEqualsMonitor && mi.rcWork.right < mi.rcMonitor.right;

            if (hasAnchor)
            {
                int cx = anchor.X + anchor.Width / 2, cy = anchor.Y + anchor.Height / 2;
                int right = anchor.X + anchor.Width, bottom = anchor.Y + anchor.Height;
                c = taskbarOnLeft ? new NativeMethods.POINT { X = right, Y = cy }
                  : taskbarOnRight ? new NativeMethods.POINT { X = anchor.X, Y = cy }
                  : taskbarOnTop ? new NativeMethods.POINT { X = cx, Y = bottom }
                  : new NativeMethods.POINT { X = cx, Y = anchor.Y };
            }

            // Largest outer height that fits on the side the window opens to
            int availOuter;
            if (taskbarOnLeft || taskbarOnRight)
                availOuter = (mi.rcWork.bottom - mi.rcWork.top) - 30;
            else if (taskbarOnTop)
                availOuter = mi.rcWork.bottom - (c.Y + 10);
            else
                availOuter = (c.Y - 10) - mi.rcWork.top;
            availOuter = Math.Max(availOuter, 120);

            if (h > availOuter)
            {
                NativeMethods.SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, w, availOuter,
                    NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
                h = availOuter;
            }

            int x, y;
            if (taskbarOnLeft)
            {
                x = c.X + 10;
                if (x + w > mi.rcWork.right) x = c.X - w - 10;
                y = c.Y - h / 2;
            }
            else if (taskbarOnRight)
            {
                x = c.X - w - 10;
                if (x < mi.rcWork.left) x = c.X + 10;
                y = c.Y - h / 2;
            }
            else if (taskbarOnTop)
            {
                x = c.X - w / 2;
                y = c.Y + 10;
                if (y + h > mi.rcWork.bottom) y = mi.rcWork.bottom - h;
            }
            else
            {
                x = c.X - w / 2;
                y = c.Y - h - 10;
                if (y < mi.rcWork.top) y = mi.rcWork.top;
            }

            x = Math.Max(mi.rcWork.left, Math.Min(x, mi.rcWork.right - w));
            y = Math.Max(mi.rcWork.top, Math.Min(y, mi.rcWork.bottom - h));

            NativeMethods.SetWindowPos(_hwnd, IntPtr.Zero, x, y, 0, 0,
                NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
            // Same as NestedGroups: no DWM show fade, and show the window cloaked until the acrylic backdrop
            // and content have rendered one frame. This hides the window open animation of the first show.
            int disableTransitions = 1;
            NativeMethods.DwmSetWindowAttribute(_hwnd, NativeMethods.DWMWA_TRANSITIONS_FORCEDISABLED, ref disableTransitions, sizeof(int));
            bool wasShownBefore = _hasBeenShown;
            int cloak = 1;
            NativeMethods.DwmSetWindowAttribute(_hwnd, 13 /* DWMWA_CLOAK */, ref cloak, sizeof(int));
            NativeMethods.SetWindowPos(_hwnd, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
            NativeMethods.ShowWindow(_hwnd, NativeMethods.SW_SHOWNOACTIVATE);
            MainGrid.Opacity = 0;
            MainGrid.UpdateLayout();
            try
            {
                var compositor = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(MainGrid).Compositor;
                await compositor.RequestCommitAsync();
                if (!wasShownBefore) await Task.Delay(50);
            }
            catch { }

            if (seq != _showSeq || !NativeMethods.IsWindowVisible(_hwnd)) return;   // closed or replaced meanwhile: leave it hidden
            DwmAcrylic.Refresh(_hwnd);
            cloak = 0;
            NativeMethods.DwmSetWindowAttribute(_hwnd, 13, ref cloak, sizeof(int));
            _hasBeenShown = true;
            TriggerContentAnimation();

            // Same as AppGroup's sub-popup (subPopup.Activate()): take focus, so that clicking the
            // main popup later raises its Activated event and closes this window with the others.
            // AppGroup's focus timer is already running at this point (see OpenFolderPopup).
            Activate();
            PopupSearch.TakeFocus(this, MainGrid);
        }

        public void CloseAll()
        {
            _isClosing = false;
            _hostCursor = null;
            _hoverTimer?.Stop(); _hoverTimer = null; _pendingHoverEntry = null;
            CloseChildRecursive();
            _search.Reset();
            FolderGridView.SelectedItem = null;
            StopEntranceStoryboard();
            NativeMethods.ShowWindow(_hwnd, NativeMethods.SW_HIDE);
            NativeMethods.PositionWindowOffScreen(_hwnd);
            // Same cleanup ReleaseToPool does for a child window. Without it the closed root window keeps the last folder's
            // items, and RetryMissingIconsAsync keeps polling every 400 ms for icons that never load, until the next LoadFolder.
            try { _iconLoadCts.Cancel(); } catch { }
            _entries.Clear();
            ScrollListToTop();   // the next folder must not open scrolled where this one was
            // A ShowBesideAsync closed mid-show returns while the window is still cloaked. It is hidden now, so
            // uncloaking is invisible, and the next ShowDirectAsync (which never cloaks) does not open an invisible window.
            int uncloak = 0;
            NativeMethods.DwmSetWindowAttribute(_hwnd, 13 /* DWMWA_CLOAK */, ref uncloak, sizeof(int));

            IconCache.SaveIconCache();
            if (_typeIconCache.Count > 300) _typeIconCache.Clear();   // keep the icon cache bounded between opens
        }


        // Used by the guard inside CloseAllWindows() in the main file.
        private void RaiseCloseRequested() => CloseRequested?.Invoke();
        private void RaiseEditRequested(string group) => EditRequested?.Invoke(group);
    }
}