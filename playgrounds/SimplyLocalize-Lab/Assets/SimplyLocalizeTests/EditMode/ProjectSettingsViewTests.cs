using System;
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
using UnityEngine.UIElements;

namespace SimplyLocalize.Tests
{
    public class ProjectSettingsViewTests
    {
        private string root;
        private LocalizationProjectConfig config;
        private EditorWindow host;
        private HashSet<int> priorUndo;
        [SetUp] public void Setup()
        {
            root = "Assets/SimplyLocalizeSettingsView_" + Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(root); AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            config = LocalizationProjectAuthoring.Create(new[] { "en", "ru" }, "en", "en", root + "/Project.asset", false);
            priorUndo = new HashSet<int>(Resources.FindObjectsOfTypeAll<LocalizationProjectUndo>().Select(r => r.GetInstanceID()));
            host = ScriptableObject.CreateInstance<SettingsHost>(); host.ShowUtility();
        }
        [TearDown] public void Cleanup()
        {
            if (host != null) host.Close();
            if (priorUndo != null) foreach (var record in Resources.FindObjectsOfTypeAll<LocalizationProjectUndo>().Where(r => !priorUndo.Contains(r.GetInstanceID()))) record.Dispose();
            AssetDatabase.DeleteAsset(root);
        }
        private void Open(Action<string> languages = null)
        { host.rootVisualElement.Clear(); host.rootVisualElement.Add(new ProjectSettingsView(config, editLanguages: languages)); }
        private T Field<T>(string name) where T : VisualElement => host.rootVisualElement.Q<T>(name);
        private void Click(string name)
        { var button = Field<Button>(name); Assert.That(button, Is.Not.Null); using var submit = NavigationSubmitEvent.GetPooled(); submit.target = button; button.SendEvent(submit); }
        private void Save() { EditorUtility.SetDirty(config); AssetDatabase.SaveAssetIfDirty(config); }

        [Test] public void LanguagePacksAreOptInAndTemplateChoicesDoNotModifyProjectLanguages()
        {
            Open();
            Assert.IsFalse(Field<Toggle>("enableLanguagePacks").value);
            Assert.AreEqual(DisplayStyle.None, Field<VisualElement>("languagePackForm").style.display.value);
            Assert.IsFalse(Field<Button>("showPackFolder").enabledSelf);
            Field<Toggle>("enableLanguagePacks").value = true;
            Assert.IsTrue(config.EnableLanguagePacks);
            Assert.IsFalse(EditorUtility.IsDirty(config));
            Assert.IsTrue(Field<Button>("showPackFolder").enabledSelf);
            Assert.AreEqual(DisplayStyle.Flex, Field<VisualElement>("languagePackForm").style.display.value);
            Assert.AreEqual(DisplayStyle.None, Field<VisualElement>("languagePackOptions").style.display.value);
            Field<TextField>("languagePackCode").value = "pl";
            Assert.AreEqual("pl-community", Field<TextField>("languagePackId").value);
            Assert.AreEqual("pl-community.slang.json", Field<Label>("languagePackFilename").text);
            Assert.IsNotEmpty(Field<TextField>("languagePackDisplayName").value);
            Field<DropdownField>("languagePackFallback").value = "ru";
            Assert.AreEqual("ru", Field<DropdownField>("languagePackSample").value);
            Field<DropdownField>("languagePackMode").index = 1;
            Assert.AreEqual("en", Field<DropdownField>("languagePackTarget").value);
            Assert.AreEqual(DisplayStyle.None, Field<TextField>("languagePackCode").style.display.value);
            Assert.AreEqual(DisplayStyle.Flex, Field<DropdownField>("languagePackTarget").style.display.value);
            Assert.AreEqual("en-community", Field<TextField>("languagePackId").value);
            Assert.IsFalse(config.Languages.Any(l => l.Code == "pl"));
            Click("exportLanguagePack");
            Assert.That(Field<HelpBox>("languagePackStatus").text, Does.Contain("no registered text"));
            Undo.PerformUndo();
            Assert.IsFalse(config.EnableLanguagePacks);
            Assert.IsFalse(Field<Toggle>("enableLanguagePacks").value);
        }

