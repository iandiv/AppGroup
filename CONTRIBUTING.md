# Contributing to AppGroup

Thanks for helping. This page covers how to get an extension listed in **Browse**, and how to propose changes to AppGroup itself.

- **Found a bug or want a feature?** Open a [GitHub Issue](https://github.com/iandiv/AppGroup/issues).
- **Have a question or an idea to discuss?** Use [GitHub Discussions](https://github.com/iandiv/AppGroup/discussions).
- **Want to write an extension?** Read the [AGX Developer Guide](AGX_DEVELOPER_GUIDE.md) first. This page only covers the submission process; the technical rules are in the guide's [Submit to Browse](AGX_DEVELOPER_GUIDE.md#submit-to-browse) section.
- **Want to translate AppGroup?** No code needed. Each language is one JSON file. See [CONTRIBUTING-translations.md](CONTRIBUTING-translations.md).

## Submit an extension to Browse

The **Browse** tab of the Extensions page lists releases published in this repository (`iandiv/AppGroup`). An extension appears there only when a maintainer publishes a release for it here. You do not need to publish anything yourself: you submit the source in a pull request, a maintainer reviews it, builds the `.agx` from the reviewed source, and publishes the release.

You can always share a `.agx` in any other way (users install it with **Install from file**). Only the listing in Browse goes through this process.

### Why we review

Extensions run inside AppGroup with the same privileges as AppGroup itself. There is no sandbox, and installing one only asks the user to confirm that they trust the author (see [section 18 of the guide](AGX_DEVELOPER_GUIDE.md#18-trust-and-security)). Browse is the place where users expect an extension to have been looked at, so every listed extension is built from source that a maintainer has read. AppGroup shows a **Reviewed by AppGroup** check mark on the settings page of extensions that are bundled or downloaded from this repository; **Install from file** never gets it.

### How it works

1. **Build and test your extension.** Follow the [guide](AGX_DEVELOPER_GUIDE.md), check the [checklist (section 16)](AGX_DEVELOPER_GUIDE.md#16-checklist), and test the `.agx` with **Install from file** ([section 13](AGX_DEVELOPER_GUIDE.md#13-install-and-test)).
2. **Open a pull request** that adds your source under `Community/<Name>.Extension/` (see below).
3. **Review.** A maintainer reads the code and may ask for changes.
4. **Release.** After merge, a maintainer builds the `.agx` from the merged source and publishes the release `agx-<id>-v<version>`. Your extension then shows up in Browse (the list can take up to 30 minutes to refresh).

### What the pull request contains

```
Community/
  MyExt.Extension/
    MyExt.Extension.csproj
    MyExt.Extension.json        manifest
    MyExt.Extension.cs          source (plus any .xaml, icon, resources)
```

- Source only. **Do not commit** `bin/`, `obj/`, a built `.agx` or other binaries. The release is always built from source by a maintainer.
- Folder, project and manifest names follow the guide ([project layout](AGX_DEVELOPER_GUIDE.md#2-project-layout), [manifest](AGX_DEVELOPER_GUIDE.md#4-manifest)): the assembly name ends with `.Extension` and the manifest is `<AssemblyName>.json`.
- Do not add your project to `AppGroup.csproj`. Only the built-in extensions are embedded in AppGroup.exe; community extensions are installed from Browse.
- Leave `repo` out of the manifest, or set it to `iandiv/AppGroup`. Updates are fetched from the `repo` of the installed version, so a listed extension must get its updates from here.
- Set `author`, `website` (optional) and a `changelog` entry whose version equals `version`.
- Your name and the extension's license must be clear. By opening the PR you confirm that you wrote the code or have the right to contribute it, and that it can be distributed under the repository's license.

### Release name and notes

Browse has no icon and no manifest-driven card. It shows the **release name** as the title and the **first line of the release notes** as the description (HTML comments such as `<!--agxrelease-->` are skipped). In your PR description, write:

- **Release name:** a short, plain name (for example `Show on Tray`).
- **First line of the notes:** one sentence on what it does.

The maintainer uses both when publishing the release.

### What reviewers check

- The manifest matches what the code does. `decorates`, `intercepts`, `elements`, `tabs` and `activation` are declared only when needed, because the install dialog lists them to the user.
- No network access, file access or data collection that the description does not mention.
- Dialogs are honest: no imitation of AppGroup's own messages ([guide section 18](AGX_DEVELOPER_GUIDE.md#18-trust-and-security)).
- Nothing blocks the UI thread for long, and event handlers are wrapped in `try`/`catch` ([guide sections 14 and 16](AGX_DEVELOPER_GUIDE.md#14-debugging)).
- Dependencies are managed, sit in the extension's resources folder, and none is a newer version of an assembly the host ships. No native libraries.
- The code is readable. Obfuscated or minified code is not accepted.

### What gets declined

- Anything that hides what it does, runs code downloaded at runtime, or collects data without saying so.
- Extensions that copy, impersonate or mislead users about AppGroup or another extension.
- Prebuilt binaries in the PR.
- Extensions that duplicate an existing listed extension without a clear reason.

### Updating a listed extension

Open a new PR that changes the source, raises `version`, and adds a `changelog` entry with the same version. See [Publish updates](AGX_DEVELOPER_GUIDE.md#publish-updates-github-releases) for how versions and tags work. After merge, a maintainer publishes `agx-<id>-v<new version>`. Users then see the update in the app. Earlier releases stay published, because users can go back to them from the extension's settings page.

### Removing an extension

Open an issue or a PR that deletes the folder. The maintainer takes the release down. Users who already installed it keep it until they uninstall it.

## Changes to AppGroup itself

For anything larger than a small fix, open an issue first so we can agree on the approach before you spend time on it. Keep each pull request to one change, and describe what you tested.