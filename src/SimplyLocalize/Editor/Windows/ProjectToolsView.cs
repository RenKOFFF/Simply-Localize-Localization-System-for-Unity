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
        private readonly Label summary;
        private readonly HelpBox status, shared;
        private readonly ListView changes;
        private readonly TextField detail;
        private readonly Button apply;
        private readonly VisualElement filters, csvActions;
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
                summary.style.display = DisplayStyle.Flex;
                summary.text = "Import input restored. Rebuild and review the preview before applying.";
                this.Q<Button>("csvRebuild").style.display = DisplayStyle.Flex;
                this.Q<TextField>("csvRecoveredInput").SetValueWithoutNotify(pendingCsv);
                this.Q<Foldout>("csvRecovered").style.display = DisplayStyle.Flex;
            }
            DraftChanged?.Invoke();
        }
        public ProjectToolsView(LocalizationProjectConfig config, string channelId = null, string setId = null, Action changed = null)
        {
            this.config = config != null ? config : throw new ArgumentNullException(nameof(config));
            this.channelId = channelId ?? config.MainChannelId; this.setId = setId ?? config.Channels.Single(c => c.Id == this.channelId).DefaultSetId; this.changed = changed;
            name = "projectTools"; style.flexGrow = 1;
            horizontalScrollerVisibility = ScrollerVisibility.Hidden;
            var toolbar = new Toolbar();
            toolbar.Add(sheetsTab); toolbar.Add(csvTab); Add(toolbar);
            sheetsTab.RegisterValueChangedCallback(_ => SelectMode(false));
            csvTab.RegisterValueChangedCallback(_ => SelectMode(true));
            sheets = new GoogleSheetsView(config, this.channelId, this.setId, changed);
            foreach (var page in new VisualElement[] { sheets, csv })
            {
                page.style.maxWidth = page == sheets ? 880 : 760;
                page.style.paddingLeft = page.style.paddingRight = 12;
                page.style.paddingTop = 12;
                Add(page);
            }
            var csvCard = new VisualElement();
            LanguagePickerStyle.Card(csvCard); csv.Add(csvCard);
            csvCard.Add(LanguagePickerStyle.Heading("CSV import / export"));
            csvCard.Add(new Label("Review changes before importing, or export the saved translations.") { style = { whiteSpace = WhiteSpace.Normal, marginTop = 4 } });
            clearEmpty = new Toggle("Clear values for empty CSV cells") { name = "csvClearEmpty" };
            clearEmpty.RegisterValueChangedCallback(_ => { if (plan != null) { ClearPreview(); ShowError("Empty-cell policy changed. Prepare a new preview."); } });
            includeSources = new Toggle("Include source-address columns in export") { name = "csvIncludeSources", tooltip = "Useful for explicit destinations when a language has multiple text tables." };
            var actions = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center, marginTop = 8 } };
            var import = new Button(() =>
            {
                string path = EditorUtility.OpenFilePanel("Import CSV", "", "csv"); if (path.Length == 0) return;
                PreviewFile(path);
            }) { text = "Import CSV", name = "csvImport" };
            LanguagePickerStyle.Primary(import); actions.Add(import);
            actions.Add(new Button(() => { string path = EditorUtility.SaveFilePanel("Export localization CSV", "", "translations.csv", "csv"); if (path.Length > 0) ExportFile(path); }) { text = "Export CSV", name = "csvExport" });
            csvCard.Add(actions);
            var options = new Foldout { text = "CSV options", value = false, style = { marginTop = 6 } };
            options.Add(clearEmpty); options.Add(includeSources); csvCard.Add(options);
            status = new HelpBox("", HelpBoxMessageType.Error) { name = "csvStatus" }; status.style.display = DisplayStyle.None; csv.Add(status);
            summary = new Label() { name = "csvSummary", style = { whiteSpace = WhiteSpace.Normal, marginTop = 12 } }; csv.Add(summary);
            shared = new HelpBox("", HelpBoxMessageType.Warning) { name = "csvSharedSources" }; shared.style.display = DisplayStyle.None; csv.Add(shared);
            filters = new VisualElement { name = "csvFilters" };
            keyFilter = new TextField("Key contains") { name = "csvKeyFilter" };
            fileFilter = new TextField("File contains") { name = "csvFileFilter" };
            languageFilter = new DropdownField("Language", new List<string> { "All" }, 0) { name = "csvLanguageFilter" };
            kindFilter = new DropdownField("Change", new List<string> { "All" }, 0) { name = "csvKindFilter" };
            foreach (var field in new BaseField<string>[] { keyFilter, fileFilter, languageFilter, kindFilter })
            {
                filters.Add(field);
                field.RegisterValueChangedCallback(_ => FilterChanges());
            }
            matchCount = new Label(); filters.Add(matchCount);
            filters.style.display = DisplayStyle.None; csv.Add(filters);
            detail = new TextField() { name = "csvChangeDetail", multiline = true, isReadOnly = true }; detail.style.height = 110;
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
            }); csv.Add(changes); csv.Add(detail);
            csvActions = new VisualElement { style = { flexDirection = FlexDirection.Row } };
            apply = new Button(() => ApplyPreview()) { text = "Apply all changes", name = "csvApply" }; LanguagePickerStyle.Primary(apply); apply.SetEnabled(false); csvActions.Add(apply);
            csvActions.Add(new Button(ClearPreview) { text = "Cancel preview", name = "csvCancel" }); csv.Add(csvActions);
            var recovered = new Foldout { name = "csvRecovered", text = "Recovered CSV input" }; recovered.style.display = DisplayStyle.None;
            recovered.Add(new TextField { name = "csvRecoveredInput", multiline = true, isReadOnly = true }); csv.Add(recovered);
            var rebuild = new Button(() => PreviewWithProgress(pendingCsv)) { name = "csvRebuild", text = "Rebuild import preview" }; rebuild.style.display = DisplayStyle.None; csv.Add(rebuild);
            // Keep controls readable when the host is short; scroll the page instead of collapsing buttons.
            foreach (var child in contentContainer.Children()) child.style.flexShrink = 0;
            ClearPreview(); SelectMode(false);
            RegisterCallback<DetachFromPanelEvent>(_ => Dispose());
        }
        private void SelectMode(bool showCsv)
        {
            csvTab.SetValueWithoutNotify(showCsv);
            sheetsTab.SetValueWithoutNotify(!showCsv);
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
                summary.style.display = DisplayStyle.Flex;
                summary.text = "Rows: " + plan.RowCount + " · Changes: " + plan.Changes.Count + " · Empty cells skipped: " + plan.SkippedEmptyCells
                    + (plan.NewLanguages.Count > 0 ? "\nNew languages: " + string.Join(", ", plan.NewLanguages) : "");
                if (plan.Changes.Count > 0)
                    summary.text += "\n" + string.Join(" · ", plan.Changes.GroupBy(c => c.Kind).Select(group => group.Key + ": " + group.Count()));
                shared.text = string.Join("\n", plan.Warnings); shared.style.display = plan.Warnings.Count == 0 ? DisplayStyle.None : DisplayStyle.Flex;
                pendingCsv = csv;
                languageFilter.choices = new[] { "All" }.Concat(plan.Changes.Select(c => c.Language).Where(code => code != null).Distinct().OrderBy(code => code)).ToList();
                kindFilter.choices = new[] { "All" }.Concat(plan.Changes.Select(c => c.Kind.ToString()).Distinct().OrderBy(kind => kind)).ToList();
                filters.style.display = plan.Changes.Count == 0 ? DisplayStyle.None : DisplayStyle.Flex;
                csvActions.style.display = plan.Changes.Count == 0 ? DisplayStyle.None : DisplayStyle.Flex;
                FilterChanges(); apply.SetEnabled(plan.Changes.Count > 0); ShowError(null); DraftChanged?.Invoke(); return true;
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
            matchCount.text = visible.Count + " of " + plan.Changes.Count + " changes";
        }

        public bool ApplyPreview()
        {
            if (plan == null) { ShowError("Prepare an import preview first."); return false; }
            try
            {
                LocalizationProjectUndo.Record(plan.Apply(), "Import localization CSV"); ClearPreview(); summary.style.display = DisplayStyle.Flex; summary.text = "Import saved. Undo restores translations, notes and configuration together."; changed?.Invoke(); return true;
            }
            catch (Exception failure) { ShowError(failure.Message + " Resolve the conflict and prepare a new preview."); apply.SetEnabled(false); return false; }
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
            changes.style.display = detail.style.display = csvActions.style.display = DisplayStyle.None;
            summary.style.display = DisplayStyle.None; summary.text = ""; shared.style.display = DisplayStyle.None; apply.SetEnabled(false); ShowError(null);
            filters.style.display = DisplayStyle.None;
            keyFilter.SetValueWithoutNotify(""); fileFilter.SetValueWithoutNotify("");
            kindFilter.SetValueWithoutNotify("All"); languageFilter.SetValueWithoutNotify("All");
            pendingCsv = null; recoveredPreview = false;
            var recovered = this.Q<Foldout>("csvRecovered"); if (recovered != null) recovered.style.display = DisplayStyle.None;
            var rebuild = this.Q<Button>("csvRebuild"); if (rebuild != null) rebuild.style.display = DisplayStyle.None;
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
