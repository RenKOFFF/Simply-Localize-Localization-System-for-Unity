using System;
using System.Collections.Generic;
using System.Linq;
using SimplyLocalize.Editor.Data;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine.UIElements;

namespace SimplyLocalize.Editor.Windows
{
    /// <summary>Search and edit translations across the sets of one channel.
    /// The host must call CanLeave before replacing a view with pending changes.</summary>
    public sealed class ProjectTranslationsView : VisualElement, IDisposable
    {
        private readonly LocalizationProjectConfig config;
        private readonly string channelId;
        private string setId;
        internal event Action<string> SelectedSetChanged;
        private readonly Dictionary<string, ProjectViewDraft> parked = new();
        internal List<ProjectViewDraft> CaptureParked() => parked.Values.Select(d => d.Copy()).ToList();
        internal void RestoreParked(IEnumerable<ProjectViewDraft> drafts)
        {
            foreach (var draft in drafts)
            {
                draft.ValidateRoute(config, ProjectViewDraft.DraftKind.Text, channelId);
                parked.Add(draft.Entry, draft.Copy());
            }
            UpdateSave();
        }
        private void ClearParked() { foreach (var d in parked.Values) d.Dispose(); parked.Clear(); }
        private readonly ILocalizationEditorTextReader reader;
        private readonly Action changed;
        private EditorProjectTextData data;
        private LocalizationProjectEdit edit;
        private readonly Dictionary<string, string> values = new(), destinations = new();
        private EntrySearchView browser;
        internal string TablePath { get => library.Scope?.Path; set => library.Pick(library.Library?.Scopes.FirstOrDefault(scope => scope.Path == value)); }
        internal string SearchQuery { get => browser.Query; set => browser.Query = value; }
        private TranslationLibraryView library;
        private PopupField<TranslationTableLibrary.Table> newTable;
        private string returnSet, returnEntry;
        private Label listHeading;
        private HashSet<TranslationTableLibrary.Table> scopedTables;
        private EntryEditorPane pane;
        private ScrollView details => pane.Details;
        private HelpBox message;
        private string selected, pendingKey, editError;
        private string originalDescription, pendingDescription;
        private readonly List<TextField> translationFields = new();
        private readonly Dictionary<string, Label> translationHints = new();
        private bool disposed;
        private LocalizationDraftBaseline restoredBaseline;
        private ProjectViewDraft blockedDraft;
        public bool HasPendingChanges => parked.Count > 0 || CurrentPending;
        private bool CurrentPending => blockedDraft != null || edit != null && (values.Count > 0 || pendingKey != data.Entries[selected] || pendingDescription != originalDescription);
        public event Action DraftChanged;
        public ProjectViewDraft CaptureDraft()
        {
            if (blockedDraft != null) return blockedDraft.Copy();
            if (!CurrentPending) return null;
            return new ProjectViewDraft { Active = true, Kind = ProjectViewDraft.DraftKind.Text, Config = config, Channel = channelId, Set = setId, Entry = selected,
                Key = pendingKey, Description = pendingDescription, Baseline = restoredBaseline ?? edit.CaptureBaseline(),
                Values = values.Select(p => new ProjectViewDraft.Value { Language = p.Key, Text = p.Value, Removed = p.Value == null,
                    Destination = destinations.TryGetValue(p.Key, out var address) ? address : null }).ToList() };
        }
        public void RestoreDraft(ProjectViewDraft snapshot)
        {
            snapshot.ValidateRoute(config, ProjectViewDraft.DraftKind.Text, channelId, setId);
            if (CurrentPending) throw new InvalidOperationException("Save or discard the existing draft first.");
            SelectEntry(snapshot.Entry);
            if (edit == null || data == null || snapshot.Values.Any(v => !data.Languages.Contains(v.Language)))
            {
                CloseEdit(); blockedDraft = snapshot.Copy();
                details.Clear(); details.Add(new ProjectDraftRecoveryView(blockedDraft, "The entry or its source is no longer available for editing.", RetryDraft, DiscardCurrent));
                DraftChanged?.Invoke(); return;
            }
            restoredBaseline = snapshot.Baseline; pendingKey = snapshot.Key; pendingDescription = snapshot.Description;
            foreach (var item in snapshot.Values) { values[item.Language] = item.Removed ? null : item.Text; if (!string.IsNullOrEmpty(item.Destination)) destinations[item.Language] = item.Destination; }
            BuildDetails(); UpdateSave();
            try { restoredBaseline.Validate(); } catch (Exception failure) { ShowError(failure.Message); }
        }
        private void RetryDraft() { using var snapshot = CaptureDraft(); CloseEdit(); RestoreDraft(snapshot); }
        public string SelectedEntryId => selected;
        public ProjectTranslationsView(LocalizationProjectConfig config, string channelId = null, string setId = null,
            Action changed = null, ILocalizationEditorTextReader reader = null)
        {
            this.config = config != null ? config : throw new ArgumentNullException(nameof(config));
            this.channelId = channelId ?? config.MainChannelId;
            this.setId = setId ?? config.Channels.Single(c => c.Id == this.channelId).DefaultSetId;
            this.changed = changed; this.reader = reader;
            name = "projectTranslations"; style.flexGrow = 1; style.minHeight = 0;
            RegisterCallback<AttachToPanelEvent>(_ => LocalizationProjectUndo.Changed += OnHistory);
            RegisterCallback<DetachFromPanelEvent>(_ => { LocalizationProjectUndo.Changed -= OnHistory; Dispose(); });
            RegisterCallback<KeyDownEvent>(e =>
            {
                if (e.keyCode != UnityEngine.KeyCode.S || !(e.ctrlKey || e.commandKey) || e.shiftKey || e.altKey) return;
                e.StopImmediatePropagation(); e.imguiEvent?.Use(); SaveChanges();
            }, TrickleDown.TrickleDown);
            Build(); Reload();
        }
        private void Build()
        {
            var toolbar = new Toolbar();
            toolbar.style.flexShrink = 0;
            library = new TranslationLibraryView();
            toolbar.Add(library);
            toolbar.Add(new VisualElement { style = { flexGrow = 1 } });
            toolbar.Add(new ToolbarButton(() => { if (CanLeave()) Reload(); }) { text = "Reload from disk", name = "reloadText" }); Add(toolbar);
            message = new HelpBox("", HelpBoxMessageType.Error) { name = "textMessage" }; message.style.display = DisplayStyle.None; Add(message);
            var split = new TwoPaneSplitView(0, 285, TwoPaneSplitViewOrientation.Horizontal);
            split.style.flexGrow = 1; split.style.minWidth = 0; split.style.minHeight = 0; Add(split);
            var left = new VisualElement { style = { minWidth = 180 } };
            browser = new EntrySearchView(config, channelId, LocalizationEntryKind.Text, reader, OpenResult, library: library);
            browser.DraftKey = e => e.Id == selected && edit != null ? pendingKey : parked.TryGetValue(e.Id, out var draft) ? draft.Key : null;
            browser.DraftText = (e, language, saved) =>
            {
                if (e.Id == selected && values.TryGetValue(language, out var value)) return value;
                if (!parked.TryGetValue(e.Id, out var draft)) return saved;
                var cell = draft.Values.FirstOrDefault(v => v.Language == language);
                return cell == null ? saved : cell.Removed ? null : cell.Text;
            };
            listHeading = LocalizationEditorStyle.Heading("Keys");
            left.Add(listHeading); left.Add(browser);
            browser.SearchToggled = SearchToggled;
            library.Changed += ChangeScope;
            newTable = new PopupField<TranslationTableLibrary.Table>("Table",
                new List<TranslationTableLibrary.Table> { null }, 0, TableLabel, TableLabel) { name = "newKeyTable" };
            split.Add(left);
            pane = new EntryEditorPane(LocalizationEntryKind.Text, () => SaveChanges(), DiscardCurrent, left, AddFromLibrary, newTable);
            split.Add(pane);
        }

