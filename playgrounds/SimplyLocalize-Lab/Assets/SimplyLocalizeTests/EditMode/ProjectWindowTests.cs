using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine.TestTools;
using SimplyLocalize.Editor;
using SimplyLocalize.Editor.Data;
using SimplyLocalize.Editor.Utilities;
using SimplyLocalize.Editor.Windows;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using Text = UnityEngine.UI.Text;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace SimplyLocalize.Tests
{
    public class ProjectWindowTests
    {
        private string root, entry, voice, source;
        private LocalizationProjectConfig config;
        private LocalizationEditorWindow window;
        private GameObject label;
        private HashSet<int> previousUndo;
        private ProjectNotesTestScope notes;
        private string[] selection;
        private static readonly string[] SelectionKeys = { "SimplyLocalize.ProjectEditor.Config", "SimplyLocalize.ProjectEditor.Channel", "SimplyLocalize.ProjectEditor.Set" };
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        [SetUp] public void Setup()
        {
            selection = SelectionKeys.Select(k => SessionState.GetString(k, "")).ToArray();
            root = "Assets/SimplyLocalizeWindow_" + Guid.NewGuid().ToString("N"); Directory.CreateDirectory(root); AssetDatabase.Refresh();
            config = LocalizationProjectAuthoring.Create(new[] { "en", "ru" }, "en", "en", root + "/Project.asset", false);
            notes = new ProjectNotesTestScope(config); entry = config.Sets[0].AddEntry("hello").Id;
            var channel = config.AddChannel("Voice", new[] { "en", "ru" }); channel.Mode = LocalizationChannelMode.Independent; channel.IncludeSet(config.Sets[0].Id, true); voice = channel.Id;
            SaveConfig(); source = root + "/Resources/SimplyLocalize/Translations/en/Common.json";
            File.WriteAllText(source, "{\"translations\":{\"hello\":\"Hello\"}}");
            previousUndo = Resources.FindObjectsOfTypeAll<LocalizationProjectUndo>().Select(r => r.GetInstanceID()).ToHashSet();
            window = ScriptableObject.CreateInstance<LocalizationEditorWindow>(); window.ShowUtility(); window.TrySelectConfig(config);
            Answer(1);
        }
        [TearDown] public void Cleanup()
        {
            if (window != null) { window.DiscardChanges(); window.Close(); }
            if (label != null) Object.DestroyImmediate(label);
            foreach (var record in Resources.FindObjectsOfTypeAll<LocalizationProjectUndo>().Where(r => !previousUndo.Contains(r.GetInstanceID()))) record.Dispose();
            notes?.Dispose(); AssetDatabase.DeleteAsset(root);
            for (int i = 0; i < SelectionKeys.Length; i++) SessionState.SetString(SelectionKeys[i], selection[i]);
            EditorProjectSelection.Invalidate();
        }
        private void SaveConfig() { EditorUtility.SetDirty(config); AssetDatabase.SaveAssetIfDirty(config); }
        private void Answer(int value) => typeof(LocalizationEditorWindow).GetField("ConfirmNavigation", Private).SetValue(window, (Func<string, int>)(_ => value));
        private void Invoke(string method) => typeof(LocalizationEditorWindow).GetMethod(method, Private).Invoke(window, null);
        private T View<T>() where T : VisualElement => window.rootVisualElement.Q<T>();
        private T Field<T>(string name) where T : VisualElement => window.rootVisualElement.Q<T>(name);
        private void Draft()
        {
            window.ShowTab(0); View<ProjectTranslationsView>().SelectEntry(entry); Field<TextField>("translation_en").value = "Draft";
            Assert.That(window.hasUnsavedChanges, Is.True);
        }
        private void RebuildAfterReload()
        {
            // Integration of lifecycle hooks. The separate probe verifies actual Unity domain serialization.
            Invoke("BeforeReload"); Invoke("OnDisable"); Invoke("OnEnable");
        }
        private void Click(string name)
        {
            var button = Field<Button>(name); Assert.That(button, Is.Not.Null, name);
            using var submit = NavigationSubmitEvent.GetPooled(); submit.target = button; button.SendEvent(submit);
        }

        [UnityTest] public IEnumerator NarrowWindowKeepsTabsTogetherAndGlobalViewsOmitScope()
        {
            window.position = new Rect(60, 70, 700, 550);
            window.ShowTab(0);
            for (int i = 0; i < 4; i++) yield return null;
            var first = Field<Button>("tabTranslations").worldBound;
            var last = Field<Button>("tabDiagnostics").worldBound;
            Assert.That(Field<Button>("openCodeUsages"), Is.Null);
            Assert.That(Field<Toolbar>("coverageModes"), Is.Null);
            Assert.That(Field<Button>("tabCoverage").parent.Query<Button>().ToList().Any(b => b.text.StartsWith("C# Usages")), Is.False);
            Assert.That(first.height, Is.GreaterThan(0));
            Assert.That(last.y, Is.EqualTo(first.y).Within(1));
            Assert.That(last.xMax, Is.LessThanOrEqualTo(window.rootVisualElement.worldBound.xMax));
            Assert.That(Field<DropdownField>("setSelector"), Is.Not.Null);
            window.ShowTab(2);
            Assert.That(Field<DropdownField>("channelSelector"), Is.Not.Null);
            Assert.That(Field<DropdownField>("setSelector"), Is.Null);
            foreach (int tab in new[] { 3, 7 })
            {
                window.ShowTab(tab);
                Assert.That(Field<VisualElement>("projectScope").childCount, Is.Zero);
            }
            window.ShowTab(8);
            var modes = Field<Toolbar>("diagnosticModes");
            var scope = Field<VisualElement>("projectScope");
            Assert.Less(modes.parent.IndexOf(modes), modes.parent.IndexOf(scope));
            Assert.IsNotNull(Field<DropdownField>("channelSelector"));
            Assert.IsNotNull(Field<DropdownField>("setSelector"));
            Click("diagnosticResources");
            Assert.AreEqual(0, Field<VisualElement>("projectScope").childCount);
            Assert.IsNotNull(Field<VisualElement>("resourceDiagnostics"));
        }

        [Test] public void FirstAssetKeyMovesToSidebarAndEmptySearchShowsOneMessage()
        {
            window.ShowTab(1);
            var input = Field<TextField>("newAssetKey");
            Assert.That(Field<ScrollView>("assetDetails").Contains(input), Is.True);
            Assert.That(Field<ListView>("assetEntries").style.display.value, Is.EqualTo(DisplayStyle.None));
            Assert.That(Field<Label>("entrySearchStatus").text, Is.Empty);
            Assert.That(Field<Button>("addAssetKey").enabledSelf, Is.False);
            input.value = "Menu/Logo";
            Click("addAssetKey");
            Assert.That(Field<TextField>("assetKey")?.value, Is.EqualTo("Menu/Logo"), Field<HelpBox>("assetMessage").text);
            Assert.That(Field<TextField>("newAssetKey"), Is.SameAs(input));
            Assert.That(input.value, Is.Empty);
            Assert.That(Field<ScrollView>("assetDetails").Contains(input), Is.False);
            Field<ToolbarSearchField>("assetSearch").value = "missing";
            Assert.That(Field<Label>("entrySearchStatus").text, Does.Contain("No matching"));
            Assert.That(Field<ListView>("assetEntries").style.display.value, Is.EqualTo(DisplayStyle.None));
            Field<ToolbarSearchField>("assetSearch").value = "";
            Assert.That(Field<ListView>("assetEntries").style.display.value, Is.EqualTo(DisplayStyle.Flex));
        }

        [Test] public void SourceNavigationProtectsDraftsAndPreservesScopeAcrossSettingsAndReload()
        {
            Draft();
            Click("openSources");
            Assert.That(Field<TextField>("translation_en").value, Is.EqualTo("Draft"));
            Assert.That(Field<VisualElement>("projectSources"), Is.Null);
            Answer(2);
            Click("openSources");
            Assert.That(Field<VisualElement>("projectSources"), Is.Not.Null);
            Assert.That(Field<VisualElement>("sourceGroup_en").Q<Button>("locateSource").tooltip, Is.EqualTo(source));
            string set = config.Sets[0].Id;
            Click("connectFor_en");
            Field<DropdownField>("sourceDelivery_" + set).value = "Resources";
            Field<ObjectField>("sourceAsset_" + set).value = AssetDatabase.LoadAssetAtPath<TextAsset>(source);
            Assert.That(Field<Button>("addSource_" + set).enabledSelf, Is.False);
            Assert.That(Field<HelpBox>("sourceFileMessage_" + set).text, Does.Contain("Already connected"));
            Assert.That(Field<Button>("createAssetSource_" + set), Is.Not.Null);
            Field<DropdownField>("channelSelector").value = voice;
            Assert.That(Field<DropdownField>("setSelector").value, Is.EqualTo(set));
            Field<DropdownField>("setLoading_" + voice + "_" + set).value = "When needed";
            Assert.That(config.MainChannel.StartupSetIds, Does.Contain(set));
            Assert.That(config.Channels.Single(c => c.Id == voice).StartupSetIds, Does.Not.Contain(set));
            RebuildAfterReload();
            Assert.That(Field<VisualElement>("projectSources"), Is.Not.Null);
            Click("backToSettings");
            Click("manageSources_" + set);
            Assert.That(Field<DropdownField>("channelSelector").value, Is.EqualTo(voice));
            Click("connectFor_ru");
            Assert.That(Field<DropdownField>("sourceLanguage_" + set).value, Is.EqualTo("ru"));
            Assert.That(Field<Foldout>("connectSource_" + set).value, Is.True);
            Click("sourceAppearance_ru");
            Assert.That(View<ProjectAppearanceView>().SelectedLanguage, Is.EqualTo("ru"));
            Assert.That(window.ShowTab(7), Is.True);
            Assert.That(Field<VisualElement>("projectSettings"), Is.Not.Null);
        }

        [Test] public void SourceFiltersExposeDisconnectedLanguagesAndUndoRestoresTheBinding()
        {
            Assert.That(window.ShowSources(), Is.True);
            string file = root + "/Resources/SimplyLocalize/Translations/ru/Common.json";
            string original = File.ReadAllText(file);
            var group = Field<VisualElement>("sourceGroup_ru");
            group.Q<Foldout>("sourceDetails").value = true;
            var button = group.Q<Button>("disconnectSource");
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = button; button.SendEvent(submit); }
            Assert.That(File.ReadAllText(file), Is.EqualTo(original));
            Assert.That(config.Sets[0].Entries.Single().Id, Is.EqualTo(entry));
            Field<ToolbarToggle>("sourceIssuesOnly").value = true;
            Assert.That(Field<VisualElement>("sourceGroup_en").style.display.value, Is.EqualTo(DisplayStyle.None));
            Assert.That(Field<VisualElement>("sourceGroup_ru").style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Undo.PerformUndo();
            Assert.That(Field<VisualElement>("noMatchingSources").style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Field<ToolbarToggle>("sourceIssuesOnly").value = false;
            Field<ToolbarSearchField>("sourceSearch").value = "RU/Common.JSON";
            Assert.That(Field<VisualElement>("sourceGroup_en").style.display.value, Is.EqualTo(DisplayStyle.None));
            Assert.That(Field<VisualElement>("sourceGroup_ru").Q<Button>("locateSource").tooltip, Is.EqualTo(file));
        }

        [Test] public void SourceSearchAndIssuesMatchIndividualRowsAcrossPages()
        {
            var set = config.Sets[0];
            var original = set.Sources.Single(l => l.Language == "en").Sources.Single();
            set.SetSources("en", new[] { original }.Concat(Enumerable.Range(1, 49).Select(i =>
                new LocalizationSourceReference("remote", "Part/" + i, LocalizationSourceKind.TextTable))).ToArray());
            SaveConfig();
            Assert.IsTrue(window.ShowSources());
            var en = Field<VisualElement>("sourceGroup_en");
            Assert.AreEqual(24, en.Query<Foldout>("sourceDetails").ToList().Count);
            Click("moreSources");
            Assert.AreEqual(48, en.Query<Foldout>("sourceDetails").ToList().Count);
            Field<ToolbarSearchField>("sourceSearch").value = "pART/49";
            Assert.AreEqual("Part/49", en.Query<Foldout>("sourceDetails").ToList().Single().tooltip);
            Assert.AreEqual(DisplayStyle.None, Field<Button>("moreSources").style.display.value);
            Field<ToolbarSearchField>("sourceSearch").value = "en";
            Field<ToolbarToggle>("sourceIssuesOnly").value = true;
            Assert.IsNull(en.Q<Button>("locateSource"));
            Assert.AreEqual(24, en.Query<Foldout>("sourceDetails").ToList().Count);
            Field<ToolbarToggle>("sourceIssuesOnly").value = false;
            Assert.AreEqual(source, en.Q<Button>("locateSource").tooltip);
        }

        [Test] public void ReplaceMissingTablePreservesOrderFilesAndUndo()
        {
            var set = config.Sets[0];
            var missing = new LocalizationSourceReference("resources", "Missing/Table", LocalizationSourceKind.TextTable);
            var custom = new LocalizationSourceReference("remote", "Extra", LocalizationSourceKind.TextTable);
            set.SetSources("en", missing, custom);
            SaveConfig();
            var before = File.ReadAllBytes(source);
            Assert.IsTrue(window.ShowSources());
            var en = Field<VisualElement>("sourceGroup_en");
            en.Q<Foldout>("sourceDetails").value = true;
            Click("replaceSource");
            Field<ObjectField>("replacementFile").value = AssetDatabase.LoadAssetAtPath<TextAsset>(source);
            Click("applyReplacement");
            string[] Addresses() => config.Sets[0].Sources.Single(l => l.Language == "en").Sources.Select(r => r.Address).ToArray();
            CollectionAssert.AreEqual(new[] { ResourcesEditorTextReader.ResourceAddress(source), custom.Address }, Addresses());
            Undo.PerformUndo();
            CollectionAssert.AreEqual(new[] { missing.Address, custom.Address }, Addresses());
            CollectionAssert.AreEqual(before, File.ReadAllBytes(source));
        }

        [Test] public void CannotDetachAPlayerSheetTableFromAnotherChannel()
        {
            var set = config.Sets[0];
            config.PlayerSheets.Add(new PlayerSheetLink
            {
                Channel = voice, Set = set.Id, Url = "https://docs.google.com/spreadsheets/d/example/edit#gid=42",
                Columns = new[] { new PlayerSheetLink.Column { Language = "en", Address = ResourcesEditorTextReader.ResourceAddress(source) } }
            });
            SaveConfig();
            Assert.IsTrue(window.ShowSources());
            var en = Field<VisualElement>("sourceGroup_en");
            en.Q<Foldout>("sourceDetails").value = true;
            Assert.IsNotNull(en.Q<Button>(null, "unity-button"));
            Assert.IsNull(en.Q<Button>("replaceSource"));
            Assert.IsNull(en.Q<Button>("disconnectSource"));
        }

        [Test] public void SourceOverviewKeepsUnresolvableBindingsVisibleAndCanConnectToAnotherLanguage()
        {
            string set = config.Sets[0].Id;
            config.Sets[0].SetSources("en", new LocalizationSourceReference("resources", "Missing/Table", LocalizationSourceKind.TextTable));
            config.Sets[0].SetSources("ru", new LocalizationSourceReference("my-provider", "remote", LocalizationSourceKind.TextTable));
            SaveConfig(); LocalizationEditorReaders.Invalidate();
            Assert.That(window.ShowSources(), Is.True);
            Assert.That(Field<VisualElement>("sourceGroup_en").Q<HelpBox>("sourceWarning").text, Does.Contain("Missing/Table"));
            Assert.That(Field<VisualElement>("sourceGroup_ru").Q<HelpBox>("sourceWarning").text, Does.Contain("my-provider"));
            Click("connectFor_en");
            Field<DropdownField>("sourceDelivery_" + set).value = "Resources";
            Field<ObjectField>("sourceAsset_" + set).value = AssetDatabase.LoadAssetAtPath<TextAsset>(source);
            Click("addSource_" + set);
            Assert.That(Field<VisualElement>("sourceGroup_en").Q<Button>("locateSource").tooltip, Is.EqualTo(source));
            Assert.That(config.Sets[0].Sources.Single(l => l.Language == "ru").Sources.Single().ProviderId, Is.EqualTo("my-provider"));
        }

        [Test] public void TranslationModesRememberTheirSearchAndProtectUnsavedInput()
        {
            window.ShowTab(0);
            View<ProjectTranslationsView>().SelectEntry(entry);
            Field<ToolbarSearchField>("textSearch").value = "hello";
            Assert.That(Field<Button>("tabAssets"), Is.Null);
            Click("assetsMode");
            Assert.That(View<ProjectAssetsView>(), Is.Not.Null);
            Field<ToolbarSearchField>("assetSearch").value = "logo";
            Click("tabLanguages");
            Click("tabTranslations");
            Assert.That(Field<ToolbarSearchField>("assetSearch").value, Is.EqualTo("logo"));
            Click("textMode");
            Assert.That(View<ProjectTranslationsView>().SelectedEntryId, Is.EqualTo(entry));
            Assert.That(Field<ToolbarSearchField>("textSearch").value, Is.EqualTo("hello"));
            Field<TextField>("translation_en").value = "Unsaved";
            Click("assetsMode");
            Assert.That(Field<TextField>("translation_en").value, Is.EqualTo("Unsaved"));
        }

        [UnityTest] public IEnumerator TranslationsAndToolsShareTheScopeAboveTheirModes()
        {
            foreach (var size in new[] { new Vector2(700, 400), new Vector2(1000, 708) })
            {
                window.position = new Rect(60, 70, size.x, size.y);
                float? baseline = null;
                foreach (string mode in new[] { "textMode", "assetsMode", "sheetsMode", "csvMode" })
                {
                    if (mode == "textMode") window.ShowTab(0);
                    else if (mode == "assetsMode") Click(mode);
                    else if (mode == "sheetsMode") { window.ShowTab(6); Field<ToolbarToggle>(mode).value = true; }
                    else Field<ToolbarToggle>(mode).value = true;
                    for (int frame = 0; frame < 4; frame++) yield return null;
                    var scope = Field<VisualElement>("projectScope");
                    var active = Field<VisualElement>(mode);
                    var row = active.GetFirstAncestorOfType<Toolbar>().worldBound;
                    Assert.That(active.resolvedStyle.borderBottomWidth, Is.EqualTo(2).Within(0.1), mode);
                    Assert.That(scope.worldBound.height, Is.GreaterThan(0), mode);
                    Assert.That(row.height, Is.GreaterThan(0), mode);
                    Assert.That(row.yMin, Is.GreaterThanOrEqualTo(scope.worldBound.yMax - 1), mode);
                    baseline ??= row.yMin;
                    Assert.That(row.yMin, Is.EqualTo(baseline.Value).Within(1), mode);
                    foreach (string field in new[] { "channelSelector", "setSelector", "openSources" })
                        Assert.That(scope.Q(field).enabledInHierarchy, Is.True, field);
                }
            }
        }

        [UnityTest] public IEnumerator CoverageModesStayAboveScopeAndRestoreItsSelectionAfterProjectSearch()
        {
            string chapter = config.AddSet("Chapter").Id;
            config.Channels.Single(c => c.Id == voice).IncludeSet(chapter);
            SaveConfig();
            Assert.That(window.ShowTab(4), Is.True);
            Field<DropdownField>("channelSelector").value = voice;
            Field<DropdownField>("setSelector").value = chapter;
            var scope = Field<VisualElement>("projectScope");
            var channel = scope.Q<DropdownField>("channelSelector");
            var set = scope.Q<DropdownField>("setSelector");
            foreach (var size in new[] { new Vector2(700, 400), new Vector2(1000, 708) })
            {
                window.position = new Rect(60, 70, size.x, size.y);
                for (int frame = 0; frame < 4; frame++) yield return null;
                var row = Field<Toolbar>("coverageModes").worldBound;
                Assert.That(row.height, Is.GreaterThan(0));
                Assert.That(scope.worldBound.height, Is.GreaterThan(0));
                Assert.That(scope.worldBound.yMin, Is.GreaterThanOrEqualTo(row.yMax - 1));
                foreach (string mode in new[] { "coverageUsages", "coverageOverview" })
                {
                    Click(mode);
                    for (int frame = 0; frame < 4; frame++) yield return null;
                    var modes = Field<Toolbar>("coverageModes");
                    Assert.That(modes.Q<Button>(mode).resolvedStyle.borderBottomWidth, Is.EqualTo(2).Within(0.1), mode);
                    Assert.That(modes.worldBound.yMin, Is.EqualTo(row.yMin).Within(1), mode);
                    Assert.That(modes.worldBound.height, Is.EqualTo(row.height).Within(1), mode);
                    Assert.That(Field<VisualElement>("projectScope"), Is.SameAs(scope));
                    if (mode == "coverageUsages")
                    {
                        Assert.That(scope.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
                        continue;
                    }
                    Assert.That(scope.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
                    Assert.That(scope.worldBound.yMin, Is.GreaterThanOrEqualTo(modes.worldBound.yMax - 1));
                    Assert.That(scope.Q<DropdownField>("channelSelector"), Is.SameAs(channel));
                    Assert.That(scope.Q<DropdownField>("setSelector"), Is.SameAs(set));
                    Assert.That(channel.value, Is.EqualTo(voice));
                    Assert.That(set.value, Is.EqualTo(chapter));
                    Assert.That(window.Context.ChannelId, Is.EqualTo(voice));
                    Assert.That(window.Context.SetId, Is.EqualTo(chapter));
                    Assert.That(scope.Q<Button>("openSources").enabledInHierarchy, Is.True);
                }
            }
        }

        [Test] public void InspectorSearchRestoresTheOriginalScopeAndAcceptsAnotherKeyWhileOpen()
        {
            string another = config.Sets[0].AddEntry("Menu/Continue").Id;
            SaveConfig();
            window.ShowTab(7);
            Assert.That(Field<VisualElement>("projectScope").childCount, Is.Zero);
            LocalizationEditorWindow.ShowCodeUsages(config, entry);
            Assert.That(Field<VisualElement>("projectScope").style.display.value, Is.EqualTo(DisplayStyle.None));
            Assert.That(Field<Button>("closeCodeReferences").text, Does.Contain("editor"));
            LocalizationEditorWindow.ShowCodeUsages(config, another);
            Assert.That(Field<ToolbarSearchField>("codeQuery").value, Is.EqualTo("Menu/Continue"));
            Click("closeCodeReferences");
            Assert.That(Field<VisualElement>("projectScope").style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(Field<VisualElement>("projectScope").childCount, Is.Zero);
            Assert.That(window.ShowSources(), Is.True);
            var back = Field<Button>("backToSettings");
            LocalizationEditorWindow.ShowCodeUsages(config, entry);
            Assert.That(Field<VisualElement>("projectScope").style.display.value, Is.EqualTo(DisplayStyle.None));
            Assert.That(Field<ToolbarSearchField>("codeQuery").value, Is.EqualTo("hello"));
            LocalizationEditorWindow.ShowCodeUsages(config, another);
            Assert.That(Field<ToolbarSearchField>("codeQuery").value, Is.EqualTo("Menu/Continue"));
            Click("closeCodeReferences");
            Assert.That(Field<VisualElement>("projectScope").style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(Field<Button>("backToSettings"), Is.SameAs(back));
            Assert.That(back.enabledInHierarchy, Is.True);
        }

        [UnityTest] public IEnumerator CoverageOwnsTheProjectSearchAndRenameUsesTheSameView()
        {
            Assert.That(window.ShowTab(4), Is.True);
            var modes = Field<Toolbar>("coverageModes");
            Assert.That(modes.Q<Button>("coverageOverview"), Is.Not.Null);
            Assert.That(modes.Q<Button>("coverageUsages"), Is.Not.Null);
            Assert.That(View<LocalizationCodeSearchView>(), Is.Null);
            Click("coverageUsages");
            var search = View<LocalizationCodeSearchView>();
            Assert.That(search, Is.Not.Null);
            Assert.That(Field<Button>("closeCodeReferences"), Is.Null);
            Assert.That(Field<VisualElement>("projectScope").style.display.value, Is.EqualTo(DisplayStyle.None));
            Assert.That(Field<ToolbarSearchField>("codeQuery").value, Is.Empty);
            Assert.That(Field<DropdownField>("codeFilter").value, Is.EqualTo("All calls"));
            double deadline = EditorApplication.timeSinceStartup + 5;
            while (!Field<Button>("scanScripts").enabledSelf && EditorApplication.timeSinceStartup < deadline)
                yield return null;
            Assert.That(Field<Button>("scanScripts").enabledSelf, Is.True);
            Assert.That(Field<Label>("codeScanStatus").text, Does.Contain("Project-wide"));
            Click("tabTranslations");
            Assert.That(Field<Toolbar>("coverageModes"), Is.Null);
            View<ProjectTranslationsView>().SelectEntry(entry);
            var key = Field<TextField>("entryKey");
            key.value = "rename-draft";
            Click("findCodeUsages");
            Assert.That(View<LocalizationCodeSearchView>(), Is.SameAs(search));
            Assert.That(Field<VisualElement>("projectScope").style.display.value, Is.EqualTo(DisplayStyle.None));
            Assert.That(Field<Button>("coverageUsages"), Is.Not.Null);
            Assert.That(Field<ToolbarSearchField>("codeQuery").value, Is.EqualTo("hello"));
            Click("closeCodeReferences");
            Assert.That(Field<TextField>("entryKey"), Is.SameAs(key));
            Assert.That(Field<VisualElement>("projectScope").style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(Field<TextField>("entryKey").value, Is.EqualTo("rename-draft"));
            Assert.That(window.hasUnsavedChanges, Is.True);
            Assert.That(View<LocalizationCodeSearchView>(), Is.Null);
            Assert.That(Field<Toolbar>("coverageModes"), Is.Null);
        }

        [Test] public void AssetLookupReturnsToTheLiveDraftEvenAfterCancelledNavigation()
        {
            string asset = config.Sets[0].AddEntry("Menu/Banner", LocalizationEntryKind.Asset).Id;
            SaveConfig();
            window.ShowTab(1);
            View<ProjectAssetsView>().SelectEntry(asset);
            var key = Field<TextField>("assetKey");
            key.value = "Menu/Logo";
            Click("findCodeUsages");
            Assert.That(Field<ToolbarSearchField>("codeQuery").value, Is.EqualTo("Menu/Banner"));
            Click("coverageOverview"); // Cancel the normal unsaved asset prompt.
            Assert.That(View<LocalizationCodeSearchView>(), Is.Not.Null);
            Assert.That(Field<VisualElement>("projectScope").style.display.value, Is.EqualTo(DisplayStyle.None));
            Assert.That(Field<Button>("closeCodeReferences").text, Does.Contain("assets"));
            Click("closeCodeReferences");
            Assert.That(Field<VisualElement>("projectScope").style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(Field<TextField>("assetKey"), Is.SameAs(key));
            Assert.That(key.value, Is.EqualTo("Menu/Logo"));
            Assert.That(window.hasUnsavedChanges, Is.True);
            Assert.That(Field<Toolbar>("coverageModes"), Is.Null);
        }

        [UnityTest] public IEnumerator ShortAndNormalWindowsKeepToolsControlsReadableAndReachable()
        {
            label = new GameObject("Label", typeof(RectTransform), typeof(Text));
            label.GetComponent<Text>().text = "Scene greeting";
            foreach (var size in new[] { new Vector2(700, 400), new Vector2(1100, 780) })
            foreach (int tab in new[] { 4, 5, 6 })
            {
                window.position = new Rect(40, 40, size.x, size.y); Assert.That(window.ShowTab(tab), Is.True);
                for (int frame = 0; frame < 4; frame++) yield return null;
                var page = tab == 4 ? (ScrollView)View<ProjectCoverageView>() : tab == 5 ? View<ProjectAutoLocalizeView>() : View<ProjectToolsView>();
                Assert.That(page.contentViewport.worldBound.height, Is.GreaterThan(100));
                if (tab == 4)
                {
                    var status = Field<HelpBox>("coverageStatus");
                    var totals = Field<VisualElement>("coverageRows").worldBound;
                    Assert.That(status.style.display.value, Is.EqualTo(View<ProjectCoverageView>().Report.IsComplete ? DisplayStyle.None : DisplayStyle.Flex));
                    var cards = Field<VisualElement>("coverageRows");
                    Assert.That(cards.childCount, Is.EqualTo(3));
                    for (int i = 0; i < cards.childCount; i++)
                    {
                        Assert.That(cards[i].worldBound.height, Is.GreaterThanOrEqualTo(60));
                        Assert.That(cards[i].resolvedStyle.backgroundColor.a, Is.GreaterThan(0));
                        Assert.That(cards[i].worldBound.yMin, Is.EqualTo(totals.yMin).Within(1));
                        if (i > 0) Assert.That(cards[i].worldBound.xMin, Is.GreaterThan(cards[i-1].worldBound.xMax));
                    }
                    Assert.That(totals.yMin, Is.GreaterThanOrEqualTo(Field<Button>("refreshCoverage").worldBound.yMax - 1));
                    if (status.style.display.value == DisplayStyle.Flex)
                    {
                        Assert.That(status.worldBound.height, Is.GreaterThanOrEqualTo(24));
                        Assert.That(totals.yMin, Is.GreaterThanOrEqualTo(status.worldBound.yMax - 1));
                    }
                }
                if (tab == 6)
                {
                    Field<ToolbarToggle>("sheetsMode").value = true;
                    for (int frame = 0; frame < 3; frame++) yield return null;
                    Assert.That(Field<Button>("sheetsConnect").worldBound.height, Is.GreaterThanOrEqualTo(16));
                    Field<ToolbarToggle>("csvMode").value = true;
                    Assert.That(View<ProjectToolsView>().PreviewCsv("Key,en\nhello,Updated\n"), Is.True);
                    for (int frame = 0; frame < 3; frame++) yield return null;
                    Assert.That(Field<Button>("csvApply").worldBound.yMax, Is.LessThanOrEqualTo(page.contentViewport.worldBound.yMax + 1));
                    if (size.y == 400)
                    {
                        var mode = Field<ToolbarToggle>("csvMode");
                        float before = mode.worldBound.yMin;
                        page.scrollOffset = new Vector2(0, 100);
                        for (int frame = 0; frame < 3; frame++) yield return null;
                        Assert.That(page.scrollOffset.y, Is.GreaterThan(0));
                        Assert.That(mode.worldBound.yMin, Is.EqualTo(before).Within(1));
                    }
                }
                if (tab == 5)
                {
                    var auto = View<ProjectAutoLocalizeView>();
                    Assert.That(auto.Scan(new[] { label }), Is.True);
                    for (int frame = 0; frame < 3; frame++) yield return null;
                    var preview = Field<Button>("autoPreview");
                    Assert.That(preview.worldBound.yMax, Is.LessThanOrEqualTo(page.contentViewport.worldBound.yMax + 1));
                    page.ScrollTo(preview);
                    for (int frame = 0; frame < 3; frame++) yield return null;
                    Assert.That(preview.worldBound.height, Is.GreaterThanOrEqualTo(16));
                    Assert.That(preview.worldBound.yMax, Is.LessThanOrEqualTo(page.contentViewport.worldBound.yMax + 1));
                    Assert.That(auto.PreviewChanges(), Is.True);
                    for (int frame = 0; frame < 3; frame++) yield return null;
                }
                var buttons = tab == 4 ? new[] { "refreshCoverage" } : tab == 5 ? new[] { "autoScan", "autoApply", "autoCancel" }
                    : new[] { "csvExport", "csvImport", "csvApply", "csvCancel" };
                foreach (string name in buttons)
                {
                    var button = Field<Button>(name); Assert.That(button, Is.Not.Null, name);
                    Assert.That(button.worldBound.height, Is.GreaterThanOrEqualTo(16), name + " at " + size);
                    page.ScrollTo(button); for (int frame = 0; frame < 3; frame++) yield return null;
                    Assert.That(button.worldBound.yMin, Is.GreaterThanOrEqualTo(page.contentViewport.worldBound.yMin - 1), name);
                    Assert.That(button.worldBound.yMax, Is.LessThanOrEqualTo(page.contentViewport.worldBound.yMax + 1), name);
                }
                if (tab == 5) View<ProjectAutoLocalizeView>().ClearScan();
                if (tab == 6) View<ProjectToolsView>().ClearPreview();
            }
            Assert.That(window.HasPendingChanges, Is.False);
        }

        [UnityTest] public IEnumerator CoverageLinksToTheOnlyCodeSearchAndRetainsItsOwnFilters()
        {
            Assert.That(window.ShowTab(4), Is.True);
            var session = (CodeScanSession)typeof(LocalizationEditorWindow).GetField("codeSession", Private).GetValue(window);
            double deadline = EditorApplication.timeSinceStartup + 5;
            while (session.Busy && EditorApplication.timeSinceStartup < deadline) yield return null;
            Assert.That(session.Busy, Is.False);
            var report = session.Report;
            Assert.That(report, Is.Not.Null);
            // Exercise the shortcut without generating a game script or triggering a domain reload.
            report.Hits.Add(new LocalizationCodeScan.Hit { Key = "Missing", State = LocalizationCodeScan.Status.Missing,
                Method = "Localization.Get", File = "Assets/Example.cs", Line = 1 });
            report.Calls++;
            report.Missing++;
            window.ShowTab(0); window.ShowTab(4);
            var coverage = View<ProjectCoverageView>();
            Assert.That(coverage.Q<LocalizationCodeSearchView>(), Is.Null);
            Assert.That(Field<Button>("coverageUsages").text, Does.Contain("unavailable"));
            Assert.That(Field<Button>("coverageCodeAlert"), Is.Null);
            Field<DropdownField>("coverageContent").value = "Assets";
            Field<DropdownField>("coverageLanguage").value = "ru";
            Click("coverageUsages");
            Assert.That(window.rootVisualElement.Query<LocalizationCodeSearchView>().ToList().Count, Is.EqualTo(1));
            Assert.That(Field<DropdownField>("codeFilter").value, Is.EqualTo("Unavailable keys"));
            Assert.That(Field<ListView>("codeScanResults").itemsSource.Count, Is.EqualTo(report.Missing));
            Assert.That(Field<Label>("codeScanStatus").text, Does.Contain("scripts read"));
            Assert.That(session.Report, Is.SameAs(report));
            Click("coverageOverview");
            Assert.That(Field<DropdownField>("coverageLanguage").value, Is.EqualTo("ru"));
            Assert.That(Field<DropdownField>("coverageContent").value, Is.EqualTo("Assets"));
            Assert.That(View<ProjectCoverageView>(), Is.SameAs(coverage));
            Assert.That(Field<VisualElement>("tabContent").style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(Field<VisualElement>("codeReferences"), Is.Null);
            Assert.That(Field<VisualElement>("projectScope").style.display.value, Is.EqualTo(DisplayStyle.Flex));
            session.Invalidate();
            Assert.That(Field<Button>("coverageUsages").text, Does.Contain("outdated"));
        }

        [TestCase("tab")][TestCase("context")][TestCase("config")][TestCase("refresh")]
        public void CancelNavigationPreservesInputAndContext(string action)
        {
            Draft(); string before = File.ReadAllText(source);
            if (action == "tab") Assert.That(window.ShowTab(2), Is.False);
            if (action == "context") Assert.That(window.TrySelectContext(voice), Is.False);
            if (action == "config") Assert.That(window.TrySelectConfig(null), Is.False);
            if (action == "refresh") window.FullRefresh();
            Assert.That(window.ProjectConfig, Is.SameAs(config)); Assert.That(window.ActiveTabIndex, Is.Zero);
            Assert.That(window.Context.ChannelId, Is.EqualTo(config.MainChannelId));
            Assert.That(Field<TextField>("translation_en").value, Is.EqualTo("Draft")); Assert.That(File.ReadAllText(source), Is.EqualTo(before));
        }
        [UnityTest] public IEnumerator CoverageWhyUsesSavedFallbackAndKeepsTheDraftWhenOpeningForEdit()
        {
            Draft();
            Assert.IsTrue(window.ShowTab(4));
            Field<DropdownField>("coverageLanguage").value = "ru";
            yield return null; yield return null;
            Click("inspectCoverageIssue");
            Assert.AreEqual(8, window.ActiveTabIndex);
            Assert.AreEqual("hello", Field<TextField>("lookupKey").value);
            Assert.AreEqual("ru", Field<DropdownField>("lookupLanguage").value);
            StringAssert.Contains("ru → en", Field<Label>("lookupOutcome").text);
            Assert.IsTrue(window.HasPendingChanges);
            Assert.IsTrue(Field<VisualElement>("lookupResults").Query<Label>().ToList().Any(l => l.text == "Hello"));
            Click("lookupEdit");
            Assert.AreEqual(0, window.ActiveTabIndex);
            Assert.AreEqual(entry, View<ProjectTranslationsView>().SelectedEntryId);
            Assert.AreEqual("Draft", Field<TextField>("translation_en").value);
        }

        [Test] public void EntryLookupKeepsScopeOutOfGlobalResourcesAndRequiresAnExplicitCheck()
        {
            Assert.IsTrue(window.ShowTab(8));
            var running = Localization.Runtime;
            Assert.IsNull(Field<Label>("lookupOutcome"));
            Field<TextField>("lookupKey").value = entry;
            Field<DropdownField>("lookupLanguage").value = "ru";
            Assert.IsNull(Field<Label>("lookupOutcome"));
            Click("inspectEntry");
            StringAssert.Contains("ru → en", Field<Label>("lookupOutcome").text);
            Field<DropdownField>("lookupMode").value = "Running game";
            Assert.IsNull(Field<Label>("lookupOutcome"));
            Click("inspectEntry");
            Assert.AreSame(running, Localization.Runtime);
            Click("diagnosticResources");
            Assert.IsNull(Field<DropdownField>("setSelector"));
            Assert.IsNotNull(Field<VisualElement>("resourceDiagnostics"));
            Click("diagnosticEntry");
            Assert.AreEqual(entry, Field<TextField>("lookupKey").value);
            Assert.AreEqual(config.Sets[0].Id, Field<DropdownField>("setSelector").value);
            Click("checkProjectTables");
            Assert.IsNotNull(Field<VisualElement>("assetCheckResult").Q<Label>());
        }

        [Test] public void SavedLookupReportsBrokenOrAmbiguousSourcesInsteadOfFalseFallback()
        {
            var set = config.Sets[0];
            var definition = set.Entries.Single();
            var en = set.Sources.Single(b => b.Language == "en").Sources.Single();
            var ru = set.Sources.Single(b => b.Language == "ru").Sources.Single();
            var other = new LocalizationSourceReference("resources", "Missing/Table", LocalizationSourceKind.TextTable);
            set.SetSources("ru", ru, other);
            var result = EntryDiagnostics.Saved(config.MainChannel, set, definition, "ru");
            Assert.IsNull(result.Winner);
            StringAssert.Contains("Missing/Table", result.Steps.Single(s => s.Status == EntryDiagnostics.State.Error).Note);
            File.WriteAllText(root + "/Resources/" + ru.Address + ".json", "{\"translations\":{\"hello\":\"\"}}");
            set.SetSources("ru", ru);
            result = EntryDiagnostics.Saved(config.MainChannel, set, definition, "ru");
            Assert.AreEqual(EntryDiagnostics.State.Empty, result.Steps.First().Status);
            Assert.AreEqual(source, result.Winner.Path);
            set.SetSources("ru", ru, en);
            result = EntryDiagnostics.Saved(config.MainChannel, set, definition, "ru");
            Assert.IsNull(result.Winner);
            StringAssert.Contains("Duplicate", result.Problem);
            var conflict = Assert.Throws<InvalidOperationException>(() => ProjectTableIntegrity.Check(config));
            StringAssert.Contains(ru.Address, conflict.Message);
            StringAssert.Contains(en.Address, conflict.Message);
        }

        [UnityTest] public IEnumerator CoverageOpensTheAffectedLanguageAndKeepsOtherDraftsThroughReload()
        {
            var other = config.Sets[0].AddEntry("menu/other").Id; SaveConfig(); window.FullRefresh();
            View<ProjectTranslationsView>().SelectEntry(other);
            Field<TextField>("translation_en").value = "Other draft";
            Assert.That(window.ShowTab(4), Is.True);
            RebuildAfterReload();
            var coverage = View<ProjectCoverageView>();
            var ru = coverage.Report.TextCoverage.Single(row => row.LanguageCode == "ru");
            Assert.That(ru.FallbackCount, Is.EqualTo(1)); Assert.That(ru.UnavailableCount, Is.EqualTo(1));
            Assert.That(window.HasPendingChanges, Is.True);
            Field<DropdownField>("coverageLanguage").value = "ru";
            yield return null; yield return null;
            var button = coverage.Query<Button>("openCoverageIssue").ToList().Single(b =>
                b.parent.userData is SimplyLocalize.Editor.Utilities.CoverageWarning w && w.EntryId == entry);
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = button; button.SendEvent(submit); }
            yield return null;
            Assert.That(window.ActiveTabIndex, Is.Zero);
            Assert.That(View<ProjectTranslationsView>().SelectedEntryId, Is.EqualTo(entry));
            var field = Field<TextField>("translation_ru");
            var focused = window.rootVisualElement.focusController.focusedElement as VisualElement;
            Assert.That(focused == field || field.Contains(focused), Is.True);
            field.value = "Привет";
            Assert.That(window.SavePendingChanges(), Is.True);
            Assert.That(File.ReadAllText(source), Does.Contain("Other draft"));
            Assert.That(window.ShowTab(4), Is.True);
            ru = View<ProjectCoverageView>().Report.TextCoverage.Single(row => row.LanguageCode == "ru");
            Assert.That(ru.TranslatedCount, Is.EqualTo(1)); Assert.That(ru.UnavailableCount, Is.Zero);
            Assert.That(ru.FallbackCount, Is.EqualTo(1));
        }

        [UnityTest] public IEnumerator AssetIssueOpensItsLanguageSlotWhileTextDraftStaysPending()
        {
            string asset = config.Sets[0].AddEntry("menu/portrait", LocalizationEntryKind.Asset).Id; SaveConfig();
            window.FullRefresh(); Draft(); Assert.That(window.ShowTab(4), Is.True);
            Field<DropdownField>("coverageContent").value = "Assets";
            Field<DropdownField>("coverageLanguage").value = "ru";
            yield return null; yield return null;
            Click("openCoverageIssue");
            yield return null;
            Assert.That(window.ActiveTabIndex, Is.EqualTo(1));
            Assert.That(View<ProjectAssetsView>().SelectedEntryId, Is.EqualTo(asset));
            var slot = Field<UnityEditor.UIElements.ObjectField>("asset_ru");
            Assert.That(slot, Is.Not.Null);
            Assert.That(window.ShowTab(0), Is.True);
            Assert.That(Field<TextField>("translation_en").value, Is.EqualTo("Draft"));
            Assert.That(File.ReadAllText(source), Does.Contain("Hello"));
        }

        [Test] public void SavingFromCoverageAfterChangingSetsRetainsTheOriginalDraftRoute()
        {
            var extra = config.AddSet("Chapter"); string extraId = extra.Id;
            config.MainChannel.IncludeSet(extraId); extra.AddEntry("hello"); SaveConfig();
            window.FullRefresh(); Draft();
            Assert.That(window.ShowTab(4), Is.True);
            Assert.That(window.TrySelectContext(config.MainChannelId, extraId), Is.True);
            Assert.That(Field<Button>("saveCoverageDrafts").text, Is.EqualTo("Save 1 draft and check"));
            Click("saveCoverageDrafts");
            Assert.That(Field<Button>("saveCoverageDrafts").style.display.value, Is.EqualTo(DisplayStyle.None));
            Assert.That(window.ActiveTabIndex, Is.EqualTo(4));
            Assert.That(File.ReadAllText(source), Does.Contain("Draft"));
            Assert.That(View<ProjectCoverageView>().Report.TextCoverage.All(c => c.UnavailableCount == 1), Is.True);
            Assert.That(window.HasPendingChanges, Is.False);
        }

        [Test] public void SearchingInComponentPickerBindsByIdAfterRename()
        {
            label = new GameObject("Bound label", typeof(RectTransform), typeof(Text));
            var component = label.AddComponent<SimplyLocalize.Components.LocalizedText>();
            using var serialized = new SerializedObject(component);
            var assign = LocalizationEditorFields.CaptureAssignment(serialized.FindProperty("_entry"), true);
            EntryPickerPopup.Open(new Rect(100, 120, 240, 20), config, config.MainChannelId, LocalizationEntryKind.Text,
                id => assign(id == null ? null : config.MainChannelId, id));
            var popup = Resources.FindObjectsOfTypeAll<EntryPickerPopup>().Single();
            try
            {
                var search = popup.rootVisualElement.Q<UnityEditor.UIElements.ToolbarSearchField>();
                search.value = "ello";
                using var enter = KeyDownEvent.GetPooled(new Event { type = EventType.KeyDown, keyCode = KeyCode.Return });
                enter.target = search; search.SendEvent(enter);
                Assert.That(component.Entry.EntryId, Is.EqualTo(entry));
                View<ProjectTranslationsView>().SelectEntry(entry);
                Field<TextField>("entryKey").value = "UI/Menu/Greeting";
                Assert.That(window.SavePendingChanges(), Is.True);
                LocalizationEditorBindings.ContextFor(component, out var resolved);
                Assert.That(resolved.Key, Is.EqualTo("UI/Menu/Greeting"));
                Assert.That(component.Entry.EntryId, Is.EqualTo(entry));
            }
            finally { if (popup != null) popup.Close(); }
        }

        [Test] public void ReloadRetainsDraftsForOtherEntriesAndRejectsConflictingBatch()
        {
            string other = config.Sets[0].AddEntry("other").Id; SaveConfig(); window.FullRefresh();
            Draft();
            var view = View<ProjectTranslationsView>();
            view.OpenResult(config.Sets[0].Id, other, null);
            Field<TextField>("translation_en").value = "Second draft";
            RebuildAfterReload();
            view = View<ProjectTranslationsView>();
            Assert.That(Field<TextField>("translation_en").value, Is.EqualTo("Second draft"));
            view.OpenResult(config.Sets[0].Id, entry, null);
            Assert.That(Field<TextField>("translation_en").value, Is.EqualTo("Draft"));
            File.WriteAllText(source, "{\"translations\":{\"hello\":\"Changed outside Unity\"}}");
            Assert.That(window.SavePendingChanges(), Is.False);
            Assert.That(window.HasPendingChanges, Is.True);
            Assert.That(File.ReadAllText(source), Does.Not.Contain("Second draft"));
            view.OpenResult(config.Sets[0].Id, other, null);
            Assert.That(Field<TextField>("translation_en").value, Is.EqualTo("Second draft"));
        }

        [Test] public void SaveNavigationCommitsBeforeSwitchingChannel()
        {
            Draft(); Answer(0); Assert.That(window.TrySelectContext(voice), Is.True);
            Assert.That(File.ReadAllText(source), Does.Contain("Draft")); Assert.That(window.Context.ChannelId, Is.EqualTo(voice));
            Assert.That(window.hasUnsavedChanges, Is.False); Assert.That(EditorProjectSelection.Current.ChannelId, Is.EqualTo(voice));
        }
        [Test] public void DiscardNavigationDoesNotWriteAndCloseFlagIsCleared()
        {
            Draft(); byte[] original = File.ReadAllBytes(source); Answer(2); Assert.That(window.ShowTab(2), Is.True);
            Assert.That(File.ReadAllBytes(source), Is.EqualTo(original)); Assert.That(window.hasUnsavedChanges, Is.False);
        }
        [Test] public void FailedSaveBlocksNavigationAndNativeCloseSaveFlag()
        {
            Draft(); File.WriteAllText(source, "{\"translations\":{\"hello\":\"External\"}}"); Answer(0);
            Assert.That(window.ShowTab(2), Is.False); window.SaveChanges(); Assert.That(window.hasUnsavedChanges, Is.True);
            Assert.That(Field<TextField>("translation_en").value, Is.EqualTo("Draft")); Assert.That(File.ReadAllText(source), Does.Contain("External"));
        }
        [Test] public void ReloadRestoresTextAndDoesNotOverwriteExternalEdit()
        {
            Draft(); File.WriteAllText(source, "{\"translations\":{\"hello\":\"External\"}}"); RebuildAfterReload();
            Assert.That(Field<TextField>("translation_en").value, Is.EqualTo("Draft")); Assert.That(window.hasUnsavedChanges, Is.True);
            Assert.That(window.SavePendingChanges(), Is.False); Assert.That(File.ReadAllText(source), Does.Contain("External"));
        }
        [Test] public void InvalidConfigExposesRecoveredInputAndDiscardRemovesRecovery()
        {
            Draft(); Invoke("BeforeReload"); Invoke("OnDisable"); config.MainChannel.DefaultLanguage = "pl"; Invoke("OnEnable");
            Assert.That(Field<TextField>("recovered_en").value, Is.EqualTo("Draft")); Assert.That(window.hasUnsavedChanges, Is.True);
            window.DiscardChanges(); Assert.That(Field<VisualElement>("draftRecovery"), Is.Null); Assert.That(window.hasUnsavedChanges, Is.False);
            config.MainChannel.DefaultLanguage = "en";
        }
        [Test] public void ReloadCsvRequiresReviewAndFailedRebuildKeepsOriginalInput()
        {
            window.ShowTab(6); const string csv = "Key,en\nhello,Imported\n";
            Assert.That(View<ProjectToolsView>().PreviewCsv(csv), Is.True); Assert.That(window.hasUnsavedChanges, Is.True);
            RebuildAfterReload(); Assert.That(View<ProjectToolsView>().Preview, Is.Null); Assert.That(window.SavePendingChanges(), Is.False);
            string invalidFile = root + "/Invalid.csv"; File.WriteAllBytes(invalidFile, new byte[] { 0xef, 0xbb, 0xbf, 0xff });
            Assert.That(View<ProjectToolsView>().PreviewFile(invalidFile), Is.False);
            Assert.That(Field<TextField>("csvRecoveredInput").value, Is.EqualTo(csv)); Assert.That(window.HasPendingChanges, Is.True);
            File.WriteAllText(source, "malformed JSON"); Click("csvRebuild");
            Assert.That(Field<TextField>("csvRecoveredInput").value, Is.EqualTo(csv)); Assert.That(window.HasPendingChanges, Is.True);
            File.WriteAllText(source, "{\"translations\":{\"hello\":\"Hello\"}}"); EditorProjectSelection.Invalidate(); Click("csvRebuild");
            Assert.That(View<ProjectToolsView>().Preview, Is.Not.Null); Assert.That(window.SavePendingChanges(), Is.True);
            Assert.That(File.ReadAllText(source), Does.Contain("Imported"));
        }
        [TestCase(false)][TestCase(true)] public void RemovedCsvRouteDoesNotRedirectImportToAnotherSet(bool removeChannel)
        {
            if (removeChannel) window.TrySelectContext(voice);
            string original = EditorJsonUtility.ToJson(config);
            window.ShowTab(6); Assert.That(View<ProjectToolsView>().PreviewCsv("Key,en\nhello,Imported\n"), Is.True);
            Invoke("BeforeReload"); Invoke("OnDisable");
            if (removeChannel) config.RemoveChannel(voice);
            else { var other = config.AddSet("Other"); config.MainChannel.RemoveSet(config.Sets[0].Id); config.MainChannel.IncludeSet(other.Id, true); }
            Invoke("OnEnable"); Assert.That(Field<VisualElement>("auxiliaryRecovery"), Is.Not.Null); Assert.That(window.SavePendingChanges(), Is.False);
            Assert.That(Field<TextField>("recoveredCsv").value, Does.Contain("Imported")); Assert.That(File.ReadAllText(source), Does.Not.Contain("Imported"));
            EditorJsonUtility.FromJsonOverwrite(original, config); Click("retryRecoveredDraft");
            Assert.That(View<ProjectToolsView>(), Is.Not.Null); Assert.That(Field<TextField>("csvRecoveredInput").value, Does.Contain("Imported"));
            Assert.That(window.Context.SetId, Is.EqualTo(config.Sets[0].Id));
        }
        [TestCase(false)][TestCase(true)] public void ReloadScanKeepsChoicesAndChecksOriginalTarget(bool changeTarget)
        {
            label = new GameObject("Label", typeof(RectTransform), typeof(Text)); label.GetComponent<Text>().text = "Scene greeting";
            window.ShowTab(5); Assert.That(View<ProjectAutoLocalizeView>().Scan(new[] { label }), Is.True);
            View<ProjectAutoLocalizeView>().Candidates[0].Key = "scene/greeting"; Assert.That(View<ProjectAutoLocalizeView>().PreviewChanges(), Is.True);
            if (changeTarget) label.GetComponent<Text>().text = "Changed externally";
            RebuildAfterReload(); var restored = View<ProjectAutoLocalizeView>();
            Assert.That(restored.Candidates.Single().Key, Is.EqualTo("scene/greeting")); Assert.That(restored.Candidates.Single().Target, Is.SameAs(label));
            Assert.That(restored.Preview, Is.Null); Assert.That(window.SavePendingChanges(), Is.False);
            Assert.That(restored.PreviewChanges(), Is.EqualTo(!changeTarget)); Assert.That(window.HasPendingChanges, Is.True);
        }
        [Test] public void SelectingEditorChannelDoesNotChangeDefinitionsOrInitializeRuntime()
        {
            string original = EditorJsonUtility.ToJson(config); var runtime = Localization.Runtime;
            Assert.That(window.TrySelectContext(voice), Is.True); window.ShowTab(2);
            Assert.That(EditorJsonUtility.ToJson(config), Is.EqualTo(original)); Assert.That(Localization.Runtime, Is.SameAs(runtime));
            Assert.That(Field<DropdownField>("channelSelector").value, Is.EqualTo(voice));
        }
    }
}
