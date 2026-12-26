using System;
using System.IO;
using System.Text;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SimplyLocalize.Editor;
using SimplyLocalize.Editor.Data;
using UnityEditor;

namespace SimplyLocalize.Tests
{
    public sealed class LanguagePackExporterTests
    {
        private LocalizationProjectConfig config;
        private ProjectNotesTestScope notes;
        private string root;

        [SetUp]
        public void SetUp()
        {
            root = "Assets/SLPackExport_" + Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(root);
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            config = LocalizationProjectAuthoring.Create(new[] { "en", "ru" }, "en", "en", root + "/Config.asset", false);
            notes = new ProjectNotesTestScope(config);
        }

        [TearDown]
        public void TearDown()
        {
            notes?.Dispose();
            AssetDatabase.DeleteAsset(root);
        }

        private string AddTitle()
        {
            using var edit = new LocalizationProjectEdit(config, config.Sets[0].Id);
            string id = edit.Draft.Sets[0].AddEntry("title").Id;
            edit.SetTranslation(id, "en", "Hello {name}");
            edit.SetTranslation(id, "ru", "Привет, {name}");
            edit.SetDescription(id, "Welcome\n\"Title\"");
            edit.Commit();
            return id;
        }

        [Test]
        public void NewLanguageExportsEachMainSetByIdentityWithNotesAndOnlyDirectSampleText()
        {
            string first = AddTitle();
            var common = config.Sets[0];
            common.AddEntry("icon", LocalizationEntryKind.Asset);
            var chapter = config.AddSet("Chapter");
            config.MainChannel.IncludeSet(chapter.Id);
            var second = chapter.AddEntry("title");
            var assets = config.AddSet("Assets");
            config.MainChannel.IncludeSet(assets.Id, true);
            assets.AddEntry("audio", LocalizationEntryKind.Asset);
            var unrelated = config.AddSet("Other");
            config.AddChannel("Other channel", new[] { "en" }).IncludeSet(unrelated.Id);
            unrelated.AddEntry("hidden");
            EditorUtility.SetDirty(config);
            AssetDatabase.SaveAssetIfDirty(config);
            byte[] before = File.ReadAllBytes(root + "/Config.asset");

            var json = LanguagePackExporter.ExportNewLanguage(config, "PL", "Polski", "en", originalLanguage: "ru");
            var pack = LanguagePackFile.Parse(json);
            Assert.AreEqual(config.MainChannelId, pack.ProjectId);
            Assert.AreEqual("pl-community", pack.PackId);
            Assert.IsTrue(pack.IsAddition);
            Assert.AreEqual("pl", pack.Language);
            Assert.AreEqual("Polski", pack.DisplayName);
            Assert.AreEqual("en", pack.Fallback);
            CollectionAssert.AreEquivalent(new[] { common.Id, chapter.Id }, pack.Sets.Keys);
            CollectionAssert.AreEqual(new[] { first }, pack.Sets[common.Id].Keys);
            CollectionAssert.AreEqual(new[] { second.Id }, pack.Sets[chapter.Id].Keys);
            var sets = (JArray)JObject.Parse(json)["sets"];
            var entry = sets[0]["entries"][0];
            Assert.AreEqual("title", (string)entry["key"]);
            Assert.AreEqual("Привет, {name}", (string)entry["original"]);
            Assert.AreEqual("Welcome\n\"Title\"", (string)entry["note"]);
            Assert.AreEqual("", (string)entry["value"]);
            var missing = sets[1]["entries"][0];
            foreach (string field in new[] { "original", "note", "value" })
                Assert.AreEqual("", (string)missing[field]);
            CollectionAssert.AreEqual(before, File.ReadAllBytes(root + "/Config.asset"));
            Assert.IsFalse(config.EnableLanguagePacks);
        }

        [Test]
        public void OverrideReadsOnlyTheRequestedSampleAndWritesUtf8WithoutBom()
        {
            AddTitle();
            config.Sets[0].SetSources("en", new LocalizationSourceReference("unavailable", "other", LocalizationSourceKind.TextTable));
            EditorUtility.SetDirty(config);
            AssetDatabase.SaveAssetIfDirty(config);
            string json = LanguagePackExporter.ExportOverrides(config, "ru", packId: "ru_community-1");
            var pack = LanguagePackFile.Parse(json);
            Assert.IsFalse(pack.IsAddition);
            Assert.AreEqual("ru_community-1", pack.PackId);
            Assert.AreEqual("ru", pack.Language);
            Assert.AreEqual("", pack.Fallback);
            Assert.AreEqual("Привет, {name}", (string)JObject.Parse(json)["sets"][0]["entries"][0]["original"]);
            string path = root + "/ru.slang.json";
            LanguagePackExporter.Save(path, json);
            CollectionAssert.AreEqual(Encoding.UTF8.GetBytes(json), File.ReadAllBytes(path));
            Assert.Throws<ArgumentException>(() => LanguagePackExporter.Save(root + "/ru.json", json));
            Assert.IsFalse(File.Exists(root + "/ru.json"));
        }

        [Test]
        public void InvalidTargetsAndMissingTextsGiveActionableErrors()
        {
            var empty = Assert.Throws<InvalidOperationException>(() => LanguagePackExporter.ExportOverrides(config, "en"));
            StringAssert.Contains("no registered text", empty.Message);
            AddTitle();
            config.AddLanguage("de");
            Assert.Throws<ArgumentException>(() => LanguagePackExporter.ExportNewLanguage(config, "de", "Deutsch", "en"));
            Assert.Throws<ArgumentException>(() => LanguagePackExporter.ExportNewLanguage(config, "pl", "Polski", "de"));
            Assert.Throws<ArgumentException>(() => LanguagePackExporter.ExportOverrides(config, "de"));
            Assert.Throws<ArgumentException>(() => LanguagePackExporter.ExportOverrides(config, "en", "de"));
            Assert.Throws<ArgumentException>(() => LanguagePackExporter.ExportOverrides(config, "en", packId: "_unsafe"));
            config.Sets[0].RemoveSources("ru");
            var missing = Assert.Throws<InvalidOperationException>(() => LanguagePackExporter.ExportOverrides(config, "ru"));
            StringAssert.Contains("sample language", missing.Message);
            var template = LanguagePackExporter.ExportOverrides(config, "ru", originalLanguage: "en");
            Assert.AreEqual("Hello {name}", (string)JObject.Parse(template)["sets"][0]["entries"][0]["original"]);
        }

        [Test]
        public void TemplateLimitCountsUtf8BytesIncludingNotes()
        {
            AddTitle();
            using var edit = new LocalizationProjectEdit(config, config.Sets[0].Id);
            string note = new string('界', 60000);
            for (int i = 0; i < 12; i++)
                edit.SetDescription(edit.Draft.Sets[0].AddEntry("line_" + i).Id, note);
            edit.Commit();
            var error = Assert.Throws<FormatException>(() => LanguagePackExporter.ExportOverrides(config, "en"));
            StringAssert.Contains("2 MiB", error.Message);
        }
    }
}
