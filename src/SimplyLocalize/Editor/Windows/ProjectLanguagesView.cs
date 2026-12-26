using System;
using System.Collections.Generic;
using System.Linq;
using SimplyLocalize.Editor.Data;
using SimplyLocalize.Pluralization;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using LanguageAddition = SimplyLocalize.Editor.LocalizationProjectAuthoring.LanguageAddition;

namespace SimplyLocalize.Editor.Windows
{
    /// <summary>Project language catalog and the selected channel's language policy. No game runtime mutation.</summary>
    public sealed class ProjectLanguagesView : ScrollView
    {
        private readonly LocalizationProjectConfig config;
        private readonly EditorWindow owner;
        private readonly string channelId;
        private readonly Action changed;
        private readonly Action<string> editAppearance;
        private readonly LocalizationPluralRules pluralRules;
        private readonly HashSet<string> expanded = new(StringComparer.Ordinal);
        private string error;
        private bool includeCommonJson;
        public ProjectLanguagesView(LocalizationProjectConfig config, EditorWindow owner, string channelId = null,
            Action changed = null, Action<string> editAppearance = null, LocalizationPluralRules pluralRules = null)
        {
            this.config = config != null ? config : throw new ArgumentNullException(nameof(config));
            this.owner = owner != null ? owner : throw new ArgumentNullException(nameof(owner));
            this.channelId = channelId ?? config.MainChannelId; this.changed = changed; this.editAppearance = editAppearance;
            this.pluralRules = pluralRules ?? new LocalizationPluralRules();
            var initial = config.Channels.FirstOrDefault(c => c.Id == this.channelId)?.DefaultLanguage;
            if (initial != null) expanded.Add(initial);
            name = "projectLanguages";
            LocalizationEditorStyle.Page(this);
            RegisterCallback<AttachToPanelEvent>(_ => LocalizationProjectUndo.Changed += OnHistoryChanged);
            RegisterCallback<DetachFromPanelEvent>(_ => LocalizationProjectUndo.Changed -= OnHistoryChanged);
            Refresh();
        }
        public void Refresh()
        {
            Clear(); var channel = config.Channels.SingleOrDefault(c => c.Id == channelId);
            if (channel == null) { Add(new HelpBox("The selected channel no longer exists. Select another channel.", HelpBoxMessageType.Warning)); return; }
            var settings = new VisualElement { name = "languageSettings" };
            Add(settings);
            var heading = LocalizationEditorStyle.Header(LocalizationEditorStyle.Heading("Project languages"));
            string common = channelId == config.MainChannelId ? LocalizationProjectAuthoring.MigratedCommonPattern(config) : null;
            if (common == null) includeCommonJson = false;
            heading.Add(LanguagePickerPopup.CreateButton(owner, code => config.Languages.Any(l => l.Code == code), AddLanguage));
            settings.Add(heading);
            if (common != null)
            {
                var option = new Toggle { name = "includeMainCommonJson", value = includeCommonJson,
                    text = "Create or reuse Common.json for new languages in Main" };
                option.RegisterValueChangedCallback(e => includeCommonJson = e.newValue);
                settings.Add(option);
                settings.Add(new Label("Resources/" + common.Replace("\0", "{language}") + ".json\n" +
                    "Existing translations are kept. To move the new file to Addressables, use Settings → Content delivery.")
                    { enableRichText = false, style = { whiteSpace = WhiteSpace.Normal, marginBottom = 8 } });
            }
            var defaults = Row();
            var start = Choice("Default language", "defaultLanguage", channel.Languages.ToArray(), channel.DefaultLanguage,
                value => Save(d => Channel(d).DefaultLanguage = value, "Change default language"));
            var fallback = Choice("Fallback language", "fallbackLanguage", new[] { "" }.Concat(channel.Languages).ToArray(), channel.FallbackLanguage ?? "",
                value => Save(d => Channel(d).FallbackLanguage = value, "Change fallback language"));
            start.tooltip = "Initial language for " + channel.Name;
            fallback.tooltip = "Used for missing translations unless the language has a fallback override.";
            defaults.Add(Column(start));
            defaults.Add(Column(fallback));
            settings.Add(defaults);
            settings.Add(new Label("Names and appearance are shared. Availability and defaults apply to " + channel.Name + ".")
                { enableRichText = false, style = { whiteSpace = WhiteSpace.Normal, marginTop = 5 } });
            if (channel.Mode == LocalizationChannelMode.FollowMain)
                settings.Add(new HelpBox("This channel uses its default when the language selected in Main is unavailable here.", HelpBoxMessageType.Info)
                    { style = { marginTop = 8 } });
            if (!string.IsNullOrEmpty(error))
                settings.Add(new HelpBox(error, HelpBoxMessageType.Error) { name = "languageMessage", style = { marginTop = 8 } });
            var sourceCounts = config.Sets.Where(s => channel.SetIds.Contains(s.Id)).SelectMany(s => s.Sources)
                .GroupBy(binding => binding.Language).ToDictionary(group => group.Key, group => group.Sum(binding => binding.Sources.Count));
            foreach (var language in config.Languages)
            {
                sourceCounts.TryGetValue(language.Code, out int sources);
                Add(LanguageCard(channel, language, sources));
            }
        }
        // Keep the picker open for repeated additions in a standard Main/Common project.
        internal bool AddLanguage(LanguageDefinition language)
        {
            var plan = new LanguageAddition(config, language.Code, language.NativeName, channelId, includeCommonJson);
            if (!plan.NeedsReview) { ApplyLanguage(plan); return true; }
            Clear();
            var heading = LocalizationEditorStyle.Header(LocalizationEditorStyle.Heading("Add " + language.NativeName + " (" + plan.Code + ")"));
            heading.Add(new Button(Refresh) { text = "Cancel", name = "cancelLanguage" });
            Add(heading);
            var tables = new VisualElement { name = "languageTables" };
            var failure = new HelpBox("", HelpBoxMessageType.Error) { name = "languageMessage", style = { display = DisplayStyle.None, marginTop = 8 } };
            var apply = new Button(() =>
            {
                try { ApplyLanguage(plan); }
                catch (Exception exception) { failure.text = exception.Message; failure.style.display = DisplayStyle.Flex; }
            }) { name = "applyLanguage" };
            LocalizationEditorStyle.Primary(apply);
            var actions = Row();
            actions.style.marginTop = 12;
            var summary = new Label { name = "languageSummary", style = { flexGrow = 1 } };
            actions.Add(summary);
            actions.Add(apply);
            var bySet = plan.Tables.Select((table, index) => (table, index)).ToLookup(row => row.table.SetId);
            void ShowTables()
            {
                tables.Clear();
                var active = plan.SelectedSets();
                int total = 0, create = 0, reuse = 0;
                bool migrated = false;
                void UpdateSummary()
                {
                    summary.text = plan.Channels.Count == 0 ? "Choose a channel." :
                        $"Create {create}  ·  Reuse {reuse}  ·  Skip {total - create - reuse}";
                    apply.text = create + reuse == 0 ? "Add without files" : "Add language";
                    apply.SetEnabled(plan.Channels.Count > 0);
                }
                foreach (var set in config.Sets.Where(s => active.Contains(s.Id)))
                {
                    var card = new VisualElement();
                    LocalizationEditorStyle.CompactCard(card);
                    card.Add(LocalizationEditorStyle.Heading(set.Name));
                    foreach (var (table, index) in bySet[set.Id])
                    {
                        total++;
                        migrated |= table.Migrated;
                        void Count(int delta) { if (table.Existing == null) create += delta; else reuse += delta; }
                        if (table.Selected) Count(1);
                        var line = Row();
                        line.style.marginTop = 6;
                        var option = new Toggle { name = "languageTable_" + index, value = table.Selected,
                            text = table.Issue != null ? "Skip" : table.Existing == null ? "Create" : "Reuse",
                            tooltip = table.Issue ?? "Uncheck to leave this table disconnected.", style = { width = 84 } };
                        option.SetEnabled(table.Issue == null);
                        option.RegisterValueChangedCallback(e =>
                        {
                            if (table.Selected == e.newValue) return;
                            table.Selected = e.newValue;
                            Count(table.Selected ? 1 : -1);
                            UpdateSummary();
                        });
                        line.Add(option);
                        line.Add(new Label(table.Path) { enableRichText = false, tooltip = table.Path,
                            style = { flexGrow = 1, flexBasis = 240, whiteSpace = WhiteSpace.Normal } });
                        card.Add(line);
                        if (table.Issue != null) card.Add(new HelpBox(table.Issue, HelpBoxMessageType.Warning));
                    }
                    if (plan.ManualSets.Contains(set.Id))
                        card.Add(new HelpBox("Some text tables need manual setup. Connect them in Sources after adding the language.", HelpBoxMessageType.Info));
                    else if (!bySet.Contains(set.Id)) card.Add(new Label("No text tables. Connect assets in Sources after adding the language."));
                    tables.Add(card);
                }
                if (migrated)
                    tables.Add(new HelpBox("New JSON stays in Resources. Existing Addressables entries are unchanged.", HelpBoxMessageType.Info));
                UpdateSummary();
            }
            foreach (var channel in config.Channels)
            {
                var line = Row();
                var available = new Toggle { name = "languageChannel_" + channel.Id, text = channel.Name, value = plan.Channels.ContainsKey(channel.Id) };
                var fallback = Choice("Fallback", "fallbackOverride_add_" + channel.Id, new[] { "" }.Concat(channel.Languages).ToArray(),
                    "", value => plan.Channels[channel.Id] = value);
                fallback.SetEnabled(available.value);
                available.RegisterValueChangedCallback(e =>
                {
                    if (e.newValue) plan.Channels[channel.Id] = fallback.value;
                    else plan.Channels.Remove(channel.Id);
                    fallback.SetEnabled(e.newValue);
                    ShowTables();
                });
                line.Add(Column(available));
                line.Add(Column(fallback));
                Add(line);
            }
            Add(tables);
            Add(failure);
            Add(actions);
            ShowTables();
            scrollOffset = Vector2.zero;
            return false;
        }

