using IWshRuntimeLibrary;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;
using File = System.IO.File;

namespace AppGroup {
    public class ExeFileModel {
        public string FileName { get; set; }
        public string FilePath { get; set; }
        public string Icon { get; set; }
        public string Tooltip { get; set; }
        public string Args { get; set; }
        public string IconPath { get; set; }

        public string DisplayName =>
            !string.IsNullOrWhiteSpace(Tooltip) ? Tooltip : JsonConfigHelper.GetItemName(FilePath);

        public Visibility ArgsVisibility =>
            string.IsNullOrWhiteSpace(Args) ? Visibility.Collapsed : Visibility.Visible;

        public string ArgsBadgeText => "args: " + Args;

        private string TypeKey =>
      ShellPlaces.IsPlace(FilePath) ? "PLACE"
      : EditGroupPage.IsGroupShortcut(FilePath) ? "SUBGROUP"   // a group added as an item is a subgroup, not a ".lnk"
      : Directory.Exists(FilePath) ? "FOLDER"
      : (Path.GetExtension(FilePath) ?? "").TrimStart('.').ToUpperInvariant();

        // Displayed: "subgroup", ".lnk", ".exe", ".url", ".cpl", "folder", "place"
        public string TypeLabel =>
            string.IsNullOrEmpty(TypeKey) ? ""
            : TypeKey == "FOLDER" ? "folder"
            : TypeKey == "PLACE" ? "place"
            : TypeKey == "SUBGROUP" ? "subgroup"
            : "." + TypeKey.ToLowerInvariant();
        public Visibility TypeVisibility =>
            string.IsNullOrEmpty(TypeKey) ? Visibility.Collapsed : Visibility.Visible;

    }


    // One row of the Add items dialog's Apps list. A plain data object: the ListView only builds UI for rows on screen.
    public sealed class AppRow : INotifyPropertyChanged {
        public string Name { get; init; }
        public string? Path { get; init; }
        public string? Aumid { get; init; }
        public string Source { get; init; }
        public string SourceText => Source switch {
            "App" => Loc.T("EditDlgSrcApp"),
            "Control Panel" => Loc.T("EditDlgCatControlPanel"),
            "Store app" => Loc.T("EditDlgSrcStore"),
            _ => Source
        };
        public string SearchText { get; init; }
        public bool IconStarted { get; set; }

