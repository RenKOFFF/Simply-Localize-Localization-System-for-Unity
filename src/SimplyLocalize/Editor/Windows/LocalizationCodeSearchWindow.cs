using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SimplyLocalize.Editor.Utilities;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEngine;
using UnityEngine.UIElements;

namespace SimplyLocalize.Editor.Windows
{
    internal sealed class LocalizationCodeSearchWindow : EditorWindow
    {
        [SerializeField] private LocalizationProjectConfig config;
        [SerializeField] private string entryId;
        private CancellationTokenSource pending;
        private Label status;
        private TextField methods;
        private ListView results;
        private List<LocalizationCodeScan.Hit> hits;
        private Button scan;

        internal static void Open(LocalizationProjectConfig project, string entry = null)
        {
            var window = GetWindow<LocalizationCodeSearchWindow>();
            window.titleContent = new GUIContent("C# key references");
            window.config = project;
            window.entryId = entry;
            window.CreateGUI();
            window.Run();
        }

        // Use the saved spelling even while a proposed rename is still a draft.
        internal static void AttachToKey(TextField field, VisualElement details, LocalizationProjectConfig project,
            string entry, string savedKey)
        {
            void Find() => Open(project, entry);
            field.AddManipulator(new ContextualMenuManipulator(e =>
                e.menu.AppendAction("Find usages in C#", _ => Find())));
            var find = new Button(Find) { text = "Find usages in C#", name = "findCodeUsages",
                tooltip = "Search scripts for the saved key: " + savedKey };
            void Show(string value) => find.style.display = value == savedKey ? DisplayStyle.None : DisplayStyle.Flex;
            Show(field.value);
            field.RegisterValueChangedCallback(e => Show(e.newValue));
            details.Add(find);
        }

        public void CreateGUI()
        {
            if (rootVisualElement.childCount != 0) return;
            var root = rootVisualElement;
            root.style.paddingLeft = root.style.paddingRight = 10;
            root.style.paddingTop = 8;
            var options = new Foldout { text = "Custom lookup methods", value = false };
            methods = new TextField("Methods") { multiline = true, value = LocalizationCodeSearchSettings.instance.Methods,
                tooltip = "One method per line, for example GameText.Get. The first argument supplies the key." };
            options.Add(methods);
            options.Add(new Label("One method per line, e.g. GameText.Get. Scan to save for this project."));
            root.Add(options);
            scan = new Button(Run) { name = "scanScripts", text = "Scan game scripts" };
            root.Add(scan);
            status = new Label("Ready") { enableRichText = false, style = { whiteSpace = WhiteSpace.Normal } };
            root.Add(status);
            results = new ListView { fixedItemHeight = 48, selectionType = SelectionType.None,
                makeItem = () =>
                {
                    var row = new Button { style = { alignItems = Align.FlexStart } };
                    row.Add(new Label { name = "key", enableRichText = false });
                    row.Add(new Label { name = "location", enableRichText = false, style = { opacity = 0.8f } });
                    row.clicked += () =>
                    {
                        if (!(row.userData is LocalizationCodeScan.Hit hit)) return;
                        var script = AssetDatabase.LoadAssetAtPath<MonoScript>(hit.File);
                        if (script != null) AssetDatabase.OpenAsset(script, hit.Line);
                        else status.text = "This script moved or was deleted. Scan again.";
                    };
                    return row;
                },
                bindItem = (row, i) =>
                {
                    var hit = hits[i];
                    row.userData = hit;
                    row.Q<Label>("key").text = hit.State switch
                    {
                        LocalizationCodeScan.Status.ReadError => "Could not read script: " + hit.Key,
                        LocalizationCodeScan.Status.Dynamic => "Computed at runtime",
                        LocalizationCodeScan.Status.Missing => "Key unavailable to " + hit.Method + ": " + hit.Key,
                        _ => hit.Key
                    };
                    row.Q<Label>("location").text = hit.File + (hit.Line > 0 ? ":" + hit.Line + "  " + hit.Method : "");
                    row.SetEnabled(hit.Line > 0);
                }
            };
            results.style.flexGrow = 1;
            root.Add(results);
        }

        private async void Run()
        {
            pending?.Cancel();
            using var request = new CancellationTokenSource();
            pending = request;
            try
            {
                hits = new List<LocalizationCodeScan.Hit>();
                results.itemsSource = hits;
                results.Rebuild();
                if (config == null) { status.text = "Open this check from a localization project."; return; }
                var wrappers = LocalizationCodeSearchSettings.Parse(methods.value);
                var catalog = new LocalizationCodeScan.Catalog(config);
                var entry = string.IsNullOrEmpty(entryId) ? null : config.Sets.SelectMany(s => s.Entries).FirstOrDefault(e => e.Id == entryId);
                if (!string.IsNullOrEmpty(entryId) && entry == null) { status.text = "This entry no longer exists."; return; }
                var set = entry == null ? null : config.Sets.First(s => s.Entries.Any(e => e.Id == entryId)).Id;
                string key = entry?.Key;
                var kind = entry?.Kind;
                var paths = CompilationPipeline.GetAssemblies(AssembliesType.PlayerWithoutTestAssemblies)
                    .SelectMany(a => a.sourceFiles).Select(p => p.Replace('\\', '/'))
                    .Select(p => Path.IsPathRooted(p) ? FileUtil.GetProjectRelativePath(p) : p)
                    .Where(p => !string.IsNullOrEmpty(p) && p.StartsWith("Assets/", StringComparison.Ordinal) && p.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                    .Distinct(StringComparer.Ordinal).OrderBy(p => p, StringComparer.Ordinal).ToArray();
                LocalizationCodeSearchSettings.instance.Store(wrappers);
                status.text = "Scanning " + paths.Length + " game scripts…";
                scan.SetEnabled(false);
                var report = await Task.Run(() => LocalizationCodeScan.Run(paths, catalog, wrappers, key, set, kind, request.Token), request.Token);
                if (request.IsCancellationRequested) return;
                int errors = report.Hits.Count(h => h.State == LocalizationCodeScan.Status.ReadError);
                string counts = key == null ? report.Hits.Count(h => h.State == LocalizationCodeScan.Status.Missing) + " unavailable key references"
                    : (report.Hits.Count - errors) + " possible usages of “" + key + "”";
                status.text = counts + " · " + report.Dynamic + " computed · " + report.Files + " scripts read" +
                    (errors > 0 ? " · " + errors + " unreadable" : "");
                hits = report.Hits.OrderByDescending(h => h.State == LocalizationCodeScan.Status.ReadError)
                    .ThenBy(h => h.State == LocalizationCodeScan.Status.Dynamic)
                    .ThenBy(h => h.File, StringComparer.Ordinal).ThenBy(h => h.Line).ToList();
                results.itemsSource = hits;
                results.Rebuild();
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { }
            catch (Exception failure) { if (!request.IsCancellationRequested) status.text = failure.Message; }
            finally
            {
                if (ReferenceEquals(pending, request)) { pending = null; scan.SetEnabled(true); }
            }
        }

        private void OnDisable() { pending?.Cancel(); pending = null; }
    }

}
