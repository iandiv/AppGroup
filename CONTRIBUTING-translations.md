# Translating AppGroup

Thank you for helping! You do not need to write any code. Each language is one JSON file in `AppGroup/Languages/`.

## Add a new language

1. Fork the repository.
2. Copy `AppGroup/Languages/en.json` to `AppGroup/Languages/<tag>.json`. The tag is a [BCP-47](https://www.iana.org/assignments/language-subtag-registry) code such as `de`, `pt-BR` or `zh-TW`.
3. Edit the `_meta` block:
   ```json
   "_meta": {
     "name": "Deutsch",
     "tag": "de",
     "direction": "ltr",
     "status": "draft",
     "authors": ["your GitHub name"]
   }
   ```
   - `name` is the language in its own language. It is what the picker shows.
   - `tag` must match the file name.
   - `direction` is `ltr`, or `rtl` for Arabic, Hebrew, Persian and Urdu.
   - `status` is `draft` for a new file. A native-speaker reviewer changes it to `reviewed`.
4. Translate the values. Never change the keys.
5. Delete any key you do not want to translate yet. Missing keys fall back to English. Do not leave a value empty.
6. Run the check and fix what it reports:
   ```
   python tools/check_languages.py AppGroup/Languages
   ```
7. Open a pull request. CI runs the same check.

## Improve an existing language

Edit the file, run the check and open a pull request. Change `"status"` to `reviewed` only if you are a native speaker and have read the whole file.

## Rules

- **Placeholders** such as `{0}` and `{1}` must stay exactly as in English. You may move them within the sentence. `{0:t}` is a time format; keep it as written.
- **Do not translate:** the product name `AppGroup`, file names, file extensions (`.agx`, `.agz`), command-line flags and the names `GitHub` and `TaskbarGroups`.
- **Line breaks** are written `\n`. Keep them where English has them.
- **No HTML or markup.**
- **Plurals:** AppGroup does not use plural rules. Where English needs singular and plural, there are separate keys (for example `TbgImportedOne` and `TbgImportedMany`). Translate each one on its own.
- **Keys are never renamed.** If a key looks wrong, open an issue.
- Keep text about as long as the English. Long text can be cut off in small windows.
- Use the wording Windows uses in your language for terms such as Settings, Taskbar, Properties and Open File Location.

## Testing your file

Build AppGroup and copy your file next to the exe in `Languages/`. Pick the language in Settings, or start the app with the environment variable `APPGROUP_LANG=<tag>`. Look through Home, Edit Group, Extensions, About, the tray menu and the dialogs. Send screenshots of anything cut off.

## What the check does

- The file is valid JSON and `_meta` is complete, with a `tag` equal to the file name.
- Values are strings and are not empty.
- Placeholders match `en.json`. A mismatch fails.
- Keys that are not in `en.json` give a warning.
- It prints coverage per language. Missing keys do not fail.
