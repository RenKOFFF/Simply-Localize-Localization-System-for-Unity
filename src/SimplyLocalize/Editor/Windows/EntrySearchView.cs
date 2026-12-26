using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using SimplyLocalize.Editor.Data;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace SimplyLocalize.Editor.Windows
{
    internal sealed class EntrySearchView : VisualElement
    {
        private sealed class Folder
        {
            internal readonly SortedDictionary<string, Folder> Folders = new(StringComparer.Ordinal);
            internal readonly List<ChannelEntrySearch.Entry> Entries = new();
        }

        private sealed class Row
        {
            internal string FolderPath, Title, Detail, Language, OutsideTable;
            internal int Depth;
            internal ChannelEntrySearch.Entry Entry;
        }

        private readonly LocalizationProjectConfig config;
        private readonly string channel, onlySet;
        private readonly TranslationLibraryView library;
        private readonly Func<EditorProjectAssetData> assetData;
        private readonly LocalizationEntryKind kind;
        private readonly ILocalizationEditorTextReader reader;
        private readonly Action<string, string, string> choose;
        private readonly ToolbarSearchField search;
        private readonly ListView list;
        private readonly Label status;
        private readonly HashSet<string> expanded = new(StringComparer.Ordinal);
        private readonly List<Row> rows = new();
        private ChannelEntrySearch index;
        private Folder tree;
        internal Action<bool> SearchToggled;
        private Func<ChannelEntrySearch.Entry, bool> filter;
        internal string Query { get => search.value; set => search.value = value ?? ""; }
        internal bool Searching => term.Length > 0;
        internal void ClearSearch() => search.value = "";
        internal bool Includes(string id) => id != null && index != null && index.Entries.Any(e => e.Id == id && (filter == null || filter(e)));
        internal ChannelEntrySearch.Entry FirstInScope => index?.Entries.FirstOrDefault(e => filter == null || filter(e));
        internal void FilterTree(Func<ChannelEntrySearch.Entry, bool> predicate)
        {
            filter = predicate;
            tree = null;
            Refresh();
        }
        private long revision = -1;
        private Vector2 treeScroll;
        private string term = "";
        private string selectedId;
        internal Func<ChannelEntrySearch.Entry, string> DraftKey;
        internal Func<ChannelEntrySearch.Entry, string, string, string> DraftText;

        // Read the Editor's IME state independently of the game's chosen input package.
        private static readonly Func<string> Composition = typeof(GUIUtility)
            .GetProperty("compositionString", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
            ?.GetGetMethod(true)?.CreateDelegate(typeof(Func<string>)) as Func<string>;
        internal static bool CanConfirmSearch => Composition != null && string.IsNullOrEmpty(Composition());

        internal EntrySearchView(LocalizationProjectConfig config, string channel, LocalizationEntryKind kind,
            ILocalizationEditorTextReader reader, Action<string, string, string> choose, string onlySet = null, TranslationLibraryView library = null,
            Func<EditorProjectAssetData> assetData = null)
        {
            this.assetData = assetData;
            this.library = library;
            this.onlySet = onlySet; this.config = config; this.channel = channel; this.kind = kind; this.reader = reader; this.choose = choose;
            style.flexGrow = 1; style.minHeight = 0;
            search = new ToolbarSearchField { name = assetData == null ? "textSearch" : "assetSearch", tooltip = assetData == null ? "Search this channel by translation, key or entry ID" : "Search all tables in this set by key, assigned asset name or entry ID" };
            search.style.minWidth = 0; search.style.width = StyleKeyword.Auto; search.style.alignSelf = Align.Stretch;
            search.style.marginTop = search.style.marginBottom = 4; Add(search);
            status = new Label { name = "entrySearchStatus", style = { whiteSpace = WhiteSpace.Normal } }; Add(status);
            list = new ListView(rows, 24, MakeRow, BindRow) { name = assetData == null ? "textEntries" : "assetEntries", selectionType = SelectionType.Single };
            list.style.flexGrow = 1; Add(list);
            search.RegisterValueChangedCallback(e =>
            {
                if (term.Length == 0) treeScroll = list.Q<ScrollView>().scrollOffset;
                bool wasSearching = Searching;
                term = (e.newValue ?? "").Trim();
                Refresh();
                if (wasSearching != Searching) SearchToggled?.Invoke(Searching);
                if (term.Length == 0) list.Q<ScrollView>().scrollOffset = treeScroll;
                else if (rows.Count > 0) list.ScrollToItem(0);
            });
            search.RegisterCallback<KeyDownEvent>(Navigate, TrickleDown.TrickleDown);
            list.RegisterItemsChosen(_ => Activate(list.selectedIndex));
            RegisterCallback<AttachToPanelEvent>(_ =>
            {
                LocalizationProjectUndo.Changed += Invalidate;
                LocalizationEditorReaders.Changed += Invalidate;
            });
            RegisterCallback<DetachFromPanelEvent>(_ =>
            {
                LocalizationProjectUndo.Changed -= Invalidate;
                LocalizationEditorReaders.Changed -= Invalidate;
            });
            Refresh();
        }

        private IVisualElementScheduledItem pendingRefresh;
        internal void DraftChanged()
        {
            if (term.Length == 0 || panel == null) return;
            if (pendingRefresh == null) pendingRefresh = schedule.Execute(Refresh);
            else pendingRefresh.ExecuteLater(0);
        }

        internal void FocusSearch() => search.Focus();
        internal void Select(string id, bool reveal = false)
        {
            selectedId = id;
            int i = id == null ? -1 : rows.FindIndex(r => r.Entry?.Id == id);
            if (i < 0 && id != null && reveal && (filter != null || assetData != null) && !Searching && tree != null && ExpandTo(tree, TreePrefix, id))
            {
                Refresh();
                return;
            }
            list.SetSelectionWithoutNotify(i < 0 ? Array.Empty<int>() : new[] { i });
        }

        private string TreePrefix => filter == null ? "" : "table";

        private bool ExpandTo(Folder folder, string path, string id)
        {
            if (folder.Entries.Any(entry => entry.Id == id)) return true;
            foreach (var child in folder.Folders)
            {
                string childPath = path + "/" + child.Key;
                if (!ExpandTo(child.Value, childPath, id)) continue;
                expanded.Add(childPath);
                return true;
            }
            return false;
        }

        internal void Invalidate()
        {
            index = null;
            if (panel != null) Refresh();
        }

        internal void Refresh()
        {
            if (index == null || revision != EditorProjectSelection.Revision)
            {
                try { index = new ChannelEntrySearch(config, channel, kind, reader, onlySet) { TrackSources = library != null, AssetData = assetData }; }
                catch (Exception error)
                {
                    index = null; rows.Clear(); list.Rebuild(); list.style.display = DisplayStyle.None;
                    status.text = error.Message; status.style.display = DisplayStyle.Flex;
                    return;
                }
                revision = EditorProjectSelection.Revision;
                tree = null;
            }
            rows.Clear();
            if (term.Length == 0)
            {
                if (filter != null) index.LoadValues();
                tree ??= BuildTree();
                AddFolder(tree, TreePrefix, 0);
            }
            else
            {
                if (library?.Scope != null) index.LoadValues();
                foreach (var m in index.Find(term, DraftKey, DraftText))
                    rows.Add(new Row
                    {
                        Entry = m.Entry, Language = m.Language, OutsideTable = library?.OutsideTable(m),
                        Title = assetData == null ? m.Text ?? m.Key : m.Key,
                        Detail = assetData == null ? m.Key + " · " + m.Entry.SetName : m.Text ?? m.Entry.SetName
                    });
            }
            list.fixedItemHeight = term.Length == 0 ? 24 : 46;
            list.style.display = rows.Count == 0 ? DisplayStyle.None : DisplayStyle.Flex;
            list.Rebuild();
            Select(selectedId);
            if (term.Length > 0 && rows.Count > 0 && list.selectedIndex < 0) list.SetSelectionWithoutNotify(new[] { 0 });
            status.text = index.Errors.Count > 0 ? string.Join("\n", index.Errors)
                : rows.Count > 0 || !Searching ? "" : ChannelEntrySearch.IsId(term, out _) ? "Entry ID unavailable in this channel." : "No matching entries.";
            status.style.display = status.text.Length > 0 ? DisplayStyle.Flex : DisplayStyle.None;
        }

        private Folder BuildTree()
        {
            var root = new Folder();
            IReadOnlyList<ChannelEntrySearch.Entry> entries = filter == null ? index.Entries : index.Entries.Where(filter).ToArray();
            bool groupSets = entries.Select(e => e.SetId).Distinct().Skip(1).Any();
            foreach (var e in entries.OrderBy(e => e.Key, StringComparer.Ordinal))
            {
                var folder = root;
                void Descend(string part)
                {
                    if (!folder.Folders.TryGetValue(part, out var child)) folder.Folders.Add(part, child = new Folder());
                    folder = child;
                }
                if (groupSets) Descend(e.SetName);
                var parts = e.Key.Split('/');
                for (int i = 0; i < parts.Length - 1; i++) Descend(parts[i]);
                folder.Entries.Add(e);
            }
            return root;
        }

        private void AddFolder(Folder node, string prefix, int depth)
        {
            foreach (var pair in node.Folders)
            {
                string path = prefix + "/" + pair.Key;
                bool open = expanded.Contains(path);
                rows.Add(new Row { FolderPath = path, Title = (open ? "▾  " : "▸  ") + pair.Key, Depth = depth });
                if (open) AddFolder(pair.Value, path, depth + 1);
            }
            foreach (var entry in node.Entries)
                rows.Add(new Row { Entry = entry, Title = entry.Key.Substring(entry.Key.LastIndexOf('/') + 1), Depth = depth });
        }

        private VisualElement MakeRow()
        {
            var row = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center, flexGrow = 1 } };
            var labels = new VisualElement { style = { flexGrow = 1, minWidth = 0, overflow = Overflow.Hidden } };
            labels.Add(new Label { name = "title" });
            labels.Add(new Label { name = "path", style = { fontSize = 10, opacity = 0.8f } });
            row.Add(labels);
            var badge = new Label { name = "language", enableRichText = false };
            LocalizationEditorStyle.Badge(badge); row.Add(badge);
            row.AddManipulator(new ContextualMenuManipulator(evt =>
            {
                if (row.userData is int i && i >= 0 && i < rows.Count && rows[i].Entry != null)
                {
                    string id = rows[i].Entry.Id;
                    evt.menu.AppendAction("Find usages in C#", _ => LocalizationEditorWindow.ShowCodeUsages(config, id));
                    evt.menu.AppendAction("Copy entry ID", _ => EditorGUIUtility.systemCopyBuffer = id);
                }
            }));
            row.RegisterCallback<ClickEvent>(e => { if (e.button == 0 && e.clickCount == 1) Activate((int)row.userData); });
            return row;
        }

        private void BindRow(VisualElement element, int i)
        {
            var row = rows[i]; element.userData = i; element.style.paddingLeft = 5 + 12 * row.Depth;
            element.tooltip = row.Entry == null ? row.Title : row.Entry.Key + " · " + row.Entry.SetName;
            if (row.OutsideTable != null) element.tooltip += " · " + row.OutsideTable;
            element.Q<Label>("title").text = Highlight(row.Title, term);
            var detail = element.Q<Label>("path");
            detail.text = Highlight(row.Detail ?? "", term);
            if (row.OutsideTable != null) detail.text = Highlight(row.OutsideTable, "") + " · " + detail.text;
            detail.style.display = row.Detail == null ? DisplayStyle.None : DisplayStyle.Flex;
            var badge = element.Q<Label>("language"); badge.text = row.Language;
            badge.style.display = row.Language == null ? DisplayStyle.None : DisplayStyle.Flex;
        }

        private static string Highlight(string text, string query)
        {
            string Escape(string s) => s.Replace("<", "<noparse><</noparse>");
            text = text.Replace('\n', ' ').Replace('\r', ' ');
            int at = query.Length == 0 ? -1 : text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
            if (at < 0) return Escape(text);
            int start = Math.Max(0, at - 24);
            return (start == 0 ? "" : "…") + Escape(text.Substring(start, at - start)) +
                "<b><color=" + (EditorGUIUtility.isProSkin ? "#A6CEFF" : "#174A81") + ">" +
                Escape(text.Substring(at, query.Length)) + "</color></b>" + Escape(text.Substring(at + query.Length));
        }

        private void Navigate(KeyDownEvent evt)
        {
            if (rows.Count == 0 || !string.IsNullOrEmpty(Composition?.Invoke())) return;
            int i = list.selectedIndex;
            switch (evt.keyCode)
            {
                case KeyCode.DownArrow: i = Mathf.Min(i + 1, rows.Count - 1); break;
                case KeyCode.UpArrow: i = Mathf.Max(0, i - 1); break;
                case KeyCode.Return:
                case KeyCode.KeypadEnter:
                    if (Composition == null) return;
                    Activate(Math.Max(0, i)); break;
                default: return;
            }
            if (evt.keyCode == KeyCode.UpArrow || evt.keyCode == KeyCode.DownArrow)
            {
                list.SetSelectionWithoutNotify(new[] { i }); list.ScrollToItem(i);
            }
            evt.StopImmediatePropagation(); evt.imguiEvent?.Use();
        }

        private void Activate(int i)
        {
            if (i < 0 || i >= rows.Count) return;
            var row = rows[i];
            if (row.Entry != null) { choose(row.Entry.SetId, row.Entry.Id, row.Language); return; }
            if (!expanded.Remove(row.FolderPath)) expanded.Add(row.FolderPath);
            Refresh();
            list.SetSelectionWithoutNotify(new[] { i });
        }
    }
}
