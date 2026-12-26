using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using SimplyLocalize.Editor.Data;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine.UIElements;

namespace SimplyLocalize.Editor.Windows
{
    /// <summary>CSV preview/apply on saved project data. Hosts must resolve pending edits on other pages before entering.</summary>
    public sealed class ProjectToolsView : ScrollView, IDisposable
    {
        private readonly LocalizationProjectConfig config;
        private readonly string channelId, setId;
        private readonly Action changed;
        private ProjectCsvImportPlan plan;
        private readonly Toggle clearEmpty, includeSources;
        private readonly Label reviewHeading, summary;
        private readonly HelpBox status, shared;
        private readonly ListView changes;
        private readonly TextField detail;
        private readonly Button import, apply, rebuild;
        private readonly Foldout recovered;
        private readonly VisualElement review, filters, csvActions;
        private readonly VisualElement csv = new() { name = "csvTools" };
        private readonly GoogleSheetsView sheets;
        private readonly ToolbarToggle sheetsTab = new() { text = "Google Sheets", name = "sheetsMode" };
        private readonly ToolbarToggle csvTab = new() { text = "CSV", name = "csvMode" };
        private readonly TextField keyFilter, fileFilter;
        private readonly DropdownField languageFilter, kindFilter;
        private readonly Label matchCount;
        private string pendingCsv;
        private bool recoveredPreview;
        public event Action DraftChanged;
        public ProjectCsvImportPlan Preview => plan;
        public bool HasPendingChanges => recoveredPreview || plan != null && !plan.IsApplied && plan.Changes.Count > 0;
        internal ProjectToolsState CaptureState() => new() { Config = config, Channel = channelId, Set = setId, Initialized = true, Pending = HasPendingChanges, CsvMode = csvTab.value, Csv = pendingCsv, ClearEmpty = clearEmpty.value, IncludeSources = includeSources.value };
        internal void RestoreState(ProjectToolsState state)
        {
            if (state?.Initialized != true) return;
            if (state.Config != config || state.Channel != channelId || state.Set != setId)
                throw new InvalidOperationException("Restore the original config, channel and content set before rebuilding this import.");
            ClearPreview(); clearEmpty.SetValueWithoutNotify(state.ClearEmpty); includeSources.SetValueWithoutNotify(state.IncludeSources);
            SelectMode(state.Pending || state.CsvMode);
            if (state.Pending)
            {
                pendingCsv = state.Csv; recoveredPreview = true;
                summary.text = "Import input restored. Rebuild and review the preview before applying.";
                this.Q<TextField>("csvRecoveredInput").SetValueWithoutNotify(pendingCsv);
                UpdateReview();
            }
            DraftChanged?.Invoke();
        }
        public ProjectToolsView(LocalizationProjectConfig config, string channelId = null, string setId = null, Action changed = null)
        {
            this.config = config != null ? config : throw new ArgumentNullException(nameof(config));
            this.channelId = channelId ?? config.MainChannelId; this.setId = setId ?? config.Channels.Single(c => c.Id == this.channelId).DefaultSetId; this.changed = changed;
            name = "projectTools"; style.flexGrow = 1;
            horizontalScrollerVisibility = ScrollerVisibility.Hidden;
            var toolbar = new Toolbar { style = { flexShrink = 0 } };
            toolbar.Add(sheetsTab); toolbar.Add(csvTab);
            // Keep the mode switch above the scrolling content, even during a long import preview.
            hierarchy.Insert(0, toolbar);
            sheetsTab.RegisterValueChangedCallback(_ => SelectMode(false));
            csvTab.RegisterValueChangedCallback(_ => SelectMode(true));
            sheets = new GoogleSheetsView(config, this.channelId, this.setId, changed);
            foreach (var page in new VisualElement[] { sheets, csv })
            {
                page.style.maxWidth = LocalizationEditorStyle.ContentWidth + 2 * LocalizationEditorStyle.Inset;
                page.style.paddingLeft = page.style.paddingRight = LocalizationEditorStyle.Inset;
                page.style.paddingTop = LocalizationEditorStyle.Gap;
                Add(page);
            }
            var csvCard = new VisualElement();
            LocalizationEditorStyle.Card(csvCard); csv.Add(csvCard);
            csvCard.style.marginTop = 0;
            csvCard.Add(LocalizationEditorStyle.Heading("CSV import and export"));
            clearEmpty = new Toggle { name = "csvClearEmpty", text = "Clear translations for empty cells",
                tooltip = "By default, empty CSV cells keep existing translations. Changing this option resets the preview." };
            clearEmpty.RegisterValueChangedCallback(_ => { if (plan != null) { ClearPreview(); ShowError("Empty-cell policy changed. Prepare a new preview."); } });
            includeSources = new Toggle { text = "Include source addresses", name = "csvIncludeSources", tooltip = "Useful for explicit destinations when a language has multiple text tables." };
            void AddCommand(Button command, Toggle option)
            {
                var row = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center, flexWrap = Wrap.Wrap, marginTop = 8 } };
                command.style.width = 134; command.style.height = 28;
                option.style.flexGrow = 1;
                row.Add(option); row.Add(command); csvCard.Add(row);
            }
            import = new Button(() =>
            {
                string path = EditorUtility.OpenFilePanel("Import CSV", "", "csv"); if (path.Length == 0) return;
                PreviewFile(path);
            }) { text = "Preview import…", name = "csvImport", tooltip = "Review the CSV before applying changes." };
            AddCommand(import, clearEmpty);
            AddCommand(new Button(() => { string path = EditorUtility.SaveFilePanel("Export localization CSV", "", "translations.csv", "csv"); if (path.Length > 0) ExportFile(path); })
                { text = "Export CSV…", name = "csvExport", tooltip = "Export saved translations without applying the preview." }, includeSources);
            status = new HelpBox("", HelpBoxMessageType.Error) { name = "csvStatus", style = { marginTop = 8 } }; csvCard.Add(status);
            review = new VisualElement { name = "csvReview" };
            LocalizationEditorStyle.Card(review); csv.Add(review);
            reviewHeading = LocalizationEditorStyle.Heading("Import preview");
            var header = LocalizationEditorStyle.Header(reviewHeading);
            review.Add(header);
            summary = new Label { name = "csvSummary", enableRichText = false, style = { whiteSpace = WhiteSpace.Normal } }; review.Add(summary);
            shared = new HelpBox("", HelpBoxMessageType.Warning) { name = "csvSharedSources", style = { marginTop = 8 } }; review.Add(shared);
            filters = new VisualElement { name = "csvFilters", style = { flexDirection = FlexDirection.Row, flexWrap = Wrap.Wrap, marginTop = 12, marginBottom = 8 } };
            keyFilter = new TextField("Key contains") { name = "csvKeyFilter" };
            fileFilter = new TextField("File contains") { name = "csvFileFilter" };
            languageFilter = new DropdownField("Language", new List<string> { "All" }, 0) { name = "csvLanguageFilter" };
            kindFilter = new DropdownField("Change", new List<string> { "All" }, 0) { name = "csvKindFilter" };
            foreach (var field in new BaseField<string>[] { keyFilter, fileFilter, languageFilter, kindFilter })
            {
                field.style.flexGrow = 1; field.style.flexBasis = Length.Percent(48); field.style.minWidth = 250;
                field.labelElement.style.minWidth = 0; field.labelElement.style.width = 86;
                filters.Add(field);
                field.RegisterValueChangedCallback(_ => FilterChanges());
            }
            matchCount = new Label { name = "csvMatchCount", style = { flexBasis = Length.Percent(100), marginTop = 4, whiteSpace = WhiteSpace.Normal } }; filters.Add(matchCount);
            review.Add(filters);
            detail = new TextField { name = "csvChangeDetail", multiline = true, isReadOnly = true };
            detail.style.height = 88; detail.style.marginTop = 8;
#if UNITY_2022_3_OR_NEWER
            detail.verticalScrollerVisibility = ScrollerVisibility.Auto;
#endif
            changes = new ListView { name = "csvChanges", fixedItemHeight = 28, virtualizationMethod = CollectionVirtualizationMethod.FixedHeight,
                makeItem = () => new Label { enableRichText = false }, bindItem = (element, index) =>
                { var change = (ProjectCsvChange)changes.itemsSource[index];
                  ((Label)element).text = change.Kind + " · " + change.Key + " · " + change.Language
                      + "    " + Compact(change.Before) + " → " + Compact(change.After); } };

