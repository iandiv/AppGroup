using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace AppGroup {
    // Right-click menu of an item in the main popup. Replaces CreateItemFlyoutAsync (that method is no longer used).
    // Same items as the NestedGroups extension's menu, so a nested popup and the main popup match.
    public sealed partial class PopupWindow {
        private async Task ShowItemMenuAsync(PopupItem item, RightTappedRoutedEventArgs e) {
            var pos = e.GetPosition(_gridView);                 // read before the await below
            _clickedItem = item;
            var settings = await SettingsHelper.LoadSettingsAsync();

            MenuFlyoutItem Menu(string text, string glyph, Action a) {
                var m = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
                m.Click += (_, _) => { try { a(); } catch (Exception ex) { Debug.WriteLine($"Item menu: {ex.Message}"); } };
                return m;
            }

            string path = item.Path ?? "";
            string args = item.Args ?? "";
            bool isFolder = item.IsFolder;
            bool isGroup = item.IsSubgroup;
            bool isDir = isFolder && Directory.Exists(path);          // a real folder (not a shell place like This PC)
            bool real = File.Exists(path) || Directory.Exists(path);  // something Copy path / Properties can act on

            var flyout = new MenuFlyout();

            // Open
            flyout.Items.Add(Menu(Loc.T(isFolder ? "MenuOpenInFileExplorer" : "MenuOpen"), isFolder ? "\ue838" : "\ue8a7", () => TryLaunchApp(path, args)));
            if (!isFolder && !isGroup)
                flyout.Items.Add(Menu(Loc.T("MenuRunAsAdministrator"), "\uE7EF", () => TryRunAsAdmin(path, args)));
            if (!isFolder)
                flyout.Items.Add(Menu(Loc.T("MenuOpenFileLocation"), "\ued43", () => OpenFileLocation(path)));
            if (isDir)
                flyout.Items.Add(Menu(Loc.T("MenuOpenInTerminal"), "\ue756", () => { MenuOpenTerminal(path); CloseAllPopups(); }));

            // Copy / info
            flyout.Items.Add(new MenuFlyoutSeparator());
            if (real)
                flyout.Items.Add(Menu(Loc.T("MenuCopyAsPath"), "\ue8c8", () => MenuCopyText($"\"{path}\"")));
            flyout.Items.Add(Menu(Loc.T("MenuCopyName"), "\ue8c8", () => MenuCopyText(item.ToolTip ?? "")));
            if (real)
                flyout.Items.Add(Menu(Loc.T("MenuProperties"), "\ue946", () => { MenuShowProperties(path); CloseAllPopups(); }));

            // Group
            flyout.Items.Add(new MenuFlyoutSeparator());
            bool search = false;   // opened once the menu has closed: closing it moves focus, which would hide the box again
            var searchItem = Menu(Loc.T("EditDlgSearch"), "\uE721", () => search = true);
            searchItem.KeyboardAcceleratorTextOverride = "Ctrl+F";
            flyout.Items.Add(searchItem);
            flyout.Items.Add(Menu(Loc.T("MenuEditGroup"), "\ue70f", () => new EditGroupHelper("Edit Group", _groupId).Activate()));
            if (settings.EnableLaunchAll)
                flyout.Items.Add(Menu(Loc.T("MenuLaunchAll"), "\ue8a9", () => {
                    var g = _groups?.Values.FirstOrDefault(x => x.GroupName.Equals(_groupFilter, StringComparison.OrdinalIgnoreCase));
                    if (g != null) _ = JsonConfigHelper.LaunchAll(g.GroupName);
                }));

            // The pointer moves onto the menu, so the item loses its hover state: keep it highlighted until the menu closes.
            item.MenuOpen = true;
            flyout.Closed += (_, _) => {
                item.MenuOpen = false;
                if (search) DispatcherQueue.TryEnqueue(ShowSearch);
            };
            flyout.ShowAt(_gridView, pos);
        }

        private static void MenuCopyText(string text) {
            var dp = new Windows.ApplicationModel.DataTransfer.DataPackage();
            dp.SetText(text);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp);
        }

        private static void MenuOpenTerminal(string path) {
            try { Process.Start(new ProcessStartInfo { FileName = "wt.exe", Arguments = $"-d \"{path}\"", UseShellExecute = true }); }
            catch { Process.Start(new ProcessStartInfo { FileName = "cmd.exe", Arguments = $"/k cd /d \"{path}\"", UseShellExecute = true }); }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct MenuShellExecuteInfo {
            public int cbSize; public uint fMask; public IntPtr hwnd;
            public string lpVerb, lpFile, lpParameters, lpDirectory;
            public int nShow; public IntPtr hInstApp, lpIDList;
            public string lpClass; public IntPtr hkeyClass;
            public uint dwHotKey; public IntPtr hIcon, hProcess;
        }
        [DllImport("shell32.dll", EntryPoint = "ShellExecuteExW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool MenuShellExecuteEx(ref MenuShellExecuteInfo info);

        // The Windows Properties dialog of a file or folder
        private static void MenuShowProperties(string path) {
            var info = new MenuShellExecuteInfo {
                cbSize = Marshal.SizeOf<MenuShellExecuteInfo>(),
                fMask = 0x0000000C,          // SEE_MASK_INVOKEIDLIST
                lpVerb = "properties",
                lpFile = path,
                nShow = 5                    // SW_SHOW
            };
            MenuShellExecuteEx(ref info);
        }
    }
}