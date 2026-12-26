using System;
using System.Collections.Generic;
using System.Linq;
using SimplyLocalize.Editor.Utilities;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEngine;
using UnityEngine.UIElements;

namespace SimplyLocalize.Integrations.Editor
{
    internal sealed class LocalMigrationWindow : EditorWindow
    {
        [SerializeField] private LocalizationProjectConfig config;
        [SerializeField] private LocalPacking packing = LocalPacking.ByLanguage;
        private readonly Dictionary<string, AddressableAssetGroup> manualTargets = new();
        private Action<Action> run;
        private int previewVersion;

        internal static void Open(LocalizationProjectConfig config, Action<Action> run)
        {
            var window = CreateInstance<LocalMigrationWindow>();
            window.config = config;
            window.run = run;
            window.titleContent = new GUIContent("Local Addressables");
            window.minSize = new Vector2(560, 430);
            window.ShowUtility();
        }

        private void OnDisable() => previewVersion++;

        public async void CreateGUI()
        {
            int version = ++previewVersion;
            rootVisualElement.Clear();
            if (!config) return;
            var modes = new[] { LocalPacking.ByLanguage, LocalPacking.ByLanguageAndSet, LocalPacking.Manual };
            var mode = new DropdownField("Packing", new List<string> { "By language", "By language and set", "Manual" },
                Array.IndexOf(modes, packing)) { name = "localPacking" };
            mode.SetEnabled(false);
            rootVisualElement.Add(mode);
            var body = new ScrollView { style = { flexGrow = 1, paddingLeft = 14, paddingRight = 14, paddingTop = 12 } };
            rootVisualElement.Add(body);
            var refresh = new Button(CreateGUI) { text = "Refresh preview" };
            rootVisualElement.Add(refresh);
            refresh.SetEnabled(false);
            var apply = new Button { text = "Apply local migration", name = "applyLocalMigration" };
            apply.SetEnabled(false);
            rootVisualElement.Add(apply);
            var progress = new Label("Checking groups, dependencies and C# paths…");
            body.Add(progress);
            void Failed(Exception error)
            {
                mode.SetEnabled(false);
                apply.SetEnabled(false);
                rootVisualElement.Insert(rootVisualElement.IndexOf(refresh),
                    new HelpBox(error.Message + " Refresh the preview before retrying.", HelpBoxMessageType.Error));
            }
            try
            {
                var plan = await LocalMigration.PreviewAsync(config, packing);
                if (!this || version != previewVersion || !config) return;
                void ShowPlan()
                {
                    body.Clear();
                    body.scrollOffset = Vector2.zero;
                    AddPreview(body, plan, Failed);
                    apply.SetEnabled(plan.Changes && plan.Errors.Count == 0 && !EditorApplication.isPlayingOrWillChangePlaymode);
                }
                ShowPlan();
                mode.SetEnabled(true);
                mode.RegisterValueChangedCallback(_ =>
                {
                    if (!this || version != previewVersion) return;
                    packing = modes[mode.index];
                    try
                    {
                        plan = plan.WithPacking(packing);
                        ShowPlan();
                    }
                    catch (Exception e) { body.Clear(); Failed(e); }
                });
                apply.clicked += () =>
                {
                    if (version != previewVersion) return;
                    apply.SetEnabled(false);
                    // The settings view catches exceptions. Keep the error visible in this window too.
                    Exception failure = null;
                    void Save()
                    {
                        try { plan.Apply(); }
                        catch (Exception e) { failure = e; throw; }
                    }
                    try
                    {
                        if (run == null) Save();
                        else run(Save);
                    }
                    catch (Exception e) { failure = e; }
                    if (!this || version != previewVersion) return;
                    if (failure == null) Close();
                    else Failed(failure);
                };
            }
            catch (Exception e)
            {
                if (this && version == previewVersion) Failed(e);
            }
            finally
            {
                if (this && version == previewVersion)
                {
                    progress.RemoveFromHierarchy();
                    refresh.SetEnabled(true);
                }
            }
        }