        private void ApplyLanguage(LanguageAddition plan)
        {
            LocalizationProjectUndo.Record(plan.Apply(), "Add localization language");
            expanded.Add(plan.Code);
            error = null;
            Refresh();
            changed?.Invoke();
            if (!plan.NeedsReview && !config.PlayerSheets.Any()) return;
            var result = new VisualElement { name = "languageAdded" };
            LocalizationEditorStyle.CompactCard(result);
            var header = LocalizationEditorStyle.Header(LocalizationEditorStyle.Heading("Added " + plan.Code));
            var active = plan.SelectedSets();
            var sets = config.Sets.Where(s => active.Contains(s.Id)).ToList();
            string code = plan.Code;
            var channelIds = plan.Channels;
            if (owner is LocalizationEditorWindow window && sets.Count > 0)
            {
                var selected = sets[0];
                if (sets.Count > 1)
                {
                    string Format(string id) => sets.FirstOrDefault(s => s.Id == id)?.Name ?? "";
                    var choice = new DropdownField("", sets.Select(s => s.Id).ToList(), selected.Id, Format, Format);
                    choice.RegisterValueChangedCallback(e => selected = sets.Single(s => s.Id == e.newValue));
                    header.Add(choice);
                }
                void Open(bool sources)
                {
                    var target = config.Channels.First(c => channelIds.ContainsKey(c.Id) && c.SetIds.Contains(selected.Id));
                    if (!window.TrySelectContext(target.Id, selected.Id)) return;
                    if (sources) window.ShowSources(); else window.ShowTab(0);
                }
                header.Add(new Button(() => Open(false)) { text = "Translations" });
                header.Add(new Button(() => Open(true)) { text = "Sources", name = "addedLanguageSources" });
            }
            if (editAppearance != null) header.Add(new Button(() => editAppearance(code)) { text = "Edit appearance" });
            result.Add(header);
            if (plan.Tables.Any(t => active.Contains(t.SetId) && t.Selected && t.Migrated))
                result.Add(new HelpBox("To move the new JSON, use Settings → Content delivery and rebuild Addressables.", HelpBoxMessageType.Info));
            if (config.PlayerSheets.Any(s => channelIds.ContainsKey(s.Channel) && active.Contains(s.Set)))
                result.Add(new HelpBox("Add the language column and update the published link in Tools → Google Sheets.", HelpBoxMessageType.Info));
            Insert(1, result);
            scrollOffset = Vector2.zero;
        }

