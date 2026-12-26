using System;
using System.Collections.Generic;
using System.Linq;
using SimplyLocalize.Editor.AssetPreviews;
using SimplyLocalize.Editor.Data;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace SimplyLocalize.Editor.Windows
{
    /// <summary>Asset entry authoring for one channel/set. Hosts must call CanLeave before replacing a pending view.</summary>
    public sealed class ProjectAssetsView : VisualElement, IDisposable
    {
        internal static string PreviewBesideFieldPref => "SimplyLocalize.Assets.PreviewBesideField." + Application.dataPath;
        private const string LayoutStyleGuid = "6937371a6bf14ed58092847685997678";
        private readonly LocalizationProjectConfig config;
        private readonly string channelId, setId;
        private readonly ILocalizationEditorAssetReader reader;
        private readonly Action changed;
        private EditorProjectAssetData data;
        private LocalizationProjectAssetEdit edit;
        private readonly Dictionary<string, Object> values = new();
        private readonly HashSet<string> removed = new();
        private readonly Dictionary<string, string> destinations = new();
        private readonly TranslationLibraryView library = new(showSingleTable: true);
        private EntrySearchView browser;
        private Label listHeading;
        internal string TablePath { get => library.Scope?.Path; set => library.Pick(library.Library?.Scopes.FirstOrDefault(scope => scope.Path == value)); }
        internal string SearchQuery { get => browser.Query; set => browser.Query = value; }
        private readonly List<Action> previews = new();
        private EntryEditorPane pane;
        private ScrollView details => pane.Details;
        private HelpBox message;
        private VisualElement previewLayout;
        private string selected, pendingKey, editError;
        private Type previewType = typeof(Object);
        private bool disposed;
        private LocalizationDraftBaseline restoredBaseline;
        private ProjectViewDraft blockedDraft;
        public event Action DraftChanged;
        public string SelectedEntryId => selected;
        public bool HasPendingChanges => blockedDraft != null || edit != null && (values.Count > 0 || removed.Count > 0 || pendingKey != data.Entries[selected]);
        public ProjectViewDraft CaptureDraft()
        {
            if (blockedDraft != null) return blockedDraft.Copy();
            if (!HasPendingChanges) return null;
            return new ProjectViewDraft { Active = true, Kind = ProjectViewDraft.DraftKind.Asset, Config = config, Channel = channelId, Set = setId, Entry = selected,
                Key = pendingKey, Baseline = restoredBaseline ?? edit.CaptureBaseline(),
                Values = values.Keys.Concat(removed).Distinct().Select(code => new ProjectViewDraft.Value { Language = code, Removed = removed.Contains(code),
                    Asset = values.TryGetValue(code, out var value) ? value : null, HadAsset = values.TryGetValue(code, out value) && !ReferenceEquals(value, null),
                    Destination = destinations.TryGetValue(code, out var address) ? address : null }).ToList() };
        }
        public void RestoreDraft(ProjectViewDraft snapshot)
        {
            snapshot.ValidateRoute(config, ProjectViewDraft.DraftKind.Asset, channelId, setId);
            if (HasPendingChanges) throw new InvalidOperationException("Save or discard the existing draft first.");
            SelectEntry(snapshot.Entry); string reason = null;
            try { snapshot.ValidateValues(); } catch (Exception failure) { reason = failure.Message; }
            if (reason != null || edit == null || data == null || snapshot.Values.Any(v => !data.Languages.Contains(v.Language)))
            {
                CloseEdit(); blockedDraft = snapshot.Copy(); details.Clear();
                details.Add(new ProjectDraftRecoveryView(blockedDraft, reason ?? "The entry or its source is no longer available for editing.", RetryDraft, () => Reload(true)));
                DraftChanged?.Invoke(); return;
            }
            restoredBaseline = snapshot.Baseline; pendingKey = snapshot.Key;
            foreach (var item in snapshot.Values)
            {
                if (item.Removed) removed.Add(item.Language); else values[item.Language] = item.Asset;
                if (!string.IsNullOrEmpty(item.Destination)) destinations[item.Language] = item.Destination;
            }
            BuildDetails(); UpdateSave();
            try { restoredBaseline.Validate(); } catch (Exception failure) { ShowError(failure.Message); }
        }
        private void RetryDraft() { using var snapshot = CaptureDraft(); CloseEdit(); Reload(); RestoreDraft(snapshot); }
        public ProjectAssetsView(LocalizationProjectConfig config, string channelId = null, string setId = null,
            Action changed = null, ILocalizationEditorAssetReader reader = null)
        {
            this.config = config != null ? config : throw new ArgumentNullException(nameof(config));
            this.channelId = channelId ?? config.MainChannelId;
            this.setId = setId ?? config.Channels.Single(c => c.Id == this.channelId).DefaultSetId;
            this.changed = changed; this.reader = reader; name = "projectAssets"; style.flexGrow = 1; style.minHeight = 0;
            RegisterCallback<AttachToPanelEvent>(_ => LocalizationProjectUndo.Changed += OnHistory);
            RegisterCallback<DetachFromPanelEvent>(_ => Dispose()); Build(); Reload();
        }
        private void Build()
        {
            var sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(AssetDatabase.GUIDToAssetPath(LayoutStyleGuid));
            styleSheets.Add(sheet);
            var toolbar = new Toolbar();
            toolbar.Add(library);
            toolbar.Add(new VisualElement { style = { flexGrow = 1 } });
            previewLayout = new VisualElement { style = { flexDirection = FlexDirection.Row, display = DisplayStyle.None, flexShrink = 0 } };
            toolbar.Add(previewLayout);
            AddPreviewLayoutButtons(previewLayout);
            toolbar.Add(new ToolbarButton(() => { if (CanLeave()) Reload(); }) { text = "Reload from disk" });
            Add(toolbar);
            message = new HelpBox("", HelpBoxMessageType.Error) { name = "assetMessage" };
            message.style.display = DisplayStyle.None;
            Add(message);

            var split = new TwoPaneSplitView(0, 285, TwoPaneSplitViewOrientation.Horizontal);
            split.style.flexGrow = 1; split.style.minHeight = 0; Add(split);
            var left = new VisualElement { style = { minWidth = 180 } };
            listHeading = LocalizationEditorStyle.Heading("Keys"); left.Add(listHeading);
            browser = new EntrySearchView(config, channelId, LocalizationEntryKind.Asset, null,
                (_, id, __) => { if (id != selected && CanLeave()) SelectEntry(id); else browser.Select(selected); },
                setId, library: library, assetData: () => data);
            browser.SearchToggled = searching =>
            {
                listHeading.text = searching ? "Results · all tables" : "Keys";
                if (!searching && selected != null && library.Scope != null && !browser.Includes(selected))
                {
                    library.ResetScope();
                    browser.FilterTree(null);
                }
                if (!searching) browser.Select(selected, reveal: true);
            };
            library.CanChange = CanLeave;
            library.Changed += ChangeScope;
            left.Add(browser);
            split.Add(left);
            pane = new EntryEditorPane(LocalizationEntryKind.Asset, () => SaveChanges(), () => Reload(true), left, AddEntry);
            split.Add(pane);
        }

        private void AddPreviewLayoutButtons(VisualElement toolbar)
        {
            toolbar.Add(new Label("Preview") { name = "assetPreviewLabel" });
            var below = MakeButton("assetPreviewBelow", "Below", "Show previews below the object fields");
            var beside = MakeButton("assetPreviewBeside", "Beside", "Show previews beside the object fields");
            below.clicked += () => Select(false);
            beside.clicked += () => Select(true);
            Apply(EditorPrefs.GetBool(PreviewBesideFieldPref, false));

            void Apply(bool sideBySide)
            {
                EnableInClassList("preview-beside", sideBySide);
                below.EnableInClassList("selected", !sideBySide);
                beside.EnableInClassList("selected", sideBySide);
            }

            void Select(bool sideBySide)
            {
                Apply(sideBySide);
                EditorPrefs.SetBool(PreviewBesideFieldPref, sideBySide);
            }

            ToolbarButton MakeButton(string id, string label, string hint)
            {
                var button = new ToolbarButton { name = id, text = label, tooltip = hint };
                button.AddToClassList("preview-layout-button");
                var icon = new VisualElement { pickingMode = PickingMode.Ignore };
                icon.AddToClassList("preview-layout-icon");
                var color = EditorGUIUtility.isProSkin ? new Color(0.78f, 0.78f, 0.78f) : new Color(0.25f, 0.25f, 0.25f);
                var field = new VisualElement { pickingMode = PickingMode.Ignore, style = { backgroundColor = color } };
                field.AddToClassList("field-mark");
                icon.Add(field);
                icon.Add(new VisualElement { pickingMode = PickingMode.Ignore, style = { flexGrow = 1, alignSelf = Align.Stretch, backgroundColor = color } });
                button.Add(icon);
                toolbar.Add(button);
                return button;
            }
        }

        private bool InScope(ChannelEntrySearch.Entry entry) => library.Scope == null || entry.Sources != null && entry.Sources.Any(pair =>
            library.Scope.Tables.Contains(library.Library.Owner(setId, pair.Key, pair.Value)));

        private void ChangeScope()
        {
            if (data == null) return;
            browser.FilterTree(library.Scope == null ? null : InScope);
            var next = browser.Includes(selected) ? selected : browser.FirstInScope?.Id;
            if (next != null) SelectEntry(next);
            else { CloseEdit(); selected = null; browser.Select(null); ShowEmpty(); }
            browser.ClearSearch();
        }

        public bool CanLeave()
        {
            if (!HasPendingChanges) return true;
            int choice = EditorUtility.DisplayDialogComplex("Unsaved localized assets", "Save this entry before leaving?", "Save", "Cancel", "Discard");
            if (choice == 1) return false; if (choice == 0) return SaveChanges(); CloseEdit(); return true;
        }
        public bool Reload(bool discard = false)
        {
            if (HasPendingChanges && !discard) { ShowError("Save or discard the current entry before reloading."); return false; }
            CloseEdit();
            try
            {
                data = EditorProjectAssetData.Load(config, channelId, setId, reader);
                library.Refresh(new TranslationTableLibrary(config, channelId, LocalizationSourceKind.AssetTable, setId));
                browser.Invalidate(); browser.FilterTree(library.Scope == null ? null : InScope);
                ShowError(null);
                if (selected != null && data.Entries.ContainsKey(selected)) SelectEntry(selected);
                else { selected = null; ShowEmpty(); }
                return true;
            }
            catch (Exception failure) { data = null; browser.Invalidate(); details.Clear(); ShowError(failure.Message); return false; }
        }
        public void SelectEntry(string entryId)
        {
            if (HasPendingChanges) throw new InvalidOperationException("Save or discard the current entry first.");
            CloseEdit(); selected = entryId;
            try
            {
                // Capture every native source before displaying values, including languages outside this channel.
                try
                {
                    edit = new LocalizationProjectAssetEdit(config);
                    foreach (var source in config.Sets.Single(s => s.Id == setId).Sources.SelectMany(s => s.Sources).Where(s => s.Kind == LocalizationSourceKind.AssetTable))
                        edit.EditSource<LocalizationAssetTable>(source);
                }
                catch (Exception failure) { CloseEdit(); editError = failure.Message; }
                data = EditorProjectAssetData.Load(config, channelId, setId, reader);
                if (!data.Entries.ContainsKey(entryId)) throw new ArgumentException("This asset entry no longer belongs to the selected set.");
                pendingKey = data.Entries[entryId]; ShowError(null); BuildDetails(); browser.Select(selected, reveal: true);
            }
            catch (Exception failure) { CloseEdit(); selected = null; details.Clear(); ShowError(failure.Message); }
        }
        private void BuildDetails()
        {
            details.Clear(); previews.Clear();
            previewLayout.style.display = DisplayStyle.Flex;
            var key = new TextField("Key") { name = "assetKey", value = pendingKey }; key.SetEnabled(edit != null);
            key.RegisterValueChangedCallback(e => { if (edit == null) return; pendingKey = e.newValue; UpdateSave(); });
            LocalizationCodeSearchView.AddKeyRow(details, key, config, selected, data.Entries[selected]);
            if (edit == null) details.Add(new HelpBox("Preview only. " + editError, HelpBoxMessageType.Warning));
            var sources = new Foldout { name = "assetSources", text = "Source details", value = false };
            var types = new[] { typeof(Object), typeof(Texture), typeof(Sprite), typeof(AudioClip), typeof(TMPro.TMP_FontAsset), typeof(Font), typeof(Material), typeof(GameObject) };
            var type = new DropdownField("Preview as", types.Select(t => t.Name).ToList(), previewType.Name) { name = "assetPreviewType" };
            type.RegisterValueChangedCallback(e => { previewType = types.Single(t => t.Name == e.newValue); foreach (var refresh in previews) refresh(); }); sources.Add(type);
            foreach (string code in data.Languages) AddLanguage(code, sources);
            sources.style.marginTop = 8;
            details.Add(sources);
            UpdateSave();
            var management = new Foldout { text = "Move or remove entry", name = "manageAsset", value = false }; management.SetEnabled(edit != null);
            management.Add(new ProjectEntryMovePicker(config, setId, LocalizationSourceKind.AssetTable, "Asset", (target, addresses) => MoveEntry(target, addresses)));
            management.Add(new Button(() =>
            {
                if (EditorUtility.DisplayDialog("Remove localization entry", "Remove this key and its asset bindings? Asset files and keys still used by other registered entries are kept.", "Remove", "Cancel")) RemoveEntry();
            }) { text = "Remove entry", name = "deleteAsset" }); details.Add(management);
        }
        private void AddLanguage(string code, Foldout sourcesPanel)
        {
            var row = new VisualElement();
            LocalizationEditorStyle.CompactCard(row);
            row.AddToClassList("asset-language-row");
            var card = new VisualElement();
            card.AddToClassList("asset-assignment");
            row.Add(card);
            var sourceDetails = new VisualElement();
            sourceDetails.Add(LocalizationEditorStyle.Heading(code)); sourcesPanel.Add(sourceDetails);
            card.Add(LocalizationEditorStyle.Heading(config.Languages.Single(l => l.Code == code).DisplayName + " · " + code));
            bool exists = data.TryGetDirect(selected, code, out var direct);
            var field = new ObjectField() { name = "asset_" + code, objectType = typeof(Object), allowSceneObjects = false,
                value = removed.Contains(code) ? null : values.TryGetValue(code, out var pending) ? pending : direct?.Asset }; field.SetEnabled(edit != null);
            var resolved = new Label { name = "assetResolved_" + code, style = { whiteSpace = WhiteSpace.Normal } };
            Object previewAsset = null;
            IAssetPreviewRenderer renderer = null;
            var preview = new IMGUIContainer { name = "assetPreview_" + code, style = { height = 112 } };
            preview.AddToClassList("asset-preview");
            preview.onGUIHandler = () =>
            {
                if (previewAsset != null) renderer.DrawPreview(preview.contentRect, previewAsset);
            };
            void SizePreview(float width)
            {
                Vector2 dimensions = previewAsset is Sprite sprite ? sprite.rect.size
                    : previewAsset is Texture2D texture ? new Vector2(texture.width, texture.height) : Vector2.zero;
                preview.style.height = dimensions.x > 0 && width > 0
                    ? Mathf.Clamp(Mathf.Min(width, 420f) * dimensions.y / dimensions.x, 64f, 256f)
                    : 112f;
            }
            preview.RegisterCallback<GeometryChangedEvent>(evt =>
            {
                if (!Mathf.Approximately(evt.oldRect.width, evt.newRect.width)) SizePreview(evt.newRect.width);
            });
            void SetValue(Object value)
            {
                if (edit == null) return; removed.Remove(code);
                if (exists && value == direct.Asset) values.Remove(code); else values[code] = value;
                field.SetValueWithoutNotify(value); RefreshPreview(); UpdateSave();
            }
            field.RegisterValueChangedCallback(e => SetValue(e.newValue));
            field.style.height = 20; field.style.flexShrink = 0; field.style.minWidth = 0;
            card.Add(field);
            sourceDetails.Add(new Label(exists ? "Source: " + direct.Source.ProviderId + ":" + direct.Source.Address : "No direct entry")
                { name = "assetOrigin_" + code, style = { whiteSpace = WhiteSpace.Normal } });
            if (exists && config.Sets.SelectMany(s => s.Sources).SelectMany(s => s.Sources).Count(s => s.Kind == direct.Source.Kind && s.ProviderId == direct.Source.ProviderId
                && string.Equals(s.Address, direct.Source.Address, s.ProviderId == "resources" ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) > 1)
                card.Add(new HelpBox("Shared source: editing this value also affects other connections to this table.", HelpBoxMessageType.Info));
            var sources = config.Sets.Single(s => s.Id == setId).Sources.FirstOrDefault(s => s.Language == code)?.Sources.Where(s => s.Kind == LocalizationSourceKind.AssetTable).ToArray() ?? Array.Empty<LocalizationSourceReference>();
            if (!exists && sources.Length > 1)
            {
                var addresses = sources.Select(s => s.Address).ToList();
                var destination = new DropdownField("Write to", new[] { "Choose a source" }.Concat(addresses).ToList(), "Choose a source") { name = "assetDestination_" + code };
                if (destinations.TryGetValue(code, out var chosen)) destination.SetValueWithoutNotify(chosen);
                else if (!browser.Searching && library.Scope?.Table != null && library.Scope.Table.Addresses.TryGetValue(code, out var address) && addresses.Contains(address))
                {
                    destinations[code] = address;
                    destination.SetValueWithoutNotify(address);
                }
                destination.RegisterValueChangedCallback(e => { if (addresses.Contains(e.newValue)) destinations[code] = e.newValue; else destinations.Remove(code); UpdateSave(); }); card.Add(destination);
            }
            var empty = new Button(() => SetValue(null)) { text = "Store empty value", name = "emptyAsset_" + code }; empty.SetEnabled(edit != null); sourceDetails.Add(empty);
            if (exists)
            {
                var remove = new Button(() => { if (edit == null) return; values.Remove(code); removed.Add(code); field.SetValueWithoutNotify(null); RefreshPreview(); UpdateSave(); })
                    { text = "Remove direct entry", name = "removeAsset_" + code }; remove.SetEnabled(edit != null); sourceDetails.Add(remove);
            }
            if (sources.Length == 0) card.Add(new Button(() => { if (CanLeave()) CreateTable(code); }) { text = "Create asset table", name = "createAssetTable_" + code });
            card.Add(resolved); row.Add(preview);
            void RefreshPreview()
            {
                bool pendingAssignment = values.ContainsKey(code) || removed.Contains(code);
                if (pendingAssignment)
                {
                    previewAsset = previewType.IsInstanceOfType(field.value) ? field.value : null;
                    resolved.text = previewAsset == null ? "No matching draft asset" : "Unsaved assignment";
                }
                else
                {
                    bool found = data.TryResolve(selected, code, out var cell, previewType);
                    previewAsset = found ? cell.Asset : null;
                    resolved.text = found ? (cell.Language == code ? "" : "Fallback · " + cell.Language + " · " + cell.Asset.name + " (" + cell.Asset.GetType().Name + ")")
                        : "No matching asset for " + previewType.Name;
                }
                resolved.style.display = resolved.text.Length == 0 ? DisplayStyle.None : DisplayStyle.Flex;
                renderer = previewAsset == null ? null : AssetPreviewRegistry.GetRendererFor(previewAsset);
                preview.style.display = renderer == null ? DisplayStyle.None : DisplayStyle.Flex;
                SizePreview(preview.contentRect.width); preview.MarkDirtyRepaint();
            }
            previews.Add(RefreshPreview); RefreshPreview(); details.Add(row);
        }
        public bool SaveChanges()
        {
            if (!HasPendingChanges) return true;
            try
            {
                if (blockedDraft != null) throw new InvalidOperationException("Restore the missing source or discard the recovered draft before saving.");
                restoredBaseline?.Validate();
                if (values.Values.Any(value => !ReferenceEquals(value, null) && value == null)) throw new InvalidOperationException("An assigned asset was deleted. Choose a replacement before saving.");
                edit.ResetChanges(); edit.RenameAssetEntry(selected, pendingKey);
                foreach (string code in removed) edit.RemoveAsset(selected, code);
                foreach (var pair in values) edit.SetAsset(selected, pair.Key, pair.Value, destinations.TryGetValue(pair.Key, out var address) ? address : null);
                LocalizationProjectUndo.Record(edit.Commit(), "Edit localized asset"); CloseEdit(); Reload(); changed?.Invoke(); return true;
            }
            catch (Exception failure) { ShowError(failure.Message); return false; }
        }
        public bool AddEntry(string key)
        {
            if (HasPendingChanges) { ShowError("Save or discard the current entry first."); return false; }
            try
            {
                var scope = library.Scope;
                var target = scope?.Table ?? (scope?.Tables.Count == 1 ? scope.Tables[0] : null);
                if (scope != null && target == null) throw new InvalidOperationException("Choose a table in this folder for the new key.");
                using var registration = new LocalizationProjectAssetEdit(config);
                string id = registration.Draft.Sets.Single(s => s.Id == setId).AddEntry(key, LocalizationEntryKind.Asset).Id;
                var snapshot = EditorProjectAssetData.Load(registration.Draft, channelId, setId, reader);
                if (target != null)
                {
                    bool existing = snapshot.Languages.Any(code => snapshot.TryGetDirect(id, code, out _));
                    if (!existing)
                    {
                        var channel = config.Channels.Single(c => c.Id == channelId);
                        string code = target.Addresses.ContainsKey(channel.DefaultLanguage) ? channel.DefaultLanguage : channel.Languages.First(target.Addresses.ContainsKey);
                        registration.SetAsset(id, code, null, target.Addresses[code]);
                    }
                    else if (!snapshot.Languages.Any(code => snapshot.TryGetDirect(id, code, out var cell) && TranslationTableLibrary.Contains(target, setId, code, cell.Source)))
                        throw new InvalidOperationException("This key already exists in another table. Register it there.");
                }
                LocalizationProjectUndo.Record(registration.Commit(), "Register localized asset"); CloseEdit(); browser.ClearSearch(); selected = id; Reload(); changed?.Invoke(); return true;
            }
            catch (Exception failure) { ShowError(failure.Message); return false; }
        }
        public bool CreateTable(string language)
        {
            if (HasPendingChanges) { ShowError("Save or discard the current entry first."); return false; }
            try { LocalizationProjectUndo.Record(LocalizationProjectAuthoring.CreateAssetTable(config, setId, language), "Create asset table"); CloseEdit(); Reload(); changed?.Invoke(); return true; }
            catch (Exception failure) { ShowError(failure.Message); return false; }
        }
        public bool MoveEntry(string targetSetId, IReadOnlyDictionary<string, string> destinations = null) => ApplyEntryOperation("Move localized asset", e => e.MoveAssetEntry(selected, targetSetId, destinations));
        public bool RemoveEntry() => ApplyEntryOperation("Remove localized asset", e => e.RemoveAssetEntry(selected));
        private bool ApplyEntryOperation(string label, Action<LocalizationProjectAssetEdit> operation)
        {
            if (HasPendingChanges) { ShowError("Save or discard the current entry first."); return false; }
            try
            {
                using var transaction = new LocalizationProjectAssetEdit(config); operation(transaction);
                LocalizationProjectUndo.Record(transaction.Commit(), label); CloseEdit(); selected = null; Reload(); changed?.Invoke(); return true;
            }
            catch (Exception failure) { ShowError(failure.Message); return false; }
        }
        private void ShowEmpty()
        {
            details.Clear();
            var extras = data.Languages.SelectMany(data.GetUnregistered)
                .Where(cell => library.Scope == null || library.Scope.Tables.Contains(library.Library.Owner(setId, cell.Language, cell.Source)))
                .GroupBy(c => c.Key).OrderBy(g => g.Key, StringComparer.Ordinal).ToArray();
            if (extras.Length == 0) { pane.ShowPrompt(browser.FirstInScope == null); return; }
            details.Add(new HelpBox("These source keys are not registered in this set. Runtime ignores them until registered.", HelpBoxMessageType.Info));
            var unregistered = new ListView(extras, 28, () => new Button(), (element, index) =>
            { string key = extras[index].Key; var button = (Button)element; button.text = "Register " + key; button.clickable = new Clickable(() => AddEntry(key)); }) { name = "unregisteredAssets" };
            unregistered.style.height = 200; details.Add(unregistered);
        }
        private void UpdateSave() { pane.SetActions(edit != null, HasPendingChanges); DraftChanged?.Invoke(); }
        private void ShowError(string error) { message.text = error ?? ""; message.style.display = string.IsNullOrEmpty(error) ? DisplayStyle.None : DisplayStyle.Flex; }
        private void OnHistory() { if (HasPendingChanges) ShowError("History changed. Discard and reload before saving."); else Reload(); }
        private void CloseEdit()
        {
            if (!disposed) pane.RestoreSidebar();
            pane.SetActions(false, false);
            previewLayout.style.display = DisplayStyle.None;
            edit?.Dispose(); edit = null; values.Clear(); removed.Clear(); destinations.Clear(); previews.Clear();
            editError = null; restoredBaseline = null; blockedDraft?.Dispose(); blockedDraft = null;
        }
        public void Dispose() { if (disposed) return; disposed = true; LocalizationProjectUndo.Changed -= OnHistory; CloseEdit(); }
    }
}