        private void DiscardCurrent()
        {
            if (parked.Count == 0) { Reload(true); return; }
            // Reload(true) would also drop drafts in other tables and search results.
            if (!CurrentPending) return;
            CloseEdit();
            if (selected == null) { ShowError(null); ClearSelection(null); return; }
            SelectEntry(selected);
            UpdateSave();
        }
        private static string TableLabel(TranslationTableLibrary.Table table) => table?.Path ?? "Choose a table";

        private void UpdateLibraryControls()
        {
            var scope = library.Scope;
            listHeading.text = browser.Searching ? "Results · all tables" : "Keys";
            var tables = scope?.Tables ?? library.Library.Tables.Where(t => t.SetId == setId).ToList();
            var previous = newTable.value;
            newTable.choices = new TranslationTableLibrary.Table[] { null }.Concat(tables).ToList();
            newTable.SetValueWithoutNotify(tables.Count == 1 ? tables[0] : tables.Contains(previous) ? previous : null);
            newTable.style.display = tables.Count > 1 ? DisplayStyle.Flex : DisplayStyle.None;
        }

        private bool InScope(ChannelEntrySearch.Entry entry)
        {
            return entry.Sources != null && entry.Sources.Any(s =>
                scopedTables.Contains(library.Library.Owner(entry.SetId, s.Key, s.Value)));
        }

