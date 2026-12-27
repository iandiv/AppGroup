# AppGroup Extension Developer Guide (.agx)

Guide version 2 · host contract 2 (what an extension declares as `"contract"`) · updated December 18, 2026

An AppGroup extension is a .NET DLL that the host loads on demand. It ships as an `.agx` file (a zip) that users install from the **Browse** tab of the Extensions page (a list of published releases), or from a file with **Install from file**. Adding an extension needs **no changes to the AppGroup project**.

> **About the diagrams.** The pictures in this guide are written in Mermaid. GitHub, GitLab, VS Code (Markdown preview) and Obsidian draw them for you. If your viewer shows a block of text that starts with the word `mermaid` instead of a picture, the sentences around it say the same thing.

An extension can do six things, alone or together:

| Kind | What it does | Manifest parts |
| --- | --- | --- |
| **Popup extension** | Shows its own window when the user clicks an item (a folder, a group). | `handles` |
| **Group fields** | Adds per-group settings and is told about every group. | `groupFields`, `activation` |
| **Elements** | Places its own XAML (buttons, toggles, cards) in the AppGroup UI, and can add its own tab to the Customize dialog. | `elements`, `tabs` |
| **Item badges** | Draws a small colored bar under items in AppGroup's popups, or a round dot on an item's icon corner. | `decorates` (section 9) |
| **Click interception** | Handles a left-click on a popup item before the host launches it. | `intercepts` (section 9) |
| **Click observer** | Is told about a left-click on a popup item, without being able to stop it. Needs contract 2. | `observes` (section 9) |

Not sure which of these you need? Start from what you want to happen and follow the arrows:

```mermaid
flowchart TD
    A["What do you want your extension to do?"]
    A --> B["Show my own window when a<br/>folder or group is clicked"]
    A --> C["Keep a setting for each group"]
    A --> D["Add buttons, toggles or a tab<br/>to AppGroup's screens"]
    A --> E["Show a small colored dot<br/>on popup items"]
    A --> F["Run my own code when a<br/>popup item is left-clicked"]
    A --> G["Just know when a popup<br/>item is left-clicked"]
    B --> B1["Manifest: handles<br/>Code: IAppGroupExtension"]
    C --> C1["Manifest: groupFields<br/>Code: IGroupAware"]
    D --> D1["Manifest: elements and tabs<br/>Code: IElementAware"]
    E --> E1["Manifest: decorates<br/>Code: IItemDecorator"]
    F --> F1["Manifest: intercepts<br/>Code: IItemClickHandler"]
    G --> G1["Manifest: observes<br/>Code: IItemClickObserver"]
```

Every extension also has the `IAppGroupExtension` class (section 5), even one that never shows a window. You can mix: one extension may use several of the boxes above.

The *Show on Tray* extension (section 11) is a **background extension**: its manifest has `"handles": []`, it stores one per-group value and it shows one toggle card on its own **Tray** tab in the editor's Customize dialog. To build a popup extension that shows a window, follow sections 4 and 5 and list the item kinds you serve in `handles`.

### Words you will see

| Word | Plain meaning |
| --- | --- |
| **Host** | AppGroup itself. It loads your extension and calls your code at the right moments. |
| **Extension** | Your add-on: a DLL plus a manifest (and sometimes XAML files). |
| **DLL** | The compiled C# code of your extension. |
| **Manifest** | A small `.json` file that tells AppGroup what your extension is and what it can do. |
| **`.agx`** | Your extension packed into one zip file, so users can install it. |
| **Popup** | The small window that opens when a group or folder is clicked. |
| **Group** | A set of items (apps, folders, other groups) that the user made in AppGroup. |
| **Group field** | A setting you add to every group, for example "Show on Tray". |
| **XAML** | The text format that describes how a piece of screen looks (buttons, toggles, cards). |
| **Element** | A piece of your own XAML that AppGroup places on one of its screens. |
| **Slot** | A named place on an AppGroup screen where an element can go (section 8). |
| **Tab** | An extra page you can add inside the Customize dialog. |

## Quick start: a working extension in 8 steps

1. Create a WinUI 3 class library named `MyExt.Extension`. The name **must end in `.Extension`**.
2. Copy the csproj from section 3. Make sure the `AppGroup.Extensibility` project (`Contract.cs` and its csproj, part of the AppGroup source) sits next to your project, or change the `ProjectReference` path to where it is.
3. Add the manifest `MyExt.Extension.json` (section 4). Use `"contract": 1`, or 2 if you use the contract 2 features (section 9). If you will publish updates on GitHub, also set `"repo"` (section 12).
4. Add a public class that implements `IAppGroupExtension` (section 5), plus `IGroupAware` (or `IAsyncGroupAware`), `IElementAware`, `IItemDecorator` and/or `IItemClickHandler` if you need them.
5. If you place UI, add an element XAML file named `MyExt.Extension.<Something>.xaml` (section 8) and exclude it from compilation.
6. Build.
7. Copy the `.dll`, `.json`, `.png` and element `.xaml` files into `<AppGroup folder>\Extension\MyExt\`. The Extensions page refreshes by itself.
8. Attach the debugger to AppGroup and read the Debug output (section 14 lists every message).

The same steps as a picture. Boxes with a dashed outline are optional:

```mermaid
flowchart TD
    S1["1. Create the project<br/>MyExt.Extension"] --> S2["2. Copy the csproj from section 3"]
    S2 --> S3["3. Write the manifest<br/>MyExt.Extension.json"]
    S3 --> S4["4. Write the C# class<br/>implements IAppGroupExtension"]
    S4 --> S5["5. Add element XAML"]
    S5 --> S6["6. Build"]
    S4 -. "no UI to place" .-> S6
    S6 --> S7["7. Copy the files into<br/>AppGroup folder, Extension, MyExt"]
    S7 --> S8["8. Attach the debugger<br/>and read the Debug output"]
    style S5 stroke-dasharray: 5 5
```

## 1. How it works

- Installed extensions live in `<AppGroup folder>\Extension\<id>\`.
- At startup the host reads only the manifests. The DLL is loaded lazily, on the first request it handles.
- An extension is loaded at launch instead when its manifest has `"activation": "startup"` or declares `groupFields`, because the host sends it the group list straight away.
- An extension that only places `elements` is loaded when the page that shows its element is built, so it does not need `activation`.
- An extension that only `decorates`, `intercepts` or `observes` is loaded the first time a popup asks it for badges or a click, so it does not need `activation` either.
- For popup extensions the host asks each enabled extension to handle a **kind** (declared in `handles`). Today the host emits `folder` and `group`.
- The host owns each extension's `settings.json`: the enabled flag, your settings, and the per-group values. Your code never reads or writes it.
- Everything runs **in-process on the UI thread**: `Configure`, `ShowAsync`, `CloseAll`, `Tick`, `GroupsChanged`, `DirectTarget`, `ElementCreated`, `GetBadges` and `ItemClicked`. One exception: when an error that no `try`/`catch` observed (an unobserved task exception) is the third one counted against your extension, the host calls `CloseAll` from the thread that reported it, which is not the UI thread. Make `CloseAll` safe to call from any thread, especially in a background extension that removes tray icons or hooks.
- `Configure` is also called when the user changes one of your settings on the extension's settings page, if the extension is loaded and enabled (see "Settings" in section 4).

When does AppGroup load your DLL? It waits until it needs you, except in the first case below:

```mermaid
flowchart TD
    A["AppGroup starts"] --> B["It reads every manifest.<br/>No DLL is loaded yet."]
    B --> C{"Does the manifest have<br/>activation startup, or groupFields?"}
    C -- Yes --> D["The DLL loads at launch and the host<br/>sends the group list straight away"]
    C -- No --> E["The DLL waits until it is needed"]
    E --> F["Popup extension (handles):<br/>on the first folder or group request"]
    E --> G["Elements only:<br/>when the page that shows the element is built"]
    E --> H["Decorates or intercepts:<br/>on the first badge or click request"]
```

### Who is responsible for what

| The host | The extension author |
| --- | --- |
| Reading manifests, loading the DLL, storing values in `settings.json` | A valid manifest and a public type with a parameterless constructor |
| Creating the slot panels and inserting your element into the right one | A valid XAML root and named controls |
| Applying `position`, `anchor`, `order` and `align` | Choosing sensible placement values |
| Calling `ElementCreated`, `GroupsChanged`, `CloseAll` | Wiring controls in code and doing the real work in `GroupsChanged` |
| Committing `SetValue` values on **Save Changes** | Declaring every key you read or write in `groupFields` |
| Checking GitHub for updates and installing them (section 12) | Publishing releases with the right tag and a matching `version` |

The layout of your element **inside** its card is yours. Where the card sits and how wide it is is handled by the host through `align` (section 8).

### Contract version

The manifest `contract` number says which host features the extension needs. A number above what the host supports makes the host ignore the package at discovery and refuse it at install. The current host supports contract **2**.

- **Contract 1** covers popup extensions, typed `settings` (toggle, int, text, choice), `groupFields` (including `render`), `elements` (including `WindowHandle` and `AddItemAsync`), badges (the bar under an item) and click interception.
- **Contract 2** adds the round dot badge (`ItemBadge.Shape = "dot"`) and the click observer (`IItemClickObserver` with `"observes"`), both in section 9. It also makes the order of extensions deterministic: where several extensions compete (a badge slot, a click), the extension `id` decides, not load order.

You can omit `contract`; it defaults to 1. **Declare 2 only if your extension uses a contract 2 feature.** An extension at contract 1 runs on both older and newer hosts. An extension at contract 2 is refused by a host that only supports 1, with "This extension needs a newer version of AppGroup", which is better than a badge that silently draws wrong. Do **not** set 3 or higher: the host will ignore your package.

### Errors, disabling and safe mode

An extension runs inside the AppGroup process, so the host guards against its errors:

- **Errors are caught and counted.** An exception thrown from `Configure`, `ShowAsync`, `GroupsChanged`, `GroupsChangedAsync`, `DirectTarget`, `CloseAll`, `ContainsWindow`, `IsFlyoutOpen`, `Tick`, `GetBadges`, `ItemClicked` or `ElementCreated`, or while the DLL loads, is logged and counted. A bad element XAML file that throws while it loads is counted too. After **3 errors** the host disables the extension, saves `"enabled": false` in its `settings.json`, calls `CloseAll`, and removes its elements from the open page at once. The card on the Extensions page shows **Disabled after errors**. Turning it back on from the card resets the count. The count is kept in memory only, so it restarts at 0 on the next launch.
- **Unhandled exceptions are attributed.** An exception that escapes every `try`/`catch` (an `async void` handler, a button click, a background task) is matched to an extension by its stack trace: if any frame belongs to an extension's assembly, it is counted against that extension. On the UI thread the host marks it handled so AppGroup keeps running. An exception that cannot be matched is logged only. Wrap your own handlers in `try`/`catch` anyway.
- **A crash that kills the process.** If an unhandled exception that is matched to an extension ends the process, that extension is saved as disabled before the process dies, and the next start is normal.
- **Hard crashes.** Whenever the host calls into an extension, it writes the extension's id to `Extension\.active` and clears it when the call returns. This covers load, `Configure`, `ShowAsync` (the synchronous part only), `CloseAll`, `ContainsWindow`, `IsFlyoutOpen`, `Tick`, `GroupsChanged`, `DirectTarget`, `ElementCreated`, `GetBadges` and `ItemClicked`. A click or key press on your element also counts as active from pointer or key down until the next idle turn after release. If the app dies inside one of these (stack overflow, native crash), the next start finds the file and disables **only that extension**. The other extensions load normally. Nested calls are tracked, and the innermost extension is the one blamed. The window then shows a closable information bar, **Extension turned off**: "AppGroup closed unexpectedly while “<name>” was running, so it was turned off." It has no **Restart** button, because nothing needs one. The user turns the extension back on from the Extensions page.
- **Hangs.** A watchdog thread checks every 2 seconds. If a host-to-extension call (including a click or key press in your element) has been active for **10 seconds** and the UI thread has stopped responding for just as long, the host saves `"enabled": false` for that extension, clears `Extension\.running` (so the next start is not safe mode) and **restarts AppGroup**. The watchdog starts after the host's startup step and is **off while a debugger is attached**. It does not cover work on background threads that leaves the UI thread responsive.
- **Safe mode.** AppGroup creates `Extension\.running` at startup and deletes it on a normal exit (the tray **Exit**, restart, and Windows logoff or shutdown). If the file is still there at the next start and no extension can be blamed through `.active`, that session runs in **safe mode**: no extension is loaded, no element is placed, and every toggle on the Extensions page is disabled. A warning bar (**Safe mode**, with a **Restart** button) shows at the top of the window on every page, and Home shows a dialog (**Extensions are turned off**, with **Later** and **Restart**) once per run. Exit AppGroup normally once, or delete `Extension\.running`, to leave safe mode.

What happens to an extension that keeps failing:

```mermaid
stateDiagram-v2
    state "Disabled after errors" as Disabled
    [*] --> Enabled
    Enabled --> Enabled: An error is caught and counted (1st and 2nd)
    Enabled --> Disabled: 3rd error
    Enabled --> Disabled: A hang of 10 seconds or a hard crash
    Disabled --> Enabled: The user turns it on again (count resets)
