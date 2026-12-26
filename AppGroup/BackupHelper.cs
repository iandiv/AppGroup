using IWshRuntimeLibrary;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;
using WinUIEx;
using File = System.IO.File;

namespace AppGroup {
    public class BackupHelper {
        private readonly Window _parentWindow;

        public BackupHelper(Window parentWindow) {
            _parentWindow = parentWindow;
        }

        public async Task ExportBackupAsync() {
            var savePicker = new FileSavePicker {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                SuggestedFileName = $"AppGroup_Backup_{DateTime.Now:yyyyMMdd_HHmmss}"
            };
            savePicker.FileTypeChoices.Add(Loc.T("BackupFileType"), new List<string> { ".agz" });

            InitializeWithWindow.Initialize(savePicker, _parentWindow.GetWindowHandle());

            StorageFile backupFile = await savePicker.PickSaveFileAsync();
            if (backupFile == null) return;

            var progress = CustomDialog.ShowProgress(_parentWindow.Content.XamlRoot, Loc.T("BackupExporting"));

            try {
                WriteBackup(backupFile.Path);

                progress.Hide();

                await ShowMessageDialogAsync(Loc.T("BackupSuccessTitle"), Loc.T("BackupSuccessBody"));
            }
            catch (Exception ex) {
                progress.Hide();

                await ShowMessageDialogAsync(Loc.T("BackupExportFailedTitle"), Loc.T("BackupErrorOccurred", ex.Message));
                Debug.WriteLine($"Backup export error: {ex}");
            }
        }

        public static void WriteBackup(string destination) {
            string appDataPath = AppPaths.BaseDataPath;
            string configPath = Path.Combine(appDataPath, "appgroups.json");

            string tempZipPath = Path.Combine(Path.GetTempPath(), $"AppGroup_Backup_{Guid.NewGuid()}.zip");

            using (var archive = ZipFile.Open(tempZipPath, ZipArchiveMode.Create)) {
                if (File.Exists(configPath)) {
                    archive.CreateEntryFromFile(configPath, "appgroups.json");
                }

                // Items in a group can point into any of these, so they all travel with the config.
                foreach (string folder in BackupFolders) {
                    string folderPath = Path.Combine(appDataPath, folder);
                    if (Directory.Exists(folderPath))
                        AddDirectoryToZip(archive, folderPath, folder);
                }

                AddCustomIconsToZip(archive, configPath);
            }

            File.Copy(tempZipPath, destination, true);
            File.Delete(tempZipPath);
        }

