using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SimplyLocalize.Editor.Utilities;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace SimplyLocalize.Editor.Windows
{
    internal sealed class LocalizationCodeSearchView : VisualElement
    {
        private const int ResultHeight = 27;
        private static readonly List<string> Filters = new() { "All calls", "Unavailable keys", "Dynamic calls" };
        private readonly bool embedded;
        private readonly CodeScanSession session;
        private bool automaticFilter;
        private string exactKey;
        private readonly ToolbarSearchField query;
        private readonly DropdownField filter;
        private readonly Label status;
        private readonly VisualElement headers;
        private readonly TextField methods;
        private readonly ListView results;
        private readonly Button scan;
        private readonly List<LocalizationCodeScan.Hit> visible = new();

        internal static void AddKeyRow(VisualElement details, TextField key, LocalizationProjectConfig project,
            string entry, string savedKey)
        {
            void Find() => LocalizationEditorWindow.ShowCodeUsages(project, entry);
            key.AddManipulator(new ContextualMenuManipulator(e =>
            {
                e.menu.AppendAction("Find usages in C#", _ => Find());
                e.menu.AppendAction("Copy entry ID", _ => EditorGUIUtility.systemCopyBuffer = entry);
            }));
            details.Add(key);
            var find = new Button(Find) { text = "Find usages in C#", name = "findCodeUsages",
                tooltip = "Filter C# usages by the saved key: " + savedKey, style = { alignSelf = Align.FlexEnd } };
            details.Add(find);
            void ShowAction(string spelling) => find.style.display = spelling == savedKey ? DisplayStyle.None : DisplayStyle.Flex;
            ShowAction(key.value);
            key.RegisterValueChangedCallback(e => ShowAction(e.newValue));
        }

        internal LocalizationCodeSearchView(CodeScanSession session, Action back = null)
        {
            this.session = session;
            embedded = back == null;
            automaticFilter = embedded;
            LanguagePickerStyle.Card(this);
            style.marginBottom = 12;
            if (!embedded) style.marginLeft = style.marginRight = 16;
            name = embedded ? "coverageCodeChecks" : "codeReferences";
            style.flexGrow = embedded ? 0 : 1;
            style.minHeight = 0;
            style.display = embedded ? DisplayStyle.Flex : DisplayStyle.None;

            var title = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center, flexShrink = 0 } };
            if (!embedded) title.Add(new Button(back) { name = "closeCodeReferences", text = "Back to editor", style = { marginRight = 12 } });
            var heading = LanguagePickerStyle.Heading(embedded ? "C# key checks" : "C# Usages");
            heading.style.flexGrow = 1;
            title.Add(heading);
            scan = new Button(() => session.Run(methods?.value)) { name = embedded ? "checkCodeKeys" : "scanScripts",
                text = "Rescan", tooltip = "Read the game scripts again for the current build target.",
                style = { minWidth = 90, height = 24 } };
            title.Add(scan);
            Add(title);

            var toolbar = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center,
                flexShrink = 0, marginTop = 10, marginBottom = 4 } };
            var hint = new Label("Key, method or file") { style = { marginRight = 6 } };
            toolbar.Add(hint);
            query = new ToolbarSearchField { name = "codeQuery", tooltip = "Search calls by key, method or file",
                style = { flexGrow = 1, minWidth = 0, width = StyleKeyword.Auto } };
            query.RegisterValueChangedCallback(_ => { exactKey = null; UpdateResults(); });
            toolbar.Add(query);
            filter = new DropdownField(Filters, 0) { name = "codeFilter", style = { width = 150, marginLeft = 10 },
                tooltip = "Unavailable keys are literal keys missing from the lookup set or of the wrong type. Dynamic calls cannot be verified." };
            filter.RegisterValueChangedCallback(_ => { automaticFilter = false; UpdateResults(); });
            toolbar.Add(filter);
            Add(toolbar);
            RegisterCallback<KeyDownEvent>(e =>
            {
                if (e.keyCode != KeyCode.F || !(e.ctrlKey || e.commandKey)) return;
                query.Focus();
                e.StopPropagation();
            });

            status = new Label { name = "codeScanStatus", enableRichText = false,
                style = { whiteSpace = WhiteSpace.Normal, marginLeft = 2, marginTop = 4, marginBottom = 10, flexShrink = 0 } };
            Add(status);
            headers = new Toolbar();
            headers.Add(new Label("Key") { style = { flexBasis = Length.Percent(55), flexShrink = 0, paddingLeft = 8 } });
            headers.Add(new Label("Call site") { style = { paddingLeft = 8 } });
            Add(headers);

            results = new ListView(visible, ResultHeight, MakeResult, BindResult)
            {
                name = "codeScanResults", selectionType = SelectionType.None, showAlternatingRowBackgrounds = AlternatingRowBackground.ContentOnly,
                style = { flexGrow = 1, minHeight = 0 }
            };
            Add(results);

            RegisterCallback<AttachToPanelEvent>(_ =>
            {
                session.Changed += Refresh;
                if (embedded) session.EnsureCurrent();
                Refresh();
            });
            RegisterCallback<DetachFromPanelEvent>(_ => session.Changed -= Refresh);
            if (embedded) return;
            var options = new Foldout { text = "Custom lookup methods", value = false,
                style = { marginLeft = 10, marginRight = 10, marginTop = 5, marginBottom = 5, flexShrink = 0 } };
            methods = new TextField { multiline = true, name = "codeLookupMethods", style = { minHeight = 38, maxHeight = 76 },
                tooltip = "One method per line. Use GameText.Get for the first argument or Bind:2 for the second." };
            methods.SetValueWithoutNotify(LocalizationCodeSearchSettings.instance.Methods);
            options.Add(methods);
            Add(options);
        }

        internal void Show(string key)
        {
            exactKey = key;
            query.SetValueWithoutNotify(key ?? "");
            filter.SetValueWithoutNotify(Filters[0]);
            session.EnsureCurrent();
            Refresh();
        }

        private void Refresh()
        {
            if (!embedded && style.display.value == DisplayStyle.None) return;
            scan.SetEnabled(!session.Busy);
            if (automaticFilter && session.Report != null && !session.Busy)
            {
                filter.SetValueWithoutNotify(Filters[session.Report.Missing > 0 ? 1 : 0]);
            }
            UpdateResults();
        }

        private VisualElement MakeResult()
        {
            var row = new Button { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center,
                marginTop = 0, marginBottom = 0, marginLeft = 0, marginRight = 0, paddingLeft = 8,
                borderTopWidth = 0, borderRightWidth = 0, borderBottomWidth = 0, borderLeftWidth = 0,
                backgroundColor = Color.clear } };
            var key = new Label { name = "key", enableRichText = false, style = { flexBasis = Length.Percent(55), flexShrink = 0 } };
            var site = new Label { name = "site", enableRichText = false, style = { flexGrow = 1, minWidth = 0, paddingLeft = 8 } };
            foreach (var column in new[] { key, site })
            {
                column.style.overflow = Overflow.Hidden;
                column.style.textOverflow = TextOverflow.Ellipsis;
                column.style.whiteSpace = WhiteSpace.NoWrap;
                column.style.unityTextAlign = TextAnchor.MiddleLeft;
                row.Add(column);
            }
            row.RegisterCallback<MouseEnterEvent>(_ => row.style.backgroundColor = new Color(0.25f, 0.5f, 0.8f, 0.22f));
            row.RegisterCallback<MouseLeaveEvent>(_ => row.style.backgroundColor = Color.clear);
            row.clicked += () =>
            {
                if (!(row.userData is LocalizationCodeScan.Hit hit)) return;
                var script = AssetDatabase.LoadAssetAtPath<MonoScript>(hit.File);
                if (script != null) AssetDatabase.OpenAsset(script, hit.Line);
                else status.text = "This script moved or was deleted. Rescan to update the results.";
            };
            return row;
        }

        private void BindResult(VisualElement row, int i)
        {
            var hit = visible[i];
            row.userData = hit;
            row.tooltip = hit.Line > 0 ? hit.File + ":" + hit.Line : hit.Key;
            row.Q<Label>("key").text = hit.State switch
            {
                LocalizationCodeScan.Status.ReadError => "Could not read script",
                LocalizationCodeScan.Status.Dynamic => "Computed at runtime",
                LocalizationCodeScan.Status.Missing => hit.Key + "  ·  unavailable",
                _ => hit.Key
            };
            row.Q<Label>("site").text = Path.GetFileName(hit.File) +
                (hit.Line > 0 ? ":" + hit.Line + "  ·  " + hit.Method : "");
            row.SetEnabled(hit.Line > 0);
        }

        private void UpdateResults()
        {
            var report = session.Report;
            visible.Clear();
            status.text = "";
            if (report != null)
            {
                string term = (query.value ?? "").Trim();
                int filterIndex = filter.index;
                foreach (var hit in report.Hits)
                {
                    if (filterIndex == 1 && hit.State != LocalizationCodeScan.Status.Missing) continue;
                    if (filterIndex == 2 && hit.State != LocalizationCodeScan.Status.Dynamic) continue;
                    if (exactKey != null ? hit.Key != exactKey :
                        term.Length > 0 && !Contains(hit.Key, term) && !Contains(hit.Method, term) && !Contains(hit.File, term)) continue;
                    visible.Add(hit);
                }
                int unreadable = report.Hits.Count - report.Calls;
                int calls = visible.Count(h => h.State != LocalizationCodeScan.Status.ReadError);
                string count = calls == report.Calls ? calls.ToString() : calls + " of " + report.Calls;
                status.text = (exactKey != null ? "Exact key · " : "") + count + " calls · " + report.Files + " scripts read" +
                    " · " + report.Missing + " unavailable · " + report.Dynamic + " dynamic" +
                    (unreadable > 0 ? " · " + unreadable + " unreadable" : "") +
                    (session.Stale ? " · Results may be outdated. Rescan to update." : "");
            }
            if (session.Message != null) status.text = session.Message;
            headers.style.display = results.style.display = visible.Count == 0 ? DisplayStyle.None : DisplayStyle.Flex;
            if (embedded) results.style.height = Math.Min(8, visible.Count) * ResultHeight;
            results.RefreshItems();
            if (visible.Count > 0 && results.panel != null) results.ScrollToItem(0);
        }

        private static bool Contains(string value, string term) => value?.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0;

    }

    // One snapshot and one in-flight scan per editor window. Filters belong to each view.
    internal sealed class CodeScanSession
    {
        private readonly LocalizationProjectConfig config;
        private CancellationTokenSource pending;
        private string savedMethods;
        private bool stale;
        internal LocalizationCodeScan.Report Report { get; private set; }
        internal string Message { get; private set; }
        internal bool Busy => pending != null;
        internal bool Stale => stale || savedMethods != LocalizationCodeSearchSettings.instance.Methods;
        internal event Action Changed;

        internal CodeScanSession(LocalizationProjectConfig project) => config = project;

        internal void EnsureCurrent()
        {
            if (Stale || (!Busy && Report == null)) Run();
        }

        internal void Invalidate()
        {
            if (stale) return;
            stale = true;
            Changed?.Invoke();
        }

        internal void Cancel()
        {
            if (pending == null) return;
            pending.Cancel();
            pending = null;
            stale = true;
            Message = null;
        }

        internal async void Run(string methods = null)
        {
            Cancel();
            using var request = new CancellationTokenSource();
            pending = request;
            try
            {
                if (config == null) return;
                var settings = LocalizationCodeSearchSettings.instance;
                var wrappers = LocalizationCodeSearchSettings.Parse(methods ?? settings.Methods);
                var catalog = new LocalizationCodeScan.Catalog(config);
                var paths = CompilationPipeline.GetAssemblies(AssembliesType.PlayerWithoutTestAssemblies)
                    .SelectMany(a => a.sourceFiles).Select(p => p.Replace('\\', '/'))
                    .Select(p => Path.IsPathRooted(p) ? FileUtil.GetProjectRelativePath(p) : p)
                    .Where(p => !string.IsNullOrEmpty(p) && p.StartsWith("Assets/", StringComparison.Ordinal) && p.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                    .Distinct(StringComparer.Ordinal).ToArray();
                if (methods != null) settings.Store(wrappers);
                savedMethods = settings.Methods;
                stale = false;
                Message = "Scanning " + paths.Length + " game scripts…";
                Changed?.Invoke();
                var scanned = await Task.Run(() =>
                {
                    var found = LocalizationCodeScan.Run(paths, catalog, wrappers, request.Token);
                    found.Hits.Sort((a, b) =>
                    {
                        int literal = (a.State == LocalizationCodeScan.Status.Dynamic || a.State == LocalizationCodeScan.Status.ReadError)
                            .CompareTo(b.State == LocalizationCodeScan.Status.Dynamic || b.State == LocalizationCodeScan.Status.ReadError);
                        if (literal != 0) return literal;
                        int key = StringComparer.OrdinalIgnoreCase.Compare(a.Key, b.Key);
                        if (key != 0) return key;
                        int file = StringComparer.Ordinal.Compare(a.File, b.File);
                        return file != 0 ? file : a.Line.CompareTo(b.Line);
                    });
                    return found;
                }, request.Token);
                if (request.IsCancellationRequested) return;
                Report = scanned;
                Message = null;
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { }
            catch (Exception failure) { if (!request.IsCancellationRequested) { stale = true; Message = failure.Message; } }
            finally
            {
                if (ReferenceEquals(pending, request)) { pending = null; Changed?.Invoke(); }
            }
        }
    }
}
