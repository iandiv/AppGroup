using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace AppGroup {
    public sealed partial class HomePage : Page {
        private MainWindow _owner;
        private bool _initialized;

        private ObservableCollection<GroupItem> GroupItems;
        private FileSystemWatcher _fileWatcher;
        private DispatcherTimer debounceTimer;
        private DispatcherTimer _watcherDebounceTimer;
        private bool _isReordering = false;
        private readonly Dictionary<int, string> _tempDragFiles = new Dictionary<int, string>();
        private bool _isIconDragging = false;

        private readonly SemaphoreSlim _semaphore = new SemaphoreSlim(1, 1);
        private readonly SemaphoreSlim _loadingSemaphore = new SemaphoreSlim(1, 1);

        // Window-close token still lives on the shell.
        private CancellationToken CloseToken => _owner?.CloseToken ?? CancellationToken.None;

        public HomePage() {
            InitializeComponent();
            Loaded += (_, _) => ShowSafeModeDialog();
            GroupItems = new ObservableCollection<GroupItem>();
            GroupListView.ItemsSource = GroupItems;

            debounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            debounceTimer.Tick += FilterGroups;

            _watcherDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _watcherDebounceTimer.Tick += async (s, e) => {
                _watcherDebounceTimer.Stop();
                string jsonFilePath = JsonConfigHelper.GetDefaultConfigPath();
                if (!IsFileInUse(jsonFilePath))
                    await UpdateGroupItemAsync(jsonFilePath);
            };
        }

        private void OnExtFaulted(string id) => DispatcherQueue.TryEnqueue(() => _elementHost.RemoveFor(id));

        private void UpdateEmptyState() {
            bool empty = GroupListView.Items.Count == 0;
            EmptyView.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            GroupsHeader.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        }
        // The page is cached (NavigationCacheMode=Required), so this runs the setup once.
        protected override void OnNavigatedTo(NavigationEventArgs e) {
            base.OnNavigatedTo(e);
            ExtensionManager.Faulted -= OnExtFaulted;
            ExtensionManager.Faulted += OnExtFaulted;
            BuildExtensionElements();
            // every visit: the page is cached, extensions may have changed
            if (_initialized) return;
            _initialized = true;
            _owner = e.Parameter as MainWindow;

            _ = LoadGroupsAsync();
            SetupFileWatcher();
        }
        protected override void OnNavigatedFrom(NavigationEventArgs e) {
            base.OnNavigatedFrom(e);
            ExtensionManager.Faulted -= OnExtFaulted;
        }
        private static bool _safeModeShown;   // once per app run; the page is cached and Loaded fires on every visit

        private async void ShowSafeModeDialog() {
            if (!ExtensionManager.SafeMode || _safeModeShown || XamlRoot == null) return;
            _safeModeShown = true;
            bool restart = await CustomDialog.ShowAsync(XamlRoot, "Extensions are turned off",
                CustomDialog.Hero("\uE7BA", "caution", "AppGroup didn't close properly last time",
                                  "Extensions are disabled for this session. Restart to turn them back on."),
                "Later", "Restart", card: false);
            if (restart) ExtensionsPage.RestartApp();
        }
        private void SearchTextBox_TextChanged(object sender, TextChangedEventArgs e) {
            debounceTimer.Stop();
            debounceTimer.Start();
        }

        private void FilterGroups(object sender, object e) {
            debounceTimer.Stop();
            string searchQuery = SearchTextBox.Text.ToLower();
            var filteredGroups = GroupItems.Where(g => g.GroupName.ToLower().Contains(searchQuery)).ToList();
            GroupListView.ItemsSource = filteredGroups.Count > 0 ? filteredGroups : GroupItems;
            GroupsCount.Text = GroupListView.Items.Count > 1
                ? GroupListView.Items.Count + " Groups"
                : GroupListView.Items.Count == 1 ? "1 Group" : "";
        }

        public async Task UpdateGroupItemAsync(string jsonFilePath) {
            if (!await _semaphore.WaitAsync(TimeSpan.FromSeconds(10))) {
                Debug.WriteLine("UpdateGroupItemAsync: semaphore wait timed out");
                return;
            }
            try {
                string jsonContent = await File.ReadAllTextAsync(jsonFilePath);
                JsonNode jsonObject = JsonNode.Parse(jsonContent ?? "{}") ?? new JsonObject();
                var groupDictionary = jsonObject.AsObject();

                var updates = new List<(int groupId, string newName, string newIcon, List<string> icons, int extra,
                    Dictionary<string, string> tooltips, Dictionary<string, string> args, Dictionary<string, string> customIcons)>();

                foreach (var property in groupDictionary) {
                    if (!int.TryParse(property.Key, out int groupId)) continue;
                    try {
                        string newGroupName = property.Value?["groupName"]?.GetValue<string>();
                        string newGroupIcon = IconHelper.FindOrigIcon(property.Value?["groupIcon"]?.GetValue<string>());
                        var paths = property.Value?["path"]?.AsObject();
                        string sortMode = property.Value?["sortMode"]?.GetValue<string>() ?? "Manual";   // new

                        var tooltips = new Dictionary<string, string>();
                        var args = new Dictionary<string, string>();
                        var customIcons = new Dictionary<string, string>();
                        var iconPaths = new List<string>();

                        if (paths?.Count > 0) {
                            var pathEntries = paths.Where(p => p.Value != null).ToList();
                            if (sortMode == "Alphabetical") {
                                pathEntries = pathEntries
                                    .OrderBy(p => {
                                        string tooltip = p.Value["tooltip"]?.GetValue<string>();
                                        return !string.IsNullOrEmpty(tooltip) ? tooltip : Path.GetFileNameWithoutExtension(p.Key);
                                    }, StringComparer.OrdinalIgnoreCase)
                                    .ToList();
                            }

                            foreach (var path in pathEntries) {
                                //foreach (var path in paths.Where(p => p.Value != null)) {
                                string filePath = path.Key;
                                string tooltip = path.Value["tooltip"]?.GetValue<string>();
                                string argVal = path.Value["args"]?.GetValue<string>();
                                string customIcon = path.Value["icon"]?.GetValue<string>();

                                tooltips[filePath] = tooltip;
                                args[filePath] = argVal;
                                customIcons[filePath] = customIcon;

                                string iconResult;
                                string effectiveCustom = string.IsNullOrWhiteSpace(customIcon) ? null : customIcon;
                                if (effectiveCustom != null && File.Exists(effectiveCustom)) {
                                    iconResult = effectiveCustom;
                                }
                                else {
                                    try {
                                        using var cts = CancellationTokenSource.CreateLinkedTokenSource(CloseToken);
                                        cts.CancelAfter(TimeSpan.FromSeconds(3));
                                        iconResult = await GetItemIconAsync(filePath);
                                    }
                                    catch (OperationCanceledException) {
                                        iconResult = null;
                                    }
                                }
                                if (!string.IsNullOrEmpty(iconResult))
                                    iconPaths.Add(iconResult);
                            }
                        }

                        int maxIcons = 7;
                        updates.Add((groupId, newGroupName, newGroupIcon,
                            iconPaths.Take(maxIcons).ToList(),
                            Math.Max(0, iconPaths.Count - maxIcons),
                            tooltips, args, customIcons));
                    }
                    catch (Exception ex) {
                        Debug.WriteLine($"UpdateGroupItemAsync: error processing group {groupId}: {ex.Message}");
                    }
                }

                DispatcherQueue.TryEnqueue(() => {
                    foreach (var (groupId, newName, newIcon, icons, extra, tooltips, args, customIcons) in updates) {
                        var existingItem = GroupItems.FirstOrDefault(item => item.GroupId == groupId);
                        if (existingItem != null) {
                            existingItem.GroupName = newName;
                            existingItem.GroupIcon = null;
                            existingItem.GroupIcon = newIcon;
                            existingItem.PathIcons = icons;
                            existingItem.AdditionalIconsCount = extra;
                            existingItem.Tooltips = tooltips;
                            existingItem.Args = args;
                            existingItem.CustomIcons = customIcons;
                        }
                        else {
                            GroupItems.Add(new GroupItem {
                                GroupId = groupId,
                                GroupName = newName,
                                GroupIcon = newIcon,
                                PathIcons = icons,
                                AdditionalIconsCount = extra,
                                Tooltips = tooltips,
                                Args = args,
                                CustomIcons = customIcons
                            });
                        }
                    }

                    var activeIds = updates.Select(u => u.groupId).ToHashSet();
                    var toRemove = GroupItems.Where(g => !activeIds.Contains(g.GroupId)).ToList();
                    foreach (var item in toRemove)
                        GroupItems.Remove(item);

                    GroupsCount.Text = GroupListView.Items.Count > 1
                        ? GroupListView.Items.Count + " Groups"
                        : GroupListView.Items.Count == 1 ? "1 Group" : "";
                    UpdateEmptyState();
                });
            }
            finally {
                _semaphore.Release();
            }
        }

        private void GroupListView_DragItemsStarting(object sender, DragItemsStartingEventArgs e) {
            if (_isIconDragging) {
                _isIconDragging = false;
                e.Cancel = true;
                return;
            }

            _isReordering = true;
            if (e.Items.Count > 0 && e.Items[0] is GroupItem draggedItem) {
                if (string.IsNullOrWhiteSpace(draggedItem.GroupName)) return;
                e.Data.Properties.Add("DraggedGroupId", draggedItem.GroupId);
            }
        }

        private async void GroupListView_DragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args) {
            try {
                var itemsToClean = new List<string>();

                foreach (var item in args.Items) {
                    if (item is GroupItem groupItem && _tempDragFiles.TryGetValue(groupItem.GroupId, out var tempFilePath)) {
                        itemsToClean.Add(tempFilePath);
                        _tempDragFiles.Remove(groupItem.GroupId);
                    }
                }

                _isReordering = false;

                if (args.DropResult == DataPackageOperation.Move) {
                    var reorderedItems = GroupListView.Items.OfType<GroupItem>().ToList();
                    await UpdateJsonWithNewOrderAsync(reorderedItems);
                }

                // Fix: always clean up temp files regardless of drop result
                _ = Task.Run(() => {
                    foreach (var tempPath in itemsToClean) {
                        if (string.IsNullOrEmpty(tempPath)) continue;
                        // Give the shell a moment to finish reading the file
                        Task.Delay(2000).Wait();
                        try {
                            if (File.Exists(tempPath))
                                File.Delete(tempPath);
                        }
                        catch (IOException ex) {
                            Debug.WriteLine($"Could not delete temp drag file: {ex.Message}");
                        }
                    }
                });
            }
            catch (Exception ex) {
                Debug.WriteLine($"Error during drag completion: {ex.Message}");
                _ = LoadGroupsAsync();
            }
        }

        private async Task UpdateJsonWithNewOrderAsync(List<GroupItem> reorderedItems) {
            try {
                string jsonFilePath = JsonConfigHelper.GetDefaultConfigPath();
                _fileWatcher.EnableRaisingEvents = false;

                string jsonContent = await File.ReadAllTextAsync(jsonFilePath);
                JsonNode jsonObject = JsonNode.Parse(jsonContent ?? "{}") ?? new JsonObject();
                var groupDictionary = jsonObject.AsObject();

                var newJsonObject = new JsonObject();
                var idMap = new Dictionary<int, int>();   // old id -> new id, for the extensions' stored values
                for (int i = 0; i < reorderedItems.Count; i++) {
                    var item = reorderedItems[i];
                    string oldKey = item.GroupId.ToString();
                    string newKey = (i + 1).ToString();
                    if (groupDictionary.ContainsKey(oldKey)) {
                        newJsonObject[newKey] = groupDictionary[oldKey]?.DeepClone();
                        idMap[item.GroupId] = i + 1;
                    }
                }

                string updatedJsonContent = newJsonObject.ToJsonString(
                    new JsonSerializerOptions { WriteIndented = true });
                await File.WriteAllTextAsync(jsonFilePath, updatedJsonContent);

                // Ids are positions: extensions' per-group values must follow their groups to the new ids.
                ExtensionManager.RemapGroupIds(idMap);

                for (int i = 0; i < reorderedItems.Count; i++)
                    reorderedItems[i].GroupId = i + 1;

                ExtensionManager.NotifyGroupsChanged();   // e.g. the tray icons now point at the right groups

                await Task.Delay(100);
            }
            catch (Exception ex) {
                Debug.WriteLine($"Error updating JSON with new order: {ex.Message}");
                throw;
            }
            finally {
                _fileWatcher.EnableRaisingEvents = true;
            }
        }

        private void SetupFileWatcher() {
            string jsonFilePath = JsonConfigHelper.GetDefaultConfigPath();
            string directoryPath = Path.GetDirectoryName(jsonFilePath);
            string fileName = Path.GetFileName(jsonFilePath);

            _fileWatcher = new FileSystemWatcher(directoryPath, fileName) {
                NotifyFilter = NotifyFilters.LastWrite
            };

            _fileWatcher.Changed += (s, e) => {
                if (_isReordering) return;
                DispatcherQueue.TryEnqueue(() => {
                    _watcherDebounceTimer.Stop();
                    _watcherDebounceTimer.Start();
                });
            };

            _fileWatcher.EnableRaisingEvents = true;
        }

        private bool IsFileInUse(string filePath) {
            try {
                using var fs = File.Open(filePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                return false;
            }
            catch (IOException) {
                return true;
            }
        }

        private void Reload(object sender, RoutedEventArgs e) => _ = LoadGroupsAsync();

        private async Task<List<GroupItem>> ProcessGroupsInParallelAsync(
            JsonObject groupDictionary, CancellationToken cancellationToken) {
            var options = new ParallelOptions {
                MaxDegreeOfParallelism = Environment.ProcessorCount,
                CancellationToken = cancellationToken
            };
            var newGroupItems = new ConcurrentBag<GroupItem>();

            await Parallel.ForEachAsync(groupDictionary, options, async (property, token) => {
                if (!int.TryParse(property.Key, out int groupId)) return;
                try {
                    var groupItem = await CreateGroupItemAsync(groupId, property.Value);
                    newGroupItems.Add(groupItem);
                }
                catch (Exception ex) {
                    Debug.WriteLine($"Error processing group {groupId}: {ex.Message}");
                }
            });

            return newGroupItems.OrderBy(g => g.GroupId).ToList();
        }

        private async Task<List<GroupItem>> ProcessGroupsSequentiallyAsync(
            JsonObject groupDictionary, CancellationToken cancellationToken) {
            var newGroupItems = new List<GroupItem>();
            foreach (var property in groupDictionary) {
                cancellationToken.ThrowIfCancellationRequested();
                if (!int.TryParse(property.Key, out int groupId)) continue;
                try {
                    var groupItem = await CreateGroupItemAsync(groupId, property.Value);
                    newGroupItems.Add(groupItem);
                }
                catch (Exception ex) {
                    Debug.WriteLine($"Error processing group {groupId}: {ex.Message}");
                }
            }
            return newGroupItems.OrderBy(g => g.GroupId).ToList();
        }

        private void HandleLoadingError(Exception ex) {
            Debug.WriteLine($"Critical error loading groups: {ex.Message}");
        }

        public async Task LoadGroupsAsync() {
            if (!await _loadingSemaphore.WaitAsync(0)) return;
            try {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(CloseToken);
                cts.CancelAfter(TimeSpan.FromSeconds(10));

                string jsonFilePath = JsonConfigHelper.GetDefaultConfigPath();
                if (!File.Exists(jsonFilePath))
                    File.WriteAllText(jsonFilePath, "{}");

                string jsonContent = await File.ReadAllTextAsync(jsonFilePath, cts.Token)
                    .ConfigureAwait(false);
                JsonNode jsonObject = JsonNode.Parse(jsonContent ?? "{}") ?? new JsonObject();
                var groupDictionary = jsonObject.AsObject();

                var processingTask = groupDictionary.Count >= 5
                    ? ProcessGroupsInParallelAsync(groupDictionary, cts.Token)
                    : ProcessGroupsSequentiallyAsync(groupDictionary, cts.Token);

                var updatedGroupItems = await processingTask.ConfigureAwait(false);

                DispatcherQueue.TryEnqueue(() => {
                    var activeIds = updatedGroupItems.Select(g => g.GroupId).ToHashSet();
                    var toRemove = GroupItems.Where(g => !activeIds.Contains(g.GroupId)).ToList();
                    foreach (var r in toRemove)
                        GroupItems.Remove(r);

                    foreach (var item in updatedGroupItems) {
                        var existing = GroupItems.FirstOrDefault(g => g.GroupId == item.GroupId);
                        if (existing == null)
                            GroupItems.Add(item);
                        else {
                            existing.GroupName = item.GroupName;
                            existing.GroupIcon = item.GroupIcon;
                            existing.PathIcons = item.PathIcons;
                            existing.AdditionalIconsCount = item.AdditionalIconsCount;
                        }
                    }

                    GroupsCount.Text = GroupListView.Items.Count > 1
                        ? GroupListView.Items.Count + " Groups"
                        : GroupListView.Items.Count == 1 ? "1 Group" : "";
                    UpdateEmptyState();

                    ExtensionManager.NotifyGroupsChanged();   // tray icons now come from the ShowOnTray extension
                });
            }
            catch (OperationCanceledException) {
                Debug.WriteLine("Group loading cancelled or timed out.");
            }
            catch (Exception ex) {
                HandleLoadingError(ex);
            }
            finally {
                _loadingSemaphore.Release();
            }
        }
        private string _searchQuery = "";

        public void SetSearch(string text) {
            _searchQuery = text ?? "";
            debounceTimer.Stop();
            debounceTimer.Start();
        }
        private async Task<GroupItem> CreateGroupItemAsync(int groupId, JsonNode groupNode) {
            string groupName = groupNode?["groupName"]?.GetValue<string>();
            string groupIcon = IconHelper.FindOrigIcon(groupNode?["groupIcon"]?.GetValue<string>());

            var groupItem = new GroupItem {
                GroupId = groupId,
                GroupName = groupName,
                GroupIcon = groupIcon,
                PathIcons = new List<string>(),
                Tooltips = new Dictionary<string, string>(),
                Args = new Dictionary<string, string>(),
                CustomIcons = new Dictionary<string, string>()
            };

            var paths = groupNode?["path"]?.AsObject();
            if (paths?.Count > 0) {
                string outputDirectory = Path.Combine(AppPaths.BaseDataPath, "Icons");
                Directory.CreateDirectory(outputDirectory);
                string sortMode = groupNode?["sortMode"]?.GetValue<string>() ?? "Manual";   // new
                var pathEntries = paths.Where(p => p.Value != null).ToList();
                if (sortMode == "Alphabetical") {
                    pathEntries = pathEntries
                        .OrderBy(p => {
                            string tooltip = p.Value["tooltip"]?.GetValue<string>();
                            return !string.IsNullOrEmpty(tooltip) ? tooltip : Path.GetFileNameWithoutExtension(p.Key);
                        }, StringComparer.OrdinalIgnoreCase)
                        .ToList();
                }
                var iconPaths = new List<string>();
                //foreach (var path in paths.Where(p => p.Value != null)) {
                foreach (var path in pathEntries) {
                    if (CloseToken.IsCancellationRequested) break;

                    string filePath = path.Key;
                    string tooltip = path.Value["tooltip"]?.GetValue<string>();
                    string argVal = path.Value["args"]?.GetValue<string>();
                    string customIcon = path.Value["icon"]?.GetValue<string>();

                    groupItem.Tooltips[filePath] = tooltip;
                    groupItem.Args[filePath] = argVal;
                    groupItem.CustomIcons[filePath] = customIcon;

                    string iconResult = null;
                    string effectiveCustomIcon = string.IsNullOrWhiteSpace(customIcon) ? null : customIcon;
                    if (effectiveCustomIcon != null && File.Exists(effectiveCustomIcon)) {
                        iconResult = effectiveCustomIcon;
                    }
                    else {
                        string cachedIconPath;
                        try {
                            cachedIconPath = await GetItemIconAsync(filePath);
                        }
                        catch (Exception ex) {
                            Debug.WriteLine($"Icon load failed for {filePath}: {ex.Message}");
                            cachedIconPath = null;
                        }

                        if (string.IsNullOrEmpty(cachedIconPath) || !File.Exists(cachedIconPath))
                            cachedIconPath = await ReGenerateIconAsync(filePath, outputDirectory);

                        iconResult = cachedIconPath;
                    }

                    if (!string.IsNullOrEmpty(iconResult)) iconPaths.Add(iconResult);
                }

                var validIconPaths = iconPaths.Where(File.Exists).ToList();
                int maxIconsToShow = 7;
                groupItem.PathIcons.AddRange(validIconPaths.Take(maxIconsToShow));
                groupItem.AdditionalIconsCount = Math.Max(0, validIconPaths.Count - maxIconsToShow);
            }

            return groupItem;
        }

        private async Task<string> ReGenerateIconAsync(string filePath, string outputDirectory) {
            try {
                if (IconCache.TryGetCachedPath(filePath, out _)) {
                    // Entry exists and PNG is on disk — no eviction needed
                }
                else {
                    // No valid entry — InvalidateEntry is a no-op here but safe to call
                    IconCache.InvalidateEntry(filePath);
                }

                string regeneratedIconPath = await GetItemIconAsync(filePath);
                if (!string.IsNullOrEmpty(regeneratedIconPath) && File.Exists(regeneratedIconPath))
                    return regeneratedIconPath;
            }
            catch (Exception ex) {
                Debug.WriteLine($"Icon regeneration failed for {filePath}: {ex.Message}");
            }
            return null;
        }

        private async void ExportBackupButton_Click(object sender, RoutedEventArgs e) =>
            await _owner.Backup.ExportBackupAsync();

        private async void ImportBackupButton_Click(object sender, RoutedEventArgs e) =>
            await _owner.Backup.ImportBackupAsync();

        private void ForceTaskbarUpdate_Click(object sender, RoutedEventArgs e) =>
            TaskbarManager.ForceTaskbarUpdateAsync();


        private void AddGroup(object sender, RoutedEventArgs e) {
            int groupId = JsonConfigHelper.GetNextGroupId();
            SaveGroupIdToFile(groupId.ToString());
            _owner.ShowEdit(groupId, fromHome: true);
        }

        private async void GitHubButton_Click(object sender, RoutedEventArgs e) =>
            await Windows.System.Launcher.LaunchUriAsync(new Uri("https://github.com/iandiv"));

        private async void CoffeeButton_Click(object sender, RoutedEventArgs e) =>
            await Windows.System.Launcher.LaunchUriAsync(new Uri("https://ko-fi.com/iandiv/tip"));

        private void EditButton_Click(object sender, RoutedEventArgs e) {
            if (sender is Button button && button.DataContext is GroupItem selectedGroup) {
                SaveGroupIdToFile(selectedGroup.GroupId.ToString());
                _owner.ShowEdit(selectedGroup.GroupId, fromHome: true);
            }
        }

        private void SaveGroupIdToFile(string groupId) {
            try {
                string filePath = Path.Combine(AppPaths.BaseDataPath, "lastEdit");
                Directory.CreateDirectory(Path.GetDirectoryName(filePath) ?? "");
                File.WriteAllText(filePath, groupId);
            }
            catch (Exception ex) {
                Debug.WriteLine($"Failed to save group ID: {ex.Message}");
            }
        }


        private async void DeleteButton_Click(object sender, RoutedEventArgs e) {
            if (sender is MenuFlyoutItem menuItem && menuItem.DataContext is GroupItem selectedGroup) {
                if (await CustomDialog.ConfirmAsync(XamlRoot, "Delete",
                        $"Are you sure you want to delete the group \"{selectedGroup.GroupName}\"?", "Delete")) {
                    string filePath = JsonConfigHelper.GetDefaultConfigPath();
                    JsonConfigHelper.DeleteGroupFromJson(filePath, selectedGroup.GroupId);
                    ExtensionManager.NotifyGroupsChanged();   // removes the group's extension values and tray icon
                    await LoadGroupsAsync();
                }
            }
        }

        private async void GroupIcon_DragStarting(UIElement sender, DragStartingEventArgs e) {
            if (((FrameworkElement)sender).DataContext is not GroupItem draggedItem) return;
            if (string.IsNullOrWhiteSpace(draggedItem.GroupName)) return;

            _isIconDragging = true;
            var deferral = e.GetDeferral();
            try {
                string appDataPath = AppPaths.BaseDataPath;
                string fullShortcutPath = Path.GetFullPath(
                    Path.Combine(appDataPath, "Groups", draggedItem.GroupName, $"{draggedItem.GroupName}.lnk"));

                if (!File.Exists(fullShortcutPath)) {
                    _isIconDragging = false;
                    return;
                }

                // StorageFile.GetFileFromPathAsync can throw UNABLE_TO_MASK_PATH for files
                // outside trusted locations (e.g. a portable exe's own folder). Stage a copy
                // in %Temp% before handing it to the drag broker.
                string dragTempDir = Path.Combine(Path.GetTempPath(), "AppGroup", "DragTemp");
                Directory.CreateDirectory(dragTempDir);
                string tempShortcutPath = Path.Combine(dragTempDir, $"{draggedItem.GroupName}.lnk");
                File.Copy(fullShortcutPath, tempShortcutPath, overwrite: true);
                _tempDragFiles[draggedItem.GroupId] = tempShortcutPath;

                var storageFile = await StorageFile.GetFileFromPathAsync(tempShortcutPath);
                e.Data.SetStorageItems(new List<IStorageItem> { storageFile });
                e.AllowedOperations = DataPackageOperation.Link;
                e.Data.RequestedOperation = DataPackageOperation.Link;

            }
            catch (Exception ex) {
                _isIconDragging = false;
                Debug.WriteLine($"GroupIcon drag error: {ex.Message}");
            }
            finally {
                deferral.Complete();
            }
        }



        private async void ImportTbgButton_Click(object sender, RoutedEventArgs e) {
            try {
                string tbgRoot = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "Jack Schierbeck", "taskbar-groups");
                string defaultConfig = Path.Combine(tbgRoot, "config");

                // 1. Try the default location first.
                var previews = new List<TbgGroupPreview>();
                if (Directory.Exists(defaultConfig))
                    previews = await TbgImporter.ScanGroupsAsync(defaultConfig);

                // 2. Nothing there: let the user pick the config folder.
                if (previews.Count == 0) {
                    string picked = MultiFolderPicker.PickFolder(
                        _owner.Hwnd,
                        "Select the TaskbarGroups config folder",
                        Directory.Exists(tbgRoot) ? tbgRoot : null);
                    if (picked == null) return;   // cancelled

                    string configPath = TbgImporter.ResolveConfigFolder(picked);
                    if (configPath != null)
                        previews = await TbgImporter.ScanGroupsAsync(configPath);
                }

                if (previews.Count == 0) {
                    await CustomDialog.ShowMessageAsync(XamlRoot, "Import from TaskbarGroups",
                        "No valid TaskbarGroups groups found in that folder.");
                    return;
                }

                var importDialog = new BackupImportDialog(
       previews.Select(p => new BackupGroupPreviewItem {
           GroupName = p.GroupName,
           ShortcutCount = p.ShortcutCount,
           GroupIcon = p.GroupIconPath,
           PathIcons = p.PathIcons,
           AdditionalIconsCount = p.AdditionalIconsCount
       }).ToList(),
       "Import from TaskbarGroups");
                await importDialog.ShowAsync(XamlRoot);
                if (!importDialog.ImportConfirmed) return;
                var names = importDialog.GetSelectedNames();
                var selected = previews.Where(p => names.Contains(p.GroupName)).ToList();
                if (selected.Count == 0) return;

                var duplicates = TbgImporter.FindDuplicates(selected);
                if (duplicates.Any()) {
                    var msg = "The following groups already exist and will be overwritten:\n\n"
                              + string.Join("\n", duplicates.Select(n => $"- {n}"))
                              + "\n\nDo you want to continue?";
                    if (!await CustomDialog.ConfirmAsync(XamlRoot, "Groups Will Be Overwritten", msg, "Continue")) return;
                }

                int count = await TbgImporter.ImportSelectedAsync(selected);
                await LoadGroupsAsync();

                await CustomDialog.ShowAsync(XamlRoot, "Import Complete",
                    CustomDialog.Hero("\uE73E", "success", $"Imported {count} group{(count == 1 ? "" : "s")}", "from TaskbarGroups"),
                    null, "OK", card: false, width: 450);
            }
            catch (Exception ex) {
                await CustomDialog.ShowMessageAsync(XamlRoot, "Import Failed", $"Error: {ex.Message}");
            }
        }

        private void GroupIcon_DropCompleted(UIElement sender, DropCompletedEventArgs e) {
            // Fix: do NOT delete the temp .lnk. A Link-type drop makes the shell create
            // a new shortcut pointing back at this file, so deleting it leaves that shortcut
            // dangling (Windows can't find ...\DragTemp\{name}.lnk). File.Copy(overwrite:true)
            // in GroupIcon_DragStarting keeps it in sync on the next drag, so there's nothing
            // to clean up here.
            if (((FrameworkElement)sender).DataContext is GroupItem draggedItem)
                _tempDragFiles.Remove(draggedItem.GroupId);
        }

        private async void DuplicateButton_Click(object sender, RoutedEventArgs e) {
            if (sender is MenuFlyoutItem menuItem && menuItem.DataContext is GroupItem selectedGroup) {
                string filePath = JsonConfigHelper.GetDefaultConfigPath();
                int newId = JsonConfigHelper.GetNextGroupId();   // the id DuplicateGroupInJson will give the copy
                JsonConfigHelper.DuplicateGroupInJson(filePath, selectedGroup.GroupId);
                Program.SyncGroupJumpLists();   // the copy needs its jump list before it is pinned
                ExtensionManager.CopyGroupValues(selectedGroup.GroupId, newId);
                ExtensionManager.NotifyGroupsChanged();
                TaskbarManager.TryRefreshTaskbarWithoutRestartAsync();
                await LoadGroupsAsync();
            }
        }

        private static Task<string> GetItemIconAsync(string filePath) =>
    Directory.Exists(filePath)
        ? IconCache.GetFolderIconPathAsync(filePath)
        : Path.GetExtension(filePath).Equals(".url", StringComparison.OrdinalIgnoreCase)
            ? IconHelper.GetUrlFileIconAsync(filePath)
            : IconCache.GetIconPathAsync(filePath);

        private void OpenLocationButton_Click(object sender, RoutedEventArgs e) {
            if (sender is MenuFlyoutItem menuItem && menuItem.DataContext is GroupItem selectedGroup)
                JsonConfigHelper.OpenGroupFolder(selectedGroup.GroupId);
        }

        private void GroupListView_SelectionChanged(object sender, SelectionChangedEventArgs e) { }
    }
}