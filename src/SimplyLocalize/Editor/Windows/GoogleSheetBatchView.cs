using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using SimplyLocalize.Editor.Data;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using Row = SimplyLocalize.Editor.Data.GoogleSheetBatch.Row;
using Table = SimplyLocalize.Editor.Data.TranslationTableLibrary.Table;

namespace SimplyLocalize.Editor.Windows
{
    internal sealed class GoogleSheetBatchView : VisualElement
    {
        private const int PageSize = 10;
        private readonly LocalizationProjectConfig config;
        private readonly string channel;
        private readonly TranslationTableLibrary library;
        private readonly List<Table> tables;
        private readonly Func<GoogleSheetsApi> session;
        private readonly Func<CancellationToken, Task> connect;
        private readonly Action<Table> configure;
        private readonly Action<bool> busy;
        private readonly Action changed;
        private readonly VisualElement content = new();
        private readonly Label message = Plain("");
        private GoogleSheetBatch batch;
        private CancellationTokenSource pending;
        private Row expanded;
        private int page;
        private bool preview;
        private bool Publish => batch.Publishing;
        private static bool Dark => EditorGUIUtility.isProSkin;
        private static Color Warning => Dark ? new Color(1, .72f, .35f) : new Color(.61f, .28f, .02f);

        internal GoogleSheetBatchView(LocalizationProjectConfig config, string channel, TranslationTableLibrary library,
            List<Table> tables, Func<GoogleSheetsApi> session, Func<CancellationToken, Task> connect,
            Action<Table> configure, Action<bool> busy, Action changed)
        {
            this.config = config; this.channel = channel; this.library = library; this.tables = tables;
            this.session = session; this.connect = connect; this.configure = configure; this.busy = busy; this.changed = changed;
            name = "allWorksheets";
            LocalizationEditorStyle.Card(this);
            style.paddingBottom = 12;
            Add(content); Add(message);
            RegisterCallback<DetachFromPanelEvent>(_ => pending?.Cancel());
        }

        internal void Overview()
        {
            batch = new GoogleSheetBatch(config, channel, tables);
            preview = false; expanded = null;
            Report(GoogleSheetsSession.instance.StorageWarning);
            try { batch.CountKeys(library); }
            catch (Exception e) { Report(e.Message); }
            Render();
        }

        private void Report(string text)
        {
            message.text = text;
            message.style.display = string.IsNullOrEmpty(text) ? DisplayStyle.None : DisplayStyle.Flex;
            message.style.marginTop = 8;
        }

        private async void Run(string title, Func<CancellationToken, Task> work)
        {
            if (pending != null) return;
            using var source = new CancellationTokenSource();
            pending = source; busy(true); content.SetEnabled(false); Report(title);
            try { await work(source.Token); }
            catch (OperationCanceledException) when (source.IsCancellationRequested) { }
            catch (Exception e) { Report(e.Message); }
            finally { pending = null; busy(false); content.SetEnabled(true); }
        }

        private void Compare(bool publish) => Run("Reading worksheets…", async ct =>
        {
            var api = session() ?? throw new InvalidOperationException("Connect your Google account to preview changes.");
            var next = new GoogleSheetBatch(config, channel, tables);
            await next.Preview(publish, api, ct);
            ct.ThrowIfCancellationRequested();
            batch = next; preview = true;
            Report(null);
            Expand(batch.Rows.FirstOrDefault(r => r.Conflicts > 0) ?? batch.Rows.FirstOrDefault(r => r.Error != null)
                ?? batch.Rows.FirstOrDefault(r => r.CanSelect));
        });

        private void Apply() => Run(Publish ? "Publishing…" : "Synchronizing…", async ct =>
        {
            var selected = batch.Rows.Where(r => r.Selected && r.CanSelect).ToList();
            try { await batch.Apply(ct, path => Report((Publish ? "Publishing " : "Synchronizing ") + path + "…")); }
            finally
            {
                if (!Publish && selected.Any(r => r.Applied)) changed?.Invoke();
            }
            ct.ThrowIfCancellationRequested();
            int done = selected.Count(r => r.Applied);
            Report((Publish ? "Published " : "Synchronized ") + Count(done, "table") + ".");
            Expand(selected.FirstOrDefault(r => r.Error != null) ?? batch.Rows.FirstOrDefault(r => r.Conflicts > 0));
        });

