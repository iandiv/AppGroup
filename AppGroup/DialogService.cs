using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace AppGroup {
    // One place that decides which dialog to use.
    //   CustomDialog (ContentDialog): needs a visible window with a XamlRoot, blocks the page behind it.
    //   DialogWindow: its own window, works while the main window is hidden (--silent, tray, popup, background work).
    // Rule of thumb: the user just clicked something in the main window -> CustomDialog (call it directly).
    // The app did something on its own, or it may be hidden -> DialogService.
    internal static class DialogService {
        private static DispatcherQueue _ui;   // set once on the UI thread (App.OnLaunched), lets other threads show a notice
        // DialogWindow is not modal and has no queue of its own: without this, two notices at once would stack.
        private static readonly SemaphoreSlim _windowGate = new(1, 1);
        private static int _urgentPending;      // urgent dialogs that are expected but not finished yet
        private static volatile bool _shuttingDown;

        public static void Initialize() => _ui ??= DispatcherQueue.GetForCurrentThread();

        // True when a ContentDialog can really be seen: the window is shown and has content to attach to.
        public static bool CanUseContentDialog(Window owner) {
            try { return owner != null && owner.AppWindow.IsVisible && owner.Content?.XamlRoot != null; }
            catch { return false; }
        }

        // CustomDialog when the owner window is visible, otherwise a DialogWindow. Returns true only on Confirm.
        // Call on the UI thread. (CustomDialog extras such as progress or consent are not available in the window.)
        public static Task<bool> ShowAsync(Window owner, string title, UIElement body,
                                           string cancelText, string confirmText, bool card = false) =>
            CanUseContentDialog(owner)
                ? CustomDialog.ShowAsync(owner.Content.XamlRoot, title, body, cancelText, confirmText, card)
                : ShowInWindowAsync(title, body, cancelText, confirmText, card);

        // An urgent dialog (crash notice) that is not ready yet, e.g. it waits for the desktop to load, calls this first.
        // Ordinary dialogs then wait for it instead of jumping the queue. Always pair with ReleaseUrgent (try/finally).
        public static void ExpectUrgent() => Interlocked.Increment(ref _urgentPending);
        public static void ReleaseUrgent() => Interlocked.Decrement(ref _urgentPending);

        // Call right before the app restarts or exits: queued dialogs are dropped so none flashes up during shutdown.
        public static void Shutdown() => _shuttingDown = true;

        // Always a DialogWindow, one at a time. Call on the UI thread. Returns false (as if cancelled) during shutdown.
        public static async Task<bool> ShowInWindowAsync(string title, UIElement body,
                                                         string cancelText, string confirmText,
                                                         bool card = false, bool urgent = false) {
            if (!urgent)
                while (Volatile.Read(ref _urgentPending) > 0 && !_shuttingDown) await Task.Delay(100);
            await _windowGate.WaitAsync();
            try {
                if (_shuttingDown) return false;
                return await new DialogWindow(title, body, cancelText, confirmText, card).ShowDialogAsync();
            }
            finally { _windowGate.Release(); }
        }

        // Fire-and-forget notice with an OK button. Safe from any thread (it hops to the UI thread);
        // does nothing before Initialize() has run.
        public static void ShowNotice(string title, string headline, string subtitle = null,
                                      string tone = "caution", string glyph = "\uE7BA") {
            var ui = _ui;
            if (ui == null) return;
            ui.TryEnqueue(async () => {
                try { await ShowInWindowAsync(title, CustomDialog.Hero(glyph, tone, headline, subtitle), null, Loc.T("DialogOK")); }
                catch (Exception ex) { Debug.WriteLine($"Notice failed: {ex.Message}"); }
            });
        }

        // The headline always names the app (this window can open on its own, so it must say who it is from).
        public static void ShowError(string message) =>
            ShowNotice(Loc.T("DialogError"), message.StartsWith("AppGroup") ? message : "AppGroup: " + message, null, "critical", "\uE783");
    }
}