        // "×2": how many entries in this group are this app, whatever their custom arguments
        private string _badge = "";
        public string Badge {
            get => _badge;
            set {
                _badge = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Badge)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(BadgeVisibility)));
            }
        }
        public Visibility BadgeVisibility => _badge.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

        private ImageSource? _icon;
        public ImageSource? Icon {
            get => _icon;
            set { _icon = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Icon))); }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    public sealed partial class EditGroupPage : Page {
        private Microsoft.UI.Xaml.DispatcherTimer _wallpaperTimer;
        private MainWindow _owner;
        public int GroupId { get; private set; }
        private string selectedIconPath = string.Empty;
        private string selectedFilePath = string.Empty;
        private ObservableCollection<ExeFileModel> ExeFiles = new ObservableCollection<ExeFileModel>();
        private bool regularIcon = true;
        private bool _itemIcon;   // regularIcon, but the picture is the icon of the group's single item ("Item Icon"): a second item turns it into the grid icon
        private string? lastSelectedItem;
        private string? copiedImagePath;
        private string tempIcon;
        private string? groupName;
        private int? lastGroupId = null;
        private ExeFileModel CurrentItem { get; set; }
        private string originalItemIconPath = null;
        private bool _isDialogRepositioning = false;
        private bool _isLoadingData = false;  // guard against concurrent loads
        private bool _bulkAdding;
        private bool _updatingCombos;
        private bool _direct;                  // one folder, "Open directly" on: Customize styles that folder's popup
        private string _pendingColumns;        // saved column count, applied once the items are loaded
        private const int DIRECT_MAX_COLUMNS = 2;

        private const int DEFAULT_LABEL_SIZE = 12;
        private const string DEFAULT_LABEL_POSITION = "Bottom";
        private const string DEFAULT_SORT_MODE = "Manual";
        private bool _fromHome;
        private bool _singleFolderInfoDismissed;   // closed with X: lasts until the page is navigated to / reloaded
        private static readonly string HideSingleFolderInfoFile = Path.Combine(AppPaths.BaseDataPath, "hideSingleFolderInfo");
        private bool _hideSingleFolderInfoForever = File.Exists(HideSingleFolderInfoFile);


        private bool _customizeWide;
        private const double CustomizeWideMinWindow = 1000;   // window width (DIPs) that switches to side by side
        private const double CustomizeNarrowWidth = 520, CustomizeWideWidth = 900;
        private FrameworkElement _customizeContent;
        private class GroupPick {
            public string Name { get; set; }
            public string Icon { get; set; }
            public string LnkPath { get; set; }
        }
        private const string GroupPickerXaml = @"
<StackPanel xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
            xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' Spacing='8'>
    <GridView x:Name='Picker' SelectionMode='Multiple' IsItemClickEnabled='False' MaxHeight='300'
              ScrollViewer.VerticalScrollBarVisibility='Auto'>
        <GridView.ItemContainerStyle>
            <Style TargetType=""GridViewItem"" BasedOn=""{StaticResource DefaultGridViewItemStyle}"">
                <Setter Property=""Background"" Value=""{ThemeResource CardBackgroundFillColorDefaultBrush}""/>
                <Setter Property=""BorderThickness"" Value=""1""/>
                <Setter Property=""BorderBrush"" Value=""{ThemeResource CardStrokeColorDefaultBrush}""/>
                <Setter Property=""CornerRadius"" Value=""4""/>
                <Setter Property=""Margin"" Value=""4""/>
            </Style>
        </GridView.ItemContainerStyle>
        <GridView.ItemTemplate>
            <DataTemplate>
                <StackPanel Width='80' Spacing='6' Padding='4' ToolTipService.ToolTip='{Binding Name}'>
                    <Image Source='{Binding Icon}' Width='40' Height='40'/>
                    <TextBlock Text='{Binding Name}' FontSize='12' TextAlignment='Center'
                               TextTrimming='CharacterEllipsis' MaxLines='1'/>
                </StackPanel>
            </DataTemplate>
        </GridView.ItemTemplate>
    </GridView>
       <Grid>
        <CheckBox x:Name='SelectAll' MinWidth='0'
                  HorizontalAlignment='Left' VerticalAlignment='Center'/>
        <Button x:Name='AddButton'  MinWidth='90' HorizontalAlignment='Right'
                IsEnabled='False' Style='{StaticResource AccentButtonStyle}'/>
    </Grid>
</StackPanel>";

        private async void AddGroupClick(object sender, RoutedEventArgs e) {
            try {
                var existing = ExeFiles.Select(f => f.FilePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var picks = new List<GroupPick>();

                string json = JsonConfigHelper.GetDefaultConfigPath();
                if (File.Exists(json)) {
                    var root = JsonNode.Parse(await File.ReadAllTextAsync(json))?.AsObject();
                    foreach (var kvp in root ?? new JsonObject()) {
                        if (!int.TryParse(kvp.Key, out int id) || id == GroupId) continue;   // skip itself

                        string name = kvp.Value?["groupName"]?.GetValue<string>();
                        if (string.IsNullOrEmpty(name)) continue;

                        string lnk = Path.Combine(AppPaths.BaseDataPath, "Groups", name, $"{name}.lnk");
                        if (!File.Exists(lnk) || existing.Contains(lnk)) continue;           // missing or already added

                        picks.Add(new GroupPick {
                            Name = name,
                            LnkPath = lnk,
                            Icon = IconHelper.FindOrigIcon(kvp.Value?["groupIcon"]?.GetValue<string>())
                        });
                    }
                }

                if (picks.Count == 0) {
                    await ShowDialog(Loc.T("EditDlgAddGroupTitle"), Loc.T("EditDlgNoGroups"));
                    return;
                }

                var pickerRoot = (StackPanel)XamlReader.Load(GroupPickerXaml);
                var grid = (GridView)pickerRoot.FindName("Picker");
                var selectAll = (CheckBox)pickerRoot.FindName("SelectAll");
                var addButton = (Button)pickerRoot.FindName("AddButton");
                grid.ItemsSource = picks;

                selectAll.Content = Loc.T("EditDlgSelectAll");
                addButton.Content = Loc.T("EditDlgAdd");
                bool add = false;

                grid.SelectionChanged += (_, _) => {
                    selectAll.IsChecked = grid.SelectedItems.Count == picks.Count;   // checked only when every group is ticked
                    addButton.IsEnabled = grid.SelectedItems.Count > 0;
                };
                selectAll.Click += (_, _) => {
                    if (selectAll.IsChecked == true) grid.SelectAll();
                    else grid.SelectedItems.Clear();
                };
                addButton.Click += (_, _) => {
                    add = true;
                    DependencyObject p = addButton;
                    while (p != null && p is not ContentDialog) p = VisualTreeHelper.GetParent(p);
                    (p as ContentDialog)?.Hide();
                };

                await AppGroup.CustomDialog.ShowAsync(      // fully qualified: the page has a field named CustomDialog
                    this.XamlRoot, Loc.T("EditDlgAddGroupTitle"), pickerRoot, null, null, card: false);
                if (!add || grid.SelectedItems.Count == 0) return;

                foreach (GroupPick g in grid.SelectedItems.Cast<GroupPick>()) {
                    string icon = !string.IsNullOrEmpty(g.Icon) && File.Exists(g.Icon)
                        ? g.Icon
                        : await IconCache.GetIconPathAsync(g.LnkPath);

                    ExeFiles.Add(new ExeFileModel {
                        FileName = Path.GetFileName(g.LnkPath),   // same naming as dropped group shortcuts
                        Icon = icon,
                        FilePath = g.LnkPath,
                        IconPath = icon,
                        Tooltip = "",
                        Args = ""
                    });
                }
                RefreshListViewState();
            }
            catch (Exception ex) {
                await ShowDialog(Loc.T("DialogError"), Loc.T("BackupErrorOccurred", ex.Message));
            }
        }
        public record EditGroupNavArgs(MainWindow Owner, int GroupId, bool FromHome = false);
        public EditGroupPage() {
            this.InitializeComponent();
            RenameInfoBar.Message = Loc.T("EditDlgRenameNote");
            _ = GetStoreAppsCachedAsync();
            _ = GetLocalAppsCachedAsync();
            _ = GetAumidMapAsync();
            _ = EnsurePreviewWallpaperAsync();   // preload so the Customize preview has it before the dialog opens
            NameGrid.Opacity = 1;
            ExeListView.ItemsSource = ExeFiles;
            ExeFiles.CollectionChanged += (_, _) => { if (_bulkAdding) return; UpdateEmptyState(); UpdateSingleFolderInfo(); };
            UpdateEmptyState();
            ApplicationCount.Text = Loc.T("EditDlgItemLabel");
            TooltipTextBox.PlaceholderText = Loc.T("EditDlgEnterTitle");
        }
        private void OnExtFaulted(string id) => DispatcherQueue.TryEnqueue(() => { _elementHost.RemoveFor(id); RefreshItemElements(); });
        protected override void OnNavigatedTo(NavigationEventArgs e) {
            base.OnNavigatedTo(e);
            ExtensionManager.Faulted -= OnExtFaulted;
            ExtensionManager.Faulted += OnExtFaulted;

            if (e.Parameter is EditGroupNavArgs args) {
                _owner = args.Owner;
                GroupId = args.GroupId;
                _fromHome = args.FromHome;
            }
            //ExpanderLabel.IsExpanded = false;
            BuildExtensionFields();
            BuildElements();
            _singleFolderInfoDismissed = false;
            _ = LoadGroupDataAsync(GroupId);
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e) {
            base.OnNavigatedFrom(e);
            ExtensionManager.Faulted -= OnExtFaulted;
            // Moved from the old window's Closed handler
            if (!string.IsNullOrEmpty(tempIcon)) {
                try {
                    string tempFolder = Path.GetDirectoryName(tempIcon);
                    if (!string.IsNullOrEmpty(tempFolder) && Directory.Exists(tempFolder))
                        Directory.Delete(tempFolder, true);
                }
                catch (Exception ex) {
                    Debug.WriteLine($"Failed to clean up temp icon: {ex.Message}");
                }
            }
        }


        // Used when another request to edit a different group arrives while this page is already open.
        public async Task ReloadAsync(int groupId, bool fromHome) {
            // Only downgrade: a second jumplist open (window visible, fromHome = true) must not turn
            // an edit that was opened just to close the window into a back-to-Home one.
            if (!fromHome) _fromHome = false;
            GroupId = groupId;
            _singleFolderInfoDismissed = false;
            await LoadGroupDataAsync(-1);
            await LoadGroupDataAsync(groupId);
        }

        private async void BrowseFolderClick(object sender, RoutedEventArgs e) {
            var folders = MultiFolderPicker.Pick(_owner.Hwnd);
            if (folders.Count == 0) return;

            foreach (string path in folders) {
                if (ExeFiles.Any(f => string.Equals(f.FilePath, path, StringComparison.OrdinalIgnoreCase))) continue;   // Save would throw on duplicate paths

                string icon = await IconCache.GetFolderIconPathAsync(path);
                ExeFiles.Add(new ExeFileModel {
                    FileName = new DirectoryInfo(path).Name,
                    Icon = icon,
                    FilePath = path,
                    IconPath = icon,
                    Tooltip = "",
                    Args = ""
                });
            }
            RefreshListViewState();
        }

        private List<ExeFileModel> GetDisplayOrderedExeFiles() {
            bool alphabetical = TagOf(SortModeComboBox) == "Alphabetical";
            return alphabetical
                ? ExeFiles.OrderBy(f => f.FileName, StringComparer.OrdinalIgnoreCase).ToList()
                : ExeFiles.ToList();
        }
        private void ApplyExeListDisplay() {
            if (ExeListView == null || SortModeComboBox == null) return;   // guard: may fire during InitializeComponent

            bool alphabetical = TagOf(SortModeComboBox) == "Alphabetical";
            ExeListView.CanReorderItems = !alphabetical;
            ExeListView.ItemsSource = alphabetical
                ? ExeFiles.OrderBy(f => f.FileName, StringComparer.OrdinalIgnoreCase).ToList()
                : (IEnumerable<ExeFileModel>)ExeFiles;
        }
        private void SortModeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e) {
            ApplyExeListDisplay();
            if (!regularIcon && IconGridComboBox.SelectedItem != null)
                CreateGridIcon();
            UpdateCustomizePreview();
        }

        private static bool IsExternalDrag(DragEventArgs e) =>
    e.DataView.Contains(StandardDataFormats.StorageItems) || e.DataView.Contains("Shell IDList Array");

        private void ExeListView_DragEnter(object sender, DragEventArgs e) {
            if (!IsExternalDrag(e)) return;          // internal reorder: leave it alone
            e.AcceptedOperation = DataPackageOperation.Copy | DataPackageOperation.Link;
            e.DragUIOverride.Caption = Loc.T("EditDlgDragAdd");
            DragOverlay.Visibility = Visibility.Visible;
            EmptyState.Visibility = Visibility.Collapsed;
        }

        private void ExeListView_DragOver(object sender, DragEventArgs e) {
            if (!IsExternalDrag(e)) return;
            e.AcceptedOperation = DataPackageOperation.Copy | DataPackageOperation.Link;
            e.DragUIOverride.Caption = Loc.T("EditDlgDragAdd");
        }

        private void ListHost_DragLeave(object sender, DragEventArgs e) {
            DragOverlay.Visibility = Visibility.Collapsed;
            UpdateEmptyState();
        }
        //private void ExeListView_DragOver(object sender, DragEventArgs e) {
        //    e.AcceptedOperation = (e.DataView.Contains(StandardDataFormats.StorageItems)
        //                            || e.DataView.Contains("Shell IDList Array"))
        //        ? DataPackageOperation.Copy | DataPackageOperation.Link
        //        : DataPackageOperation.None;
        //}

        //private async void ExeListView_DragEnter(object sender, DragEventArgs e) {
        //    try {
        //        bool hasStorageItems = e.DataView.Contains(StandardDataFormats.StorageItems);
        //        bool hasShellIdList = e.DataView.Contains("Shell IDList Array");

        //        e.AcceptedOperation = (hasStorageItems || hasShellIdList)
        //            ? DataPackageOperation.Copy | DataPackageOperation.Link
        //            : DataPackageOperation.None;
        //    }
        //    catch (Exception ex) {
        //        Debug.WriteLine($"Drag Enter Error: {ex.Message}");
        //    }
        //}
        private void UpdateEmptyState() {
            bool isEmpty = ExeFiles.Count == 0 && !_isLoadingData;

            EmptyState.Visibility = (isEmpty && DragOverlay.Visibility != Visibility.Visible)
                ? Visibility.Visible : Visibility.Collapsed;

            var contentVisibility = isEmpty ? Visibility.Collapsed : Visibility.Visible;
            ListHeaderGrid.Visibility = contentVisibility;            // count + Customize + Add
            CreateShortcutButton.Visibility = contentVisibility;      // was: FooterPanel.Visibility. Save stays hidden when empty, Cancel stays
        }
        private void UpdateSingleFolderInfo() {
            if (OpenDirectlySwitch == null || OpenDirectlyCard == null || RegularOptions == null
                || PreviewPane == null || SingleFolderInfoBar == null || SortOrderCard == null) return;   // page still being created

            // "Open directly" belongs to the extension that handles folders now (its tab in Customize); the host no longer offers or uses it.
            bool direct = false;

            OpenDirectlyCard.Visibility = Visibility.Collapsed;
            // Customize also styles the folder popup that opens directly, so the options stay.
            // Sort order does not apply to a folder, and the preview draws the group popup: both are hidden.
            RegularOptions.Visibility = Visibility.Visible;
            SortOrderCard.Visibility = direct ? Visibility.Collapsed : Visibility.Visible;
            PreviewPane.Visibility = direct ? Visibility.Collapsed : Visibility.Visible;

            bool wasDirect = _direct;
            _direct = direct;
            if (wasDirect != direct) {
                FillColumnItems(GroupColComboBox.SelectedItem as string ?? _pendingColumns);
                _pendingColumns = null;
                GroupColComboBox_SelectionChanged(GroupColComboBox, null);   // re-evaluates the Header and Layout locks
            }
            SingleFolderInfoBar.IsOpen = direct
                && !_hideSingleFolderInfoForever
                && !_singleFolderInfoDismissed;

            // The badges on the list rows belong to the extensions ("editor.item"): the items or their values may have changed.
            RefreshItemElements();
            if (_customizeOpen) AdjustCustomizeHeight();   // preview shown/hidden changes the room left
        }

        private void OpenDirectlySwitch_Toggled(object sender, RoutedEventArgs e) {
            if (!IsLoaded) return;   // ignore the Toggled raised while XAML loads
            UpdateSingleFolderInfo();
        }

        private void SingleFolderInfoBar_Closed(InfoBar sender, InfoBarClosedEventArgs args) {
            // Closed also fires when our own code sets IsOpen = false, so only the X counts as a dismissal
            if (args.Reason == InfoBarCloseReason.CloseButton) _singleFolderInfoDismissed = true;
        }

        private void SingleFolderDontShowAgain_Click(object sender, RoutedEventArgs e) {
            _hideSingleFolderInfoForever = true;
            try {
                Directory.CreateDirectory(AppPaths.BaseDataPath);
                File.WriteAllText(HideSingleFolderInfoFile, "1");
            }
            catch (Exception ex) {
                Debug.WriteLine($"Failed to save info bar preference: {ex.Message}");
            }
            SingleFolderInfoBar.IsOpen = false;
        }
        private async void ExeListView_Drop(object sender, DragEventArgs e) {
            DragOverlay.Visibility = Visibility.Collapsed;
            Debug.WriteLine($"[Drop] fired. HasStorageItems={e.DataView.Contains(StandardDataFormats.StorageItems)}, HasShellIdList={e.DataView.Contains("Shell IDList Array")}");
            try {
                if (e.DataView.Contains(StandardDataFormats.StorageItems)) {
                    var items = await e.DataView.GetStorageItemsAsync();
                    foreach (var item in items) {
                        if (item is StorageFile file) {
                            string resolvedPath = file.Path;
                            string extension = file.FileType;
                            string displayName = file.Name;

                            // Start Menu tiles don't have a real Path/FileType — resolve via shell properties
                            if (string.IsNullOrEmpty(extension) || !File.Exists(resolvedPath)) {
                                try {
                                    var props = await file.Properties.RetrievePropertiesAsync(new[] {
                                "System.Link.TargetParsingPath",
                                "System.AppUserModel.ID"
                            });

                                    props.TryGetValue("System.Link.TargetParsingPath", out var targetObj);
                                    props.TryGetValue("System.AppUserModel.ID", out var aumidObj);

                                    string target = targetObj as string;
                                    string aumid = aumidObj as string;
                                    if (!string.IsNullOrEmpty(target) && File.Exists(target)) {
                                        // Prefer the real shortcut from shell:Common Programs / shell:Programs if one exists
                                        string existingLnk = await Task.Run(() => FindExistingShortcut(target));
                                        resolvedPath = existingLnk ?? ShellInterop.CreateFileShortcut(target, displayName);
                                        extension = ".lnk";
                                        displayName = Path.GetFileName(resolvedPath); // matches shell:Common Programs naming exactly
                                    }
                                    else if (!string.IsNullOrEmpty(aumid) && aumid.Contains('!')) {
                                        string existingLnk = await Task.Run(() => FindExistingAppShortcut(aumid));
                                        resolvedPath = existingLnk ?? ShellInterop.CreateAppsFolderShortcut(aumid, displayName);
                                        extension = ".lnk";
                                        displayName = Path.GetFileName(resolvedPath);
                                    }
                                }
                                catch (Exception ex) {
                                    Debug.WriteLine($"[Drop] Shell property resolve failed: {ex.Message}");
                                }
                            }

                            if (File.Exists(resolvedPath)) {
                                // Resolve DragTemp .lnk back to the real Groups path
                                if (extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase)) {
                                    string dragTempDir = Path.Combine(AppPaths.BaseDataPath, "DragTemp");
                                    if (resolvedPath.StartsWith(dragTempDir, StringComparison.OrdinalIgnoreCase)) {
                                        string groupsDir = Path.Combine(AppPaths.BaseDataPath, "Groups");
                                        string fileName = Path.GetFileNameWithoutExtension(resolvedPath);
                                        string realPath = Path.Combine(groupsDir, fileName, $"{fileName}.lnk");
                                        if (File.Exists(realPath))
                                            resolvedPath = realPath;
                                    }
                                }

                                string icon;
                                if (extension.Equals(".url", StringComparison.OrdinalIgnoreCase))
                                    icon = await IconHelper.GetUrlFileIconAsync(resolvedPath);
                                else
                                    icon = await IconCache.GetIconPathAsync(resolvedPath);

                                if (string.IsNullOrWhiteSpace(icon) || !File.Exists(icon))
                                    icon = await IconCache.GetIconPathAsync(resolvedPath);
                                if (ExeFiles.Any(f => string.Equals(f.FilePath, resolvedPath, StringComparison.OrdinalIgnoreCase))) {
                                    string? copy = MakeUniqueCopy(resolvedPath);
                                    if (copy == null) continue;
                                    resolvedPath = copy;
                                    displayName = Path.GetFileName(copy);
                                    icon = await IconCache.GetIconPathAsync(copy);
                                }
                                ExeFiles.Add(new ExeFileModel {
                                    FileName = displayName,
                                    Icon = icon,
                                    FilePath = resolvedPath,
                                    IconPath = icon
                                });
                            }
                        }
                        else if (item is StorageFolder folder) {
                            if (ExeFiles.Any(f => string.Equals(f.FilePath, folder.Path, StringComparison.OrdinalIgnoreCase))) continue;
                            string icon = await IconCache.GetFolderIconPathAsync(folder.Path);
                            ExeFiles.Add(new ExeFileModel {
                                FileName = folder.Name,
                                Icon = icon,
                                FilePath = folder.Path,
                                IconPath = icon
                            });
                        }
                    }
                    RefreshListViewState();
                }
            }
            catch (Exception ex) {
                Debug.WriteLine($"Drop Error: {ex.Message}");
            }


        }
        private static string FindExistingShortcut(string targetExePath) {
            string[] searchDirs = {
        Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),      // shell:Common Programs
        Environment.GetFolderPath(Environment.SpecialFolder.Programs)             // shell:Programs (per-user)
    };

            foreach (var dir in searchDirs) {
                if (!Directory.Exists(dir)) continue;

                foreach (var lnkPath in Directory.EnumerateFiles(dir, "*.lnk", SearchOption.AllDirectories)) {
                    try {
                        var shellLink = (ShellInterop.IShellLinkW)new ShellInterop.CShellLink();
                        var persistFile = (ShellInterop.IPersistFile)shellLink;
                        persistFile.Load(lnkPath, 0); // STGM_READ

                        var sb = new System.Text.StringBuilder(260);
                        shellLink.GetPath(sb, sb.Capacity, IntPtr.Zero, 0);

                        if (string.Equals(sb.ToString(), targetExePath, StringComparison.OrdinalIgnoreCase))
                            return lnkPath;
                    }
                    catch {
                        // unreadable/corrupt .lnk — skip it
                    }
                }
            }
            return null;
        }

        private static string FindExistingAppShortcut(string aumid) {
            string[] searchDirs = {
        Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
        Environment.GetFolderPath(Environment.SpecialFolder.Programs)
    };

            foreach (var dir in searchDirs) {
                if (!Directory.Exists(dir)) continue;

                foreach (var lnkPath in Directory.EnumerateFiles(dir, "*.lnk", SearchOption.AllDirectories)) {
                    try {
                        var shellLink = (ShellInterop.IShellLinkW)new ShellInterop.CShellLink();
                        var persistFile = (ShellInterop.IPersistFile)shellLink;
                        persistFile.Load(lnkPath, 0); // STGM_READ

                        shellLink.GetIDList(out IntPtr pidl);
                        if (pidl == IntPtr.Zero) continue;

                        try {
                            Guid iid = ShellInterop.IID_IShellItem2;
                            int hr = ShellInterop.SHCreateItemFromIDList(pidl, ref iid, out ShellInterop.IShellItem2 item);
                            if (hr != 0 || item == null) continue;

                            var key = ShellInterop.PKEY_AppUserModel_ID;
                            int shr = item.GetString(ref key, out IntPtr aumidPtr);
                            if (shr != 0 || aumidPtr == IntPtr.Zero) continue;

                            string foundAumid = Marshal.PtrToStringUni(aumidPtr);
                            Marshal.FreeCoTaskMem(aumidPtr);

                            if (string.Equals(foundAumid, aumid, StringComparison.OrdinalIgnoreCase))
                                return lnkPath;
                        }
                        finally {
                            ShellInterop.CoTaskMemFree(pidl);
                        }
                    }
                    catch {
                        // unreadable/corrupt .lnk — skip it
                    }
                }
            }
            return null;
        }

        private static async Task<byte[]> ExtractBytesAsync(object data) {
            Debug.WriteLine($"[ShellIDList] payload type: {data?.GetType()}");
            switch (data) {
                case Windows.Storage.Streams.IRandomAccessStreamReference streamRef: {
                        using var stream = await streamRef.OpenReadAsync();
                        var reader = new Windows.Storage.Streams.DataReader(stream.GetInputStreamAt(0));
                        await reader.LoadAsync((uint)stream.Size);
                        var buf = new byte[stream.Size];
                        reader.ReadBytes(buf);
                        return buf;
                    }
                case byte[] b:
                    return b;
                case System.Collections.Generic.IReadOnlyList<Windows.Storage.IStorageItem> storageItems: {
                        foreach (var si in storageItems) {
                            Debug.WriteLine($"[Drop] StorageItem: Name='{si.Name}', Path='{si.Path}', Type={si.GetType()}");

                            if (si is Windows.Storage.StorageFile sf) {
                                try {
                                    var props = await sf.Properties.RetrievePropertiesAsync(new[] {
                    "System.AppUserModel.ID",
                    "System.Link.TargetParsingPath"
                });
                                    foreach (var kv in props) {
                                        Debug.WriteLine($"[Drop] Property: {kv.Key} = '{kv.Value}'");
                                    }
                                }
                                catch (Exception ex) {
                                    Debug.WriteLine($"[Drop] RetrievePropertiesAsync failed: {ex.Message}");
                                }
                            }
                        }
                        return null;
                    }

                default:
                    Debug.WriteLine($"Unexpected Shell IDList Array payload type: {data?.GetType()}");
                    return null;
            }
        }
        private void BrowseFilesClick(object sender, RoutedEventArgs e) => BrowseFiles();


        // shared list-view refresh logic
        private void RefreshListViewState() {
            if (_itemIcon && ExeFiles.Count > 1) { _itemIcon = false; regularIcon = false; }

            ApplyExeListDisplay();
            lastSelectedItem = GroupColComboBox.SelectedItem as string;

            ApplicationCount.Text = ItemCountText(ExeListView.Items.Count);

            _updatingCombos = true;   // no redraws while the boxes are refilled
            try {
                IconGridComboBox.Items.Clear();
                IconGridComboBox.Items.Add("2");
                if (ExeFiles.Count >= 9)
                    IconGridComboBox.Items.Add("3");
                IconGridComboBox.SelectedItem = "2";

                if (_direct) FillColumnItems(lastSelectedItem);
                else {
                    GroupColComboBox.Items.Clear();
                    for (int i = 1; i <= ExeFiles.Count; i++)
                        GroupColComboBox.Items.Add(i.ToString());

                    if (ExeFiles.Count > 3)
                        GroupColComboBox.SelectedItem = lastSelectedItem ?? "3";
                    else
                        GroupColComboBox.SelectedItem = ExeFiles.Count.ToString();
                }
            }
            finally { _updatingCombos = false; }

            GroupColComboBox_SelectionChanged(GroupColComboBox, null);   // once

            if (!regularIcon) {
                IconGridComboBox.Visibility = Visibility.Visible;
                CreateGridIcon();   // once
            }
        }
        // Columns offered: 1..item count. A single folder that opens directly styles the folder's own popup,
        // which lists many items, so it gets 1..DIRECT_MAX_COLUMNS. The wanted value is clamped into the range.
        private void FillColumnItems(string preferred) {
            int max = _direct ? DIRECT_MAX_COLUMNS : ExeFiles.Count;
            GroupColComboBox.Items.Clear();
            for (int i = 1; i <= max; i++) GroupColComboBox.Items.Add(i.ToString());
            if (max == 0) return;

            int want = int.TryParse(preferred, out int p) ? p
                     : _direct ? 1
                     : ExeFiles.Count > 3 ? 3 : ExeFiles.Count;
            GroupColComboBox.SelectedItem = Math.Clamp(want, 1, max).ToString();
        }

        private void EnforceLayoutConstraints() {
            bool headerOff = !GroupHeader.IsOn;
            bool singleColumn = GroupColComboBox.SelectedItem?.ToString() == "1";
            // Card needs a header. The folder popup can show it at any column count; the group popup needs 2 or more
            LayoutComboBox.IsEnabled = !headerOff && (_direct || !singleColumn);
        }

        private void GroupColComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e) {
            if (_updatingCombos) return;
            bool lockHeader = !_direct && GroupColComboBox.SelectedItem?.ToString() == "1";
            GroupHeader.IsEnabled = !lockHeader;
            HeaderPanel.Opacity = lockHeader ? 0.5 : 1.0;
            EnforceLayoutConstraints();
            UpdateSearchOptions();
            UpdateCustomizePreview();
        }
        private sealed record AppEntry(string Name, string? Path, string? Aumid, string Source);

        private const string AddItemsXaml = @"
