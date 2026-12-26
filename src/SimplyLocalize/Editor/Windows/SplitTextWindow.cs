using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using SimplyLocalize.Editor.Data;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace SimplyLocalize.Editor.Windows
{
    internal sealed class SplitTextWindow : EditorWindow
    {
        [SerializeField] private LocalizationProjectConfig config;
        [SerializeField] private string from, to;
        private readonly HashSet<string> selection = new();
        private readonly Dictionary<string, string> destinations = new();
        private TextSetSplit preview;
        private CancellationTokenSource pending;
        private Action<Action> run;

        internal static void Open(LocalizationProjectConfig config, string from, Action<Action> run)
        {
            var window = CreateInstance<SplitTextWindow>();
            window.config = config;
            window.from = from;
            window.run = run;
            window.titleContent = new GUIContent("Split text entries");
            window.minSize = new Vector2(560, 480);
            window.ShowUtility();
        }

        private void OnDisable() => ClearPreview();
        private void ClearPreview()
        {
            var request = pending;
            pending = null;
            request?.Cancel();
            preview?.Dispose();
            preview = null;
        }
        public void CreateGUI()
        {
            ClearPreview();
            var root = rootVisualElement;
            root.Clear();
            if (!config) return;
            var source = config.Sets.FirstOrDefault(s => s.Id == from);
            var targets = config.Sets.Where(s => s.Id != from).ToList();
            if (source == null || targets.Count == 0)
            {
                root.Add(new HelpBox("Create a second content set in Settings, connect it to the same channels and add its text tables.", HelpBoxMessageType.Info));
                return;
            }
            var target = targets.FirstOrDefault(s => s.Id == to) ?? targets.First();
            to = target.Id;
            string Name(string id) => targets.Single(s => s.Id == id).Name;
            var next = new DropdownField("Move from " + source.Name + " to", targets.Select(s => s.Id).ToList(), to, Name, Name);
            next.RegisterValueChangedCallback(e => { to = e.newValue; destinations.Clear(); CreateGUI(); });
            root.Add(next);
            var missing = new List<string>();
            foreach (var binding in source.Sources.Where(l => l.Sources.Any(s => s.Kind == LocalizationSourceKind.TextTable)))
            {
                string code = binding.Language;
                var options = target.Sources.SingleOrDefault(l => l.Language == code)?.Sources
                    .Where(s => s.Kind == LocalizationSourceKind.TextTable).Select(s => s.Address).ToList() ?? new List<string>();
                if (options.Count == 0) missing.Add(code);
                if (options.Count < 2) continue;
                if (!destinations.TryGetValue(code, out string address) || !options.Contains(address)) destinations[code] = options[0];
                var field = new DropdownField(code, options, destinations[code]);
                field.RegisterValueChangedCallback(e => destinations[code] = e.newValue);
                root.Add(field);
            }
            if (missing.Count > 0)
            {
                root.Add(new HelpBox("Missing destination tables for " + string.Join(", ", missing) +
                    ". You can create empty JSON files in Resources, then migrate them from Settings before splitting.", HelpBoxMessageType.Info));
                root.Add(new Button(() =>
                {
                    if (!EditorUtility.DisplayDialog("Create empty Resources tables?", string.Join("\n", missing.Select(PathFor)), "Create", "Cancel")) return;
                    void Create()
                    {
                        using var edit = new LocalizationProjectEdit(config, to);
                        foreach (var code in missing) edit.CreateTextSource(to, code, PathFor(code));
                        LocalizationProjectUndo.Record(edit.Commit(), "Create destination tables");
                    }
                    if (run != null) run(Create); else Create();
                    CreateGUI();
                }) { text = "Review empty tables…" });
                string PathFor(string code) => "Assets/SimplyLocalize/Resources/Sets/" + code + "/" + to + ".json";
            }
            var filter = new TextField("Key contains");
            root.Add(filter);
            var matches = source.Entries.Where(e => e.Kind == LocalizationEntryKind.Text).OrderBy(e => e.Key).ToList();
            selection.IntersectWith(matches.Select(e => e.Id));
            var visible = matches.ToList();
            var review = new Button(() => Review()) { name = "previewSplit" };
            var list = new ListView(visible, 24, () =>
            {
                var toggle = new Toggle();
                toggle.RegisterValueChangedCallback(e =>
                {
                    if (e.newValue) selection.Add((string)toggle.userData); else selection.Remove((string)toggle.userData);
                    UpdateCount();
                });
                return toggle;
            }, (element, i) =>
            {
                var toggle = (Toggle)element;
                var entry = visible[i];
                toggle.userData = entry.Id;
                toggle.text = entry.Key;
                toggle.SetValueWithoutNotify(selection.Contains(entry.Id));
            }) { selectionType = SelectionType.None, style = { flexGrow = 1 } };
            void UpdateCount()
            {
                review.text = "Review " + selection.Count + " selected keys";
                review.SetEnabled(selection.Count > 0 && missing.Count == 0);
            }
            filter.RegisterValueChangedCallback(e =>
            {
                visible.Clear();
                visible.AddRange(matches.Where(m => m.Key.IndexOf(e.newValue, StringComparison.OrdinalIgnoreCase) >= 0));
                list.Rebuild();
            });
            root.Add(new Button(() => { selection.UnionWith(visible.Select(e => e.Id)); list.Rebuild(); UpdateCount(); }) { text = "Select all matches" });
            root.Add(new Button(() => { selection.Clear(); list.Rebuild(); UpdateCount(); }) { text = "Clear selection" });
            root.Add(list);
            root.Add(review);
            UpdateCount();
        }

        private async void Review()
        {
            ClearPreview();
            using var request = new CancellationTokenSource();
            pending = request;
            var root = rootVisualElement;
            root.Clear();
            var back = new Button(CreateGUI) { text = "Cancel", name = "cancelSplit" };
            root.Add(back);
            var rescan = new Button(Review) { text = "Rescan", name = "rescanSplit" };
            rescan.SetEnabled(false);
            root.Add(rescan);
            var status = new Label("Preparing preview…") { name = "splitProgress", style = { whiteSpace = WhiteSpace.Normal } };
            root.Add(status);
            var body = new ScrollView { style = { flexGrow = 1 } };
            root.Add(body);
            void Note(string line) => body.Add(new Label(line) { style = { whiteSpace = WhiteSpace.Normal, marginBottom = 5 } });
            try
            {
                preview = new TextSetSplit(config, from, to, selection, destinations, deferReview: true);
                await preview.ReviewAsync(request.Token, ProgressFor(request, status));
                if (pending != request) return;
                var estimate = new Label(preview.BackupDescription) { name = "splitBackup", style = { whiteSpace = WhiteSpace.Normal } };
                foreach (var note in preview.Notes) Note(note);
                var keys = new Foldout { text = "Keys (" + selection.Count + ")", value = false };
                foreach (var entry in config.Sets.Single(s => s.Id == from).Entries.Where(e => selection.Contains(e.Id))) keys.Add(new Label(entry.Key));
                body.Add(keys);
                Note("Optional C# changes · " + preview.Code.Suggestions.Count);
                foreach (var change in preview.Code.Suggestions)
                {
                    var toggle = new Toggle { text = "Edit " + change.file + ":" + change.line };
                    toggle.RegisterValueChangedCallback(e =>
                    {
                        change.selected = e.newValue;
                        estimate.text = preview.BackupDescription;
                    });
                    body.Add(toggle);
                    Note("−  " + change.before + "\n+  " + change.after);
                    body.Add(OpenLine(change.file, change.line));
                }
                Note("Manual checks · " + preview.Code.Manual.Count + " calls or literals · " + preview.Bindings.Count + " serialized references");
                foreach (var hit in preview.Code.Manual)
                    body.Add(OpenLine(hit.File, hit.Line, hit.Method + "  " + (hit.Key ?? "(dynamic)")));
                foreach (var binding in preview.Bindings) Note(binding);
                root.Add(estimate);
                var confirm = new Toggle { text = "I reviewed unresolved calls, loading and bindings. Apply only checked script edits." };
                root.Add(confirm);
                var apply = new Button { text = "Move translations and apply selected edits", name = "applySplit" };
                apply.clicked += async () =>
                {
                    if (pending != null) return;
                    using var saving = new CancellationTokenSource();
                    pending = saving;
                    body.SetEnabled(false);
                    confirm.SetEnabled(false);
                    apply.SetEnabled(false);
                    rescan.SetEnabled(false);
                    back.text = "Cancel";
                    status.text = "Verifying the preview…";
                    try
                    {
                        bool done = await preview.ApplyAsync(saving.Token, ProgressFor(saving, status), run);
                        if (pending != saving) return;
                        if (done) { Close(); return; }
                        status.text = "Could not apply the split. Check Settings and rescan.";
                    }
                    catch (Exception failure) { if (pending == saving) status.text = failure.Message; }
                    finally
                    {
                        if (pending == saving)
                        {
                            pending = null;
                            back.text = "Back to selection";
                            rescan.SetEnabled(true);
                        }
                    }
                };
                apply.SetEnabled(false);
                confirm.RegisterValueChangedCallback(e => apply.SetEnabled(e.newValue));
                root.Add(apply);
            }
            catch (Exception failure)
            {
                if (pending != request) return;
                preview?.Dispose();
                preview = null;
                body.Add(new HelpBox(failure.Message, HelpBoxMessageType.Error));
            }
            finally
            {
                if (pending == request)
                {
                    pending = null;
                    status.text = "";
                    back.text = "Back to selection";
                    rescan.SetEnabled(true);
                }
            }
        }

        private IProgress<string> ProgressFor(CancellationTokenSource request, Label status) =>
            new Progress<string>(message => { if (pending == request) status.text = message; });

        private static Button OpenLine(string file, int line, string prefix = "Open") =>
            new(() => AssetDatabase.OpenAsset(AssetDatabase.LoadMainAssetAtPath(file), line)) { text = prefix + " · " + file + ":" + line };
    }
}