        private VisualElement LanguageCard(LocalizationChannelDefinition channel, LocalizationLanguageDefinition language, int sources)
        {
            string code = language.Code;
            bool enabled = channel.Languages.Contains(code);
            var card = new VisualElement { name = "language_" + code };
            LocalizationEditorStyle.CompactCard(card);
            var header = Row(); header.style.marginBottom = 0;
            var fold = new Foldout
            {
                name = "languageDetails_" + code, text = language.DisplayName + " (" + code + ")", value = expanded.Contains(code),
                tooltip = "Edit display name, system language and fallback.",
                style = { flexGrow = 1, flexBasis = 180, unityFontStyleAndWeight = FontStyle.Bold }
            };
            header.Add(fold);
            header.Add(new Label(sources == 0 ? "No sources" : sources == 1 ? "1 source" : sources + " sources")
                { name = "languageSources_" + code, tooltip = "Sources in " + channel.Name, style = { marginRight = 16 } });
            var available = new Toggle { text = "Available", name = "languageAvailable_" + code, value = enabled,
                tooltip = "Use this language in " + channel.Name, style = { marginRight = 12 } };
            available.RegisterValueChangedCallback(e => Save(d =>
            {
                var target = Channel(d);
                if (!e.newValue && (target.DefaultLanguage == code || target.FallbackLanguage == code || target.Fallbacks.Any(f => f.Language == code || f.Fallback == code)))
                    throw new InvalidOperationException("Change this channel's defaults and fallback rules before disabling " + code + ".");
                target.SetLanguages(e.newValue ? target.Languages.Concat(new[] { code }) : target.Languages.Where(l => l != code));
            }, "Change channel languages"));
            header.Add(available);
            if (editAppearance != null) header.Add(new Button(() => editAppearance(code)) { name = "editAppearance_" + code, text = "Edit appearance" });
            card.Add(header);
            var details = new VisualElement { name = "languageFields_" + code, style = { marginTop = 8, marginLeft = 14,
                display = fold.value ? DisplayStyle.Flex : DisplayStyle.None } };
            fold.RegisterValueChangedCallback(e =>
            {
                if (e.newValue) expanded.Add(code); else expanded.Remove(code);
                details.style.display = e.newValue ? DisplayStyle.Flex : DisplayStyle.None;
            });
            var fields = Row();
            var display = new TextField("Display name") { name = "languageName_" + code, value = language.DisplayName, isDelayed = true };
            display.RegisterValueChangedCallback(e => Save(d => d.Languages.Single(l => l.Code == code).DisplayName = e.newValue, "Rename language"));
            fields.Add(Column(display));
            var system = new EnumField("System language", language.SystemLanguage) { name = "systemLanguage_" + code };
            system.RegisterValueChangedCallback(e => Save(d => d.Languages.Single(l => l.Code == code).SystemLanguage = (SystemLanguage)e.newValue, "Change system language mapping"));
            fields.Add(Column(system));
            details.Add(fields);
            var footer = Row();
            if (enabled)
            {
                string fallback = channel.Fallbacks.FirstOrDefault(f => f.Language == code)?.Fallback ?? "";
                var fallbackField = Choice("Fallback override", "fallbackOverride_" + code,
                    new[] { "" }.Concat(channel.Languages.Where(l => l != code)).ToArray(), fallback,
                    value => Save(d => Channel(d).SetFallback(code, value), "Change language fallback"));
                footer.Add(Column(fallbackField));
            }
            var info = pluralRules.GetRuleInfo(code);
            string support = info.Support == PluralRuleSupport.Default ? "General rule" : info.Support == PluralRuleSupport.Custom ? "Custom rule" : "Built-in rule";
            var actions = Row();
            actions.style.flexWrap = Wrap.NoWrap;
            actions.style.marginBottom = 0;
            string pluralStatus = "Plurals · " + support + " (" + info.MatchedLanguage + ")";
            actions.Add(new Label(pluralStatus) { name = "pluralStatus_" + code, tooltip = pluralStatus,
                style = { flexGrow = 1, flexShrink = 1, minWidth = 0, overflow = Overflow.Hidden, textOverflow = TextOverflow.Ellipsis } });
            actions.Add(new Button(() => Save(d => RemoveLanguage(d, code), "Remove localization language"))
                { name = "removeLanguage_" + code, text = "Remove from project", style = { flexShrink = 0 },
                    tooltip = "Removes the language and its source bindings from all channels. Files stay on disk." });
            footer.Add(Column(actions));
            details.Add(footer);
            card.Add(details);
            if (info.Support == PluralRuleSupport.Default)
                card.Add(new HelpBox("No dedicated plural rule for " + code + ". Review plural text or register a custom rule.", HelpBoxMessageType.Warning));
            return card;
        }
        private void OnHistoryChanged() { if (panel != null) Refresh(); }
        private LocalizationChannelDefinition Channel(LocalizationProjectConfig draft) => draft.Channels.Single(c => c.Id == channelId);
        private DropdownField Choice(string label, string name, string[] options, string selected, Action<string> change)
        {
            string Format(string code) => string.IsNullOrEmpty(code) ? (name.StartsWith("fallbackOverride_", StringComparison.Ordinal) ? "Use channel fallback" : "(none)")
                : config.Languages.FirstOrDefault(l => l.Code == code)?.DisplayName + " (" + code + ")";
            var field = new DropdownField(label, options.ToList(), selected, Format, Format) { name = name };
            field.RegisterValueChangedCallback(e => change(e.newValue)); return field;
        }
        private void Save(Action<LocalizationProjectConfig> mutate, string label)
        {
            try
            {
                using var edit = new LocalizationProjectEdit(config); mutate(edit.Draft);
                LocalizationProjectUndo.Record(edit.Commit(), label); error = null;
            }
            catch (Exception failure) { error = failure.Message; }
            Refresh(); changed?.Invoke();
        }
        private static void RemoveLanguage(LocalizationProjectConfig draft, string code)
        {
            if (draft.Channels.Any(c => c.DefaultLanguage == code || c.FallbackLanguage == code || c.Fallbacks.Any(f => f.Language == code || f.Fallback == code)))
                throw new InvalidOperationException("Choose replacement defaults and fallback rules before removing " + code + ".");
            foreach (var channel in draft.Channels) channel.SetLanguages(channel.Languages.Where(l => l != code));
            foreach (var set in draft.Sets) set.RemoveSources(code);
            draft.RemoveLanguage(code);
        }
        private static VisualElement Column(VisualElement field)
        {
            var column = new VisualElement { style = { flexGrow = 1, flexBasis = 0, minWidth = 288, marginRight = 6 } };
            column.Add(field);
            return column;
        }
        private static VisualElement Row() => new() { style = { flexDirection = FlexDirection.Row, flexWrap = Wrap.Wrap, alignItems = Align.Center, marginBottom = 2 } };
    }
}
