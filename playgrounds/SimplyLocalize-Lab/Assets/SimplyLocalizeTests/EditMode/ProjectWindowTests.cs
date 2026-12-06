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

        [UnityTest] public IEnumerator CodeUsagesOpensProjectWideAndRenameFiltersTheSameView()
        {
            Assert.That(window.ShowTab(0), Is.True);
            View<ProjectTranslationsView>().SelectEntry(entry);
            Field<TextField>("entryKey").value = "rename-draft";
            Click("openCodeUsages");
            Assert.That(View<LocalizationCodeSearchView>().style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(Field<ToolbarSearchField>("codeQuery").value, Is.Empty);
            Assert.That(Field<DropdownField>("codeFilter").value, Is.EqualTo("All calls"));
            double deadline = EditorApplication.timeSinceStartup + 5;
            while (!Field<Button>("scanScripts").enabledSelf && EditorApplication.timeSinceStartup < deadline)
                yield return null;
            Assert.That(Field<Button>("scanScripts").enabledSelf, Is.True);
            Click("closeCodeReferences");
            Click("findCodeUsages");
            Assert.That(View<LocalizationCodeSearchView>().style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(Field<ToolbarSearchField>("codeQuery").value, Is.EqualTo("hello"));
            Click("closeCodeReferences");
            Assert.That(Field<TextField>("entryKey").value, Is.EqualTo("rename-draft"));
            Assert.That(window.hasUnsavedChanges, Is.True);
            Assert.That(View<LocalizationCodeSearchView>().style.display.value, Is.EqualTo(DisplayStyle.None));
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
                    Assert.That(status.worldBound.height, Is.GreaterThanOrEqualTo(24));
                    Assert.That(Field<VisualElement>("coverageRows").worldBound.yMin, Is.GreaterThanOrEqualTo(status.worldBound.yMax - 1));
                }
                if (tab == 6)
                {
                    Field<ToolbarToggle>("sheetsMode").value = true;
                    for (int frame = 0; frame < 3; frame++) yield return null;
                    Assert.That(Field<Button>("sheetsConnect").worldBound.height, Is.GreaterThanOrEqualTo(16));
                    Field<ToolbarToggle>("csvMode").value = true;
                    Assert.That(View<ProjectToolsView>().PreviewCsv("Key,en\nhello,Updated\n"), Is.True);
                    for (int frame = 0; frame < 3; frame++) yield return null;
                }
                if (tab == 5)
                {
                    var auto = View<ProjectAutoLocalizeView>();
                    Assert.That(auto.Scan(new[] { label }), Is.True);
                    for (int frame = 0; frame < 3; frame++) yield return null;
                    var preview = Field<Button>("autoPreview");
                    page.ScrollTo(preview);
                    for (int frame = 0; frame < 3; frame++) yield return null;
                    Assert.That(preview.worldBound.height, Is.GreaterThanOrEqualTo(16));
                    Assert.That(preview.worldBound.yMax, Is.LessThanOrEqualTo(page.contentViewport.worldBound.yMax + 1));
                    Assert.That(auto.PreviewChanges(), Is.True);
                    for (int frame = 0; frame < 3; frame++) yield return null;
                }
                var buttons = tab == 4 ? new[] { "refreshCoverage", "checkCodeKeys" } : tab == 5 ? new[] { "autoScan", "autoApply", "autoCancel" }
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

        [UnityTest] public IEnumerator CheckingCodeKeepsTheCoveragePageOpen()
        {
            Assert.That(window.ShowTab(4), Is.True);
            var coverage = View<ProjectCoverageView>();
            var checks = coverage.Q<LocalizationCodeSearchView>("coverageCodeChecks");
            var filter = checks.Q<DropdownField>("codeFilter");
            var check = checks.Q<Button>("checkCodeKeys");
            double deadline = EditorApplication.timeSinceStartup + 5;
            while (!check.enabledSelf && EditorApplication.timeSinceStartup < deadline) yield return null;
            Assert.That(check.enabledSelf, Is.True);
            Assert.That(checks.Q<Label>("codeScanStatus").text, Does.Contain("scripts read"));
            var session = (CodeScanSession)typeof(LocalizationEditorWindow).GetField("codeSession", Private).GetValue(window);
            var report = session.Report;
            Assert.That(filter.value, Is.EqualTo(report.Missing > 0 ? "Unavailable keys" : "All calls"));
            filter.value = "Dynamic calls";
            checks.Q<ToolbarSearchField>("codeQuery").value = "test";
            Assert.That(session.Report, Is.SameAs(report));
            Click("openCodeUsages");
            var usages = Field<VisualElement>("codeReferences");
            Assert.That(usages.Q<DropdownField>("codeFilter").value, Is.EqualTo("All calls"));
            Assert.That(usages.Q<ToolbarSearchField>("codeQuery").value, Is.Empty);
            Click("closeCodeReferences");
            Assert.That(filter.value, Is.EqualTo("Dynamic calls"));
            Assert.That(checks.Q<ToolbarSearchField>("codeQuery").value, Is.EqualTo("test"));
            Assert.That(View<ProjectCoverageView>(), Is.SameAs(coverage));
            Assert.That(Field<VisualElement>("tabContent").style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(Field<VisualElement>("codeReferences").style.display.value, Is.EqualTo(DisplayStyle.None));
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
