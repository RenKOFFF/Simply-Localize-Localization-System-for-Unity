using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using SimplyLocalize.Editor.Data;
using SimplyLocalize.Editor.Utilities;
using UnityEditor;
using UnityEditor.SceneManagement;
using SimplyLocalize.Components;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SimplyLocalize.Tests
{
    public sealed class LocalDeliveryTests
    {
        private string folder;
        private LocalizationProjectConfig config;

        [SetUp]
        public void Create()
        {
            folder = "Assets/SLDelivery_" + Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(folder);
            AssetDatabase.Refresh();
            config = LocalizationProjectConfig.Create(new[] { "en", "ru" });
            AssetDatabase.CreateAsset(config, folder + "/Config.asset");
        }

        [TearDown]
        public void Clean()
        {
            if (folder != null && AssetDatabase.IsValidFolder(folder)) AssetDatabase.DeleteAsset(folder);
        }

        [Test]
        public void TableIdentitySurvivesChangeOfProviderAndRequestCopy()
        {
            var set = config.Sets.Single();
            foreach (var language in config.Languages)
                set.SetSources(language.Code, new LocalizationSourceReference("resources", "Book/" + language.Code + "/A", LocalizationSourceKind.TextTable));
            string Link()
            {
                var table = new TranslationTableLibrary(config, config.MainChannelId).Tables.Single();
                Assert.AreEqual(2, table.Addresses.Count);
                return new GoogleSheetBinding(config, config.MainChannelId, table).Path;
            }
            string original = Link();
            foreach (var language in config.Languages)
            {
                string guid = Guid.NewGuid().ToString("N");
                var reference = new LocalizationSourceReference("addressables", "Book/" + language.Code + "/A", LocalizationSourceKind.TextTable, guid);
                set.SetSources(language.Code, reference);
                Assert.AreEqual(guid, new LocalizationSourceRequest(reference, language.Code).Source.LoadKey);
            }
            Assert.AreEqual(original, Link());
        }

        [Test]
        public void MixedDeliveryUsesOneWorksheetAndResolvesEachLanguageByItsOwnProvider()
        {
            var set = config.Sets.Single();
            string id = set.AddEntry("title").Id;
            var en = new LocalizationSourceReference("resources", "Book/en/Common", LocalizationSourceKind.TextTable);
            var ru = new LocalizationSourceReference("resources", "Book/ru/Common", LocalizationSourceKind.TextTable);
            set.SetSources("en", en);
            set.SetSources("ru", ru);
            var original = new TranslationTableLibrary(config, config.MainChannelId).Tables.Single();
            var migrated = new LocalizationSourceReference("addressables", en.Address, en.Kind, Guid.NewGuid().ToString("N"));
            set.SetSources("en", migrated);
            var library = new TranslationTableLibrary(config, config.MainChannelId);
            var mixed = library.Tables.Single();
            Assert.AreSame(mixed, library.Owner(set.Id, "en", migrated));
            Assert.AreSame(mixed, library.Owner(set.Id, "ru", ru));
            Assert.IsFalse(TranslationTableLibrary.Contains(mixed, set.Id, "en", en));
            Assert.AreEqual(original.Path, mixed.Path);
            var batch = new GoogleSheetBatch(config, config.MainChannelId, library.Tables).Rows.Single();
            Assert.IsNull(batch.Error);
            Assert.AreEqual(new GoogleSheetBinding(config, config.MainChannelId, original).Path, batch.Working.Path);
            Assert.AreEqual(new GoogleSheetBinding(config, config.MainChannelId, original, release: true).Path, batch.Release.Path);
            var data = EditorProjectTextData.Load(config, reader: new ProviderNameReader());
            var row = GoogleSheetSync.LocalRows(data, mixed, data.Languages)[id];
            Assert.AreEqual("addressables", (string)row["en"]);
            Assert.AreEqual("resources", (string)row["ru"]);

            set.SetSources("en", new LocalizationSourceReference("addressables", en.Address, en.Kind, Guid.NewGuid().ToString("N")));
            var error = Assert.Throws<InvalidOperationException>(() =>
                GoogleSheetSync.ReadLocal(config, config.MainChannelId, mixed, data.Languages.ToArray()));
            StringAssert.Contains("Table sources changed", error.Message);
        }

        private sealed class ProviderNameReader : ILocalizationEditorTextReader
        {
            public LocalizationEditorTextSource Read(LocalizationSourceReference source) =>
                new(new Dictionary<string, string> { ["title"] = source.ProviderId });
        }

        [TestCase("Book/en/Common")]
        [TestCase("book/en/common")]
        public void MixedDeliveryRejectsAmbiguousLogicalAddressesForOneLanguage(string address)
        {
            config.Sets.Single().SetSources("en",
                new LocalizationSourceReference("resources", "Book/en/Common", LocalizationSourceKind.TextTable),
                new LocalizationSourceReference("addressables", address, LocalizationSourceKind.TextTable, Guid.NewGuid().ToString("N")));
            var error = Assert.Throws<InvalidOperationException>(() => new TranslationTableLibrary(config, config.MainChannelId));
            StringAssert.Contains("Duplicate text address", error.Message);
            StringAssert.Contains(address, error.Message);
        }

        [Test]
        public void DecodeAppliesLimitsBeforeSelectingKeys()
        {
            var text = new TextAsset("{\"translations\":{\"first\":\"one\",\"second\":\"two\"}}");
            try
            {
                var source = new LocalizationSourceReference("addressables", "Book", LocalizationSourceKind.TextTable);
                var request = new LocalizationSourceRequest(source, "en", new[] { "first" });
                var data = ResourcesLocalizationSourceProvider.Decode(text, request, "Book");
                Assert.AreEqual(2, data.SourceEntryCount);
                Assert.AreEqual("one", data.Text.Single().Value);
                var limited = new LocalizationSourceRequest(source, "en", new[] { "first" }, new LocalizationRuntimeOptions { MaxTextEntries = 1 });
                Assert.Throws<InvalidOperationException>(() => ResourcesLocalizationSourceProvider.Decode(text, limited, "Book"));
            }
            finally { Object.DestroyImmediate(text); }
        }

        [Test]
        public void CheckpointRejectsConflictingScriptAndRestoresFilesTogether()
        {
            string first = folder + "/original.txt", second = folder + "/moved.txt";
            File.WriteAllText(first, "old");
            var backup = MigrationBackup.Begin(config, new[] { first, second });
            File.Move(first, second);
            backup.Record(first, second);
            backup.Seal();
            File.WriteAllText(second, "external");
            Assert.Throws<IOException>(() => MigrationBackup.RestoreLast(config));
            Assert.AreEqual("external", File.ReadAllText(second));
            Assert.IsFalse(File.Exists(first));
            File.WriteAllText(second, "old");
            MigrationBackup.RestoreLast(config);
            Assert.AreEqual("old", File.ReadAllText(first));
            Assert.IsFalse(File.Exists(second));
        }

        [Test]
        public void SplitPreservesIdsAcrossLanguagesReviewsBindingsAndRestores()
        {
            var source = config.Sets.Single();
            var target = config.AddSet("Battle");
            config.MainChannel.IncludeSet(target.Id);
            var id = source.AddEntry("split_title").Id;
            EditorUtility.SetDirty(config);
            AssetDatabase.SaveAssetIfDirty(config);
            using (var edit = new LocalizationProjectEdit(config, source.Id, target.Id))
            {
                foreach (string code in new[] { "en", "ru" })
                {
                    foreach (var set in new[] { source, target })
                        edit.CreateTextSource(set.Id, code, folder + "/Resources/" + set.Id + "/" + code + ".json");
                    edit.SetTranslation(id, code, "Title_" + code);
                }
                edit.Commit();
            }
            string scenePath = folder + "/Split.unity", prefabPath = folder + "/Split.prefab";
            var runner = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            bool untitled = string.IsNullOrEmpty(runner.path);
            if (untitled)
            {
                if (!Application.isBatchMode && (runner.isDirty || runner.rootCount > 0)) Assert.Ignore("Requires an empty Test Runner scene or a saved scene.");
                Assert.IsTrue(EditorSceneManager.SaveScene(runner, folder + "/Runner.unity"));
            }
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            try
            {
                var go = new GameObject("Title");
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(go, scene);
                go.SetActive(false);
                var binding = go.AddComponent<LocalizedText>();
                binding.Key = "split_title";
                PrefabUtility.SaveAsPrefabAsset(go, prefabPath);
                binding.Entry = new LocalizationEntryReference(config.MainChannelId, id);
                Assert.IsTrue(EditorSceneManager.SaveScene(scene, scenePath));
            }
            finally
            {
                EditorSceneManager.CloseScene(scene, true);
                if (untitled) EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            }
            var before = ProjectCsv.Export(config, includeSources: true);
            using (var preview = new TextSetSplit(config, source.Id, target.Id, new[] { id }))
            {
                Assert.IsTrue(preview.Bindings.Any(b => b.StartsWith(scenePath) && b.Contains("ID preserved")));
                Assert.IsTrue(preview.Bindings.Any(b => b.StartsWith(prefabPath) && b.Contains("string binding")));
                Assert.AreEqual(before, ProjectCsv.Export(config, includeSources: true));
                preview.Apply();
            }
            Assert.AreEqual(id, config.Sets.Single(s => s.Id == target.Id).Entries.Single().Id);
            foreach (string code in new[] { "en", "ru" })
                StringAssert.Contains("Title_" + code, File.ReadAllText(folder + "/Resources/" + target.Id + "/" + code + ".json"));
            MigrationBackup.RestoreLast(config);
            Assert.AreEqual(before, ProjectCsv.Export(config, includeSources: true));
        }

        [Test]
        public void ScannerChecksTheNamedSetAndShowsUnknownWrappers()
        {
            var set = config.AddSet("Battle");
            config.MainChannel.IncludeSet(set.Id);
            set.AddEntry("victory");
            string file = folder + "/Fixture.txt";
            File.WriteAllText(file,
                $"Localization.GetFromSet(\"{set.Id}\", \"victory\", 5);\n" +
                $"Localization.HasKeyInSet(\"{config.MainChannel.DefaultSetId}\", \"victory\");\n" +
                "Localization.GetFromSet(setId, \"victory\");\n" +
                "Ribbon.Bind(screen, \"victory\");");
            var report = LocalizationCodeScan.Run(new[] { file }, new LocalizationCodeScan.Catalog(config),
                Array.Empty<string>(), reviewKeys: new System.Collections.Generic.HashSet<string> { "victory" });
            Assert.AreEqual(3, report.Calls);
            Assert.AreEqual(1, report.Missing);
            Assert.AreEqual(1, report.Dynamic);
            Assert.AreEqual(4, report.Literals.Last().Line);
        }

        [Test]
        public void MigrationPathsDistinguishActualLoadsFromTemplatesAndUnrelatedStrings()
        {
            string file = folder + "/Consumer.txt";
            File.WriteAllText(file, @"using U = UnityEngine.Resources;
using UnityEngine;
using UnityEditor;
using System.IO;
using SimplyLocalize;
class Consumer {
    const string Prefix = ""Cards/"";
    static void Import(string path) { }
    void Read(string code) {
        // U.Load(""Cards/en/Title"");
        /* AssetDatabase.LoadAssetAtPath<TextAsset>(""Assets/Resources/Cards/en/Title.json""); */
        Debug.Log(""Cards/en/Title"");
        Other.Load(""Cards/en/Title"");
        U.Load(""Other/en/Title"");
        U.LoadAll(""Card"");
        U.LoadAsync<TextAsset>(path:
            Prefix + ""en/Title"");
        U.LoadAll<TextAsset>(""cards"");
        U.LoadAll("""");
        Resources.Load(code);
        var key = $""Cards/{code}/Title"";
        var source = ""Assets/Resources/"" + key + "".json"";
        Import(source);
        File.ReadAllText(Path.Combine(""Assets"", ""Resources"", ""Cards"", code, ""Title.json""));
        AssetDatabase.LoadAssetAtPath<TextAsset>(""Assets/Resources/Cards/ru/Title.json"");
        new LocalizationSourceReference(LocalizationSourceReference.ResourcesProvider, key, LocalizationSourceKind.TextTable);
        new LocalizationSourceReference(code, key, LocalizationSourceKind.TextTable);
        U.Load<AudioClip>(""Voice""); U.Load<AudioClip>(""Voice"");
        U.Load(""Cards/"" + code + ""/Missing"");
        Import(""Other/en/Title.json"");
    }
}
static class Other { public static void Load(string s) {} }");
            var references = UnityEditor.Compilation.CompilationPipeline.GetAssemblies(UnityEditor.Compilation.AssembliesType.Editor)
                .Single(a => a.name == typeof(LocalDeliveryTests).Assembly.GetName().Name).allReferences;
            var group = new ProjectCodeAnalysis.Group { files = new[] { file }, defines = Array.Empty<string>(), references = references };
            const string en = "Assets/Resources/Cards/en/Title.json", ru = "Assets/Resources/Cards/ru/Title.json";
            var review = new ResourcePathReview(new[] { en, ru, "Assets/Resources/Voice.wav" }, group.files, new[] { group, group });
            review.Scan();
            Assert.IsNull(review.Notice, review.Notice);
            var hits = review.Hits;
            string summary = string.Join("\n", hits.Select(h => h.Line + " " + h.Method + " " + h.Pattern));
            Assert.AreEqual(10, hits.Count, summary);
            Assert.AreEqual(6, hits.Count(h => h.Confirmed), summary);
            Assert.AreEqual(2, hits.Where(h => h.Pattern == "Voice").Select(h => h.Column).Distinct().Count());
            Assert.AreEqual(1, hits.Count(h => h.Unknown), summary);
            Assert.AreEqual(en, hits.Single(h => h.Method == "Resources.LoadAsync").Paths.Single());
            Assert.AreEqual(ru, hits.Single(h => h.Method == "AssetDatabase.LoadAssetAtPath").Paths.Single());
            Assert.AreEqual(2, hits.Single(h => h.Method == "Resources.LoadAll" && h.Pattern != "").Paths.Length);
            Assert.AreEqual(3, hits.Single(h => h.Method == "Resources.LoadAll" && h.Pattern == "").Paths.Length);
            foreach (string method in new[] { "Import", "File.ReadAllText", "LocalizationSourceReference" })
            {
                var hit = hits.Single(h => h.Method == method);
                Assert.IsFalse(hit.Confirmed);
                CollectionAssert.AreEqual(new[] { en, ru }, hit.Paths);
            }
        }

        [Test]
        public void ExplicitLookupBeforeInitializationStillReturnsTheKey()
        {
            Assert.AreEqual("title", Localization.GetFromSet("set", "title", 1));
            Assert.IsFalse(Localization.HasKeyInSet("set", "title"));
        }
    }
}