<Grid xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
      xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' RowSpacing='8'>
    <Grid.Resources>
        <Style x:Key='CardRow' TargetType='ListViewItem' BasedOn='{StaticResource DefaultListViewItemStyle}'>
            <Setter Property='Background' Value='{ThemeResource CardBackgroundFillColorDefaultBrush}'/>
            <Setter Property='BorderThickness' Value='1'/>
            <Setter Property='BorderBrush' Value='{ThemeResource CardStrokeColorDefaultBrush}'/>
            <Setter Property='CornerRadius' Value='4'/>
            <Setter Property='Margin' Value='0'/>
            <Setter Property='HorizontalContentAlignment' Value='Stretch'/>
        </Style>
    </Grid.Resources>
    <Grid.RowDefinitions>
        <RowDefinition Height='Auto'/>
        <RowDefinition Height='Auto'/>
        <RowDefinition Height='340'/>
        <RowDefinition Height='Auto'/>
    </Grid.RowDefinitions>
    <Grid ColumnSpacing='8'>
        <Grid.ColumnDefinitions>
            <ColumnDefinition Width='*'/>
            <ColumnDefinition Width='Auto'/>
        </Grid.ColumnDefinitions>
        <TextBox x:Name='Search' VerticalAlignment='Center'/>
        <Button x:Name='BrowseButton' Grid.Column='1' VerticalAlignment='Center'>
            <Button.Flyout>
                <MenuFlyout Placement='BottomEdgeAlignedRight'>
                    <MenuFlyoutItem>
                        <MenuFlyoutItem.Icon>
                            <FontIcon Glyph='&#xe8a5;'/>
                        </MenuFlyoutItem.Icon>
                    </MenuFlyoutItem>
                    <MenuFlyoutItem>
                        <MenuFlyoutItem.Icon>
                            <FontIcon Glyph='&#xe8b7;'/>
                        </MenuFlyoutItem.Icon>
                    </MenuFlyoutItem>
                </MenuFlyout>
            </Button.Flyout>
        </Button>
    </Grid>
       <Grid Grid.Row='1' ColumnSpacing='8'>
        <Grid.ColumnDefinitions>
            <ColumnDefinition Width='*'/>
            <ColumnDefinition Width='Auto'/>
        </Grid.ColumnDefinitions>
        <SelectorBar x:Name='Tabs'>
            <SelectorBarItem x:Name='AppsTab' IsSelected='True'/>
            <SelectorBarItem x:Name='GroupsTab'/>
            <SelectorBarItem x:Name='PlacesTab'/>
        </SelectorBar>
        <ComboBox x:Name='Category' Grid.Column='1' MinWidth='140' VerticalAlignment='Center' SelectedIndex='0'>
            <ComboBoxItem Tag=''/>
        </ComboBox>
        <ComboBox x:Name='PlaceCategory' Grid.Column='1' MinWidth='140' VerticalAlignment='Center'
                  SelectedIndex='0' Visibility='Collapsed'>
            <ComboBoxItem Tag=''/>
            <ComboBoxItem Tag='Folder'/>
            <ComboBoxItem Tag='Place'/>
        </ComboBox>
    </Grid>
    <Grid Grid.Row='2'>
        <ListView x:Name='AppsList' SelectionMode='Multiple' IsItemClickEnabled='False'
                  ItemContainerStyle='{StaticResource CardRow}'>
            <ListView.ItemTemplate>
                <DataTemplate>
                    <Grid Padding='0,12,0,12' ColumnSpacing='12'>
                        <Grid.ColumnDefinitions>
                            <ColumnDefinition Width='Auto'/>
                            <ColumnDefinition Width='*'/>
                            <ColumnDefinition Width='Auto'/>
                        </Grid.ColumnDefinitions>
                        <Image Source='{Binding Icon}' Width='25' Height='25' VerticalAlignment='Center'/>
                        <StackPanel Grid.Column='1' VerticalAlignment='Center'>
                            <TextBlock Text='{Binding Name}' TextTrimming='CharacterEllipsis'/>
                            <TextBlock Text='{Binding Path=SourceText}' FontSize='10' Opacity='0.7'/>
                        </StackPanel>
                        <Border Grid.Column='2' VerticalAlignment='Center' Padding='6,2' CornerRadius='3' BorderThickness='1'
                                Visibility='{Binding BadgeVisibility}'
                                Background='{ThemeResource CardBackgroundFillColorSecondaryBrush}'
                                BorderBrush='{ThemeResource CardStrokeColorDefaultBrush}'>
                            <TextBlock Text='{Binding Badge}' FontSize='10' Opacity='0.7'/>
                        </Border>
                    </Grid>
                </DataTemplate>
            </ListView.ItemTemplate>
        </ListView>
        <ListView x:Name='GroupsList' SelectionMode='Multiple' IsItemClickEnabled='False' Visibility='Collapsed'
                  ItemContainerStyle='{StaticResource CardRow}'/>
        <ListView x:Name='PlacesList' SelectionMode='Multiple' IsItemClickEnabled='False' Visibility='Collapsed'
                  ItemContainerStyle='{StaticResource CardRow}'/>
        <TextBlock x:Name='Empty' Opacity='0.7' IsHitTestVisible='False'
                   HorizontalAlignment='Center' VerticalAlignment='Center'/>
    </Grid>
    <Grid Grid.Row='3'>
        <CheckBox x:Name='SelectAll' MinWidth='0' HorizontalAlignment='Left' VerticalAlignment='Center'/>
        <Button x:Name='AddButton'  MinWidth='90' HorizontalAlignment='Right'
                IsEnabled='False' Style='{StaticResource AccentButtonStyle}'/>
    </Grid>