        private void AddPreview(ScrollView body, LocalMigration plan, Action<Exception> failed)
        {
            void Message(string text, HelpBoxMessageType type) => body.Add(new HelpBox(text, type));
            body.Add(Wrapped(packing switch
            {
                LocalPacking.ByLanguage => "Pack tables and font profiles together for each language. Content sets stay separate in the editor.",
                LocalPacking.ByLanguageAndSet => "Pack each language and set separately for independent loading. Font profiles have their own groups.",
                _ => "Choose a local group for each language and set, font profile or shared dependency group. Several destinations can use the same group."
            }));
            var counts = Wrapped("");
            counts.name = "localPackingSummary";
            body.Add(counts);
            var backup = Wrapped("");
            backup.name = "localBackupEstimate";
            if (plan.Changes) body.Add(backup);
            int shared = plan.Items.Count(i => i.Shared);
            void UpdateCounts()
            {
                int created = plan.Choices.Values.Count(g => !g);
                int reused = plan.Choices.Values.Where(g => g).Distinct().Count();
                counts.text = $"New groups · {created}     Reused groups · {reused}     Shared assets · {shared}";
                if (plan.Changes) backup.text = plan.BackupDescription();
            }
            Message("Registered Resources tables and language profiles will move. Existing Addressables entries, startup config and scripts stay in place.", HelpBoxMessageType.Info);
            foreach (var error in plan.Errors) Message(error, HelpBoxMessageType.Error);
            foreach (var warning in plan.Warnings) Message(warning, HelpBoxMessageType.Warning);
            if (plan.PathReview != null) AddPathReview(body, plan.PathReview);
            if (!plan.Changes) Message("No Resources sources to migrate.", HelpBoxMessageType.Info);

            var compatible = plan.Compatible.OrderBy(g => g.Name).ToList();
            var names = compatible.Select(g => g.Name).Prepend("Create separate local group").ToList();
            foreach (var group in plan.Items.GroupBy(i => i.Group))
            {
                var section = new Foldout { text = group.Key, value = true };
                body.Add(section);
                if (plan.Choices.TryGetValue(group.Key, out var target))
                {
                    if (packing == LocalPacking.Manual)
                    {
                        if (manualTargets.TryGetValue(group.Key, out var previous))
                        {
                            if (previous && compatible.Contains(previous))
                            {
                                plan.SelectGroup(group.Key, previous);
                                target = previous;
                            }
                            else
                            {
                                manualTargets.Remove(group.Key);
                                section.Add(new HelpBox("The previous destination is unavailable. Check the new destination.", HelpBoxMessageType.Warning));
                            }
                        }
                        var field = new DropdownField("Destination", names, target ? compatible.IndexOf(target) + 1 : 0);
                        var note = new HelpBox("This group's packing rules apply. Content may share a bundle with unrelated assets.", HelpBoxMessageType.Warning);
                        note.style.display = target ? DisplayStyle.Flex : DisplayStyle.None;
                        field.RegisterValueChangedCallback(_ =>
                        {
                            try
                            {
                                var chosen = field.index == 0 ? null : compatible[field.index - 1];
                                if (field.index > 0 && !chosen) throw new InvalidOperationException("The selected group is unavailable.");
                                plan.SelectGroup(group.Key, chosen);
                                if (chosen) manualTargets[group.Key] = chosen;
                                else manualTargets.Remove(group.Key);
                                note.style.display = chosen ? DisplayStyle.Flex : DisplayStyle.None;
                                UpdateCounts();
                            }
                            catch (Exception e) { failed(e); }
                        });
                        section.Add(field);
                        section.Add(note);
                    }
                    else section.text = target ? "Reuse · " + target.Name : "Create · " + group.Key;
                }
                foreach (var item in group)
                    section.Add(Wrapped((item.Shared ? "Shared · " : "") + item.Path +
                        (item.Existing != null ? "  ·  Keep in " + item.Existing :
                            item.Path == item.Destination ? "  ·  Register in place" : "  →  " + item.Destination)));
            }
            UpdateCounts();
        }

