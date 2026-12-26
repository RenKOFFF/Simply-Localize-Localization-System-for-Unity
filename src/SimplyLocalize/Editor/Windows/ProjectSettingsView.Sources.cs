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
    public sealed partial class ProjectSettingsView
    {
        internal sealed class SourceScope
        {
            internal string ChannelId, SetId, Search;
            internal bool IssuesOnly;
            internal Action<string> EditAppearance;
        }

        internal static ProjectSettingsView ForSources(LocalizationProjectConfig config, string channel, string set,
            Action changed, Action<string> editAppearance) =>
            new(config, changed, null, null, sourceScope: new SourceScope
                { ChannelId = channel, SetId = set, EditAppearance = editAppearance });

        private DropdownField LoadingField(LocalizationChannelDefinition channel, LocalizationContentSet set)
        {
            var modes = new List<string> { "When needed", "At startup" };
            if (sourceScope == null) modes.Insert(0, "Not connected");
            string id = channel.Id, setId = set.Id;
            string current = !channel.SetIds.Contains(setId) ? "Not connected"
                : channel.StartupSetIds.Contains(setId) ? "At startup" : "When needed";
            var load = new DropdownField(sourceScope == null ? set.Name : "Load in " + channel.Name, modes, current)
            {
                name = "setLoading_" + id + "_" + setId,
                tooltip = "At startup loads with the channel. When needed loads while an active localized component uses an entry from this set."
            };
            load.RegisterValueChangedCallback(e => Save(d =>
            {
                var target = Channel(d, id);
                if (e.newValue == "Not connected")
                {
                    if (target.DefaultSetId == setId && target.SetIds.Count > 1)
                        throw new InvalidOperationException("Choose another default set before removing this binding.");
                    target.RemoveSet(setId);
                }
                else
                {
                    if (!target.SetIds.Contains(setId)) target.IncludeSet(setId);
                    target.SetStartup(setId, e.newValue == "At startup");
                }
            }, "Change content loading"));
            return load;
        }

        private static bool SameSource(LocalizationSourceReference a, LocalizationSourceReference b) =>
            a.Kind == b.Kind && a.ProviderId == b.ProviderId && a.Address == b.Address && a.LoadKey == b.LoadKey;

        private static bool SheetUses(LocalizationProjectConfig project, string setId, string code, LocalizationSourceReference source) =>
            source.IsProjectTable && source.Kind == LocalizationSourceKind.TextTable &&
            project.PlayerSheets?.Any(link => link.Set == setId && link.Columns != null &&
                link.Columns.Any(column => column.Language == code && column.Address == source.Address)) == true;

        private Button DisconnectButton(string setId, string code, LocalizationSourceReference source) =>
            new(() => Save(d =>
            {
                var set = Set(d, setId);
                var existing = set.Sources.Single(s => s.Language == code).Sources;
                if (SheetUses(d, setId, code, source))
                    throw new InvalidOperationException("Remove the player update link in Tools → Google Sheets before disconnecting this table.");
                var keep = existing.Where(s => !SameSource(s, source)).ToArray();
                if (keep.Length != existing.Count - 1) throw new InvalidOperationException("The source changed. Refresh and retry.");
                set.SetSources(code, keep);
            }, "Disconnect localization source"))
            { text = "Disconnect", name = "disconnectSource", tooltip = "Keeps the source file and registered entries. Undo restores the link." };

        private void BuildSources()
        {
            var channel = config.Channels.FirstOrDefault(c => c.Id == sourceScope.ChannelId);
            var set = config.Sets.FirstOrDefault(s => s.Id == sourceScope.SetId);
            if (set == null || channel == null || !channel.SetIds.Contains(set.Id))
            {
                Add(new HelpBox("Connect a content set in Project settings, then choose it above.", HelpBoxMessageType.Info));
                return;
            }

            var heading = Row();
            heading.style.marginTop = 0;
            heading.style.justifyContent = Justify.SpaceBetween;
            var title = LocalizationEditorStyle.Heading("Sources  ·  " + set.Name);
            title.enableRichText = false;
            title.style.whiteSpace = WhiteSpace.Normal;
            heading.Add(title);
            var loading = LoadingField(channel, set);
            loading.style.minWidth = 290;
            loading.labelElement.style.whiteSpace = WhiteSpace.Normal;
            heading.Add(loading);
            Add(heading);
            var channels = config.Channels.Where(c => c.SetIds.Contains(set.Id)).Select(c => c.Name).ToArray();
            if (channels.Length > 1)
                Add(Wrapped("Tables in this set are shared by " + string.Join(", ", channels) + ". Loading is configured per channel."));
            if (!string.IsNullOrEmpty(error)) Add(new HelpBox(error, HelpBoxMessageType.Error) { name = "settingsMessage" });

            var connect = ConnectionForm(set);
            connect.style.marginTop = 8;
            connect.style.marginBottom = 8;
            Add(connect);

            var controls = new Toolbar();
            var search = new ToolbarSearchField { name = "sourceSearch", tooltip = "Search languages, providers, file names and paths.", value = sourceScope.Search ?? "" };
            search.style.flexGrow = 1;
            search.style.marginRight = 10;
            var issues = new ToolbarToggle { name = "sourceIssuesOnly", text = "Needs attention", value = sourceScope.IssuesOnly };
            controls.Add(search);
            controls.Add(issues);
            controls.Add(new ToolbarButton(() => { LocalizationEditorReaders.ResetResources(); Refresh(); })
                { name = "refreshSources", text = "Refresh", tooltip = "Recheck the file locations without reading translations." });
            Add(controls);

            const int pageSize = 24;
            int limit = pageSize;
            var groups = SourceCatalog.Read(config, channel, set).ToList();
            var cards = new Dictionary<SourceCatalog.Group, VisualElement>();
            foreach (var group in groups)
            {
                var card = new VisualElement { name = "sourceGroup_" + group.Code };
                LocalizationEditorStyle.CompactCard(card);
                cards.Add(group, card);
                Add(card);
            }

            var shown = new Dictionary<SourceCatalog.Item, VisualElement>();
            var more = new Button() { name = "moreSources" };
            Add(more);
            var empty = Wrapped("No sources match the current filters.");
            empty.name = "noMatchingSources";
            Add(empty);

            // Match the entire index, including rows that have no visual elements yet.
            // Keep existing controls (and expanded details) when they still match.
            void Filter()
            {
                int count = 0;
                string term = (sourceScope.Search ?? "").Trim();
                foreach (var group in groups)
                {
                    bool languageMatch = group.Title.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0;
                    var card = cards[group];
                    int visible = 0;
                    foreach (var item in group.Rows)
                    {
                        bool match = (!sourceScope.IssuesOnly || item.Issue) &&
                            (languageMatch || item.Terms.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0);
                        if (!match || ++count > limit)
                        {
                            if (shown.TryGetValue(item, out var previous))
                            {
                                previous.RemoveFromHierarchy();
                                shown.Remove(item);
                            }
                            continue;
                        }
                        if (card.childCount == 0) AddSourceHeader(card, group, set.Id, connect);
                        visible++;
                        if (shown.ContainsKey(item)) continue;
                        var row = SourceRow(set.Id, group.Code, item);
                        shown.Add(item, row);
                        card.Insert(visible, row);
                    }
                    card.style.display = visible > 0 ? DisplayStyle.Flex : DisplayStyle.None;
                }
                empty.style.display = count == 0 ? DisplayStyle.Flex : DisplayStyle.None;
                more.style.display = count > limit ? DisplayStyle.Flex : DisplayStyle.None;
                more.text = "Show more (" + Math.Min(limit, count) + " of " + count + ")";
            }
            more.clicked += () => { limit += pageSize; Filter(); };
            search.RegisterValueChangedCallback(e => { sourceScope.Search = e.newValue; limit = pageSize; Filter(); });
            issues.RegisterValueChangedCallback(e => { sourceScope.IssuesOnly = e.newValue; limit = pageSize; Filter(); });
            Filter();
        }

        private void AddSourceHeader(VisualElement card, SourceCatalog.Group group, string setId, Foldout connect)
        {
            string code = group.Code;
            var header = Row();
            header.style.marginTop = 0;
            var nameLabel = LocalizationEditorStyle.Heading(group.Title);
            nameLabel.enableRichText = false;
            nameLabel.style.flexGrow = 1;
            nameLabel.style.whiteSpace = WhiteSpace.Normal;
            header.Add(nameLabel);
            if (group.OfferAppearance)
                header.Add(new Button(() => sourceScope.EditAppearance(code))
                    { text = "Appearance…", name = "sourceAppearance_" + code,
                        tooltip = "Optional font and layout settings shared across sets." });
            header.Add(new Button(() =>
            {
                connect.Q<DropdownField>("sourceLanguage_" + setId).value = code;
                connect.value = true;
                schedule.Execute(() => { if (connect.panel != null) ScrollTo(connect); });
            }) { text = "+ Connect", name = "connectFor_" + code, tooltip = "Connect another table for " + code });
            card.Add(header);
        }

        private static Label Wrapped(string text) => new(text)
            { enableRichText = false, style = { whiteSpace = WhiteSpace.Normal, marginTop = 3, marginBottom = 3 } };

        private VisualElement SourceRow(string setId, string code, SourceCatalog.Item item)
        {
            if (item.Missing != null) return Wrapped(item.Missing);
            var parent = new VisualElement();
            var source = item.Source;
            bool appearance = source.Kind == LocalizationSourceKind.Appearance;
            string path = item.Path;
            var row = Row();
            row.style.alignItems = Align.FlexStart;
            var file = string.IsNullOrEmpty(path) ? source.Address : Path.GetFileName(path);
            var info = new Foldout { name = "sourceDetails", value = false, text = item.Kind + "  ·  " + file + "  ·  " + item.Provider,
                tooltip = path ?? source.Address, style = { flexGrow = 1, flexBasis = 250, minWidth = 0 } };
            if (info.Q<Toggle>()?.Q<Label>() is Label caption)
            {
                caption.enableRichText = false;
                caption.style.minWidth = 0;
                caption.style.overflow = Overflow.Hidden;
                caption.style.textOverflow = TextOverflow.Ellipsis;
            }
            info.RegisterValueChangedCallback(e =>
            {
                if (e.target == info && e.newValue && info.childCount == 0)
                    AddSourceDetails(info, setId, code, item);
            });
            row.Add(info);
            if (item.Linked)
            {
                string mode = config.SheetUpdates == SheetUpdateMode.Off ? "off"
                    : config.SheetUpdates == SheetUpdateMode.Background ? "next launch" : "wait at launch";
                row.Add(new Label("Sheets · " + mode)
                    { name = "sourceSheet", tooltip = "Player update link for this channel. Manage in Tools → Google Sheets." });
            }
            if (!string.IsNullOrEmpty(path))
                row.Add(new Button(() =>
                {
                    var target = AssetDatabase.LoadMainAssetAtPath(path);
                    if (target) EditorGUIUtility.PingObject(target);
                    else { LocalizationEditorReaders.ResetResources(); Refresh(); }
                }) { text = "Locate", name = "locateSource", tooltip = path });
            if (appearance)
                row.Add(new Button(() => sourceScope.EditAppearance(code)) { text = "Edit…", name = "sourceAppearance_" + code, tooltip = "Edit appearance for " + code });
            parent.Add(row);
            if (item.Warning != null)
                parent.Add(new HelpBox(item.Warning, HelpBoxMessageType.Warning) { name = "sourceWarning" });
            return parent;
        }

        private void AddSourceDetails(Foldout info, string setId, string code, SourceCatalog.Item item)
        {
            var source = item.Source;
            bool appearance = source.Kind == LocalizationSourceKind.Appearance;
            string path = item.Path;
            if (path != null) info.Add(Wrapped(path));
            info.Add(Wrapped("Address  ·  " + source.Address));
            if (source.LoadKey != source.Address) info.Add(Wrapped("Load key  ·  " + source.LoadKey));
            if (appearance) info.Add(Wrapped("Shared by all sets using this language."));
            if (!source.IsProjectTable && item.Warning == null) info.Add(Wrapped("An editor reader is registered. File management belongs to the provider."));
            var actions = Row();
            actions.Add(new Button(() => EditorGUIUtility.systemCopyBuffer = source.Address) { text = "Copy address" });
            if (source.LoadKey != source.Address)
                actions.Add(new Button(() => EditorGUIUtility.systemCopyBuffer = source.LoadKey) { text = "Copy load key" });
            info.Add(actions);
            if (appearance) return;
            if (SheetUses(config, setId, code, source))
            {
                info.Add(Wrapped("Manage the player update link in Tools → Google Sheets before changing this connection."));
                return;
            }
            if (source.ProviderId == LocalizationSourceReference.ResourcesProvider)
            {
                VisualElement form = null;
                actions.Add(new Button(() =>
                {
                    if (form == null) info.Add(form = ReplacementForm(setId, code, source));
                    else { form.RemoveFromHierarchy(); form = null; }
                }) { text = "Replace…", name = "replaceSource", tooltip = "Change the file at this position. Both files are kept." });
            }
            actions.Add(DisconnectButton(setId, code, source));
        }

        private VisualElement ReplacementForm(string setId, string code, LocalizationSourceReference source)
        {
            var form = new VisualElement();
            var file = new ObjectField("Resources file")
            {
                name = "replacementFile", allowSceneObjects = false,
                objectType = source.Kind == LocalizationSourceKind.TextTable ? typeof(TextAsset) : typeof(LocalizationAssetTable)
            };
            var apply = new Button(() => Save(d =>
                ConnectSource(d, setId, code, ResourceTable(file.value), source), "Replace localization source"))
                { text = "Replace link", name = "applyReplacement" };
            apply.SetEnabled(false);
            file.RegisterValueChangedCallback(e => apply.SetEnabled(e.newValue != null));
            form.Add(file);
            form.Add(Wrapped("Only the connection changes. Both files keep their contents."));
            form.Add(apply);
            return form;
        }
    }
}