</Grid>";

        private async void AddItemsClick(object sender, RoutedEventArgs e) {
            try {
                var body = (Grid)XamlReader.Load(AddItemsXaml);
                var category = (ComboBox)body.FindName("Category");
                var placeCategory = (ComboBox)body.FindName("PlaceCategory");
                var search = (TextBox)body.FindName("Search");
                var browseButton = (Button)body.FindName("BrowseButton");
                var tabs = (SelectorBar)body.FindName("Tabs");
                var appsTab = (SelectorBarItem)body.FindName("AppsTab");
                var groupsTab = (SelectorBarItem)body.FindName("GroupsTab");
                var placesTab = (SelectorBarItem)body.FindName("PlacesTab");
                var appsList = (ListView)body.FindName("AppsList");
                var groupsList = (ListView)body.FindName("GroupsList");
                var placesList = (ListView)body.FindName("PlacesList");
                var empty = (TextBlock)body.FindName("Empty");
                var selectAll = (CheckBox)body.FindName("SelectAll");
                var addButton = (Button)body.FindName("AddButton");
                var menu = (MenuFlyout)browseButton.Flyout;
                var filesItem = (MenuFlyoutItem)menu.Items[0];
                var foldersItem = (MenuFlyoutItem)menu.Items[1];

                var allApps = new List<AppRow>();          // every app, built as plain data
                var shownApps = new List<AppRow>();        // what the list currently shows (after search / category)
                var selectedApps = new HashSet<AppRow>();  // ticks live here, so they survive searching and tab switches
                bool restoring = false;                    // true while Filter() re-applies ticks to a fresh ItemsSource
                var groupRows = new List<(string Text, ListViewItem Item)>();
                var placeRows = new List<(string Text, ListViewItem Item)>();
                bool loading = true;
                string action = "";   // "", "add", "files", "folders"

                IEnumerable<ListViewItem> Shown(ListView l) =>
                    l.Items.OfType<ListViewItem>().Where(i => i.Visibility == Visibility.Visible);
                // Apps is the virtualized, data-backed tab; Groups and Places are short lists of ListViewItems
                bool OnApps() => tabs.SelectedItem != groupsTab && tabs.SelectedItem != placesTab;
                ListView Simple() => tabs.SelectedItem == placesTab ? placesList : groupsList;

                // Tab text shows the count only when something is ticked
                string Label(string name, int count) => count > 0 ? $"{name} ({count})" : name;

                // Counts on the tabs, Select all state, Add enabled, empty text
                void Sync() {
                    appsTab.Text = Label(Loc.T("EditDlgTabApps"), selectedApps.Count);
                    groupsTab.Text = Label(Loc.T("EditDlgTabGroups"), groupsList.SelectedItems.Count);
                    placesTab.Text = Label(Loc.T("EditDlgTabPlaces"), placesList.SelectedItems.Count);
                    int visCount;
                    bool allTicked;
                    if (!OnApps()) {
                        var vis = Shown(Simple()).ToList();
                        visCount = vis.Count;
                        allTicked = visCount > 0 && vis.All(i => i.IsSelected);
                    }
                    else {
                        visCount = shownApps.Count;
                        allTicked = visCount > 0 && shownApps.All(selectedApps.Contains);
                    }
                    selectAll.IsChecked = allTicked;
                    selectAll.IsEnabled = visCount > 0;
                    addButton.IsEnabled = selectedApps.Count + groupsList.SelectedItems.Count + placesList.SelectedItems.Count > 0;
                    empty.Text = loading ? Loc.T("EditDlgLoading") : Loc.T("EditDlgNothingFound");
                    empty.Visibility = visCount == 0 ? Visibility.Visible : Visibility.Collapsed;
                }

                // Apps: the list gets a new, smaller ItemsSource (no collapsed rows for the panel to keep realizing).
                // Ticks are kept in selectedApps and re-applied here.
                void Filter() {
                    string q = search.Text.Trim();
                    string cat = (category.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
                    string pcat = (placeCategory.SelectedItem as ComboBoxItem)?.Tag as string ?? "";

                    shownApps = allApps.Where(r =>
                        (cat.Length == 0 || r.Source == cat)
                        && (q.Length == 0 || r.SearchText.Contains(q, StringComparison.OrdinalIgnoreCase))).ToList();

                    restoring = true;
                    try {
                        appsList.ItemsSource = shownApps;
                        foreach (var r in shownApps)
                            if (selectedApps.Contains(r)) appsList.SelectedItems.Add(r);
                    }
                    finally { restoring = false; }

                    foreach (var (text, item) in groupRows.Concat(placeRows)) {
                        bool catOk = item.Tag is not ShellPlaces.Place place
                            || pcat.Length == 0
                            || (place.FolderPath != null ? "Folder" : "Place") == pcat;   // same rule as the row's subtitle

                        item.Visibility = catOk && (q.Length == 0 || text.Contains(q, StringComparison.OrdinalIgnoreCase))
                            ? Visibility.Visible : Visibility.Collapsed;
                    }
                    Sync();
                }

                void Close(string a) {
                    action = a;
                    DependencyObject? p = addButton;
                    while (p != null && p is not ContentDialog) p = VisualTreeHelper.GetParent(p);
                    (p as ContentDialog)?.Hide();
                }

                tabs.SelectionChanged += (_, _) => {
                    bool apps = OnApps();
                    appsList.Visibility = apps ? Visibility.Visible : Visibility.Collapsed;
                    groupsList.Visibility = tabs.SelectedItem == groupsTab ? Visibility.Visible : Visibility.Collapsed;
                    placesList.Visibility = tabs.SelectedItem == placesTab ? Visibility.Visible : Visibility.Collapsed;
                    category.Visibility = apps ? Visibility.Visible : Visibility.Collapsed;
                    placeCategory.Visibility = tabs.SelectedItem == placesTab ? Visibility.Visible : Visibility.Collapsed;
                    Sync();
                };
                category.SelectionChanged += (_, _) => Filter();
                placeCategory.SelectionChanged += (_, _) => Filter();
                appsList.SelectionChanged += (_, ev) => {
                    if (restoring) return;   // Filter() swapping the source is not the user ticking anything
                    foreach (var r in ev.RemovedItems.OfType<AppRow>()) selectedApps.Remove(r);
                    foreach (var r in ev.AddedItems.OfType<AppRow>()) selectedApps.Add(r);
                    Sync();
                };
                // Icons load only for rows that are actually realized, once per row
                appsList.ContainerContentChanging += (lv, args) => {
                    if (args.InRecycleQueue || args.Item is not AppRow r || r.IconStarted) return;
                    r.IconStarted = true;
                    _ = LoadRowIconAsync(r);
                };
                groupsList.SelectionChanged += (_, _) => Sync();
                placesList.SelectionChanged += (_, _) => Sync();
                // Debounced: filter once typing pauses instead of on every keystroke
                var debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
                debounce.Tick += (_, _) => { debounce.Stop(); Filter(); };
                search.TextChanged += (_, _) => { debounce.Stop(); debounce.Start(); };
                selectAll.Click += (_, _) => {
                    bool on = selectAll.IsChecked == true;
                    if (!OnApps()) {
                        foreach (var i in Shown(Simple()).ToList()) i.IsSelected = on;
                    }
                    else if (on) appsList.SelectAll();             // only the rows in the current ItemsSource
                    else appsList.SelectedItems.Clear();           // SelectionChanged removes them from selectedApps
                };
                selectAll.Content = Loc.T("EditDlgSelectAll");
                addButton.Content = Loc.T("EditDlgAdd");
                search.PlaceholderText = Loc.T("EditDlgSearch");
                browseButton.Content = Loc.T("EditDlgBrowse");
                filesItem.Text = Loc.T("EditDlgFiles");
                foldersItem.Text = Loc.T("EditDlgFolder");
                appsTab.Text = Loc.T("EditDlgTabApps");
                groupsTab.Text = Loc.T("EditDlgTabGroups");
                placesTab.Text = Loc.T("EditDlgTabPlaces");
                empty.Text = Loc.T("EditDlgLoading");
                ((ComboBoxItem)category.Items[0]).Content = Loc.T("EditDlgCatAll");
                ((ComboBoxItem)placeCategory.Items[0]).Content = Loc.T("EditDlgCatAll");
                ((ComboBoxItem)placeCategory.Items[1]).Content = Loc.T("EditDlgFolder");
                ((ComboBoxItem)placeCategory.Items[2]).Content = Loc.T("EditDlgPlace");
                addButton.Click += (_, _) => Close("add");
                filesItem.Click += (_, _) => Close("files");
                foldersItem.Click += (_, _) => Close("folders");

                async Task PopulateAsync() {
                    try {
                        void AddRows(IEnumerable<AppEntry> entries) {
                            foreach (var a in entries)
                                allApps.Add(new AppRow {
                                    Name = a.Name,
                                    Path = a.Path,
                                    Aumid = a.Aumid,
                                    Source = a.Source,
                                    SearchText = a.Name + " " + a.Source + " " + (a.Path != null ? Path.GetFileName(a.Path) : "")
                                });
                        }

                        // 1) local apps first
                        var local = await GetLocalAppsCachedAsync();
                        AddRows(local);
                        foreach (var src in new[] { "App", "Control Panel" }.Where(s => local.Any(a => a.Source == s)))
                            category.Items.Add(new ComboBoxItem { Content = src == "App" ? Loc.T("EditDlgCatPrograms") : Loc.T("EditDlgCatControlPanel"), Tag = src });
                        Filter();

                        // 2) Store apps
                        var store = await GetStoreAppsCachedAsync();
                        var seenStore = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        AddRows(store.Where(s => seenStore.Add(s.Id)).Select(s => new AppEntry(s.Name, null, s.Id, "Store app")));
                        allApps.Sort((x, y) => string.Compare(x.Name, y.Name, StringComparison.CurrentCultureIgnoreCase));
                        if (store.Count > 0)
                            category.Items.Add(new ComboBoxItem { Content = Loc.T("EditDlgCatStoreApps"), Tag = "Store app" });
                        loading = false;
                        Filter();
                        _ = ShowInGroupCountsAsync(allApps.ToList(), ExeFiles.Select(f => f.FilePath).ToList());

                        // 3) Places
                        var places = await Task.Run(ShellPlaces.Load);
                        foreach (var pl in places) {
                            ShellPlaces.Resolve(pl);   // UI thread: shell parsing wants STA
                            var row = BuildRow(out var icon, pl.Name, pl.FolderPath != null ? Loc.T("EditDlgFolder") : Loc.T("EditDlgPlace"));
                            var item = new ListViewItem { Content = row, Tag = pl };
                            placesList.Items.Add(item);
                            placeRows.Add((pl.Name, item));
                            _ = LoadPlaceIconAsync(icon, pl);
                        }

                        // 4) Groups
                        var groups = await LoadGroupPicksAsync();
                        foreach (var g in groups) {
                            var row = BuildRow(out var icon, g.Name, Loc.T("EditDlgGroup"));
                            var item = new ListViewItem { Content = row, Tag = g };
                            groupsList.Items.Add(item);
                            groupRows.Add((g.Name, item));
                            if (!string.IsNullOrEmpty(g.Icon) && File.Exists(g.Icon))
                                icon.Source = new BitmapImage(new Uri(g.Icon)) { DecodePixelWidth = 48 };
                        }
                        Sync();
                    }
                    catch (Exception ex) { Debug.WriteLine($"AddItems populate: {ex.Message}"); loading = false; Sync(); }
                }

                _ = PopulateAsync();
                Sync();
                await AppGroup.CustomDialog.ShowAsync(this.XamlRoot, Loc.T("EditDlgAddItemsTitle"), body, null, null, card: false, width: 520);
                debounce.Stop();

                // start a refresh for the next open, whatever button closed the dialog
                _storeAppsTask = null; _localAppsTask = null; _aumidMapTask = null;
                _ = GetStoreAppsCachedAsync(); _ = GetLocalAppsCachedAsync();

                if (action == "") return;  // closed with the X

                var pickedApps = allApps.Where(selectedApps.Contains)   // list order, not hash order
                                        .Select(r => new AppEntry(r.Name, r.Path, r.Aumid, r.Source)).ToList();
                var pickedPlaces = placesList.SelectedItems.OfType<ListViewItem>().Select(i => i.Tag).OfType<ShellPlaces.Place>().ToList();
                var pickedGroups = groupsList.SelectedItems.OfType<ListViewItem>().Select(i => i.Tag).OfType<GroupPick>().ToList();

                var map = await GetAumidMapAsync();   // usually already finished, so this is instant

                var jobs = new List<(string Path, string? Title)>();
                foreach (var a in pickedApps) {
                    string? path = a.Path;
                    if (path == null && a.Aumid != null) {
                        if (!map.TryGetValue(a.Aumid, out path) || !File.Exists(path)) {
                            string aumid = a.Aumid, name = a.Name;
                            path = await Task.Run(() => ShellInterop.CreateAppsFolderShortcut(aumid, name));
                        }
                    }
                    if (path != null)
                        jobs.Add((path, a.Source == "Control Panel" ? a.Name : null));
                }

                // Icons: up to 4 at a time. WhenAll keeps the original order.
                using var gate = new SemaphoreSlim(4);
                var models = await Task.WhenAll(jobs.Select(async j => {
                    await gate.WaitAsync();
                    try { return await Task.Run(() => PrepareItemAsync(j.Path, j.Title, null, null)); }
                    finally { gate.Release(); }
                }));
                ExeListView.ItemsSource = null;   // detach: no row is built per Add
                _bulkAdding = true;
                try {
                    var have = new HashSet<string>(ExeFiles.Select(f => f.FilePath), StringComparer.OrdinalIgnoreCase);
                    foreach (var m in models) {
                        if (m == null) continue;
                        if (!have.Add(m.FilePath)) {
                            string? copy = MakeUniqueCopy(m.FilePath);
                            var c = copy == null ? null : await PrepareItemAsync(copy, m.Tooltip, null, null);
                            if (c == null || !have.Add(c.FilePath)) continue;
                            ExeFiles.Add(c);
                            continue;
                        }
                        ExeFiles.Add(m);
                    }
                }
                finally { _bulkAdding = false; }
                UpdateEmptyState();
                UpdateSingleFolderInfo();
                RefreshListViewState();   // sets ItemsSource again
                foreach (var g in pickedGroups) {
                    string icon = !string.IsNullOrEmpty(g.Icon) && File.Exists(g.Icon)
                        ? g.Icon
                        : await IconCache.GetIconPathAsync(g.LnkPath);
                    ExeFiles.Add(new ExeFileModel {
                        FileName = Path.GetFileName(g.LnkPath),
                        Icon = icon,
                        FilePath = g.LnkPath,
                        IconPath = icon,
                        Tooltip = "",
                        Args = ""
                    });
                }
                if (pickedGroups.Count > 0) RefreshListViewState();

                var failedPlaces = new List<string>();
                foreach (var pl in pickedPlaces) {
                    // known folders are real directories (added like Browse > Folder); virtual places get a shortcut to the shell item
                    string? target = pl.FolderPath ?? ShellPlaces.EnsureShortcut(pl);
                    if (target == null) { failedPlaces.Add(pl.Name); continue; }
                    string? png = await ShellPlaces.EnsureIconAsync(pl);
                    // "AppData" is the Roaming directory, "Start Menu" is Programs...: keep our name as the title when they differ
                    string? title = pl.FolderPath != null && !string.Equals(new DirectoryInfo(pl.FolderPath).Name, pl.Name, StringComparison.OrdinalIgnoreCase)
                        ? pl.Name : null;
                    if (!await AddItemCoreAsync(target, title, null, png) && !ExeFiles.Any(f => string.Equals(f.FilePath, target, StringComparison.OrdinalIgnoreCase)))
                        failedPlaces.Add(pl.Name);
                }
                if (failedPlaces.Count > 0)
                    await ShowDialog(Loc.T("EditDlgAddItemsTitle"), Loc.T("EditDlgCouldntAdd", string.Join(", ", failedPlaces)));

                if (action == "files") {
                    foreach (string p in MultiFolderPicker.PickFiles(_owner.Hwnd))
                        await AddExternalItemAsync(p, null, null);
                }
                else if (action == "folders") {
                    foreach (string p in MultiFolderPicker.Pick(_owner.Hwnd))
                        await AddExternalItemAsync(p, null, null);
                }

                _storeAppsTask = null; _localAppsTask = null; _aumidMapTask = null;
                _ = GetStoreAppsCachedAsync(); _ = GetLocalAppsCachedAsync(); _ = GetAumidMapAsync();
            }
            catch (Exception ex) {
                await ShowDialog(Loc.T("DialogError"), Loc.T("BackupErrorOccurred", ex.Message));
            }
        }

        // Entries are matched by what they open (target + the shortcut's own arguments), so copies such as
        // "Chrome (2).lnk", a plain chrome.exe and browser web apps are each counted correctly.
        private static async Task ShowInGroupCountsAsync(List<AppRow> rows, List<string> inGroup) {
            if (inGroup.Count == 0) return;
            try {
                var map = await GetAumidMapAsync();
                var counts = await Task.Run(() => {
                    var shell = new WshShell();
                    string Key(string path) {
                        if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && File.Exists(path)) {
                            try {
                                var link = (IWshShortcut)shell.CreateShortcut(path);
                                if (!string.IsNullOrEmpty(link.TargetPath)) return link.TargetPath + "|" + link.Arguments;
                            }
                            catch (Exception ex) { Debug.WriteLine($"AddItems count '{path}': {ex.Message}"); }
                            // no readable target: fall back to the name, without the " (2)" of a copy
                            return Regex.Replace(Path.GetFileName(path), @" \(\d+\)(?=\.lnk$)", "");
                        }
                        return path + "|";
                    }

                    var have = inGroup.GroupBy(Key, StringComparer.OrdinalIgnoreCase)
                                      .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
                    string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

                    return rows.Select(r => {
                        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        if (r.Path != null) keys.Add(Key(r.Path));
                        if (r.Aumid != null) {
                            keys.Add(explorer + "|shell:AppsFolder\\" + r.Aumid);
                            if (map.TryGetValue(r.Aumid, out var lnk)) keys.Add(Key(lnk));
                        }
                        return keys.Sum(k => have.TryGetValue(k, out int n) ? n : 0);
                    }).ToList();
                });
                for (int i = 0; i < rows.Count; i++)
                    if (counts[i] > 0) rows[i].Badge = "×" + counts[i];
            }
            catch (Exception ex) { Debug.WriteLine($"AddItems counts: {ex.Message}"); }
        }

        // One row: icon, name, small source label
        private static FrameworkElement BuildRow(out Image icon, string title, string subtitle) {
            icon = new Image { Width = 25, Height = 25, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = title, TextTrimming = TextTrimming.CharacterEllipsis });
            text.Children.Add(new TextBlock { Text = subtitle, FontSize = 10, Opacity = 0.7 });
            var row = new StackPanel { Orientation = Orientation.Horizontal, Padding = new Thickness(0, 12, 0, 12) };
            row.Children.Add(icon);
            row.Children.Add(text);
            return row;
        }

        private static readonly ConcurrentDictionary<string, string?> RowIconCache = new(StringComparer.OrdinalIgnoreCase);
        private static readonly SemaphoreSlim IconGate = new(1);


        private static async Task LoadPlaceIconAsync(Image target, ShellPlaces.Place p) {
            try {
                byte[]? png;
                await IconGate.WaitAsync();
                try { png = await Task.Run(() => IconHelper.ExtractRowIconPng(p.Parsing ?? ShellPlaces.ExplorerExe, 48)); }
                finally { IconGate.Release(); }

                if (png == null) return;
                var bmp = new BitmapImage { DecodePixelWidth = 48 };
                using var ms = new MemoryStream(png);
                await bmp.SetSourceAsync(ms.AsRandomAccessStream());
                target.Source = bmp;
            }
            catch (Exception ex) { Debug.WriteLine($"AddItems place icon: {ex.Message}"); }
        }
        private static readonly string RowIconDir = Path.Combine(AppPaths.BaseDataPath, "RowIcons");

        private static async Task LoadRowIconAsync(AppRow a) {
            try {
                string key = a.Aumid ?? a.Path!;
                string cacheFile = Path.Combine(RowIconDir,
                    Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(key))) + ".png");

                byte[]? png = null;
                if (File.Exists(cacheFile)) {
                    png = await File.ReadAllBytesAsync(cacheFile);       // fast path: already extracted once
                }
                else {
                    string parsing = a.Path ?? ("shell:AppsFolder\\" + a.Aumid);
                    await IconGate.WaitAsync();
                    try {
                        png = await Task.Run(() =>
                            a.Source == "Control Panel"
                                ? IconHelper.ExtractResourceIconPng(a.Path!)
                                    ?? IconHelper.ExtractResourceIconPng(Path.Combine(Environment.SystemDirectory, "control.exe"))
                                : IconHelper.ExtractRowIconPng(parsing, 48));
                    }
                    finally { IconGate.Release(); }

                    if (png != null && png.Length > 800) {   // a nearly empty icon PNG is very small: don't keep it
                        try {
                            Directory.CreateDirectory(RowIconDir);
                            await File.WriteAllBytesAsync(cacheFile, png);
                        }
                        catch (Exception ex) { Debug.WriteLine($"Icon cache write: {ex.Message}"); }
                    }
                }

                if (png == null) return;
                var bmp = new BitmapImage { DecodePixelWidth = 48 };
                using var ms = new MemoryStream(png);
                await bmp.SetSourceAsync(ms.AsRandomAccessStream());
                a.Icon = bmp;
            }
            catch (Exception ex) { Debug.WriteLine($"AddItems icon: {ex.Message}"); }
        }
        //private static async Task LoadRowIconAsync(AppRow a) {
        //    try {
        //        string parsing = a.Path ?? ("shell:AppsFolder\\" + a.Aumid);
        //        byte[]? png;
        //        await IconGate.WaitAsync();
        //        try {
        //            png = await Task.Run(() =>
        //                a.Source == "Control Panel"
        //                    ? IconHelper.ExtractResourceIconPng(a.Path!)
        //                        ?? IconHelper.ExtractResourceIconPng(Path.Combine(Environment.SystemDirectory, "control.exe"))
        //                    : IconHelper.ExtractRowIconPng(parsing, 48));
        //        }
        //        finally { IconGate.Release(); }

        //        if (png == null) return;
        //        var bmp = new BitmapImage { DecodePixelWidth = 25 };
        //        using var ms = new MemoryStream(png);
        //        await bmp.SetSourceAsync(ms.AsRandomAccessStream());
        //        a.Icon = bmp;
        //    }
        //    catch (Exception ex) { Debug.WriteLine($"AddItems icon: {ex.Message}"); }
        //}
        //// Moved out of the old AddGroupClick
        private async Task<List<GroupPick>> LoadGroupPicksAsync() {
            var existing = ExeFiles.Select(f => f.FilePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var picks = new List<GroupPick>();

            string json = JsonConfigHelper.GetDefaultConfigPath();
            if (File.Exists(json)) {
                var root = JsonNode.Parse(await File.ReadAllTextAsync(json))?.AsObject();
                foreach (var kvp in root ?? new JsonObject()) {
                    if (!int.TryParse(kvp.Key, out int id) || id == GroupId) continue;   // skip itself

                    string name = kvp.Value?["groupName"]?.GetValue<string>();
                    if (string.IsNullOrEmpty(name)) continue;

                    string lnk = Path.Combine(AppPaths.BaseDataPath, "Groups", name, $"{name}.lnk");
                    if (!File.Exists(lnk) || existing.Contains(lnk)) continue;           // missing or already added

                    picks.Add(new GroupPick {
                        Name = name,
                        LnkPath = lnk,
                        Icon = IconHelper.FindOrigIcon(kvp.Value?["groupIcon"]?.GetValue<string>())
                    });
                }
            }
            return picks;
        }

        // Desktop apps (Start Menu shortcuts), Store apps, and System32 .cpl files in one list
        // Fast part: Start Menu shortcuts + .cpl files
        private static Task<List<AppEntry>> LoadLocalAppEntriesAsync() => Task.Run(() => {
            var list = new List<AppEntry>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var dir in new[] {
        Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
        Environment.GetFolderPath(Environment.SpecialFolder.Programs) }) {
                if (!Directory.Exists(dir)) continue;
                try {
                    foreach (string f in Directory.EnumerateFiles(dir, "*.lnk", SearchOption.AllDirectories)) {
                        string name = Path.GetFileNameWithoutExtension(f);
                        if (seen.Add("app|" + name)) list.Add(new AppEntry(name, f, null, "App"));
                    }
                }
                catch (Exception ex) { Debug.WriteLine($"AddItems start menu '{dir}': {ex.Message}"); }
            }

            try {
                foreach (string f in Directory.EnumerateFiles(Environment.SystemDirectory, "*.cpl")) {
                    string d = "";
                    try { d = FileVersionInfo.GetVersionInfo(f).FileDescription ?? ""; } catch { }
                    if (string.IsNullOrWhiteSpace(d)) d = Path.GetFileNameWithoutExtension(f);
                    list.Add(new AppEntry(d.Trim(), f, null, "Control Panel"));
                }
            }
            catch (Exception ex) { Debug.WriteLine($"AddItems cpl: {ex.Message}"); }

            return list.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        });

        // Slow part: started once and cached, so it can run before the dialog is opened
        private static Task<List<(string Name, string Id)>>? _storeAppsTask;
        private static Task<List<(string Name, string Id)>> GetStoreAppsCachedAsync() =>
            _storeAppsTask ??= AppsFolder.GetStoreAppsAsync();


        private static Task<List<AppEntry>>? _localAppsTask;
        private static Task<List<AppEntry>> GetLocalAppsCachedAsync() =>
            _localAppsTask ??= LoadLocalAppEntriesAsync();

        private static Task<Dictionary<string, string>>? _aumidMapTask;
        private static Task<Dictionary<string, string>> GetAumidMapAsync() =>
            _aumidMapTask ??= Task.Run(BuildAumidShortcutMap);

        private static Dictionary<string, string> BuildAumidShortcutMap() {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var dir in new[] {
        Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
        Environment.GetFolderPath(Environment.SpecialFolder.Programs) }) {
                if (!Directory.Exists(dir)) continue;
                foreach (var lnkPath in Directory.EnumerateFiles(dir, "*.lnk", SearchOption.AllDirectories)) {
                    try {
                        var shellLink = (ShellInterop.IShellLinkW)new ShellInterop.CShellLink();
                        ((ShellInterop.IPersistFile)shellLink).Load(lnkPath, 0);
                        shellLink.GetIDList(out IntPtr pidl);
                        if (pidl == IntPtr.Zero) continue;
                        try {
                            Guid iid = ShellInterop.IID_IShellItem2;
                            if (ShellInterop.SHCreateItemFromIDList(pidl, ref iid, out ShellInterop.IShellItem2 item) != 0 || item == null) continue;
                            var key = ShellInterop.PKEY_AppUserModel_ID;
                            if (item.GetString(ref key, out IntPtr p) != 0 || p == IntPtr.Zero) continue;
                            string id = Marshal.PtrToStringUni(p);
                            Marshal.FreeCoTaskMem(p);
                            map.TryAdd(id, lnkPath);
                        }
                        finally { ShellInterop.CoTaskMemFree(pidl); }
                    }
                    catch { }
                }
            }
            return map;
        }
        // Store apps are the Get-StartApps entries whose id looks like PackageFamily!App
        private static List<(string Name, string Id)> GetStoreApps() {
            var result = new List<(string, string)>();
            try {
                var psi = new ProcessStartInfo("powershell.exe",
                    "-NoProfile -NonInteractive -Command \"[Console]::OutputEncoding=[Text.Encoding]::UTF8; " +
                    "Get-StartApps | Where-Object { $_.AppID -like '*!*' } | ForEach-Object { $_.Name + '|' + $_.AppID }\"") {
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.UTF8
                };
                using var p = Process.Start(psi);
                if (p == null) return result;

                var readTask = p.StandardOutput.ReadToEndAsync();
                if (!p.WaitForExit(15000)) { try { p.Kill(); } catch { } return result; }
                string output = readTask.GetAwaiter().GetResult();

                foreach (string line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries)) {
                    string l = line.Trim();
                    int bar = l.LastIndexOf('|');
                    if (bar > 0 && bar < l.Length - 1) result.Add((l[..bar], l[(bar + 1)..]));
                }
            }
            catch (Exception ex) { Debug.WriteLine($"AddItems store apps: {ex.Message}"); }
            return result;
        }
        private void EmptyAdd_Click(object sender, RoutedEventArgs e) => AddItemsClick(sender, e);
        private void GroupHeader_Toggled(object sender, RoutedEventArgs e) {
            HeaderPositionComboBox.IsEnabled = GroupHeader.IsOn;
            HeaderPositionPanel.Opacity = GroupHeader.IsOn ? 1.0 : 0.5;
            ShowEditButtonSwitch.IsEnabled = GroupHeader.IsOn;
            ShowEditButtonPanel.Opacity = GroupHeader.IsOn ? 1.0 : 0.5;
            EnforceLayoutConstraints();
            UpdateSearchOptions();
            UpdateCustomizePreview();
        }

        private void SearchOption_Toggled(object sender, RoutedEventArgs e) => UpdateCustomizePreview();

        // The search button lives in the header
        private void UpdateSearchOptions() {
            bool header = GroupHeader.IsEnabled && GroupHeader.IsOn;
            ShowSearchButtonSwitch.IsEnabled = header;
            ShowSearchButtonPanel.Opacity = header ? 1.0 : 0.5;
        }

        private void ShowEditButtonSwitch_Toggled(object sender, RoutedEventArgs e) => UpdateCustomizePreview();

        private void ShowLabels_Toggled(object sender, RoutedEventArgs e) {
            bool on = ShowLabels.IsOn;
            LabelSizePanel.Opacity = on ? 1.0 : 0.5;
            LabelSizeComboBox.IsEnabled = on;
            LabelPositionPanel.Opacity = on ? 1.0 : 0.5;
            LabelPositionComboBox.IsEnabled = on;
            UpdateCustomizePreview();
        }

        private void InitializeLabelSizeComboBox() {
            LabelSizeComboBox.Items.Clear();
            foreach (int size in new[] { 8, 9, 10, 11, 12, 14 })
                LabelSizeComboBox.Items.Add(size.ToString());
            LabelSizeComboBox.SelectedItem = DEFAULT_LABEL_SIZE.ToString();
        }

        private void InitializeLabelPositionComboBox() {
            LabelPositionComboBox.Items.Clear();
            LabelPositionComboBox.Items.Add(new ComboBoxItem { Content = Loc.T("EditComboLabelRight"), Tag = "Right" });
            LabelPositionComboBox.Items.Add(new ComboBoxItem { Content = Loc.T("EditComboLabelBottom"), Tag = "Bottom" });
            SelectByTag(LabelPositionComboBox, DEFAULT_LABEL_POSITION);
        }

        private async Task LoadGroupDataAsync(int groupId) {
            // prevent concurrent loads from stacking up
            if (_isLoadingData) return;
            _isLoadingData = true;

            try {
                await Task.Run(async () => {
                    string jsonFilePath = JsonConfigHelper.GetDefaultConfigPath();
                    if (!File.Exists(jsonFilePath)) {
                        ResetUIToDefaults();
                        return;
                    }

                    string jsonContent = await File.ReadAllTextAsync(jsonFilePath);
                    JsonNode jsonObject = JsonNode.Parse(jsonContent) ?? new JsonObject();

                    if (jsonObject.AsObject().TryGetPropertyValue(groupId.ToString(), out JsonNode groupNode)) {
                        string gName = groupNode["groupName"]?.GetValue<string>();
                        int groupCol = groupNode["groupCol"]?.GetValue<int>() ?? 0;
                        bool showOnTray = groupNode["showOnTray"]?.GetValue<bool>() ?? false;

                        string groupIcon = IconHelper.FindOrigIcon(groupNode["groupIcon"]?.GetValue<string>());
                        bool groupHeader = groupNode["groupHeader"]?.GetValue<bool>() ?? false;
                        bool showLabels = groupNode["showLabels"]?.GetValue<bool>() ?? false;
                        int labelSize = groupNode["labelSize"]?.GetValue<int>() ?? DEFAULT_LABEL_SIZE;
                        string labelPosition = groupNode["labelPosition"]?.GetValue<string>() ?? DEFAULT_LABEL_POSITION;
                        JsonObject paths = groupNode["path"]?.AsObject();
                        string headerPosition = groupNode["headerPosition"]?.GetValue<string>() ?? "Top";
                        string layout = groupNode["layout"]?.GetValue<string>() ?? "Default";
                        string sortMode = groupNode["sortMode"]?.GetValue<string>() ?? DEFAULT_SORT_MODE;
                        string iconSize = groupNode["iconSize"]?.GetValue<string>() ?? "Normal";
                        bool openDirectly = groupNode["openDirectly"]?.GetValue<bool>() ?? true;
                        bool showTooltips = groupNode["showTooltips"]?.GetValue<bool>() ?? true;
                        bool showEditButton = groupNode["showEditButton"]?.GetValue<bool>() ?? true;
                        string searchPosition = groupNode["searchPosition"]?.GetValue<string>();
                        bool showSearchButton = groupNode["showSearchButton"]?.GetValue<bool>() ?? true;
                        // guard File.Copy — only copy if the icon file actually exists
                        string resolvedTempIcon = null;
                        if (!string.IsNullOrEmpty(groupIcon) && File.Exists(groupIcon)) {
                            string tempSubfolderPath = Path.Combine(Path.GetTempPath(), "AppGroup");
                            Directory.CreateDirectory(tempSubfolderPath);
                            string uniqueFolderName = new DirectoryInfo(Path.GetDirectoryName(groupIcon)).Name;
                            string uniqueFolderPath = Path.Combine(tempSubfolderPath, uniqueFolderName);
                            Directory.CreateDirectory(uniqueFolderPath);
                            resolvedTempIcon = Path.Combine(uniqueFolderPath, Path.GetFileName(groupIcon));
                            File.Copy(groupIcon, resolvedTempIcon, overwrite: true);
                        }

                        DispatcherQueue.TryEnqueue(() => {
                            // assign to the field so OnNavigatedFrom can clean it up
                            tempIcon = resolvedTempIcon;
                            groupName = gName;

                            _legacyShowOnTray = showOnTray;   // kept as-is in groups.json; the TrayIcon extension owns it now
                            LoadExtensionValues(groupId);
                            GroupHeader.IsOn = groupHeader;
                            if (!string.IsNullOrEmpty(gName))
                                GroupNameTextBox.Text = gName;

                            InitializeLabelSizeComboBox();
                            InitializeLabelPositionComboBox();
                            ShowLabels.IsOn = showLabels;
                            LabelSizeComboBox.SelectedItem = labelSize.ToString();
                            SelectByTag(LabelPositionComboBox, labelPosition);

                            LabelSizePanel.Opacity = showLabels ? 1.0 : 0.5;
                            LabelSizeComboBox.IsEnabled = showLabels;
                            LabelPositionPanel.Opacity = showLabels ? 1.0 : 0.5;
                            LabelPositionComboBox.IsEnabled = showLabels;

                            HeaderPositionComboBox.SelectedItem = HeaderPositionComboBox.Items
                                .OfType<ComboBoxItem>()
                                .FirstOrDefault(i => (i.Tag as string) == headerPosition);

                            LayoutComboBox.SelectedItem = LayoutComboBox.Items
                                .OfType<ComboBoxItem>()
                                .FirstOrDefault(i => (i.Tag as string) == layout);

                            SortModeComboBox.SelectedItem = SortModeComboBox.Items
.OfType<ComboBoxItem>()
.FirstOrDefault(i => (i.Tag as string) == sortMode);
                            SelectIconSize(iconSize);
                            OpenDirectlySwitch.IsOn = openDirectly;
                            ShowTooltipsSwitch.IsOn = showTooltips;
                            ShowEditButtonSwitch.IsOn = showEditButton;
                            // unset (or the old "Header" value): same side as the header
                            SelectByTag(SearchPositionComboBox, searchPosition is "Top" or "Bottom" ? searchPosition : headerPosition);
                            ShowSearchButtonSwitch.IsOn = showSearchButton;
                            UpdateSearchOptions();
                            // clear ExeFiles before adding on reload to avoid accumulation
                            ExeFiles.Clear();
                        });

                        if (paths != null) {
                            groupCol = JsonConfigHelper.ResolveColumns(groupCol, paths.Count);
                            DispatcherQueue.TryEnqueue(() => {
                                _pendingColumns = groupCol.ToString();   // applied by UpdateSingleFolderInfo once the items are in
                                GroupColComboBox.Items.Clear();
                                for (int i = 1; i <= paths.Count; i++)
                                    GroupColComboBox.Items.Add(i.ToString());
                                GroupColComboBox.SelectedItem = groupCol.ToString();
                            });
                        }

                        if (!string.IsNullOrEmpty(resolvedTempIcon)) {
                            DispatcherQueue.TryEnqueue(() => {
                                selectedIconPath = resolvedTempIcon;
                                IconPreviewImage.Source = new BitmapImage(new Uri(resolvedTempIcon));
                                IconPreviewBorder.Visibility = Visibility.Visible;
                                ApplicationCount.Text = paths != null ? ItemCountText(paths.Count) : "";
                            });
                        }


                        if (paths != null) {
                            foreach (var path in paths) {
                                string filePath = path.Key;

                                if (string.IsNullOrEmpty(filePath) || (!File.Exists(filePath) && !Directory.Exists(filePath))) continue;
                                string icon = null;
                                if (path.Value.AsObject().TryGetPropertyValue("icon", out JsonNode? iconNode)
                                    && iconNode != null
                                    && !string.IsNullOrEmpty(iconNode.GetValue<string>()))
                                    icon = iconNode.GetValue<string>();

                                // Mirror PopupWindow.LoadIconAsync: fall back to extracting icon from the file itself
                                if (string.IsNullOrWhiteSpace(icon) || !File.Exists(icon)) {
                                    if (Directory.Exists(filePath))
                                        icon = await IconCache.GetFolderIconPathAsync(filePath);
                                    else if (filePath.EndsWith(".url", StringComparison.OrdinalIgnoreCase))
                                        icon = await IconHelper.GetUrlFileIconAsync(filePath);
                                    else
                                        icon = await IconCache.GetIconPathAsync(filePath);
                                }

                                await Task.Delay(10);

                                DispatcherQueue.TryEnqueue(() => {
                                    ExeFiles.Add(new ExeFileModel {
                                        FileName = Path.GetFileName(filePath),
                                        Icon = icon,
                                        FilePath = filePath,
                                        Tooltip = path.Value["tooltip"]?.GetValue<string>(),
                                        Args = path.Value["args"]?.GetValue<string>(),
                                        IconPath = icon
                                    });
                                });
                            }

                            DispatcherQueue.TryEnqueue(() => {
                                // Reset first: the page is reused, and filling the combo below raises IconGridComboBox_SelectionChanged,
                                // which redraws the icon whenever regularIcon is false
                                regularIcon = true;
                                _itemIcon = false;

                                IconGridComboBox.Items.Clear();
                                IconGridComboBox.Items.Add("2");
                                if (ExeFiles.Count >= 9)
                                    IconGridComboBox.Items.Add("3");
                                IconGridComboBox.SelectedItem = "2";

                                // Save names the icon "<group>_grid", "<group>_grid3", "<group>_item" or "<group>_regular".
                                // Decide by that suffix only: Contains("grid") also matched group or folder names with "grid" in them.
                                string iconName = Path.GetFileNameWithoutExtension(groupIcon ?? "");
                                bool grid3 = iconName.EndsWith("_grid3", StringComparison.OrdinalIgnoreCase);
                                bool isGrid = grid3 || iconName.EndsWith("_grid", StringComparison.OrdinalIgnoreCase);

                                if (isGrid) IconGridComboBox.SelectedItem = grid3 ? "3" : "2";   // regularIcon is still true: no redraw
                                regularIcon = !isGrid;
                                _itemIcon = regularIcon && iconName.EndsWith("_item", StringComparison.OrdinalIgnoreCase);
                                IconGridComboBox.Visibility = isGrid ? Visibility.Visible : Visibility.Collapsed;

                                ApplyExeListDisplay();
                            });
                        }
                    }
                    else {
                        ResetUIToDefaults();
                    }
                });
            }
            finally {
                _isLoadingData = false;
                DispatcherQueue.TryEnqueue(() => { UpdateEmptyState(); UpdateSingleFolderInfo(); });
            }
        }

        private void ResetUIToDefaults() {
            DispatcherQueue.TryEnqueue(() => {
                regularIcon = true;   // the page is reused by ReloadAsync; don't carry grid mode over from the previous group
                _itemIcon = false;
                groupName = "";
                GroupHeader.IsOn = false;
                GroupNameTextBox.Text = string.Empty;
                GroupColComboBox.Items.Clear();
                _pendingColumns = null;
                selectedIconPath = string.Empty;
                OpenDirectlySwitch.IsOn = true;
                ShowTooltipsSwitch.IsOn = true;
                ShowEditButtonSwitch.IsOn = true;
                ShowSearchButtonSwitch.IsOn = true;
                PreviewSearchSwitch.IsOn = false;
                SelectByTag(SearchPositionComboBox, "Bottom");
                UpdateSearchOptions();
                IconPreviewImage.Source = new BitmapImage(new Uri("ms-appx:///default_preview.png"));
                ApplicationCount.Text = string.Empty;
                ExeFiles.Clear();
                SortModeComboBox.SelectedItem = SortModeComboBox.Items
        .OfType<ComboBoxItem>()
        .FirstOrDefault(i => (i.Tag as string) == DEFAULT_SORT_MODE);

                ApplyExeListDisplay();
                SelectIconSize("Normal");
                IconGridComboBox.Items.Clear();
                IconGridComboBox.Visibility = Visibility.Collapsed;

                InitializeLabelSizeComboBox();
                InitializeLabelPositionComboBox();

                ShowLabels.IsOn = false;
                _legacyShowOnTray = false;
                LoadExtensionValues(-1);
                LabelSizePanel.Opacity = 0.5;
                LabelSizeComboBox.IsEnabled = false;
                LabelPositionPanel.Opacity = 0.5;
                LabelPositionComboBox.IsEnabled = false;
            });
        }

        private async void CreateGridIcon() {
            var selectedItem = IconGridComboBox.SelectedItem;
            if (selectedItem != null && int.TryParse(selectedItem.ToString(), out int selectedSize)) {
                var selectedItems = GetDisplayOrderedExeFiles().Take(selectedSize * selectedSize).ToList();   // was: ExeFiles.Take(...)

                //var selectedItems = ExeFiles.Take(selectedSize * selectedSize).ToList();
                try {
                    IconHelper iconHelper = new IconHelper();
                    selectedIconPath = await iconHelper.CreateGridIconAsync(
                        selectedItems, selectedSize, IconPreviewImage, IconPreviewBorder);
                }
                catch (Exception ex) {
                    ShowErrorDialog(Loc.T("EditDlgGridIconError"), ex.Message);
                    Debug.WriteLine($"Grid icon creation error: {ex.Message}");
                }
            }
            else {
                ShowErrorDialog(Loc.T("EditDlgInvalidGrid"), Loc.T("EditDlgInvalidGridBody"));
            }
        }

        private void IconGridComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e) {
            if (_updatingCombos) return;
            if (IconGridComboBox.SelectedItem != null && !regularIcon)
                CreateGridIcon();
        }

        private const string IconChoiceXaml = @"
