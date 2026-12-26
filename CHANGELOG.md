# Changelog

## [2.4.0] — 2026-12-27

### Upgrade notes

- **When upgrading**, run **Check tables** on existing configs. `LocalizationFileParser.Parse` now requires a `translations` object and rejects duplicate properties, malformed JSON and nested translation values. Use `{"translations":{}}` for an empty table. Numeric values use invariant formatting. `LocalizationAssetTable.RenameKey` throws on conflict.
- **Runtime** keeps the original label while its set loads. Loading or releasing a chapter no longer refreshes unrelated labels or replays language events. For reloads, provider changes and active set changes use `LocalizationRuntime.Changed`. `Localization.OnLanguageChanged` now reports initialization and actual changes to the Main selection.

### Player language packs

- Enable **Settings → Language packs** to export text templates and let players add a language or override Main translations after release. A new initialization picks up valid files and keeps bundled fallback text and assets.
- Import local JSON from Android or WebGL with **Language Pack Importer**. Games with their own storage can supply documents through `LocalizationRuntimeOptions.LanguagePackJson`.

### Sources and migration

- Open **Sources** next to the set selector to inspect connections, find missing tables, locate files, edit appearance and choose when to load a set in the selected channel.
- **Languages** can add a language to several channels and select tables per set with one Undo. **Sources** filters individual tables, displays results in batches and replaces Resources links without editing files.
- After migrating Main's Common text table, **Languages** can create or reuse a matching Resources JSON when you add a language. Existing projects keep their previous behavior by default.
- Migrate texts, asset tables and language appearance to local Addressables. The wizard packs by language by default and offers separate groups by language and set or manual destinations.
- The migration preview distinguishes direct C# path references, possible matches and unresolved Resources calls. Open a source line or locate a matching asset from the results.
- Split text entries while retaining entry IDs. Review C# calls, opt into individual fixes and restore changed files from a checkpoint.
- **Migration and text splitting** preview local backup size and available space. Settings can recover an interrupted operation after checking for conflicts. Code, scene and prefab review for a text split is cancellable.
- Shorten temporary file names and use a shorter migration destination when needed on Windows. The preview warns about changed destinations and blocks paths that cannot be backed up.
- Keep a single Google Sheets link when a table spans Resources and local Addressables. The player validates updates through the configured providers and falls back to the verified cache if a pending file contains invalid UTF-8.

### Diagnostics and editor

- **Diagnostics → Entry lookup** traces a saved key or the current Play Mode result, including fallback, wrong asset type, language packs and Google Sheets. Open **Why?** in Coverage to inspect the affected language.
- **Check tables** finds invalid built-in tables and conflicting keys before a build or local Addressables migration. The build check covers the startup config. Renames now reject occupied keys across connected tables, including empty asset slots.
- **Coverage** shows the channel and set selectors only in **Overview**. Both subtabs in **Translations** and **Tools** share these settings. The Tools subtabs stay visible while scrolling.
- **Coverage** and **Diagnostics** share the same summary cards. Find script references under **Coverage → C# Usages**. The subtab shows the number of unavailable calls. Return from a key lookup without losing the rename draft.
- **Languages**, **Appearance** and **Sources** keep page controls above the groups they affect. Empty text and asset tables show the first key field directly in the editor.
- **Auto Localize**, **Google Sheets** and **CSV** highlight the next action as you work. Review scanned keys and imported data in separate panels.
- Save and discard text and asset edits without scrolling past every language. The editor keeps its built-in tabs in one row at 700 px. Expand individual languages to edit details. CSV preview shows how many changes will be applied across all filters.

### Runtime and performance

- Added `Localization.GetFromSet` and `HasKeyInSet` for loaded Main sets. Fixed waiting for concurrent load operations in WebGL.
- Large built-in JSON tables and Sheets processing run off the Unity thread where supported. The runtime can load two adjacent built-in text tables together and still applies fallback priority in order. Custom providers and media loads remain sequential within a set.
- Reuse key selections across tables and fallback languages. For eligible local tables, the player can validate a Sheets update using an index prepared at build time without loading every language first.
- Reduce repeated validation at startup, reuse prepared text when another set opens or closes and skip locale resolution for literal text.
- Rejected Resources roots no longer stay registered at their address. Releasing a borrowed clip no longer waits for an external load unless an owner requested unloading.

## [2.3.2] — 2026-12-10