```

What happens at the next start after AppGroup did not close normally:

```mermaid
flowchart TD
    A["AppGroup starts"] --> B{"Is the .running file still there?<br/>It is created at start and deleted on a normal exit."}
    B -- No --> C["Normal start"]
    B -- Yes --> D{"Does the .active file name<br/>one extension?"}
    D -- Yes --> E["Only that extension is disabled.<br/>The others load normally."]
    D -- No --> F["Safe mode: no extension is loaded"]
```

## 2. Project layout

```
MyExt.Extension/
  MyExt.Extension.csproj
  MyExt.Extension.json          manifest
  MyExt.Extension.Toggle.xaml   element XAML (loose file)
  Assets/MyExt.Extension.png    icon
  MyExtension.cs                IAppGroupExtension implementation
```

## 3. Project setup (csproj)

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net8.0-windows10.0.19041.0</TargetFramework>
    <TargetPlatformMinVersion>10.0.17763.0</TargetPlatformMinVersion>
    <RootNamespace>MyExt</RootNamespace>
    <AssemblyName>MyExt.Extension</AssemblyName>   <!-- must end in .Extension -->
    <UseWinUI>true</UseWinUI>
    <WinUISDKReferences>false</WinUISDKReferences>
    <AppendRuntimeIdentifierToOutputPath>false</AppendRuntimeIdentifierToOutputPath>
    <PlatformTarget>x64</PlatformTarget>
  </PropertyGroup>
  <ItemGroup>
    <None Include="MyExt.Extension.json" CopyToOutputDirectory="PreserveNewest" />
    <None Include="Assets\MyExt.Extension.png" Link="MyExt.Extension.png" CopyToOutputDirectory="PreserveNewest" />
  </ItemGroup>
  <ItemGroup>
    <PackageReference Include="Microsoft.WindowsAppSDK" Version="1.6.250228001" />
    <PackageReference Include="Microsoft.Windows.SDK.BuildTools" Version="10.0.26100.7175" />
  </ItemGroup>
  <ItemGroup>
    <ProjectReference Include="..\AppGroup.Extensibility\AppGroup.Extensibility.csproj">
      <Private>false</Private>               <!-- do not ship the contract DLL -->
      <ExcludeAssets>runtime</ExcludeAssets>
    </ProjectReference>
  </ItemGroup>
</Project>
```

Rules that matter:

- `AssemblyName` **must end in `.Extension`**. The installer finds the package by `*.Extension.dll`.
- Keep `Private=false` on the contract reference. The host already has that assembly; shipping a second copy causes type-identity mismatches (`IAppGroupExtension` would not match and the DLL fails to load).
- Use the same Windows App SDK version as the host (currently `1.6.250228001`).
- The `AppGroup.Extensibility` project holds the contract types (`Contract.cs`). Reference it as a project, as above; it is not a NuGet package.

**Element XAML files** are loose files the host loads at runtime. They are not compiled into your DLL. WinUI projects compile `.xaml` files as pages by default, so exclude each one and copy it to the output:

```xml
<ItemGroup>
  <Page Remove="MyExt.Extension.Toggle.xaml" />
  <None Include="MyExt.Extension.Toggle.xaml" CopyToOutputDirectory="PreserveNewest" />
</ItemGroup>
```

Windows App SDK drops WebView2 files into the output. Do not ship them; add this target to remove them after every build:

```xml
<Target Name="RemoveWebView2" AfterTargets="Build">
  <ItemGroup>
    <WebView2Junk Include="$(OutDir)Microsoft.Web.WebView2.*" />
    <WebView2Junk Include="$(OutDir)WebView2Loader.dll" />
    <WebView2Junk Include="$(OutDir)runtimes\**\WebView2Loader.dll" />
  </ItemGroup>
  <Delete Files="@(WebView2Junk)" ContinueOnError="true" />
</Target>
```

## 4. Manifest

File name: `<AssemblyName>.json`, for example `MyExt.Extension.json`.

```json
{
  "id": "MyExt",
  "name": "My Extension",
  "description": "One line shown on the card",
  "version": "1.0.0",
  "author": "Your name",
  "website": "https://example.com",
  "repo": "your-name/your-repo",
  "changelog": [
    { "version": "1.0.0", "date": "2026-11-11", "changes": [ "First release" ] }
  ],
  "icon": "MyExt.Extension.png",
  "iconGlyph": "\uEA86",
  "contract": 1,
  "activation": "startup",
  "handles": [ "folder" ],
  "decorates": [ "popup.item" ],
  "intercepts": [ "popup.item.click" ],
  "settings": [
    { "key": "enableThing", "type": "toggle", "label": "Enable thing", "description": "Tooltip text", "default": true, "category": "Behavior", "row": "thing" },
    { "key": "delay", "type": "int", "label": "Delay", "default": 400, "min": 100, "max": 1500, "step": 50, "unit": "ms", "category": "Behavior", "row": "thing", "enabledWhen": "enableThing" },
    { "key": "name", "type": "text", "label": "Name", "default": "" },
    { "key": "mode", "type": "choice", "label": "Mode", "options": [ "a", "b" ], "default": "a" }
  ],
  "groupFields": [ ],
  "elements": [ ]
}
```

| Field | Required | Notes |
| --- | --- | --- |
| `id` | yes | Letters, digits, `.`, `_`, `-` only. Used as the install folder name. Never change it between versions. A missing `id` (or a `settings` / `groupFields` entry without a `key`) makes the host skip the **whole manifest** (`Manifest <file>:` in the Debug output). |
| `name`, `description`, `version` | no | Shown on the Extensions page, in the install dialog and in the settings page header. Whether the dialog says Install, Update or Downgrade depends on whether the `id` is already installed and whether the package `version` is older than the installed one. **Raise `version` on every release.** Use a numeric `major.minor[.build[.revision]]` version, optionally with a leading `v` (`1.2`, `1.2.3`, `v1.2.3`). The host reads it as a .NET `Version`: a value such as `1` or `1.0.0-beta` does not parse, so the install dialog shows no changelog and the update checker treats any newer tag as an update. The update checker also requires the package `version` to equal the release tag (section 12). |
| `author`, `website` | no | Shown in the install dialog (as "Author: Name") and in the settings page header. In both, the author's name is the link to the website. Declared by the package and not verified by AppGroup. The settings page shows a **Reviewed by AppGroup** check mark for packages that are bundled or downloaded by AppGroup from the releases of `iandiv/AppGroup`; it describes where the package came from, not who the author is. **Install from file** never gets it. Only `http(s)` websites become links (anything else is left out of the install dialog and not linked on the settings page). |
| `repo` | no | `owner/name` of the GitHub repository whose releases publish this extension's updates (section 12). Must match `[A-Za-z0-9._-]+/[A-Za-z0-9._-]+`; anything else is ignored. **Defaults to `iandiv/AppGroup`**, so an extension published anywhere else must set it, or its updates are never found. The install and update dialog shows it, and warns when an update changes it. |
| `changelog` | no | Newest first. Each entry: `version`, optional `date`, and `changes` (a list of strings). An entry with an empty `version` or no changes is skipped. The install dialog shows only the entry whose `version` **equals** the version being installed (see below); the settings page shows all entries on its **Changelog** tab. |
| `icon` | no | Defaults to `<AssemblyName>.png`. |
| `iconGlyph` | no | A Segoe Fluent Icons glyph (for example `"\uEA86"`) shown in the card, the settings page and the install dialog when there is no icon file. Without both an icon file and a glyph, the card uses a default glyph. |
| `contract` | no | Defaults to 1. Set 2 only if you use `ItemBadge.Shape` or `observes`; otherwise keep it at 1. |
| `activation` | no | `"startup"` loads the extension at launch and sends it the group list. Anything else loads it lazily, unless it declares `groupFields`. An extension whose only job is `elements` does **not** need it: the DLL loads when the page showing its element is built. |
| `handles` | for popup extensions | Item kinds served: `folder`, `group`. Use `[]` for an extension that only adds fields or elements. |
| `decorates` | no | `["popup.item"]`: the extension draws badges on popup items (section 9). Unknown targets are skipped and logged. |
| `intercepts` | no | `["popup.item.click"]`: the extension may handle a click on a popup item (section 9). Unknown targets are skipped and logged. |
| `observes` | no | `["popup.item.click"]`: the extension is told about a click on a popup item and cannot stop it (section 9). Needs `"contract": 2`. Unknown targets are skipped and logged. |
| `settings` | no | Typed settings, see "Settings" below. |
| `groupFields` | no | Per-group values (section 7). |
| `elements` | no | XAML the extension places in the UI (section 8). |
| `tabs` | no | Extra tabs in the Customize dialog (section 8). |

### Settings

Each entry in `settings` has a `key`, an optional `label` (defaults to `key`), an optional `description` (shown as a tooltip) and a `type`. No `type` means `toggle`.

| `type` | Value | Extra fields | Default |
| --- | --- | --- | --- |
| `toggle` | `bool` | none | `default`, **`true` when omitted** |
| `int` | `int` | `min`, `max`, `step` (at least 1), `unit` | `default`, clamped to `min`..`max`; `0` when omitted |
| `text` | `string` | none | `default`, `""` when omitted |
| `choice` | `string` | `options` (required, a non-empty string array) | `default` if it is one of the options, otherwise the first option |

Two optional fields control how the settings page lays a setting out:

| Field | Effect |
| --- | --- |
| `category` | A header (small bold text) above the settings that share it. Settings without a category come first, with no header; categories follow in the order they first appear in `settings`. Settings of one category are shown together, even if they are not next to each other in the manifest. |
| `row` | Settings in the **same category** with the **same** `row` value share one card, with a divider between them. A card holds **two** settings at most: a third one with the same `row` gets its own card. The card sits where its first setting is. |

Both are cosmetic: keys, values and `Configure` are unchanged. Pair settings that belong together (a toggle and its delay, font size and icon size); `row` has no effect without a matching partner.

One more optional field greys a setting out while another one is off:

| Field | Effect |
| --- | --- |
| `enabledWhen` | The `key` of a `toggle` setting of the same extension, or `"!"` plus that key. The setting is enabled while that toggle is on (or, with `!`, while it is off). While it is not, the settings page shows the row dimmed and its control disabled; it updates the moment the user flips the toggle. The value is trimmed first. |

- It is cosmetic, like `category` and `row`: the stored value, `Configure` and `OwnValues` are unchanged, so your code must still decide what a disabled setting means. Do not rely on `enabledWhen` to keep a value from being read.
- A key that is missing, or names a setting that is not a `toggle`, leaves the setting enabled.
- It works for every `type`, including a `toggle` that depends on another `toggle`.

- An unknown `type`, a `choice` without options, or an `int` with `min` above `max` skips that setting and logs `Setting <key>: ...`. A setting without a `key` skips the **whole manifest**.
- The settings page shows a toggle, a slider with its value (an `int` with both `min` and `max`), a number box (an `int` missing either bound), a text box (saved on focus loss or Enter) or a combo box. Every non-toggle setting also gets a **restore default** button. Settings are grouped by `category` and `row` as described above.
- A stored value that is invalid (wrong type, not an option) reads as the default. A stored `int` is clamped to its range.
- When the user changes a setting and the extension is loaded and enabled, the host calls `Configure` straight away with the new values. A change never needs a restart.
- Read the values in `Configure` through `HostSettings` (section 5): `Own[key]` for toggles only, or `OwnValues[key]`, `GetBool`, `GetInt` and `GetString` for all types.
- Your code cannot change a setting. Only the user, on the settings page, can.

### Install dialog and changelog

