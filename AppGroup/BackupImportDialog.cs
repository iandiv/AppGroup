using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;

namespace AppGroup {
    public class BackupGroupPreviewItem : INotifyPropertyChanged {
        public string GroupName { get; set; }
        public int ShortcutCount { get; set; }
        public string GroupIcon { get; set; }
        public List<string> PathIcons { get; set; } = new List<string>();
        public int AdditionalIconsCount { get; set; }
        public string AdditionalIconsText =>
            AdditionalIconsCount > 0 ? $"+{AdditionalIconsCount}" : string.Empty;

        private bool _isSelected = true;
        public bool IsSelected {
            get => _isSelected;
            set { _isSelected = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected))); }
        }
        public event PropertyChangedEventHandler PropertyChanged;
    }

    // Not a ContentDialog any more: CustomDialog supplies the title bar and X; Select all + Import sit in the body.
    public sealed class BackupImportDialog {
        private const string BodyXaml = @"
<Grid xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
      xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' RowSpacing='8'>
    <Grid.Resources>
        <Style x:Key='CardRow' TargetType='ListViewItem' BasedOn='{StaticResource DefaultListViewItemStyle}'>
            <Setter Property='HorizontalContentAlignment' Value='Stretch'/>
            <Setter Property='Padding' Value='0'/>
            <Setter Property='Margin' Value='0,0,0,2'/>
        </Style>
    </Grid.Resources>
    <Grid.RowDefinitions>
        <RowDefinition Height='Auto'/>
        <RowDefinition Height='Auto'/>
    </Grid.RowDefinitions>
    <ListView x:Name='GroupListView' MaxHeight='340' SelectionMode='None'
              ItemContainerStyle='{StaticResource CardRow}'>
        <ListView.ItemTemplate>
            <DataTemplate>
                <Grid CornerRadius='5' Padding='10' BorderThickness='1' ColumnSpacing='12'
                      BorderBrush='{ThemeResource CardStrokeColorDefaultBrush}'
                      Background='{ThemeResource CardBackgroundFillColorDefaultBrush}'>
                    <Grid.ColumnDefinitions>
                        <ColumnDefinition Width='Auto'/>
                        <ColumnDefinition Width='Auto'/>
                        <ColumnDefinition Width='*'/>
                    </Grid.ColumnDefinitions>
                    <CheckBox Grid.Column='0' MinWidth='0' VerticalAlignment='Center'
                              IsChecked='{Binding IsSelected, Mode=TwoWay}'/>
                    <Border Grid.Column='1' Padding='6' CornerRadius='5' BorderThickness='1'
                            BorderBrush='{ThemeResource CardStrokeColorDefaultBrush}'
                            Background='{ThemeResource CardBackgroundFillColorDefaultBrush}'>
                        <Image Source='{Binding GroupIcon}' Width='35' Height='35' Stretch='UniformToFill'/>
                    </Border>
                    <StackPanel Grid.Column='2' Spacing='2' VerticalAlignment='Center'>
                        <TextBlock Text='{Binding GroupName}' FontSize='15' FontWeight='SemiBold'
                                   TextTrimming='CharacterEllipsis'/>
                        <StackPanel Orientation='Horizontal'>
                            <ItemsControl ItemsSource='{Binding PathIcons}'>
                                <ItemsControl.ItemTemplate>
                                    <DataTemplate>
                                        <Border BorderThickness='1' Margin='1' CornerRadius='2' Padding='3'
                                                BorderBrush='{ThemeResource CardStrokeColorDefaultBrush}'
                                                Background='{ThemeResource CardBackgroundFillColorDefaultBrush}'>
                                            <Image Source='{Binding}' Width='15' Height='15'/>
                                        </Border>
                                    </DataTemplate>
                                </ItemsControl.ItemTemplate>
                                <ItemsControl.ItemsPanel>
                                    <ItemsPanelTemplate>
                                        <StackPanel Orientation='Horizontal'/>
                                    </ItemsPanelTemplate>
                                </ItemsControl.ItemsPanel>
                            </ItemsControl>
                            <TextBlock Text='{Binding AdditionalIconsText}' FontSize='11'
                                       VerticalAlignment='Center' Margin='5,0,0,0'/>
                        </StackPanel>
                    </StackPanel>
                </Grid>
            </DataTemplate>
        </ListView.ItemTemplate>
    </ListView>
    <Grid Grid.Row='1'>
        <CheckBox x:Name='SelectAllCheckBox' Content='' MinWidth='0'
                  IsChecked='True' HorizontalAlignment='Left' VerticalAlignment='Center'/>
        <Button x:Name='ImportButton' Content='' MinWidth='90' HorizontalAlignment='Right'
                Style='{StaticResource AccentButtonStyle}'/>
    </Grid>
</Grid>";

        private readonly ObservableCollection<BackupGroupPreviewItem> _items;
        private readonly string _title;
        private bool _updatingSelectAll;

        public bool ImportConfirmed { get; private set; }

        public BackupImportDialog(List<BackupGroupPreviewItem> items, string title = null) {
            _title = title ?? Loc.T("ImportDialogTitle");
            _items = new ObservableCollection<BackupGroupPreviewItem>(items);
        }

        /// <summary>Returns only the group names the user left checked.</summary>
        public HashSet<string> GetSelectedNames() =>
            _items.Where(i => i.IsSelected)
                  .Select(i => i.GroupName)
                  .ToHashSet(StringComparer.OrdinalIgnoreCase);

        public async Task ShowAsync(XamlRoot xamlRoot) {
            var body = (Grid)XamlReader.Load(BodyXaml);
            var list = (ListView)body.FindName("GroupListView");
            var selectAll = (CheckBox)body.FindName("SelectAllCheckBox");
            var importButton = (Button)body.FindName("ImportButton");
            selectAll.Content = Loc.T("ImportSelectAll");
            importButton.Content = Loc.T("ImportButton");
            list.ItemsSource = _items;

            void Sync() {
                _updatingSelectAll = true;
                int n = _items.Count(i => i.IsSelected);
                selectAll.IsChecked = n == _items.Count ? true : n == 0 ? false : (bool?)null;
                importButton.IsEnabled = n > 0;
                _updatingSelectAll = false;
            }

            foreach (var item in _items)
                item.PropertyChanged += (_, e) => {
                    if (e.PropertyName == nameof(BackupGroupPreviewItem.IsSelected)) Sync();
                };

            selectAll.Checked += (_, _) => { if (!_updatingSelectAll) foreach (var i in _items) i.IsSelected = true; };
            selectAll.Unchecked += (_, _) => { if (!_updatingSelectAll) foreach (var i in _items) i.IsSelected = false; };

            bool confirmed = false;
            importButton.Click += (_, _) => {
                confirmed = true;
                DependencyObject p = importButton;
                while (p != null && p is not ContentDialog) p = VisualTreeHelper.GetParent(p);
                (p as ContentDialog)?.Hide();
            };

            // null/null button texts: CustomDialog hides its own button row; only the X is left
            await CustomDialog.ShowAsync(
                xamlRoot, _title, body, null, null, card: false, width: 450);

            ImportConfirmed = confirmed && _items.Any(i => i.IsSelected);   // Import with nothing ticked = cancel
        }
    }
}