        private void ChangeScope()
        {
            returnSet = returnEntry = null;
            browser.ClearSearch();
            ApplyScope();
            var first = browser.FirstInScope;
            if (first == null) ClearSelection(library.Scope?.Tables.FirstOrDefault()?.SetId);
            else if (first.Id == selected && edit != null)
            {
                foreach (string code in destinations.Keys.Where(c => !values.ContainsKey(c)).ToArray()) destinations.Remove(code);
                BuildDetails();
                browser.Select(selected, reveal: true);
            }
            else OpenResult(first.SetId, first.Id, null);
        }

        private void ClearSelection(string targetSet)
        {
            var draft = CaptureDraft();
            if (draft != null) parked[draft.Entry] = draft;
            CloseEdit(); selected = null; browser.Select(null); details.Clear();
            if (targetSet != null && targetSet != setId) { setId = targetSet; SelectedSetChanged?.Invoke(setId); }
            UpdateLibraryControls();
            pane.ShowPrompt(browser.FirstInScope == null);
            UpdateSave();
        }

        private void ApplyScope()
        {
            scopedTables = library.Scope == null ? null : new HashSet<TranslationTableLibrary.Table>(library.Scope.Tables);
            browser.FilterTree(library.Scope == null ? null : InScope);
            UpdateLibraryControls();
        }

        private void SearchToggled(bool searching)
        {
            if (searching && (library.Scope != null || selected != null)) { returnSet = setId; returnEntry = selected; }
            if (!searching && returnSet != null)
            {
                if (returnEntry != null && config.Sets.Any(s => s.Id == returnSet && s.Entries.Any(e => e.Id == returnEntry)))
                    OpenResult(returnSet, returnEntry, null);
                else ClearSelection(returnSet);
                returnSet = returnEntry = null;
            }
            UpdateLibraryControls();
        }

        private bool AddFromLibrary(string key)
        {
            if (newTable.choices.Count > 2 && newTable.value == null)
            { ShowError("Choose the table for the new key."); return false; }
            var target = library.Library.Tables.Count > 1 ? library.Scope?.Table ?? newTable.value : null;
            if (AddEntry(key, target))
            {
                returnSet = returnEntry = null;
                browser.ClearSearch();
                if (target != null)
                {
                    string id = selected;
                    var scope = library.Library.Scopes.First(s => s.Table?.SetId == target.SetId &&
                        s.Table.Provider == target.Provider && s.Table.Pattern == target.Pattern);
                    library.Pick(scope);
                    OpenResult(target.SetId, id, null);
                }
                return true;
            }
            return false;
        }

