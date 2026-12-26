using IWshRuntimeLibrary;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using File = System.IO.File;

namespace AppGroup {
    // Arguments such as "--export-backup". They all start with "--": a bare first argument is a group name.
    // Run them through appgroup-cli.cmd: a shell does not wait for a windowed exe, a batch file does.
    internal static class CommandLine {
        [DllImport("kernel32.dll")] private static extern bool AttachConsole(int processId);

        private const string Help = @"appgroup-cli [argument]
  --create-group <name> <path> [path...]
                           create a group from files and folders
  --export-backup [path]   save a backup (default: Documents)
  --import-backup          choose a backup to import
  --clear-cache            clear the icon cache
  --rebuild-jumplists      rebuild the taskbar right-click menus
  --help                   show this list";

        // False: not one of these commands, so the normal launch continues.
        public static bool TryRun(string[] args) {
            if (args.Length < 2) return false;
            string command = args[1].ToLowerInvariant();
            if (command is not ("--create-group" or "--export-backup" or "--import-backup"
                    or "--clear-cache" or "--rebuild-jumplists" or "--help"))
                return false;

            AttachConsole(-1);   // AppGroup is a windowed exe: borrow the caller's console, if any, for messages
            try {
                switch (command) {
                    case "--create-group":
                        if (args.Length < 4) throw new ArgumentException("Usage: --create-group <name> <path> [path...]");
                        WinRT.ComWrappersSupport.InitializeComWrappers();
                        // Task.Run: blocking on the STA main thread must not capture it
                        Console.WriteLine(Task.Run(() => CreateGroupAsync(args[2].Trim(), args.Skip(3))).GetAwaiter().GetResult());
                        break;
                    case "--import-backup":
                        SendToApp("__IMPORT_BACKUP__");
                        Console.WriteLine("Choose the backup file in App Group.");
                        break;
                    case "--export-backup":
                        string path = Path.GetFullPath(args.Length > 2 ? args[2] : Path.Combine(
                            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                            $"AppGroup_Backup_{DateTime.Now:yyyyMMdd_HHmmss}.agz"));
                        BackupHelper.WriteBackup(path);
                        Console.WriteLine($"Backup saved: {path}");
                        break;
                    case "--clear-cache":
                        // A running app holds the cache in memory and would save it again, so it has to clear it.
                        if (FindApp() != IntPtr.Zero) SendToApp("__CLEAR_CACHE__");
                        else IconCache.Clear();
                        Console.WriteLine("Icon cache cleared.");
                        break;
                    case "--rebuild-jumplists":
                        Program.RebuildJumpLists();
                        Console.WriteLine("Jump lists are being rebuilt.");
                        break;
                    default:
                        Console.WriteLine(Help);
                        break;
                }
            }
            catch (Exception ex) {
                Console.Error.WriteLine(ex.Message);
                Environment.ExitCode = 1;
            }
            return true;
        }

        // Same files and defaults as saving a new group in the editor.
        private static async Task<string> CreateGroupAsync(string name, IEnumerable<string> arguments) {
            if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException($"Invalid group name: {name}");

            string configPath = JsonConfigHelper.GetDefaultConfigPath();
            var config = System.Text.Json.Nodes.JsonNode.Parse(File.Exists(configPath) ? File.ReadAllText(configPath) : "{}");
            if (config.AsObject().Any(g => string.Equals(g.Value?["groupName"]?.GetValue<string>(), name, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException($"A group named \"{name}\" already exists.");

            var paths = arguments.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var missing = paths.Where(p => !File.Exists(p) && !Directory.Exists(p)).ToList();
            if (missing.Count > 0) throw new FileNotFoundException("Not found: " + string.Join(", ", missing));

            var items = new List<ExeFileModel>();
            foreach (string path in paths) {
                string icon = Directory.Exists(path) ? await IconCache.GetFolderIconPathAsync(path)
                    : Path.GetExtension(path).Equals(".url", StringComparison.OrdinalIgnoreCase) ? await IconHelper.GetUrlFileIconAsync(path)
                    : await IconCache.GetIconPathAsync(path);
                items.Add(new ExeFileModel {
                    FileName = Path.GetFileName(path), FilePath = path, Icon = icon, IconPath = icon, Tooltip = "", Args = ""
                });
            }

            bool single = items.Count == 1;
            string image = single ? items[0].IconPath
                : await new IconHelper().CreateGridIconAsync(items, 2, null, null);
            if (string.IsNullOrEmpty(image)) throw new InvalidOperationException("Could not create the group icon.");

            string groupFolder = Path.Combine(AppPaths.BaseDataPath, "Groups", name);
            string iconFolder = Path.Combine(groupFolder, name);
            Directory.CreateDirectory(iconFolder);
            File.SetAttributes(iconFolder, File.GetAttributes(iconFolder) | FileAttributes.Hidden);

            string iconBase = Path.Combine(iconFolder, $"{name}_{(single ? "item" : "grid")}");
            File.Copy(image, iconBase + ".png", true);
            if (!await IconHelper.ConvertToIco(iconBase + ".png", iconBase + ".ico"))
                throw new InvalidOperationException("Could not create the group icon.");

            string shortcutPath = Path.Combine(groupFolder, name + ".lnk");
            var shortcut = (IWshShortcut)new WshShell().CreateShortcut(shortcutPath);
            shortcut.TargetPath = Environment.ProcessPath;
            shortcut.Arguments = $"\"{name}\"";
            shortcut.Description = $"{name} - AppGroup Shortcut";
            shortcut.IconLocation = iconBase + ".ico";
            shortcut.WorkingDirectory = Path.GetDirectoryName(Environment.ProcessPath);
            shortcut.Save();

            int columns = single && Directory.Exists(paths[0]) ? 1 : Math.Min(items.Count, 3);
            JsonConfigHelper.AddGroupToJson(configPath, JsonConfigHelper.GetNextGroupId(), name,
                groupHeader: false, iconBase + ".ico", columns, showLabels: false, labelSize: 12, labelPosition: "Bottom",
                headerPosition: "Top", layout: "Default", showOnTray: false, sortMode: "Manual",
                items.ToDictionary(i => i.FilePath, i => (i.Tooltip, i.Args, i.IconPath)));
            if (!JsonConfigHelper.GroupExistsInJson(name)) throw new IOException("Could not save the group.");

            IconCache.SaveIconCacheNow();   // the process exits before the delayed save would run
            Program.SyncGroupJumpLists();
            return $"Group \"{name}\" created with {items.Count} item(s).{Environment.NewLine}Shortcut: {shortcutPath}";
        }

        private static IntPtr FindApp() => NativeMethods.FindAppGroupWindow("App Group", excludeCurrentProcess: true);

        // Sends to the running app, starting it first if needed.
        private static void SendToApp(string message) {
            IntPtr window = FindApp();
            if (window == IntPtr.Zero) {
                // ShellExecute: the app must not inherit the console's output, or the caller would wait for it to exit
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath) { UseShellExecute = true });
                for (int i = 0; i < 100 && (window = FindApp()) == IntPtr.Zero; i++) Thread.Sleep(100);
                if (window == IntPtr.Zero) throw new TimeoutException("App Group did not start.");
                Thread.Sleep(1500);   // let the normal startup finish first
            }
            NativeMethods.GetWindowThreadProcessId(window, out uint pid);
            NativeMethods.AllowSetForegroundWindow(pid);
            NativeMethods.SendString(window, message);
        }
    }
}
