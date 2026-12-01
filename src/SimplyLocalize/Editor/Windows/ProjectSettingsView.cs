using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SimplyLocalize.Editor.Data;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace SimplyLocalize.Editor.Windows
{
    /// <summary>Startup, channel and content routing authoring. All policy edits target definitions, never a running game.</summary>
    public sealed class ProjectSettingsView : ScrollView
    {
#if SIMPLY_LOCALIZE_ADDRESSABLES
        internal static event Action<VisualElement, LocalizationProjectConfig, string, Func<string>, Action<Action>> OptionalSourceControls;
#endif
        private readonly LocalizationProjectConfig config;
        private readonly Action changed;
        private readonly Action<string> editLanguages;
        private readonly Func<LocalizationProjectConfig, bool> selectConfig;
        private string error;
        private string expandedChannel, expandedSet;
        public ProjectSettingsView(LocalizationProjectConfig config, Action changed = null, Action<string> editLanguages = null)
            : this(config, changed, editLanguages, null) { }
        internal ProjectSettingsView(LocalizationProjectConfig config, Action changed, Action<string> editLanguages, Func<LocalizationProjectConfig, bool> selectConfig)
        {
            this.config = config != null ? config : throw new ArgumentNullException(nameof(config));
            this.selectConfig = selectConfig;
            this.changed = changed; this.editLanguages = editLanguages;
            expandedChannel = config.MainChannelId; expandedSet = config.MainChannel.DefaultSetId;
            name = "projectSettings"; style.flexGrow = 1; style.paddingTop = 12; style.paddingLeft = style.paddingRight = 16;
            RegisterCallback<AttachToPanelEvent>(_ => LocalizationProjectUndo.Changed += Refresh);
            RegisterCallback<DetachFromPanelEvent>(_ => LocalizationProjectUndo.Changed -= Refresh);
            Refresh();
        }
        public void Refresh()
        {
            Clear(); Add(LanguagePickerStyle.Heading("Project settings"));
            if (!string.IsNullOrEmpty(error)) Add(new HelpBox(error, HelpBoxMessageType.Error) { name = "settingsMessage" });
            var startup = Card("Startup"); string path = AssetDatabase.GetAssetPath(config);
            startup.Add(ConfigPicker(config, selectConfig, message => { error = message; Refresh(); }));
            if (path != LocalizationProjectAuthoring.ConfigAssetPath)
            {
                startup.Add(new Label("Use an explicit bootstrap, or move this config to the automatic startup path.") { style = { whiteSpace = WhiteSpace.Normal } });
                startup.Add(new Button(() => Run(() => LocalizationProjectAuthoring.UseForAutomaticStartup(config)))
                    { name = "useForAutomaticStartup", text = "Move config and enable automatic startup", tooltip = "Keeps the config GUID and source files. This is an asset move, outside the localization edit history." });
            }
            startup.Add(Toggle("Auto-initialize", "autoInitialize", config.AutoInitialize, value => Save(d => d.AutoInitialize = value, "Change localization startup")));
            startup.Add(Toggle("Auto-detect device language", "autoDetectLanguage", config.AutoDetectLanguage, value => Save(d => d.AutoDetectLanguage = value, "Change language detection")));
            Add(startup);
            var editor = new Foldout { text = "Editor preferences", value = false };
            var dropdown = new Toggle("Show language dropdown in Play Mode")
            { name = "showGameViewLanguage", value = EditorPrefs.GetBool(GameViewLanguageDropdown.EnabledPrefKey, true) };
            int savedPosition = EditorPrefs.GetInt(GameViewLanguageDropdown.PositionPrefKey, (int)GameViewLanguageDropdown.Position.Right);
            var currentPosition = Enum.IsDefined(typeof(GameViewLanguageDropdown.Position), savedPosition)
                ? (GameViewLanguageDropdown.Position)savedPosition : GameViewLanguageDropdown.Position.Right;
            var position = new EnumField("Game View position", currentPosition) { name = "gameViewLanguagePosition" };
            position.SetEnabled(dropdown.value);
            dropdown.RegisterValueChangedCallback(e => { EditorPrefs.SetBool(GameViewLanguageDropdown.EnabledPrefKey, e.newValue); position.SetEnabled(e.newValue); });
            position.RegisterValueChangedCallback(e => EditorPrefs.SetInt(GameViewLanguageDropdown.PositionPrefKey, (int)(GameViewLanguageDropdown.Position)e.newValue));
            editor.Add(dropdown); editor.Add(position);
            var channels = Card("Channels");
            foreach (var channel in config.Channels)
            {
                string id = channel.Id;
                var fold = new Foldout { text = channel.Name + (id == config.MainChannelId && channel.Name != "Main" ? " · Main" : ""), value = expandedChannel == id, name = "channel_" + id, viewDataKey = "channel_" + id };
                fold.RegisterValueChangedCallback(e => { if (e.newValue) expandedChannel = id; else if (expandedChannel == id) expandedChannel = null; });
                AddCopyId(fold, id, "channel");
                fold.Add(Text("Name", "channelName_" + id, channel.Name, value => Save(d => Channel(d, id).Name = value, "Rename channel")));
                if (id != config.MainChannelId)
                {
                    var mode = new EnumField("Language mode", channel.Mode) { name = "channelMode_" + id };
                    mode.RegisterValueChangedCallback(e => Save(d => Channel(d, id).Mode = (LocalizationChannelMode)e.newValue, "Change channel mode")); fold.Add(mode);
                }
                if (editLanguages != null) fold.Add(new Button(() => editLanguages(id)) { text = "Edit available languages and fallback", name = "editLanguages_" + id });
                if (channel.SetIds.Count > 0)
                {
                    string FormatDefaults(string set) => config.Sets.FirstOrDefault(s => s.Id == set)?.Name ?? set;
                    var defaults = new DropdownField("Default set", channel.SetIds.ToList(), channel.DefaultSetId, FormatDefaults, FormatDefaults) { name = "defaultSet_" + id };
                    defaults.RegisterValueChangedCallback(e => Save(d => Channel(d, id).SetDefaultSet(e.newValue), "Change default content set")); fold.Add(defaults);
                }
                foreach (var set in config.Sets)
                {
                    string setId = set.Id; bool included = channel.SetIds.Contains(setId);
                    var modes = new List<string> { "Not connected", "When needed", "At startup" };
                    var load = new DropdownField(set.Name, modes,
                        !included ? modes[0] : channel.StartupSetIds.Contains(setId) ? modes[2] : modes[1])
                    {
                        name = "setLoading_" + id + "_" + setId,
                        tooltip = "At startup loads with the channel. When needed loads while an active localized component uses an entry from this set."
                    };
                    load.RegisterValueChangedCallback(e => Save(d =>
                    {
                        var target = Channel(d, id);
                        if (e.newValue == "Not connected")
                        {
                            if (target.DefaultSetId == setId && target.SetIds.Count > 1) throw new InvalidOperationException("Choose another default set before removing this binding.");
                            target.RemoveSet(setId);
                        }
                        else
                        {
                            if (!target.SetIds.Contains(setId)) target.IncludeSet(setId);
                            target.SetStartup(setId, e.newValue == "At startup");
                        }
                    }, "Change content loading"));
                    fold.Add(load);
                }
                if (id != config.MainChannelId) fold.Add(new Button(() => Save(d => d.RemoveChannel(id), "Remove channel"))
                    { text = "Remove channel", name = "removeChannel_" + id, tooltip = "Keeps content sets and source files." });
                channels.Add(fold);
            }
            var channelName = new TextField("New channel") { name = "newChannelName" }; channels.Add(channelName);
            channels.Add(new Button(() => Save(d => expandedChannel = d.AddChannel(channelName.value, d.MainChannel.Languages).Id, "Add channel"))
                { text = "Add channel", name = "addChannel" }); Add(channels);

            var sets = Card("Content sets");
            foreach (var set in config.Sets)
            {
                string id = set.Id;
                var fold = new Foldout { text = set.Name + " · " + set.Entries.Count + (set.Entries.Count == 1 ? " entry" : " entries"), value = expandedSet == id, name = "set_" + id, viewDataKey = "set_" + id };
                fold.RegisterValueChangedCallback(e => { if (e.newValue) expandedSet = id; else if (expandedSet == id) expandedSet = null; });
                AddCopyId(fold, id, "set");
                fold.Add(Text("Name", "setName_" + id, set.Name, value => Save(d => Set(d, id).Name = value, "Rename content set")));
                fold.Add(new Label("Used by: " + string.Join(", ", config.Channels.Where(c => c.SetIds.Contains(id)).Select(c => c.Name))));
                AddSources(fold, set);
                fold.Add(new Button(() => Save(d => d.RemoveSet(id), "Remove content set"))
                    { text = "Remove set", name = "removeSet_" + id, tooltip = "Unbind the set from every channel first. Source files stay on disk." });
                sets.Add(fold);
            }
            var setName = new TextField("New set") { name = "newSetName" }; sets.Add(setName);
            sets.Add(new Button(() => Save(d => expandedSet = d.AddSet(setName.value).Id, "Add content set")) { text = "Add set", name = "addSet" }); Add(sets); Add(editor);
        }
        public static void BindChapter(GameObject target, string channelId, string setId)
        {
            if (!target || !target.scene.IsValid() || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Choose an object in an editable scene.");
            if (target.GetComponents<Components.LocalizedContentSetScope>().Any(scope => scope.ChannelId == channelId && scope.SetId == setId)) return;
            var component = Undo.AddComponent<Components.LocalizedContentSetScope>(target);
            using var data = new SerializedObject(component);
            data.FindProperty("_channelId").stringValue = channelId;
            data.FindProperty("_setId").stringValue = setId;
            data.ApplyModifiedProperties();
        }

        private void AddSources(VisualElement parent, LocalizationContentSet set)
        {
            foreach (var binding in set.Sources)
                foreach (var source in binding.Sources)
                {
                    string code = binding.Language; var row = Row();
                    string path = source.ProviderId == "addressables" ? AssetDatabase.GUIDToAssetPath(source.Address) : null;
                    string title = source.ProviderId == "addressables" ? (string.IsNullOrEmpty(path) ? "Unavailable table" : Path.GetFileNameWithoutExtension(path))
                        : source.ProviderId == LocalizationSourceReference.ResourcesProvider ? Path.GetFileName(source.Address) : source.Address;
                    row.Add(new Label(code + " · " + title + " · " + source.ProviderId)
                        { tooltip = string.IsNullOrEmpty(path) ? source.Address : path, style = { whiteSpace = WhiteSpace.Normal, flexGrow = 1 } });
                    row.Add(new Button(() => Save(d => Set(d, set.Id).SetSources(code, Set(d, set.Id).Sources.Single(s => s.Language == code).Sources
                        .Where(s => !(s.ProviderId == source.ProviderId && s.Kind == source.Kind && s.Address == source.Address)).ToArray()), "Disconnect localization source"))
                        { text = "Disconnect", tooltip = "Keeps the source file and registered entries." }); parent.Add(row);
                }
            var add = new Foldout { text = "Connect a source", name = "connectSource_" + set.Id, value = false, viewDataKey = "connectSource_" + set.Id };
            var codes = config.Languages.Select(l => l.Code).ToList();
            string preference = "SimplyLocalize.SourcePicker." + set.Id;
            string defaultCode = config.Channels.FirstOrDefault(c => c.SetIds.Contains(set.Id))?.DefaultLanguage ?? config.MainChannel.DefaultLanguage;
            string previousCode = SessionState.GetString(preference + ".Language", defaultCode);
            var language = new DropdownField("Language", codes, codes.Contains(previousCode) ? previousCode : defaultCode) { name = "sourceLanguage_" + set.Id };
            language.RegisterValueChangedCallback(e => SessionState.SetString(preference + ".Language", e.newValue));
            var choices = new List<string> { "Resources", "Addressables", "Custom provider" };
            string previous = SessionState.GetString(preference, choices[0]);
            var delivery = new DropdownField("Source", choices, choices.Contains(previous) ? previous : choices[0]) { name = "sourceDelivery_" + set.Id };
            add.Add(language); add.Add(delivery);
            var resources = new VisualElement();
            var asset = new ObjectField("Table file") { objectType = typeof(UnityEngine.Object), allowSceneObjects = false, name = "sourceAsset_" + set.Id,
                tooltip = "Select a JSON text table or a localization asset table inside Resources." };
            resources.Add(asset);
            var connect = new Button(() => Save(d =>
            {
                var file = asset.value;
                string path = AssetDatabase.GetAssetPath(file);
                string address = ResourcesEditorTextReader.ResourceAddress(path);
                if (string.IsNullOrEmpty(address) || !AssetDatabase.IsMainAsset(file))
                    throw new InvalidOperationException("Select a table file inside a Resources folder.");
                var kind = file is LocalizationAssetTable ? LocalizationSourceKind.AssetTable : LocalizationSourceKind.TextTable;
                var source = new LocalizationSourceReference(LocalizationSourceReference.ResourcesProvider, address, kind);
                var reader = new ResourcesEditorTextReader();
                if (reader.ResolveSourceAssetPath(source) != path) throw new InvalidOperationException("This file is not the table at the resolved Resources address.");
                if (kind == LocalizationSourceKind.TextTable) reader.Read(source);
                ConnectSource(d, set.Id, language.value, source);
            }, "Connect Resources table")) { text = "Connect file", name = "addSource_" + set.Id };
            connect.SetEnabled(false);
            var hint = new HelpBox("", HelpBoxMessageType.Warning) { name = "sourceFileMessage_" + set.Id };
            hint.style.display = DisplayStyle.None; resources.Add(hint);
            asset.RegisterValueChangedCallback(e =>
            {
                string warning = null;
                if (e.newValue != null)
                {
                    if (!(e.newValue is TextAsset || e.newValue is LocalizationAssetTable)) warning = "Choose a JSON text table or localization asset table.";
                    else if (!AssetDatabase.IsMainAsset(e.newValue) || string.IsNullOrEmpty(ResourcesEditorTextReader.ResourceAddress(AssetDatabase.GetAssetPath(e.newValue))))
                        warning = "Choose a table file inside a Resources folder.";
                }
                hint.text = warning ?? ""; hint.style.display = warning == null ? DisplayStyle.None : DisplayStyle.Flex;
                connect.SetEnabled(e.newValue != null && warning == null);
            });
            resources.Add(connect);
            resources.Add(new Button(() =>
            {
                string path = EditorUtility.SaveFilePanelInProject("Create text source", "Translations", "json", "Choose a path inside a Resources folder.",
                    Path.GetDirectoryName(AssetDatabase.GetAssetPath(config)).Replace('\\', '/'));
                if (!string.IsNullOrEmpty(path)) Run(() =>
                {
                    using var edit = new LocalizationProjectEdit(config, set.Id);
                    edit.CreateTextSource(set.Id, language.value, path);
                    LocalizationProjectUndo.Record(edit.Commit(), "Create text source");
                });
            }) { text = "Create empty JSON", name = "createSource_" + set.Id });

            var addressables = new VisualElement();
#if SIMPLY_LOCALIZE_ADDRESSABLES
            OptionalSourceControls?.Invoke(addressables, config, set.Id, () => language.value, Run);
#else
            AddressablesPackageInstaller.AddControls(addressables);
#endif
            var custom = new VisualElement();
            var provider = new TextField("Provider ID") { name = "sourceProvider_" + set.Id };
            var addressField = new TextField("Address") { name = "sourceAddress_" + set.Id };
            var data = new DropdownField("Data", new[] { "Text", "Assets" }.ToList(), "Text") { name = "sourceKind_" + set.Id };
            custom.Add(provider); custom.Add(addressField); custom.Add(data);
            custom.Add(new Button(() => Save(d =>
            {
                if (string.Equals(provider.value, "resources", StringComparison.OrdinalIgnoreCase) || provider.value == "addressables")
                    throw new InvalidOperationException("Choose Resources or Addressables in the Source menu.");
                ConnectSource(d, set.Id, language.value, new LocalizationSourceReference(provider.value, addressField.value,
                    data.value == "Text" ? LocalizationSourceKind.TextTable : LocalizationSourceKind.AssetTable));
            }, "Connect custom source")) { text = "Connect custom source", name = "addCustomSource_" + set.Id });
            add.Add(resources); add.Add(addressables); add.Add(custom);
            void ShowSource(string choice)
            {
                resources.style.display = choice == choices[0] ? DisplayStyle.Flex : DisplayStyle.None;
                addressables.style.display = choice == choices[1] ? DisplayStyle.Flex : DisplayStyle.None;
                custom.style.display = choice == choices[2] ? DisplayStyle.Flex : DisplayStyle.None;
            }
            delivery.RegisterValueChangedCallback(e => { SessionState.SetString(preference, e.newValue); ShowSource(e.newValue); });
            ShowSource(delivery.value);
            parent.Add(add);
        }

        private static void ConnectSource(LocalizationProjectConfig draft, string setId, string language, LocalizationSourceReference source)
        {
            var set = Set(draft, setId);
            var existing = set.Sources.FirstOrDefault(s => s.Language == language)?.Sources ?? Array.Empty<LocalizationSourceReference>();
            var comparison = source.ProviderId == LocalizationSourceReference.ResourcesProvider ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (existing.Any(s => s.ProviderId == source.ProviderId && s.Kind == source.Kind && string.Equals(s.Address, source.Address, comparison)))
                throw new InvalidOperationException("This source is already connected.");
            set.SetSources(language, existing.Concat(new[] { source }).ToArray());
        }
        private void Save(Action<LocalizationProjectConfig> mutation, string label) => Run(() =>
        { using var edit = new LocalizationProjectEdit(config); mutation(edit.Draft); LocalizationProjectUndo.Record(edit.Commit(), label); });
        private void Run(Action action)
        { try { action(); error = null; } catch (Exception failure) { error = failure.Message; } Refresh(); changed?.Invoke(); }
        private static LocalizationChannelDefinition Channel(LocalizationProjectConfig d, string id) => d.Channels.Single(c => c.Id == id);
        private static LocalizationContentSet Set(LocalizationProjectConfig d, string id) => d.Sets.Single(s => s.Id == id);
        private static VisualElement Card(string title) { var card = new VisualElement(); LanguagePickerStyle.Card(card); card.Add(LanguagePickerStyle.Heading(title)); return card; }
        private static VisualElement Row() => new() { style = { flexDirection = FlexDirection.Row, flexWrap = Wrap.Wrap, alignItems = Align.Center, marginTop = 4 } };
        private static void AddCopyId(Foldout fold, string id, string type) =>
            fold.Q<Toggle>().AddManipulator(new ContextualMenuManipulator(e =>
                e.menu.AppendAction("Copy " + type + " ID", _ => EditorGUIUtility.systemCopyBuffer = id)));

        internal static ObjectField ConfigPicker(LocalizationProjectConfig current, Func<LocalizationProjectConfig, bool> choose, Action<string> showError)
        {
            var picker = new ObjectField(current == null ? "Use existing config" : "Project config")
                { name = "configField", objectType = typeof(LocalizationProjectConfig), value = current, allowSceneObjects = false };
            picker.SetEnabled(choose != null);
            picker.RegisterValueChangedCallback(e =>
            {
                try { if (choose?.Invoke(e.newValue as LocalizationProjectConfig) == true) return; }
                catch (Exception failure) { showError(failure.Message); }
                picker.SetValueWithoutNotify(current);
            });
            return picker;
        }
        private static TextField Text(string label, string name, string value, Action<string> change)
        { var field = new TextField(label) { name = name, value = value, isDelayed = true }; field.RegisterValueChangedCallback(e => change(e.newValue)); return field; }
        private static Toggle Toggle(string label, string name, bool value, Action<bool> change)
        { var field = new Toggle(label) { name = name, value = value }; field.RegisterValueChangedCallback(e => change(e.newValue)); return field; }
    }
}