        public async Task ImportBackupAsync() {
            var filePicker = new FileOpenPicker {
                ViewMode = PickerViewMode.List,
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary
            };
            filePicker.FileTypeFilter.Add(".agz");

            InitializeWithWindow.Initialize(filePicker, _parentWindow.GetWindowHandle());

            StorageFile backupFile = await filePicker.PickSingleFileAsync();
            if (backupFile == null) return;

            var progress = CustomDialog.ShowProgress(_parentWindow.Content.XamlRoot, Loc.T("BackupImporting"));

            bool backgroundProcessStopped = false;

            try {
                string appGroupLocalPath = AppPaths.BaseDataPath;
                string configPath = Path.Combine(appGroupLocalPath, "appgroups.json");
                string appDataPath = appGroupLocalPath;
                string groupsPath = Path.Combine(appDataPath, "Groups");
                string iconsPath = Path.Combine(appGroupLocalPath, "Icons");

                Dictionary<string, GroupConfig> config = null;
                var groupsWithInvalidPaths = new Dictionary<string, List<string>>();
                HashSet<string> selectedNames = null;
                using (var archive = ZipFile.OpenRead(backupFile.Path)) {
                    var configEntry = archive.Entries.FirstOrDefault(e => e.FullName == "appgroups.json");

                    if (configEntry != null) {
                        using (var stream = configEntry.Open())
                        using (var reader = new StreamReader(stream)) {
                            string configContent = await reader.ReadToEndAsync();

                            var serializerOptions = new System.Text.Json.JsonSerializerOptions {
                                PropertyNameCaseInsensitive = true
                            };
                            var importedConfig = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, BackupHelper.GroupConfig>>(
    configContent,
    new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true }
) ?? new Dictionary<string, BackupHelper.GroupConfig>();

                            string existingConfigContent = File.Exists(configPath)
                                ? await File.ReadAllTextAsync(configPath)
                                : "{}";

                            var existingConfig = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, BackupHelper.GroupConfig>>(
                                existingConfigContent,
                                new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true }
                            ) ?? new Dictionary<string, BackupHelper.GroupConfig>();


                            // Collect groups that will be overwritten
                            var groupsToOverwrite = importedConfig.Keys
                                .Select(k => importedConfig[k].groupName)
                                .Where(name => existingConfig.Values.Any(g => g.groupName == name))
                                .ToList();

                            if (groupsToOverwrite.Any()) {
                                progress.Hide();

                                var overwriteMessage = Loc.T("BackupOverwriteIntro") + "\n\n";
                                foreach (var name in groupsToOverwrite) {
                                    overwriteMessage += $"- {name}\n";
                                }
                                overwriteMessage += "\n" + Loc.T("BackupContinueQuestion");

                                if (!await CustomDialog.ConfirmAsync(_parentWindow.Content.XamlRoot,
                                        Loc.T("BackupOverwriteTitle"), overwriteMessage, Loc.T("DialogContinue"))) {
                                    Debug.WriteLine("User canceled import due to overwrite warning");
                                    return;
                                }

                                progress = CustomDialog.ShowProgress(_parentWindow.Content.XamlRoot, Loc.T("BackupImporting"));
                            }
                            int nextKey = existingConfig.Keys
                                .Select(k => int.TryParse(k, out int n) ? n : 0)
                                .DefaultIfEmpty(0).Max() + 1;

                            foreach (var entry in importedConfig) {
                                var existingKey = existingConfig
                                    .FirstOrDefault(k => k.Value.groupName == entry.Value.groupName).Key;

                                if (existingKey != null) {
                                    existingConfig[existingKey] = entry.Value; // replace
                                }
                                else {
                                    existingConfig[nextKey.ToString()] = entry.Value; // add new
                                    nextKey++;
                                }
                            }

                            config = existingConfig;


                            var previewItems = await Task.Run(() =>
      importedConfig.Values
      .Where(g => !string.IsNullOrEmpty(g.groupName))
    .Select(g => {
        string iconEntry = archive.Entries
      .FirstOrDefault(e =>
          e.FullName.StartsWith($"Groups/{g.groupName}/{g.groupName}/", StringComparison.OrdinalIgnoreCase)
          && (e.Name.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
           ))
      ?.FullName;

        string tempIconPath = null;
        if (iconEntry != null) {
            try {
                var entry = archive.GetEntry(iconEntry);
                string ext = Path.GetExtension(entry.Name);
                tempIconPath = Path.Combine(Path.GetTempPath(),
                    $"agbk_preview_{g.groupName.GetHashCode():x}{ext}");
                entry.ExtractToFile(tempIconPath, overwrite: true);
            }
            catch { tempIconPath = null; }
        }

        int maxIcons = 7;
        var pathIcons = new List<string>();
        if (g.path != null) {
            foreach (var pathKey in g.path.Keys) {
                string fileName = Path.GetFileName(pathKey);
                var iconZipEntry = archive.Entries.FirstOrDefault(e =>
                    e.FullName.StartsWith($"Groups/{g.groupName}/", StringComparison.OrdinalIgnoreCase)
                    && !e.FullName.StartsWith($"Groups/{g.groupName}/{g.groupName}/", StringComparison.OrdinalIgnoreCase)
                    && (e.Name.Equals(fileName + ".png", StringComparison.OrdinalIgnoreCase)
                     || e.Name.Equals(fileName + ".ico", StringComparison.OrdinalIgnoreCase)));

                if (iconZipEntry != null) {
                    try {
                        string ext = Path.GetExtension(iconZipEntry.Name);
                        string tmp = Path.Combine(Path.GetTempPath(),
                            $"agbk_path_{pathKey.GetHashCode():x}{ext}");
                        iconZipEntry.ExtractToFile(tmp, overwrite: true);
                        pathIcons.Add(tmp);
                    }
                    catch { }
                }
                else {
                    try {
                        string cached = IconCache.GetIconPathAsync(pathKey).GetAwaiter().GetResult();
                        if (!string.IsNullOrEmpty(cached) && File.Exists(cached))
                            pathIcons.Add(cached);
                    }
                    catch { }
                }

                if (pathIcons.Count >= maxIcons) break;
            }
        }

        return new BackupGroupPreviewItem {
            GroupName = g.groupName,
            ShortcutCount = g.path?.Count ?? 0,
            GroupIcon = tempIconPath,
            PathIcons = pathIcons.Take(maxIcons).ToList(),
            AdditionalIconsCount = Math.Max(0, (g.path?.Count ?? 0) - maxIcons)
        };
    })
    .ToList());

                            // Hide progress while showing the preview dialog
                            progress.Hide();

                            var previewDialog = new BackupImportDialog(previewItems);
                            await previewDialog.ShowAsync(_parentWindow.Content.XamlRoot);

                            foreach (var item in previewItems)
                                if (item.GroupIcon != null && File.Exists(item.GroupIcon))
                                    try { File.Delete(item.GroupIcon); } catch { }

                            if (!previewDialog.ImportConfirmed) {
                                Debug.WriteLine("User cancelled at preview dialog");
                                return;
                            }

                            selectedNames = previewDialog.GetSelectedNames();

                            var importedNames = importedConfig.Values
                                .Select(g => g.groupName)
                                .ToHashSet(StringComparer.OrdinalIgnoreCase);

                            var keysToRemove = config
                                .Where(kv => importedNames.Contains(kv.Value.groupName ?? "")
                                          && !selectedNames.Contains(kv.Value.groupName ?? ""))
                                .Select(kv => kv.Key)
                                .ToList();

                            foreach (var key in keysToRemove)
                                config.Remove(key);

                            progress = CustomDialog.ShowProgress(_parentWindow.Content.XamlRoot, Loc.T("BackupImporting"));


                            if (config == null) {
                                progress.Hide();
                                await ShowMessageDialogAsync(Loc.T("BackupImportErrorTitle"), Loc.T("BackupConfigInvalid"));
                                return;
                            }

                            var archiveEntries = archive.Entries.Select(e => e.FullName)
                                .ToHashSet(StringComparer.OrdinalIgnoreCase);

                            foreach (var groupKey in config.Keys) {
                                var group = config[groupKey];

                                if (group.path == null) {
                                    group.path = new Dictionary<string, PathConfig>();
                                    continue;
                                }

                                // Point paths saved by another install at this one before checking them.
                                RebasePaths(group, archiveEntries, config.Values);

                                var pathsToRemove = group.path
                                    .Where(path => path.Key != null && !IsAvailable(path.Key, archiveEntries, config.Values))
                                    .Select(path => path.Key)
                                    .ToList();

                                foreach (var invalidPath in pathsToRemove) {
                                    if (!groupsWithInvalidPaths.ContainsKey(group.groupName)) {
                                        groupsWithInvalidPaths[group.groupName] = new List<string>();
                                    }
                                    groupsWithInvalidPaths[group.groupName].Add(invalidPath);
                                }
                            }
                        }
                    }
                    else {
                        progress.Hide();
                        await ShowMessageDialogAsync(Loc.T("BackupImportErrorTitle"), Loc.T("BackupConfigMissing"));
                        return;
                    }

                    // Hide progress dialog while showing the invalid paths dialog
                    progress.Hide();

                    // If there are no invalid paths, stop the background process immediately
                    if (!groupsWithInvalidPaths.Any()) {
                        await StopBackgroundProcessesAsync();
                        backgroundProcessStopped = true;
                        Debug.WriteLine("Background processes stopped before import (no invalid paths)");

                        progress = CustomDialog.ShowProgress(_parentWindow.Content.XamlRoot, Loc.T("BackupImporting"));
                    }

                    // If invalid paths exist, ask user how to proceed BEFORE extraction
                    if (groupsWithInvalidPaths.Any()) {
                        var invalidPathsMessage = Loc.T("BackupInvalidPathsIntro") + "\n\n";
                        foreach (var groupEntry in groupsWithInvalidPaths) {
                            invalidPathsMessage += $"{groupEntry.Key}:\n";
                            foreach (var path in groupEntry.Value) {
                                invalidPathsMessage += $"- {path}\n";
                            }
                            invalidPathsMessage += "\n";
                        }
                        invalidPathsMessage += Loc.T("BackupInvalidPathsQuestion");

                        if (!await CustomDialog.ConfirmAsync(_parentWindow.Content.XamlRoot,
                                Loc.T("BackupInvalidPathsTitle"), invalidPathsMessage, Loc.T("DialogContinue"))) {
                            Debug.WriteLine("User canceled import due to invalid paths");
                            return;
                        }
                        else {
                            Debug.WriteLine("User chose to continue import despite invalid paths");

                            await StopBackgroundProcessesAsync();
                            backgroundProcessStopped = true;
                            Debug.WriteLine("Background processes stopped after user confirmed import");

                            foreach (var groupKey in config.Keys) {
                                var group = config[groupKey];
                                if (group.path != null && groupsWithInvalidPaths.ContainsKey(group.groupName)) {
                                    foreach (var invalidPath in groupsWithInvalidPaths[group.groupName]) {
                                        group.path.Remove(invalidPath);
                                    }
                                    int remainingCount = group.path.Count;
                                    if (group.groupCol > remainingCount)
                                        group.groupCol = Math.Max(1, remainingCount);
                                }
                            }
                        }

                        progress = CustomDialog.ShowProgress(_parentWindow.Content.XamlRoot, Loc.T("BackupImporting"));
                    }

                    Directory.CreateDirectory(appGroupLocalPath);

                    Directory.CreateDirectory(groupsPath);

                    string tempIconsPath = Path.Combine(Path.GetTempPath(), $"AppGroup_Icons_{Guid.NewGuid()}");
                    try {
                        if (Directory.Exists(iconsPath)) {
                            Directory.CreateDirectory(tempIconsPath);
                            foreach (string file in Directory.GetFiles(iconsPath)) {
                                string destFile = Path.Combine(tempIconsPath, Path.GetFileName(file));
                                File.Copy(file, destFile, true);
                            }
                        }
                    }
                    catch (Exception ex) {
                        Debug.WriteLine($"Could not backup Icons folder: {ex.Message}");
                    }

                    Directory.CreateDirectory(iconsPath);

                    foreach (var entry in archive.Entries) {
                        try {
                            if (string.IsNullOrEmpty(entry.Name))
                                continue;

                            string destinationPath;
                            if (entry.FullName == "appgroups.json") {
                                destinationPath = configPath;
                            }
                            else if (entry.FullName.StartsWith("Groups/")) {
                                // Group shortcuts are recreated below so they target this install.
                                if (entry.Name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                                    continue;

                                string[] segments = entry.FullName.Split('/');
                                string entryGroupName = segments.Length > 1 ? segments[1] : null;
                                if (selectedNames != null && entryGroupName != null && !selectedNames.Contains(entryGroupName))
                                    continue;

                                destinationPath = Path.Combine(appDataPath, entry.FullName);

                                Directory.CreateDirectory(Path.GetDirectoryName(destinationPath));
                            }
                            else if (entry.FullName.StartsWith("StartAppShortcuts/") || entry.FullName.StartsWith("Places/")
                                     || entry.FullName.StartsWith("CustomIcons/")) {
                                destinationPath = Path.GetFullPath(Path.Combine(appDataPath, entry.FullName));

                                // Never write outside the data folder, or over a file an existing group may use.
                                if (!IsInside(destinationPath, appDataPath) || File.Exists(destinationPath))
                                    continue;
                            }
                            else if (entry.FullName.StartsWith("Icons/")) {
                                destinationPath = Path.Combine(iconsPath, Path.GetFileName(entry.FullName));

                                string tempIconPath = Path.Combine(tempIconsPath, Path.GetFileName(entry.FullName));
                                if (File.Exists(tempIconPath)) {
                                    continue;
                                }
                            }
                            else {
                                continue;
                            }

                            string parentDir = Path.GetDirectoryName(destinationPath);
                            if (!string.IsNullOrEmpty(parentDir)) {
                                Directory.CreateDirectory(parentDir);
                            }

                            entry.ExtractToFile(destinationPath, true);
                        }
                        catch (Exception ex) {
                            Debug.WriteLine($"Error extracting {entry.FullName}: {ex.Message}");
                        }
                    }

                    try {
                        if (Directory.Exists(tempIconsPath)) {
                            foreach (string file in Directory.GetFiles(tempIconsPath)) {
                                string destFile = Path.Combine(iconsPath, Path.GetFileName(file));
                                if (!File.Exists(destFile)) {
                                    File.Copy(file, destFile, true);
                                }
                            }
                            Directory.Delete(tempIconsPath, true);
                        }
                    }
                    catch (Exception ex) {
                        Debug.WriteLine($"Error restoring icons from backup: {ex.Message}");
                    }

                    if (config != null) {
                        try {
                            foreach (var groupKey in config.Keys) {
                                var group = config[groupKey];
                                string groupName = group.groupName;

                                if (string.IsNullOrEmpty(groupName))
                                    continue;

                                string groupDirPath = Path.Combine(groupsPath, groupName);
                                Directory.CreateDirectory(groupDirPath);

                                if (!string.IsNullOrEmpty(group.groupIcon)) {
                                    string iconFileName = Path.GetFileName(group.groupIcon);

                                    string newIconDir = Path.Combine(groupsPath, groupName, groupName);
                                    string newIconPath = Path.Combine(newIconDir, iconFileName);

                                    if (File.Exists(newIconPath)) {
                                        group.groupIcon = newIconPath;

                                        string shortcutPath = Path.Combine(groupDirPath, $"{groupName}.lnk");

                                        try {
                                            SafeCreateShortcut(shortcutPath, groupName, newIconPath);
                                            Debug.WriteLine($"Created shortcut for {groupName} at {shortcutPath}");
                                        }
                                        catch (Exception ex) {
                                            Debug.WriteLine($"Error creating shortcut for {groupName}: {ex.Message}");
                                        }
                                    }
                                    else {
                                        Debug.WriteLine($"Icon file not found: {newIconPath}");
                                    }
                                }
                            }

                            string updatedConfigContent = System.Text.Json.JsonSerializer.Serialize(config,
                                new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
                            await File.WriteAllTextAsync(configPath, updatedConfigContent);
                        }
                        catch (Exception ex) {
                            Debug.WriteLine($"Error processing configuration: {ex.Message}");
                        }
                    }

                    // Close progress dialog
                    progress.Hide();

                    var successBody = new StackPanel { Spacing = 10 };
                    successBody.Children.Add(CustomDialog.Hero("\uE73E", "success", Loc.T("BackupImportedOk")));
                    if (groupsWithInvalidPaths.Any()) {
                        string removed = Loc.T("BackupRemovedPaths", groupsWithInvalidPaths.Sum(g => g.Value.Count));
                        foreach (var groupEntry in groupsWithInvalidPaths) {
                            removed += $"\n\n{groupEntry.Key}";
                            foreach (var path in groupEntry.Value) removed += $"\n- {path}";
                        }
                        successBody.Children.Add(new ScrollViewer {
                            MaxHeight = 200,
                            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                            Content = new TextBlock { Text = removed, TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.8, IsTextSelectionEnabled = true }
                        });
                    }

                    try {
                        if (_parentWindow is MainWindow mainWindow) {
                            await mainWindow.UpdateGroupItemAsync(JsonConfigHelper.GetDefaultConfigPath());
                            await mainWindow.LoadGroupsAsync();
                            Debug.WriteLine("Groups reloaded after import");
                        }
                    }
                    catch (Exception ex) {
                        Debug.WriteLine($"Error reloading groups after import: {ex.Message}");
                    }

                    await StartBackgroundProcessAsync();
                    backgroundProcessStopped = false;
                    Debug.WriteLine("Background process started after import completed");

                    await CustomDialog.ShowAsync(_parentWindow.Content.XamlRoot, Loc.T("BackupImportSuccessTitle"), successBody,
                        null, null, card: false, width: 450);
                }
            }
            catch (Exception ex) {
                progress.Hide();

                await ShowMessageDialogAsync(Loc.T("BackupImportFailedTitle"),
                    Loc.T("BackupImportFailedBody", ex.Message, ex.GetType().Name, ex.StackTrace));
                Debug.WriteLine($"Backup import error: {ex}");
            }
            finally {
                if (backgroundProcessStopped) {
                    await StartBackgroundProcessAsync();
                    Debug.WriteLine("Background process started in finally block");
                }
            }
        }