        [Test] public void PackDraftCanBePreparedBeforeEnablingAndSurvivesSettingsRefresh()
        {
            Open();
            Field<Foldout>("languagePackDetails").value = true;
            Field<TextField>("languagePackCode").value = "pl";
            Field<Foldout>("languagePackAdvanced").value = true;
            Assert.AreEqual(DisplayStyle.Flex, Field<VisualElement>("languagePackOptions").style.display.value);
            Field<DropdownField>("languagePackSample").value = "ru";
            Field<TextField>("languagePackId").value = "community-pl";
            Field<TextField>("languagePackDisplayName").value = "Polski (PL)";
            Assert.IsFalse(config.EnableLanguagePacks);
            Field<Toggle>("enableLanguagePacks").value = true;
            Assert.IsTrue(Field<Foldout>("languagePackAdvanced").value);
            Assert.AreEqual("pl", Field<TextField>("languagePackCode").value);
            Assert.AreEqual("Polski (PL)", Field<TextField>("languagePackDisplayName").value);
            Assert.AreEqual("ru", Field<DropdownField>("languagePackSample").value);
            Assert.AreEqual("community-pl.slang.json", Field<Label>("languagePackFilename").text);
            Field<Foldout>("languagePackDetails").value = false;
            Field<Toggle>("autoDetectLanguage").value = true;
            Assert.IsFalse(Field<Foldout>("languagePackDetails").value);
            Assert.IsTrue(config.EnableLanguagePacks);
        }

        [Test] public void LegacyDataTypesRemainReadableButAreNotOfferedForNewProjects()
        {
            Assert.That(typeof(LocalizationConfig).GetCustomAttributes(typeof(CreateAssetMenuAttribute), false), Is.Empty);
            Assert.That(typeof(LanguageProfile).GetCustomAttributes(typeof(CreateAssetMenuAttribute), false), Is.Empty);
            Assert.That(typeof(LocalizationProjectConfig).GetCustomAttributes(typeof(CreateAssetMenuAttribute), false), Has.Length.EqualTo(1));
            var legacy = ScriptableObject.CreateInstance<LocalizationConfig>();
            try
            {
                legacy.resourcesBasePath = "UserContent"; legacy.loadTextData = false;
                string path = root + "/Legacy.asset"; AssetDatabase.CreateAsset(legacy, path); AssetDatabase.SaveAssetIfDirty(legacy);
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
                var restored = AssetDatabase.LoadAssetAtPath<LocalizationConfig>(path);
                Assert.That(restored.resourcesBasePath, Is.EqualTo("UserContent")); Assert.That(restored.loadTextData, Is.False);
            }
            finally { if (!EditorUtility.IsPersistent(legacy)) UnityEngine.Object.DestroyImmediate(legacy); }
        }

        [Test] public void GameViewPreferencesPersistWithoutEditingProjectDataOrUndoHistory()
        {
            string enabledKey = GameViewLanguageDropdown.EnabledPrefKey, positionKey = GameViewLanguageDropdown.PositionPrefKey;
            bool hadEnabled = EditorPrefs.HasKey(enabledKey), enabled = EditorPrefs.GetBool(enabledKey, true);
            bool hadPosition = EditorPrefs.HasKey(positionKey); int position = EditorPrefs.GetInt(positionKey, 2);
            var before = Directory.GetFiles(root, "*", SearchOption.AllDirectories).ToDictionary(p => p, File.ReadAllBytes);
            int records = Resources.FindObjectsOfTypeAll<LocalizationProjectUndo>().Length;
            try
            {
                EditorPrefs.SetBool(enabledKey, false); EditorPrefs.SetInt(positionKey, (int)GameViewLanguageDropdown.Position.Right); Open();
                Assert.That(Field<EnumField>("gameViewLanguagePosition").enabledSelf, Is.False);
                Field<Toggle>("showGameViewLanguage").value = true;
                Assert.That(Field<EnumField>("gameViewLanguagePosition").enabledSelf, Is.True);
                Field<EnumField>("gameViewLanguagePosition").value = GameViewLanguageDropdown.Position.Left; Open();
                Assert.That(Field<Toggle>("showGameViewLanguage").value, Is.True);
                Assert.That(Field<EnumField>("gameViewLanguagePosition").value, Is.EqualTo(GameViewLanguageDropdown.Position.Left));
                Assert.That(Resources.FindObjectsOfTypeAll<LocalizationProjectUndo>().Length, Is.EqualTo(records));
                Assert.That(EditorUtility.IsDirty(config), Is.False);
                foreach (var file in before) Assert.That(File.ReadAllBytes(file.Key), Is.EqualTo(file.Value));
            }
            finally
            {
                if (hadEnabled) EditorPrefs.SetBool(enabledKey, enabled); else EditorPrefs.DeleteKey(enabledKey);
                if (hadPosition) EditorPrefs.SetInt(positionKey, position); else EditorPrefs.DeleteKey(positionKey);
            }
        }