            changes.RegisterSelectionChanged(selection =>
            {
                var change = selection.FirstOrDefault() as ProjectCsvChange;
                detail.style.display = change == null ? DisplayStyle.None : DisplayStyle.Flex;
                detail.SetValueWithoutNotify(change == null ? "" : Describe(change));
            }); review.Add(changes); review.Add(detail);
            recovered = new Foldout { name = "csvRecovered", text = "Recovered CSV input", value = false, style = { marginTop = 8 } };
            recovered.Add(new TextField { name = "csvRecoveredInput", multiline = true, isReadOnly = true }); review.Add(recovered);
            csvActions = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center, flexWrap = Wrap.Wrap } };
            header.Add(csvActions);
            apply = new Button(() => ApplyPreview()) { text = "Apply all changes", name = "csvApply" };
            rebuild = new Button(() => PreviewWithProgress(pendingCsv)) { name = "csvRebuild", text = "Rebuild import preview" };
            csvActions.Add(new Button(ClearPreview) { text = "Cancel preview", name = "csvCancel", style = { height = 28, marginRight = 8 } });
            csvActions.Add(apply); csvActions.Add(rebuild);
            // Keep controls readable when the host is short; scroll the page instead of collapsing buttons.
            foreach (var child in contentContainer.Children()) child.style.flexShrink = 0;
            ClearPreview(); SelectMode(false);
            RegisterCallback<DetachFromPanelEvent>(_ => Dispose());
        }

        private void UpdateReview()
        {
            bool hasChanges = plan != null && plan.Changes.Count > 0;
            review.style.display = summary.style.display = string.IsNullOrEmpty(summary.text) ? DisplayStyle.None : DisplayStyle.Flex;
            reviewHeading.text = recoveredPreview ? "Recovered import" : plan != null ? "Import preview" : "Import complete";
            filters.style.display = apply.style.display = hasChanges ? DisplayStyle.Flex : DisplayStyle.None;
            recovered.style.display = rebuild.style.display = recoveredPreview ? DisplayStyle.Flex : DisplayStyle.None;
            csvActions.style.display = hasChanges || recoveredPreview ? DisplayStyle.Flex : DisplayStyle.None;
            LocalizationEditorStyle.Primary(import, !apply.enabledSelf && !recoveredPreview);
            LocalizationEditorStyle.Primary(apply, apply.enabledSelf);
            LocalizationEditorStyle.Primary(rebuild, recoveredPreview);
            import.style.height = apply.style.height = 28;
        }

        private void SelectMode(bool showCsv)
        {
            csvTab.SetValueWithoutNotify(showCsv);
            sheetsTab.SetValueWithoutNotify(!showCsv);
            LocalizationEditorStyle.Subtab(csvTab, showCsv);
            LocalizationEditorStyle.Subtab(sheetsTab, !showCsv);
            csv.style.display = showCsv ? DisplayStyle.Flex : DisplayStyle.None;
            sheets.style.display = showCsv ? DisplayStyle.None : DisplayStyle.Flex;
        }

        public bool PreviewFile(string path)
        {
            var recovery = recoveredPreview ? CaptureState() : null;
            try { return PreviewWithProgress(EditorTextEncoding.Decode(File.ReadAllBytes(path), path, out _, out _)); }
            catch (Exception failure)
            {
                ClearPreview(); if (recovery != null) RestoreState(recovery);
                ShowError(failure.Message); return false;
            }
        }
        public bool PreviewCsv(string csv) => PreparePreview(csv, null);

        private bool PreviewWithProgress(string csv)
        {
            double nextUpdate = EditorApplication.timeSinceStartup + .25;
            bool shown = false;
            try
            {
                return PreparePreview(csv, (fraction, message) =>
                {
                    if (EditorApplication.timeSinceStartup < nextUpdate) return;
                    nextUpdate = EditorApplication.timeSinceStartup + .1;
                    shown = true;
                    if (EditorUtility.DisplayCancelableProgressBar("Preview CSV", message, fraction))
                        throw new OperationCanceledException("CSV preview cancelled.");
                });
            }
            finally { if (shown) EditorUtility.ClearProgressBar(); }
        }

        private bool PreparePreview(string csv, Action<float, string> progress)
        {
            var recovery = recoveredPreview ? CaptureState() : null;
            ClearPreview(); SelectMode(true);
            try
            {
                plan = ProjectCsv.Preview(config, csv, channelId, setId, clearEmpty.value ? CsvEmptyCellPolicy.Clear : CsvEmptyCellPolicy.Skip, null, progress);
                summary.text = $"Rows: {plan.RowCount} · Changes: {plan.Changes.Count}";
                if (plan.SkippedEmptyCells > 0) summary.text += " · Empty cells skipped: " + plan.SkippedEmptyCells;
                if (plan.NewLanguages.Count > 0) summary.text += "\nNew languages: " + string.Join(", ", plan.NewLanguages);
                if (plan.Changes.Any(c => c.Kind != ProjectCsvChangeKind.Translation))
                    summary.text += "\n" + string.Join(" · ", plan.Changes.GroupBy(c => c.Kind).Select(group => group.Key + ": " + group.Count()));
                shared.text = string.Join("\n", plan.Warnings); shared.style.display = plan.Warnings.Count == 0 ? DisplayStyle.None : DisplayStyle.Flex;
                pendingCsv = csv;
                languageFilter.choices = new[] { "All" }.Concat(plan.Changes.Select(c => c.Language).Where(code => code != null).Distinct().OrderBy(code => code)).ToList();
                kindFilter.choices = new[] { "All" }.Concat(plan.Changes.Select(c => c.Kind.ToString()).Distinct().OrderBy(kind => kind)).ToList();
                FilterChanges(); apply.SetEnabled(plan.Changes.Count > 0); UpdateReview(); ShowError(null); DraftChanged?.Invoke(); return true;
            }
            catch (Exception failure)
            {
                // A failed rebuild must not erase the only surviving copy of import input.
                if (recovery != null) RestoreState(recovery);
                ShowError(failure.Message); return false;
            }
        }
        private static string Compact(string value)
        {
            if (value == null) return "—";
            return (value.Length > 44 ? value.Substring(0, 43) + "…" : value).Replace('\r', ' ').Replace('\n', ' ');
        }

        private void FilterChanges()
        {
            if (plan == null) return;
            bool Contains(string value, string query) => string.IsNullOrEmpty(query) || value != null && value.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
            var visible = plan.Changes.Where(c => Contains(c.Key, keyFilter.value) && Contains(c.FilePath, fileFilter.value)
                && (languageFilter.value == "All" || c.Language == languageFilter.value)
                && (kindFilter.value == "All" || c.Kind.ToString() == kindFilter.value)).ToList();
            changes.ClearSelection();
            detail.SetValueWithoutNotify("");
            changes.itemsSource = visible;
            changes.RefreshItems();
            changes.style.display = visible.Count == 0 ? DisplayStyle.None : DisplayStyle.Flex;
            changes.style.height = 28 * Math.Min(visible.Count, 7) + 2;
            detail.style.display = DisplayStyle.None;
            if (visible.Count > 0) changes.selectedIndex = 0;
            bool filtered = visible.Count < plan.Changes.Count;
            matchCount.text = filtered ? $"Showing {visible.Count} of {plan.Changes.Count} changes. Filters only affect the preview." : "";
            matchCount.style.display = filtered ? DisplayStyle.Flex : DisplayStyle.None;
            apply.text = $"Apply all changes ({plan.Changes.Count})";
        }

        public bool ApplyPreview()
        {
            if (plan == null) { ShowError("Prepare an import preview first."); return false; }
            try
            {
                LocalizationProjectUndo.Record(plan.Apply(), "Import localization CSV");
                ClearPreview(); summary.text = "Undo restores translations, notes and configuration together.";
                UpdateReview(); changed?.Invoke(); return true;
            }
            catch (Exception failure) { ShowError(failure.Message + " Resolve the conflict and prepare a new preview."); apply.SetEnabled(false); UpdateReview(); return false; }
        }
        public bool ExportFile(string path)
        {
            try
            {
                string csv = ProjectCsv.Export(config, channelId, setId, includeSources.value);
                using var transaction = new EditorFileTransaction(); transaction.Add(path, EditorFileTransaction.Read(path), new UTF8Encoding(false, true).GetBytes(csv)); transaction.Execute(); ShowError(null); return true;
            }
            catch (Exception failure) { ShowError(failure.Message); return false; }
        }
        public bool CanLeave()
        {
            if (!HasPendingChanges) return true;
            if (!EditorUtility.DisplayDialog("Unapplied CSV preview", "Discard this preview? No import files have been changed.", "Discard", "Cancel")) return false;
            ClearPreview(); return true;
        }
        public void ClearPreview()
        {
            plan?.Dispose(); plan = null; changes.itemsSource = new List<ProjectCsvChange>(); changes.Rebuild(); detail.SetValueWithoutNotify("");
            changes.style.display = detail.style.display = DisplayStyle.None;
            summary.text = ""; shared.style.display = DisplayStyle.None; apply.SetEnabled(false); ShowError(null);
            keyFilter.SetValueWithoutNotify(""); fileFilter.SetValueWithoutNotify("");
            kindFilter.SetValueWithoutNotify("All"); languageFilter.SetValueWithoutNotify("All");
            pendingCsv = null; recoveredPreview = false;
            UpdateReview();
            DraftChanged?.Invoke();
        }
        private string Describe(ProjectCsvChange change)
        {
            string set = config.Sets.FirstOrDefault(s => s.Id == change.SetId)?.Name;
            return change.Kind + " · " + (set ?? "") + " · " + (change.Key ?? "") + " · " + (change.Language ?? "") + "\nBefore: " + (change.Before ?? "(missing)")
                + "\nAfter: " + (change.After ?? "(missing)") + (change.FilePath == null ? "" : "\nFile: " + change.FilePath) + (change.EntryId == null ? "" : "\nEntry ID: " + change.EntryId);
        }
        private void ShowError(string error) { status.text = error ?? ""; status.style.display = string.IsNullOrEmpty(error) ? DisplayStyle.None : DisplayStyle.Flex; }
        public void Dispose() => ClearPreview();
    }
}