        private void Expand(Row row, int index = 0)
        {
            expanded = row; page = index; Render();
        }

        private static string Count(int number, string noun) => number + " " + noun + (number == 1 ? "" : "s");
        private static string Amount(int count) => count == 0 ? "—" : count.ToString();

        private void Render()
        {
            content.Clear();
            var header = Line(content, 30, false);
            header.style.marginBottom = 9;
            var title = LocalizationEditorStyle.Heading(!preview ? "Worksheets" : Publish ? "Publish preview" : "Sync preview");
            header.Add(title);
            var selected = batch.Rows.Where(r => r.Selected && r.CanSelect).ToList();
            int changes = selected.Sum(r => r.SelectedCount);

            if (!preview)
            {
                bool connected = session() != null;
                if (connected)
                {
                    var status = Cell(header, "• Connected", 1);
                    status.style.color = Dark ? new Color(.46f, .85f, .61f) : new Color(.08f, .4f, .2f);
                    status.style.fontSize = 11;
                    var compare = Command(header, "Compare with Unity", () => Compare(false), "batchCompare", true);
                    compare.SetEnabled(batch.Rows.Any(r => r.Working?.Target != null));
                    var publish = Command(header, "Publish…", () => Compare(true), "batchPublish");
                    publish.SetEnabled(batch.Rows.Any(r => r.Release?.Target != null && !r.Direct));
                }
                else
                {
                    title.style.flexGrow = 1;
                    Command(header, "Connect Google account", () => Run("Complete Google sign-in in your browser.", async ct =>
                    {
                        await connect(ct); ct.ThrowIfCancellationRequested(); Overview();
                    }), "batchConnect", true);
                }
            }
            else
            {
                title.style.flexGrow = 1;
                Command(header, "Back", Overview, "batchBack");
                string caption = !Publish ? $"Apply sync ({selected.Count})" : changes > 0
                    ? $"Publish selected ({changes})" : selected.Count > 0 ? "Apply worksheet setup" : "Publish selected (0)";
                Command(header, caption, Apply, "batchApply", true).SetEnabled(selected.Count > 0);
            }

            var columns = Line(content, 25);
            if (preview) Space(columns, 28);
            Cell(columns, "Table", preview && !Publish ? 3 : 4);
            if (!preview)
            {
                Cell(columns, "Keys", 1.7f); Cell(columns, "Working", 3); Cell(columns, "Release", 3);
            }
            else if (Publish) { Cell(columns, "Changes", 2.7f); Cell(columns, "Status", 3.6f); }
            else { Cell(columns, "↑ To Sheets", 2); Cell(columns, "↓ To Unity", 2); Cell(columns, "Status", 2.4f); }
            foreach (var child in columns.Children()) child.style.fontSize = 11;
            foreach (var row in batch.Rows) DrawRow(row);
            if (!preview) return;

            var footer = Line(content, 29, false);
            footer.style.marginTop = 6;
            int setup = selected.Count(r => r.Setup.Count > 0);
            Cell(footer, $"{Count(changes, "change")} in {Count(selected.Count, "table")} selected" +
                (setup == 0 ? "" : $" · {setup} with setup"), 1);
            int conflicts = batch.Rows.Sum(r => r.Conflicts);
            if (conflicts > 0)
                Command(footer, "Review " + Count(conflicts, "conflict"), () =>
                {
                    var row = batch.Rows.First(r => r.Conflicts > 0);
                    Expand(row, row.Changes.FindIndex(d => d.Choice == SheetChoice.Unresolved) / PageSize);
                    var scroll = GetFirstAncestorOfType<ScrollView>();
                    schedule.Execute(() =>
                    {
                        if (this.Q("batchDetails") is VisualElement details) scroll?.ScrollTo(details);
                    });
                }, "batchReview");
            else if (batch.Rows.Any(r => r.SyncFirst))
                Command(footer, "Review working changes", () => Compare(false), "batchReview");
        }