        private static readonly string[] BackupFolders = { "Groups", "StartAppShortcuts", "Places", "Icons", "CustomIcons" };
        private static readonly string[] IconExtensions = { ".png", ".jpg", ".jpeg", ".ico", ".bmp", ".gif", ".svg", ".webp" };

        // A path inside an AppGroup data folder: "...\config\<folder>\..." (portable) or "...\AppGroup\<folder>\...".
        private static readonly Regex DataPathPattern = new(
            @"\\(?:config|AppGroup)\\((?:Groups|StartAppShortcuts|Places|Icons|CustomIcons)\\.+)$", RegexOptions.IgnoreCase);

        // True when the path exists now, or will exist once the import has finished.
        private static bool IsAvailable(string path, HashSet<string> archiveEntries, IEnumerable<GroupConfig> groups) {
            if (File.Exists(path) || Directory.Exists(path)) return true;

            string root = AppPaths.BaseDataPath + Path.DirectorySeparatorChar;
            if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return false;
            string relative = path.Substring(root.Length).Replace('\\', '/');

            // A group inside a group: its shortcut is recreated after extraction.
            if (relative.StartsWith("Groups/", StringComparison.OrdinalIgnoreCase))
                return groups.Any(g => !string.IsNullOrEmpty(g.groupIcon)
                    && relative.Equals($"Groups/{g.groupName}/{g.groupName}.lnk", StringComparison.OrdinalIgnoreCase));

            return archiveEntries.Contains(relative);
        }

