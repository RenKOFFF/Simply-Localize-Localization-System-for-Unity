using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using SimplyLocalize.Editor;
using SimplyLocalize.Editor.Data;
using SimplyLocalize.Editor.Windows;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace SimplyLocalize.Tests
{
    public class ProjectTranslationsViewTests
    {
        private string root, entry;
        private LocalizationProjectConfig config;
        private EditorWindow host;
        private ProjectTranslationsView view;
        private HashSet<int> previousUndo;
        private ProjectNotesTestScope notesCleanup;
        [SetUp] public void Setup()
        {
            root = "Assets/SimplyLocalizeTextView_" + Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(root); AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            config = LocalizationProjectAuthoring.Create(new[] { "en", "ru" }, "en", "en", root + "/Project.asset", false);
            notesCleanup = new ProjectNotesTestScope(config);
            entry = config.Sets[0].AddEntry("hello").Id; SaveConfig();
            File.WriteAllText(PathFor("en"), "{\"translations\":{\"hello\":\"Hello\",\"external\":\"Register me\"}}");
            File.WriteAllText(PathFor("ru"), "{\"translations\":{\"hello\":\"\"}}");
            previousUndo = new HashSet<int>(Resources.FindObjectsOfTypeAll<LocalizationProjectUndo>().Select(r => r.GetInstanceID()));
            host = ScriptableObject.CreateInstance<TextHost>(); host.ShowUtility();
            host.position = new Rect(100, 100, 900, 600);
        }
        [TearDown] public void Cleanup()
        {
            view?.Dispose(); if (host != null) host.Close();
            if (previousUndo != null) foreach (var record in Resources.FindObjectsOfTypeAll<LocalizationProjectUndo>().Where(r => !previousUndo.Contains(r.GetInstanceID()))) record.Dispose();
            notesCleanup?.Dispose(); AssetDatabase.DeleteAsset(root);
        }
        private string PathFor(string code) => root + "/Resources/SimplyLocalize/Translations/" + code + "/Common.json";
        private void SaveConfig() { EditorUtility.SetDirty(config); AssetDatabase.SaveAssetIfDirty(config); }
        private void Open(string set = null, ILocalizationEditorTextReader reader = null)
        { view?.Dispose(); host.rootVisualElement.Clear(); view = new ProjectTranslationsView(config, setId: set, reader: reader); host.rootVisualElement.Add(view); }
        private T Field<T>(string name) where T : VisualElement => host.rootVisualElement.Q<T>(name);

        [UnityTest] public IEnumerator EntryActionsStayVisibleWhileEditingAndInspectingSources()
        {
            host.position = new Rect(60, 70, 700, 400);
            Open(); view.SelectEntry(entry);
            var scroll = Field<ScrollView>("textDetails");
            var save = Field<Button>("saveText");
            var discard = Field<Button>("discardText");
            Assert.That(discard.enabledSelf, Is.False);
            var source = Field<Label>("translationOrigin_en").parent;
            Assert.That(source.style.display.value, Is.EqualTo(DisplayStyle.None));
            Field<Foldout>("translationSource_en").value = true;
            Assert.That(source.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Field<Foldout>("manageText").value = true;
            Field<TextField>("translation_ru").value = "Привет";
            for (int i = 0; i < 3; i++) yield return null;
            Assert.That(scroll.Contains(save), Is.False);
            Assert.That(save.enabledInHierarchy && discard.enabledInHierarchy, Is.True);
            Assert.That(save.worldBound.yMin, Is.GreaterThanOrEqualTo(scroll.worldBound.yMax - 1));
            Assert.That(save.worldBound.yMax, Is.LessThanOrEqualTo(host.rootVisualElement.worldBound.yMax));
            using var submit = NavigationSubmitEvent.GetPooled(); submit.target = discard; discard.SendEvent(submit);
            Assert.That(Field<TextField>("translation_ru").value, Is.Empty);
            Assert.That(save.enabledSelf || discard.enabledSelf, Is.False);
        }

        [UnityTest] public IEnumerator TabMovesBetweenLanguagesWithoutChangingText()
        {
            Open(); view.SelectEntry(entry);
            var english = Field<TextField>("translation_en");
            var russian = Field<TextField>("translation_ru");
            english.Focus();
            yield return null;

            void SendTab(bool reverse)
            {
                var target = (VisualElement)view.panel.focusController.focusedElement;
                using var key = KeyDownEvent.GetPooled(new Event { type = EventType.KeyDown, keyCode = KeyCode.Tab,
                    character = '\t', modifiers = reverse ? EventModifiers.Shift : EventModifiers.None });
                key.target = target;
                target.SendEvent(key);
            }
            bool FocusWithin(TextField field)
            {
                var focused = view.panel.focusController.focusedElement as VisualElement;
                return field == focused || field.Contains(focused);
            }

            SendTab(false); yield return null;
            Assert.That(FocusWithin(russian), Is.True);
            SendTab(true); yield return null;
            Assert.That(FocusWithin(english), Is.True);
            Assert.That(english.value, Is.EqualTo("Hello"));
            Assert.That(russian.value, Is.Empty);
            Assert.That(view.HasPendingChanges, Is.False);
        }

        [UnityTest] public IEnumerator BlankLinesKeepFieldHeightAndWhitespaceRoundTrips()
        {
            Open(); view.SelectEntry(entry);
            var russian = Field<TextField>("translation_ru");
            yield return null;
            float height = russian.layout.height;
            Assert.That(height, Is.GreaterThan(0));
            russian.Focus();
            yield return null;
            for (int i = 0; i < 30; i++)
                host.SendEvent(new Event { type = EventType.KeyDown, keyCode = KeyCode.Return, character = '\n' });
            yield return null;
            Assert.That(russian.value.Replace("\r\n", "\n"), Is.EqualTo(new string('\n', 30)));
            string text = russian.value + "\tконец и буквальные \\n, \\t";
            russian.value = text;
            yield return null;
            Assert.That(russian.layout.height, Is.EqualTo(height).Within(1));
            Assert.That(view.SaveChanges(), Is.True);
            Assert.That(Field<TextField>("translation_ru").value, Is.EqualTo(text));
        }

        private string AddChapterTables()
        {
            var set = config.Sets[0];
            string id = set.AddEntry("gate/knock").Id;
            foreach (string code in new[] { "en", "ru" })
            {
                string address = "SimplyLocalize/Translations/" + code + "/Story/Chapter03";
                string file = root + "/Resources/" + address + ".json";
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                File.WriteAllText(file, "{\"translations\":{\"gate/knock\":\"Knock\"}}");
                set.SetSources(code, set.Sources.Single(s => s.Language == code).Sources.Concat(new[] {
                    new LocalizationSourceReference("resources", address, LocalizationSourceKind.TextTable) }).ToArray());
            }
            SaveConfig(); AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            return id;
        }

        [Test] public void SingleTableNeedsNoLibraryOrDestinationPicker()
        {
            Open();
            Assert.That(Field<VisualElement>("translationLibrary").style.display.value, Is.EqualTo(DisplayStyle.None));
            Assert.That(Field<VisualElement>("newKeyTable").style.display.value, Is.EqualTo(DisplayStyle.None));
        }

        [Test] public void SameNamedSingleTableUsesOneLibraryRowWithBothLanguageRoutes()
        {
            var set = config.AddSet("Gameplay");
            config.MainChannel.IncludeSet(set.Id);
            foreach (string code in new[] { "en", "ru" })
                set.SetSources(code, new[] { new LocalizationSourceReference("resources",
                    "SimplyLocalize/Translations/" + code + "/Gameplay", LocalizationSourceKind.TextTable) });

            var library = new TranslationTableLibrary(config, config.MainChannelId);
            var scope = library.Scopes.Single(item => item.Path == "Gameplay");
            Assert.That(library.Scopes.Any(item => item.Path == "Gameplay/Gameplay"), Is.False);
            Assert.That(scope.Table.SetId, Is.EqualTo(set.Id));
            Assert.That(scope.Table.Addresses.Keys, Is.EquivalentTo(new[] { "en", "ru" }));
            Assert.That(scope.Tables, Is.EqualTo(new[] { scope.Table }));
        }

        [Test] public void ClearingGlobalSearchRestoresChapterAndParkedDrafts()
        {
            string chapterId = AddChapterTables();
            Open();
            var library = Field<TranslationLibraryView>("translationLibrary");
            Field<PopupField<TranslationTableLibrary.Scope>>("libraryScope").value = library.Library.Scopes.Single(s => s.Path == "Story" && s.Table == null);
            var keys = Field<ListView>("textEntries");
            Assert.That(keys.itemsSource.Count, Is.EqualTo(2), "The table shows the gate folder and its selected key.");
            Assert.That(keys.selectedIndex, Is.EqualTo(1));
            Assert.That(view.SelectedEntryId, Is.EqualTo(chapterId));
            Field<TextField>("translation_ru").value = "Draft in chapter";
            Search("Hello"); OpenFirstMatch();
            Assert.That(view.SelectedEntryId, Is.EqualTo(entry));
            Field<TextField>("translation_en").value = "Draft in Common";
            Search("");
            Assert.That(view.SelectedEntryId, Is.EqualTo(chapterId));
            Assert.That(Field<TextField>("translation_ru").value, Is.EqualTo("Draft in chapter"));
            Assert.That(view.SaveChanges(), Is.True);
            Assert.That(File.ReadAllText(PathFor("en")), Does.Contain("Draft in Common"));
            Assert.That(File.ReadAllText(PathFor("ru").Replace("Common.json", "Story/Chapter03.json")), Does.Contain("Draft in chapter"));
        }

        [Test] public void DiscardCurrentKeepsOtherDraftsWhenSwitchingTables()
        {
            AddChapterTables(); Open();
            var library = Field<TranslationLibraryView>("translationLibrary");
            library.Pick(library.Library.Scopes.Single(s => s.Path == "Story/Chapter03"));
            Field<TextField>("translation_ru").value = "Draft in chapter";
            Search("Hello"); OpenFirstMatch();
            var discard = Field<Button>("discardText");
            Assert.That(discard.enabledSelf, Is.False);
            Field<TextField>("translation_en").value = "Draft in Common";
            Assert.That(Field<Button>("saveText").text, Is.EqualTo("Save all (2)"));
            using var submit = NavigationSubmitEvent.GetPooled(); submit.target = discard; discard.SendEvent(submit);
            Assert.That(Field<TextField>("translation_en").value, Is.EqualTo("Hello"));
            Assert.That(discard.enabledSelf, Is.False);
            Assert.That(Field<Button>("saveText").enabledSelf, Is.True);
            Search("");
            Assert.That(Field<TextField>("translation_ru").value, Is.EqualTo("Draft in chapter"));
            Assert.That(view.SaveChanges(), Is.True);
            Assert.That(File.ReadAllText(PathFor("en")), Does.Not.Contain("Draft in Common"));
        }

        [Test] public void FirstTextKeyMovesFromTheEmptyTablePromptToTheSidebar()
        {
            config.Sets[0].RemoveEntry(entry);
            SaveConfig();
            foreach (string code in new[] { "en", "ru" }) File.WriteAllText(PathFor(code), "{\"translations\":{}}");
            Open();
            var details = Field<ScrollView>("textDetails");
            var firstKey = Field<TextField>("newTextKey");
            Assert.That(details.Contains(firstKey), Is.True);
            firstKey.value = "gate/open";
            var add = Field<Button>("addTextKey");
            using var submit = NavigationSubmitEvent.GetPooled(); submit.target = add; add.SendEvent(submit);
            Assert.That(Field<TextField>("entryKey").value, Is.EqualTo("gate/open"));
            Assert.That(Field<TextField>("newTextKey"), Is.SameAs(firstKey));
            Assert.That(details.Contains(firstKey), Is.False);
        }

        [Test] public void CreatingKeyInSelectedTableKeepsBothLanguageFilesAfterReopening()
        {
            AddChapterTables(); Open();
            var library = Field<TranslationLibraryView>("translationLibrary");
            library.Pick(library.Library.Scopes.Single(s => s.Path == "Story/Chapter03"));
            FileInfo common = new FileInfo(PathFor("en"));
            var before = File.ReadAllBytes(common.FullName);
            Field<TextField>("newTextKey").value = "gate/open";
            var add = Field<Button>("addTextKey");
            using var submit = NavigationSubmitEvent.GetPooled(); submit.target = add; add.SendEvent(submit);
            Assert.That(Field<TextField>("entryKey").value, Is.EqualTo("gate/open"), Field<HelpBox>("textMessage").text);
            Assert.That(Field<TextField>("translation_en").value, Is.Empty);
            Field<TextField>("translation_ru").value = "Open the gate";
            Assert.That(view.SaveChanges(), Is.True, Field<HelpBox>("textMessage").text);
            Assert.That(File.ReadAllBytes(common.FullName), Is.EqualTo(before));
            Assert.That(File.ReadAllText(PathFor("ru")), Does.Not.Contain("gate/open"));
            Open();
            library = Field<TranslationLibraryView>("translationLibrary");
            library.Pick(library.Library.Scopes.Single(s => s.Path == "Story/Chapter03"));
            Assert.That(Field<ListView>("textEntries").itemsSource.Count, Is.EqualTo(3), "The gate folder contains both keys.");
            Assert.That(File.ReadAllText(PathFor("ru").Replace("Common.json", "Story/Chapter03.json")), Does.Contain("Open the gate"));
        }

        [Test] public void ExistingTranslationInAnotherFileStaysThereWhenEditingThroughChapter()
        {
            string id = AddChapterTables();
            string ruChapter = PathFor("ru").Replace("Common.json", "Story/Chapter03.json");
            File.WriteAllText(ruChapter, "{\"translations\":{}}");
            File.WriteAllText(PathFor("ru"), "{\"translations\":{\"gate/knock\":\"Existing\"}}");
            Open();
            var library = Field<TranslationLibraryView>("translationLibrary");
            library.Pick(library.Library.Scopes.Single(s => s.Path == "Story/Chapter03"));
            Assert.That(view.SelectedEntryId, Is.EqualTo(id));
            Assert.That(Field<Label>("translationFile_ru").text, Is.EqualTo("ru/Common.json"));
            Field<TextField>("translation_ru").value = "Changed";
            Assert.That(view.SaveChanges(), Is.True);
            Assert.That(File.ReadAllText(ruChapter), Does.Not.Contain("gate/knock"));
            Assert.That(File.ReadAllText(PathFor("ru")), Does.Contain("Changed"));
        }

        [Test] public void IdenticalFilenamesInSeparateDirectoriesKeepSeparateWriteTargets()
        {
            AddChapterTables();
            string address = "SimplyLocalize/Translations/en/Archive/Chapter03";
            string path = root + "/Resources/" + address + ".json";
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, "{\"translations\":{}}");
            var set = config.Sets[0];
            set.SetSources("en", set.Sources.Single(s => s.Language == "en").Sources.Concat(new[] {
                new LocalizationSourceReference("resources", address, LocalizationSourceKind.TextTable) }).ToArray());
            SaveConfig(); AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            Open();
            var library = Field<TranslationLibraryView>("translationLibrary");
            var archive = library.Library.Scopes.Single(s => s.Path == "Archive/Chapter03");
            var story = library.Library.Scopes.Single(s => s.Path == "Story/Chapter03");
            Assert.That(story.Table.Addresses.Keys, Is.EquivalentTo(new[] { "en", "ru" }));
            Assert.That(archive.Table.Addresses.Keys, Is.EquivalentTo(new[] { "en" }));
            Field<PopupField<TranslationTableLibrary.Scope>>("libraryScope").value = archive;
            Assert.That(Field<ListView>("textEntries").itemsSource.Count, Is.Zero);
            Field<TextField>("newTextKey").value = "archived";
            var add = Field<Button>("addTextKey");
            using var submit = NavigationSubmitEvent.GetPooled(); submit.target = add; add.SendEvent(submit);
            Assert.That(File.ReadAllText(path), Does.Contain("archived"));
            Assert.That(File.ReadAllText(PathFor("en").Replace("Common.json", "Story/Chapter03.json")), Does.Not.Contain("archived"));
        }

        [Test] public void AddingAnotherKeyClosesThePreviousSelectionBeforeReload()
        {
            Open();
            view.SelectEntry(entry);
            Assert.That(view.AddEntry("second"), Is.True);
            Assert.That(view.SelectedEntryId, Is.EqualTo(config.Sets[0].Entries.Single(item => item.Key == "second").Id));
            Assert.That(view.HasPendingChanges, Is.False);
            Assert.That(view.AddEntry("third"), Is.True);
            Assert.That(view.SelectedEntryId, Is.EqualTo(config.Sets[0].Entries.Single(item => item.Key == "third").Id));
        }

        [Test] public void RenamingAndSavingTranslationsFromUiKeepsIdentityAndNativeUndoRestoresBoth()
        {
            Open(); view.SelectEntry(entry);
            Field<TextField>("entryKey").value = "welcome"; Field<TextField>("translation_ru").value = "Привет";
            Assert.That(view.HasPendingChanges, Is.True); Assert.That(config.Sets[0].Entries[0].Key, Is.EqualTo("hello"));
            Assert.That(view.SaveChanges(), Is.True); Assert.That(view.HasPendingChanges, Is.False);
            Assert.That(config.Sets[0].Entries[0].Id, Is.EqualTo(entry)); Assert.That(config.Sets[0].Entries[0].Key, Is.EqualTo("welcome"));
            Assert.That(File.ReadAllText(PathFor("ru")), Does.Contain("Привет")); Assert.That(Field<TextField>("entryKey").value, Is.EqualTo("welcome"));
            Undo.PerformUndo(); Assert.That(Field<TextField>("entryKey").value, Is.EqualTo("hello")); Assert.That(Field<TextField>("translation_ru").value, Is.Empty);
            Undo.PerformRedo(); Assert.That(Field<TextField>("translation_ru").value, Is.EqualTo("Привет"));
        }
        [Test] public void FallbackPreviewDoesNotFillTheMissingDirectTranslationOrWriteOnSelection()
        {
            byte[] before = File.ReadAllBytes(PathFor("ru")); Open(); view.SelectEntry(entry);
            Assert.That(Field<TextField>("translation_ru").value, Is.Empty);
            Assert.That(Field<Label>("translationFallback_ru").text, Does.Contain("en: Hello"));
            Assert.That(view.HasPendingChanges, Is.False); Assert.That(Field<Button>("saveText").enabledSelf, Is.False);
            Assert.That(File.ReadAllBytes(PathFor("ru")), Is.EqualTo(before));
        }
        [UnityTest] public IEnumerator ClearingTheFieldPreviewsTheSameFallbackAsTheRuntime()
        {
            Open(); view.SelectEntry(entry);
            var english = Field<TextField>("translation_en");
            var russian = Field<TextField>("translation_ru");
            var hint = Field<Label>("translationFallback_ru");
            russian.value = "Привет";
            Assert.That(hint.style.display.value, Is.EqualTo(DisplayStyle.None));
            russian.value = "";
            english.value = "Continue";
            Assert.That(hint.text, Does.Contain("en: Continue"));
            english.value = "";
            Assert.That(hint.text, Is.EqualTo("Translation unavailable"));
            english.value = "Continue";
            russian.value = "  ";
            Assert.That(hint.text, Does.Contain("Whitespace only"));
            Assert.That(view.SaveChanges(), Is.True);
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            using (var runtime = new LocalizationRuntime(config))
            {
                var ready = runtime.InitializeAsync("ru");
                float deadline = Time.realtimeSinceStartup + 15;
                while (!ready.IsCompleted && Time.realtimeSinceStartup < deadline) yield return null;
                Assert.That(ready.IsCompleted, Is.True, "Runtime initialization timed out.");
                ready.GetAwaiter().GetResult();
                Assert.That(runtime.GetChannel().TryGetText("hello", out var result), Is.True);
                Assert.That(result.Text, Is.EqualTo("  ")); Assert.That(result.Language, Is.EqualTo("ru"));
            }

            Field<TextField>("translation_ru").value = "";
            Assert.That(Field<Label>("translationFallback_ru").text, Does.Contain("en: Continue"));
            Assert.That(view.SaveChanges(), Is.True);
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            using (var runtime = new LocalizationRuntime(config))
            {
                var ready = runtime.InitializeAsync("ru");
                float deadline = Time.realtimeSinceStartup + 15;
                while (!ready.IsCompleted && Time.realtimeSinceStartup < deadline) yield return null;
                Assert.That(ready.IsCompleted, Is.True, "Runtime initialization timed out.");
                ready.GetAwaiter().GetResult();
                Assert.That(runtime.GetChannel().TryGetText("hello", out var result), Is.True);
                Assert.That(result.Text, Is.EqualTo("Continue")); Assert.That(result.Language, Is.EqualTo("en"));
            }
        }

        [Test] public void ExternalEditBlocksSaveKeepsTypedTextAndNeedsExplicitDiscardToReload()
        {
            Open(); view.SelectEntry(entry); Field<TextField>("translation_en").value = "Typed";
            File.WriteAllText(PathFor("en"), "{\"translations\":{\"hello\":\"External\"}}");
            Assert.That(view.SaveChanges(), Is.False); Assert.That(Field<TextField>("translation_en").value, Is.EqualTo("Typed"));
            Assert.That(view.HasPendingChanges, Is.True); Assert.That(view.Reload(), Is.False);
            Assert.That(File.ReadAllText(PathFor("en")), Does.Contain("External"));
            Assert.That(view.Reload(true), Is.True); Assert.That(Field<TextField>("translation_en").value, Is.EqualTo("External"));
        }
        [Test] public void MissingDestinationDoesNotWriteIntoFallbackOrLoseOtherLanguages()
        {
            config.Sets[0].RemoveSources("ru"); SaveConfig(); Open(); view.SelectEntry(entry);
            byte[] before = File.ReadAllBytes(PathFor("en")); Field<TextField>("translation_ru").value = "Привет";
            Assert.That(view.SaveChanges(), Is.False); Assert.That(Field<HelpBox>("textMessage").text, Does.Contain("source"));
            Assert.That(File.ReadAllBytes(PathFor("en")), Is.EqualTo(before));
        }
        [Test] public void RegisteringExternalKeyKeepsSourceBytesAndGeneratesStableIdentity()
        {
            byte[] bytes = File.ReadAllBytes(PathFor("en")); Open(); Assert.That(Field<ListView>("unregisteredText").itemsSource.Count, Is.EqualTo(1));
            Assert.That(view.AddEntry("external"), Is.True); string id = view.SelectedEntryId;
            Assert.That(config.Sets[0].Entries.Single(e => e.Key == "external").Id, Is.EqualTo(id));
            Assert.That(Field<TextField>("translation_en").value, Is.EqualTo("Register me")); Assert.That(File.ReadAllBytes(PathFor("en")), Is.EqualTo(bytes));
            Undo.PerformUndo(); Assert.That(config.Sets[0].Entries.Any(e => e.Key == "external"), Is.False);
            Undo.PerformRedo(); Assert.That(config.Sets[0].Entries.Single(e => e.Key == "external").Id, Is.EqualTo(id));
        }
        [Test] public void RegisteringAmbiguousExternalKeyDoesNotPublishBrokenDefinition()
        {
            string address = Path.GetFileName(root) + "Duplicate";
            File.WriteAllText(root + "/Resources/" + address + ".json", "{\"translations\":{\"external\":\"Duplicate\"}}");
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            var set = config.Sets[0]; set.SetSources("en", set.Sources.Single(s => s.Language == "en").Sources.Concat(new[] { new LocalizationSourceReference("resources", address, LocalizationSourceKind.TextTable) }).ToArray()); SaveConfig();
            Open(); Assert.That(view.AddEntry("external"), Is.False); Assert.That(config.Sets[0].Entries.Any(e => e.Key == "external"), Is.False);
            Assert.That(Field<HelpBox>("textMessage").text, Does.Contain("Duplicate key"));
        }
        [Test] public void MoveRetainsIdentityAndTranslationsAcrossSets()
        {
            var destination = config.AddSet("Dialogue"); string setId = destination.Id;
            config.MainChannel.IncludeSet(setId); SaveConfig();
            using (var create = new LocalizationProjectEdit(config, setId))
            {
                foreach (string language in new[] { "en", "ru" }) create.CreateTextSource(setId, language, root + "/Resources/" + Path.GetFileName(root) + language + ".json");
                create.Commit();
            }
            Open(); view.SelectEntry(entry); Assert.That(view.MoveEntry(setId), Is.True, Field<HelpBox>("textMessage").text);
            Assert.That(config.Sets[0].Entries.Any(e => e.Id == entry), Is.False); Assert.That(config.Sets.Single(s => s.Id == setId).Entries.Single().Id, Is.EqualTo(entry));
            Open(setId); view.SelectEntry(entry); Assert.That(Field<TextField>("translation_en").value, Is.EqualTo("Hello"));
            Assert.That(File.ReadAllText(PathFor("en")), Does.Not.Contain("hello"));
            Undo.PerformUndo(); Assert.That(config.Sets[0].Entries.Single().Id, Is.EqualTo(entry));
        }
        [Test] public void PendingEntryCannotBeReplacedByAnotherSelectionOrRegistration()
        {
            string other = config.Sets[0].AddEntry("other").Id; SaveConfig(); Open(); view.SelectEntry(entry);
            Field<TextField>("translation_en").value = "Pending";
            Assert.Throws<InvalidOperationException>(() => view.SelectEntry(other)); Assert.That(view.AddEntry("new"), Is.False);
            Assert.That(view.SelectedEntryId, Is.EqualTo(entry)); Assert.That(Field<TextField>("translation_en").value, Is.EqualTo("Pending"));
        }
        [Test] public void MovePickerLetsUserChooseBetweenMultipleDestinationSources()
        {
            var destination = config.AddSet("Dialogue"); string setId = destination.Id;
            config.MainChannel.IncludeSet(setId); SaveConfig();
            string prefix = Path.GetFileName(root);
            using (var create = new LocalizationProjectEdit(config, setId))
            {
                create.CreateTextSource(setId, "en", root + "/Resources/" + prefix + "First.json");
                create.CreateTextSource(setId, "en", root + "/Resources/" + prefix + "Second.json");
                create.CreateTextSource(setId, "ru", root + "/Resources/" + prefix + "Ru.json");
                create.Commit();
            }
            Open(); view.SelectEntry(entry);
            Field<DropdownField>("moveTextDestination_en").value = prefix + "Second";
            var button = Field<Button>("moveText"); using var submit = NavigationSubmitEvent.GetPooled(); submit.target = button; button.SendEvent(submit);
            Assert.That(config.Sets.Single(s => s.Id == setId).Entries.Single().Id, Is.EqualTo(entry));
            Assert.That(File.ReadAllText(root + "/Resources/" + prefix + "Second.json"), Does.Contain("Hello"));
            Assert.That(File.ReadAllText(root + "/Resources/" + prefix + "First.json"), Does.Not.Contain("hello"));
        }
        [Test] public void CorrectedRetryDoesNotCommitAValueRevertedAfterTheFailedAttempt()
        {
            string extra = Path.GetFileName(root) + "Extra";
            File.WriteAllText(PathFor("ru"), "{\"translations\":{}}");
            File.WriteAllText(root + "/Resources/" + extra + ".json", "{\"translations\":{}}");
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            var set = config.Sets[0]; set.SetSources("ru", set.Sources.Single(s => s.Language == "ru").Sources.Concat(new[] { new LocalizationSourceReference("resources", extra, LocalizationSourceKind.TextTable) }).ToArray()); SaveConfig();
            Open(); view.SelectEntry(entry); Field<TextField>("translation_en").value = "Unwanted"; Field<TextField>("translation_ru").value = "Привет";
            Assert.That(view.SaveChanges(), Is.False);
            Field<TextField>("translation_en").value = "Hello";
            Field<DropdownField>("translationDestination_ru").value = "SimplyLocalize/Translations/ru/Common";
            Assert.That(view.SaveChanges(), Is.True); Assert.That(Field<TextField>("translation_en").value, Is.EqualTo("Hello"));
            Assert.That(Field<TextField>("translation_ru").value, Is.EqualTo("Привет"));
        }
        private ListView Search(string term)
        {
            Field<UnityEditor.UIElements.ToolbarSearchField>("textSearch").value = term;
            return Field<ListView>("textEntries");
        }

        private void OpenFirstMatch()
        {
            var search = Field<UnityEditor.UIElements.ToolbarSearchField>("textSearch");
            using var enter = KeyDownEvent.GetPooled(new Event { type = EventType.KeyDown, keyCode = KeyCode.Return });
            enter.target = search; search.SendEvent(enter);
        }

        [Test] public void SearchFindsDirectTextInAnySetAndSavesDraftsTogether()
        {
            var other = config.AddSet("Dialogue");
            string otherId = other.AddEntry("hello").Id;
            config.MainChannel.IncludeSet(other.Id); SaveConfig();
            string address = root + "/Resources/" + Path.GetFileName(root) + "Ru.json";
            using (var create = new LocalizationProjectEdit(config, other.Id))
            { create.CreateTextSource(other.Id, "ru", address); create.Commit(); }
            File.WriteAllText(address, "{\"translations\":{\"hello\":\"Продолжить игру\"}}");
            File.WriteAllText(PathFor("ru"), "{\"translations\":{\"hello\":\"Начать новую игру\"}}");
            Open();
            Assert.That(Search("игру").itemsSource.Count, Is.EqualTo(2));
            Assert.That(Search("продолжить").itemsSource.Count, Is.EqualTo(1)); OpenFirstMatch();
            Assert.That(view.SelectedEntryId, Is.EqualTo(otherId));
            Field<TextField>("translation_ru").value = "Más tarde";
            Search(entry); OpenFirstMatch();
            Assert.That(view.SelectedEntryId, Is.EqualTo(entry));
            Field<TextField>("translation_en").value = "再開";
            Assert.That(Search("tarde").itemsSource.Count, Is.EqualTo(1)); OpenFirstMatch();
            Assert.That(Field<TextField>("translation_ru").value, Is.EqualTo("Más tarde"));
            Assert.That(Search("再開").itemsSource.Count, Is.EqualTo(1)); OpenFirstMatch();
            Assert.That(Field<TextField>("translation_en").value, Is.EqualTo("再開"));
            Assert.That(File.ReadAllText(address), Does.Contain("Продолжить"));
            using var saveKey = KeyDownEvent.GetPooled(new Event { type = EventType.KeyDown, keyCode = KeyCode.S, modifiers = EventModifiers.Control });
            saveKey.target = view; view.SendEvent(saveKey);
            Assert.That(view.HasPendingChanges, Is.False, Field<HelpBox>("textMessage").text);
            Assert.That(File.ReadAllText(address), Does.Contain("Más tarde"));
            Assert.That(File.ReadAllText(PathFor("en")), Does.Contain("再開"));
            Assert.That(Search(Guid.NewGuid().ToString("D")).itemsSource.Count, Is.Zero);
            Assert.That(Field<Label>("entrySearchStatus").text, Does.Contain("ID unavailable"));
        }

        [Test] public void TranslatedRowsReadSourcesOnceAndRefreshAfterExternalEdit()
        {
            var reader = new CountingReader();
            Open(reader: reader);
            Assert.That(Search("こんにちは").itemsSource.Count, Is.EqualTo(1));
            int loaded = reader.Reads;
            Assert.That(Search("á").itemsSource.Count, Is.EqualTo(1));
            Assert.That(Search("無").itemsSource.Count, Is.Zero);
            Assert.That(reader.Reads, Is.EqualTo(loaded));
            reader.Value = "再挑戦"; LocalizationEditorReaders.Invalidate();
            Assert.That(Search("再挑戦").itemsSource.Count, Is.EqualTo(1));
            Assert.That(Search("こんにちは").itemsSource.Count, Is.Zero);
        }

        [Test] public void SearchRanksExactTextAndShowsOnlyDirectLanguages()
        {
            var extra = config.AddSet("Dialogue");
            string fromOtherSet = extra.AddEntry("hello").Id;
            string partial = config.Sets[0].AddEntry("UI/ContinueHint").Id;
            config.MainChannel.IncludeSet(extra.Id); SaveConfig();
            File.WriteAllText(PathFor("en"), "{\"translations\":{\"hello\":\"Continue\",\"UI/ContinueHint\":\"Continue playing\"}}");
            File.WriteAllText(PathFor("ru"), "{\"translations\":{\"UI/ContinueHint\":\"Continue playing\"}}");
            var index = new ChannelEntrySearch(config, config.MainChannelId, LocalizationEntryKind.Text, null);
            var hits = index.Find("continue");
            Assert.That(hits.Select(h => h.Entry.Id), Is.EqualTo(new[] { entry, partial }));
            Assert.That(hits[0].Language, Is.EqualTo("en"));
            Assert.That(index.Find("hello").Count, Is.EqualTo(2));
            var stringField = new ChannelEntrySearch(config, config.MainChannelId, LocalizationEntryKind.Text, null, config.Sets[0].Id);
            Assert.That(stringField.Find("hello").Single().Entry.Id, Is.EqualTo(entry));
            Assert.That(stringField.Find(fromOtherSet), Is.Empty);
            Assert.That(index.Find(Guid.Parse(fromOtherSet).ToString("D").ToUpperInvariant()).Single().Entry.Id, Is.EqualTo(fromOtherSet));
        }

        [Test] public void SourceFailureIsVisibleAndMetadataSearchStillWorks()
        {
            File.WriteAllText(PathFor("ru"), "{invalid");
            Open();
            Assert.That(Search("unrelated").itemsSource.Count, Is.Zero);
            Assert.That(Field<Label>("entrySearchStatus").text, Does.Contain("Cannot read"));
            Assert.That(Search("hello").itemsSource.Count, Is.EqualTo(1));
        }

        private sealed class CountingReader : ILocalizationEditorTextReader
        {
            internal int Reads;
            internal string Value = "こんにちは";
            public LocalizationEditorTextSource Read(LocalizationSourceReference source)
            {
                Reads++;
                return new LocalizationEditorTextSource(new Dictionary<string, string> { ["hello"] =
                    source.Address.Contains("/ru/") ? Value : "más" });
            }
        }

        [UnityTest] public IEnumerator ThousandsOfEntriesUseVirtualizedRowsAndSearchOnlyChangesEditorSelection()
        {
            for (int i = 0; i < 2500; i++) config.Sets[0].AddEntry("key_" + i.ToString("D4")); SaveConfig(); Open();
            yield return null; yield return null;
            var list = Field<ListView>("textEntries"); Assert.That(list.itemsSource.Count, Is.EqualTo(2501));
            Assert.That(list.virtualizationMethod, Is.EqualTo(CollectionVirtualizationMethod.FixedHeight));
            Assert.That(list.Query<Label>().ToList().Count, Is.LessThan(100));
            Field<UnityEditor.UIElements.ToolbarSearchField>("textSearch").value = "key_2499";
            Assert.That(list.itemsSource.Count, Is.EqualTo(1)); Assert.That(config.MainChannel.DefaultLanguage, Is.EqualTo("en"));
        }
        [Test] public void CustomReaderAllowsPreviewAndMetadataRegistrationWithoutAnImplicitWriter()
        {
            foreach (string code in new[] { "en", "ru" }) config.Sets[0].SetSources(code, new LocalizationSourceReference("external", code, LocalizationSourceKind.TextTable)); SaveConfig();
            Open(reader: new Reader()); view.SelectEntry(entry);
            Assert.That(Field<TextField>("translation_en").value, Is.EqualTo("External reader")); Assert.That(Field<TextField>("translation_en").enabledSelf, Is.False);
            Assert.That(view.AddEntry("new"), Is.True); Assert.That(config.Sets[0].Entries.Any(e => e.Key == "new"), Is.True);
        }
        [Test] public void TranslatorNoteIsAnExplicitPendingEditAndUndoRestoresIt()
        {
            Open(); view.SelectEntry(entry); Field<TextField>("entryDescription").value = "Menu greeting";
            Assert.That(view.HasPendingChanges, Is.True); Assert.That(LocalizationProjectNotes.Load(config), Is.Empty);
            Assert.That(view.SaveChanges(), Is.True); Assert.That(LocalizationProjectNotes.Load(config)[entry], Is.EqualTo("Menu greeting"));
            Undo.PerformUndo(); Assert.That(Field<TextField>("entryDescription").value, Is.Empty);
            Undo.PerformRedo(); Assert.That(Field<TextField>("entryDescription").value, Is.EqualTo("Menu greeting"));
        }
        private sealed class Reader : ILocalizationEditorTextReader
        { public LocalizationEditorTextSource Read(LocalizationSourceReference source) => new(new Dictionary<string, string> { ["hello"] = "External reader" }); }
        private sealed class TextHost : EditorWindow { }
    }
}