        private void DrawRow(Row row)
        {
            var line = Line(content, 33);
            bool open = expanded == row;
            if (open) line.style.backgroundColor = Dark ? new Color(.25f, .30f, .35f) : new Color(.77f, .86f, .95f);
            if (preview)
            {
                if (!row.CanSelect) Space(line, 28);
                else
                {
                    var toggle = Check(line, row.Selected, selected => { row.Select(selected); Render(); });
                    toggle.name = "select-" + row.Table.Path;
                    toggle.showMixedValue = Publish && row.Selected && row.SelectedCount < row.Changes.Count;
                }
            }
            bool expandable = !preview || row.Error != null || row.SyncFirst || row.Conflicts > 0 || row.CanSelect;
            var cells = Line(line, 32, false);
            cells.style.flexGrow = 1; cells.style.flexBasis = 0; cells.style.minWidth = 0;
            var nameCell = Line(cells, 30, false);
            nameCell.style.flexGrow = preview && !Publish ? 3 : 4;
            nameCell.style.flexBasis = 0; nameCell.style.minWidth = 0;
            Space(nameCell, 21);
            Cell(nameCell, row.Table.Path, 1);
            void AddDisclosure()
            {
                var fold = new Button(() => Expand(open ? null : row)) { name = "expand-" + row.Table.Path, tooltip = row.Table.Path };
                fold.style.position = Position.Absolute;
                fold.style.left = fold.style.top = fold.style.right = fold.style.bottom = 0;
                fold.style.backgroundColor = Color.clear;
                fold.style.borderLeftWidth = fold.style.borderTopWidth = fold.style.borderRightWidth = fold.style.borderBottomWidth = 0;
                fold.style.marginLeft = fold.style.marginTop = fold.style.marginRight = fold.style.marginBottom = 0;
                fold.style.justifyContent = Justify.Center;
                fold.style.alignItems = Align.FlexStart;
                fold.RegisterCallback<MouseEnterEvent>(_ => fold.style.backgroundColor = new Color(.5f, .65f, .85f, .1f));
                fold.RegisterCallback<MouseLeaveEvent>(_ => fold.style.backgroundColor = Color.clear);
                var arrow = Plain(open ? "▾" : "▸");
                arrow.pickingMode = PickingMode.Ignore;
                fold.Add(arrow);
                cells.Add(fold);
            }
            if (!preview)
            {
                Cell(cells, row.Keys.ToString(), 1.7f);
                Cell(cells, row.Working?.Target != null ? "Linked" : "Not linked", 3);
                Cell(cells, row.Error != null ? "Check links" : row.ReleaseStatus, 3);
            }
            else
            {
                if (Publish) Cell(cells, Amount(row.Changes.Count), 2.7f);
                else
                {
                    Cell(cells, Amount(row.Changes.Count(d => d.Choice == SheetChoice.Unity)), 2);
                    Cell(cells, Amount(row.Changes.Count(d => d.Choice == SheetChoice.Sheet)), 2);
                }
                string state = row.Error != null ? "Review error" : row.Applied ? Publish ? "Published" : "Synchronized"
                    : row.SyncFirst ? "Sync first" : row.Conflicts > 0 ? Count(row.Conflicts, "conflict")
                    : row.CanSelect ? row.Changes.Count > 0 ? "Ready" : row.Setup.Count > 0 ? "Setup" : "Save baseline"
                    : row.Setup != null ? "Up to date" : Publish ? row.ReleaseStatus : "Not linked";
                var label = Cell(cells, state, Publish ? 3.6f : 2.4f);
                if (row.SyncFirst || row.Error != null || row.Conflicts > 0) label.style.color = Warning;
            }
            if (expandable) AddDisclosure();
            if (!open) return;

            var detail = new VisualElement { name = "batchDetails" };
            detail.style.backgroundColor = Dark ? new Color(.15f, .15f, .15f) : new Color(.95f, .95f, .95f);
            detail.style.paddingTop = detail.style.paddingBottom = 10;
            detail.style.paddingLeft = preview ? 31 : 20; detail.style.paddingRight = 10;
            content.Add(detail);
            if (row.Error != null) detail.Add(Plain(row.Error));
            if (!preview)
            {
                void Link(string label, string url)
                {
                    if (!string.IsNullOrEmpty(url)) detail.Add(Plain(label + "   " + WorksheetAddress.Parse(url).Compact));
                }
                Link("Working", row.Working?.Target?.Url);
                Link("Release", row.Release?.Target?.Url);
                if (row.GameUrl != null && (row.Release?.Target == null || row.GameUrl != PlayerSheetLink.CsvUrl(row.Release.Target.Url)))
                    Link("CSV", row.GameUrl);
                var edit = Command(detail, "Edit links…", () => configure(row.Table), "editSheetLinks");
                edit.style.alignSelf = Align.FlexStart;
            }
            else if (row.SyncFirst) detail.Add(Plain("Review incoming changes in the working worksheet before publishing."));
            else if (row.Error == null) DrawChanges(detail, row);
        }