- **Tools → Google Sheets → All tables** shows worksheet links and key counts, previews sync conflicts across tables and lets you publish selected release changes.
- Before publishing, Unity checks the working worksheet again. If new incoming changes need review, the affected table is skipped.

## [2.3.1] — 2026-12-07

- Publish approved Unity translations to a separate release worksheet. **Publish…** reloads the current bindings after working-sheet sync and previews the selected changes before writing.
- Optionally update Resources text tables from Google Sheets in the player. Choose **Off** (default), **In background** to apply updates on the next launch, or **Wait at every launch**. Offline, the player uses a verified cache or the bundled translations.
- Paste a worksheet link, published CSV or compact address. The editor displays the file or publication ID and tab ID in the editable field. The **Copy** menu provides the full link and individual IDs.

## [2.3.0] — 2026-12-06

- Sync a Resources text table with a Google Sheets worksheet from the Unity editor. Preview changes in both directions, resolve conflicting translations and preserve entry IDs on rename. On Windows, sign-in persists across editor restarts for the same project.
- Switch between Text and Assets in Translations. Find asset entries by key or assigned object name, show previews below or beside language fields, and copy an entry ID from its context menu. Search results identify the source table when it differs from the selected table.
- Review CSV imports in Tools before applying them. Auto Localize now groups scanning, preview and application into separate steps.

## [2.2.2] — 2026-12-03

- Fixed compilation with spine-unity 4.0. Unity enables the optional Spine integration for spine-unity 4.1.x and 4.2.x. Core text localization works with other Spine versions and in projects without Spine.

## [2.2.1] — 2026-12-02

- Select a table or folder in Translations and keep the nested key tree. A table with the same name as its set appears once.
- Browse recognized calls in C# Usages and search by key, method or file. While renaming a key, find calls by its saved name and return to the draft. Custom methods can specify the key argument, for example `Bind:2`.
- Coverage checks scripts automatically and shows unavailable keys first when it finds any. Both views share the scan. Rescan reads the scripts again.
- The runtime API and saved data format are unchanged.

## [2.2.0] — 2026-12-01

- Find a text entry by its translation, key or ID across the channel. Browse JSON tables by folder, edit several entries and save the drafts together. Tab moves between languages.
- Preview fallback as you type. Open a Coverage issue at the affected entry and language. Run an optional C# key check before renaming a key.
- Choose startup or on-demand loading in Settings. Active localized components share a set and release it after its last owner leaves. Use Content Set Preloader to start loading earlier.
- Auto Localize now restores the entry ID when redoing a newly added scene component on Unity 2021.3.
- Addressables is optional. Install it and connect a voice table from Settings, or continue using Resources. Existing 2.1 project configs and JSON tables keep their format.

## [2.1.0]