        private static string Rebase(string path, HashSet<string> archiveEntries, IEnumerable<GroupConfig> groups) {
            var match = DataPathPattern.Match(path);
            if (!match.Success) return path;
            string local = Path.Combine(AppPaths.BaseDataPath, match.Groups[1].Value);
            return IsAvailable(local, archiveEntries, groups) ? local : path;
        }

        private static void RebasePaths(GroupConfig group, HashSet<string> archiveEntries, IEnumerable<GroupConfig> groups) {
            var rebased = new Dictionary<string, PathConfig>();
            foreach (var item in group.path) {
                var extra = item.Value?.ExtraFields;
                if (extra != null && extra.TryGetValue("icon", out var icon) && icon.ValueKind == JsonValueKind.String) {
                    string iconPath = icon.GetString();
                    if (!string.IsNullOrEmpty(iconPath)) {
                        string local = Rebase(iconPath, archiveEntries, groups);
                        // An icon picked from elsewhere on the old PC travels as CustomIcons/<hash>.
                        string packed = CustomIconEntry(iconPath);
                        if (!File.Exists(local) && archiveEntries.Contains(packed))
                            local = Path.Combine(AppPaths.BaseDataPath, "CustomIcons", Path.GetFileName(packed));
                        extra["icon"] = System.Text.Json.JsonSerializer.SerializeToElement(local);
                    }
                }
                rebased.TryAdd(Rebase(item.Key, archiveEntries, groups), item.Value);
            }
            group.path = rebased;
        }