<StackPanel xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
            xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' Spacing='4'>
    <Button x:Name='RegularBtn' BorderThickness='1' BorderBrush='{ThemeResource CardStrokeColorDefaultBrush}'
            Padding='5' HorizontalAlignment='Stretch' HorizontalContentAlignment='Left'>
        <StackPanel Spacing='20' Padding='10' Orientation='Horizontal'>
            <FontIcon Glyph='&#xe91b;' FontSize='25'/>
            <StackPanel>
                <TextBlock x:Name='RegularTitle' FontSize='16' FontWeight='SemiBold'/>
                <TextBlock x:Name='RegularDesc' FontSize='13'/>
            </StackPanel>
        </StackPanel>
    </Button>
    <Button x:Name='GridBtn' BorderThickness='1' BorderBrush='{ThemeResource CardStrokeColorDefaultBrush}'
            Padding='5' Margin='0,0,0,10' HorizontalAlignment='Stretch' HorizontalContentAlignment='Left'>
        <StackPanel Spacing='20' Padding='10' Orientation='Horizontal'>
            <FontIcon Glyph='&#xf0e2;' FontSize='25'/>
            <StackPanel>
              <TextBlock x:Name='GridTitle' FontSize='16' FontWeight='SemiBold'/>
<TextBlock x:Name='GridDesc' FontSize='13'/>
            </StackPanel>
        </StackPanel>
    </Button>
