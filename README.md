> [!NOTE]
> Download only from this official repository: [github.com/iandiv/AppGroup](https://github.com/iandiv/AppGroup). 

<div align="center">

<img width="200" alt="AppGroup logo: Windows taskbar app group launcher" src="https://github.com/user-attachments/assets/f952f7fa-2c12-41e1-ba7c-b3b6ea47c586" />

# AppGroup: Windows Taskbar App Groups & Launcher

**Organize your apps into groups you can pin to the Windows taskbar, in a popup that looks and feels like part of Windows 11.**
<p align="center">
    <a href="https://github.com/topics/taskbar-groups" />

<img width="300" height="90" alt="AppGroup ranked #1 in taskbar-groups" src="https://github.com/user-attachments/assets/8b229ee8-837e-447f-95e5-d5f6b001d88a" />


 
  </a>


</p>

[![Downloads](https://img.shields.io/github/downloads/iandiv/AppGroup/total?style=for-the-badge&label=Downloads&color=2EA44F)](https://github.com/iandiv/AppGroup/releases)
[![Stars](https://img.shields.io/github/stars/iandiv/AppGroup?style=for-the-badge&label=Stars&color=F5B301)](https://github.com/iandiv/AppGroup/stargazers)
[![Latest Release](https://img.shields.io/github/v/release/iandiv/AppGroup?style=for-the-badge&label=Latest&color=0078D4)](https://github.com/iandiv/AppGroup/releases/latest)
[![License: MIT](https://img.shields.io/github/license/iandiv/AppGroup?style=for-the-badge&color=6E7781)](LICENSE)



**[⬇ Download (Setup, Bundled)](https://github.com/iandiv/AppGroup/releases/latest)** · [Quick start](#quick-start) · [Demo](#see-it-in-action) · [Videos](#video-walkthroughs) · [Extensions](#agx-extensions) · [FAQ](#faq) · [Get help](#help-and-support)

<p align="center">
  
<img  width="310" alt="An AppGroup popup designed in the style of the Windows 11 Quick Settings panel"  src="https://github.com/user-attachments/assets/6cd38b41-ab70-4667-b8e5-70700f4eb89d" />

<img width="300" alt="The Windows 11 Quick Settings panel"  src="https://github.com/user-attachments/assets/52193197-6552-4b8c-8716-7b7c5d7ebb86" />


</p>
<p align="center"><em>An AppGroup popup (left), inspired by the design of Windows 11 Quick Settings (right).</em></p>

</div>

AppGroup is a free, open-source (MIT) taskbar organizer and app launcher for Windows. It keeps the familiar Windows taskbar workflow: you pin a shortcut, and AppGroup supplies the popup and the group's contents. Built with WinUI 3, its popups are designed to look and feel like a part of Windows 11, matching the Start menu and the Quick Settings and notification panels, in both Light and Dark mode. Since v2.0.0, AppGroup is also extensible: features such as Show on Tray run as [AGX extensions](#agx-extensions), and anyone can write their own.

## Why AppGroup?

A crowded taskbar slows you down. With AppGroup you can, for example:

- pin **one group for work** (editor, browser, chat, notes),
- **one for games** (launchers and Steam shortcuts),
- **one for creative apps**,

then open the group you need from a single taskbar icon instead of hunting through a long row of icons. A group can also open all of its apps at once with **Launch All**.

And it doesn't look bolted on: AppGroup follows Windows 11 design (rounded corners, Mica/acrylic-style surfaces, accent colors) so it blends in with the rest of your system.

## Quick start

1. **[Download Setup (Bundled)](https://github.com/iandiv/AppGroup/releases/latest)** and run the installer. It includes .NET 8, so there is nothing else to install. (Prefer no installer? Use **Portable (Bundled)** from the same page.)
2. **Create a group and add apps.** Click **+** in AppGroup, name the group, then click **+** inside it to open the searchable **Add items** dialog, or drag apps in from the Start Menu or `shell:AppsFolder`.
3. **Drag the group icon onto the taskbar.** Click it to open the popup and launch an app.

## How a group works

AppGroup creates a **shortcut for each group**. When you pin that shortcut, Windows keeps managing the taskbar as usual; AppGroup draws the popup and holds the group's contents (apps, shortcuts, and subgroups). AppGroup does not replace the taskbar and does not create real folders on it.

## See it in action

<p align="center">
  <img width="420" alt="AppGroup group editor listing the apps in a group" src="https://github.com/user-attachments/assets/ba8e8714-97c3-481f-87e8-6fb51b18d387" />
  <img width="220" alt="AppGroup popup with running indicator dots" src="https://github.com/user-attachments/assets/83c77b31-957f-4dcf-a4cd-735ee4d1247f" />
</p>
<p align="center"><em>The group editor and a group’s popup.</em></p>

https://github.com/user-attachments/assets/6d37560f-16ea-45a9-b8b2-9d94bced0ff2

*Demo video: AppGroup in use.*

<h3 align="center">Pin a group to the taskbar or desktop</h3>

<p align="center">
  <img width="270" alt="Animation of dragging an AppGroup group icon onto the Windows taskbar to pin it" src="https://github.com/user-attachments/assets/b54ac465-929d-46d1-98c4-2681aaed5995" />
  <img width="350" alt="Animation of dragging an AppGroup group icon onto the Windows desktop to create a shortcut" src="https://github.com/user-attachments/assets/a8994310-76e4-44fd-ad1e-d8ff3e9f2521" />
</p>
<p align="center"><em>Drag a group icon onto the taskbar (left) or the desktop (right).</em></p>

<h3 align="center">Subgroups</h3>

<p align="center">
  <img width="300" alt="Opening nested groups from the taskbar" src="https://github.com/user-attachments/assets/c189b5b4-8b99-40f9-8f43-ca4122a9ef21" />
</p>
<p align="center"><em>Open a group inside a group.</em></p>

<h3 align="center">Folder popup and hover to open</h3>

<p align="center">
  <img width="260" alt="Folder Popup opening from the taskbar" src="https://github.com/user-attachments/assets/d2c878fe-b80d-40f5-a815-37fd9f1640d3" />
  <img width="300" alt="Opening a group by hovering its taskbar icon" src="https://github.com/user-attachments/assets/60d0530c-80dd-4f15-a8b5-6fed138ba92a" />
</p>
<p align="center"><em>Folder Popup (left) and Hover to Open (right).</em></p>

<h3 align="center">System tray and hotkeys</h3>

<p align="center">
  <img width="360" alt="Show on Tray setting" src="https://github.com/user-attachments/assets/2edc34e3-a053-435a-903a-dd777861a64a" />
  <img width="360" alt="Group hotkey settings" src="https://github.com/user-attachments/assets/f05a1e8a-e790-480a-96de-559b38c6ed3f" />
</p>
<p align="center"><em>Show a group on the tray, or open it with a global shortcut.</em></p>

<h3 align="center">Looks like part of Windows 11</h3>

<p align="center">
  <img width="250" alt="AppGroup Default layout with the group name header at the bottom" src="https://github.com/user-attachments/assets/4129bc50-9bf6-4e26-9282-bd1d32461632" />
  <img width="250" alt="AppGroup Default layout with the group name header at the top" src="https://github.com/user-attachments/assets/85db9020-94ac-491b-b7e3-d18429db97b1" />
  <img width="250" alt="AppGroup Card layout styled like the Windows 11 Quick Settings panel, header at the bottom" src="https://github.com/user-attachments/assets/f9f0cfb8-b5cd-4274-b498-0c61527511da" />
  <img width="250" alt="AppGroup Card layout styled like the Windows 11 Quick Settings panel, header at the top" src="https://github.com/user-attachments/assets/b0afdd7f-4bfe-4c17-a031-f6721f86c020" />
</p>
<p align="center"><em>The Card layout, styled after Windows 11 Quick Settings. Default and Card layouts both work with the header at the top or bottom.</em></p>

<h3 align="center">Add items</h3>

<p align="center">
  <img width="300" alt="Add items dialog, Apps tab" src="https://github.com/user-attachments/assets/549fd63a-e12f-486f-b415-c2045ab1e669" />
  <img width="300" alt="Add items dialog, Places tab" src="https://github.com/user-attachments/assets/65c0332a-df62-4b27-9952-abb041344cda" />
</p>
<p align="center"><em>Search apps, groups, and places.</em></p>

<h3 align="center">Customize and right-click actions</h3>

<p align="center">
  <img width="360" alt="Customize dialog with live preview" src="https://github.com/user-attachments/assets/59e2cb88-dca5-4957-a02f-5130f1e3bb19" />
  <img width="240" alt="Popup item right-click menu" src="https://github.com/user-attachments/assets/73240a51-4d16-4c66-9850-77e33bd685f2" />
</p>
<p align="center"><em>Live preview while customizing, and per-item actions.</em></p>

<h3 align="center">Same app, different arguments</h3>

<p align="center">
  <img width="420" alt="Chrome added twice with different arguments" src="https://github.com/user-attachments/assets/beef6e70-6689-433d-aa33-7e18bfe3534a" />
</p>
<p align="center"><em>Add one program more than once, each with its own arguments.</em></p>

<h3 align="center">Import with preview</h3>

<p align="center">
  <img width="360" alt="Import from Backup preview" src="https://github.com/user-attachments/assets/4a306265-a2de-400a-a7b6-6685007245b2" />
</p>
<p align="center"><em>Preview groups before importing from an <code>.agz</code> file or TaskbarGroups.</em></p>

## Video walkthroughs

Creators have made walkthroughs of AppGroup, from two-minute quick looks to full setup guides, in several languages. These videos are made by other people, so details can differ from the latest AppGroup version.

| Video | Creator | Language | Length |
|---|---|---|---|
| <a href="https://www.youtube.com/watch?v=XmcVVNms8Kw"><img src="https://img.youtube.com/vi/XmcVVNms8Kw/mqdefault.jpg" width="240" alt="Thumbnail: Create App Folders in Windows Taskbar - AppGroup" /></a><br>**[Create App Folders in Windows Taskbar - AppGroup](https://www.youtube.com/watch?v=XmcVVNms8Kw)** | kilObit | English | 6:29 |
| <a href="https://www.youtube.com/watch?v=RkH6kI8OAPA"><img src="https://img.youtube.com/vi/RkH6kI8OAPA/mqdefault.jpg" width="240" alt="Thumbnail: How to Create Folders on Windows 11 Taskbar (Clean Up Clutter!)" /></a><br>**[How to Create Folders on Windows 11 Taskbar (Clean Up Clutter!)](https://www.youtube.com/watch?v=RkH6kI8OAPA)** | SamCux | English | 6:52 |
| <a href="https://www.youtube.com/watch?v=mWM_p3vLzS8"><img src="https://img.youtube.com/vi/mWM_p3vLzS8/mqdefault.jpg" width="240" alt="Thumbnail: How to group taskbar icons, apps in Windows 11" /></a><br>**[How to group taskbar icons, apps in Windows 11](https://www.youtube.com/watch?v=mWM_p3vLzS8)** | TechNtech | English | 2:25 |
| <a href="https://www.youtube.com/watch?v=CJDNy2ocw3g"><img src="https://img.youtube.com/vi/CJDNy2ocw3g/mqdefault.jpg" width="240" alt="Thumbnail: Windows 11 Taskbar Trick: Create Your Favorite Group Folders in Seconds!" /></a><br>**[Windows 11 Taskbar Trick: Create Your Favorite Group Folders in Seconds!](https://www.youtube.com/watch?v=CJDNy2ocw3g)** | NEXUS UI | English | 2:12 |
| <a href="https://www.youtube.com/watch?v=vxLWo5yNPdQ"><img src="https://img.youtube.com/vi/vxLWo5yNPdQ/mqdefault.jpg" width="240" alt="Thumbnail: How to Add Applications or Programs into Groups on the Windows Taskbar" /></a><br>**[How to Add Applications or Programs into Groups on the Windows Taskbar](https://www.youtube.com/watch?v=vxLWo5yNPdQ)** | OnlineComputerTips | English | 3:44 |
| <a href="https://www.youtube.com/watch?v=Xwa6XMI6mCY"><img src="https://img.youtube.com/vi/Xwa6XMI6mCY/mqdefault.jpg" width="240" alt="Thumbnail: How to Create App Folders in Windows Taskbar: Organize Your Apps with AppGroup" /></a><br>**[How to Create App Folders in Windows Taskbar: Organize Your Apps with AppGroup](https://www.youtube.com/watch?v=Xwa6XMI6mCY)** | Arian Rahman | English | 9:12 |
| <a href="https://www.youtube.com/watch?v=BHXiJhRkOIM"><img src="https://img.youtube.com/vi/BHXiJhRkOIM/mqdefault.jpg" width="240" alt="Thumbnail: J’ai trouvé une appli géniale pour la barre des tâches Windows ! (App Group)" /></a><br>**[J’ai trouvé une appli géniale pour la barre des tâches Windows ! (App Group)](https://www.youtube.com/watch?v=BHXiJhRkOIM)** | Mathys M | Français | 8:07 |
| <a href="https://www.youtube.com/watch?v=-SAsYzzz5_k"><img src="https://img.youtube.com/vi/-SAsYzzz5_k/mqdefault.jpg" width="240" alt="Thumbnail: Crea Carpetas de Apps en la Barra de Tareas de Windows con AppGroup ¡Sin Complicaciones!" /></a><br>**[Crea Carpetas de Apps en la Barra de Tareas de Windows con AppGroup ¡Sin Complicaciones!](https://www.youtube.com/watch?v=-SAsYzzz5_k)** | RAATECH | Español | 6:26 |
| <a href="https://www.youtube.com/watch?v=0RFw3rawkWc"><img src="https://img.youtube.com/vi/0RFw3rawkWc/mqdefault.jpg" width="240" alt="Thumbnail: Cara Buat Folder Aplikasi di Taskbar Dengan App Group" /></a><br>**[Cara Buat Folder Aplikasi di Taskbar Dengan App Group](https://www.youtube.com/watch?v=0RFw3rawkWc)** | Harry Shares | Bahasa Indonesia | 6:43 |

Made a video about AppGroup? [Open an issue or discussion](https://github.com/iandiv/AppGroup/discussions) with the link and it can be added here.

## Features

### Groups
- Create, edit, delete, and duplicate groups
- **Subgroups:** add a group as an item inside another group; it opens as its own popup, and can use its own settings or its parent's (**Nested Groups** extension)
- **Add items** dialog: search apps, groups, and places (This PC, Network, Recycle Bin); select multiple files or folders, or drag items into the editor
- Reorder groups and items by drag and drop, or sort a group's items alphabetically (disables manual reordering for that group)
- Pin a group shortcut by dragging its icon to the taskbar or desktop
- Jumplist actions: **Edit this Group**, **Open AppGroup**, and **Launch All** (toggle in Settings)

### Appearance
- **Native Windows 11 look:** popups styled after the Start menu and Quick Settings, with Light and Dark mode and accent colors
- **Icon styles:** single icon, or an auto-generated grid icon from the apps' icons
- **Layouts:** Default or Card; adjustable grid columns and icon size (Tiny, Small, Normal, Large)
- Accent-colored group backgrounds; show or hide group name headers (Top or Bottom)
- Dark and Light mode, set independently for the main window and popup
- `.exe` files as custom icons; custom tooltips; per-app launch arguments
- App labels (Bottom or Right); toggleable window and content animations

### Apps and shortcuts
- Regular and UWP apps, dragged from the Start Menu or `shell:AppsFolder`
- PWA apps (via shortcuts) and Steam shortcuts (`.url`)
- `.lnk` shortcuts without the arrow overlay (where supported)
- Run apps as Administrator

### Import, export, and system
- `.agz` (AppGroupZip) files for import, export, backup, and sharing; preview and select groups before importing; new group names are added, and AppGroup asks before overwriting a group with the same name
- Import from **TaskbarGroups** ([migration steps](#coming-from-taskbargroups-or-taskbargroupsfluent))
- System tray support, run at startup, grayscale taskbar icon option
- Supports taskbars positioned at the top, bottom, left, or right
- Icon cache for faster loading; taskbar icons refresh when group icons change
- In-app updater for AppGroup, separate from the extension updater (see [Updating](#updating))
- Fault protection: AppGroup disables failing extensions and falls back to Safe mode after an unexpected exit
- **Languages:** English, Simplified and Traditional Chinese, Spanish, Brazilian Portuguese, French, and German. Choose one in Settings, or use the system language; it applies without a restart. Most translations are marked beta until a native speaker reviews them.

## AGX extensions

Since v2.0.0, AppGroup has an extension platform. Built-in features such as Show on Tray run as AGX extensions, so they can be disabled, uninstalled, or updated on their own. Manage them on the **Extensions** page, which has **Installed** and **Browse** tabs. Installing or updating an extension requires a trust confirmation. An extension that is bundled or downloaded from this repository's releases shows a **Reviewed by AppGroup** check mark on its settings page.

AppGroup v2.0.0 includes seven extensions:

| Extension | What it does |
|---|---|
| **Folder Popup** | Opens folders as popups, including in groups mixed with apps |
| **Nested Groups** | Opens groups inside groups |
| **Hover to Open** | Opens a group when you hover over its taskbar or tray icon |
| **Show on Tray** | Adds a group icon to the system tray |
| **Taskbar Separator** | A blank, pinnable taskbar icon with adjustable height, rotation, and opacity |
| **Running Indicator** | Shows a dot below running apps in a popup and optionally on pinned group icons |
| **Group Hotkeys** | Opens a group with a global shortcut |

<p align="center">
  <img width="420" alt="Installed extensions page" src="https://github.com/user-attachments/assets/ca05d91c-b512-4d9a-a0fe-0aad18d9d440" />
  <img width="420" alt="Browse extensions tab" src="https://github.com/user-attachments/assets/bafddfbe-9d88-48db-9293-678a4e9eb0ae" />
</p>

<p align="center">
  <img width="420" alt="Taskbar separator settings" src="https://github.com/user-attachments/assets/6feb4ea2-41ff-48b7-9872-200fb78ed060" />
  <img width="200" alt="Separator pinned on the taskbar" src="https://github.com/user-attachments/assets/f5dd4eb7-e125-4139-9d15-9990b8f2fffd" />
</p>

Each extension's changelog is on its settings page and in the [AGX releases](https://github.com/iandiv/AppGroup/releases?q=agxrelease).

### Writing your own 

The extension contract is a public interface with its own version. Start with the [AGX Developer Guide](https://github.com/iandiv/AppGroup/blob/master/AGX_DEVELOPER_GUIDE.md); see also the [extension contract](https://github.com/iandiv/AppGroup/blob/master/AppGroup.Extensibility/Contract.cs).

To get your extension listed in **Browse**, submit it as a pull request. See [CONTRIBUTING.md](https://github.com/iandiv/AppGroup/blob/master/CONTRIBUTING.md).

## Installation

**Requires:** Windows 10 version 1809 (build 17763) or later, including Windows 11. **Built with:** WinUI 3 and .NET 8.

| Variant | Installer | Includes .NET 8 | Best for |
|---|---|---|---|
| **Setup (Bundled)** | ✅ | ✅ | Most users (recommended) |
| Setup | ✅ | ❌ | Machines that already have .NET 8 |
| **Portable (Bundled)** | ❌ | ✅ | Running from a folder, no install |
| Portable | ❌ | ❌ | Portable use with .NET 8 already installed |

Download from the [latest release](https://github.com/iandiv/AppGroup/releases/latest). **Setup:** run the `.exe`. **Portable:** extract the `.zip` and run `AppGroup.exe`.

> [!NOTE]
> Since v1.6.0, portable versions store groups in their own folder (standard installs use `AppData\Local\AppGroup\Groups`). If your groups don't appear after upgrading, export them as an `.agz` file from the old version and import it into the portable one.

## Updating

AppGroup and its extensions are updated separately.

- **AppGroup:** on **About**, use **Check for updates** and **Download**. AppGroup picks the matching Setup or Portable package (including the Bundled variant) and checks its SHA-256 digest when GitHub provides one. Setup launches its installer; Portable keeps its `config` and restarts after the update when its folder is writable. If self-update isn't available, AppGroup opens the GitHub release page. You can also turn on **Check for updates on startup**.
- **Extensions:** in **Extensions > Installed**, use **Check for updates**, then **Update** on an extension. This updates extensions only, not AppGroup itself. To go back to an older version of an extension, open its settings page and pick one from the version dropdown.

<p align="center">
  <img width="420" alt="About page with update check" src="https://github.com/user-attachments/assets/228268c7-faa4-4716-8855-efc9fac236a1" />
</p>

## How to Use

### Add apps
Click **+** inside a group, or drag and drop. Regular and UWP apps can be dragged from:
- **The Windows Start Menu**
- **`shell:AppsFolder`:** press `Win + R`, type `shell:AppsFolder`, and press Enter to see all installed Win32 and UWP apps

### Customize a group
- **Header:** enable *Show Header*, choose Top or Bottom
- **Layout:** Default or Card
- **Icon style:** *Regular* (pick any icon file) or *Grid* (auto-generated from app icons)
- **Grid columns**, **Icon size**, **Sort Order** (Manual or Alphabetical), and **Labels** (*Show Labels*, Bottom or Right)

### Pin a group to the taskbar
- **Option A:** drag the group icon onto the taskbar.
- **Option B:** click **⋮** → **Open File Location**, then right-click the shortcut → **Pin to Taskbar**.

### Use subgroups
Add an existing group as an item inside another group. Selecting it opens its own popup.

### Back up or share groups (`.agz`)
1. Click **⋮** → **Export** to save groups as an `.agz` file.
2. To restore: **⋮** → **Import** → **`.agz`**, check or uncheck groups in the preview, and confirm. New group names are added; if a name already exists, AppGroup asks before overwriting that group.

## Coming from TaskbarGroups or TaskbarGroupsFluent?

You can migrate your existing groups:

1. Click **⋮** → **Import** → **TaskbarGroups**.
2. Select either the folder that **contains** `config` or the `config` folder itself, then click **Select Folder**.
   - **TaskbarGroupsFluent:** paste `%APPDATA%\Jack Schierbeck` into the address bar, press Enter, then select the `taskbar-groups` folder.
   - **TaskbarGroups:** locate your TaskbarGroups folder.
3. Pick the groups to include and confirm. Shortcut paths, arguments, and available icons are carried over. If a group name already exists, AppGroup asks before overwriting it.

## Security and VirusTotal reports

These VirusTotal reports cover the **v2.0.0** release files only. VirusTotal results are snapshots: they are not a guarantee or certification of safety, some engines may time out or fail to analyze a file, and they do not apply to other versions.

- [Portable (.zip)](https://www.virustotal.com/gui/file/6a53b20f880264560dfa561092a48a9ea435455ac645bf1da3d10448f6c413e2)
- [Portable (Bundled .zip)](https://www.virustotal.com/gui/file/ef5045625f33b3e76f100f99f4994f59f595b6d6d209872194b0a2061dc6546e)
- [Setup (.exe)](https://www.virustotal.com/gui/file/5211e037cdf004d0da5240dacd5c2f0759fc2e21a86cad108167350571cd6ab0)
- [Setup (Bundled .exe)](https://www.virustotal.com/gui/file/1b7e151fe2850b6a2af059c44ccbb67fbdbb23aab02daec7c45a101f4c94ecf1)

The source code is public. Download only from this repository's [Releases page](https://github.com/iandiv/AppGroup/releases).

## From people who use it

> “You made my Windows 11 work again like it should.”
>
> **Pmeter** · [Ko-fi](https://ko-fi.com/iandiv)

<!-- -->

> “Definitely worth checking out and supporting.”
>
> **u/_UA_** · [Reddit](https://www.reddit.com/r/Windows11/comments/1k8zs2q/appgroup_a_good_solution_to_those_who_want_to/)

<!-- -->

> “I gave it a quick test and it works great.”
>
> **UndeadKitten** · [GitHub](https://github.com/iandiv/AppGroup/issues/50)

<!-- -->

> “it makes Windows 11 much more usable and my desktop clean.”
>
> **Giuseppe C.** · [Ko-fi](https://ko-fi.com/iandiv)

<!-- -->

> “This app is really excellent, thanks man.”
>
> **mdx079** · [Reddit](https://www.reddit.com/r/foss/comments/1coeh87/comment/n3ayn8n/)

<!-- -->

> “simple but useful open-source utility”
>
> **Techno360** · [Blog](https://techno360.in/app-group-windows-11-taskbar-organizer/amp/)

<details>
<summary><b>Show 13 more</b></summary>
<br>

> “Literally something I’m looking for right now!”
>
> **EpisodeAnon27** · [YouTube](https://www.youtube.com/watch?v=XmcVVNms8Kw&lc=UgzK6cBe0tWdqOXjwUB4AaABAg)

<!-- -->

> “the icon groups are finally back”
>
> **redba** · [Ko-fi](https://ko-fi.com/iandiv)

<!-- -->

> “4th one I’ve tried, works great.”
>
> **BuschyX** · [GitHub](https://github.com/tjackenpacken/taskbar-groups/issues/317)

<!-- -->

> “version 1.5 works fine now, and it’s far better than earlier versions!”
>
> **RoundHog** · [GitHub](https://github.com/iandiv/AppGroup/issues/81)

<!-- -->

> “This tool solves a very unique issue”
>
> **demolishuntube** · [YouTube](https://www.youtube.com/watch?v=XmcVVNms8Kw&lc=UgxXEYqNcKfFWzkycKd4AaABAg)

<!-- -->

> “I wanted to wholeheartedly thank you for this awesome program!”
>
> **adrianolszewski** · [GitHub](https://github.com/iandiv/AppGroup/issues/92)

<!-- -->

> “that’s a great video for a great app!”
>
> **Marcells44** · [YouTube](https://www.youtube.com/watch?v=RkH6kI8OAPA)

<!-- -->

> “a fantastic project”
>
> **DiMOSTov** · [GitHub](https://github.com/iandiv/AppGroup/issues/67)

<!-- -->

> “Great, I tested it and it really does get better.”
>
> **xaviersoares** · [GitHub](https://github.com/iandiv/AppGroup/issues/43)

<!-- -->

> “Thank you for this project, it’s exactly what I need.”
>
> **Mahantor** · [GitHub](https://github.com/iandiv/AppGroup/issues/29)

<!-- -->

> “has provided me with a lot of convenience.”
>
> **FIPABCS** · [GitHub](https://github.com/iandiv/AppGroup/issues/40)

<!-- -->

> “looking for this for a long time thx!”
>
> **igyysdaddy191** · [YouTube](https://www.youtube.com/watch?v=XmcVVNms8Kw&lc=Ugxg1iXZ9oL_QyCkgdx4AaABAg)

<!-- -->

> “Thanks for creating this tool!”
>
> **mian196** · [GitHub](https://github.com/iandiv/AppGroup/issues/32)

</details>

## FAQ

<details>
<summary><b>How do I group apps on the Windows taskbar?</b></summary>
<br>

Create a group in AppGroup, add your apps, then drag the group icon onto the taskbar. Clicking the pinned shortcut opens a popup where you can launch any app in the group.

</details>

<details>
<summary><b>Does AppGroup look like it belongs in Windows 11?</b></summary>
<br>

Yes. That's a core design goal. The popup is built with WinUI 3 and styled to match native Windows 11 surfaces such as the Start menu and Quick Settings.

</details>

<details>
<summary><b>Does AppGroup modify the Windows taskbar?</b></summary>
<br>

No. AppGroup creates a group shortcut that you pin. Windows still manages the taskbar; AppGroup provides the popup and group contents.

</details>

<details>
<summary><b>Is AppGroup free?</b></summary>
<br>

Yes. It is free and open source under the [MIT License](LICENSE).

</details>

<details>
<summary><b>Which Windows versions are supported?</b></summary>
<br>

Windows 10 version 1809 (build 17763) or later, including Windows 11. Check the [release notes](https://github.com/iandiv/AppGroup/releases) for requirements specific to a release.

</details>

<details>
<summary><b>Can I add UWP / Microsoft Store apps like Calculator or Settings?</b></summary>
<br>

Yes. Drag them from the Start Menu or `shell:AppsFolder` into a group, or find them in the **Add items** dialog.

</details>

<details>
<summary><b>Can I launch all apps in a group at once?</b></summary>
<br>

Yes, with **Launch All** from the jumplist or a popup item's right-click menu (toggle in Settings). Show on Tray icons offer it too.

</details>

<details>
<summary><b>Can I put one group inside another?</b></summary>
<br>

Yes. Add an existing group as an item in another group. With the **Nested Groups** extension enabled, it opens as its own popup.

</details>

<details>
<summary><b>What are AGX extensions?</b></summary>
<br>

Optional features that run on top of AppGroup, such as Show on Tray or Group Hotkeys. You can disable, uninstall, or update each one separately, and anyone can write one. See [AGX extensions](#agx-extensions).

</details>

<details>
<summary><b>How do I update AppGroup and its extensions?</b></summary>
<br>

Separately. AppGroup updates from **About**, and extensions update from **Extensions > Installed**. See [Updating](#updating).

</details>

<details>
<summary><b>What happens if an extension crashes?</b></summary>
<br>

AppGroup catches failing extensions and can disable one that keeps failing. After an unexpected exit, it tries to find the cause; if it can't, it starts in Safe mode without loading extensions.

</details>

<details>
<summary><b>Can I migrate from TaskbarGroups?</b></summary>
<br>

Yes. See [Coming from TaskbarGroups or TaskbarGroupsFluent?](#coming-from-taskbargroups-or-taskbargroupsfluent).

</details>

<details>
<summary><b>How do I back up or share my groups?</b></summary>
<br>

Export them as an `.agz` (AppGroupZip) file and import it on another PC.

</details>

<details>
<summary><b>Is there a portable version?</b></summary>
<br>

Yes: Portable and Portable (Bundled) `.zip` builds. Since v1.6.0 they keep groups in their own folder.

</details>

<details>
<summary><b>Is AppGroup safe?</b></summary>
<br>

The source code is public, and VirusTotal reports are linked for the v2.0.0 release files. A report is a snapshot, not proof of safety. See [Security and VirusTotal reports](#security-and-virustotal-reports), and download only from this repository.

</details>

## Help and support

- **Bug or feature request:** [GitHub Issues](https://github.com/iandiv/AppGroup/issues)
- **Questions and discussion:** [GitHub Discussions](https://github.com/iandiv/AppGroup/discussions)
- **Translate AppGroup:** each language is one JSON file, no code needed. See [CONTRIBUTING-translations.md](https://github.com/iandiv/AppGroup/blob/master/CONTRIBUTING-translations.md).
- **What changed in each version:** [Release notes](https://github.com/iandiv/AppGroup/releases)
- **Support development:** [Donate on Ko-fi](https://ko-fi.com/iandiv/tip). Starring the repo also helps others find it. ⭐

<a href="https://ko-fi.com/iandiv/tip" target="_blank">
  <img src="https://github.com/user-attachments/assets/2e1376d4-d3a5-4ac4-95fc-e5aa512a1704" width="400" alt="Support AppGroup on Ko-fi">
</a>

## License

MIT. See [LICENSE](LICENSE).