        [Test] public void NewChannelIsIndependentAndChangingItsModeOrNameKeepsIdentity()
        {
            Open(); Field<TextField>("newChannelName").value = "Voice"; Click("addChannel");
            var voice = config.Channels.Single(c => c.Name == "Voice"); string id = voice.Id;
            Assert.That(voice.Mode, Is.EqualTo(LocalizationChannelMode.Independent)); Assert.That(voice.SetIds, Is.Empty);
            Field<TextField>("channelName_" + id).value = "Speech";
            Field<EnumField>("channelMode_" + id).value = LocalizationChannelMode.FollowMain;
            Assert.That(config.Channels.Single(c => c.Id == id).Name, Is.EqualTo("Speech"));
            Assert.That(config.Channels.Single(c => c.Id == id).Mode, Is.EqualTo(LocalizationChannelMode.FollowMain));
            Assert.That(Field<EnumField>("channelMode_" + config.MainChannelId), Is.Null);
            Undo.PerformUndo(); Assert.That(config.Channels.Single(c => c.Id == id).Mode, Is.EqualTo(LocalizationChannelMode.Independent));
        }
        [Test] public void SetMembershipDefaultAndStartupAreIndependentPoliciesAndUndoRefreshesUi()
        {
            Open(); Field<TextField>("newSetName").value = "Chapter"; Click("addSet");
            string set = config.Sets.Single(s => s.Name == "Chapter").Id, main = config.MainChannelId;
            Assert.That(config.MainChannel.SetIds, Does.Not.Contain(set));
            Field<DropdownField>("setLoading_" + main + "_" + set).value = "When needed";
            Assert.That(config.MainChannel.StartupSetIds, Does.Not.Contain(set));
            Field<DropdownField>("defaultSet_" + main).value = set;
            Field<DropdownField>("setLoading_" + main + "_" + set).value = "At startup";
            Assert.That(config.MainChannel.StartupSetIds, Does.Contain(set));
            Undo.PerformUndo(); Assert.That(Field<DropdownField>("setLoading_" + main + "_" + set).value, Is.EqualTo("When needed"));
            Field<DropdownField>("setLoading_" + main + "_" + set).value = "Not connected";
            Assert.That(config.MainChannel.SetIds, Does.Contain(set)); Assert.That(Field<HelpBox>("settingsMessage").text, Does.Contain("default"));
        }
        [Test] public void RemovingBoundSetIsRejectedAndRemovingChannelKeepsSetsAndFiles()
        {
            string common = config.Sets[0].Id, voice = config.AddChannel("Voice", new[] { "en" }).Id;
            config.Channels.Single(c => c.Id == voice).IncludeSet(common); Save(); Open();
            Click("removeSet_" + common); Assert.That(config.Sets.Count, Is.EqualTo(1)); Assert.That(Field<HelpBox>("settingsMessage"), Is.Not.Null);
            Click("removeChannel_" + voice); Assert.That(config.Channels.Count, Is.EqualTo(1)); Assert.That(config.Sets[0].Id, Is.EqualTo(common));
            Assert.That(File.Exists(root + "/Resources/SimplyLocalize/Translations/en/Common.json"), Is.True);
            Assert.That(Field<Button>("removeChannel_" + config.MainChannelId), Is.Null);
        }
        [Test] public void ResourcesPickerValidatesTheFileAndKeepsExistingSources()
        {
            string set = config.Sets[0].Id; Open();
            var common = AssetDatabase.LoadAssetAtPath<TextAsset>(root + "/Resources/SimplyLocalize/Translations/en/Common.json");
            Assert.That(Field<Button>("addSource_" + set).enabledSelf, Is.False);
            Field<ObjectField>("sourceAsset_" + set).value = common; Click("addSource_" + set);
            Assert.That(Field<HelpBox>("settingsMessage").text, Does.Contain("already connected"));

            string path = root + "/External.json";
            File.WriteAllText(path, "{}"); AssetDatabase.ImportAsset(path);
            Field<ObjectField>("sourceAsset_" + set).value = AssetDatabase.LoadAssetAtPath<TextAsset>(path);
            Assert.That(Field<Button>("addSource_" + set).enabledSelf, Is.False);
            Assert.That(Field<HelpBox>("sourceFileMessage_" + set).text, Does.Contain("Resources folder"));
            Assert.That(config.Sets[0].Sources.Single(s => s.Language == "en").Sources.Count, Is.EqualTo(1));

            path = root + "/Resources/More.json";
            File.WriteAllText(path, "{\"translations\":{\"hello\":\"Hello\"}}"); AssetDatabase.ImportAsset(path);
            Field<ObjectField>("sourceAsset_" + set).value = AssetDatabase.LoadAssetAtPath<TextAsset>(path); Click("addSource_" + set);
            var added = config.Sets[0].Sources.Single(s => s.Language == "en").Sources.Last();
            Assert.That(added.Address, Is.EqualTo("More")); Assert.That(added.Kind, Is.EqualTo(LocalizationSourceKind.TextTable));
            Undo.PerformUndo(); Assert.That(config.Sets[0].Sources.Single(s => s.Language == "en").Sources.Count, Is.EqualTo(1));
        }
        [Test] public void AssetTableAndCustomProviderUseSeparateForms()
        {
            string set = config.Sets[0].Id; Open();
            var table = ScriptableObject.CreateInstance<LocalizationAssetTable>();
            AssetDatabase.CreateAsset(table, root + "/Resources/" + Path.GetFileName(root) + ".asset");
            Field<ObjectField>("sourceAsset_" + set).value = table; Click("addSource_" + set);
            Assert.That(config.Sets[0].Sources.Single(s => s.Language == "en").Sources.Last().Kind, Is.EqualTo(LocalizationSourceKind.AssetTable));

            Field<DropdownField>("sourceDelivery_" + set).value = "Custom provider";
            Assert.That(Field<ObjectField>("sourceAsset_" + set).parent.style.display.value, Is.EqualTo(DisplayStyle.None));
            Field<TextField>("sourceProvider_" + set).value = "game-mods";
            Field<TextField>("sourceAddress_" + set).value = "external-dialogue"; Click("addCustomSource_" + set);
            var custom = config.Sets[0].Sources.Single(s => s.Language == "en").Sources.Last();
            Assert.That(custom.ProviderId, Is.EqualTo("game-mods")); Assert.That(custom.Address, Is.EqualTo("external-dialogue"));
        }
        [Test] public void WhenNeededSettingsAndOptionalPreloaderUseTheSelectedChannelAndSet()
        {
            string voice = config.AddChannel("Voice", new[] { "ru" }).Id;
            string chapter = config.AddSet("Chapter").Id;
            Save(); Open();
            string route = voice + "_" + chapter;
            Field<DropdownField>("setLoading_" + route).value = "When needed";
            Assert.That(Field<DropdownField>("sourceLanguage_" + chapter).value, Is.EqualTo("ru"));
            Field<DropdownField>("sourceLanguage_" + chapter).value = "en";
            Field<DropdownField>("sourceDelivery_" + chapter).value = "Addressables";
            Assert.That(Field<VisualElement>("sceneBinding_" + route), Is.Null);
            var saved = EditorProjectSelection.Current;
            var go = new GameObject("Optional preloader");
            go.SetActive(false);
            UnityEditor.Editor inspector = null;
            try
            {
                EditorProjectSelection.Select(config);
                var scope = go.AddComponent<Components.LocalizedContentSetScope>();
                inspector = UnityEditor.Editor.CreateEditor(scope);
                var form = inspector.CreateInspectorGUI();
                host.rootVisualElement.Add(form);
                form.Query<DropdownField>().ToList()[0].value = voice;
                var picker = form.Query<DropdownField>().ToList()[1];
                Assert.That(picker.choices, Does.Contain(chapter));
                picker.value = chapter;
                Assert.That(scope.ChannelId, Is.EqualTo(voice));
                Assert.That(scope.SetId, Is.EqualTo(chapter));
                Open();
                Assert.That(Field<DropdownField>("sourceLanguage_" + chapter).value, Is.EqualTo("en"));
                Assert.That(Field<DropdownField>("sourceDelivery_" + chapter).value, Is.EqualTo("Addressables"));
            }
            finally
            {
                host.rootVisualElement.Clear();
                if (inspector != null) UnityEngine.Object.DestroyImmediate(inspector);
                UnityEngine.Object.DestroyImmediate(go);
                EditorProjectSelection.Select(saved?.Config, saved?.ChannelId, saved?.SetId);
            }
        }
        [Test] public void LanguageActionTargetsChannelWithoutSelectingInspectorAndInitUndoWorks()
        {
            string selected = null; var before = Selection.activeObject; Open(id => selected = id);
            Click("editLanguages_" + config.MainChannelId); Assert.That(selected, Is.EqualTo(config.MainChannelId)); Assert.That(Selection.activeObject, Is.SameAs(before));
            Field<Toggle>("autoDetectLanguage").value = true; Assert.That(config.AutoDetectLanguage, Is.True);
            Undo.PerformUndo(); Assert.That(Field<Toggle>("autoDetectLanguage").value, Is.False);
        }
        private sealed class SettingsHost : EditorWindow { }
    }
}
