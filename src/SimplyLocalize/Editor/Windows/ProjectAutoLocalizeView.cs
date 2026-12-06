using System;
using System.Collections.Generic;
using System.Linq;
using SimplyLocalize.Editor.Data;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace SimplyLocalize.Editor.Windows
{
    /// <summary>Scan and review text bindings before saving. The host owns the selected channel/set
    /// and must resolve pending edits on other pages before opening this view.</summary>
    public sealed class ProjectAutoLocalizeView : ScrollView, IDisposable
    {
        private enum ScanScope { ActiveScene, SelectedObjects }
        private readonly LocalizationProjectConfig config;
        private readonly string channelId, setId;
        private readonly Action changed;
        private readonly VisualElement settings, results, selection;
        private readonly EnumField scope, prefabs, pattern;
        private readonly Toggle skipNumeric, skipLocalized;
        private readonly IntegerField minimum;
        private readonly TextField prefix, custom, detail;
        private readonly DropdownField destination;
        private readonly Label summary, previewSummary;
        private readonly HelpBox status, warnings;
        private readonly ListView rows;
        private readonly Button preview, apply, cancel;
        private List<AutoLocalizeCandidate> candidates = new();
        private AutoLocalizePlan plan;
        public IReadOnlyList<AutoLocalizeCandidate> Candidates => candidates.AsReadOnly();
        public AutoLocalizePlan Preview => plan;
        public bool HasPendingChanges => candidates.Count > 0;
        public event Action DraftChanged;
        internal ProjectAutoState CaptureState() => new() { Config = config, Channel = channelId, Set = setId, Initialized = true, SelectedObjects = (ScanScope)scope.value == ScanScope.SelectedObjects,
            Prefabs = (AutoLocalizePrefabMode)prefabs.value, Pattern = (AutoLocalizeKeyPattern)pattern.value, Custom = custom.value, Prefix = prefix.value,
            Minimum = minimum.value, SkipNumeric = skipNumeric.value, SkipLocalized = skipLocalized.value, Destination = destination.value,
            Candidates = candidates.Select(c => c.Capture()).ToList() };
        internal void RestoreState(ProjectAutoState state)
        {
            if (state?.Initialized != true) return;
            if (state.Config != config || state.Channel != channelId || state.Set != setId)
                throw new InvalidOperationException("Restore the original config, channel and content set before rebuilding this scan preview.");
            ClearScan(); scope.SetValueWithoutNotify(state.SelectedObjects ? ScanScope.SelectedObjects : ScanScope.ActiveScene);
            prefabs.SetValueWithoutNotify(state.Prefabs); pattern.SetValueWithoutNotify(state.Pattern); custom.SetValueWithoutNotify(state.Custom); prefix.SetValueWithoutNotify(state.Prefix);
            custom.style.display = state.Pattern == AutoLocalizeKeyPattern.Custom ? DisplayStyle.Flex : DisplayStyle.None;
            minimum.SetValueWithoutNotify(state.Minimum); skipNumeric.SetValueWithoutNotify(state.SkipNumeric); skipLocalized.SetValueWithoutNotify(state.SkipLocalized);
            if (destination.choices.Contains(state.Destination)) destination.SetValueWithoutNotify(state.Destination);
            ShowCandidates(state.Candidates.Select(c => new AutoLocalizeCandidate(c)).ToList());
            if (candidates.Count > 0) ShowError("Scan choices restored. Build and review a new preview before applying; changed objects will require a new scan.");
        }

        public ProjectAutoLocalizeView(LocalizationProjectConfig config, string channelId = null, string setId = null, Action changed = null)
        {
            this.config = config != null ? config : throw new ArgumentNullException(nameof(config));
            this.channelId = channelId ?? config.MainChannelId;
            var channel = config.Channels.Single(c => c.Id == this.channelId);
            this.setId = setId ?? channel.DefaultSetId; this.changed = changed;
            var set = config.Sets.Single(s => s.Id == this.setId);
            name = "projectAutoLocalize"; style.flexGrow = 1; horizontalScrollerVisibility = ScrollerVisibility.Hidden;
            var page = new VisualElement { style = { maxWidth = 760, paddingLeft = 12, paddingRight = 12, flexShrink = 0 } }; Add(page);
            var card = new VisualElement(); LanguagePickerStyle.Card(card); page.Add(card);
            card.Add(LanguagePickerStyle.Heading("Scan text components"));
            card.Add(new Label("New translations use " + channel.DefaultLanguage + " in " + set.Name + ".")
                { name = "autoContext", style = { whiteSpace = WhiteSpace.Normal, marginTop = 4, marginBottom = 8 } });
            settings = new VisualElement { name = "autoSettings" }; card.Add(settings);
            scope = new EnumField("Scan scope", ScanScope.ActiveScene) { name = "autoScope" }; settings.Add(scope);
            prefabs = new EnumField("Prefabs", AutoLocalizePrefabMode.Skip) { name = "autoPrefabs", tooltip = "Skip excludes prefab instances. Instance Overrides changes only scene instances. Prefab Assets edits source assets using their original text." }; settings.Add(prefabs);
            var scanning = new Foldout { text = "Text filters", name = "autoFilters", value = false }; settings.Add(scanning);
            skipLocalized = new Toggle("Skip already localized") { name = "autoSkipLocalized", value = true }; scanning.Add(skipLocalized);
            skipNumeric = new Toggle("Skip numeric-only text") { name = "autoSkipNumeric", value = true }; scanning.Add(skipNumeric);
            minimum = new IntegerField("Minimum text length") { name = "autoMinimum", value = 2 }; scanning.Add(minimum);
            var keys = new Foldout { text = "Key generation", value = false }; settings.Add(keys);
            pattern = new EnumField("Pattern", AutoLocalizeKeyPattern.ParentName) { name = "autoPattern" }; keys.Add(pattern);
            custom = new TextField("Custom pattern") { name = "autoCustom", value = "{parent}/{name}", tooltip = "Tokens: {scene}, {parent}, {name}, {text}" }; keys.Add(custom);
            prefix = new TextField("Prefix") { name = "autoPrefix" }; keys.Add(prefix);
            custom.style.display = DisplayStyle.None;
            pattern.RegisterValueChangedCallback(e => custom.style.display = (AutoLocalizeKeyPattern)e.newValue == AutoLocalizeKeyPattern.Custom ? DisplayStyle.Flex : DisplayStyle.None);
            var addresses = set.Sources.Where(s => s.Language == channel.DefaultLanguage).SelectMany(s => s.Sources)
                .Where(s => s.Kind == LocalizationSourceKind.TextTable).Select(s => s.Address).Distinct().ToList();
            addresses.Insert(0, "Automatic"); destination = new DropdownField("Text source", addresses, 0) { name = "autoDestination", tooltip = "Automatic requires a single source. If none exists, preview proposes a new JSON file." }; settings.Insert(2, destination);
            destination.RegisterValueChangedCallback(e => { CancelPreview(); e.StopPropagation(); });
            var scan = new Button(() => Scan((ScanScope)scope.value == ScanScope.SelectedObjects ? Selection.gameObjects : SceneManager.GetActiveScene().GetRootGameObjects())) { text = "Scan for text", name = "autoScan" };
            LanguagePickerStyle.Primary(scan); scan.style.alignSelf = Align.FlexStart; scan.style.marginTop = 8; card.Add(scan);
            settings.RegisterCallback<ChangeEvent<Enum>>(_ => ClearScan());
            skipNumeric.RegisterValueChangedCallback(_ => ClearScan()); skipLocalized.RegisterValueChangedCallback(_ => ClearScan());
            settings.RegisterCallback<ChangeEvent<int>>(_ => ClearScan()); settings.RegisterCallback<ChangeEvent<string>>(_ => ClearScan());
            status = new HelpBox("", HelpBoxMessageType.Error) { name = "autoStatus" }; status.style.display = DisplayStyle.None; page.Add(status);
            summary = new Label { name = "autoSummary", style = { marginTop = 10, whiteSpace = WhiteSpace.Normal } }; page.Add(summary);
            results = new VisualElement { name = "autoReview" }; page.Add(results);
            selection = new VisualElement { name = "autoSelection", style = { flexDirection = FlexDirection.Row } };
            selection.Add(new Button(() => SelectAll(true)) { text = "Select all" }); selection.Add(new Button(() => SelectAll(false)) { text = "Select none" }); results.Add(selection);
            rows = new ListView { name = "autoResults", fixedItemHeight = 30, virtualizationMethod = CollectionVirtualizationMethod.FixedHeight,
                makeItem = MakeRow, bindItem = BindRow, itemsSource = candidates };
            rows.RegisterSelectionChanged(selected => ShowDetail(selected.FirstOrDefault() as AutoLocalizeCandidate)); results.Add(rows);
            detail = new TextField { name = "autoDetail", multiline = true, isReadOnly = true }; detail.style.height = 85; results.Add(detail);
            previewSummary = new Label { name = "autoPreviewSummary", style = { whiteSpace = WhiteSpace.Normal, marginTop = 6 } }; results.Add(previewSummary);
            warnings = new HelpBox("", HelpBoxMessageType.Warning) { name = "autoWarnings" }; warnings.style.display = DisplayStyle.None; results.Add(warnings);
            var actions = new VisualElement { style = { flexDirection = FlexDirection.Row } };
            preview = new Button(() => PreviewChanges()) { text = "Preview changes", name = "autoPreview" }; LanguagePickerStyle.Primary(preview); actions.Add(preview);
            apply = new Button(() => ApplyPreview()) { text = "Apply and save", name = "autoApply" }; LanguagePickerStyle.Primary(apply); actions.Add(apply);
            cancel = new Button(CancelPreview) { text = "Cancel preview", name = "autoCancel" }; actions.Add(cancel); results.Add(actions);
            foreach (var child in contentContainer.Children()) child.style.flexShrink = 0;
            UpdateSummary(); apply.SetEnabled(false); RegisterCallback<DetachFromPanelEvent>(_ => Dispose());
        }
        private VisualElement MakeRow()
        {
            var row = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center } };
            var selected = new Toggle { name = "selected", style = { width = 24 } }; row.Add(selected);
            var key = new TextField { name = "key", style = { flexGrow = 1, flexBasis = 0, minWidth = 100 } }; row.Add(key);
            var text = new Label { name = "text", enableRichText = false, style = { flexGrow = 1, flexBasis = 0, marginLeft = 10, overflow = Overflow.Hidden, textOverflow = TextOverflow.Ellipsis } }; row.Add(text);
            selected.RegisterValueChangedCallback(e => { if (row.userData is AutoLocalizeCandidate c && plan == null) { c.Selected = e.newValue; UpdateSummary(); } });
            key.RegisterValueChangedCallback(e => { if (row.userData is AutoLocalizeCandidate c && plan == null) c.Key = e.newValue; }); return row;
        }
        private void BindRow(VisualElement row, int index)
        {
            var candidate = candidates[index]; row.userData = candidate;
            row.Q<Toggle>("selected").SetValueWithoutNotify(candidate.Selected); row.Q<TextField>("key").SetValueWithoutNotify(candidate.Key);
            row.Q<Toggle>("selected").SetEnabled(plan == null); row.Q<TextField>("key").isReadOnly = plan != null;
            row.Q<Label>("text").text = candidate.Text.Replace('\n', ' ').Replace('\r', ' '); row.tooltip = candidate.Path;
        }
        public bool Scan(IEnumerable<GameObject> roots)
        {
            ClearScan();
            try
            {
                ShowCandidates(ProjectAutoLocalize.Scan(config, roots, new AutoLocalizeOptions
                {
                    Prefabs = (AutoLocalizePrefabMode)prefabs.value, KeyPattern = (AutoLocalizeKeyPattern)pattern.value,
                    CustomPattern = custom.value, KeyPrefix = prefix.value, MinimumLength = minimum.value,
                    SkipNumericOnly = skipNumeric.value, SkipAlreadyLocalized = skipLocalized.value
                }, channelId, setId).ToList());
                if (candidates.Count == 0) SetSummary("No matching text components. Check the scan scope and text filters.");
                return true;
            }
            catch (Exception error) { ShowError(error.Message); return false; }
        }
        public bool PreviewChanges()
        {
            CancelPreview();
            try
            {
                plan = ProjectAutoLocalize.Preview(config, candidates, channelId, setId, destination.index == 0 ? null : destination.value);
                int scene = plan.Bindings.Count(b => b.PrefabPath == null), assets = plan.Bindings.Select(b => b.PrefabPath).Where(p => p != null).Distinct().Count();
                previewSummary.text = "Bindings: " + plan.Bindings.Count + " · New entries: " + plan.Bindings.Count(b => b.CreatesEntry)
                    + " · Scene objects: " + scene + " · Prefab files: " + assets
                    + (plan.CreatedSourcePath == null ? "" : "\nCreate text source: " + plan.CreatedSourcePath)
                    + (scene > 0 ? "\nSave the scene after applying these bindings." : "");
                warnings.text = string.Join("\n", plan.Warnings); warnings.style.display = plan.Warnings.Count == 0 ? DisplayStyle.None : DisplayStyle.Flex;
                settings.SetEnabled(false); rows.RefreshItems(); apply.SetEnabled(true); preview.SetEnabled(false);
                UpdateSummary();
                if (rows.selectedItem is AutoLocalizeCandidate selected) ShowDetail(selected); return true;
            }
            catch (Exception error) { ShowError(error.Message); return false; }
        }
        public bool ApplyPreview()
        {
            if (plan == null || !apply.enabledSelf) { ShowError("Prepare a valid preview first."); return false; }
            try { plan.Apply(); }
            catch (Exception error) { ShowError(error.Message + " Scan again before applying."); apply.SetEnabled(false); return false; }
            ClearScan(); SetSummary("Bindings and translations saved. Save the scene to keep its changes.");
            changed?.Invoke(); return true;
        }
        public void CancelPreview()
        {
            plan?.Dispose(); plan = null; previewSummary.text = ""; apply.SetEnabled(false); settings.SetEnabled(true);
            rows.RefreshItems(); UpdateSummary(); ShowError(null);
            warnings.style.display = DisplayStyle.None; if (rows.selectedItem is AutoLocalizeCandidate selected) ShowDetail(selected);
        }
        public void ClearScan()
        { CancelPreview(); candidates.Clear(); rows.ClearSelection(); rows.itemsSource = candidates; rows.Rebuild(); ShowDetail(null); UpdateSummary(); }
        private void ShowCandidates(List<AutoLocalizeCandidate> found)
        {
            candidates = found; rows.itemsSource = found; rows.Rebuild();
            rows.style.height = Math.Min(7, found.Count) * rows.fixedItemHeight + 2;
            UpdateSummary();
            if (found.Count > 0) rows.selectedIndex = 0;
        }
        private void SelectAll(bool selected)
        { if (plan != null) return; foreach (var candidate in candidates) candidate.Selected = selected; rows.RefreshItems(); UpdateSummary(); }
        private void UpdateSummary()
        {
            bool found = candidates.Count > 0;
            SetSummary(found ? "Found: " + candidates.Count + " · Selected: " + candidates.Count(c => c.Selected) : "");
            results.style.display = found ? DisplayStyle.Flex : DisplayStyle.None;
            selection.style.display = preview.style.display = plan == null ? DisplayStyle.Flex : DisplayStyle.None;
            apply.style.display = cancel.style.display = previewSummary.style.display = plan != null ? DisplayStyle.Flex : DisplayStyle.None;
            preview.SetEnabled(plan == null && candidates.Any(c => c.Selected)); DraftChanged?.Invoke();
        }
        private void SetSummary(string text)
        {
            summary.text = text;
            summary.style.display = text.Length == 0 ? DisplayStyle.None : DisplayStyle.Flex;
        }
        private void ShowDetail(AutoLocalizeCandidate candidate)
        {
            detail.style.display = candidate == null ? DisplayStyle.None : DisplayStyle.Flex;
            if (candidate == null) { detail.SetValueWithoutNotify(""); return; }
            var binding = plan?.Bindings.FirstOrDefault(b => b.Target == candidate.Target);
            detail.SetValueWithoutNotify(candidate.Path + "\n" + (candidate.PrefabPath ?? "Scene object") + "\n" + candidate.Text
                + (binding == null ? "" : "\n" + (binding.CreatesEntry ? "New entry: " : "Use existing entry: ") + binding.EntryId));
        }
        public bool CanLeave()
        {
            if (!HasPendingChanges) return true;
            if (!EditorUtility.DisplayDialog("Auto-Localize scan", "Discard this scan and its preview? Nothing has been saved.", "Discard", "Cancel")) return false;
            ClearScan(); return true;
        }
        private void ShowError(string message) { status.text = message ?? ""; status.style.display = string.IsNullOrEmpty(message) ? DisplayStyle.None : DisplayStyle.Flex; }
        public void Dispose() => ClearScan();
    }
}