        private static bool IsInside(string path, string folder) =>
            path.StartsWith(Path.GetFullPath(folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

        private static string CustomIconEntry(string iconPath) {
            var hash = SHA1.HashData(Encoding.UTF8.GetBytes(iconPath.ToUpperInvariant()));
            return $"CustomIcons/{Convert.ToHexString(hash)}{Path.GetExtension(iconPath).ToLowerInvariant()}";
        }

        // Item icons stored outside the folders above, such as a picture picked from Downloads.
        private static void AddCustomIconsToZip(ZipArchive archive, string configPath) {
            if (!File.Exists(configPath)) return;

            var config = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, GroupConfig>>(
                File.ReadAllText(configPath), new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (config == null) return;

            var added = new HashSet<string>();
            foreach (var item in config.Values.Where(g => g.path != null).SelectMany(g => g.path.Values)) {
                if (item?.ExtraFields == null || !item.ExtraFields.TryGetValue("icon", out var icon)
                    || icon.ValueKind != JsonValueKind.String) continue;

                string iconPath = icon.GetString();
                if (string.IsNullOrEmpty(iconPath) || !File.Exists(iconPath)
                    || !IconExtensions.Contains(Path.GetExtension(iconPath), StringComparer.OrdinalIgnoreCase)
                    || BackupFolders.Any(f => IsInside(Path.GetFullPath(iconPath), Path.Combine(AppPaths.BaseDataPath, f))))
                    continue;

                string name = CustomIconEntry(iconPath);
                if (added.Add(name))
                    archive.CreateEntryFromFile(iconPath, name);
            }
        }

        // ---- everything below is unchanged from your original ----

        private async Task StopBackgroundProcessesAsync() {
            try {
                int currentProcessId = Process.GetCurrentProcess().Id;

                var appGroupProcesses = Process.GetProcessesByName("AppGroup");
                Debug.WriteLine($"Found {appGroupProcesses.Length} AppGroup.exe processes");

                foreach (var process in appGroupProcesses) {
                    if (process.Id == currentProcessId) {
                        Debug.WriteLine($"Skipping current AppGroup.exe process with ID {process.Id}");
                        continue;
                    }

                    process.Kill();
                    Debug.WriteLine($"Stopped AppGroup.exe process with ID {process.Id}");
                }

                var backgroundProcesses = Process.GetProcessesByName("AppGroupBackground");
                Debug.WriteLine($"Found {backgroundProcesses.Length} AppGroupBackground.exe processes");

                foreach (var process in backgroundProcesses) {
                    process.Kill();
                    Debug.WriteLine($"Stopped AppGroupBackground.exe process with ID {process.Id}");
                }

                await Task.Delay(500);
            }
            catch (Exception ex) {
                Debug.WriteLine($"Error stopping processes: {ex.Message}");
            }
        }

        private async Task StartBackgroundProcessAsync() {
            try {
                string backgroundExePath = Path.Combine(AppContext.BaseDirectory, "AppGroupBackground.exe");

                if (File.Exists(backgroundExePath)) {
                    Process.Start(backgroundExePath);
                    Debug.WriteLine("Started AppGroupBackground.exe process");

                    await Task.Delay(500);
                }
                else {
                    Debug.WriteLine("AppGroupBackground.exe not found at: " + backgroundExePath);
                }
            }
            catch (Exception ex) {
                Debug.WriteLine($"Error starting background process: {ex.Message}");
            }
        }

        private void SafeCreateShortcut(string shortcutPath, string groupName, string iconPath) {
            try {
                string baseDir = AppContext.BaseDirectory;

                if (File.Exists(shortcutPath)) {
                    File.Delete(shortcutPath);
                }

                dynamic wshShell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
                dynamic shortcut = wshShell.CreateShortcut(shortcutPath);

                shortcut.TargetPath = Path.Combine(baseDir, "AppGroup.exe");
                shortcut.Arguments = $"\"{groupName}\"";
                shortcut.Description = $"{groupName} - AppGroup Shortcut";
                shortcut.IconLocation = iconPath;

                shortcut.WorkingDirectory = baseDir;

                shortcut.Save();

                Debug.WriteLine($"Shortcut created successfully at {shortcutPath}");
            }
            catch (Exception ex) {
                Debug.WriteLine($"Error creating shortcut: {ex.Message}");
            }
        }

        private static void AddDirectoryToZip(ZipArchive archive, string sourceDirectoryPath, string entryPrefix) {
            string[] files = Directory.GetFiles(sourceDirectoryPath, "*", SearchOption.AllDirectories);

            foreach (string filePath in files) {
                string relativePath = Path.GetRelativePath(sourceDirectoryPath, filePath);
                string zipEntryName = Path.Combine(entryPrefix, relativePath).Replace('\\', '/');

                archive.CreateEntryFromFile(filePath, zipEntryName);
            }
        }

        private Task ShowMessageDialogAsync(string title, string content) =>
      CustomDialog.ShowMessageAsync(_parentWindow.Content.XamlRoot, title, content);

        public class GroupConfig {
            public string groupName { get; set; }
            public bool groupHeader { get; set; }
            public int groupCol { get; set; }
            public string groupIcon { get; set; }
            public Dictionary<string, PathConfig> path { get; set; }

            [JsonExtensionData]
            public Dictionary<string, JsonElement> ExtraFields { get; set; }
        }

        public class PathConfig {
            public string tooltip { get; set; }
            public string args { get; set; }

            [JsonExtensionData]
            public Dictionary<string, JsonElement> ExtraFields { get; set; }
        }
    }
}