        /// <summary>Returns false on Cancel or a failed Save. Discard is an explicit user choice.</summary>
        public bool CanLeave()
        {
            if (!HasPendingChanges) return true;
            int choice = EditorUtility.DisplayDialogComplex("Unsaved localization text", "Save pending translation changes before leaving?", "Save", "Cancel", "Discard");
            if (choice == 1) return false;
            if (choice == 0) return SaveChanges();
            ClearParked(); CloseEdit(); return true;
        }
        /// <summary>Reload after an explicit discard, or when no edit is pending. Never silently drops typed text.</summary>
        public bool Reload(bool discard = false)
        {
            if (HasPendingChanges && !discard) { ShowError("Save or discard the current entry before reloading."); return false; }
            CloseEdit(); ClearParked(); browser.Invalidate();
            try
            {
                library.Refresh(new TranslationTableLibrary(config, channelId));
                ApplyScope();
                data = EditorProjectTextData.Load(config, channelId, setId, reader); ShowError(null);
                if (selected != null && data.Entries.ContainsKey(selected)) SelectEntry(selected);
                else { selected = null; ShowEmpty(); }
                return true;
            }
            catch (Exception failure) { data = null; details.Clear(); ShowError(failure.Message); return false; }
        }
        public void SelectEntry(string entryId)
        {
            if (CurrentPending) throw new InvalidOperationException("Save or discard the current edit before selecting another entry.");
            CloseEdit(); selected = entryId;
            try
            {
                // Capture write baselines before reading the displayed values. Later external edits fail Commit.
                try { edit = new LocalizationProjectEdit(config, setId); }
                catch (Exception failure) { editError = failure.Message; }
                data = EditorProjectTextData.Load(config, channelId, setId, reader);
                if (!data.Entries.ContainsKey(entryId)) throw new ArgumentException("This text entry no longer belongs to the selected set.");
                pendingKey = data.Entries[entryId];
                originalDescription = pendingDescription = edit != null ? edit.GetDescription(entryId) : LocalizationProjectNotes.Load(config).TryGetValue(entryId, out var note) ? note : "";
                ShowError(null); BuildDetails(); browser.Select(selected, reveal: true);
            }
            catch (Exception failure) { CloseEdit(); selected = null; details.Clear(); ShowError(failure.Message); }
        }
        internal void OpenResult(string targetSet, string id, string language)
        {
            if (selected != id || targetSet != setId)
            {
                var draft = CaptureDraft();
                if (draft != null) parked[draft.Entry] = draft;
                CloseEdit();
                bool switched = targetSet != setId;
                setId = targetSet;
                if (parked.TryGetValue(id, out var previous))
                {
                    parked.Remove(id);
                    using (previous) RestoreDraft(previous);
                }
                else SelectEntry(id);
                if (switched) { UpdateLibraryControls(); SelectedSetChanged?.Invoke(setId); }
                UpdateSave();
            }
            var field = language == null ? null : details.Q<TextField>("translation_" + language);
            if (field != null) { field.Focus(); if (panel != null) details.ScrollTo(field); }
        }

