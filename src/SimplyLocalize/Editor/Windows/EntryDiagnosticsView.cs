using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SimplyLocalize.Editor.Data;
using SimplyLocalize.Editor.Utilities;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace SimplyLocalize.Editor.Windows
{
    internal sealed class EntryDiagnosticsView : ScrollView
    {
        [Serializable]
        internal sealed class Selection
        {
            public string Key, Language, AssetType;
            public bool Live;
        }

        private static readonly Type[] AssetTypes = { typeof(Object), typeof(Sprite), typeof(Texture2D), typeof(AudioClip),
            typeof(Font), typeof(Material), typeof(GameObject), typeof(AnimationClip), typeof(ScriptableObject) };
        private readonly LocalizationProjectConfig config;
        private readonly LocalizationChannelDefinition channel;
        private readonly LocalizationContentSet set;
        private readonly Selection selection;
        private readonly TextField query;
        private readonly Button run;
        private readonly DropdownField language, type;
        private readonly VisualElement results = new() { name = "lookupResults" };
        private readonly Action<CoverageWarning> open;
        private readonly Action sources;

        internal EntryDiagnosticsView(LocalizationProjectConfig config, string channelId, string setId,
            Selection selection, Action<CoverageWarning> open, Action sources, bool inspect)
        {
            name = "entryDiagnostics";
            LocalizationEditorStyle.Page(this);
            this.config = config;
            this.selection = selection;
            this.open = open;
            this.sources = sources;
            channel = config.Channels.FirstOrDefault(c => c.Id == channelId);
            set = config.Sets.FirstOrDefault(s => s.Id == setId);
            var check = new Button(CheckTables) { text = "Check tables", name = "checkProjectTables",
                tooltip = "Check built-in text and asset tables for all channels in this config. Custom providers are skipped." };
            var filters = Row();
            Add(filters);
            Add(new VisualElement { name = "assetCheckResult" });
            if (channel == null || set == null || !channel.SetIds.Contains(set.Id))
            {
                filters.Add(check);
                Add(Line("Connect a content set to this channel in Settings."));
                return;
            }

            var data = new DropdownField(new List<string> { "Saved data", "Running game" }, selection.Live ? 1 : 0)
                { name = "lookupMode", tooltip = "Running game reads only the current Localization.Runtime snapshot." };
            data.style.minWidth = 140;
            filters.Add(data);
            if (!channel.Languages.Contains(selection.Language)) selection.Language = channel.DefaultLanguage;
            language = new DropdownField("Language", channel.Languages.ToList(), selection.Language) { name = "lookupLanguage" };
            language.labelElement.style.minWidth = language.labelElement.style.width = 66;
            language.style.minWidth = 150;
            filters.Add(language);
            var choices = AssetTypes.Select(t => t == typeof(Object) ? "Any asset" : t.Name).ToList();
            type = new DropdownField("Expected", choices, choices.Contains(selection.AssetType) ? selection.AssetType : choices[0])
                { name = "lookupAssetType" };
            type.labelElement.style.minWidth = type.labelElement.style.width = 65;
            type.style.minWidth = 192;
            filters.Add(type);
            filters.Add(new VisualElement { style = { flexGrow = 1 } });
            filters.Add(check);

            var search = Row();
            query = new TextField("Key or ID") { name = "lookupKey", value = selection.Key ?? "" };
            query.labelElement.style.minWidth = query.labelElement.style.width = 65;
            query.style.flexGrow = 1;
            search.Add(query);
            run = new Button(Inspect) { name = "inspectEntry", text = "Inspect" };
            LocalizationEditorStyle.Primary(run);
            search.Add(run);
            Add(search);
            Add(results);
            query.RegisterValueChangedCallback(e => { selection.Key = e.newValue; Suggest(); });
            query.RegisterCallback<KeyDownEvent>(e =>
            {
                if ((e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter) && EntrySearchView.CanConfirmSearch)
                { Inspect(); e.StopPropagation(); }
            });
            language.RegisterValueChangedCallback(e => { selection.Language = e.newValue; Suggest(); });
            type.RegisterValueChangedCallback(e => { selection.AssetType = e.newValue; Suggest(); });
            data.RegisterValueChangedCallback(e => { selection.Live = e.newValue == "Running game"; Suggest(); });
            Suggest();
            if (inspect) Inspect();
        }

        private void CheckTables()
        {
            var status = this.Q("assetCheckResult");
            status.Clear();
            bool progress = false;
            double next = EditorApplication.timeSinceStartup + 0.25;
            void Update(int number, int total, string address)
            {
                if (EditorApplication.timeSinceStartup < next) return;
                progress = true;
                next = EditorApplication.timeSinceStartup + 0.1;
                if (EditorUtility.DisplayCancelableProgressBar("Checking project tables", address, (float)number / total))
                    throw new OperationCanceledException();
            }
            try
            {
                config.ValidateOrThrow();
                int count = ProjectTableIntegrity.Check(config, Update);
                status.Add(Line(count == 0 ? "No built-in tables to check." : $"Checked {count} built-in table connections. No conflicts found."));
            }
            catch (OperationCanceledException) { status.Add(Line("Check cancelled.")); }
            catch (Exception ex) { status.Add(Line(ex.Message)); }
            finally { if (progress) EditorUtility.ClearProgressBar(); }
        }

        private string Term => query.value?.Trim() ?? "";
        private LocalizationEntryDefinition Match()
        {
            string term = Term;
            return term.Length == 0 ? null : set.Entries.FirstOrDefault(e => e.Key == term)
                ?? set.Entries.FirstOrDefault(e => e.Id == term);
        }

        private void Suggest()
        {
            results.Clear();
            language.style.display = selection.Live ? DisplayStyle.None : DisplayStyle.Flex;
            string term = Term;
            var exact = Match();
            type.style.display = exact?.Kind == LocalizationEntryKind.Asset ? DisplayStyle.Flex : DisplayStyle.None;
            run.SetEnabled(exact != null);
            if (exact != null) return;
            var matches = set.Entries.Where(e => e.Key.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0
                || e.Id.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0).Take(7).ToArray();
            if (matches.Length == 0)
            {
                results.Add(Line(set.Entries.Count == 0 ? "Add a key in Translations to check this set." :
                    "No matching entry in this set. Check the content set or register the key in Translations."));
                return;
            }
            var card = Card();
            card.Add(Line(matches.Length == 7 ? "First 6 matches  ·  Type to narrow the list" : "Select an entry to inspect"));
            foreach (var entry in matches.Take(6))
            {
                var row = Row();
                row.Add(Grow(entry.Key));
                row.Add(Line(entry.Kind == LocalizationEntryKind.Text ? "Text" : "Asset"));
                row.Add(new Button(() =>
                {
                    query.value = entry.Key;
                    Inspect();
                }) { text = "Inspect", tooltip = entry.Id });
                card.Add(row);
            }
            results.Add(card);
        }

        private void Inspect()
        {
            var entry = Match();
            if (entry == null) { Suggest(); return; }
            results.Clear();
            try
            {
                var expected = AssetTypes[type.index < 0 ? 0 : type.index];
                var report = selection.Live
                    ? EntryDiagnostics.Live(Localization.Runtime, channel.Id, set.Id, entry, expected)
                    : EntryDiagnostics.Saved(channel, set, entry, language.value, expected);
                Render(entry, report);
            }
            catch (Exception ex) { results.Add(Line(ex.Message)); }
        }

        private void Render(LocalizationEntryDefinition entry, EntryDiagnostics report)
        {
            var winner = report.Winner;
            var card = Card();
            results.Add(card);
            string title = report.Problem != null ? "Cannot resolve" : winner == null ? "No value" :
                report.Fallback ? $"Fallback  ·  {report.Requested} → {winner.Language}" : $"Direct  ·  {winner.Language}";
            var label = LocalizationEditorStyle.Heading(title);
            label.name = "lookupOutcome";
            label.enableRichText = false;
            var heading = LocalizationEditorStyle.Header(label);
            var first = report.Steps.FirstOrDefault(s => s.Language == report.Requested && s.Status != EntryDiagnostics.State.Missing)
                ?? report.Steps.FirstOrDefault();
            if (report.Problem != null || first?.Status == EntryDiagnostics.State.NoTable)
                heading.Add(new Button(sources) { name = "lookupSources", text = "View sources" });
            if (channel.Languages.Contains(report.Requested))
                heading.Add(new Button(() => open(new CoverageWarning
                    { EntryId = entry.Id, Key = entry.Key, Kind = entry.Kind, LanguageCode = report.Requested }))
                    { name = "lookupEdit", text = entry.Kind == LocalizationEntryKind.Text ? "Edit translation" : "Edit asset" });
            card.Add(heading);
            if (report.Problem != null) card.Add(Line(report.Problem));
            else
            {
                if (winner != null) card.Add(Line(winner.Preview));
                if (report.Fallback || winner == null)
                    card.Add(Line(Advice(first, entry.Kind, report.Requested)));
            }
            if (!string.IsNullOrEmpty(report.PreviousFailure))
                card.Add(Line("Last failed load  ·  " + report.PreviousFailure));
            if (report.Steps.Count == 0) return;
            var route = Card();
            route.Add(LocalizationEditorStyle.Heading("Resolution order"));
            results.Add(route);
            foreach (var step in report.Steps)
            {
                var row = Row();
                row.style.alignItems = Align.FlexStart;
                var lang = Line(step.Language);
                lang.style.minWidth = 50;
                row.Add(lang);
                string origin = step.Provider switch
                {
                    "resources" => "Resources",
                    "addressables" => "Addressables",
                    _ => step.Provider
                };
                string fileName = step.Path == null ? step.Address : Path.GetFileName(step.Path);
                if (origin == null) row.Add(Grow("—"));
                else
                {
                    var details = new Foldout
                    {
                        text = origin + "  ·  " + fileName, value = false, name = "lookupSource",
                        tooltip = step.Path ?? step.Address, style = { flexGrow = 1, flexBasis = 0, minWidth = 0 }
                    };
                    if (details.Q<Toggle>()?.Q<Label>() is Label caption)
                    {
                        caption.enableRichText = false;
                        caption.style.minWidth = 0;
                        caption.style.whiteSpace = WhiteSpace.Normal;
                    }
                    if (step.Path != null) details.Add(Line(step.Path));
                    details.Add(Line("Address  ·  " + step.Address));
                    var links = Row();
                    links.Add(new Button(() => EditorGUIUtility.systemCopyBuffer = step.Address) { text = "Copy address" });
                    if (step.Path != null && (step.Path.StartsWith("Assets/", StringComparison.Ordinal) ||
                        step.Path.StartsWith("Packages/", StringComparison.Ordinal)))
                        links.Add(new Button(() =>
                        {
                            var target = AssetDatabase.LoadMainAssetAtPath(step.Path);
                            if (target) EditorGUIUtility.PingObject(target);
                        }) { text = "Locate", name = "locateDiagnosticSource", tooltip = step.Path });
                    details.Add(links);
                    row.Add(details);
                }
                var state = Line(step == winner ? "Used" : Describe(step));
                state.name = "lookupStatus";
                if (step == winner) LocalizationEditorStyle.Badge(state);
                row.Add(state);
                route.Add(row);
                if (step.Note != null) route.Add(Line(step.Note));
            }
        }

        private static string Describe(EntryDiagnostics.Step step) => step.Status switch
        {
            EntryDiagnostics.State.NoTable => "No table",
            EntryDiagnostics.State.NoTranslation => "No translation",
            EntryDiagnostics.State.TextOnly => "Text only",
            EntryDiagnostics.State.Missing => "Key absent",
            EntryDiagnostics.State.Unassigned => "Unassigned",
            EntryDiagnostics.State.Empty => "Empty",
            EntryDiagnostics.State.WrongType => "Wrong type",
            EntryDiagnostics.State.Error => "Read failed",
            _ => "Available"
        };

        private static string Advice(EntryDiagnostics.Step first, LocalizationEntryKind kind, string language)
        {
            if (first?.Status == EntryDiagnostics.State.TextOnly) return "Language packs use assets from the fallback language.";
            if (first?.Status == EntryDiagnostics.State.NoTranslation) return "Check this entry in the language pack.";
            if (first?.Status == EntryDiagnostics.State.NoTable)
                return first.Note != null ? "Check language availability in Languages." : "Connect a table for " + language + " in Sources.";
            if (first?.Status == EntryDiagnostics.State.WrongType) return "Assign the expected asset type for " + language + ".";
            return kind == LocalizationEntryKind.Asset ? "Assign an asset for " + language + "." : "Add a translation for " + language + ".";
        }

        private static Label Line(string text) => new(text) { enableRichText = false,
            style = { whiteSpace = WhiteSpace.Normal, marginTop = 3, marginBottom = 3 } };
        private static Label Grow(string value)
        {
            var label = Line(value);
            label.style.flexGrow = 1;
            label.style.flexBasis = 0;
            label.style.minWidth = 0;
            return label;
        }
        private static VisualElement Row() => new() { style = { flexDirection = FlexDirection.Row,
            alignItems = Align.Center, marginTop = 5, marginBottom = 3 } };
        private static VisualElement Card()
        {
            var card = new VisualElement();
            LocalizationEditorStyle.CompactCard(card);
            return card;
        }
    }
}