**Upgrading from 2.0.2 requires manual setup and changes to game scripts.** Back up the project and record profile settings before replacing the package. [Upgrade steps](README.md#upgrading-from-202)

- One project configuration defines the languages. Channels can select independent languages for subtitles and voice. Content sets control startup and on-demand loading and can share sources across owners.
- Setup, Languages, Appearance, Translations and Assets work on the same configuration. The editor supports stable entry IDs, explicit JSON and asset sources, CSV preview, coverage and live resource diagnostics.
- Replace the old config and reconnect existing JSON and asset tables. Reassign explicit bootstrap references. Select language codes on existing local typography overrides and language events.
- Wait for startup, language changes and reloads through the async API. Custom loaders implement `ILocalizationSourceProvider`. The Resources provider ships with the package.
- Format values using the resolved translation language by default. Plural rules cover regional variants and fractional counts, and templates support explicit form selectors.

## [2.0.2] — 2026-10-10

- Fixed the Play Mode language dropdown creating and focusing a Game View when only Device Simulator was open.
- Added a language selector to Device Simulator's Control Panel.
- Recover Game View menus after window changes, prevent duplicate elements, clean up on Play Mode exit and assembly reload, and apply position changes while playing.

## [2.0.0] — 2026-08-27

### Изменения
- Reworked editor and inspector of localization components.
- Added an optional Spine integration with localized attachment replacement, complete atlas-page replacement, multi-page targeting, previews, validation, and region extraction tools.

## [2.0.0-alpha.1] — 2026

The 2.0 package breaks compatibility with 1.x. See the [archived migration guide for 2.0.2](https://github.com/RenKOFFF/Simply-Localize-Localization-System-for-Unity/blob/2.0.2/README.md#migration-from-v1).

### What's new

- **Per-language folder structure** — replaces the single `localization.json`. Each language has its own folder with multiple JSON files that get merged at runtime.
- **`LanguageProfile` ScriptableObject** — single source of truth for a language: identity, font (TMP + legacy), font fallback, typography, spacing, layout/direction, per-language fallback chain.
- **Generic asset API** — `Localization.GetAsset<T>(key)` works for any `UnityEngine.Object` type. No more separate `GetSprite`/`GetAudio` methods.
- **`LocalizationAssetTable` ScriptableObject** — one asset table per language, drag-and-drop, supports any asset type per entry.
- **Per-language fallback chains** — `uk → ru → en (global)`, with cycle protection.
- **Pluralization** — built-in rules for Germanic, Slavic, Romance, East Asian and Arabic plural forms via `{N|form1|form2|...}` syntax.
- **Indexed and named parameters** — `{0}`, `{playerName}`, mixed.
- **DI-friendly** — `LocalizationManager` is fully public; can be instantiated and injected via VContainer / Zenject without using the static `Localization` facade.
- **Rewritten editor window** with 8 tabs:
  - **Translations** — virtualized tree, search, multi-select, inline editing, undo/redo, key rename with reference updates in scenes/prefabs.
  - **Assets** — virtualized tree, dynamic type filters, inline previews per language, search, undo/redo, rename.
  - **Languages** — language list with content type badges and fallback chain display, create / add existing / remove.
  - **Profiles** — embedded inspector for editing language profiles in place.
  - **Coverage** — per-language coverage bars and warnings (missing translations, parameter mismatches).
  - **Auto Localize** — bulk-add `LocalizedText` to all text components in a scene.
  - **Tools** — CSV import/export, sort, find unused keys.
  - **Settings** — key conversion mode, logging.
- **Extensibility via interfaces and TypeCache discovery:**
  - `IAssetPreviewRenderer` — custom previews for any asset type
  - `IAssetTypeFilter` — custom filters in the Assets tab
  - `ILocalizationDataProvider` — custom data sources (Addressables, remote, etc.)
  - `[LocalizationEditorTab]` attribute — add custom tabs to the editor window

### Components

- `LocalizedText` — TextMeshPro and legacy `Text`
- `FormattableLocalizedText` — runtime parameters via `SetArgs` / `SetArg` / `SetParam` / `SetParams`
- `LocalizedSprite` — `Image` and `SpriteRenderer`
- `LocalizedAudioClip` — `AudioSource`
- `LocalizedEvent` — invoke language-specific `UnityEvent`s
- `LocalizedProfileOverride` — per-component override of profile sections
- `LocalizedAsset<T>` — generic base for custom localized asset components

### Removed

- Old `LocalizationText`, `FormattableLocalizationText`, `LocalizationImage` components (renamed to `Localized*`)
- `Localization.SetLocalization()` (renamed to `SetLanguage`)
- `Localization.GetSprite()` / `GetAudio()` (replaced by generic `GetAsset<T>()`)
- `text.TranslateByKey()` / `text.SetValue()` runtime methods (replaced by Inspector key + `Key` property + parameter methods)
- Per-language `hasText` / `hasSprites` / `hasAudio` flags (now scanned automatically from real table contents)

---

## Legacy 1.x history

The 1.x series of Simply Localize was a different architecture (single JSON file, enum-based keys, separate sprite/audio APIs). The history is kept here for users migrating from older versions.

## [1.6.5] - 04.10.2025
- Optimized the `SetLanguage(string)` method
- Fixed a bug with `FormattalbeLocalizationText`

## [1.6.4] - 25.08.2025
### Added
- Added the ability to change the key from the code.

## [1.6.3] - 17.08.2025
### Added
- Automatic sorting, grouping of keys and translations in the editor.
- Added functionality for creating your own localization components.
- Added a new localization component for `Sprite Renderer`.
- New function buttons: `Set translation` and `Replace to *component*` for text components.
- Example of using an asset.
- Ability to change the default language via the language selection drop-down list + the ability to disable this functionality.
- Automatic creation of a new language on first launch.
- Ability to disable font replacement when changing the language.

### Fixed
- Reworked logic for sprite localization.

### Changed
- Reworked logic for searching for a key in the localization component.

## [1.6.2] - 11.07.2025
### Fixed
- Fixed a bug with Layout. After exiting maximize mode for any window, the layout was reset to default results.

## [1.6.1] - 28.05.2025
### Changed
- Resource saving logic has been reworked.
- Overall editor performance has been improved.
- All auxiliary buttons have been removed: 'Load from JSON', 'Save to JSON' and 'Generate Keys'.

### Fixed
- Sprite localization has been improved: a bug has been fixed that caused keys to disappear in some languages

## [1.6.0] - 22.05.2025
### Added
- Automatic keys loading when clicking "Load From JSON" button
- Full support for multiline translations
- New language switch handling that removes focus from translation fields

### Updated
- Completely redesigned editor window UI
- Improved text rendering for better readability
- Optimized performance when working with large localization sets

### Fixed
- Minor layout issues in dark/light themes
- Rare case of duplicate key generation

## [1.5.5] - 2025-02-10
### Added
- Added popup window for installing "Unity Localized App Title" package.

## [1.5.4] - 2025-01-26
### Updated
- Updated Logging: changed args to string and added log types.

## [1.5.3] - 2025-01-20
### Updated and changed
- Added real-time update for game window dropdown.

## [1.5.2] - 2025-01-20
### Updated and changed
- Fixed bug with transition between text localization types (Formattable to Base and back).
- Added localization update in editor + setting for this.
- Fixed Logger.
- Remove reinitialization of languages.

## [1.5.1] - 2025-01-20
### Updated and changed
- Updated the language change window in the game view.

## [1.5.0] - 2025-01-19
### Updated and changed
- Removed enum keys. Now they are stored as strings.
- Updated the way of adding keys. Now it is possible to add keys from the input field.
- Added the ability to change the current language at runtime from the inspector.

## [1.4.1] - 2024-12-19
### Changed
- Updated the namespaces for the asset.
- Updated the installation instructions.
- Added image localization component.
- Added logging settings.
- Added localization menu options.

## [1.4.0] - 2024-12-19
### Updated and changed
- Got rid of duplicates for TMP and Legacy components.
- Updated search in the list of keys.
- Updated the validator of the input text.
- Added `WindowEditor` for editing keys.

## [1.3.4] - 2024-10-12
### Updated and changed
* Updated KeyGenerator. Now it also deletes .meta files. 
* Added error handler for situations when there is a conflict of LocalizationKey.cs files.
* Added asset update after adding a key via the LocalizationText component.
* Updated documentation.

## [1.3.3] - 2024-10-09
### Added
* Added the ability to change default values for Formattable components from the inspector.

## [1.3.2] - 2024-09-27
### Fixed
* Replaced the body of the SetValue method for FormattableLocalization components. Now it can accept multiple values.

## [1.3.1] - 2024-08-28
### Fixed
* Fixed a bug where Formattable components were not automatically updated when changing the language.

## [1.3.0] - 2024-08-20
### Changed
* The logic of constructing localization keys has been changed. Now the keys will be stored in the Assets folder, and not in Packages as before. This will help avoid errors and constant recompilations.

## [1.2.5] - 2024-08-19
### Added
* Added the ability to add multiple keys at once.

## [1.2.4] - 2024-07-27
### Added
* Added the ability to change the language at runtime.
* Added documentation in README.MD file.

### Changed
* A small restructuring of methods was made: TryGetKey() and TryGetTranslatedText() were moved from the LocalizationText components to the Localizaton class.

### Bug fixes
* Fixed a bug where when switching fonts it was impossible to return to the original font version.

## [1.2.3] - 2024-07-27 
### Added
* Added the ability to add a new key directly through the input field.

## [1.2.2] - 2024-07-27 
### Added
* Added search field to search for keys. Thanks to https://github.com/roboryantron for providing the search field asset - ***UnityEditorJunkie***.
* Added comments for generated keys.
* Added additional check for created keys. Now when creating a new key and when duplicating keys, the last key will receive the number 2 at the end.

## [1.2.1] - 2024-07-25 
### Changed
* Added the ability to set a default language in the LocalizationKeysData asset. 
* The LocalizationKeysData asset has been moved to the Resources folder for easy access.

## [1.2.0] - 2024-07-23 
### Changed
* Added global localization template generation. Now there is only one .json file with translations and it is generated mainly from code. To work, just add the translations themselves to the created file.
### Removed
* Removed check for "Sample" key. Now this key is not required to be stored and can be easily replaced with any other or deleted.

## [1.1.0] - 2024-07-22 
### Changed
* Updated the logic for creating LocalizationKeysData asset.
* The way enum is serialized has been changed. Now enum values are implemented as strings. (Thanks for asset https://github.com/cathei).

### Added 
* Added the ability to quickly mark formatted keys with #F.
* Added new assembly definition for generated keys.