        private void BuildDetails()
        {
            details.Clear();
            translationFields.Clear(); translationHints.Clear();
            var key = new TextField("Key") { name = "entryKey", value = pendingKey }; key.SetEnabled(edit != null);
            key.RegisterValueChangedCallback(e => { pendingKey = e.newValue; UpdateSave(); });
            LocalizationCodeSearchView.AddKeyRow(details, key, config, selected, data.Entries[selected]);
            var description = new TextField("Translator note") { name = "entryDescription", value = pendingDescription, multiline = true }; description.SetEnabled(edit != null);
            description.RegisterValueChangedCallback(e => { if (edit == null) return; pendingDescription = e.newValue; UpdateSave(); }); details.Add(description);
            if (edit == null) details.Add(new HelpBox("Preview only. " + editError, HelpBoxMessageType.Warning));
            var origins = data.Languages.Select(language => data.TryGetDirect(selected, language, out var cell)
                ? library.Library.Owner(setId, language, cell.Source) : null).Where(table => table != null).Distinct().ToList();
            var preferred = library.Scope == null ? null : origins.Count == 1 ? origins[0] :
                !browser.Searching && origins.Contains(library.Scope?.Table) ? library.Scope.Table : null;
            foreach (string code in data.Languages)
            {
                var card = new VisualElement(); LocalizationEditorStyle.CompactCard(card);
                var header = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center, marginBottom = 4 } };
                var language = LocalizationEditorStyle.Heading(config.Languages.Single(l => l.Code == code).DisplayName + " · " + code);
                language.style.whiteSpace = WhiteSpace.Normal;
                language.style.flexGrow = 1;
                header.Add(language);
                card.Add(header);
                bool exists = data.TryGetDirect(selected, code, out var direct);
                var value = new TextField { name = "translation_" + code, value = values.TryGetValue(code, out var pending) ? pending ?? "" : direct?.Value ?? "", multiline = true };
                value.style.height = 56;
                value.style.flexShrink = 0;
                value.style.whiteSpace = WhiteSpace.Normal;
#if UNITY_2022_3_OR_NEWER
                value.verticalScrollerVisibility = ScrollerVisibility.Auto;
#endif
                value.tooltip = "Tab / Shift+Tab: next / previous translation. Enter: new line.";
                value.SetEnabled(edit != null);
                translationFields.Add(value);
                value.RegisterCallback<KeyDownEvent>(e => NavigateTranslations(e, value), TrickleDown.TrickleDown);
                value.RegisterValueChangedCallback(e =>
                {
                    if (e.newValue == (direct?.Value ?? "")) values.Remove(code);
                    else values[code] = e.newValue;
                    RefreshTranslationHints(); UpdateSave();
                });
                card.Add(value);
                var hint = new Label { name = "translationFallback_" + code, enableRichText = false, style = { whiteSpace = WhiteSpace.Normal } };
                translationHints.Add(code, hint); card.Add(hint);
                var sourceInfo = new VisualElement { style = { display = DisplayStyle.None, marginTop = 6 } };
                var sourceToggle = new Foldout { name = "translationSource_" + code, text = "Source", value = false };
                sourceToggle.style.flexShrink = 0;
                sourceToggle.RegisterValueChangedCallback(e => sourceInfo.style.display = e.newValue ? DisplayStyle.Flex : DisplayStyle.None);
                sourceInfo.Add(new Label(exists ? direct.Source.ProviderId + ": " + direct.Source.Address : "No direct translation")
                    { name = "translationOrigin_" + code, style = { whiteSpace = WhiteSpace.Normal } });
                var sources = config.Sets.Single(s => s.Id == setId).Sources.FirstOrDefault(s => s.Language == code)?.Sources
                    .Where(s => s.Kind == LocalizationSourceKind.TextTable).Select(s => s.Address).ToList() ?? new List<string>();
                if (!exists && !destinations.ContainsKey(code) && preferred != null &&
                    preferred.Addresses.TryGetValue(code, out var paired)) destinations[code] = paired;
                if (exists)
                {
                    string fullPath = direct.AssetPath ?? direct.Source.Address;
                    int start = fullPath.IndexOf("/" + code + "/", StringComparison.Ordinal);
                    string displayPath = start >= 0 ? fullPath.Substring(start + 1) : fullPath;
                    header.Add(new Label(displayPath)
                    {
                        name = "translationFile_" + code, tooltip = fullPath, enableRichText = false,
                        style = { opacity = 0.85f, overflow = Overflow.Hidden, textOverflow = TextOverflow.Ellipsis, marginRight = 10, minWidth = 0, maxWidth = Length.Percent(45) }
                    });
                }
                bool needsChoice = preferred != null && !preferred.Addresses.ContainsKey(code) && sources.Count == 1;
                if (!exists && (sources.Count > 1 || needsChoice))
                {
                    var destination = new DropdownField("Write to", new[] { "Choose a source" }.Concat(sources).ToList(), "Choose a source") { name = "translationDestination_" + code };
                    if (destinations.TryGetValue(code, out var chosen)) destination.SetValueWithoutNotify(chosen);
                    if (needsChoice) value.SetEnabled(edit != null && destinations.ContainsKey(code));
                    destination.RegisterValueChangedCallback(e =>
                    {
                        if (sources.Contains(e.newValue)) destinations[code] = e.newValue; else destinations.Remove(code);
                        if (needsChoice) value.SetEnabled(edit != null && destinations.ContainsKey(code));
                        UpdateSave();
                    }); card.Add(destination);
                }
                if (exists)
                {
                    var remove = new Button(() => { values[code] = null; value.SetValueWithoutNotify(""); RefreshTranslationHints(); UpdateSave(); }) { text = "Delete value from source", name = "removeTranslation_" + code };
                    remove.SetEnabled(edit != null); sourceInfo.Add(remove);
                }
                header.Add(sourceToggle);
                card.Add(sourceInfo); details.Add(card);
            }
            RefreshTranslationHints();
            UpdateSave();
            var management = new Foldout { text = "Move or remove entry", name = "manageText", value = false };
            management.style.marginTop = 8;
            management.Add(new ProjectEntryMovePicker(config, setId, LocalizationSourceKind.TextTable, "Text", (target, addresses) => MoveEntry(target, addresses)));
            management.Add(new Button(() =>
            {
                if (EditorUtility.DisplayDialog("Remove localization entry", "Remove this key and its translations from the selected set? Shared source keys still used by another registered entry are kept.", "Remove", "Cancel")) RemoveEntry();
            }) { text = "Remove entry", name = "deleteText" }); management.SetEnabled(edit != null); details.Add(management);
        }
        private void RefreshTranslationHints()
        {
            foreach (string language in data.Languages)
            {
                var hint = translationHints[language];
                if (!data.TryResolve(selected, language, values, out var resolved))
                    hint.text = "Translation unavailable";
                else if (resolved.Language != language)
                    hint.text = "Fallback · " + resolved.Language + ": " +
                        (string.IsNullOrWhiteSpace(resolved.Value) ? "Whitespace only" : resolved.Value);
                else hint.text = string.IsNullOrWhiteSpace(resolved.Value) ? "Whitespace only · displayed as blank in game" : "";
                hint.style.display = hint.text.Length == 0 ? DisplayStyle.None : DisplayStyle.Flex;
            }
        }

        private void NavigateTranslations(KeyDownEvent evt, TextField field)
        {
            if (evt.ctrlKey || evt.commandKey || evt.altKey) return;
            if (evt.keyCode != UnityEngine.KeyCode.Tab && evt.character != '\t') return;

            evt.StopImmediatePropagation();
#if UNITY_6000_0_OR_NEWER
            field.focusController.IgnoreEvent(evt);
            // The Editor would otherwise translate this key into a second navigation event.
            evt.imguiEvent?.Use();
#else
            evt.PreventDefault();
#endif
            // Some platforms send a second event for the typed character.
            if (evt.keyCode != UnityEngine.KeyCode.Tab) return;
            int next = translationFields.IndexOf(field) + (evt.shiftKey ? -1 : 1);
            VisualElement target;
            if (next < 0) target = details.Q<TextField>("entryDescription");
            else if (next == translationFields.Count && pane.Save.enabledInHierarchy) { pane.Save.Focus(); return; }
            else if (next == translationFields.Count) target = details.Q<TextField>("entryKey");
            else target = translationFields[next];
            target.Focus();
            details.ScrollTo(target);
        }

        public bool SaveChanges()
        {
            if (!HasPendingChanges) return true;
            try
            {
                if (blockedDraft != null) throw new InvalidOperationException("Restore the missing source or discard the recovered draft before saving.");
                using var active = CaptureDraft();
                var drafts = parked.Values.ToList();
                if (active != null) drafts.Add(active);
                CommitDrafts(config, channelId, drafts); ClearParked(); CloseEdit(); Reload(); changed?.Invoke(); return true;
            }
            catch (Exception failure) { ShowError(failure.Message); return false; }
        }
        internal static void CommitDrafts(LocalizationProjectConfig config, string channelId, IReadOnlyList<ProjectViewDraft> drafts)
        {
            using var transaction = new LocalizationProjectEdit(config, drafts.Select(d => d.Set).Distinct().ToArray());
            foreach (var draft in drafts)
            {
                draft.ValidateRoute(config, ProjectViewDraft.DraftKind.Text, channelId);
                draft.Baseline.Validate();
                transaction.RenameTextEntry(draft.Entry, draft.Key);
                transaction.SetDescription(draft.Entry, draft.Description);
                foreach (var cell in draft.Values)
                    if (cell.Removed) transaction.RemoveTranslation(draft.Entry, cell.Language);
                    else transaction.SetTranslation(draft.Entry, cell.Language, cell.Text, cell.Destination);
            }
            LocalizationProjectUndo.Record(transaction.Commit(), "Edit localization text");
        }

        public bool AddEntry(string key) => AddEntry(key, null);

        private bool AddEntry(string key, TranslationTableLibrary.Table target)
        {
            if (HasPendingChanges) { ShowError("Save or discard the current entry first."); return false; }
            try
            {
                string targetSet = target?.SetId ?? setId;
                using var registration = new LocalizationProjectEdit(config, target == null ? Array.Empty<string>() : new[] { targetSet });
                string id = registration.Draft.Sets.Single(s => s.Id == targetSet).AddEntry(key).Id;
                // A manually authored key may already exist in several files; do not publish ambiguity.
                var snapshot = EditorProjectTextData.Load(registration.Draft, channelId, targetSet, reader);
                if (target != null)
                {
                    bool existing = snapshot.Languages.Any(l => snapshot.TryGetDirect(id, l, out _));
                    if (!existing)
                    {
                        var channel = config.Channels.Single(c => c.Id == channelId);
                        string language = target.Addresses.ContainsKey(channel.DefaultLanguage)
                            ? channel.DefaultLanguage : channel.Languages.First(target.Addresses.ContainsKey);
                        registration.SetTranslation(id, language, "", target.Addresses[language]);
                    }
                    else if (!snapshot.Languages.Any(l => snapshot.TryGetDirect(id, l, out var cell) &&
                        TranslationTableLibrary.Contains(target, targetSet, l, cell.Source)))
                        throw new InvalidOperationException("This key already exists in another table. Register it there.");
                }
                LocalizationProjectUndo.Record(registration.Commit(), "Register localization text");
                bool switched = targetSet != setId;
                CloseEdit(); setId = targetSet; selected = id; Reload();
                if (switched) SelectedSetChanged?.Invoke(setId);
                changed?.Invoke(); return true;
            }
            catch (Exception failure) { ShowError(failure.Message); return false; }
        }
        public bool MoveEntry(string targetSetId, IReadOnlyDictionary<string, string> destinationAddresses = null) => ApplyEntryOperation("Move localization text", transaction => transaction.MoveTextEntry(selected, targetSetId, destinationAddresses), targetSetId);
        public bool RemoveEntry() => ApplyEntryOperation("Remove localization text", transaction => transaction.RemoveTextEntry(selected));
        private bool ApplyEntryOperation(string label, Action<LocalizationProjectEdit> operation, string targetSetId = null)
        {
            if (HasPendingChanges) { ShowError("Save or discard the current entry first."); return false; }
            try
            {
                using var transaction = new LocalizationProjectEdit(config, targetSetId == null ? new[] { setId } : new[] { setId, targetSetId });
                operation(transaction); LocalizationProjectUndo.Record(transaction.Commit(), label); CloseEdit(); selected = null; Reload(); changed?.Invoke(); return true;
            }
            catch (Exception failure) { ShowError(failure.Message); return false; }
        }
        private void ShowEmpty()
        {
            details.Clear();
            UpdateSave();
            var unregistered = data.Languages.SelectMany(data.GetUnregistered).GroupBy(c => c.Key).OrderBy(g => g.Key, StringComparer.Ordinal).ToArray();
            if (unregistered.Length == 0) { pane.ShowPrompt(browser.FirstInScope == null); return; }
            details.Add(new HelpBox("These keys exist in source files but are not registered in this set. They are ignored by runtime until registered.", HelpBoxMessageType.Info));
            var extras = new ListView(unregistered, 28, () => new Button(), (element, index) =>
            {
                var button = (Button)element; string key = unregistered[index].Key; button.text = "Register " + key;
                button.clickable = new Clickable(() => AddEntry(key));
            }) { name = "unregisteredText" }; extras.style.height = 200; details.Add(extras);
        }
        private void UpdateSave()
        {
            pane.SetActions(blockedDraft == null && (edit != null || parked.Count > 0), CurrentPending, parked.Count);
            browser?.DraftChanged(); DraftChanged?.Invoke();
        }
        private void ShowError(string error) { message.text = error ?? ""; message.style.display = string.IsNullOrEmpty(error) ? DisplayStyle.None : DisplayStyle.Flex; }
        private void OnHistory() { if (HasPendingChanges) ShowError("History changed while this edit was open. Discard and reload before saving."); else Reload(); }
        private void CloseEdit()
        {
            if (!disposed) pane.RestoreSidebar();
            pane.SetActions(false, false);
            edit?.Dispose(); edit = null; values.Clear(); destinations.Clear(); editError = null;
            restoredBaseline = null; blockedDraft?.Dispose(); blockedDraft = null;
        }
        public void Dispose() { if (disposed) return; disposed = true; LocalizationProjectUndo.Changed -= OnHistory; ClearParked(); CloseEdit(); }
    }
}