The install and update dialog shows the author (a link to the website when it is a valid `http(s)` address), the repository that supplies updates (the manifest's `repo`, or `iandiv/AppGroup` when it is missing) and **What's new**, then asks the user to tick **"I trust this extension and its author. Extensions run inside AppGroup with full access."** before **Install** or **Update** is enabled. A package with a `website` but no `author` shows the website's host name as the link instead. The body scrolls when it is long.

The dialog also lists what the extension asks for under **This extension**, read from its manifest. Each line appears when the manifest has the matching part:

| Line in the dialog | Manifest part |
| --- | --- |
| Opens folders as a popup | `handles` has `folder` |
| Opens nested groups as a popup | `handles` has `group` |
| Sees the path and arguments of every popup item | `decorates` has `popup.item` |
| Can stop a click on a popup item from launching it | `intercepts` has `popup.item.click` |
| Is told when a popup item is clicked | `observes` has `popup.item.click` |
| Adds its own interface inside AppGroup's windows | at least one entry in `elements` or `tabs` |
| Runs in the background from startup | `"activation": "startup"`, or at least one `groupFields` entry |

In an update dialog, a line the installed version did not have is marked "(new in this version)".

"What's new" lists only the changelog entry whose `version` equals the package `version`. The comparison is done with .NET `Version` equality, so `1.2` and `1.2.0` are **not** equal: write the same number in `version` and in the changelog entry. If no entry matches, or the version does not parse, the section is left out. With one matching entry its heading is omitted.

### Settings page

Click a card on the Extensions page to open its settings page:

- **Header**: icon, name (the `id` is in a tooltip), the author (a link to the website when it is a valid `http(s)` address), the version (a dropdown that lists the published versions, to install another one, and **View this release on GitHub**, which opens `https://github.com/<repo>/releases/tag/agx-<id>-v<version>`), the description, an enable toggle and, on the right, an **Update** button when a newer release exists.
- **Badges** next to the version: **Disabled after errors**, **Restart required**, **v1.2.3 available** and **Latest** (the installed version is at least the highest published one).
- **Tabs**: **Settings** (your `settings`, grouped by `category` and `row`) and **Changelog** (all entries). A tab with nothing to show is removed.
- **More options (⋯)** menu: **Uninstall**.

> An extension with `handles: []` is a **background extension**. It is not closed when a popup closes, does not count as "a popup window exists", and the host never calls its `Tick`, `ContainsWindow` or `IsFlyoutOpen`. Badges and click interception still work for it.

## 5. Implement the contract

The host picks the first public, non-abstract type implementing `IAppGroupExtension` and creates it with `Activator.CreateInstance`. **It needs a public parameterless constructor.**

```csharp
public interface IAppGroupExtension
{
    void Configure(HostSettings settings);   // before every ShowAsync, on the UI thread
    Task ShowAsync(ShowRequest request);
    void CloseAll();
    bool ContainsWindow(IntPtr hwnd);
    bool IsFlyoutOpen { get; }
    event Action<string, string, string>? ActionRequested;   // (action, a, b)
}

public interface ITickable { void Tick(); }                                       // optional
public interface IGroupAware { void GroupsChanged(IReadOnlyList<GroupInfo> groups); }   // optional
public interface IAsyncGroupAware { Task GroupsChangedAsync(IReadOnlyList<GroupInfo> groups); }   // optional, instead of IGroupAware, see "`IAsyncGroupAware`"
public interface IElementAware { void ElementCreated(string key, ElementContext ctx); } // optional
public interface IItemDecorator { ItemBadge?[] GetBadges(IReadOnlyList<ItemInfo> items); } // optional, section 9
public interface IItemClickHandler { bool ItemClicked(ItemInfo item); }                    // optional, section 9
public interface IGroupOpenHandler { string? DirectTarget(GroupInfo group); }               // optional, `folder` extensions, see "Opening a group directly"
```

| Member | What the host expects |
| --- | --- |
| `Configure` | Apply `WindowSlide`, `ContentSlide`, `Theme` and your own settings from `Own` / `OwnValues`. Called before each show, before each group push, before `ItemClicked`, and after the user changes one of your settings. It is **not** called before `GetBadges` or `ElementCreated`, so in those calls your settings and `Theme` hold whatever the last `Configure` set (defaults if there was none yet). |
| `ShowAsync` | Show your window. A background extension leaves this empty (`Task.CompletedTask`). |
| `CloseAll` | Close or hide every window you own. Also called on disable, uninstall and app exit. A background extension **removes whatever it added** (tray icons, hidden windows, hooks) **and forgets the groups it was given**, so nothing is re-created while it is disabled. |
| `ContainsWindow` | True if the handle belongs to any of your windows (including child popups), so clicking your window does not close the popup chain. |
| `IsFlyoutOpen` | True while a context menu or flyout is open, so the host's focus timer does not close everything under it. |
| `ActionRequested` | Your channel back to the host (section 6). |
| `Tick` | Called about every 50 ms on the UI thread. Keep it cheap. **Popup extensions only** (`handles` not empty): a background extension is never ticked, so use your own timer there. |

A popup extension's life, step by step:

```mermaid
sequenceDiagram
    actor User
    participant Host as AppGroup (host)
    participant Ext as Your extension
    User->>Host: Clicks a folder or group item
    Host->>Ext: Configure(settings)
    Host->>Ext: ShowAsync(request)
    Ext-->>User: Your window appears
    loop While your window has focus
        Host->>Ext: Tick() about every 50 ms
    end
    User->>Host: Clicks somewhere else
    Host->>Ext: ContainsWindow(hwnd) and IsFlyoutOpen
    Ext-->>Host: Not my window, no menu open
    Host->>Ext: CloseAll()
    Ext-->>User: Your window closes
```

`ShowRequest` fields: `Kind` (`"folder"` or `"group"`), `Target` (folder path or group name), `Json` (optional payload; group requests carry the nested-group data, see "Group request payload" below; folder requests carry the popup's appearance, see "Folder request payload"), `X`/`Y` (click position in screen pixels), `Anchor` (rectangle of the clicked element), and `Place`. When `Place` is set you **must not position the window yourself**: create it, then call `Place(hwnd)` and the host puts it above the taskbar.

Which fields you get depends on the request:

| Request | Fields set |
| --- | --- |
| `group` (a nested group opened from a popup) | `Kind`, `Target` (group name), `Json`, `X`, `Y`. No `Anchor`, no `Place`. |
| `folder` opened from a popup item | `Kind`, `Target`, `Json`, `Anchor` (the popup's rectangle), `X`, `Y`. No `Place`. |
| `folder` opened directly at the cursor (from the taskbar) | `Kind`, `Target`, `Json`, `X`, `Y`, `Place`. No `Anchor`. |

### Opening a group directly (`IGroupOpenHandler`)

When the user clicks a group on the taskbar, the host asks the extension that handles `folder` whether this group should open **one folder directly** instead of showing the group popup. The host has no rule of its own for this and no setting for it: the decision belongs to the `folder` extension, and so does any option the user can turn on or off (the extension can keep it as a group field and show it on its own tab or card).

```csharp
public interface IGroupOpenHandler { string? DirectTarget(GroupInfo group); }
```

- Implement it on the extension whose manifest handles `folder`. It is optional: an extension that does not implement it never opens a group directly.
- Return the folder path to open, or `null` to let the host show the group popup as usual. `group` is the `GroupInfo` of the clicked group, with `Items` and your own `Values` (section 7).
- It runs on the UI thread. `Configure` is **not** called first, so use only the group you are given and what you already hold. Keep it cheap: it runs on every group click. An exception counts toward the 3-error limit (section 1).
- When you return a path and a `folder` extension is enabled, the host sends a `folder` request with `Place` set (see the table above) and the extension shows the folder popup at the cursor. Without an enabled `folder` extension nobody is asked, so the group popup opens.
- A shortcut (`.lnk`) to a folder is a shortcut, not a folder. Decide for yourself what you do with one (the host's `ItemInfo.IsFolder` and the `kind` of a request are false for it).
- The host calls it once per click. If the same click arrives twice within a second, the second one is ignored.

The decision as a picture:

```mermaid
flowchart TD
    A["User clicks a group on the taskbar"] --> B{"Is a folder extension enabled,<br/>and does it implement IGroupOpenHandler?"}
    B -- No --> P["The normal group popup opens"]
    B -- Yes --> C["The host calls DirectTarget(group)"]
    C --> D{"Folder path or null?"}
    D -- null --> P
    D -- Path --> E["The host sends a folder request with Place set.<br/>Your extension shows the folder popup."]
```

If `ShowAsync` throws, the host logs it and carries on; if the DLL cannot be loaded at all, the host launches the item normally instead.

While a popup is open, the host keeps its focus timer running: it closes everything (calling `CloseAll`) when focus leaves the popup chain, unless `IsFlyoutOpen` is true. `ContainsWindow` is how your windows count as "inside the chain", and `Tick` is only called while the chain has focus and an enabled popup extension is loaded. `ContainsWindow`, `IsFlyoutOpen` and `Tick` are only asked of popup extensions.

`HostSettings` fields:

| Member | Meaning |
| --- | --- |
| `WindowSlide`, `ContentSlide` | The host's animation settings. |
| `Theme` | `ElementTheme`. |
| `LaunchAll` | `bool`. The host's "Launch All" setting. When it is `false`, hide your own Launch All command (and any divider that only exists for it). Default `true`. |
| `Own` | Your **toggle** settings by key (`bool`). Other setting types are not in it. |
| `OwnValues` | **All** your settings by key: `bool` for `toggle`, `int` for `int`, `string` for `text` and `choice`. |
| `GetBool(key, fallback)` | Reads a `toggle` from `OwnValues`. |
| `GetInt(key, fallback)` | Reads an `int` from `OwnValues`. |
| `GetString(key, fallback)` | Reads a `text` or `choice` from `OwnValues`. |
| `Accent` | Reserved and not populated yet; don't rely on it. Group requests carry the accent in their payload (`accent`). |

### Group request payload

The `Json` of a `group` request looks like this:

```json
{
  "groups": {
    "<GroupName>": {
      "name": "...", "showHeader": true, "columns": 3,
      "showLabels": false, "labelSize": 12, "labelPosition": "Bottom",
      "headerPosition": "Top", "layout": "Default", "iconSize": "Normal", "canReorder": true,
      "items": [
        { "path": "...", "tooltip": "...", "args": "", "kind": "app|folder|group",
          "target": "...", "iconPath": "..." }
      ]
    }
  },
  "root": "<name of the group the chain was opened from>",
  "main": { "iconSize": "Normal", "showLabels": false, "labelSize": 12, "labelPosition": "Bottom" },
  "contentSlide": true, "launchAll": true, "accent": "#AARRGGBB or null"
}
```

- `groups` holds the opened group and every group reachable from it, so nested groups need no further lookups.
- `kind` is `folder` only for a real folder or a shell place (such as This PC), and only when a folder extension is enabled. A shortcut (`.lnk`) to a folder is not `folder`: clicking it launches the shortcut.
- For a `group` item, `target` is the nested group's name. For a `folder` item it is the folder path.
- `iconPath` may be null.
- `accent` is set only when the popup accent background applies.
- `iconSize` is `Tiny`, `Small`, `Normal` or `Large`. `root` is the group the popup chain was opened from. `main` is the appearance of that main popup (icon size, labels), so a nested popup can follow it.

### Folder request payload

The `Json` of a `folder` request describes the popup the folder was opened from, so a folder extension can follow its look:

```json
{
  "main": { "iconSize": "Normal", "showLabels": false, "labelSize": 12, "labelPosition": "Bottom",
            "columns": 3, "showHeader": true, "headerPosition": "Top", "layout": "Default" },
  "root": "<GroupName or null>"
}
```

- `main` is the group opened directly (when `DirectTarget` sent you here), otherwise the group shown by the root popup of the chain.
- When there is no such group, `main` holds the root popup's current icon size, labels and column count, with `showHeader` false, `headerPosition` `Top` and `layout` `Default`, and `root` is `null`.
- Items are already sorted when the group is alphabetical.

## 6. Talking back to the host

Raise `ActionRequested(action, a, b)`. The host marshals it to the UI thread.

| Action | `a` | `b` | Effect |
| --- | --- | --- | --- |
| `close` | `""` | `""` | Close all AppGroup popups |
| `launch` | path | args | Close popups and launch |
| `open` | path | args | Launch, keep popups open |
| `admin` | path | args | Run as administrator |
| `location` | path | `""` | Open file location |
| `folder` | folder path | `""` | Open a folder via the folder extension |
| `edit` | **group name** | `""` | Open the group editor (the host looks the group up by name) |
| `launchall` | **group name** | `""` | Launch every item in a group |
| `reorder` | group name | newline-separated item paths | Save new order |
| `opengroup` | **group name** | `"x,y"` screen pixels, or `""` | Open that group's popup at the point; a second press closes it (see below) |
| `clickgroup` | **group name** | `"x,y"` screen pixels, or `""` | Like `opengroup`, but treated as a click on the group (see below) |
| `settings` | `""` | `""` | Open this extension's own settings page (Extensions, then Manage) |

`launch` also closes the popups first. `folder` opens the folder popup anchored to the host's popup window, so it works best while a popup is open.

Both `edit` and `launchall` take the group **name**, not the id. An action name the host does not know is silently ignored, so a custom action needs host support. Prefer the listed actions wherever one exists.

`opengroup` opens the popup of the group called `a`, as if the user had clicked it on the taskbar. `b` is the screen point (`"x,y"`, integers, physical pixels) the popup is placed from, so a keyboard shortcut should send the cursor position (`GetCursorPos`) at the moment it fires. The taskbar edge, the monitor and the clamping to the work area are decided from that point exactly as for a click. With `b` empty or malformed, the host uses the position of the last left-click, which is stale for anything that is not a click. If that group's popup is already open, `opengroup` **closes** it, so a shortcut toggles the popup. If a different group's popup is open, it is closed first. Send only names taken from the latest `GroupsChanged`: a name that matches no group is not rejected by the host. The group-open logic (including `IGroupOpenHandler.DirectTarget`, section 5) is the same as for a taskbar click.

`clickgroup` takes the same `a` and `b`, but the host treats it as a real click instead of a shortcut press: it does not toggle (a repeat on the same group from about the same place, within 60 pixels, is ignored while that popup is open or closing), and with `b` empty it snaps to the group's taskbar button when the last click was on the taskbar. Use `opengroup` for shortcuts and other non-click triggers.

`settings` ignores `a` and `b`. It opens the settings page of the extension that raised it, closes any open dialog (such as the Customize dialog) first, and does nothing if the extension is unknown.

A background extension that needs a global shortcut registers it with `RegisterHotKey` on its own message-only window, created on the UI thread in `GroupsChanged` (the group list is the only place the shortcuts are known to be saved). `UnregisterHotKey` must run on the thread that registered, so `CloseAll`, which can be called from another thread (section 1), posts a message to that window instead of unregistering directly. The *Group Hotkeys* extension is a working example.

## 7. Group fields and group notifications

Group fields keep a value **per group**. The host stores the values and tells the extension about every group.

```json
"groupFields": [
  {
    "key": "showOnTray",
    "type": "toggle",
    "label": "Show on Tray",
    "description": "Show group icon in system tray",
    "default": false,
    "legacyKey": "showOnTray",
    "render": false
  }
]
```

| Field | Required | Notes |
| --- | --- | --- |
| `key` | yes | Unique within the extension. The name you read and write. |
| `type` | no | `toggle` (bool, default), `choice` (string) or `text` (string). An unknown type skips the field. |
| `label`, `description` | no | Shown in the editor. `label` defaults to `key`. |
| `default` | no | bool for `toggle`; string for `text`. For `choice`, the first option. |
| `options` | for `choice` | Array of strings. |
| `legacyKey` | no | Fallback key in `groups.json` for a value the host used to store itself. Read until the first save, so users keep old values after a feature moves into an extension. |
| `render` | no | Default `true`: the host draws the field in the **Others** section of the Customize dialog. `false`: an element draws it, but the value is still declared, stored and pushed. |

### Where values live

```json
{ "enabled": true, "groups": { "12": { "showOnTray": true } } }
```

- Values are written when the user presses **Save Changes**. Cancel discards edits.
- `settings.json` is kept on update and removed on uninstall.
- Values of groups that no longer exist are removed.
- **Duplicating** a group copies its values, for every extension, to the new group, then calls `GroupsChanged`.
- **Reordering** groups renumbers the ids; the host moves the stored values to the new ids first, then calls `GroupsChanged`.
- Group ids are the group's position key in `groups.json`. Never store ids yourself; take the current list from `GroupsChanged`.
- Group names are unique (case-insensitive) when saved in the editor, which refuses a duplicate ("A group with this name already exists."), so `edit`, `launchall` and `reorder` address a group by name. A rename changes the name, so always rebuild any name-based state from the latest `GroupsChanged` and never cache names.

### `IGroupAware`

`void GroupsChanged(IReadOnlyList<GroupInfo> groups)` receives one `GroupInfo` per group:

| Member | Meaning |
| --- | --- |
| `Id` | The group id. |
| `Name` | Group name. |
| `IconPath` | Path of the group icon (may be null). A `.png` path often has a matching `.ico` next to it. |
| `Items` | `IReadOnlyList<string>`. The paths of the group's items, in order: apps, folders and group shortcuts. Lets an extension see which items are nested groups. |
| `Values` | Your declared fields for that group, by `key` (bool or string). |
| `GetBool(key, fallback)` | Reads a `toggle` value. |
| `GetString(key, fallback)` | Reads a `choice` or `text` value. |

The host calls it at startup, after any group is saved or deleted, and when your extension is re-enabled. `Configure` is called first. **Act on the whole list each time**: add or update what should exist and remove the rest.

Groups without a name are left out of the list. If `groups.json` doesn't exist, no call is made. Stored values of groups missing from the list are pruned at this point.

When does the host call `GroupsChanged`?

```mermaid
flowchart LR
    A["The app starts"] --> G
    B["A group is saved or deleted"] --> G
    C["Your extension is turned on again"] --> G
    D["A group is duplicated or reordered"] --> G
    G["The host calls Configure first,<br/>then GroupsChanged with every group"] --> H["You act on the whole list:<br/>add or update what should exist,<br/>remove the rest"]
```

### `IAsyncGroupAware`

`Task GroupsChangedAsync(IReadOnlyList<GroupInfo> groups)` is the async form of `IGroupAware`. Use it when your reaction to a group change is slow (reading or writing a file, a network call, a database) and you would rather `await` than start your own task. It receives the same list, at the same times, and `Configure` is called first.

How the host calls it:

- **UI thread.** The call starts on the UI thread, and the code after each `await` resumes there, so touching your own XAML or windows is safe.
- **One call at a time per extension.** If a group change arrives while your previous call is still running, the host does not start a second one. It remembers only the newest list (every call carries all the groups, so older ones no longer matter) and calls you again with it when the running call finishes. You can therefore see fewer calls than there were changes, but the last call always has the latest groups.
- **Errors and time limit.** An exception, or a call that has not finished after **30 seconds**, counts toward the 3-error limit (section 1). A call that is still running after the timeout is not cancelled; the host stops waiting for it and moves on.
- **Crash blame.** The host marks your extension as active only while your method runs up to its first `await`. A crash that happens later, after an `await`, is still attributed to you when the exception is caught and passes through your code, but the "AppGroup died while it was running" marker (section 1) does not name you for it.
- **Both interfaces.** Implement `IGroupAware` or `IAsyncGroupAware`. If one class implements both, only `IAsyncGroupAware` is called.
- **Same triggers and conditions as `IGroupAware`:** the manifest must say `"activation": "startup"` or declare `groupFields`, and the call also happens when your extension is turned on again.

```csharp
public async Task GroupsChangedAsync(IReadOnlyList<GroupInfo> groups)
{
    var wanted = groups.Select(g => g.Name).ToList();   // act on the whole list each time
    await File.WriteAllLinesAsync(_listFile, wanted);   // slow work is fine here
}
```

## 8. Elements: XAML in the AppGroup UI

An element is a XAML file the extension ships, plus one or more **placements** that say where it goes.

```json
"elements": [
  {
    "key": "showOnTrayToggle",
    "xaml": "MyExt.Extension.Toggle.xaml",
    "requires": "group",
    "placements": [
      { "slot": "editor.customize", "position": "end", "orientation": "vertical", "align": "stretch" }
    ]
  }
]
```

| Field | Required | Notes |
| --- | --- | --- |
| `key` | yes | Unique within the extension. Passed to `ElementCreated`. A missing or duplicate key skips the element. |
| `xaml` | yes | A file name (no folders) that starts with `<AssemblyName>.`. The installer copies only `<AssemblyName>.*` files. |
| `requires` | no | `"group"`: the element needs a group, so it is never placed in a `home.*` slot. |
| `placements` | yes | At least one valid placement. Invalid ones are skipped and logged. |

### Slots

A map of the slots, so you can see where each one is:

```mermaid
flowchart TD
    subgraph Home["Home page"]
        H1["home.header<br/>the button strip next to the group count"]
        H2["home.menu<br/>the 3-dots More menu"]
    end
    subgraph Editor["Group editor"]
        E1["editor.header<br/>the N Items row"]
        E3["editor.item<br/>the strip after each item's name"]
        subgraph Dlg["Customize dialog"]
            D1["editor.customize<br/>cards on the Group tab"]
            D2["editor.tab.your-key<br/>your own tab"]
        end
        E2["editor.footer<br/>the Cancel and Save Changes row"]
    end
    E1 ~~~ E3
    E3 ~~~ D1
    E3 ~~~ D2
    D1 ~~~ E2
    D2 ~~~ E2
```

| Slot | Where | Elements get |
| --- | --- | --- |
| `home.header` | Home page, button strip next to the group count | Inline lane on the right (default), a left lane beside the group count |
| `home.menu` | Home page, the 3-dots (More) menu | Menu items. The XAML root must be a `MenuFlyoutItem`, `MenuFlyoutSubItem` or `MenuFlyoutSeparator`. `orientation` and `align` are ignored. Hook `Click` in `ElementCreated`: `ctx.Root is MenuFlyoutItem item` |
| `editor.header` | Group editor, the "N Items" row, left of the Customize and Add buttons | One inline lane only (no left lane, no vertical area) |
| `editor.footer` | Group editor, the Cancel / Save row | Inline lane next to the buttons (default), a left lane, a vertical area above the buttons |
| `editor.customize` | The Customize dialog's settings list | A vertical list; elements are cards in that list |
| `editor.item` | Group editor, a strip after the name in **every row** of the item list | One inline strip, left to right. One copy of the element per row, with `ctx.Item` set (see "Item rows" below). No vertical area and no left lane |

**When a slot is visible.** A slot's elements can only be seen while the host shows its panel:

- `home.header` and `home.menu` live in the Home page's group header, which the host **hides while there are no groups** (the empty state shows instead). An element there cannot be reached until the user has created a group. The empty state's own Import menu is not extensible.
- `editor.header` and `editor.customize` (the Customize button lives in the same row) are **hidden while the group has no items**, and so is the **Save Changes** button. A value an extension sets on a brand-new group cannot be saved until the user adds an item. `editor.footer` stays, with Cancel.
- `editor.item` lives in the rows of the item list, so there is nothing to see until the group has items. The host builds your element when a row gets its item, and builds it again whenever the items or a group value could have changed.

### Tabs in the Customize dialog

An extension can add its own tab to the Customize dialog. Declare the tab in `tabs`, then place elements in it with the slot `editor.tab.<key>`. The host has no knowledge of what a tab contains.

```json
"tabs": [
  { "key": "stats", "title": "Stats", "showWhen": "always" }
],
"elements": [
  {
    "key": "statsCard",
    "xaml": "MyExt.Extension.Stats.xaml",
    "requires": "group",
    "placements": [
      { "slot": "editor.tab.stats", "position": "end", "orientation": "vertical", "align": "stretch" }
    ]
  }
]
```

| Field | Required | Notes |
| --- | --- | --- |
| `key` | yes | Unique within the extension. Letters, digits and `-` only. Used in the slot name. A missing, invalid or duplicate key skips the tab. |
| `title` | yes | The text on the tab. |
| `showWhen` | no | When the tab is shown for the group being edited: `always` (default), `hasItems` (the group has items), `hasGroups` (the group contains another group) or `hasFolders` (the group contains a folder or a shell place such as This PC). The check uses the editor's items as they are now, saved or not. An unknown value is logged and treated as `always`. |
| `order` | no | An integer that sorts your tab among all extension tabs (lowest first). Tabs without `order` come after those that have one. |

- A placement may name only a tab **its own extension** declared. Two extensions can use the same `key`: each gets its own tab.
- The tab bar appears only when at least one extension tab applies. Order: the host's **Group** tab first, then extension tabs sorted by `order` (tabs that declare one come first, lowest first), then by extension id (alphabetical), then by their order in `tabs`. With no applicable tab the dialog looks as it always did.
- A tab is built each time the dialog opens, so `ElementCreated` is called every time and `GetValue` returns the values set earlier in the same edit. A tab whose elements all fail to load is not shown.
- The tab's body scrolls on its own and its height is capped to the room left in the window. The Group tab's preview is not shown on extension tabs.
- Tabs are for the group editor's Customize dialog only. `requires` can stay `"group"`; a tab has no Home equivalent.

### Item rows (`editor.item`)

`editor.item` puts your element in **every row** of the group editor's item list, in a strip after the item's name. It suits a badge, a short text or a small button for one item. The host owns the strip and does not know what is in it.

```json
{
  "key": "itemBadge",
  "xaml": "MyExt.Extension.ItemBadge.xaml",
  "requires": "group",
  "placements": [ { "slot": "editor.item", "position": "end" } ]
}
```

- There is **one copy of the element per row**, and `ElementCreated` is called once for each copy. `ctx.Item` is set only for this slot and is `null` everywhere else.
- Rows are built again (new controls, a new `ElementCreated` call for each) when an item is added, removed or moved, when the Customize dialog closes, and when a group value could have changed. A recycled row can show another item. **Keep nothing between calls**: read the state from `ctx.Item`, show or hide `ctx.Root`, and wire the controls again each time.
- If every element of a row fails or is removed after errors, the strip collapses and takes no room.
- Use a compact element. The strip sits in a list row, so avoid cards, fixed widths and tall content.

`ctx.Item` is an `EditorItemInfo`:

```csharp
public sealed record EditorItemInfo(string Path, string? Args, string Name,
    bool IsFolder, bool IsGroup, int Index, int Count);
```

| Member | Meaning |
| --- | --- |
| `Path`, `Args` | The item's file, folder or group shortcut, and its arguments. |
| `Name` | The item's display name. |
| `IsFolder` | The path is an existing folder. |
| `IsGroup` | The item is a group shortcut (a nested group). |
| `Index`, `Count` | The row's position and the number of items, **as the editor holds them now**, saved or not. |

### Placement fields

| Field | Values | Meaning |
| --- | --- | --- |
| `slot` | a slot above | Required. Unknown slots are skipped. |
| `position` | `start`, `end` (default), `before`, `after` | Where in the panel. |
| `anchor` | control name | For `before` / `after`: the `x:Name` of an existing child **of the panel the element lands in**. Not found: the element goes to the start (`before`) or end (`after`). |
| `order` | integer, default 0 | Sorts placements in a slot across extensions (lowest first, then load order). |
| `orientation` | `inline` (default), `vertical` | Picks the slot's inline lane or vertical area. A slot without a vertical area ignores `vertical`. |
| `align` | `left`, `center`, `right`, `stretch` | Horizontal alignment, see below. Omitted: the slot's default. |

### Stable anchor names

These host control names are the only anchors you can rely on. They match the host's current layout. Anchors match only direct children of the slot's panel, so a name that moves inside another panel (as `OthersHeader` and `ExtensionFieldsHost` did) stops working as an anchor.

| Slot / panel | Anchors |
| --- | --- |
| `home.header` inline | `ReloadButton`, `AddGroupButton`, `MoreButton` |
| `home.menu` | `ImportMenuItem`, `ExportMenuItem`, `ForceUpdateMenuItem` |
| `editor.footer` inline | `CancelButton`, `CreateShortcutButton` |
| `editor.customize` | `RegularOptions` (the group of the host's own cards, including **Others**) |

Anchors not in this table are not part of the contract. Do not depend on them. In particular, the **TaskbarGroups** entry inside the Import submenu has no name and cannot be used as an anchor.

In `editor.customize`, a new element at `end` lands below the **Others** section. Anchors match only direct children of the slot's panel. `OthersHeader` and `ExtensionFieldsHost` sit inside `RegularOptions`, so they cannot be used as anchors (the element goes to the start for `before`, the end for `after`), and a card cannot be placed inside the **Others** section. Use `"anchor": "RegularOptions", "position": "before"` to go above the host's cards.

### Alignment (`align`)

- **Vertical areas** (above the footer buttons, the Customize list): `align` sets the element's own `HorizontalAlignment`. Without `align`, elements stretch full width, except above the footer buttons, where they sit on the right.
- **Inline lanes** (a row of controls): `align` chooses a **lane**. `left` uses the slot's left lane; `right` or omitted uses the default lane next to the existing controls. Values with no matching lane fall back to the default lane.
- `editor.footer` keeps Cancel / Save pinned right in every case.

> `anchor` is looked up in the lane the element ends up in. An element with `"align": "left"` cannot be anchored to `CancelButton`, because that button is in the right lane.

### XAML rules

- The root must be a `FrameworkElement`. Anything else is skipped and logged. In `home.menu` it must be a menu item type (`MenuFlyoutItem`, `MenuFlyoutSubItem` or `MenuFlyoutSeparator`).
- The file is loaded with `XamlReader.Load`: **no `x:Class`, no code-behind, no `x:Bind`, no event attributes** such as `Click="Handler"`. Hook events up in C#.
- **Only WinUI system types resolve.** Controls from your own DLL cannot be used in the XAML (see "Custom controls" below).
- Declare `xmlns` and `xmlns:x` on the root, because the file is parsed on its own.
- Theme resources work (`{ThemeResource CardStrokeColorDefaultBrush}` and so on). The element sits in the host's visual tree and follows light/dark theme.
- Give every control you need from code an `x:Name`, and use `Root.FindName("...")` to reach it.
- Do not set a fixed `Width` on the root. Use `HorizontalAlignment="Stretch"` and let the slot decide the width.

### Card template for `editor.customize`

This matches the look of the host's own cards (Sort Order, Columns). Copy it and change the texts and the named control.

```xml
<StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
            xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
            Orientation="Vertical" Margin="0,0,0,2"
            HorizontalAlignment="Stretch" VerticalAlignment="Center"
            Padding="10,15,15,15"
            Background="{ThemeResource CardBackgroundFillColorDefault}"
            BorderThickness="1"
            BorderBrush="{ThemeResource CardStrokeColorDefaultBrush}"
            CornerRadius="5">
    <Grid HorizontalAlignment="Stretch">
        <Grid.ColumnDefinitions>
            <ColumnDefinition Width="*"/>
            <ColumnDefinition Width="Auto"/>
        </Grid.ColumnDefinitions>
        <StackPanel>
            <TextBlock Margin="10,0,0,0" VerticalAlignment="Center" Text="Title"/>
            <TextBlock Margin="10,0,0,0" VerticalAlignment="Center" Text="One-line description" FontSize="12" Opacity="0.7"/>
        </StackPanel>
        <ToggleSwitch x:Name="Toggle" Grid.Column="1" MinWidth="0" OnContent="" OffContent=""/>
    </Grid>
</StackPanel>
```

### `IElementAware` and `ElementContext`

The host calls `ElementCreated(key, context)` once per element, after it is placed and, in the editor, after the group's values are loaded.

| Member | Meaning |
| --- | --- |
| `Key`, `Slot` | The element key and the slot it was placed in. |
| `Root` | The loaded XAML root. |
| `WindowHandle` | `IntPtr`. The handle of the AppGroup window, for owning a file dialog or window of yours. Set in the group editor; on Home it is `IntPtr.Zero`. |
| `AddItemAsync(path, tooltip, args)` | `Task<bool> AddItemAsync(string path, string? tooltip = null, string? args = null)`. Adds a file or folder to the group being edited, as if the user had picked it from the Add menu. `tooltip` and `args` may be `null`. The item joins the list and is saved with **Save Changes**; Cancel drops it. Returns `false` for a blank path, a path that does not exist, or a path already in the group, and writes an `AddExternalItem:` line (the path and the reason) to the Debug output. Group editor only: on Home it returns `false`. |
| `GroupId` | `int?`. The group being edited; `-1` is a new, unsaved group; `null` on Home. |
| `Item` | `EditorItemInfo?`. Set only for elements placed in `editor.item`: the list row this copy belongs to. `null` in every other slot. See "Item rows" above. |
| `GetValue("liveItems")` | A host-defined key, valid only in the group editor. Returns the editor's items as they are now, saved or not, as one path per line (a string). Use it instead of the saved group when you list the folders or groups of the group being edited. It needs no `groupFields` entry. Null on Home. |
| `GetValue(key)` | Reads a declared group field. Returns the value set during this edit if there is one, else the stored value. For a new group it returns the default. Null for undeclared keys and on Home. |
| `SetValue(key, value)` | Sets a declared group field. Only `bool` and `string`. **Committed when the user presses Save Changes**, dropped on Cancel. Ignored on Home. |
| `ShowDialogAsync(title, body)` | `Task ShowDialogAsync(string title, UIElement body)`. Shows `body` in AppGroup's standard dialog, with the **Close** button. The dialog is about **400 px wide** and has no card around the body, so design the body for roughly 380 px; it follows the app theme. The host adds a "via <name>" line under the title (section 18). |
| `ShowDialogAsync(title, body, showClose)` | `Task ShowDialogAsync(string title, UIElement body, bool showClose)`. Same dialog. With `showClose: false` the Close button is hidden and only the **X** in the header (and Esc) closes it. Use it when your body has its own button; close the dialog from that button by walking up to the `ContentDialog` and calling `Hide()`. The host adds a "via <name>" line under the title (section 18). |

```csharp
public void ElementCreated(string key, ElementContext ctx)
{
    if (key != "showOnTrayToggle") return;
    if (ctx.Root.FindName("Toggle") is not ToggleSwitch toggle) return;

    toggle.IsOn = ctx.GetValue("showOnTray") is true;                     // set BEFORE subscribing
    toggle.Toggled += (_, _) => ctx.SetValue("showOnTray", toggle.IsOn);  // kept until Save Changes
}
```

`SetValue` accepts only keys declared in `groupFields`. That is why the example declares `showOnTray` with `"render": false`: the value is stored and pushed to `GroupsChanged`, and the element draws the control instead of the host.

### Dialogs open one at a time

`ShowDialogAsync` uses AppGroup's dialog window, and only one dialog can be open at once. If another AppGroup dialog is open when you call it, yours opens as soon as that one closes. `await` the call and do not assume the dialog is already visible when it returns control to you.

### Changes apply on Save

`SetValue` does **not** take effect immediately. The host keeps the value until **Save Changes**, then stores it and calls `GroupsChanged`. Do the real work (create the tray icon, start a hook) in `GroupsChanged`, not in `ElementCreated` or in a control's event handler. A toggle that does nothing until you press Save is working as designed.

How a value travels from the user's click to your code:

```mermaid
sequenceDiagram
    actor User
    participant Host as AppGroup (host)
    participant Ext as Your extension
    User->>Host: Opens the Customize dialog
    Host->>Ext: ElementCreated(key, ctx)
    Ext->>Ext: Set the control from ctx.GetValue, then wire its event
    User->>Host: Changes your control
    Ext->>Host: ctx.SetValue(key, value)
    Note over Host: The host only holds the value for now
    alt User presses Save Changes
        Host->>Host: Stores the value in your settings.json
        Host->>Ext: GroupsChanged(groups)
        Ext->>Ext: Do the real work here (tray icon, hook, and so on)
    else User presses Cancel
        Host->>Host: Drops the held value
    end
```

### Custom controls

Only system types resolve in element XAML. To use a control from your own DLL, put a placeholder in the XAML and fill it in C#:

```xml
<StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
            xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
    <ContentPresenter x:Name="Host"/>
</StackPanel>
```

```csharp
var host = (ContentPresenter)ctx.Root.FindName("Host");
host.Content = new MyCustomControl();   // a type from your own DLL
```

### Rebuilt on every visit

Elements are rebuilt every time the page is shown. Each visit creates fresh controls and raises `ElementCreated` again. Never keep references to old element instances, and never add handlers to static or long-lived objects without removing them.

## 9. Popup items: badges and click interception

Three optional interfaces let an extension react to the items in AppGroup's popups. Both work for background extensions (`"handles": []`); the host loads the DLL the first time it needs it.

```csharp
public sealed record ItemInfo(string Path, string? Args, string Name,
    bool IsFolder, bool IsSubgroup, string? SubgroupName, string? GroupName);

public sealed record ItemBadge(string Color)
{
    public string Shape { get; init; } = "bar";   // "bar" (default) or "dot" (contract 2)
}

public interface IItemDecorator     { ItemBadge?[] GetBadges(IReadOnlyList<ItemInfo> items); }
public interface IItemClickObserver { void ItemClicked(ItemInfo item); }          // contract 2
public interface IItemClickHandler  { bool ItemClicked(ItemInfo item); }
```

| `ItemInfo` member | Meaning |
| --- | --- |
| `Path`, `Args` | What the item launches. |
| `Name` | The item's display name. |
| `IsFolder` | The item is a folder **and** a `folder` popup extension is enabled. Otherwise false. A shortcut to a folder is not a folder: false. |
| `IsSubgroup`, `SubgroupName` | The item is a nested group, and its name. |
| `GroupName` | The group the popup shows (null where there is none, such as a folder popup). |

### Badges (`IItemDecorator`)

Manifest: `"decorates": [ "popup.item" ]`.

- `GetBadges` is called on the UI thread when a popup is filled and then about **every 2 seconds while the popup is visible** (hidden popups are not polled). Each open popup polls on its own, so keep the call **cheap**: no blocking I/O, no long loops.
- Return an array the same length as `items`; `null` means no badge for that item. A shorter array leaves the remaining items without a badge, extra entries are ignored.
- `ItemBadge.Color` is `"#RRGGBB"`, `"#AARRGGBB"`, `"accent"` (the Windows accent color) or `"auto"` (a grey that suits the current light/dark theme). An unreadable value draws grey. The host owns the exact look and position. `Shape` picks one of two slots (contract 2): `"bar"`, the default, is a small bar under the icon, and `"dot"` is a round dot on the icon's top-right corner. Write `new ItemBadge("#E22334") { Shape = "dot" }` for a dot.
- Each slot shows one badge per item, so a bar from one extension and a dot from another appear together. If several extensions put a badge in the same slot, the first non-null one wins, in order of extension `id` (case-insensitive), so the result is the same on every machine.
- Badges are drawn only in AppGroup's own popup window. Windows that a popup extension draws (folder and nested-group popups) get no badges. `GroupName` is the name of the group that popup shows.
- Polling starts when a popup is filled, and only if a decorator is enabled at that moment. An extension enabled while a popup is open gets its badges the next time that popup is filled. If every decorator is disabled, the poll stops and the badges are cleared.
- `Configure` is not called before `GetBadges`. An extension that only decorates sees default settings and theme until another host call has configured it, so do not base badges on settings you did not already receive.
- An exception from `GetBadges` counts toward the 3-error limit (section 1).

For example, a red dot on the icon corner of every item that has a notification (needs contract 2; a bar needs no `Shape`):

```csharp
public ItemBadge?[] GetBadges(IReadOnlyList<ItemInfo> items) =>
    items.Select(i => HasNotification(i.Path) ? new ItemBadge("#E22334") { Shape = "dot" } : null).ToArray();
```

### Click observer (`IItemClickObserver`)

Manifest: `"observes": [ "popup.item.click" ]` and `"contract": 2`.

- `ItemClicked` is called on the UI thread when the user **left-clicks** a popup item, **after the popups have been closed**. `Configure` is called first.
- Every enabled observer is called, in order of extension `id`, **before** the interceptors below. An observer cannot stop the launch and does not stop other observers or interceptors from being called. Use it when you only need to know about a click, for example to mark something as seen.
- The same clicks that never reach an interceptor never reach an observer (see the list under Click interception).
- An exception counts toward the 3-error limit (section 1).

```csharp
public void ItemClicked(ItemInfo item) => MarkSeen(item.Path);   // nothing to return, the host still launches the item
```

### Click interception (`IItemClickHandler`)

Manifest: `"intercepts": [ "popup.item.click" ]`.

- `ItemClicked` is called on the UI thread when the user **left-clicks** a popup item, **after the popups have been closed**. `Configure` is called first, so your settings are current.
- Return `true` if you handled the click: the host does not launch the item. Return `false` to let the host launch it. Handlers are asked in order of extension `id`, and the first one that returns `true` wins. An exception counts as `false` and toward the 3-error limit.
- Do not launch the item yourself and then return `false`: it would start twice. To launch something other than the item, return `true` and raise `ActionRequested("launch", path, args)` (section 6).
- Not every click comes here. With a `folder` popup extension enabled, folder items (they open the folder popup) never pass through. Without one, a folder is an ordinary item (`IsFolder` is false) and reaches `ItemClicked` like any other. Nested groups that a `group` popup extension handles never pass through, and neither do the right-click menu actions (Open, Run as Administrator, Open File Location). A nested group with no `group` extension does arrive, with `IsSubgroup` true.

What happens to a left-click on a popup item:

```mermaid
flowchart TD
    A["User left-clicks a popup item"] --> B{"A folder item, and a folder<br/>popup extension is enabled?"}
    B -- Yes --> F["The folder popup opens.<br/>ItemClicked is not called."]
    B -- No --> C{"A nested group that a group<br/>popup extension handles?"}
    C -- Yes --> G["The group popup opens.<br/>ItemClicked is not called."]
    C -- No --> D["The popups close, then ItemClicked(item) is called on<br/>every observer, then on each extension that intercepts"]
    D --> E{"Does one of them return true?"}
    E -- Yes --> H["Handled. The host does not launch the item."]
    E -- No --> I["The host launches the item"]
```

```csharp
public bool ItemClicked(ItemInfo item)
{
    if (item.IsFolder || item.IsSubgroup || !item.Path.EndsWith(".sh")) return false;   // not ours
    ActionRequested?.Invoke("launch", RewritePath(item.Path), item.Args ?? "");
    return true;
}
```

## 10. Windows and resources

- Create your window lazily on the first call and **hide** it instead of closing it, so later shows are fast.
- Compiled XAML for your own windows goes to `<AssemblyName>\...` (for example `MyExt.Extension\MyWindow.xaml`). The installer copies this folder next to `AppGroup.exe` (the `runtimes` subfolder is skipped). Loose **element** XAML is different: it stays in the extension folder.
- Wrap `ShowAsync` work in try/catch. If your DLL fails to **load**, the host falls back to a plain launch of the item.
- Store your own data under `%LocalAppData%\<YourName>\`, not in the extension folder. The folder is wiped on update; only `settings.json` is kept.
- Do not bundle WebView2 files. Remove them after build with the `RemoveWebView2` target from section 3.

### Dependencies (extra NuGet packages)

An extension can use managed NuGet libraries (for example Newtonsoft.Json). The rules, tested on the current host:

- Put each extra DLL in your resources folder, `<AssemblyName>\` (for example `MyExt.Extension\Newtonsoft.Json.dll`). The installer copies that folder to `<AppGroup folder>\MyExt.Extension\`, and the host loads a dependency from there when the runtime cannot find it itself. A DLL placed beside your extension DLL in `Extension\<id>\` is **not** installed, and anything inside `runtimes` is skipped.
- **The host wins.** An assembly that AppGroup or .NET already provides (System.Text.Json, WinUIEx, the Windows App SDK) is never loaded a second time from your folder. Build against the versions the host ships. If you reference a newer version than the host has, the extension fails to load with `FileNotFoundException` or `FileLoadException` for that assembly. On the current host, System.Text.Json is 8.0.0.0 from .NET 8.
- Two extensions that ship the same library share one copy: the first copy that is loaded stays, and a copy older than the one a caller asks for is skipped. If versions matter, merge the library into your assembly (ILRepack or similar).
- **Native libraries are not loaded yet.** The installer does not copy `runtimes`, and the host does not look for native files. A managed wrapper around native code, such as Microsoft.Data.Sqlite, loads but fails (`TypeInitializationException`) when it first needs the native file. Use a managed library, or merge the dependency into your assembly.
- **The installer tells you what it left out.** After an install, the result dialog shows a line starting "Not installed:" when the package holds files the installer does not take: a DLL beside your extension DLL (it names the file; move it to your resources folder), and native files under `runtimes` (it counts the Windows ones, `win-x64`, `win-arm64` and so on, as one entry; other platforms and `WebView2Loader.dll` are ignored and never trigger the line). The install still succeeds. A normal package shows no such line.
- **Updating an extension whose dependency is loaded.** A loaded DLL cannot be overwritten, so the installer renames it to `<Name>.dll.<random>.old`, copies the new one under the real name and asks the user to restart AppGroup. The old version stays in memory until then. The `.old` files are removed by the next install or uninstall once AppGroup has restarted; they are harmless in the meantime.
- A class library does not copy NuGet dependencies to its output by default. Copy them into the resources folder after the build, and the `PackAgx` target from section 12 packs them:

```xml
<PropertyGroup>
  <CopyLocalLockFileAssemblies>true</CopyLocalLockFileAssemblies>
</PropertyGroup>
<Target Name="StageDeps" BeforeTargets="PackAgx">
  <ItemGroup>
    <DepDll Include="$(OutDir)Newtonsoft.Json.dll" />   <!-- list each dependency DLL -->
  </ItemGroup>
  <Copy SourceFiles="@(DepDll)" DestinationFolder="$(OutDir)$(AssemblyName)" />
</Target>
```

## 11. Complete example: Show on Tray

A background extension: no popups, one per-group value, one card on its own tab in the Customize dialog, and a tray icon per marked group.

**ShowOnTray.Extension.json**

```json
{
  "id": "ShowOnTray",
  "name": "Show on Tray",
  "description": "Open and show a group's icon in the system tray",
  "version": "1.0.0",
  "author": "IanDiv",
  "website": "https://github.com/iandiv",
  "changelog": [
    { "version": "1.0.0", "date": "2026-11-26", "changes": [ "New Tray tab in the group editor's Customize with a Show on Tray toggle" ] }
  ],
  "iconGlyph": "\ue70e",
  "contract": 1,
  "activation": "startup",
  "handles": [],
  "settings": [],
  "tabs": [
    { "key": "tray", "title": "Tray", "showWhen": "always", "order": 3 }
  ],
  "groupFields": [
    { "key": "showOnTray", "type": "toggle", "label": "Show on Tray",
      "description": "Show group icon in system tray", "default": false,
      "legacyKey": "showOnTray", "render": false }
  ],
  "elements": [
    {
      "key": "showOnTrayToggle",
      "xaml": "ShowOnTray.Extension.Toggle.xaml",
      "requires": "group",
      "placements": [
        { "slot": "editor.tab.tray", "position": "end", "orientation": "vertical", "align": "stretch" }
      ]
    }
  ]
}
```

The shipped manifest lists more changes in its `changelog`; they are trimmed here. It has no icon file, so the card uses `iconGlyph`. The element goes in the extension's own `tray` tab (`editor.tab.tray`, section 8), not in the Group tab's list (`editor.customize`).

**ShowOnTray.Extension.Toggle.xaml**: the card template from section 8, wrapped in an outer `StackPanel`, with the title "Show on Tray", no description line, the tooltip "Show group icon in system tray" on the toggle and `x:Name="Toggle"`.

**ShowOnTrayExtension.cs** (the parts that matter)

```csharp
#nullable enable
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AppGroup.Extensibility;
using Microsoft.UI.Xaml.Controls;

namespace ShowOnTray;

public sealed class ShowOnTrayExtension : IAppGroupExtension, IGroupAware, IElementAware
{
    private TrayManager? _tray;
    public event Action<string, string, string>? ActionRequested;

    public void Configure(HostSettings settings) => (_tray ??= CreateTray()).ShowLaunchAll = settings.LaunchAll;   // hide Launch All when the host does
    public Task ShowAsync(ShowRequest request) => Task.CompletedTask;   // handles nothing
    public void CloseAll() => _tray?.RemoveAll();                       // remove icons AND forget groups
    public bool ContainsWindow(IntPtr hwnd) => false;
    public bool IsFlyoutOpen => false;

    // The real work happens here, after Save Changes.
    public void GroupsChanged(IReadOnlyList<GroupInfo> groups) => (_tray ??= CreateTray()).Apply(groups);

    private TrayManager CreateTray()
    {
        var t = new TrayManager();
        t.ActionRequested += (a, b, c) => ActionRequested?.Invoke(a, b, c);
        return t;
    }

    public void ElementCreated(string key, ElementContext ctx)
    {
        if (key != "showOnTrayToggle" || ctx.Root.FindName("Toggle") is not ToggleSwitch toggle) return;
        toggle.IsOn = ctx.GetValue("showOnTray") is true;
        toggle.Toggled += (_, _) => ctx.SetValue("showOnTray", toggle.IsOn);
    }
}
```

Inside `TrayManager`, a left click on the tray icon raises `ActionRequested("clickgroup", groupName, "x,y")` with the cursor position, and the right-click menu raises `ActionRequested("edit", groupName, "")` and `ActionRequested("launchall", groupName, "")` (Launch All only while `HostSettings.LaunchAll` is true). Its **Open AppGroup** item starts `AppGroup.exe` itself. All of these match the table in section 6.

## 12. Build the `.agx` and publish updates

### Build the `.agx`

An `.agx` is a zip containing:

```
MyExt.Extension.dll
MyExt.Extension.json
MyExt.Extension.png          (optional icon)
MyExt.Extension.Toggle.xaml  (element XAML files, if any)
MyExt.Extension\             (compiled XAML resources folder, if any)
```

Files may sit at the zip root or under a single top-level folder. The installer takes the shortest-path `*.Extension.dll` as the anchor and expects `<same name>.json` beside it.

Add this target to produce the package after a build (output: `bin\...\<Name>.agx`). Packing is your choice:

- **Release only** (as shown): keeps Debug builds fast, since the dev shortcut (copy the DLL and manifest into the extension folder, then restart AppGroup) never needs an `.agx`. Run `dotnet build -c Release` to get a package.
- **Every build**: delete the `Condition="..."` attribute and an `.agx` is produced on every build, Debug included.

```xml
<Target Name="PackAgx" AfterTargets="Build" Condition="'$(Configuration)' == 'Release'">
  <PropertyGroup>
    <AgxName>MyExt</AgxName>
    <AgxStage>$(IntermediateOutputPath)agx\</AgxStage>
    <AgxFile>$(OutDir)$(AgxName).agx</AgxFile>
  </PropertyGroup>
  <RemoveDir Directories="$(AgxStage)" />
  <ItemGroup>
    <AgxFiles Include="$(OutDir)$(AssemblyName).dll;$(OutDir)$(AssemblyName).json;$(OutDir)$(AssemblyName).png" />
    <AgxFiles Include="$(OutDir)$(AssemblyName).*.xaml" />   <!-- element XAML -->
    <AgxFolder Include="$(OutDir)$(AssemblyName)\**\*" />
  </ItemGroup>
  <Copy SourceFiles="@(AgxFiles)" DestinationFolder="$(AgxStage)" />
  <Copy SourceFiles="@(AgxFolder)"
        DestinationFiles="@(AgxFolder->'$(AgxStage)$(AssemblyName)\%(RecursiveDir)%(Filename)%(Extension)')" />
  <Delete Files="$(AgxFile)" />
  <ZipDirectory SourceDirectory="$(AgxStage)" DestinationFile="$(AgxFile)" />
  <Message Importance="high" Text="Packed $(AgxFile)" />
</Target>
```

The installer copies only `<AssemblyName>.*` files (minus `.deps.json`) plus the resources folder, so extra managed NuGet DLLs must live under your resources folder (or be merged into your assembly). See "Dependencies" in section 10. Native libraries (`runtimes`) are skipped, and the result dialog says so (section 10).

### Publish updates (GitHub releases)

AppGroup finds updates by itself. To make yours discoverable:

1. Set `"repo": "owner/name"` in the manifest. Without it the host looks in `iandiv/AppGroup`.
2. Raise `version` (numeric, at least `major.minor`) and add a `changelog` entry with the **same** version string.
3. Build the `.agx` and create a **published, non-prerelease** GitHub release in that repo, with the tag `agx-<id>-v<version>` (for example `agx-MyExt-v1.0.1`) and the `.agx` attached as an asset.

The whole update journey in one picture:

```mermaid
flowchart TD
    A["You change your code"] --> B["Raise version in the manifest and add a<br/>changelog entry with the same version"]
    B --> C["Build Release<br/>dotnet build -c Release makes MyExt.agx"]
    C --> D["Create a published GitHub release<br/>tag agx-MyExt-v1.0.1, with the .agx attached"]
    D --> E["AppGroup checks GitHub: at startup, when the Extensions page opens,<br/>when the update feed shows something newer (polled every 15 minutes),<br/>or when the user presses Check for updates"]
    E --> F{"Newer version, and the package id and<br/>version match the release?"}
    F -- No --> J["No update is offered, or it is refused"]
    F -- Yes --> G["The card shows v1.0.1 available"]
    G --> H["User presses Update and ticks the trust box"]
    H --> I["Installed. Settings are kept.<br/>Restart if the DLL was already loaded."]
```

How the host treats a release:

| Rule | Detail |
| --- | --- |
| Tag | Must match `agx-<id>-v<version>` (case-insensitive) with a numeric version of at least two parts. App releases (`v1.2.0`) and other extensions' tags are ignored. |
| Which releases | The 100 most recent. Drafts and prereleases are skipped. A release without an `.agx` asset is skipped (the first `.agx` asset is used). |
| Newest wins | The highest tag version above the installed version. `1.2` and `1.2.0` count as the same version here. If the installed version does not parse, any matching tag counts as newer. |
| Download | Only an `https://github.com/...` asset URL is accepted (GitHub's redirect to its CDN is followed), at most **50 MB**. |
| Verification | The package must be valid, its `id` must equal the extension's id, and its `version` must equal the tag's version. Otherwise the update is refused. When GitHub reports a SHA-256 digest for the `.agx` asset, the downloaded file must match it, otherwise the update is refused ("The downloaded file does not match its checksum."). A release whose asset has no digest is not checked, and there is no signature check (section 18). |
| Older versions | Every release that follows these rules is listed in the version dropdown on the extension's settings page, so users can go back. Keep old releases published, and make sure an older version copes with a `settings.json` written by a newer one. |
| Install | The user still sees the normal **Update Extension** dialog (**Downgrade Extension** for an older version) and must tick the trust box. Settings are kept. If the DLL is already loaded, the result offers **Restart**. |

When it runs:

| Trigger | What happens | Limit |
| --- | --- | --- |
| **Automatic** (startup, and when the Extensions page opens) | Checks every installed extension. Runs only when the app's "check for updates on startup" setting is on. | At most once per **30 minutes**, and never two at once. |
| **Background poll** (every 15 minutes while AppGroup runs) | Asks the AppGroup website's update feed, a small page that lists the newest version of each extension published in the default repo `iandiv/AppGroup`. Only when the feed shows a version newer than the installed one that the host does not already know about does it run the check above for every installed extension, ignoring the 30-minute wait and dropping the cached release list. If the feed cannot be reached it runs the normal check instead (still at most once per 30 minutes). It never shows a dialog and never downloads anything from the feed: the feed is only a hint, and the download, the checks and the Update dialog work as described above. Runs only when the app's "check for updates on startup" setting is on. | One small request every 15 minutes (a 304 with no body when nothing changed). The check it starts counts toward the 30-second cooldown below. |
| **Check for updates** button (Installed tab) | Checks every installed extension again, ignoring the setting and the 30-minute wait. It also drops the cached release list first, so GitHub is asked again. | At most once per **30 seconds**. During that time the button is greyed out and its tooltip reads "Wait Ns" (seconds left). |
| **Settings page** | Reads the release list to fill the version dropdown, even when "check for updates on startup" is off. | Uses the cached release list. |
| **Install from file** | After a successful install, the host re-checks that one extension, because a file can be older than the newest release. Runs only when the "check for updates on startup" setting is on. | Uses the cached release list, so it normally costs no GitHub call. |

- The cache holds the release list per repo for 30 minutes, and **a failure is cached too**. A fresh release can therefore take up to 30 minutes to appear to a check that uses the cache, unless the user presses **Check for updates** (Installed) or **Refresh / Retry** (Browse). Both of those share the same 30-second cooldown. Unauthenticated GitHub allows 60 calls per hour per IP.
- The background poll only covers extensions published in the default repo `iandiv/AppGroup`, and it lists a release only if it follows the same rules as above (published, not a prerelease, tag `agx-<id>-v<version>`, `.agx` attached). For those extensions a new release usually shows within about 15 to 20 minutes while AppGroup keeps running, and at worst around 30 (the poll interval plus the feed's own short cache). An extension whose manifest sets another `repo` is not in the feed. It is still found at startup, when the Extensions page opens, and with the **Check for updates** button.
- The **Browse** tab of the Extensions page uses the same release scan, for the default repo `iandiv/AppGroup` only (a `repo` in your manifest does not add it to Browse). It lists the highest published version per id. The card shows the release **name** as the title (the id if the name is empty or equals the tag), the **first line of the release notes** as the description (HTML comments such as `<!--agxrelease-->` are skipped), and the version from the tag. There is no manifest field and no icon: write a clear release name and a useful first line. Install and Update use the same download, checks and **Update Extension** dialog as above.
- A found update shows a **v1.2.3 available** badge and an **Update** button on the card and on the settings page. The entry disappears by itself once the installed version catches up.
- The check gives no message when nothing newer is found. The button only becomes enabled again after the cooldown; hovering it meanwhile shows how many seconds are left.

Testing without GitHub (Debug builds of AppGroup only): set the environment variable `AGX_UPDATE_DIR` to a folder holding files named `agx-<id>-v<version>.agx`. The host then uses that folder instead of GitHub.

## 13. Install and test

1. Build Release, open AppGroup → **Extensions → Install from file** (also on the empty Installed tab) and pick the `.agx`.
2. The dialog shows the name, icon and version (for an update, installed → new), the author and website from the manifest, what the extension asks for (section 4) and **What's new** from the changelog entry for that exact version (section 4). The body scrolls when it is long. The user must tick **"I trust this extension and its author"** before **Install** (or, when the id is already installed, **Update** or **Downgrade**) is enabled.
3. A **fresh install** works immediately, and so does an update of an extension that was **not loaded** this session. If the extension was **already loaded**, the result says so and offers **Restart** (or **Later**), because a loaded DLL cannot be replaced. Either way, the card shows **Restart required** until AppGroup is restarted, including after the user presses **Later** or closes the dialog. The same applies when an update has to replace a dependency DLL that is loaded (section 10). If the package contains files the installer did not take, the result dialog adds a "Not installed:" line under the headline (section 10); the install is still reported as successful.
4. Use the toggle on the card to enable or disable (it is disabled while AppGroup is in safe mode). Click the card for its settings page: the header, your settings, the changelog, and the **⋯** menu with Uninstall (section 4).
5. An update or downgrade keeps `settings.json`.
6. **Uninstall** (⋯ menu on the settings page) closes the extension, deletes its folder, its `settings.json` and its resources folder next to `AppGroup.exe`. A file that is locked is moved aside and removed at the next start; if files of the extension still cannot be removed, the dialog tells the user to close AppGroup and delete `Extension\<id>` by hand. An empty folder left behind (for example because a command prompt is open in it) does not count as a failure: the extension is gone and the folder can be deleted later.
7. To test an update after a release, open the **Installed** tab and press the **Check for updates** button (the refresh icon, next to **Install from file**). A **v1.2.3 available** badge and an **Update** button appear on the card.

**Development shortcut:** copy the build output (`.dll`, `.json`, `.png` and element `.xaml` files) into `Extension\<id>\`. If you have a compiled-XAML resources folder (`<AssemblyName>\`), copy it next to `AppGroup.exe`, not into the extension folder (section 10). Then restart AppGroup. **Always overwrite the old files**: a stale `.json` or `.xaml` in that folder is the most common reason a change appears to do nothing. To check which version is loaded, temporarily change a visible text in the XAML.

## 14. Debugging

Attach the debugger to AppGroup. Failures are written to the Debug output:

| Message starts with | Meaning |
| --- | --- |
| `Load <id>:` / `Show <id>:` | The DLL failed to load, or `ShowAsync` threw. |
| `Dependency <name>:` | The host's dependency lookup (section 10) failed while searching the resources folders for that assembly. The load then fails the normal way. |
| `Manifest <file>:` | The manifest could not be parsed. |
| `Setting <key>: ...` | A `settings` entry was skipped: unknown type, an `int` with `min` above `max`, or a `choice` without options. Also logged when a stored value cannot be read (the default is used). |
| `<id>: SetValue('<key>') refused: ...` | The host refused to save a setting: unknown key, wrong value type, or a choice that is not an option. Comes from the host's own settings UI, not from extension code. |
| `Element <id>/<key>: ...` | A bad element or placement: unknown slot or position, wrong XAML file name, missing XAML, root is not a `FrameworkElement`, anchor not found, or no valid placements. |
| `ElementCreated <id>/<key>:` | Your `ElementCreated` threw. |
| `AddExternalItem:` | `AddItemAsync` returned `false`. The line gives the path and the reason: blank path, path not found, or already in the group / an error (these two share one message; look at the lines above it for an error). Not logged on Home. |
| `<id>: SetValue('<key>') ignored` | The key is not in `groupFields`, the value is not a bool or string, or the element is on Home. |
| `<id>: '<key>' is not declared in groupFields` | `GetValue` was called with a key the manifest does not declare. It returns `null`. |
| `Decorates <id>: unknown target` / `Intercepts <id>: unknown target` | The manifest lists a target the host does not know (`popup.item`, `popup.item.click`). It was skipped. |
| `Badges:` | Refreshing the badges failed. |
| `Tab <id>:` / `Tab <id>/<key>:` | A `tabs` entry was skipped (missing, invalid or duplicate `key`, or missing `title`), or its `showWhen` is unknown and `always` is used. |
| `DirectTarget <id>:` | `IGroupOpenHandler.DirectTarget` threw. It counts toward the 3-error limit. |
| `Groups <id>:` | `GroupsChanged` or `GroupsChangedAsync` threw. It counts toward the 3-error limit. |
| `TryHandleItemClick: N interceptor(s)` and `ItemClick '<path>' handled=...` | How many extensions were asked about a click, and whether one handled it. A line `isHandler=False` for your extension means the DLL does not implement the host's `IItemClickHandler`: usually the contract DLL was shipped with the extension (section 3). Observers are not counted in this line. |
| `Browse <repo>:` | Loading the Browse list failed (no network, GitHub rate limit). The tab shows a message and a **Retry** button, which is disabled for 30 seconds after each use. |
| `Update check <id>:` | Looking for a newer release failed (no network, GitHub rate limit, bad repo). The same line is used by the automatic check, the **Check for updates** button and the check after **Install from file**. |
| `Ext update download <id>:` | Downloading or verifying the update package failed. |
| `Changelog entry:` | A `changelog` entry could not be read and was skipped. |
| `Fault <id>:` / `<id>: disabled after 3 errors` | An error was counted against the extension (including `ElementCreated` and unhandled exceptions matched to it); the second message means it is now disabled (see section 1). |
| `Unhandled:` / `UI unhandled:` / `Unobserved task:` | An exception escaped every `try`/`catch`. If a frame belongs to your assembly it is also counted as a `Fault`. |
| `Extensions: unclean exit, culprit unknown, safe mode.` | The previous session left `Extension\.running` behind and no `.active` marker named a culprit, so no extension is loaded this session (see section 1). |

## 15. Troubleshooting

| Symptom | Likely cause | Fix |
| --- | --- | --- |
| Extension not listed | `AssemblyName` does not end in `.Extension`, manifest name differs from the DLL name, `contract` above what the host supports (2), or invalid JSON | Check names, use `"contract": 1` (or 2 only for contract 2 features), read `Manifest <file>:` |
| DLL fails to load | Contract DLL shipped with the extension, or a different Windows App SDK version | `Private=false` on the contract reference; use `1.6.250228001` |
| `FileNotFoundException` or `FileLoadException` for a NuGet assembly | The DLL is not in the resources folder `<AssemblyName>\` (a DLL beside your extension DLL is not installed), or it is an assembly the host already ships at an older version | Put it in `<AssemblyName>\`, or merge it into your assembly; build against the host's version of shared assemblies (section 10, "Dependencies") |
| `TypeInitializationException` from a library that wraps native code (its inner exception is a `DllNotFoundException`, for Sqlite "Unable to load DLL 'e_sqlite3'") | The native file is under `runtimes`, which the installer skips and the host does not load | Native libraries are not loaded yet (section 10). Use a managed library or merge it into your assembly |
| The result dialog says "Not installed: ..." | The package has a DLL beside the extension DLL, or Windows native files under `runtimes` | Move extra managed DLLs to `<AssemblyName>\`; native libraries are not loaded yet (section 10) |
| `*.dll.*.old` files in the extension's resources folder | A loaded dependency was replaced by an update | Harmless. They are removed by the next install or uninstall after AppGroup has restarted |
| Update failed: "The downloaded file does not match its checksum." | The downloaded `.agx` differs from the SHA-256 that GitHub reports for the release asset (a corrupted or altered download, or the asset was replaced after the release list was cached) | Try again later. If it keeps happening, the release asset was replaced: publish a new release instead of re-uploading the file |
| Extension disabled after "GroupsChangedAsync did not finish in 30 seconds" | An `IAsyncGroupAware` call took longer than 30 s and counted as an error | Keep the call short: start long work in your own task and return, or split it (section 5, `IAsyncGroupAware`) |
| Element does not appear | Wrong XAML file name, `.xaml` still compiled as a page, slot typo, or a `home.*` slot with `requires: group` | Read `Element <id>/<key>:`; add `Page Remove`; check the slot |
| Home element is missing | There are no groups yet, so the host hides the Home header and menu | Create a group first (section 8, "When a slot is visible") |
| Editor element or Save button is missing | The group has no items, so the host hides the header row, the Customize button and Save | Add an item to the group |
| Element appears but the toggle does nothing | The tray icon (or other effect) is created in the click handler | Do the work in `GroupsChanged`; values apply after **Save Changes** |
| Value never reaches `GroupsChanged` | Key not declared in `groupFields`, or value is not bool or string | Declare the key; read `SetValue ... ignored` |
| A setting is missing from the settings page | Unknown `type`, a `choice` without options, or `min` above `max` | Read `Setting <key>:` in the Debug output |
| Setting is `false` or default when read from `Own` | `Own` holds only `toggle` settings | Read `int`, `text` and `choice` from `OwnValues`, `GetInt` or `GetString` |
| `XamlParseException` when loading | `x:Class`, an event attribute (`Click="..."`), `x:Bind`, or a type from your DLL | Remove them; wire events in C#; use the placeholder pattern |
| Card is narrow or sits on one side of the Customize dialog | `align` is `left`, `center` or `right` | Omit `align` (the slot's default is full width) or use `stretch` |
| An extension dialog shows no "via" line | The dialog title is the extension's own name and its id matches the name (ignoring spaces, punctuation and case), so the line would only repeat it | By design (section 18). The line appears when the id differs from the name. |
| No extension is loaded and no element appears | Safe mode: the last session did not exit cleanly (`Extension\.running` exists) and no extension could be blamed | Exit AppGroup normally once, or press **Restart** in the dialog, or delete `Extension\.running`. A debugger's Stop button leaves the file behind every time |
| Extension was working and is now off | It threw 3 errors, **or** AppGroup died while it was running and `Extension\.active` named it, **or** the hang watchdog disabled it. Either way `"enabled": false` was saved in its `settings.json` | Fix the error, then turn it on from its card |
| AppGroup restarted by itself and the extension is now off | The extension blocked the UI thread for 10 s or more (hang watchdog) | Move long work off the UI thread, then turn it back on from its card. Attach a debugger to pause the watchdog |
| Only your extension was disabled after stopping the debugger | You stopped the debugger inside a call to your extension (`GroupsChanged`, `ElementCreated` or load), so the host blamed it | Turn it back on from its card. Stop the debugger while the app is idle to get safe mode instead |
| Edit in a file has no effect | Old `.json` or `.xaml` still in `Extension\<id>\` | Overwrite the files and restart AppGroup |
| No badge appears | `decorates` missing or misspelled, the class does not implement `IItemDecorator`, `GetBadges` returns `null` or a shorter array, the extension is disabled, or the popup is drawn by a popup extension (folder or nested group) | Check the manifest and the Debug output; return an array with one entry per item |
| `ItemClicked` is never called, or the item still launches | `intercepts` missing, the click was on a folder (with a folder extension enabled) or a handled nested group, or `ItemClicked` returned `false` | Check the manifest, return `true` when you handled it (section 9) |
| `Tick` is never called | The extension is a background extension (`handles: []`) | Use your own timer; `Tick` is for popup extensions |
| Tray icon stays after disabling | `CloseAll` does not remove icons, or does not forget the groups | Remove everything and clear the stored group list |
| Tray menu "Edit" does nothing | `edit` was sent the group id, or a name that no longer matches a group | Send the current group **name**. After a rename, rebuild from `GroupsChanged` |
| Tray icon or a setting ends up on the wrong group after reordering or deleting groups | Group ids are position keys. The host moves stored values to the new ids on a reorder (`RemapGroupIds`) and then calls `GroupsChanged`. An extension that cached ids will be stale | Do not cache ids; rebuild everything from the full list in `GroupsChanged`. If it still happens, report the exact steps |
| The extension is not listed in Browse | The release is in another repo than `iandiv/AppGroup`, the tag is not `agx-<id>-v<version>`, the release is a draft or prerelease, there is no `.agx` asset, the last load failed and is cached (up to 30 minutes), or GitHub's rate limit was reached | Fix the tag, repo or asset; press **Retry** after the cooldown or restart; read `Browse <repo>:` |
| An update is never offered | `repo` missing (the host looks in `iandiv/AppGroup`), the tag is not `agx-<id>-v<version>`, the release is a draft or prerelease, there is no `.agx` asset, or the last check failed and is cached | Fix the tag, repo or asset; press **Check for updates** on the Installed tab (it bypasses the cache); read `Update check <id>:` |
| The **Check for updates** button is greyed out | It is on a 30-second cooldown after each use, shared with Browse's Refresh and Retry, or a check is running | Hover it: the tooltip says "Wait Ns". The button enables itself when the time is up |
| The update downloads but is refused | The package `id` differs, or its `version` does not equal the tag version, or the asset is over 50 MB | Rebuild with matching `id` and `version`; read `Ext update download <id>:` |
| The install dialog shows no "What's new" | No changelog entry has exactly the package version (`1.2` and `1.2.0` differ), or the version does not parse | Make `version` and the changelog entry identical, and numeric |

## 16. Checklist

- [ ] `AssemblyName` ends with `.Extension`
- [ ] Manifest is named `<AssemblyName>.json`, has a valid `id`, and a raised `version`
- [ ] Manifest has `author` and a `changelog` entry with exactly this `version`
- [ ] If you publish on GitHub: `repo` is set, and the release tag is `agx-<id>-v<version>` with the `.agx` attached and the same version inside the manifest
- [ ] `iconGlyph` is set if there is no icon file
- [ ] `activation` is left out unless the extension needs the group list at launch
- [ ] `contract` is 1, or omitted
- [ ] `handles` lists the kinds you serve (`[]` for a background extension)
- [ ] Settings use `type` (`toggle`, `int`, `text`, `choice`), and the code reads non-toggle values from `OwnValues`
- [ ] Contract project reference has `Private=false`
- [ ] Extra managed dependencies are under `<AssemblyName>\` (or merged into your assembly), none is a newer version of an assembly the host ships, and no native libraries are used (the install result shows no "Not installed:" line)
- [ ] Public type implements `IAppGroupExtension` with a public parameterless constructor
- [ ] `ContainsWindow` covers every window you create
- [ ] `CloseAll` hides or removes everything you added, and a background extension forgets its groups
- [ ] Honors `Place` when set
- [ ] Every key you read or write is declared in `groupFields`
- [ ] Group-field effects happen in `GroupsChanged`, not at toggle time
- [ ] Element XAML: name starts with `<AssemblyName>.`, root is a `FrameworkElement`, `xmlns` declared, only system types, no event attributes, no fixed root width, excluded from compilation
- [ ] Elements that need a group declare `"requires": "group"` and no `home.*` placement
- [ ] You know the slot is only visible when the host shows it (no groups on Home, no items in the editor)
- [ ] An `editor.item` element keeps no state between calls and reads everything from `ctx.Item`
- [ ] If you implement `IGroupOpenHandler`, `DirectTarget` is cheap and does not rely on `Configure` having run
- [ ] `edit` and `launchall` are both sent the group name
- [ ] Badges: `decorates` is in the manifest, `GetBadges` is cheap and returns one entry per item
- [ ] Click interception: `intercepts` is in the manifest, and `ItemClicked` returns `true` only when it really handled the click
- [ ] `ElementCreated`, `GroupsChanged` and every event handler you wire are wrapped in `try`/`catch`, since each exception counts toward the 3-error limit
- [ ] Nothing in a host call blocks the UI thread for long (10 s gets the extension disabled and AppGroup restarted), and nothing recurses without a limit (a hard crash disables the extension on the next start)
- [ ] Release build produced a valid `.agx` that includes the element `.xaml` files

## 17. Limitations and known issues

- Only **one enabled extension per kind** is used. If two handle `folder`, the first found wins. That extension is also the only one asked through `IGroupOpenHandler`.
- The host only emits `folder` and `group`. A new kind needs host support.
- Decorate and intercept targets are fixed: `popup.item` and `popup.item.click`. A badge is one colored dot; there is no text or icon. Clicks on folders (when a folder extension is enabled), handled nested groups and right-click menu actions cannot be intercepted. Badges appear only in AppGroup's own popup window.
- `Tick`, `ContainsWindow` and `IsFlyoutOpen` are only used for popup extensions (`handles` not empty). They are not filtered by the enabled flag: a popup extension that is already loaded and then disabled (by the user or after errors) can still receive `Tick`, `ContainsWindow`, `IsFlyoutOpen` and `CloseAll` until AppGroup restarts. Keep your own "disabled" flag, set it in `CloseAll`, and make those members do nothing while it is set.
- `settings` support `toggle`, `int`, `text` and `choice`. They are edited only by the user on the settings page; extension code cannot write them. `groupFields` support `toggle`, `choice` and `text`.
- `SetValue` (group fields) takes `bool` or `string`, only for declared fields, and applies on Save Changes.
- The slots are fixed: `home.header`, `home.menu`, `editor.header`, `editor.footer`, `editor.customize`, `editor.item`, plus `editor.tab.<key>` for each tab your own extension declares in `tabs`. `showWhen` values are a fixed set (`always`, `hasItems`, `hasGroups`, `hasFolders`); extensions cannot add conditions or new tab areas other than Customize.
- Home slots are hidden while there are no groups. `editor.header` and `editor.customize` are hidden while the group has no items, and `editor.item` has no rows to appear in.
- Elements cannot be placed on Home if they need a group.
- The Import submenu's **TaskbarGroups** entry and the Home empty state's Import menu cannot be extended.
- Element XAML has no `x:Class`, code-behind, `x:Bind`, event attributes or custom types.
- Only one dialog can be open at a time; `ShowDialogAsync` waits for the open one to close.
- Do not stretch or restyle the host's own controls from extension code. Use `align` to place your card.
- Updates are found only through GitHub releases (section 12). The first download URL must be on `github.com`, and the package must be 50 MB or smaller. Results are cached for 30 minutes, including failures. Only **Check for updates**, **Refresh** and **Retry** bypass the cache, and they share one 30-second cooldown.
- The **Check for updates** button shows no message when there is nothing new; while it is greyed out its tooltip shows the seconds left.
- Browse lists only releases of the default repo, and its cards are sparse (release name, first line of the notes, version; no icon).
- After an unclean exit the next session starts in safe mode with every extension off, unless the host can blame one extension through `.active` (section 1).
- `.active` names the innermost active call. A hard crash that is not inside any host-to-extension call falls back to safe mode.
- A handler you wire in `ElementCreated` counts as active from pointer or key down until the next idle turn after release. This is a heuristic: a press held for a long time is blamed on the extension. It only helps **hard crashes** (stack overflow, native fault) that happen inside such a handler. A hard crash in a timer callback, an `async` continuation or a background thread is not attributed through `.active` and falls back to safe mode. A **managed** exception from any of those is still attributed by its stack trace (section 1) as long as a frame belongs to your assembly.
- Blocking the UI thread inside a host call for 10 seconds or more gets the extension disabled and AppGroup restarted (section 1). Loops on background threads, or a hang with no active host call, are not detected. The watchdog is off while a debugger is attached.
- Extensions are not isolated in a separate process (section 18).
- All extensions load into AppGroup's own load context. An assembly the host already ships (.NET, Windows App SDK, WinUIEx) comes from the host, so build against the host's versions: a newer version of a host assembly fails to load. Dependencies in the resources folder are loaded by the host only when the runtime cannot find them itself. Two extensions that bundle different versions of the same library can conflict: the first copy that is loaded stays.
- Native libraries are not loaded yet: the installer skips `runtimes` content and the host does not search for native files. The install result warns about Windows native files (section 10). Merge managed dependencies into your assembly (ILRepack or similar) instead of shipping them as separate DLLs.
- Updating an extension whose dependency DLL is loaded needs a restart of AppGroup: the old DLL is renamed to `*.old` and stays in memory until then (section 10).
- A package downloaded from a release is checked against the SHA-256 digest GitHub reports for the asset, when there is one. There is no signature check, and a package installed with **Install from file** is not checked (section 18).

## 18. Trust and security

Extensions run **in-process with the host's full privileges**. Their code can read and do anything AppGroup can: files, processes, the user's groups and their values, and anything the host process can reach. There is no sandbox.

Elements add to that:

- Element XAML is placed **inside the host's visual tree** and picks up the host's theme, so it can look like part of AppGroup's own UI.
- `ShowDialogAsync` shows the extension's own title and body in the standard AppGroup dialog. `showClose: false` hides only the Close button; the X stays. The dialog looks like AppGroup's own, so keep titles and text honest and don't imitate AppGroup's own messages.
- **An extension dialog shows "via <name>" under its title**, unless the title is the extension's own name, which would only repeat it. The host adds the line and the extension cannot change or remove it. When the extension's id differs from its name (ignoring spaces, punctuation and case), the id is added in brackets, "via <name> (<id>)", and the line is shown even when the title matches. The name comes from the manifest, so it is not proof of who wrote the extension; the id matches the folder the user can find on the Extensions page.
- Element code runs in `ElementCreated` with full trust, like the rest of the extension.
- An extension that `decorates` sees the path and arguments of every item in every popup, and one that `intercepts` can stop any left-click from launching its item. Treat both like the rest of the extension: they run with full trust. The install dialog lists both under **This extension**, so the user sees them before installing.

The install dialog asks the user to confirm that they trust the extension and its author. `author` and `website` are written by the package author and are not verified by AppGroup. Updates go through the same dialog and the same confirmation, but they are fetched from the repository named in the **manifest of the installed version** (`repo`), so an extension decides where its own updates come from. The Install and Update dialogs show that repository ("Updates come from github.com/owner/name", a link) above the trust checkbox, so the user confirms where updates come from as well as the content. It is the `repo` of the **package being installed**, and it decides every later update. When an update changes it, the dialog adds a warning line naming the old and the new repository. The repository is declared by the package like `author` and `website`: the dialog shows it but AppGroup does not verify who owns it. The download itself is limited to `github.com`, and the package `id` and `version` are checked against the release (section 12). A package downloaded from a release is compared with the SHA-256 digest GitHub reports for that asset, and a mismatch is refused. This catches a corrupted or altered download, not a bad release: GitHub computes the digest from whatever file was uploaded, so a compromised release or repository is still installed like any other update. A release whose asset has no digest, and a package installed with **Install from file**, are not checked. There is no signature check.

Install `.agx` packages only from sources you trust. Treat an `.agx` like an installer, not like a theme.