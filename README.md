# Simply Localize

![Simply Localize Banner](docs/images/simply-localize-banner.png)

Simply Localize translates text and Unity assets. A project can use one language for its menus and subtitles and another for voice. Small games can keep everything in the default channel and content set.

[Русский](README_RU.md) · [Changelog](CHANGELOG.md)

[Installation](#installation) · [Quick start](#quick-start) · [Sources](#sources-and-updates-after-release) · [Editor](#editor-window) · [Runtime API](#runtime-api) · [Formatting](#pluralization--parameters) · [Upgrading](#upgrading-from-202)

## Installation

**[Simply Localize 2.4.0](https://github.com/RenKOFFF/Simply-Localize-Localization-System-for-Unity/releases/tag/2.4.0)** · Unity 2021.3+

When upgrading, run **Diagnostics → Entry lookup → Check tables** to check existing translations and assets. See the [changelog](CHANGELOG.md) for changes to JSON validation and language events.

### Via OpenUPM

**Option A — OpenUPM CLI** (recommended):

```bash
npm install -g openupm-cli
openupm add com.renkoff.simply-localize
```

**Option B — manually via `Packages/manifest.json`**:

1. Add a scoped registry entry:

```json
{
  "scopedRegistries": [
    {
      "name": "OpenUPM",
      "url": "https://package.openupm.com",
      "scopes": [
        "com.renkoff"
      ]
    }
  ],
  "dependencies": {
    "com.renkoff.simply-localize": "2.4.0"
  }
}
```

### Via Package Manager (Git URL)

In **Package Manager → +**, choose **Install package from Git URL** and paste the following URL.

```text
https://github.com/RenKOFFF/Simply-Localize-Localization-System-for-Unity.git?path=/src/SimplyLocalize#2.4.0
```

## Quick start

1. Open **Window → Simply Localize → Localization Editor**. In Setup, select the languages, choose default and fallback, then click **Create localization**. Setup creates `Assets/SimplyLocalize/Resources/SimplyLocalizeSettings.asset`.
2. Keep **Main / Common** selected. In **Translations**, add `Menu/Play`, enter a value for each language, and save.
3. Add `LocalizedText` to a TMP or legacy Text object and select the entry. Enter Play Mode and switch the Main language to check both values. Use **Translations → Assets** for sprites and audio clips.

![Translations showing Menu/Play in three languages](docs/images/translations-main.png)

**Already have translations?** Select the channel and content set, then click **Sources** next to the set selector. Click **+ Connect** beside the language, choose the JSON or asset table and register the keys. In the Unity editor, **Reload from disk** rereads JSON after external edits.

A **channel** chooses a language. A **content set** groups entries loaded together. If only English voice exists, create an independent Voice channel with `en` and connect the set containing the clips. Keep subtitles in Main with `en` and `ru`. For a chapter the game loads later, enable its set for that channel and acquire it when entering the chapter.

### JSON File Format

```json
{
  "translations": {
    "UI/MainMenu/Play": "Play",
    "UI/MainMenu/Quit": "Quit",
    "Game/Score": "Score: {0}",
    "Game/Coins": "You have {0} {0|coin|coins}",
    "Dialogue/Greeting": "Hello, {playerName}!"
  }
}
```

## Sources and updates after release

A source identifies a table for a language. Its provider loads and releases the data. A set can have multiple tables. Defining the same registered key in two base tables for the same set and language causes a duplicate-key error.

| Goal | Setup |
| --- | --- |
| Ship menus and small tables with the game | Keep **Main / Common** and **Resources**. Setup creates the initial JSON files. |
| Load voice or art by chapter | Create a [separate set](#chapter-voice-with-addressables), choose **When needed** and acquire it before showing the screen. Choose **By language and set** in the [migration wizard](#migrate-a-project-to-local-addressables) for separate bundles. |
| Publish text fixes after release | Link a release worksheet in [Google Sheets](#google-sheets) before building. **In background** shows local text immediately and applies verified updates on the next launch. |
| Let players add languages or fix individual lines | [Export a template](#player-language-packs) in **Settings → Language packs**. |

### Player language packs

Players can install several packs together, for example a new Polish translation and a Russian correction. A file can cover **all content sets in Main**, including chapters loaded on demand. Other channels keep their own text, even when they follow Main’s language.

![Exporting a Polish translation template with English fallback in Settings](docs/images/language-packs.png)

1. In **Settings → Language packs**, enable **Load packs in Main** before building. Set **Template** to **Add language** or **Override translations**. **Advanced** fields fill in automatically.
2. Click **Export template…** and share the `.slang.json` file. Translate only `value`. Keep IDs and placeholders intact. Leave untranslated lines blank.
3. On desktop, copy the translation to `LocalizationLanguagePacks.DirectoryPath` and restart. On Android and WebGL, connect an import button to `LanguagePackImporter.PickFile()`.

Build the language menu after initialization.

```csharp
var runtime = await Localization.InitializeAsync(config);
foreach (var code in runtime.GetAvailableLanguages())
    Debug.Log($"{runtime.GetLanguageDisplayName(code)} ({code})");
// When the player selects a language, await Localization.SetLanguageAsync(code).
```

Use one file per language, up to 2 MiB each, 32 files and 8 MiB total. For a custom picker, call `ImportJson(json)` and handle `OnInstalled` and `OnError`. For custom storage, `LocalizationRuntimeOptions.LanguagePackJson` replaces folder discovery. See the [Russian pack guide](docs/LANGUAGE_PACKS_RU.md) and [platform matrix](docs/LANGUAGE_PACK_PLATFORMS_RU.md).

To rescan packs, restart or call `Localization.InitializeAsync(config, ...)`. Use `Localization.ReloadAsync()` for Main and FollowMain or `Localization.Runtime.ReloadAsync(channelId)` for an independent channel. Reload keeps the current packs and skips Sheets sync.

## Editor Window

[Before and after screenshots](docs/EDITOR_REVIEW_RU.md) show each screen at two window sizes.

The window edits one project configuration. Select a channel and content set for content
work; this Editor selection does not change the language of a running game.
Setup starts with Main/Common. Add independent or FollowMain channels only when needed.

### Translations Tab

With several connected text tables, use the **Table** selector above the key list to browse a folder or table. Search still covers the whole channel. Clear the query to return to the selected table. Adding a key there registers it with an empty value in that table's default language file (or its first available language). Matching Resources paths such as `en/Story/Chapter03` and `ru/Story/Chapter03` appear as one table. Existing translations keep their original files.

Choose an entry in the searchable, virtualized list, then edit its language values and
description in the detail pane. Direct values and fallback results are shown separately.
Expand **Source** next to a translation to inspect its address. **Save changes** commits the draft. **Discard** cancels the current edit. When other entries have drafts, **Save all** includes those drafts and **Discard current** keeps them. Moving between contexts with pending edits
offers Save, Cancel or Discard. Reload from disk reads external JSON edits.

Renaming or moving an entry keeps its ID. Components bound by ID do not require scene
or prefab rewrites; string lookups still depend on their channel/set/key.
Notes are keyed by EntryId in `Assets/SimplyLocalize/Editor/Notes/<config GUID>.json`,
outside runtime Resources. Conflicts and external changes stop a stale save.

### Translations → Assets

Open **Translations** and switch from **Text** to **Assets**.

Select a table to browse its key tree. Search across the current content set by key or
assigned object name. Next to **Preview**, click **Below** to show images under each field
(the default) or **Beside** for a compact list. The editor remembers your choice for this project.
Portrait and landscape images keep their proportions as the window resizes. Expand **Source details**
for source addresses, preview type, and direct binding actions. Right-click a
key to copy its entry ID. Adding a key in a specific table registers it there.
Native table edits support Unity Undo/Redo.

### Languages Tab

Use **Available** to enable a language for the selected channel. Expand a row to change the language name, system mapping or fallback. **Remove from project** affects all channels.

For multiple sets or channels, **Languages → Add language** shows a plan before writing. Select channels and a fallback per channel. Check **Create** for new JSON or **Reuse** for an existing file. Uncheck a table to skip it. Shared sets appear once. One **Undo** reverses the addition.

![Adding German to Common and Levels with channel and fallback settings](docs/images/add-language-plan.png)

After migration, opt in to new JSON in Resources. When Common has a unique path, **Create or reuse Common.json for new languages in Main** can preselect that file. Check Sheets columns, then rerun **Settings → Content delivery** and rebuild Addressables. Connect custom providers and paths without an identifiable language pattern in **Sources**.

Search the language catalog by names or standard codes, or add a custom language.
Choose a channel's available languages, default and fallback from the project catalog.
The window shows built-in, custom or generic plural-rule status; a language name does not
guarantee dedicated plural rules or font coverage. Sources are registered explicitly;
removing a definition does not silently delete translation files.

### Appearance Tab

Language identity and presentation are separate. Create or connect a
`LocalizationAppearance` source and edit fonts, typography, spacing, direction and layout
in the window. The project config stores its address, not direct references to all fonts.

### Coverage Tab

Coverage reads the selected channel/set's registered sources. It distinguishes direct,
empty, whitespace-only and fallback values, and checks parameters and plural forms.
Unregistered keys are reported separately; failed or malformed sources make the check
incomplete. Asset presence alone does not prove compatibility with every component type.
The check does not change runtime state.

Open **By language** to compare direct translations, fallback and unavailable entries. Click **Open** to edit the affected language or **Why?** to see how the saved entry resolves in [Diagnostics](#diagnostics-tab). **Check saved data** excludes drafts. To include pending changes, use the button showing the number of drafts, for example **Save 2 drafts and check**.

#### C# Usages

Open **Coverage → C# Usages** to search game scripts under Assets for the current build target. The search covers the project. Channel and content set selectors appear only in **Overview**, which keeps your selection and filters when you switch back.

Coverage starts the scan automatically. If a literal key is missing or has the wrong type, the subtab shows the number of affected calls and opens **Unavailable keys**. Choose **All calls** to include the rest. Search by key, method or file and click a result to open the call site. **Rescan** reads the scripts again. Built-in checks cover `Localization.Get`, `HasKey` and `GetAsset<T>` in Main's default set. Under **Custom lookup methods**, enter `GameText.Get` for a first-argument key or `Bind:2` for a second-argument key, then rescan. Wrapper keys can match any set.

Before saving a rename, click **Find usages in C#** to open the same list filtered by the saved key. The same action is in the key's context menu. **Back to text** or **Back to assets** returns to the unsaved edit. Calls through aliases or imported static methods may be missed. Use the **Dynamic calls** filter to inspect computed keys. The scan includes conditional branches in the selected scripts.

### Auto Localize Tab

Scan selected scene objects for TMP/Text, review generated keys and bindings, then apply.
Choose how prefab instances are handled: skip, instance overrides or prefab assets.
The operation records stable entry IDs and joins scene changes with translation-file Undo.
After an assembly reload, scan/CSV input is retained but a fresh preview is required.

### Tools Tab

#### Google Sheets

1. Enable the Google Sheets API in your Google Cloud project, configure the OAuth consent screen and create a **Desktop app** OAuth client. If the app is in testing, add the translator's Google account as a test user. Download the client JSON and keep it outside the Unity project. [Google setup guide](https://developers.google.com/workspace/guides/create-credentials#desktop-app)
2. Open **Tools → Google Sheets**, choose the text table in the current channel and set, paste the URL of the worksheet tab (including `gid`) and click **Save link**. Click **Connect Google account**, select the client JSON and sign in with an account that can edit the spreadsheet.
3. Start with an empty worksheet or use a header such as `EntryId | Key | en | ru` (one heading per cell). Format managed columns as **Plain text** when entering values such as `001`. For a new key, leave `EntryId` blank. To rename an existing key, keep its ID. Other columns can hold translator notes.
4. Click **Compare with Unity**. The **Direction** column shows **To Google Sheets** for uploads and **To Unity** for downloads. Select a change to compare both values. If both sides changed the same translation, choose the version to keep. Review row removals as well, then click **Apply sync**.

**All tables.** With multiple supported text tables (Resources or local Addressables), **Tools → Google Sheets** opens an overview for the current channel and content set. Language files in one table can span Resources and local Addressables. Migration keeps the worksheet link. When adding a language, review the columns and reapply the release link. Expand a row and choose **Edit links…** to configure that table. Opening the overview makes no Google requests.

- **Compare with Unity** previews working sheets together. Select whole tables to sync. Expand a conflict to choose the Unity or Google Sheets value. You can apply other tables while a conflict remains open.
- **Publish…** lets you select tables or individual release changes. **Sync first** means the working sheet has incoming changes to review. **CSV only** needs an editable tab for publishing. **Direct** means the working tab is already the release.
- Each selected table is checked and applied separately. If a table fails, review its error and preview again. Completed tables stay applied.

Commit `ProjectSettings/SimplyLocalize/GoogleSheets/` with the translations so teammates share the link and last successful comparison. **Unlink** clears this saved state and keeps both copies of the translations. On Windows the editor remembers Google sign-in for each project in the current user’s Windows Credential Manager. Existing connected sessions are saved after recompilation. Reopen the same project and preview as usual. **Disconnect account** removes its saved sign-in. On macOS and Linux the session lasts until Unity closes. If Google expires or revokes the grant, connect again.

If either copy changes after preview or a request fails, preview again before retrying. Other people can still edit the sheet during Apply. Unity Undo affects local changes only.

**Working and release worksheets.** Choose the Unity table under **Text table**. **Working worksheet → Compare with Unity** previews changes in both directions. A working link is sufficient for bundled translations. For live updates, link the tab containing approved translations under **Release worksheet**. Link each participating table once. Battle and Items can be tabs in the same spreadsheet. **Apply sync** fills the working tab, and **Publish… → Publish selected** fills the release tab from saved Unity translations. **More** can create a release file or add a tab to an existing spreadsheet.

**Release access.** Under **Release worksheet**, the editable field shows the file or publication ID and its tab ID. Use **Copy** for the full link or either ID. Paste a full URL, a short HTTPS redirect link, or `fileID#gid=123`. For an already linked file, `gid=123` is enough. Click **Apply link**. Unity checks that the game can read the translations without signing in. With editor access to the release tab you can also use **Publish…** to review and send changes. Sharing a spreadsheet as *Anyone with the link → Viewer* exposes all tabs. To read directly from the working tab, choose **More → Use working worksheet** and apply the link. Saved edits on that tab become available to players immediately.

**Publish one tab as CSV.** In Google Sheets choose **File → Share → Publish to web**, select the **Battle** tab and **CSV**, then click **Publish**. Paste the resulting URL into **Release link** and click **Apply link**. The game reads the published tab. To publish from Unity as well, choose **Enable publishing…**, paste the editable link from the same tab, and click **Apply link**. [Google instructions](https://support.google.com/docs/answer/183965)

**Game updates** applies project-wide. **Off** uses bundled translations with no worksheet requests. **In background** uses local text immediately and stages a validated download for the next launch. **Wait at every launch** checks Google even with a warm cache and uses the fresh translation in the same session. Startup tables share a three-second network budget. Failure falls back to compatible cached text, then the build. On-demand sets check their tables on first use in each session.

**How the player checks updates.** With player updates enabled, the build prepares a small validation index for each eligible worksheet in the default startup config. It contains entry IDs and expected parameters. A new CSV can then be checked without loading every linked language file. Build the player and local Addressables content from the same revision. Remote groups, custom providers, Android, WebGL and unavailable or incompatible indexes use the existing validation path. No extra download is needed for an index.

#### CSV

- Export to CSV (for translation services)
- **Preview import…** opens a file for review. Filters narrow the list. **Apply all changes** saves the total shown on the button, including hidden rows.

CSV targets the selected channel and content set. Use `Key,en,ru,...`; optional `SetId`, `EntryId`
and `Description` columns identify the destination, retain identity across renames/moves, and carry notes.
Export includes identities. Optional `Source:en` columns select an already connected source address
when several text files exist. The old `File` column and `CsvExporter` API have been removed;
export a new CSV before editing. There is no automatic conversion of the old config/profile format.

Quoted commas, escaped quotes, multiline values, BOM and CR/LF/CRLF are supported. File preview
strictly decodes UTF-8, or UTF-16/UTF-32 with BOM. Translation/description whitespace is preserved;
keys cannot start/end with whitespace. Language codes are normalized (`EN` → `en`, `pt-br` → `pt-BR`).
Duplicate normalized columns, conflicting identities, malformed rows and unconnected destinations
reject the entire preview without writing data.

Empty cells **keep existing values by default**; select explicit clearing to erase them.
Omitted language/description columns remain unchanged. Review the preview and apply it, or cancel
without creating files or definitions. New languages are enabled only in the selected channel.
For large imports, filter the change list by key, destination file, language or change type.
Select a row to compare the full values. **Apply all changes** saves the entire preview, including rows hidden by filters.
You can cancel preparation from the progress bar. External changes invalidate the preview. After assembly reload, rebuild the preview from retained input.

Editor scripts use `ProjectCsv.Export(config)` and `ProjectCsv.Preview(config, csv)`.
Dispose the preview on cancellation; `plan.Apply()` saves one isolated transaction and returns a
`LocalizationProjectChange`. To register Unity Undo, use
`LocalizationProjectUndo.Record(plan.Apply(), "Import CSV")`. The Tools window does this automatically.
Use `emptyCells: CsvEmptyCellPolicy.Clear` for explicit clearing. A header without rows is a no-op;
empty input is invalid. Separate pending edits are not saved by importing CSV.

Saving uses temporary files and per-file replacement. A caught failure rolls back earlier writes,
including config changes and newly created sources. Additional JSON fields are retained. A failed
preview remains available for retry when the cause can be resolved without invalidating its baseline.
This is not a crash/power-loss journal; failed rollback reports retained backups. Keep version
control/backups for recovery.

### Settings Tab

- Automatic startup or explicit bootstrap; optional device-language detection.
- Channels, Independent/FollowMain mode, available content sets and startup sets.
- Exact source registrations and visible, read-only stable IDs.
- **Editor preferences → Show language dropdown in Play Mode** displays a language selector after initialization. In Game View, it appears over the game preview. In Device Simulator, open **Control Panel → Simply Localize**.
- **Game View position** — position of the Game View dropdown: left, center, or right.

### Sources

Use **Sources** next to the content set selector or **Settings → Content sets → Manage sources**. The screen lists text, asset and appearance sources by language. The loading choice applies to the selected channel. Other channels using the same set share its table connections.

![Sources showing the Common set, its startup mode and three language files](docs/images/connect-source.png)

- **+ Connect** selects the language for you. Connect a Resources file, create an empty JSON or asset table, or choose another provider. For text in local Addressables, create or connect a Resources JSON first, then migrate it in **Settings → Content delivery**.
- **Locate** highlights the file in Project. If a Resources table moved, expand the row, select **Replace…**, choose a file of the same kind and click **Replace link**. This keeps the source order. Replace and disconnect affect only the link, support **Undo** and leave both files intact. For a table used by player updates, first unlink its release in **Tools → Google Sheets** in all affected channels.
- Search by language, path or provider across the entire selected set. **Show more** reveals the next 24 rows. **Needs attention** narrows results to individual problems, including missing tables even when fallback is intentional. **Refresh** rechecks paths after external moves.
- **Sheets** on a row indicates the player update link and mode for that channel. Use **Tools → Google Sheets** to edit the links. Use **Coverage** to check individual translations.

### Diagnostics Tab

Open **Diagnostics → Entry lookup** and enter a key or entry ID. Select a match or click **Inspect**. For assets, set **Expected** to the type your code requests. Expand a source under **Resolution order** to see its address and file, when available.

- **Saved data** follows the selected language's fallback chain using the saved tables. Drafts are excluded. A custom source needs an editor reader.
- **Running game** reads the current `Localization.Runtime` snapshot in Play Mode. It identifies the winning table, language pack or Google Sheets update without loading a set or switching languages. Click **Inspect** again after a change. Independently created runtimes are outside this lookup.
- **Diagnostics → Resources** shows ownership, shared sources and pending releases. Use Unity's Memory Profiler to verify physical memory use.

![Entry lookup showing an empty Russian translation and its English fallback](docs/images/entry-diagnostics.png)

#### Check tables before shipping

**Check tables** validates built-in Resources and Addressables tables across the selected config. It checks connected sets, enabled languages and table kinds with registered entries. Custom providers are skipped. The same check runs before a local Addressables migration and before a player build for the startup config at `Assets/SimplyLocalize/Resources/SimplyLocalizeSettings.asset`. Check explicitly supplied configs manually.

Resolve the reported conflict at its source, then run the check again. A registered key may appear in at most one table per set and language. An unassigned asset row still owns its key. Renaming a text or asset entry checks all connected tables of that kind in the set. `LocalizationAssetTable.RenameKey` throws `InvalidOperationException` if the destination is occupied.

Built-in JSON tables require a `translations` object with unique keys. Use strings for translations. The parser also accepts numbers and booleans with invariant formatting and skips `null`. It rejects duplicate properties, nested translation values, trailing content and documents deeper than 64 levels. An empty table is `{"translations":{}}`. A failed reload keeps the last published values.

## Runtime API

The static facade reads the Main channel. Await startup before a first read in game code. UI components refresh when localization becomes ready.

```csharp
using SimplyLocalize;
using System.Threading.Tasks;

public static class LanguageMenu
{
    public static async Task<string> SelectAsync(string language)
    {
        await Localization.InitializeAsync();
        await Localization.SetLanguageAsync(language);
        return Localization.Get("Menu/Play");
    }
}
```

Use `Localization.GetAsset<AudioClip>(key)` for audio and `Localization.ReloadAsync()` to reread sources. `AvailableLanguages` returns codes. An explicit bootstrap accepts a `LocalizationProjectConfig`. A game using dependency injection can own a `LocalizationRuntime`, await `InitializeAsync()` and call `ReleaseAsync()` at shutdown.

For an independent channel, pass its ID to `runtime.SwitchLanguageAsync(channelId, "en")`. To wait for a chapter during a loading screen, keep the handle returned by `await runtime.AcquireSetAsync(channelId, setId)` and await `handle.ReleaseAsync()` when the chapter closes. Other owners can keep the same data loaded.

## Components

### LocalizedText

Localizes a TextMeshPro or legacy `Text` component.

Select an entry on the component to bind the text to its channel and content set.

For an on-demand set, the label keeps the text from the scene or prefab until the translation is ready. Set that text to a suitable placeholder or leave it empty. If a key really is missing after loading, a string binding still shows the key for diagnosis.

### FormattableLocalizedText

Same as `LocalizedText`, but supports runtime parameters (indexed and/or named).

```csharp
var text = GetComponent<FormattableLocalizedText>();

// Indexed: "Score: {0}" in JSON
text.SetArgs(100);
// or set just one index
text.SetArg(0, 100);

// Named: "Hello, {playerName}!" in JSON
text.SetParam("playerName", "Alex");

// Multiple named at once
text.SetParams(new Dictionary<string, object>
{
    { "playerName", "Alex" },
    { "count", 5 }
});

// Clear all parameters
text.ClearParams();
```

Default parameter values can also be set in the Inspector via the **Parameters** list — handy for static text with placeholders that don't need code at all. Use a numeric name (`0`, `1`, ...) for indexed parameters, or any string for named ones.

### LocalizedSprite

Localizes a Sprite on `Image` (UI) or `SpriteRenderer` (world-space). Auto-detects which target is on the same GameObject.

### LocalizedAudioClip

Localizes an AudioClip on an `AudioSource`. Optionally auto-plays on language change (inspector toggle).

### LocalizedEvent

Runs the matching `UnityEvent` when the component binds to a ready channel and when its resolved language changes. Loading a chapter or reloading the same language no longer replays the event. Calling `Refresh()` explicitly still runs it.

Use `Localization.OnLanguageChanged` for the initial Main language and subsequent language changes. If a custom UI needs to react to reloaded translations, provider replacements or changes in active sets, subscribe to `Localization.Runtime.Changed` on the current runtime and unsubscribe when detaching. Use `Localization.OnRuntimeChanged` to follow replacement of the runtime itself.

### LocalizedProfileOverride

Select a language code for each override on the component. Font, typography, spacing and layout can be customized for that object. Use **Appearance** in the window for language-wide settings.

### Spine Integration

Simply Localize enables its optional Spine runtime and editor assemblies for the
`com.esotericsoftware.spine.spine-unity` 4.1 and 4.2 release lines. With other versions,
including Spine 4.0, the core package and text localization work independently.

- `Localized Spine Attachment` replaces one atlas region using a localized `Texture2D`. The
  inspector identifies the target by `Atlas Page + Region Path`, previews every language,
  validates dimensions and import settings, and can extract the source region into a
  `Localized/` folder as a translation template.
- `Localized Spine Texture` replaces a complete atlas page. Select the original page explicitly
  in multi-page skeletons and add one component/key for every page that contains localized art.
  The inspector validates page ownership, dimensions, sampler settings, mipmaps, and PMA mode.

Both components use runtime skins or Spine material overrides. They do not modify the shared
`SkeletonDataAsset`, atlas materials, or source textures. Missing localized assets leave the
original Spine content unchanged. See
[`Integrations/Spine/README.md`](src/SimplyLocalize/Integrations/Spine/README.md) for the full
workflow and multi-page rules.

## Pluralization & Parameters

### Indexed Parameters

```json
{ "translations": { "Score": "Your score is {0}" } }
```

```csharp
Localization.Get("Score", 100);  // "Your score is 100"
```

### Named Parameters

```json
{ "translations": { "Greeting": "Hello, {playerName}!" } }
```

```csharp
Localization.Get("Greeting",
    new Dictionary<string, object> { { "playerName", "Alex" } });
// "Hello, Alex!"
```

### Pluralization

The syntax `{N|singular|plural|...}` selects a form based on the value of parameter `N` using the language of the resolved translation, including fallback translations.

Use the same key in both language files. Here is the English table (`en`).

```json
{ "translations": { "Items": "{0} {0|item|items}" } }
```

The Russian table (`ru`) adds forms for different quantities.

```json
{ "translations": { "Items": "{0} {0|предмет|предмета|предметов|предмета}" } }
```

```csharp
// Results for en and ru respectively
Localization.Get("Items", 1); // "1 item"  / "1 предмет"
Localization.Get("Items", 3); // "3 items" / "3 предмета"
Localization.Get("Items", 5); // "5 items" / "5 предметов"
```

### Plural rules and compatibility

Rules use [Unicode CLDR 48 cardinals](https://www.unicode.org/cldr/charts/48/supplemental/language_plural_rules.html) for ordinary numbers. The table lists **positional order in this package**, not CLDR category order. Existing slots stay in place; newly supported categories are appended.

| Language codes | Forms in template order |
|---|---|
| `en de nl sv fy fi et gl` | one, other |
| `af fo no nb nn ka tr hu` | one, other (including decimal 1.0) |
| `da is` | one, other, using their respective fractional rules |
| `fr pt pt-BR` | one, other, **many** |
| `es it ca pt-PT` | one, other, **many** (language-specific one rules) |
| `ru uk be pl` | one, few, many, **other** |
| `hr sr bs` | one, few, other |
| `cs sk` | one, few, other, **many** |
| `sl` | one, few, other, **two** |
| `ro` | one, other, **few** |
| `ja zh ko vi th id ms my lo km` | other |
| `ar` | zero, one, two, few, many, other |

Short templates still clamp to their last available form. For example, old French `{0|pièce|pièces}` remains valid; a third form can be appended for `many`. Corrected language rules intentionally change previously incorrect choices, such as Polish 21 or Spanish 0. Occitan (`oc`) retains its legacy two-form rule; unknown codes use the English-style rule.

Plural rules use the language code of the resolved translation, including regional variants such as `pt-PT`. For game-specific rules, register `IPluralRule` with `LocalizationPluralRules` on the formatter used by the runtime.

Built-in rules accept all standard integer types and fractions without Int32 wraparound. Use `decimal` or an invariant numeric string to preserve visible fractional digits (`1m` and `1.0m` can have different rules). Float/double use their round-trip decimal representation. Missing, non-numeric, non-finite, and out-of-Decimal-range values retain the zero default. Existing custom `IPluralRule.Evaluate(int)` implementations remain valid: fractions truncate and out-of-range counts saturate to Int32 bounds. Implement the optional `IDecimalPluralRule` to handle the full supported range. Compact-number exponents and ordinal/range plural rules are not supported.

### Explicit selectors and template handling

Ordinary numeric parameters always use plural rules, preserving existing templates. For a choice by index, pass `FormSelector`; the template itself stays unchanged:

```csharp
using SimplyLocalize.TextProcessing;
// Translation: "{gender|He|She} plays as {0|Warrior|Mage|Rogue}"
Localization.Get("Character", new object[] { new FormSelector(2) },
    new Dictionary<string, object> { ["gender"] = new FormSelector(1) });
// "She plays as Rogue", in every language
```

Selectors are zero-based and clamp to the first/last available form. Escapes `{{` and `}}` produce literal braces in every `Get` overload and inside form text. For compatibility, three consecutive closing braces end the token first and then append a literal `}`: `{0|one|other}}}` with 1 produces `one}`. Missing simple parameters keep their original spelling. Malformed or nested token expressions remain literal text; recursive expressions, `string.Format` alignment and format specifiers are not part of this syntax. Literal parameter values are not parsed again as templates.

## Extensibility

### Custom Asset Preview Renderers

Want a 3D preview for localized meshes? A waveform for audio clips? Implement `IAssetPreviewRenderer` anywhere in your Editor code — it's auto-discovered via `TypeCache`.

```csharp
using SimplyLocalize.Editor.AssetPreviews;
using UnityEditor;
using UnityEngine;

public class MeshPreviewRenderer : IAssetPreviewRenderer
{
    public int Priority => 10;

    public bool CanRender(Object asset) => asset is Mesh;

    public void DrawPreview(Rect rect, Object asset)
    {
        var mesh = (Mesh)asset;
        var preview = AssetPreview.GetAssetPreview(mesh);
        if (preview != null)
            GUI.DrawTexture(rect, preview, ScaleMode.ScaleToFit);
    }
}
```

Higher `Priority` wins if multiple renderers claim the same asset. The built-in sprite/texture/audio renderers use priority `10`, so any user implementation with priority `11+` will override them.

### Custom Asset Type Filters

Editor extensions can call `AssetTypeFilterRegistry.RefreshFromTables` to discover custom filters and generate filters for object types in their tables. Implement `IAssetTypeFilter` to supply a name and matching rules.

```csharp
using System;
using System.Collections.Generic;
using SimplyLocalize;
using SimplyLocalize.Editor.AssetFilters;
using UnityEngine;

public class UIIconFilter : IAssetTypeFilter
{
    public string DisplayName => "UI Icons";
    public int Order => 5;
    public Type AcceptedFieldType => typeof(Sprite);

    public bool MatchesKey(string key, IReadOnlyDictionary<string, LocalizationAssetTable> tables)
    {
        if (!key.StartsWith("ui/icons/")) return false;

        foreach (var t in tables.Values)
        {
            if (t == null) continue;
            var a = t.Get(key);
            if (a == null) continue;
            if (a is Sprite) return true;
        }
        return true; // include unassigned keys so they stay visible
    }
}
```

### Custom Editor Tabs

Add your own tab to the localization editor window:

```csharp
using SimplyLocalize.Editor;
using SimplyLocalize.Editor.Windows.Tabs;
using UnityEngine.UIElements;

[LocalizationEditorTab("Glossary", order: 50)]
public class GlossaryTab : IEditorTab
{
    public void Build(VisualElement container)
    {
        container.Add(new Label("My custom tab!"));
        // ... your UI here
    }
}
```

The tab appears automatically in the window's tab bar, sorted by `order`. No registration needed.

### Custom source providers

Implement `ILocalizationSourceProvider` in the game, register it by ID in `LocalizationSourceRegistry` and pass the registry to `Localization.InitializeAsync(config, providers: registry)`. Each successful load supplies a `LocalizationSourceLease` with a release action. The built-in Resources provider works out of the box. The package has no required Addressables or AssetBundle dependency.

### Migrate a project to local Addressables

1. Save pending changes and open **Settings → Content delivery**. If needed, use **Install Addressables**, wait for compilation and choose **Create Addressables settings**. Installation alone leaves your content in place. Projects without Addressables can continue using Resources.
2. Choose **Migrate to Addressables (Local)…**. Review paths, dependencies and warnings. The wizard covers the selected config's registered JSON, asset tables and language appearance profiles. It keeps the bootstrap config, custom providers, existing entries and scripts in place.
3. Choose **Packing**. **By language** (default) packs each language's tables and font profile together. **By language and set** separates sets and gives font profiles their own groups. **Manual** lets you select an existing local group under each **Destination** or create a separate group. Existing groups retain their packing rules and may load unrelated assets together. Review the counts of new groups, reused groups and shared assets. Resolve any conflicts and refresh the preview.
4. Choose **Apply local migration**. Files in Resources move to `Assets/SimplyLocalize/Local` with their GUIDs intact. Commit the config, moved files and metadata, and the Addressables changes. Build content for the selected platform and verify in a Player. Bundles ship with the game. Sheets network updates remain independently configurable.

Packing preserves logical sets. Five text sets in eight languages produce 40 tables in eight groups by default. Repeat the preview for new Resources tables. The wizard can extend its own compatible groups. Switching modes does not repack existing Addressables entries.

The wizard checks dependencies of registered tables and language profiles. Resources dependencies move with the sources. A physical asset used by multiple packing groups can go into Shared. Direct references in game prefabs, scenes or other bundles can still pull in fonts and assets independently. Check the built content for duplicates.

Review the three groups of C# findings before moving files.

- **Direct path references** show recognized calls with an exact path, such as `Resources.Load<TextAsset>("Cards/en/Title")`. The old path may stop working after the move.
- **Possible path matches** show constructed paths and potential custom loaders. Expand **Matching assets** to check the language files matching a pattern such as `Cards/*/Title`. An asterisk represents an unknown part of the path.
- **Unresolved Resources calls** depend on runtime values. Check where those values come from.

Use **Open** to jump to the script line and **Locate** to highlight an asset. After a manual edit, save and choose **Refresh preview**. Migration leaves loader code unchanged. The review covers scripts in Assets for the editor and active player target. Check complex generators, other platforms and third-party packages separately. If compiler analysis is unavailable, the wizard warns you and checks literal strings only.

### Split text entries and review code

In **Settings → Content sets**, create a destination set, connect it to the same channels and choose startup or on-demand loading. Open **Split text entries…** on the source set. Create missing tables separately and migrate them if needed. Pick keys individually or filter and use **Select all matches**. Translations move across languages with their entry IDs.

Review the affected files, scenes, prefabs and calls. For manual edits, open a line, save it and choose **Rescan**. For automatic edits, check each proposed replacement and confirm the move. Analysis covers direct literal calls in active target game assemblies. If the bundled compiler is unavailable, review manually. Check wrappers, dynamic keys, other targets, binary scenes and prefab overrides separately.

`Localization.Get("victory")` continues to read the Main channel's default set. Copy a destination set ID from Settings. For on-demand content, retain the set while the screen needs it.

```csharp
var owner = await Localization.Runtime.AcquireSetAsync(Localization.Config.MainChannelId, battleId);
try
{
    if (Localization.HasKeyInSet(battleId, "victory"))
        title.text = Localization.GetFromSet(battleId, "victory");
}
finally { await owner.ReleaseAsync(); }
```

Check the backup size and free space before applying. Use **Settings → Content delivery → Restore last migration or split** to roll back. After an interruption choose **Recover interrupted migration…**. Conflicting edits, unknown file states or a damaged required copy stop recovery. **Show backup** opens the folder. Older backups without original checksums require manual recovery. Select **Already recovered manually…** only after verifying the project. Clearing Library removes checkpoints under `Library/SimplyLocalize/Migrations`. Keep a separate version-controlled backup.

### Chapter voice with Addressables

1. In **Settings**, create an independent Voice channel with `en` and a Chapter 1 content set. In **Channels → Voice**, choose **When needed** for Chapter 1. Subtitles can stay in Main.
2. In **Content sets → Chapter 1 → Manage sources**, click **+ Connect** beside `en` and choose **Addressables**. On first use, click **Install Addressables** and let Unity finish compiling. Choose **Create Addressables table** or select an existing table. Store Addressables tables outside Resources.
3. Open **Translations → Assets**, select Voice and Chapter 1 at the top of the window, then add the voice key, assign the AudioClip and save. Select this entry on the **Localized Audio Clip** component next to the AudioSource.
4. Enable the object with **Localized Audio Clip**. It requests the chapter set and assigns the clip when ready. Other active bindings share the same set. Disabling the last consumer releases the set.

To start loading before the first line, add **SimplyLocalize → Content Set Preloader** to the chapter root and select **Channel** and **Content set** in its Inspector. The preloader keeps the set available while enabled. For a loading screen that must wait, use `AcquireSetAsync` as shown above.

**Build Addressables content** builds the project's catalog and bundles for the active platform. For independent unloading, keep clips outside Resources and avoid direct scene references to them. New tables use separate bundles by default. Existing Addressables entries keep their original group.

## Attribute Reference

### `[LocalizationKey]`

Turns a `string` field into a searchable key picker in the Inspector.

```csharp
using SimplyLocalize;

public class DialogueLine : MonoBehaviour
{
    [LocalizationKey] public string key;
}
```

### `[LocalizationPreview]`

Shows a live preview of the resolved translation next to a `[LocalizationKey]` field.

```csharp
[LocalizationKey]
[LocalizationPreview]
public string key;
```

### `[LocalizationEditorTab(name, order)]`

Registers a class as a custom tab in the localization editor window. The class must implement `IEditorTab`.

---

## Upgrading from 2.0.2

**2.1.0 includes breaking changes.** Before updating, back up the game and record the old profiles, languages, fallback and source paths. If scripts reference removed types, update them first so Unity can compile the editor window.

- Create a project config in Setup and reconnect the original JSON and asset tables. Reuse unique string keys in Main, or bind entries explicitly when moving them into a different channel.
- Assign the new config and language in each explicit `LocalizationBootstrap`. Recreate language-wide settings under Appearance. On `LocalizedProfileOverride` and `LocalizedEvent`, select a language code for each existing row.
- Replace `Localization.SetLanguage("ru")` with `await Localization.SetLanguageAsync("ru")`. Port custom providers to the source registry. Export a fresh CSV if the old file uses the `File` column.

[Editor window in 2.0.2 (GIF)](docs/images/editor-overview.gif)

## Editor scripting and automated setup

```csharp
var result = SimplyLocalize.Editor.LocalizationProjectAuthoring.Configure(
    new[] { "en", "ru" }, "en", "en");
// result.Config; result.Change for an update to an existing startup config
```

Editor-only API without dialogs. Configure explicitly targets the fixed startup path. Repeated calls preserve identities, existing names, startup flags and translation files; supplied default/fallback choices are applied to Main. To reuse a config elsewhere, call `LocalizationProjectAuthoring.UseForAutomaticStartup(config)` instead. Use `LocalizationProjectAuthoring.AddLanguage(config, "pl")` without changing defaults; independent channels remain explicit. JSON files can be edited externally; refresh the editor snapshot afterwards. Unsaved config edits must be saved first. Existing conflicts or invalid input cause an exception rather than partial setup. The build check validates the reserved startup address/type/config; it does not initialize providers or require a startup config for an explicit bootstrap.

```text
Unity -batchmode -quit -projectPath <project>
  -executeMethod SimplyLocalize.Editor.LocalizationProjectAuthoring.ConfigureFromCommandLine
  -slLanguages en,ru -slDefault en -slFallback en
```

## License

MIT — see [LICENSE.txt](LICENSE.txt).

## Contributing

Issues and pull requests welcome at [github.com/RenKOFFF/Simply-Localize-Localization-System-for-Unity](https://github.com/RenKOFFF/Simply-Localize-Localization-System-for-Unity).
