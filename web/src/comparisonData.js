// Categorized feature comparison (as of Dec 12, 2026).
// In cell text: **bold** and `code` are rendered. "AGX" marks extension-based AppGroup features.
export const APPS = [
  { id: 'a', name: 'AppGroup', version: 'v2.0.0', href: 'https://github.com/iandiv/AppGroup/releases/tag/v2.0.0', highlight: true },
  { id: 'f', name: 'Taskbar Groups Fluent', version: 'v1.10.12', href: 'https://github.com/Mun1to/TaskbarGroupsFluent' },
  { id: 'o', name: 'Original Taskbar Groups', version: 'v0.2.0.0', href: 'https://github.com/tjackenpacken/taskbar-groups' },
]

export const ROWS = [
  {
    category: 'Group contents and item sources',
    a: 'Add items through Programs, Control Panel, Store apps, Files/Folders, Places and Groups. Supports shortcuts, PWAs and Steam links.',
    f: 'Supports desktop and Store apps, PWA shortcuts, folders, Windows Places, and other groups.',
    o: 'Groups `.exe` and `.lnk` shortcuts; also supports Windows apps, Steam shortcuts and folders.',
  },
  {
    category: 'Item ordering and drag-and-drop',
    a: 'Drag-reorder items in both the editor and popup. Groups can also be reordered; alphabetical sorting turns off manual reordering.',
    f: 'Drag-and-drop adds files, folders and shortcuts to the editor or open panel. Dragging an item to reorder it inside the open popup does not work.',
    o: 'Drag-and-drop adds shortcuts in the editor. Reordering items in the popup is not documented.',
  },
  {
    category: 'Layouts and appearance',
    a: 'Default and Card layouts, adjustable grid columns, four icon sizes, headers, label placement, light/dark themes and accent options. Live preview reflects wallpaper.',
    f: 'Named Grid, Row, Column and List layouts; live preview, light/dark themes, app/icon sizing, labels, animations and glass-style panels.',
    o: 'Set group width, icon, entry names, background color and opacity.',
  },
  {
    category: 'Folders and nested groups',
    a: '**Folder Popup AGX:** live folder contents, sorting, selection indicator, configurable hover opening, and direct opening for a group containing only that folder. **Nested Groups AGX:** subgroups can use their own, parent’s or custom appearance.',
    f: 'A folder group shows its current contents; folders and other groups can open beside the panel as submenus.',
    o: 'Can add folders as shortcuts; no live folder browser or nested-group feature is documented.',
  },
  {
    category: 'Separators and panel organization',
    a: '**Taskbar Separator AGX:** draggable blank taskbar icon with adjustable height, opacity and rotation. A panel-item separator is not listed among the current first-party AGX features.',
    f: 'Built-in taskbar separators and titled separators inside a panel.',
    o: 'No taskbar or panel separator feature is documented.',
  },
  {
    category: 'Opening, launching and per-item actions',
    a: 'Click or **Hover to Open AGX** from the taskbar icon, tray icon or both; adjustable delay. Launch All, per-item arguments, Run as administrator, and context actions such as Open File Location and Open in Terminal.',
    f: 'Click or optional hover to open; optional instant preload; tray icon; Launch All; per-app rename, custom icon, arguments and Run as administrator.',
    o: 'Number keys launch individual items; `Ctrl+Enter` launches all. Supports per-item arguments and working directory.',
  },
  {
    category: 'Taskbar and shell integration',
    a: 'Drag a group icon to the taskbar; popup positions beside the clicked icon. Jump Lists include Edit and Launch All. **Show on Tray AGX** adds per-group tray icons.',
    f: 'Opens panels on the monitor and taskbar icon used; supports by-clock tray groups, whole-taskbar creation from grouped items and taskbar separators.',
    o: 'Creates group shortcuts that users pin to the taskbar. Older release notes include multiple monitors and top/vertical/hidden taskbars.',
  },
  {
    category: 'Running apps and notifications',
    a: '**Running Indicator AGX:** marks running apps in the popup and optionally on pinned group icons; can restore an already-running app when clicked.',
    f: 'No equivalent running-indicator feature is listed in the README.',
    o: 'No running indicators or unread badges are documented.',
  },
  {
    category: 'Extensions and customization by add-on',
    a: '**AGX platform:** first-party extensions are individually managed and updated. The developer guide supports popup handlers, per-group settings, UI elements/tabs, item badges and click interception. Includes extension fault handling and safe mode.',
    f: 'No extension platform documented; features are part of the app.',
    o: 'No extension system.',
  },
  {
    category: 'Backup, import and updates',
    a: '`.agz` import/export with preview; imports Taskbar Groups configurations. Separate in-app app and AGX update flows; app updates are portable-aware and verify SHA-256 when GitHub supplies a digest.',
    f: 'Export, import and duplicate groups; imports from Original Taskbar Groups and AppGroup; built-in update flow.',
    o: 'Stores group configuration locally; no in-app updater or import/export workflow is documented.',
  },
  {
    category: 'Platform and localization',
    a: 'Windows 10 version 1809 or later, including Windows 11; English UI.',
    f: 'Windows 10/11; English, Spanish, Russian and Simplified Chinese.',
    o: 'Windows desktop utility; current listed release is v0.2.0.0 from 2021.',
  },
]

