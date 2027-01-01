using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Windows.UI.StartScreen;
namespace AppGroup {
    public class Program {
        private static Mutex _singleInstanceMutex;
        public static NativeMethods.POINT InitialClickPos;

        [STAThread]
        static void Main(string[] args) {
            NativeMethods.GetCursorPos(out InitialClickPos);

            int msgId = NativeMethods.WM_UPDATE_GROUP;
            string[] cmdArgs = Environment.GetCommandLineArgs();
            bool isGroupClick = cmdArgs.Length > 1 && cmdArgs[1] is not ("EditGroupWindow" or "LaunchAll")
                && !cmdArgs.Skip(1).Any(a => a.StartsWith("--", StringComparison.Ordinal));
            if (isGroupClick) {
                IntPtr popup = NativeMethods.FindAppGroupWindow("Popup Window");
                if (popup != IntPtr.Zero) {
                    string command = cmdArgs[1];
                    NativeMethods.SendString(popup, command);   // first, so the popup doesn't wait for the rest
                    Loc.Init(SettingsHelper.ReadSavedLanguage());

                    // build this group's jump list once; the jl_ file records that it's done
                    string safe = string.Concat(command.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
                    bool la = SettingsHelper.LoadSettingsAsync().GetAwaiter().GetResult().EnableLaunchAll;
                    string marker = Path.Combine(AppPaths.BaseDataPath, "jl_" + safe + (la ? "_la1" : "_la0"));
                    if (!File.Exists(marker)) {
                        InitializeJumpListSync();
                        try { File.WriteAllText(marker, ""); } catch { }
                    }
                    return;
                }
            }
            // "Open AppGroup" jump list item: a launch with no arguments shows the main window (or starts the app)
            if (cmdArgs.Length > 1 && cmdArgs[1] == "--open-main") {
                Process.Start(Environment.ProcessPath);
                return;
            }

            // Language for this process (popups and jump-list helpers are separate processes, each picks it at start)
            Loc.Init(SettingsHelper.ReadSavedLanguage());

            // Helper launch (SyncGroupJumpLists), started through a group's .lnk so it gets that group's jump list.
            // cmdArgs[1] is the group name from the shortcut, so the normal rebuild applies. No popup is opened.
            if (cmdArgs.Contains("--sync-jumplist")) {
                InitializeJumpListSync();
                return;
            }

            if (CommandLine.TryRun(cmdArgs)) return;

            bool isSilent = HasSilentFlag(cmdArgs);

            if (cmdArgs.Length <= 1 && !isSilent) {
                IntPtr existingMainHWnd = NativeMethods.FindAppGroupWindow("App Group", excludeCurrentProcess: true);
                if (existingMainHWnd != IntPtr.Zero) {
                    NativeMethods.GetWindowThreadProcessId(existingMainHWnd, out uint pid);
                    NativeMethods.AllowSetForegroundWindow(pid);
                    NativeMethods.SendString(existingMainHWnd, "__SHOW_MAIN__");
                    return;
                }
            }

            if (!isSilent && cmdArgs.Length > 1) {
                IntPtr existingPopupHWnd = NativeMethods.FindAppGroupWindow("Popup Window", excludeCurrentProcess: true);
                IntPtr existingMainHWnd = NativeMethods.FindAppGroupWindow("App Group", excludeCurrentProcess: true);

                string command = cmdArgs[1];

                if (command == "EditGroupWindow") {
                    int groupId = ExtractIdFromCommandLine(cmdArgs);
                    SaveGroupIdToFile(groupId.ToString());

                    if (existingMainHWnd != IntPtr.Zero) {
                        new EditGroupHelper("Edit Group", groupId).Activate();
                        return;
                    }
                    if (existingPopupHWnd != IntPtr.Zero) return;
                }
                if (command == "LaunchAll") {
                    string targetGroupName = ExtractGroupNameFromCommandLine(cmdArgs);
                    Task.Run(async () => {
                        var s = await SettingsHelper.LoadSettingsAsync();
                        if (!s.EnableLaunchAll) return;   // turned off in Settings
                        await JsonConfigHelper.LaunchAll(targetGroupName);
                    }).Wait();
                    return;
                }
            

                try {
                    int groupId = JsonConfigHelper.FindKeyByGroupName(command);
                    SaveGroupIdToFile(groupId.ToString());
                }
                catch (Exception ex) {
                    System.Diagnostics.Debug.WriteLine($"Failed to find group ID for '{command}': {ex.Message}");
                }
            }

            WinRT.ComWrappersSupport.InitializeComWrappers();

            if (cmdArgs.Length <= 1 && !isSilent) {
                IntPtr existingMainHWnd = NativeMethods.FindAppGroupWindow("App Group", excludeCurrentProcess: true);
                if (existingMainHWnd != IntPtr.Zero) {
                    NativeMethods.SetForegroundWindow(existingMainHWnd);
                    NativeMethods.ShowWindow(existingMainHWnd, NativeMethods.SW_RESTORE);
                }
            }

            // Started as the main app (no group or command, only flags like --silent):
            // it must not show a group's jump list.
            bool isMainLaunch = !cmdArgs.Skip(1).Any(a => !a.StartsWith("--", StringComparison.Ordinal));
            if (isMainLaunch) {
                ClearJumpList();
                SyncGroupJumpLists();   // pinned groups get a current list without being clicked first
            }

            Application.Start((p) => {
                var context = new DispatcherQueueSynchronizationContext(
                    DispatcherQueue.GetForCurrentThread());
                SynchronizationContext.SetSynchronizationContext(context);
                _ = new App();
            });
        }
        // Rebuilds every group's jump list by launching its shortcut with --sync-jumplist (see Main).
        // That costs one process per group, so it is skipped while nothing shown in the lists has changed.
        // Delete jumplist.stamp to force a rebuild.
        internal static void SyncGroupJumpLists() {
            try {
                string groups = Path.Combine(AppPaths.BaseDataPath, "Groups");
                if (!Directory.Exists(groups)) return;
                string[] links = Directory.GetFiles(groups, "*.lnk", SearchOption.AllDirectories);

                string stampPath = Path.Combine(AppPaths.BaseDataPath, "jumplist.stamp");   // not jl_*, those get deleted
                string stamp = BuildJumpListStamp(links);
                if (File.Exists(stampPath) && File.ReadAllText(stampPath) == stamp) return;

                File.Delete(stampPath);   // if a launch below fails, the next sync tries again
                foreach (string lnk in links)
                    Process.Start(new ProcessStartInfo(lnk, "--sync-jumplist") { UseShellExecute = true });
                File.WriteAllText(stampPath, stamp);
            }
            catch (Exception ex) {
                Debug.WriteLine($"SyncGroupJumpLists failed: {ex.Message}");
            }
        }
        internal static void RebuildJumpLists() {
            foreach (string f in Directory.EnumerateFiles(AppPaths.BaseDataPath, "jl_*")) File.Delete(f);
            File.Delete(Path.Combine(AppPaths.BaseDataPath, "jumplist.stamp"));   // forces the sync below
            SyncGroupJumpLists();
        }
        // Everything the lists depend on: the build, exe location, language, Launch All, group ids and shortcuts.
        private static string BuildJumpListStamp(string[] links) {
            // Task.Run: this is also called on the UI thread, where blocking on the load directly would deadlock.
            bool launchAll = Task.Run(() => SettingsHelper.LoadSettingsAsync()).GetAwaiter().GetResult().EnableLaunchAll;

            var parts = new System.Collections.Generic.List<string> {
                typeof(Program).Assembly.ManifestModule.ModuleVersionId.ToString(),
                Environment.ProcessPath,
                Loc.CurrentTag,
                launchAll.ToString()
            };
            foreach (string lnk in links.OrderBy(l => l, StringComparer.OrdinalIgnoreCase)) {
                int groupId = -1;
                try { groupId = JsonConfigHelper.FindKeyByGroupName(Path.GetFileNameWithoutExtension(lnk)); }
                catch { }   // shortcut without a matching group
                parts.Add($"{lnk}|{File.GetLastWriteTimeUtc(lnk).Ticks}|{groupId}");
            }
            return string.Join("\n", parts);
        }
        // The jump list is shared by every AppGroup.exe launch (same app identity), so the last group
        // clicked leaves its items on the main app. Clearing it also removes the jl_ markers, so the
        // next click on a group builds that group's list again.
        private static void ClearJumpList() {
            try {
                foreach (string f in Directory.EnumerateFiles(AppPaths.BaseDataPath, "jl_*")) {
                    try { File.Delete(f); } catch { }
                }
            }
            catch { }

            _ = Task.Run(async () => {
                try {
                    JumpList jumpList = await JumpList.LoadCurrentAsync();
                    if (jumpList.Items.Count == 0) return;
                    jumpList.Items.Clear();
                    await jumpList.SaveAsync();
                }
                catch (Exception ex) {
                    System.Diagnostics.Debug.WriteLine($"ClearJumpList failed: {ex.Message}");
                }
            });
        }
        internal static void RecordLastGroup(string groupName) {
            try {
                int groupId = JsonConfigHelper.FindKeyByGroupName(groupName);
                SaveGroupIdToFile(groupId.ToString());
            }
            catch (Exception ex) {
                System.Diagnostics.Debug.WriteLine($"RecordLastGroup '{groupName}': {ex.Message}");
            }
        }

        private static void InitializeJumpListSync() {
            try {
                Task.Run(async () => await InitializeJumpListAsync()).Wait();
            }
            catch (Exception ex) {
                System.Diagnostics.Debug.WriteLine($"Sync jump list initialization failed: {ex.Message}");
            }
        }



        private static async Task InitializeJumpListAsync() {
            try {
                string[] cmdArgs = Environment.GetCommandLineArgs();
                JumpList jumpList = await JumpList.LoadCurrentAsync();
                bool launchAllEnabled = (await SettingsHelper.LoadSettingsAsync()).EnableLaunchAll;
                System.Diagnostics.Debug.WriteLine($"Jump list initialization started with args: {string.Join(", ", cmdArgs)}");

                // Only modify jump list when there ARE arguments
                if (cmdArgs.Length > 1) {
                    string command = cmdArgs[1];

                    System.Diagnostics.Debug.WriteLine($"Processing command: '{command}'");

                    jumpList.Items.Clear();

                    if (command == "EditGroupWindow") {
                        // For EditGroupWindow command
                        System.Diagnostics.Debug.WriteLine("Creating jump list for EditGroupWindow");
                        var jumpListItem = CreateJumpListItemTask();
                        var launchAllItem = CreateLaunchAllJumpListItem();

                        jumpList.Items.Add(jumpListItem);
                        jumpList.Items.Add(JumpListItem.CreateWithArguments("--open-main", Loc.T("JumpOpenAppGroup")));
                        if (launchAllEnabled) jumpList.Items.Add(launchAllItem);
                    }
                    else if (command == "LaunchAll") {
                        // For LaunchAll command
                        System.Diagnostics.Debug.WriteLine("Creating jump list for LaunchAll");

                    }
                    else {
                        // This is a group name like "CH"
                        System.Diagnostics.Debug.WriteLine($"Creating jump list for group name: '{command}'");

                        // Verify the group exists before creating jump list items
                        if (JsonConfigHelper.GroupExistsInJson(command)) {
                            var jumpListItem = CreateJumpListItemTask();
                            var launchAllItem = CreateLaunchAllJumpListItem();

                            jumpList.Items.Add(jumpListItem);
                            jumpList.Items.Add(JumpListItem.CreateWithArguments("--open-main", Loc.T("JumpOpenAppGroup")));
                            if (launchAllEnabled) jumpList.Items.Add(launchAllItem);

                            System.Diagnostics.Debug.WriteLine($"Jump list items created for group '{command}'");
                        }
                        else {
                            System.Diagnostics.Debug.WriteLine($"Group '{command}' does not exist in JSON");
                        }
                    }

                    await jumpList.SaveAsync();
                    System.Diagnostics.Debug.WriteLine("Jump list saved successfully");
                }
                else {
                    System.Diagnostics.Debug.WriteLine("No arguments provided, jump list not modified");
                }
            }
            catch (Exception ex) {
                System.Diagnostics.Debug.WriteLine($"Jump list initialization failed: {ex.Message}");
                System.Diagnostics.Debug.WriteLine($"Stack trace: {ex.StackTrace}");
            }
        }



        private static JumpListItem CreateJumpListItemTask() {
            try {
                string[] cmdArgs = Environment.GetCommandLineArgs();
                System.Diagnostics.Debug.WriteLine($"CreateJumpListItemTask called with args: {string.Join(", ", cmdArgs)}");

                if (cmdArgs.Length > 1) {
                    string command = cmdArgs[1];
                    System.Diagnostics.Debug.WriteLine($"Processing command: '{command}'");

                    if (command == "EditGroupWindow") {
                        int groupId = ExtractIdFromCommandLine(cmdArgs);
                        SaveGroupIdToFile(groupId.ToString());
                        var taskItem = JumpListItem.CreateWithArguments("EditGroupWindow --id=" + groupId, Loc.T("JumpEditGroup"));
                        System.Diagnostics.Debug.WriteLine($"Created EditGroupWindow jump list item with ID: {groupId}");
                        return taskItem;
                    }
                    else if (command != "LaunchAll") {
                        // This is a group name like "CH"
                        try {
                            int groupId = JsonConfigHelper.FindKeyByGroupName(command);
                            SaveGroupIdToFile(groupId.ToString());

                            var taskItem = JumpListItem.CreateWithArguments("EditGroupWindow --id=" + groupId, Loc.T("JumpEditGroup"));
                            System.Diagnostics.Debug.WriteLine($"Created jump list item for group '{command}' with ID: {groupId}");
                            return taskItem;
                        }
                        catch (Exception ex) {
                            System.Diagnostics.Debug.WriteLine($"Failed to find group ID for '{command}': {ex.Message}");
                        }
                    }
                }

                // Fallback
                System.Diagnostics.Debug.WriteLine("Using fallback jump list item");
                return JumpListItem.CreateWithArguments("EditGroupWindow --id=0", Loc.T("JumpEditGroupFallback"));
            }
            catch (Exception ex) {
                System.Diagnostics.Debug.WriteLine($"Failed to create edit jump list item: {ex.Message}");
                return JumpListItem.CreateWithArguments("EditGroupWindow --id=0", Loc.T("JumpEditGroupFallback"));
            }
        }

        private static JumpListItem CreateLaunchAllJumpListItem() {
            try {
                string[] cmdArgs = Environment.GetCommandLineArgs();
                System.Diagnostics.Debug.WriteLine($"CreateLaunchAllJumpListItem called with args: {string.Join(", ", cmdArgs)}");

                if (cmdArgs.Length > 1) {
                    string command = cmdArgs[1];

                    if (command == "EditGroupWindow") {
                        int groupId = ExtractIdFromCommandLine(cmdArgs);
                        var taskItem = JumpListItem.CreateWithArguments($"LaunchAll --groupId={groupId}", Loc.T("JumpLaunchAll"));
                        System.Diagnostics.Debug.WriteLine($"Created LaunchAll item for EditGroupWindow with ID: {groupId}");
                        return taskItem;
                    }
                    else if (command != "LaunchAll") {
                        // This is a group name like "CH"
                        string groupName = command;
                        var taskItem = JumpListItem.CreateWithArguments($"LaunchAll --groupName=\"{groupName}\"", Loc.T("JumpLaunchAll"));
                        System.Diagnostics.Debug.WriteLine($"Created LaunchAll item for group: '{groupName}'");
                        return taskItem;
                    }
                }

                // Fallback
                System.Diagnostics.Debug.WriteLine("Using fallback LaunchAll item");
                return JumpListItem.CreateWithArguments("LaunchAll", Loc.T("JumpLaunchAll"));
            }
            catch (Exception ex) {
                System.Diagnostics.Debug.WriteLine($"Failed to create launch all jump list item: {ex.Message}");
                return JumpListItem.CreateWithArguments("LaunchAll", Loc.T("JumpLaunchAll"));
            }
        }

        private static string ExtractGroupNameFromCommandLine(string[] args) {
            try {
                foreach (string arg in args) {
                    if (arg.StartsWith("--groupName=")) {
                        return arg.Substring(12).Trim('"');
                    }
                    else if (arg.StartsWith("--groupId=")) {
                        if (int.TryParse(arg.Substring(10), out int groupId)) {
                            return JsonConfigHelper.FindGroupNameByKey(groupId);
                        }
                    }
                }
                return string.Empty;
            }
            catch (Exception ex) {
                System.Diagnostics.Debug.WriteLine($"Error extracting group name: {ex.Message}");
                return string.Empty;
            }
        }
        private static void SaveGroupIdToFile(string groupId) {
            try {
                string filePath = Path.Combine(AppPaths.BaseDataPath, "lastEdit");
                Directory.CreateDirectory(Path.GetDirectoryName(filePath) ?? "");
                File.WriteAllText(filePath, groupId);
            }
            catch (Exception ex) {
                System.Diagnostics.Debug.WriteLine($"Failed to save group ID: {ex.Message}");
            }
        }
        private static int ExtractIdFromCommandLine(string[] args) {
            try {
                foreach (string arg in args) {
                    if (arg.StartsWith("--id=")) {
                        if (int.TryParse(arg.Substring(5), out int id)) {
                            return id;
                        }
                    }
                }
                return JsonConfigHelper.GetNextGroupId();
            }
            catch (Exception ex) {
                System.Diagnostics.Debug.WriteLine($"Error extracting ID: {ex.Message}");
                return JsonConfigHelper.GetNextGroupId();
            }
        }
        private static bool HasSilentFlag(string[] args) {
            try {
                foreach (string arg in args) {
                    if (arg.Equals("--silent", StringComparison.OrdinalIgnoreCase)) {
                        return true;
                    }
                }
                return false;
            }
            catch (Exception ex) {
                System.Diagnostics.Debug.WriteLine($"Error checking silent flag: {ex.Message}");
                return false;
            }
        }
    }

}