        private void AddPathReview(VisualElement body, ResourcePathReview review)
        {
            if (!string.IsNullOrEmpty(review.Notice)) body.Add(new HelpBox(review.Notice, HelpBoxMessageType.Warning));
            if (review.Hits.Count == 0)
            {
                body.Add(Wrapped("No matching paths found. Check custom loaders and dynamically generated paths separately."));
                return;
            }

            AddGroup("Direct path references", h => h.Confirmed,
                "These calls use paths that will change. Update the scripts before relying on the moved files.", true);
            AddGroup("Possible path matches", h => !h.Confirmed && !h.Unknown,
                "Check which files these expressions select in your loaders and import scripts.", false);
            AddGroup("Unresolved Resources calls", h => h.Unknown,
                "The path depends on runtime values. Check whether these calls can request any files in this preview.", false);

            void AddGroup(string title, Func<ResourcePathReview.Hit, bool> matches, string explanation, bool expanded)
            {
                var hits = review.Hits.Where(matches).ToArray();
                if (hits.Length == 0) return;
                var group = new Foldout { text = title + " (" + hits.Length + ")", value = expanded };
                body.Add(group);
                void Populate()
                {
                    group.Add(Wrapped(explanation));
                    foreach (var hit in hits) AddHit(group, hit);
                }
                if (expanded) Populate();
                else group.RegisterValueChangedCallback(e =>
                {
                    if (e.newValue && group.contentContainer.childCount == 0) Populate();
                });
            }
        }

        private void AddHit(VisualElement group, ResourcePathReview.Hit hit)
        {
            group.Add(new Button(() =>
            {
                var script = AssetDatabase.LoadAssetAtPath<MonoScript>(hit.File);
                if (script) AssetDatabase.OpenAsset(script, hit.Line);
                else ShowNotification(new GUIContent("Script unavailable. Refresh the preview."));
            })
            {
                text = "Open " + hit.File + ":" + hit.Line, enableRichText = false,
                style = { marginTop = 8, unityTextAlign = TextAnchor.MiddleLeft, whiteSpace = WhiteSpace.Normal }
            });
            group.Add(Wrapped(string.IsNullOrEmpty(hit.Code) ? hit.Method : hit.Code));
            if (!string.IsNullOrEmpty(hit.Pattern)) group.Add(Wrapped("Path · " + hit.Pattern));
            if (hit.Paths == null || hit.Paths.Length == 0) return;
            if (hit.Paths.Length == 1) group.Add(AssetLink(hit.Paths[0]));
            else
            {
                var assets = new Foldout { text = "Matching assets (" + hit.Paths.Length + ")", value = false };
                assets.RegisterValueChangedCallback(e =>
                {
                    if (e.newValue && assets.contentContainer.childCount == 0)
                        foreach (string path in hit.Paths) assets.Add(AssetLink(path));
                });
                group.Add(assets);
            }
        }

        private static Label Wrapped(string text) => new(text)
            { enableRichText = false, style = { whiteSpace = WhiteSpace.Normal, marginBottom = 3 } };

        private Button AssetLink(string path)
        {
            return new Button(() =>
            {
                var asset = AssetDatabase.LoadMainAssetAtPath(path);
                if (asset) EditorGUIUtility.PingObject(asset);
                else ShowNotification(new GUIContent("Asset unavailable. Refresh the preview."));
            })
            {
                text = "Locate " + path, enableRichText = false,
                style = { unityTextAlign = TextAnchor.MiddleLeft, whiteSpace = WhiteSpace.Normal }
            };
        }
    }
}