        private void DrawChanges(VisualElement detail, Row row)
        {
            if (row.Setup.Count <= 3)
            {
                foreach (var step in row.Setup) detail.Add(Plain(step));
            }
            else
            {
                var setup = new Foldout { text = Count(row.Setup.Count, "worksheet setup step"), value = false };
                setup.RegisterValueChangedCallback(e =>
                {
                    if (e.newValue && setup.contentContainer.childCount == 0)
                        setup.Add(Plain(string.Join("\n", row.Setup)));
                });
                detail.Add(setup);
            }
            if (row.Changes.Count == 0 && row.Setup.Count == 0)
                detail.Add(Plain("Both versions match. Save this comparison as the starting point for the next sync."));
            var visible = row.Changes.Skip(page * PageSize).Take(PageSize).ToList();
            foreach (var d in visible.Where(d => d.Conflict))
            {
                var title = Line(detail, 24, false);
                Cell(title, d.Key + " · " + (d.Column ?? "row"), 1).style.unityFontStyleAndWeight = FontStyle.Bold;
                var old = row.Working.Baseline[d.Id];
                Cell(title, "Last sync · " + Value(d.Column == null ? old : old?[d.Column]), 1).style.unityTextAlign = TextAnchor.MiddleRight;
                var versions = Line(detail, 56, false);
                versions.style.alignItems = Align.Stretch;
                void Option(string label, SheetChoice choice, JToken text)
                {
                    var button = new Button(() => { row.Choose(d, choice); Render(); })
                        { text = label + "\n" + Value(text), name = "use" + choice, enableRichText = false };
                    button.style.flexGrow = 1; button.style.flexBasis = 0; button.style.minWidth = 0;
                    button.style.height = StyleKeyword.Auto; button.style.minHeight = 55;
                    button.style.unityTextAlign = TextAnchor.MiddleLeft; button.style.whiteSpace = WhiteSpace.Normal;
                    button.style.paddingLeft = button.style.paddingRight = 9;
                    button.style.backgroundColor = Dark ? new Color(.2f, .2f, .2f) : new Color(.88f, .88f, .88f);
                    button.style.borderTopColor = button.style.borderBottomColor = button.style.borderLeftColor =
                        button.style.borderRightColor = new Color(.5f, .5f, .5f, .5f);
                    button.RegisterCallback<MouseEnterEvent>(_ => button.style.borderTopColor = button.style.borderBottomColor =
                        button.style.borderLeftColor = button.style.borderRightColor = new Color(.32f, .62f, .94f));
                    button.RegisterCallback<MouseLeaveEvent>(_ => button.style.borderTopColor = button.style.borderBottomColor =
                        button.style.borderLeftColor = button.style.borderRightColor = new Color(.5f, .5f, .5f, .5f));
                    if (d.Choice == choice) LocalizationEditorStyle.Badge(button);
                    versions.Add(button);
                }
                Option("Use Unity", SheetChoice.Unity, d.Unity);
                Option("Use Google Sheets", SheetChoice.Sheet, d.Sheet);
            }
            if (visible.Any(d => !d.Conflict))
            {
                var header = Line(detail, 27);
                Cell(header, "Key", 1.28f); Space(header, 44).Add(Plain("Lang"));
                Cell(header, Publish ? "In release" : "Unity", 1);
                Space(header, 26); Cell(header, Publish ? "After publishing" : "Google Sheets", 1);
                foreach (var child in header.Children()) child.style.fontSize = 11;
                foreach (var d in visible.Where(d => !d.Conflict))
                {
                    var line = Line(detail, 30);
                    var key = Line(line, 28, false);
                    key.style.flexGrow = 1.28f; key.style.flexBasis = 0; key.style.minWidth = 0;
                    if (Publish) Check(key, d.Choice == SheetChoice.Unity, value =>
                    {
                        row.Choose(d, value ? SheetChoice.Unity : SheetChoice.Sheet); Render();
                    }).name = "publish-" + d.Key + "-" + d.Column;
                    Cell(key, d.Key, 1);
                    Space(line, 44).Add(Plain(d.Column ?? "Row"));
                    Cell(line, Value(Publish ? d.Sheet : d.Unity), 1);
                    Space(line, 26).Add(Plain(Publish || d.Choice == SheetChoice.Unity ? "→" : "←"));
                    Cell(line, Value(Publish ? d.Unity : d.Sheet), 1);
                }
            }
            if (row.Changes.Count <= PageSize) return;
            var nav = Line(detail, 30, false);
            Cell(nav, $"{page * PageSize + 1}–{page * PageSize + visible.Count} of {row.Changes.Count}", 1);
            Command(nav, "Previous", () => Expand(row, page - 1), "batchPrevious").SetEnabled(page > 0);
            Command(nav, "Next", () => Expand(row, page + 1), "batchNext").SetEnabled((page + 1) * PageSize < row.Changes.Count);
        }