export const AGX_EXTENSIONS = [
  { name: 'Folder Popup', text: 'Opens live folders as navigable popups, including folders in mixed app groups; supports sorting, selection styling, hover-to-open and per-popup customization.' },
  { name: 'Nested Groups', text: 'Opens groups inside groups; each nested group can inherit its parent’s appearance or use its own or a custom style.' },
  { name: 'Hover to Open', text: 'Opens a pinned group or tray group on hover, with a configurable delay.' },
  { name: 'Show on Tray', text: 'Adds a per-group system-tray icon with open, edit and Launch All actions.' },
  { name: 'Taskbar Separator', text: 'Creates a draggable taskbar separator with adjustable height, opacity and rotation.' },
  { name: 'Running Indicator', text: 'Shows running status in the popup and optionally on the pinned group icon; can bring an existing app forward instead of opening another instance.' },
  { name: 'Group Hotkeys', text: 'Assigns a global shortcut and chooses whether the group opens beside its taskbar icon, tray icon or cursor.' },
]

export const AGX_GUIDE_URL = 'https://github.com/iandiv/AppGroup/blob/master/AGX_DEVELOPER_GUIDE.md'

// Areas where AppGroup leads Fluent and Original; the note names any caveat.
export const GROUPS = [
  {
    tab: 'Items & layouts',
    why: 'Reorders items in both the editor and popup, which Fluent does not, and adds Control Panel items and a Card layout.',
    rows: ['Group contents and item sources', 'Item ordering and drag-and-drop', 'Layouts and appearance'],
  },
  {
    tab: 'Taskbar & running apps',
    why: 'Running indicators plus restoring an already-running app; Fluent and Original document neither.',
    rows: ['Taskbar and shell integration', 'Running apps and notifications'],
  },
  {
    tab: 'Extensions',
    why: 'The only app here with a documented extension platform, including third-party add-ons and safe mode.',
    rows: ['Extensions and customization by add-on'],
  },
]

// Smaller touches from AppGroup v2.0.0. `only` = not listed by Fluent or Original in their README/release notes.
export const SMALL_FEATURES = [
  { title: 'Same app, different setups', text: 'Add one program several times, each with its own name, icon and arguments, such as Chrome with `--incognito`.', only: true },
  { title: 'Search by alias', text: 'Find apps by name or alias when adding items.', only: true },
  { title: 'Control Panel applets', text: 'Add Control Panel items to a group alongside apps, files, folders and Places.', only: true },
  { title: 'Wallpaper-aware preview', text: 'The live editor preview reflects your wallpaper, themes and accent color.', only: true },
  { title: 'Restore running apps', text: 'Selecting an app that is already running brings it forward instead of opening another instance.', only: true },
  { title: 'Verified, portable-aware updates', text: 'App updates respect the portable version and verify SHA-256 when GitHub supplies a digest.', only: true },
  { title: 'Preview before import', text: 'Selective `.agz` backup and import with a preview, plus TaskbarGroups migration.' },
  { title: 'Group hotkeys', text: 'Assign a global shortcut and choose whether the group opens beside its taskbar icon, tray icon or cursor.' },
  { title: 'Jump Lists', text: 'Right-click a pinned group for Launch All and Edit this Group straight from the taskbar.' },
  { title: 'Item context actions', text: 'Open File Location and Open in Terminal, plus Run as administrator and per-item arguments.' },
  { title: 'Per-group tray icons', text: 'Show a tray icon for any group with open, edit and Launch All actions.' },
  { title: 'Tunable taskbar separator', text: 'A draggable blank icon with adjustable height, opacity and rotation.' },
]