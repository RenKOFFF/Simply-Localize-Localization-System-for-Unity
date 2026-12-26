using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using SimplyLocalize.Editor;
using SimplyLocalize.Editor.Data;
using SimplyLocalize.Editor.Windows;
using SimplyLocalize.Pluralization;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace SimplyLocalize.Tests
{
    public class ProjectLanguagesViewTests
    {
        private string root;
        private LocalizationProjectConfig config;
        private EditorWindow host;
        private HashSet<int> previousUndo;
        [SetUp] public void Setup()
        {
            root = "Assets/SimplyLocalizeLanguageView_" + Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(root); AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            config = LocalizationProjectAuthoring.Create(new[] { "en", "ru" }, "en", "en", root + "/Project.asset", false);
            previousUndo = new HashSet<int>(Resources.FindObjectsOfTypeAll<LocalizationProjectUndo>().Select(r => r.GetInstanceID()));
            host = ScriptableObject.CreateInstance<LanguageHost>(); host.ShowUtility();
        }
        [TearDown] public void Cleanup()
        {
            if (host != null) host.Close();
            if (previousUndo != null)
                foreach (var record in Resources.FindObjectsOfTypeAll<LocalizationProjectUndo>().Where(r => !previousUndo.Contains(r.GetInstanceID()))) record.Dispose();
            AssetDatabase.DeleteAsset(root);
        }
        private void Open(string channel = null, LocalizationPluralRules rules = null, Action<string> appearance = null)
        { host.rootVisualElement.Clear(); host.rootVisualElement.Add(new ProjectLanguagesView(config, host, channel, editAppearance: appearance, pluralRules: rules)); }
        private T Field<T>(string name) where T : VisualElement => host.rootVisualElement.Q<T>(name);
        private void Click(string name)
        {
            var button = Field<Button>(name); Assert.That(button, Is.Not.Null);
            using var submit = NavigationSubmitEvent.GetPooled(); submit.target = button; button.SendEvent(submit);
        }
        private void Save() { EditorUtility.SetDirty(config); AssetDatabase.SaveAssetIfDirty(config); }

        [Test] public void MigratedCommonOffersAnExplicitChoiceOnlyInMain()
        {
            Open();
            Assert.IsNull(Field<Toggle>("includeMainCommonJson"));
            var voice = config.AddChannel("Voice", new[] { "en" });
            config.Sets.Single().SetSources("en", new LocalizationSourceReference("addressables",
                "SimplyLocalize/Translations/en/Common", LocalizationSourceKind.TextTable, Guid.NewGuid().ToString("N")));
            Save();
            Open();
            var option = Field<Toggle>("includeMainCommonJson");
            Assert.IsNotNull(option);
            Assert.IsFalse(option.value);
            option.value = true;
            Field<ProjectLanguagesView>("projectLanguages").Refresh();
            Assert.IsTrue(Field<Toggle>("includeMainCommonJson").value);
            Open(voice.Id);
            Assert.IsNull(Field<Toggle>("includeMainCommonJson"));
        }

        [Test] public void LanguageReviewStartsInTheSelectedChannelAndCancelDoesNotWrite()
        {
            string voice = config.AddChannel("Voice", new[] { "en" }).Id;
            Save();
            Open(voice);
            var view = Field<ProjectLanguagesView>("projectLanguages");
            string path = root + "/Resources/SimplyLocalize/Translations/pl/Common.json";
            Assert.IsFalse(view.AddLanguage(LanguageCatalog.Find("pl")));
            var main = Field<Toggle>("languageChannel_" + config.MainChannelId);
            Assert.IsFalse(main.value);
            Assert.IsTrue(Field<Toggle>("languageChannel_" + voice).value);
            Assert.IsNull(Field<Toggle>("languageTable_0"));
            main.value = true;
            Assert.IsTrue(Field<Toggle>("languageTable_0").value);
            Assert.IsTrue(Field<VisualElement>("languageTables").Query<Label>().ToList().Any(l => l.text == path));
            Click("cancelLanguage");
            Assert.IsFalse(File.Exists(path));
            Assert.IsFalse(config.Languages.Any(l => l.Code == "pl"));
            Assert.IsFalse(view.AddLanguage(LanguageCatalog.Find("pl")));
            Field<Toggle>("languageChannel_" + voice).value = false;
            Assert.IsFalse(Field<Button>("applyLanguage").enabledSelf);
            Field<Toggle>("languageChannel_" + config.MainChannelId).value = true;
            Field<DropdownField>("fallbackOverride_add_" + config.MainChannelId).value = "ru";
            Click("applyLanguage");
            Assert.IsTrue(File.Exists(path), Field<HelpBox>("languageMessage")?.text);
            Assert.IsFalse(config.Channels.Single(c => c.Id == voice).Languages.Contains("pl"));
            Assert.AreEqual("ru", config.MainChannel.Fallbacks.Single(f => f.Language == "pl").Fallback);
            Assert.IsNotNull(Field<VisualElement>("languageAdded"));
            Undo.PerformUndo();
            Assert.IsFalse(File.Exists(path));
            Assert.IsFalse(config.Languages.Any(l => l.Code == "pl"));
        }

        [TestCase(1), TestCase(4)]
        public void LanguageReviewGroupsManualRoutesOncePerSetAndCountsOnlySelectableFiles(int setCount)
        {
            for (int i = 1; i < setCount; i++) config.MainChannel.IncludeSet(config.AddSet("Manual " + i).Id);
            foreach (var set in config.Sets)
            foreach (var language in config.Languages)
            {
                string code = language.Code;
                var existing = set.Sources.SingleOrDefault(b => b.Language == code)?.Sources ?? Array.Empty<LocalizationSourceReference>();
                var manual = Enumerable.Range(0, 40).SelectMany(i => new[]
                {
                    new LocalizationSourceReference("custom", $"Data/{code}/{i}", LocalizationSourceKind.TextTable),
                    new LocalizationSourceReference("resources", $"Flat/{code}-{i}", LocalizationSourceKind.TextTable),
                    new LocalizationSourceReference("addressables", $"Remote/{code}/{i}", LocalizationSourceKind.TextTable)
                });
                set.SetSources(code, existing.Concat(manual).ToArray());
            }
            Save();
            Open();
            Assert.IsFalse(Field<ProjectLanguagesView>("projectLanguages").AddLanguage(LanguageCatalog.Find("pl")));
            var tables = Field<VisualElement>("languageTables");
            Assert.AreEqual(setCount, tables.Query<HelpBox>().ToList().Count);
            var file = tables.Query<Toggle>().ToList().Single();
            Assert.IsTrue(file.value);
            Assert.That(Field<Label>("languageSummary").text, Does.Contain("Create 1"));
            file.value = false;
            Assert.That(Field<Label>("languageSummary").text, Does.Contain("Skip 1"));
            Assert.AreEqual("Add without files", Field<Button>("applyLanguage").text);
            file.value = true;
            Assert.That(Field<Label>("languageSummary").text, Does.Contain("Create 1"));
            Assert.AreEqual("Add language", Field<Button>("applyLanguage").text);
            Assert.IsFalse(config.Languages.Any(l => l.Code == "pl"));
        }

        [UnityTest] public IEnumerator ExpandedLanguageStaysAlignedAtTheMinimumEditorWidth()
        {
            host.position = new Rect(100, 100, 700, 400);
            Open(appearance: _ => { });
            for (int frame = 0; frame < 3; frame++) yield return null;
            var display = Field<TextField>("languageName_en").worldBound;
            var system = Field<EnumField>("systemLanguage_en").worldBound;
            var fallback = Field<DropdownField>("fallbackOverride_en").worldBound;
            var plural = Field<Label>("pluralStatus_en").worldBound;
            var remove = Field<Button>("removeLanguage_en").worldBound;
            Assert.That(display.height, Is.GreaterThan(0));
            Assert.That(system.center.y, Is.InRange(display.yMin, display.yMax));
            Assert.That(plural.center.y, Is.InRange(fallback.yMin, fallback.yMax));
            Assert.That(remove.center.y, Is.InRange(fallback.yMin, fallback.yMax));
            Assert.That(remove.xMin, Is.GreaterThanOrEqualTo(plural.xMax - 1));
        }
        [Test] public void LanguageDetailsKeepTheirStateAcrossEditsAndUndo()
        {
            Open();
            Assert.IsTrue(Field<Foldout>("languageDetails_en").value);
            Assert.IsFalse(Field<Foldout>("languageDetails_ru").value);
            Assert.AreEqual(DisplayStyle.None, Field<VisualElement>("languageFields_ru").style.display.value);
            Field<Foldout>("languageDetails_en").value = false;
            Field<Foldout>("languageDetails_ru").value = true;
            Field<TextField>("languageName_ru").value = "Russian";
            Assert.AreEqual("Russian (ru)", Field<Foldout>("languageDetails_ru").text);
            Assert.AreEqual(DisplayStyle.Flex, Field<VisualElement>("languageFields_ru").style.display.value);
            Undo.PerformUndo();
            Assert.IsTrue(Field<Foldout>("languageDetails_ru").value);
            Assert.IsFalse(Field<Foldout>("languageDetails_en").value);
        }

        [Test] public void DefaultsSaveThroughWindowAndNativeUndoRefreshesTheDisplayedValue()
        {
            Open(); Field<DropdownField>("defaultLanguage").value = "ru";
            Assert.That(config.MainChannel.DefaultLanguage, Is.EqualTo("ru")); Assert.That(EditorUtility.IsDirty(config), Is.False);
            Undo.PerformUndo(); Assert.That(config.MainChannel.DefaultLanguage, Is.EqualTo("en")); Assert.That(Field<DropdownField>("defaultLanguage").value, Is.EqualTo("en"));
            Undo.PerformRedo(); Assert.That(Field<DropdownField>("defaultLanguage").value, Is.EqualTo("ru"));
        }
        [Test] public void AvailabilityAndDefaultsBelongToSelectedChannel()
        {
            string voice = config.AddChannel("Voice", new[] { "en" }).Id; Save(); Open(voice);
            Assert.That(Field<Toggle>("languageAvailable_ru").value, Is.False);
            Field<Toggle>("languageAvailable_ru").value = true; Field<DropdownField>("defaultLanguage").value = "ru";
            Assert.That(config.Channels.Single(c => c.Id == voice).DefaultLanguage, Is.EqualTo("ru")); Assert.That(config.MainChannel.DefaultLanguage, Is.EqualTo("en"));
            Field<Toggle>("languageAvailable_ru").value = false;
            Assert.That(Field<HelpBox>("languageMessage").text, Does.Contain("defaults"));
            Assert.That(config.Channels.Single(c => c.Id == voice).Languages, Does.Contain("ru"));
        }
        [Test] public void RemovingLanguageDropsBindingsButKeepsSourceFiles()
        {
            Open(); string path = root + "/Resources/SimplyLocalize/Translations/ru/Common.json"; byte[] before = File.ReadAllBytes(path);
            Field<Foldout>("languageDetails_ru").value = true;
            Click("removeLanguage_ru");
            Assert.That(config.Languages.Select(l => l.Code), Does.Not.Contain("ru")); Assert.That(config.MainChannel.Languages, Does.Not.Contain("ru"));
            Assert.That(config.Sets[0].Sources.Any(s => s.Language == "ru"), Is.False); Assert.That(File.ReadAllBytes(path), Is.EqualTo(before));
            Undo.PerformUndo(); Assert.That(config.Languages.Select(l => l.Code), Does.Contain("ru")); Assert.That(config.Sets[0].Sources.Any(s => s.Language == "ru"), Is.True);
        }
        [Test] public void ReaddingRemovedLanguageReusesItsPreservedSourceWithoutRewritingIt()
        {
            Open(); string path = root + "/Resources/SimplyLocalize/Translations/ru/Common.json";
            File.WriteAllText(path, "{\"translations\":{\"external\":\"Сохранить\"}}"); byte[] before = File.ReadAllBytes(path);
            string guid = AssetDatabase.AssetPathToGUID(path);
            Field<Foldout>("languageDetails_ru").value = true;
            Click("removeLanguage_ru");
            LocalizationProjectAuthoring.AddLanguage(config, "ru");
            Assert.That(config.Languages.Select(l => l.Code), Does.Contain("ru")); Assert.That(config.Sets[0].Sources.Any(s => s.Language == "ru"), Is.True);
            Assert.That(File.ReadAllBytes(path), Is.EqualTo(before)); Assert.That(AssetDatabase.AssetPathToGUID(path), Is.EqualTo(guid));
        }
        [Test] public void ReadOnlyConfigReportsInlineFailureWithoutChangingDefaults()
        {
            Open(); string path = AssetDatabase.GetAssetPath(config); var attributes = File.GetAttributes(path); File.SetAttributes(path, attributes | FileAttributes.ReadOnly);
            try
            {
                Field<DropdownField>("defaultLanguage").value = "ru";
                Assert.That(config.MainChannel.DefaultLanguage, Is.EqualTo("en")); Assert.That(Field<HelpBox>("languageMessage"), Is.Not.Null);
                Assert.That(Field<DropdownField>("defaultLanguage").value, Is.EqualTo("en"));
            }
            finally { File.SetAttributes(path, attributes); }
        }
        [Test] public void PluralStatusDistinguishesGeneralAndInjectedCustomRuleWithoutBlockingLanguage()
        {
            config.AddLanguage("x-elvish", "Elvish"); Save(); Open();
            Assert.That(Field<Label>("pluralStatus_x-elvish").text, Does.Contain("General rule"));
            var rules = new LocalizationPluralRules(); rules.Register("x-elvish", new OneForm()); Open(rules: rules);
            Assert.That(Field<Label>("pluralStatus_x-elvish").text, Does.Contain("Custom rule"));
            Assert.That(Field<Label>("pluralStatus_en").text, Does.Contain("Built-in"));
        }
        [Test] public void AppearanceActionStaysInsideTheOwnerFlowAndDoesNotSelectAssets()
        {
            string language = null; var selected = Selection.activeObject;
            Open(appearance: code => language = code); Click("editAppearance_ru");
            Assert.That(language, Is.EqualTo("ru")); Assert.That(Selection.activeObject, Is.SameAs(selected));
        }
        [Test] public void EditorDefaultChangeDoesNotSwitchAnInitializedGameRuntime()
        {
            var registry = new LocalizationSourceRegistry(false); registry.Register("resources", new EmptyProvider());
            using var runtime = new LocalizationRuntime(config, registry); var initialization = runtime.InitializeAsync("en");
            Assert.That(initialization.IsCompletedSuccessfully, Is.True); var snapshot = runtime.GetChannel();
            Open(); Field<DropdownField>("defaultLanguage").value = "ru";
            Assert.That(runtime.GetChannel(), Is.SameAs(snapshot)); Assert.That(snapshot.RequestedLanguage, Is.EqualTo("en"));
            Assert.That(runtime.ReleaseAsync().IsCompletedSuccessfully, Is.True);
        }
        private sealed class LanguageHost : EditorWindow { }
        private sealed class OneForm : IPluralRule { public int FormCount => 1; public int Evaluate(int count) => 0; }
        private sealed class EmptyProvider : ILocalizationSourceProvider
        {
            public LocalizationProviderCapabilities GetCapabilities(LocalizationSourceKind kind) => new(LocalizationLoadUnit.Table, false, true);
            public Task<LocalizationSourceLease> LoadAsync(LocalizationSourceRequest request, CancellationToken token) =>
                Task.FromResult(new LocalizationSourceLease(LocalizationSourceData.FromText(new Dictionary<string, string>())));
        }
    }
}