</StackPanel>";

        private async void BrowseIconButton_Click(object sender, RoutedEventArgs e) {
            var content = (StackPanel)XamlReader.Load(IconChoiceXaml);
            string choice = null;
            bool single = ExeFiles.Count == 1;
            ((TextBlock)content.FindName("RegularTitle")).Text = Loc.T("EditDlgRegularIcon");
            ((TextBlock)content.FindName("RegularDesc")).Text = Loc.T("EditDlgRegularIconDesc");
            ((TextBlock)content.FindName("GridTitle")).Text = Loc.T("EditDlgGridIcon");
            ((TextBlock)content.FindName("GridDesc")).Text = Loc.T("EditDlgGridIconDesc");

            if (single) {
                ((TextBlock)content.FindName("GridTitle")).Text = Loc.T("EditDlgItemIcon");
                ((TextBlock)content.FindName("GridDesc")).Text = Loc.T("EditDlgItemIconDesc");
            }

            foreach (var (name, value) in new[] { ("RegularBtn", "regular"), ("GridBtn", "grid") }) {
                ((Button)content.FindName(name)).Click += (s, _) => {
                    choice = value;
                    DependencyObject p = (DependencyObject)s;
                    while (p != null && p is not ContentDialog) p = VisualTreeHelper.GetParent(p);
                    (p as ContentDialog)?.Hide();
                };
            }

            await AppGroup.CustomDialog.ShowAsync(this.XamlRoot, Loc.T("EditDlgGroupIcon"), content, null, null, card: false);

            // Act after the dialog has closed so the picker doesn't open over it
            if (choice == "regular") RegularClick(null, null);
            else if (choice == "grid") {
                if (single) UseItemIcon();
                else GridClick(null, null);
            }
        }

        private async void UseItemIcon() {
            var item = ExeFiles[0];
            string icon = item.Icon;
            if (string.IsNullOrEmpty(icon) || !File.Exists(icon)) return;

            regularIcon = true;
            _itemIcon = true;
            IconGridComboBox.Visibility = Visibility.Collapsed;

            // Same render as a 1-item grid icon (256 canvas, bicubic), so the preview and saved icon match it
            string rendered = await new IconHelper().CreateGridIconAsync(
                new List<ExeFileModel> { item }, 1, IconPreviewImage, IconPreviewBorder);

            if (!string.IsNullOrEmpty(rendered)) {
                selectedIconPath = rendered;
            }
            else {   // render failed: old behavior
                selectedIconPath = icon;
                IconPreviewImage.Source = new BitmapImage(new Uri(icon));
                IconPreviewBorder.Visibility = Visibility.Visible;
            }
        }

        // Removes an element from whatever currently holds it (DialogHost, or a dialog's card from the last open).
        private static void Detach(FrameworkElement e) {
            switch (e.Parent) {
                case Panel p: p.Children.Remove(e); break;
                case Border b: b.Child = null; break;
                case ContentPresenter cp: cp.Content = null; break;
                case ContentControl cc: cc.Content = null; break;
            }
        }

        // Shows a body declared in DialogHost through CustomDialog.ShowAsync. The body keeps working through its
        // x:Name field while detached, so it is not put back: each open just detaches it from wherever it is.
        private async Task<bool> ShowBodyAsync(FrameworkElement body, string title, string cancelText, string confirmText, bool card = true, double width = 400, double maxWidth = 0) {
            Detach(body);
            try {
                return await AppGroup.CustomDialog.ShowAsync(this.XamlRoot, title, body, cancelText, confirmText, card, width: width, maxWidth: maxWidth);
            }
            finally {
                Detach(body);
            }
        }

        private void BackButton_Click(object sender, RoutedEventArgs e) => LeaveEditPage();

        // Cancel and Save both exit here: back to Home, or hide the window if it was opened only for this edit.
        private void LeaveEditPage() {
            if (_fromHome) {
                NameGrid.Opacity = 0;   // new: hide the name area before sliding back to Home
                _owner.ShowHome();
            }
            else _owner.CloseEditWindow();
        }

        private void GridClick(object sender, RoutedEventArgs e) {
            regularIcon = false;
            _itemIcon = false;
            if (ExeListView.Items.Count == 0)
                BrowseFiles();
            else {
                IconGridComboBox.Visibility = Visibility.Visible;
                CreateGridIcon();
            }
        }

        private void RegularClick(object sender, RoutedEventArgs e) {
            regularIcon = true;
            BrowseIcon();
        }

        private async void BrowseIcon() {
            try {
                FileOpenPicker openPicker = new FileOpenPicker();
                InitializeWithWindow.Initialize(openPicker, _owner.Hwnd);
                openPicker.FileTypeFilter.Add(".jpeg");
                openPicker.FileTypeFilter.Add(".jpg");
                openPicker.FileTypeFilter.Add(".exe");
                openPicker.FileTypeFilter.Add(".url");
                openPicker.FileTypeFilter.Add(".png");
                openPicker.FileTypeFilter.Add(".ico");
                StorageFile file = await openPicker.PickSingleFileAsync();

                if (file != null) {
                    _itemIcon = false;   // a picked icon is a regular icon: adding items leaves it alone
                    selectedIconPath = file.Path;
                    BitmapImage bitmapImage = new BitmapImage();
                    string iconPath;

                    if (file.FileType.Equals(".url", StringComparison.OrdinalIgnoreCase)) {
                        iconPath = await IconHelper.GetUrlFileIconAsync(file.Path);
                    }
                    else if (file.FileType == ".exe") {
                        iconPath = await IconCache.GetIconPathAsync(file.Path);
                        if (!string.IsNullOrEmpty(iconPath)) {
                            using var stream = File.OpenRead(iconPath);
                            await bitmapImage.SetSourceAsync(stream.AsRandomAccessStream());
                        }
                    }
                    else {
                        using var stream = await file.OpenReadAsync();
                        await bitmapImage.SetSourceAsync(stream);
                    }

                    IconPreviewImage.Source = bitmapImage;
                    IconPreviewBorder.Visibility = Visibility.Visible;
                    IconGridComboBox.Visibility = Visibility.Collapsed;
                }
            }
            catch (Exception ex) {
                ShowErrorDialog(Loc.T("EditDlgSelectIconError"), ex.Message);
            }
        }


        private async void BrowseFiles() {
            foreach (string p in MultiFolderPicker.PickFiles(_owner.Hwnd))
                await AddExternalItemAsync(p, null, null);
        }


        private void ExeListView_SelectionChanged(object sender, SelectionChangedEventArgs e) { }

        // Called by extensions through ElementContext.AddItemAsync . Same result as the
        // built-in Add entries: the item joins the list and is saved with Save Changes.
        internal Task<bool> AddExternalItemAsync(string path, string? tooltip, string? args) =>
            AddItemCoreAsync(path, tooltip, args, null);

        internal async Task<bool> AddItemFromExtensionAsync(string path, string? tooltip, string? args) {
            bool added = await AddItemCoreAsync(path, tooltip, args, null);
            if (!added) {   // ElementContext.AddItemAsync returns false without saying why: the Debug output does
                string why;
                try {
                    why = string.IsNullOrWhiteSpace(path) ? "blank path"
                          : !File.Exists(path) && !Directory.Exists(path) ? "path not found"
                          : "already in the group, or an error (see the lines above)";
                }
                catch (Exception ex) { why = ex.Message; }
                Debug.WriteLine($"AddExternalItem: '{path}' not added: {why}");
            }
            return added;
        }

        // iconOverride: a ready icon file (e.g. a shell place's own icon); null = work it out from the path as before
        // Builds the row (icon work included) but does not touch ExeFiles, so several can run at once
        private async Task<ExeFileModel?> PrepareItemAsync(string path, string? tooltip, string? args, string? iconOverride) {
            try {
                if (string.IsNullOrWhiteSpace(path)) return null;
                path = Path.GetFullPath(path);
                bool isDir = Directory.Exists(path);
                if (!isDir && !File.Exists(path)) return null;

                string? icon = !string.IsNullOrEmpty(iconOverride) && File.Exists(iconOverride) ? iconOverride : null;
                if (icon == null) try {
                        icon = isDir
                            ? await IconCache.GetFolderIconPathAsync(path)
                            : path.EndsWith(".url", StringComparison.OrdinalIgnoreCase)
                                ? await IconHelper.GetUrlFileIconAsync(path)
                                : await IconCache.GetIconPathAsync(path);
                    }
                    catch (Exception ex) { Debug.WriteLine($"PrepareItem icon '{path}': {ex.Message}"); }

                if (string.IsNullOrWhiteSpace(icon) || !File.Exists(icon)) {
                    try { icon = await IconCache.GetIconPathAsync(Path.Combine(Environment.SystemDirectory, "control.exe")); }
                    catch { icon = ""; }
                }

                return new ExeFileModel {
                    FileName = isDir ? new DirectoryInfo(path).Name : Path.GetFileName(path),
                    Icon = icon,
                    FilePath = path,
                    IconPath = icon,
                    Tooltip = tooltip ?? "",
                    Args = args ?? ""
                };
            }
            catch (Exception ex) {
                Debug.WriteLine($"PrepareItem '{path}': {ex.Message}");
                return null;
            }
        }

        // Same behavior as before for single adds (Browse, extensions, places)
        private async Task<bool> AddItemCoreAsync(string path, string? tooltip, string? args, string? iconOverride) {
            var model = await PrepareItemAsync(path, tooltip, args, iconOverride);
            if (model == null) return false;
            if (ExeFiles.Any(f => string.Equals(f.FilePath, model.FilePath, StringComparison.OrdinalIgnoreCase))) {
                string? copy = MakeUniqueCopy(model.FilePath);
                if (copy == null) return false;   // folder, place, group: still skipped
                model = await PrepareItemAsync(copy, tooltip, args, iconOverride);
                if (model == null) return false;
            }
            ExeFiles.Add(model);
            RefreshListViewState();
            return true;
        }
        // The same program added again: give it its own shortcut, so it has its own key (and its own args, tooltip, icon).
        // Files only: folders, places and groups keep the "skip duplicate" behavior.
        private static string? MakeUniqueCopy(string path) {
            try {
                if (!File.Exists(path) || ShellPlaces.IsPlace(path) || IsGroupShortcut(path)) return null;

                string folder = Path.Combine(AppPaths.BaseDataPath, "StartAppShortcuts");
                Directory.CreateDirectory(folder);

                string baseName = Path.GetFileNameWithoutExtension(path);
                string ext = Path.GetExtension(path);
                bool copyFile = ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase)
                             || ext.Equals(".url", StringComparison.OrdinalIgnoreCase);   // copied as is: keeps target, args and icon
                string newExt = copyFile ? ext : ".lnk";                                   // anything else gets a new shortcut

                for (int n = 2; n < 1000; n++) {
                    string name = $"{baseName} ({n})";
                    string target = Path.Combine(folder, name + newExt);

                    // taken under either extension, so "X (2).lnk" and "X (2).url" never end up side by side
                    if (File.Exists(Path.Combine(folder, name + ".lnk")) || File.Exists(Path.Combine(folder, name + ".url")))
                        continue;

                    if (copyFile) File.Copy(path, target, overwrite: false);
                    else ShellInterop.CreateFileShortcut(path, name);   // writes <name>.lnk in the same folder
                    return target;
                }
            }
            catch (Exception ex) { Debug.WriteLine($"MakeUniqueCopy '{path}': {ex.Message}"); }
            return null;
        }// Deletes "<name> (n).lnk/.url" copies in StartAppShortcuts that no group uses any more.
         // Runs after Save, so the group just saved is already in groups.json. Any doubt (unreadable json) = delete nothing.
        private static readonly Regex CopyNamePattern = new(@" \(\d+\)\.(lnk|url)$", RegexOptions.IgnoreCase);

        private static void CleanupUnusedCopies() {
            try {
                string folder = Path.Combine(AppPaths.BaseDataPath, "StartAppShortcuts");
                string json = JsonConfigHelper.GetDefaultConfigPath();
                if (!Directory.Exists(folder) || !File.Exists(json)) return;

                var root = JsonNode.Parse(File.ReadAllText(json))?.AsObject();
                if (root == null) return;

                var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var group in root) {
                    if (group.Value?["path"] is JsonObject paths)
                        foreach (var p in paths) used.Add(p.Key);
                }

                foreach (string file in Directory.EnumerateFiles(folder)) {
                    if (!CopyNamePattern.IsMatch(file) || used.Contains(file)) continue;
                    try { File.Delete(file); }
                    catch (Exception ex) { Debug.WriteLine($"Copy cleanup '{file}': {ex.Message}"); }   // in use or locked: next Save tries again
                }
            }
            catch (Exception ex) { Debug.WriteLine($"CleanupUnusedCopies: {ex.Message}"); }   // parse failed: nothing deleted
        }

        private void ExeListView_DragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args) {
            if (args.DropResult == DataPackageOperation.Move
                && IconGridComboBox.SelectedItem != null && !regularIcon)
                CreateGridIcon();
        }

        private async void CustomizeDialog_Click(object sender, RoutedEventArgs e) {
            _customizeOpen = true;
            _customizeWide = this.XamlRoot.Size.Width >= CustomizeWideMinWindow;
            ApplyCustomizeLayout(_customizeWide);
            await EnsurePreviewWallpaperAsync();   // re-check the wallpaper before showing
            _previewSized = false;
            _previewCells.Clear();
            PreviewGrid.Children.Clear();
            UpdateCustomizePreview();
            AdjustCustomizeHeight();
            this.XamlRoot.Changed += CustomizeXamlRoot_Changed;   // keep it fitting while the window is resized
            var content = CreateCustomizeContent();
            _customizeContent = content;
            AdjustCustomizeHeight();

            try {
                _wallpaperTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };

                _wallpaperTimer.Tick += async (_, _) => { try { await EnsurePreviewWallpaperAsync(); } catch { } };
                _wallpaperTimer.Start();
                await ShowBodyAsync(content, Loc.T("EditDlgCustomize"), null, null, card: false, width: _customizeWide ? CustomizeWideWidth : CustomizeNarrowWidth, maxWidth: CustomizeWideWidth);
            }
            finally {
                _wallpaperTimer?.Stop();
                _wallpaperTimer = null;
                this.XamlRoot.Changed -= CustomizeXamlRoot_Changed;
                _customizeOpen = false;
                UpdateSingleFolderInfo();   // a tab may have changed a value the row badges show: they are built again
                if (_customizeShell != null) { _customizeShell.Children.Clear(); _customizeShell = null; }   // CustomizeBody is free again
            }
        }

        private void CustomizeXamlRoot_Changed(XamlRoot sender, XamlRootChangedEventArgs args) {
            bool wide = sender.Size.Width >= CustomizeWideMinWindow;
            if (wide != _customizeWide) {
                _customizeWide = wide;
                ApplyCustomizeLayout(wide);
                AppGroup.CustomDialog.SetWidth(_customizeContent, wide ? CustomizeWideWidth : CustomizeNarrowWidth);
            }
            AdjustCustomizeHeight();
        }
        // The preview is a fixed 240; the settings list takes whatever height is left (at least 120).
        // 200 = preview margin + dialog title + panel padding + the gap ContentDialog keeps from the window edges (estimate).
        private void AdjustCustomizeHeight() {
            // Stacked: the preview takes vertical room. Side by side: it takes none.
            double preview = (!_customizeWide && PreviewPane.Visibility == Visibility.Visible)
                ? PreviewPane.MaxHeight + PreviewPane.Margin.Bottom : 0;
            double tabs = _customizeShell != null ? CustomizeTabBarHeight : 0;
            double room = this.XamlRoot.Size.Height - preview - 120 - tabs;
            CustomizeScroll.MaxHeight = Math.Max(room, 120);
            if (_customizeWide) PreviewPane.MaxHeight = Math.Max(room, 240);   // the preview may grow as tall as the options
            AdjustExtensionTabHeights(room + preview);
        }

        private async void EditItem_Click(object sender, RoutedEventArgs e) {
            if (sender is Button button && button.Tag is ExeFileModel item) {
                CurrentItem = item;
                TooltipTextBox.Text = item.Tooltip;
                TooltipTextBox.PlaceholderText = item.DisplayName;
                ArgsTextBox.Text = item.Args;

                string groupsFolder = Path.Combine(AppPaths.BaseDataPath, "Groups");
                Directory.CreateDirectory(groupsFolder);
                string gName = GroupNameTextBox.Text?.Trim();
                string groupFolder = Path.Combine(groupsFolder, gName);
                currentGroupPath = Path.Combine(groupFolder, gName);

                originalItemIconPath = await IconCache.GetIconPathAsync(item.FilePath);

                if (!string.IsNullOrEmpty(item.IconPath) && item.IconPath != originalItemIconPath) {
                    selectedItemIconPath = item.IconPath;
                    ItemIconPreview.Source = new BitmapImage(new Uri(item.IconPath));
                }
                else {
                    selectedItemIconPath = originalItemIconPath;
                    if (!string.IsNullOrEmpty(originalItemIconPath))
                        ItemIconPreview.Source = new BitmapImage(new Uri(originalItemIconPath));
                }

                if (await ShowBodyAsync(EditItemBody,
           ShellPlaces.IsPlace(item.FilePath) ? Path.GetFileNameWithoutExtension(item.FileName) : item.FileName,
           Loc.T("DialogCancel"), Loc.T("EditDlgSave"), card: false))
                    ApplyItemEdits();
            }
        }

        private void ApplyItemEdits() {
            if (CurrentItem != null) {
                CurrentItem.Tooltip = TooltipTextBox.Text;
                CurrentItem.Args = ArgsTextBox.Text;

                if (!string.IsNullOrEmpty(selectedItemIconPath)) {
                    if (selectedItemIconPath == originalItemIconPath) {
                        CurrentItem.IconPath = null;
                        CurrentItem.Icon = originalItemIconPath;
                    }
                    else {
                        CurrentItem.IconPath = selectedItemIconPath;
                        CurrentItem.Icon = selectedItemIconPath;
                    }
                }

                int index = ExeFiles.IndexOf(CurrentItem);
                if (index >= 0) {
                    ExeFiles.RemoveAt(index);
                    ExeFiles.Insert(index, CurrentItem);
                }

                if (!regularIcon && IconGridComboBox.SelectedItem != null)
                    CreateGridIcon();
                ApplyExeListDisplay();
            }
        }



        private async void ResetItemIcon_Click(object sender, RoutedEventArgs e) {
            try {
                if (!string.IsNullOrEmpty(originalItemIconPath)) {
                    selectedItemIconPath = originalItemIconPath;
                    ItemIconPreview.Source = new BitmapImage(new Uri(originalItemIconPath));
                }
                else if (CurrentItem != null) {
                    string originalIcon = await IconCache.GetIconPathAsync(CurrentItem.FilePath);
                    if (!string.IsNullOrEmpty(originalIcon)) {
                        selectedItemIconPath = originalIcon;
                        originalItemIconPath = originalIcon;
                        ItemIconPreview.Source = new BitmapImage(new Uri(originalIcon));
                    }
                }
            }
            catch (Exception ex) {
                await ShowDialog(Loc.T("DialogError"), Loc.T("EditDlgResetIconFailed", ex.Message));
            }
        }

        private void RemoveItem_Click(object sender, RoutedEventArgs e) {
            if (sender is Button button && button.Tag is ExeFileModel item)
                ExeFiles.Remove(item);

            // Manual order: the ObservableCollection already updated the list. Alphabetical shows a sorted copy, so rebuild it.
            bool alphabetical = TagOf(SortModeComboBox) == "Alphabetical";
            if (alphabetical) ApplyExeListDisplay();

            ApplicationCount.Text = ItemCountText(ExeFiles.Count);

            lastSelectedItem = GroupColComboBox.SelectedItem as string;

            _updatingCombos = true;   // no redraw or preview rebuild while the boxes are refilled
            try {
                IconGridComboBox.Items.Clear();
                IconGridComboBox.Items.Add("2");
                if (ExeFiles.Count >= 9)
                    IconGridComboBox.Items.Add("3");
                IconGridComboBox.SelectedItem = "2";

                if (_direct) FillColumnItems(lastSelectedItem);
                else {
                    GroupColComboBox.Items.Clear();
                    for (int i = 1; i <= ExeFiles.Count; i++)
                        GroupColComboBox.Items.Add(i.ToString());

                    if (lastSelectedItem != null && int.TryParse(lastSelectedItem, out int lastIdx)) {
                        GroupColComboBox.SelectedItem = lastIdx > ExeFiles.Count
                            ? ExeFiles.Count.ToString()
                            : lastSelectedItem;
                    }
                }
            }
            finally { _updatingCombos = false; }

            // Now do each expensive step once
            GroupColComboBox_SelectionChanged(GroupColComboBox, null);   // header lock + one preview update

            if (!regularIcon) {
                if (ExeFiles.Count == 0) {
                    selectedIconPath = string.Empty;
                    IconPreviewImage.Source = new BitmapImage(new Uri("ms-appx:///default_preview.png"));
                }
                else if (IconGridComboBox.SelectedItem != null) {
                    CreateGridIcon();   // once
                }
            }
        }

        private void GroupNameTextBox_TextChanged(object sender, TextChangedEventArgs e) {
            if (sender is TextBox textBox) {
                string newGroupName = textBox.Text;
                string oldGroupName = GetOldGroupName();
                RenameInfoBar.IsOpen = !string.IsNullOrEmpty(GroupNameTextBox.Text)
                    && !string.IsNullOrEmpty(oldGroupName)
                    && oldGroupName != newGroupName;
                UpdateNamePen();   // keep the pen next to the name, also when it is set from code
            }
        }

        private async void CreateShortcut_Click(object sender, RoutedEventArgs e) {
            var button = sender as Button;
            if (button != null && !button.IsEnabled) return;
            if (button != null) button.IsEnabled = false;

            try {
                string newGroupName = GroupNameTextBox.Text?.Trim();
                if (string.IsNullOrEmpty(newGroupName)) {
                    await ShowDialog(Loc.T("DialogError"), Loc.T("EditDlgNeedName"));
                    return;
                }
                if (string.IsNullOrEmpty(selectedIconPath)) {
                    await ShowDialog(Loc.T("DialogError"), Loc.T("EditDlgNeedIcon"));
                    return;
                }


                if (GroupNameExists(newGroupName, GroupId)) {
                    await ShowDialog(Loc.T("DialogError"), Loc.T("EditDlgNameExists"));
                    return;
                }
                string headerPosition = TagOf(HeaderPositionComboBox, "Top");
                string layout = TagOf(LayoutComboBox, "Default");
                string sortMode = TagOf(SortModeComboBox, DEFAULT_SORT_MODE);
                string iconSize = TagOf(IconSizeComboBox, "Normal");
                string groupsFolder = Path.Combine(AppPaths.BaseDataPath, "Groups");
                Directory.CreateDirectory(groupsFolder);

                string oldGroupName = GetOldGroupName();
                string oldGroupFolder = Path.Combine(groupsFolder, oldGroupName);

                bool renamed = !string.IsNullOrEmpty(oldGroupName) && oldGroupName != newGroupName;
                if (renamed && Directory.Exists(oldGroupFolder)) {
                    // A pinned icon still points into this folder, so it is deleted only after the pin is updated.
                    // A change of letter case is the same folder on disk: clear it now, as before.
                    if (oldGroupName.Equals(newGroupName, StringComparison.OrdinalIgnoreCase))
                        Directory.Delete(oldGroupFolder, true);
                    await ShowDialog(Loc.T("EditDlgImportant"), Loc.T("EditDlgRenameNote"));
                }

                string groupFolder = Path.Combine(groupsFolder, newGroupName);
                Directory.CreateDirectory(groupFolder);
                string uniqueFolderPath = Path.Combine(groupFolder, newGroupName);
                Directory.CreateDirectory(uniqueFolderPath);
                File.SetAttributes(uniqueFolderPath, File.GetAttributes(uniqueFolderPath) | System.IO.FileAttributes.Hidden);

                string shortcutPath = Path.Combine(groupFolder, $"{newGroupName}.lnk");
                string targetPath = System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName
                    ?? Path.Combine(Path.GetDirectoryName(Environment.ProcessPath), "AppGroup.exe");

                string iconBaseName = $"{newGroupName}_{(regularIcon ? (_itemIcon ? "item" : "regular") : (IconGridComboBox.SelectedItem?.ToString() == "3" ? "grid3" : "grid"))}";
                string icoFilePath = Path.Combine(uniqueFolderPath, $"{iconBaseName}.ico");

                string originalImageExtension = Path.GetExtension(selectedIconPath);

                if (originalImageExtension.Equals(".ico", StringComparison.OrdinalIgnoreCase)) {
                    File.Copy(selectedIconPath, icoFilePath, true);
                }
                else if (originalImageExtension.Equals(".exe", StringComparison.OrdinalIgnoreCase)) {
                    string extractedPngPath = await IconCache.GetIconPathAsync(selectedIconPath);
                    if (string.IsNullOrEmpty(extractedPngPath)) {
                        await ShowDialog(Loc.T("DialogError"), Loc.T("EditDlgExtractFailed"));
                        return;
                    }
                    string pngFilePath = Path.Combine(uniqueFolderPath, $"{iconBaseName}.png");
                    File.Copy(extractedPngPath, pngFilePath, true);
                    if (!await IconHelper.ConvertToIco(pngFilePath, icoFilePath)) {
                        await ShowDialog(Loc.T("DialogError"), Loc.T("EditDlgConvertPngFailed"));
                        return;
                    }
                }
                else {
                    if (!await IconHelper.ConvertToIco(selectedIconPath, icoFilePath)) {
                        await ShowDialog(Loc.T("DialogError"), Loc.T("EditDlgConvertImgFailed"));
                        return;
                    }
                }

                if (!originalImageExtension.Equals(".exe", StringComparison.OrdinalIgnoreCase)) {
                    copiedImagePath = Path.Combine(uniqueFolderPath, $"{iconBaseName}{originalImageExtension}");
                    File.Copy(selectedIconPath, copiedImagePath, true);
                }

                IWshShell wshShell = new WshShell();
                IWshShortcut shortcut = (IWshShortcut)wshShell.CreateShortcut(shortcutPath);
                shortcut.TargetPath = targetPath;
                shortcut.Arguments = $"\"{newGroupName}\"";
                shortcut.Description = $"{newGroupName} - AppGroup Shortcut";
                shortcut.IconLocation = icoFilePath;
                shortcut.WorkingDirectory = Path.GetDirectoryName(targetPath);
                shortcut.Save();

                bool isPinned = await TaskbarManager.IsShortcutPinnedToTaskbar(oldGroupName ?? newGroupName);
                if (isPinned) {
                    await TaskbarManager.UpdateTaskbarShortcutIcon(oldGroupName ?? newGroupName, newGroupName, icoFilePath);
                    TaskbarManager.TryRefreshTaskbarWithoutRestartAsync();
                    if (renamed) {
                        // The first pass also renames the pinned .lnk and the taskbar shows a blank icon.
                        // Once that has settled, a second update restores it (what saving again did).
                        await Task.Delay(800);
                        await TaskbarManager.UpdateTaskbarShortcutIcon(newGroupName, icoFilePath);
                        TaskbarManager.TryRefreshTaskbarWithoutRestartAsync();
                    }
                }
                if (renamed && Directory.Exists(oldGroupFolder)
                    && !oldGroupName.Equals(newGroupName, StringComparison.OrdinalIgnoreCase)) {
                    try { Directory.Delete(oldGroupFolder, true); }
                    catch (Exception ex) { Debug.WriteLine($"Old group folder not removed: {ex.Message}"); }
                }

                bool groupHeader = GroupHeader.IsEnabled ? GroupHeader.IsOn : false;
                if (GroupColComboBox.SelectedItem != null
                    && int.TryParse(GroupColComboBox.SelectedItem.ToString(), out int groupCol)
                    && groupCol > 0) {

                    Dictionary<string, (string tooltip, string args, string icon)> paths =
                        ExeFiles.ToDictionary(f => f.FilePath, f => (f.Tooltip, f.Args, f.IconPath));

                    bool showLabels = ShowLabels.IsOn;
                    int labelSize = LabelSizeComboBox.SelectedItem != null
                        ? int.Parse(LabelSizeComboBox.SelectedItem.ToString()) : DEFAULT_LABEL_SIZE;
                    string labelPosition = TagOf(LabelPositionComboBox, DEFAULT_LABEL_POSITION);

                    JsonConfigHelper.AddGroupToJson(
       JsonConfigHelper.GetDefaultConfigPath(),
       GroupId, newGroupName, groupHeader, icoFilePath, groupCol,
       showLabels, labelSize, labelPosition, headerPosition, layout, _legacyShowOnTray, sortMode, paths, openDirectly: OpenDirectlySwitch.IsOn,
       iconSize: iconSize, showTooltips: ShowTooltipsSwitch.IsOn, showEditButton: ShowEditButtonSwitch.IsOn,
       searchPosition: TagOf(SearchPositionComboBox, "Bottom"), showSearchButton: ShowSearchButtonSwitch.IsOn);
                    SaveExtensionValues();   // stores the extension fields, then tells the extensions
                    CleanupUnusedCopies();
                    // so a newly pinned icon already has its jump list; off the UI thread so going Home doesn't stall
                    var jumpLists = new Thread(() => {
                        var sw = Stopwatch.StartNew();
                        try { Program.SyncGroupJumpLists(); }
                        catch (Exception ex) { Debug.WriteLine($"Jump list sync: {ex.Message}"); }
                        Debug.WriteLine($"Jump list sync took {sw.ElapsedMilliseconds} ms");
                    });
                    jumpLists.SetApartmentState(ApartmentState.STA);   // shell COM wants STA
                    jumpLists.Start();
                    // clean up the field-level tempIcon
                    if (!string.IsNullOrEmpty(tempIcon) && File.Exists(tempIcon)) {
                        try { File.Delete(tempIcon); }
                        catch (Exception ex) { await ShowDialog(Loc.T("DialogError"), Loc.T("BackupErrorOccurred", ex.Message)); }
                        tempIcon = null;
                    }

                    string[] oldFolders = Directory.GetDirectories(groupFolder);
                    foreach (string oldFolder in oldFolders)
                        if (oldFolder != uniqueFolderPath)
                            Directory.Delete(oldFolder, true);

                    // Saved: go back to the Home page (replaces focusing the main window and hiding this one)
                    GroupId = -1;
                    LeaveEditPage();
                }
                else {
                    await ShowDialog(Loc.T("DialogError"), Loc.T("EditDlgBadColumn"));
                }
            }
            catch (Exception ex) {
                await ShowDialog(Loc.T("DialogError"), Loc.T("BackupErrorOccurred", ex.Message));
            }
            finally {
                if (button != null) button.IsEnabled = true;
            }
        }

        private string GetOldGroupName() => groupName ?? "";
        // Definition A: "editor is not empty" = the group has at least one item
        internal bool HasUnsavedItems => ExeFiles.Count > 0;
        private bool GroupNameExists(string candidateName, int excludeGroupId) {
            string jsonFilePath = JsonConfigHelper.GetDefaultConfigPath();
            if (!File.Exists(jsonFilePath)) return false;

            JsonNode jsonObject = JsonNode.Parse(File.ReadAllText(jsonFilePath)) ?? new JsonObject();
            foreach (var kvp in jsonObject.AsObject()) {
                if (!int.TryParse(kvp.Key, out int existingGroupId) || existingGroupId == excludeGroupId)
                    continue;

                string existingName = kvp.Value?["groupName"]?.GetValue<string>();
                if (string.Equals(existingName, candidateName, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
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

        private string selectedItemIconPath = null;
        private string currentGroupPath = null;

        private async void BrowseItemIcon_Click(object sender, RoutedEventArgs e) {
            var picker = new FileOpenPicker();
            picker.ViewMode = PickerViewMode.Thumbnail;
            picker.SuggestedStartLocation = PickerLocationId.PicturesLibrary;
            picker.FileTypeFilter.Add(".ico");
            picker.FileTypeFilter.Add(".png");
            picker.FileTypeFilter.Add(".jpg");
            picker.FileTypeFilter.Add(".jpeg");
            picker.FileTypeFilter.Add(".exe");

            InitializeWithWindow.Initialize(picker, _owner.Hwnd);

            var file = await picker.PickSingleFileAsync();
            if (file != null)
                await ProcessSelectedIcon(file);
        }



        private async Task ProcessSelectedIcon(StorageFile file) {
            try {
                if (!string.IsNullOrEmpty(currentGroupPath) && !Directory.Exists(currentGroupPath))
                    Directory.CreateDirectory(currentGroupPath);

                selectedItemIconPath = file.Path;
                BitmapImage bitmapImage = new BitmapImage();

                if (file.FileType == ".exe") {
                    var iconPath = await IconCache.GetIconPathAsync(file.Path);
                    if (!string.IsNullOrEmpty(iconPath)) {
                        using var stream = File.OpenRead(iconPath);
                        await bitmapImage.SetSourceAsync(stream.AsRandomAccessStream());
                        selectedItemIconPath = iconPath;
                    }
                }
                else {
                    using var stream = await file.OpenReadAsync();
                    await bitmapImage.SetSourceAsync(stream);
                }

                ItemIconPreview.Source = bitmapImage;
            }
            catch (Exception ex) {
                await ShowDialog(Loc.T("DialogError"), Loc.T("EditDlgProcessIconFailed", ex.Message));
            }
        }



        private Task<bool> ConfirmOverwrite(string path) =>
            AppGroup.CustomDialog.ConfirmAsync(this.XamlRoot, Loc.T("EditDlgOverwrite"),
                Loc.T("EditDlgOverwriteBody"), Loc.T("DialogYes"), Loc.T("DialogNo"));

        private async Task ShowDialog(string title, string message) =>
            await AppGroup.CustomDialog.ShowMessageAsync(this.XamlRoot, title, message);   // qualified: the page has a field named CustomDialog

        private void UpdateNamePen() {
            string text = GroupNameTextBox.Text;
            bool empty = string.IsNullOrEmpty(text);
            var pad = GroupNameTextBox.Padding;
            const double gap = 12;
            double penReserve = NamePen.FontSize + gap + 10;
            double available = GroupNameTextBox.ActualWidth - pad.Left - pad.Right - penReserve;
            bool focused = GroupNameTextBox.FocusState != FocusState.Unfocused;

            bool showPen = !focused && available > 0;                 // pen shows for a name or for the placeholder
            bool showDisplay = showPen && !empty;                     // the TextBlock only replaces a real name; the TextBox draws the placeholder itself

            NameDisplay.Opacity = showDisplay ? 1 : 0;
            GroupNameTextBox.Opacity = showDisplay ? 0 : 1;
            NameHoverBg.Opacity = (showDisplay && _nameHover) ? 1 : 0;
            NamePen.Opacity = showPen ? 0.4 : 0;
            if (!showPen) return;

            var probe = new TextBlock {
                Text = empty ? GroupNameTextBox.PlaceholderText : text,
                FontSize = GroupNameTextBox.FontSize,
                FontWeight = GroupNameTextBox.FontWeight,
                FontFamily = GroupNameTextBox.FontFamily
            };
            probe.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));

            if (showDisplay) {
                NameDisplay.Text = text;
                NameDisplay.Margin = new Thickness(pad.Left, 0, 0, 0);
                NameDisplay.MaxWidth = available;   // "..." only when the text is wider than this
            }

            NamePen.Margin = new Thickness(pad.Left + Math.Min(probe.DesiredSize.Width, available) + gap, 0, 0, 0);
        }
        private bool _nameHover;

        private void GroupNameTextBox_PointerEntered(object sender, PointerRoutedEventArgs e) {
            _nameHover = true;
            UpdateNamePen();
        }

        private void ApplyCustomizeLayout(bool wide) {
            CustomizeBody.ColumnDefinitions.Clear();
            if (wide) {
                CustomizeBody.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                CustomizeBody.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                CustomizeBody.RowDefinitions[0].Height = new GridLength(1, GridUnitType.Star);
                CustomizeBody.RowDefinitions[1].Height = GridLength.Auto;
                Grid.SetRow(PreviewPane, 0); Grid.SetColumn(PreviewPane, 0);
                Grid.SetRow(CustomizeScroll, 0); Grid.SetColumn(CustomizeScroll, 1);
                PreviewPane.Margin = new Thickness(0, 0, 10, 0);
            }
            else {   // the original layout from the XAML
                CustomizeBody.RowDefinitions[0].Height = GridLength.Auto;
                CustomizeBody.RowDefinitions[1].Height = new GridLength(1, GridUnitType.Star);
                Grid.SetRow(PreviewPane, 0); Grid.SetColumn(PreviewPane, 0);
                Grid.SetRow(CustomizeScroll, 1); Grid.SetColumn(CustomizeScroll, 0);
                PreviewPane.Margin = new Thickness(0, 0, 0, 10);
                PreviewPane.MaxHeight = 240;
            }
        }
        private void GroupNameTextBox_PointerExited(object sender, PointerRoutedEventArgs e) {
            _nameHover = false;
            UpdateNamePen();
        }
        private void GroupNameTextBox_GotFocus(object sender, RoutedEventArgs e) => UpdateNamePen();
        private void GroupNameTextBox_LostFocus(object sender, RoutedEventArgs e) => UpdateNamePen();
        private void GroupNameTextBox_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateNamePen();
        private async void ShowErrorDialog(string title, string message) => await ShowDialog(title, message);

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
        private interface IShellLinkW {
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        }

        [ClassInterface(ClassInterfaceType.None)]
        [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
        private class CShellLink { }
    }
}