        private static string Value(JToken token) => token is JObject row
            ? string.Join("\n", row.Properties().Select(p => p.Name + "   " + (string)p.Value)) : (string)token ?? "—";

        private static Label Plain(string text) => new(text) { enableRichText = false, style = { whiteSpace = WhiteSpace.Normal } };

        private static Label Cell(VisualElement parent, string text, float weight)
        {
            var label = Plain(text);
            label.style.flexGrow = weight; label.style.flexBasis = 0; label.style.minWidth = 0;
            label.style.marginLeft = label.style.marginRight = 0;
            parent.Add(label); return label;
        }

        private static VisualElement Line(VisualElement parent, int height, bool divider = true)
        {
            var line = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center, minHeight = height } };
            if (divider)
            {
                line.style.borderBottomColor = new Color(.5f, .5f, .5f, .32f);
                line.style.borderBottomWidth = 1;
            }
            parent.Add(line); return line;
        }

        private static VisualElement Space(VisualElement parent, int width)
        {
            var space = new VisualElement { style = { width = width, flexShrink = 0 } };
            parent.Add(space); return space;
        }

        private static Toggle Check(VisualElement parent, bool value, Action<bool> clicked)
        {
            var toggle = new Toggle { value = value };
            toggle.RegisterValueChangedCallback(e => clicked(e.newValue));
            Space(parent, 28).Add(toggle); return toggle;
        }

        private static Button Command(VisualElement parent, string text, Action run, string name, bool primary = false)
        {
            var button = new Button(run) { text = text, name = name };
            button.style.height = 28;
            button.style.paddingLeft = button.style.paddingRight = 9;
            if (primary) LocalizationEditorStyle.Primary(button);
            if (name == "batchReview")
            {
                button.style.backgroundColor = Color.clear;
                button.style.color = Dark ? new Color(.51f, .73f, 1) : new Color(.12f, .32f, .61f);
                button.style.borderTopWidth = button.style.borderBottomWidth = button.style.borderLeftWidth = button.style.borderRightWidth = 0;
                button.style.paddingRight = 0;
            }
            parent.Add(button); return button;
        }
    }
}
