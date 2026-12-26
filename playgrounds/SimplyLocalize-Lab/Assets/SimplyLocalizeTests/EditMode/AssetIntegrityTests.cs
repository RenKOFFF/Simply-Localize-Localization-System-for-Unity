using System;
using System.IO;
using NUnit.Framework;
using SimplyLocalize.Editor.Data;
using UnityEditor;
using UnityEngine;

namespace SimplyLocalize.Tests
{
    public sealed class AssetIntegrityTests
    {
        private string folder, path;
        private LocalizationAssetTable table;
        private LocalizationProjectConfig config;
        private LocalizationSourceReference source;

        [SetUp]
        public void Setup()
        {
            string id = "Integrity_" + Guid.NewGuid().ToString("N");
            folder = "Assets/" + id;
            Directory.CreateDirectory(folder + "/Resources");
            AssetDatabase.Refresh();
            path = folder + "/Resources/" + id + ".asset";
            table = ScriptableObject.CreateInstance<LocalizationAssetTable>();
            table.Set("Icon", null);
            table.Set("Other", null);
            AssetDatabase.CreateAsset(table, path);
            config = LocalizationProjectConfig.Create(new[] { "en" });
            config.Sets[0].AddEntry("Icon", LocalizationEntryKind.Asset);
            source = new LocalizationSourceReference("resources", id, LocalizationSourceKind.AssetTable);
            config.Sets[0].SetSources("en", source);
            AssetDatabase.CreateAsset(config, folder + "/Config.asset");
        }

        [TearDown]
        public void Cleanup() => AssetDatabase.DeleteAsset(folder);

        [Test]
        public void RenameRefusesOccupiedPlaceholderAndInvalidKeysWithoutPartialMutation()
        {
            Assert.Throws<InvalidOperationException>(() => table.RenameKey("Icon", "Other"));
            Assert.Throws<ArgumentException>(() => table.RenameKey("Icon", " Icon"));
            Assert.Throws<ArgumentException>(() => table.Set("a\nb", null));
            table.RenameKey("missing", "Other");
            table.RenameKey("Icon", "Icon");
            CollectionAssert.AreEqual(new[] { "Icon", "Other" }, table.Keys);
            table.RenameKey("Other", "icon");
            Assert.AreEqual(1, ProjectTableIntegrity.Check(config));
            Assert.AreEqual(2, table.Count);
        }

        [TestCase("Icon")]
        [TestCase(" ")]
        [TestCase("end ")]
        [TestCase("x\ty")]
        public void SerializedDamageStopsEditorBuildCheckAndRuntimeEvenForExcludedRows(string key)
        {
            using (var serialized = new SerializedObject(table))
            {
                serialized.FindProperty("_entries").GetArrayElementAtIndex(1).FindPropertyRelative("key").stringValue = key;
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }
            AssetDatabase.SaveAssetIfDirty(table);
            var error = Assert.Throws<InvalidOperationException>(() => ProjectTableIntegrity.Check(config));
            StringAssert.Contains(path, error.Message);
            StringAssert.Contains("en", error.Message);
            var request = new LocalizationSourceRequest(source, "en", new[] { "Unrelated" });
            error = Assert.Throws<InvalidOperationException>(() => ResourcesLocalizationSourceProvider.Decode(table, request, path));
            StringAssert.Contains(path, error.Message);
            if (key == "Icon")
            {
                Assert.Throws<InvalidOperationException>(() => table.Get("Icon"));
                Assert.Throws<InvalidOperationException>(() => table.Get<Texture2D>("Icon"));
                Assert.Throws<InvalidOperationException>(() => table.Set("Icon", null));
                Assert.Throws<InvalidOperationException>(() => table.Remove("Icon"));
            }
        }

        [Test]
        public void SavedLookupDistinguishesUnassignedMissingAndUnconnected()
        {
            var set = config.Sets[0];
            var entry = set.Entries[0];
            var result = EntryDiagnostics.Saved(config.MainChannel, set, entry, "en");
            Assert.AreEqual(EntryDiagnostics.State.Unassigned, result.Steps[0].Status);
            Assert.AreEqual(path, result.Steps[0].Path);
            table.Remove("Icon");
            Assert.AreEqual(EntryDiagnostics.State.Missing, EntryDiagnostics.Saved(config.MainChannel, set, entry, "en").Steps[0].Status);
            set.SetSources("en");
            Assert.AreEqual(EntryDiagnostics.State.NoTable, EntryDiagnostics.Saved(config.MainChannel, set, entry, "en").Steps[0].Status);
        }

        [Test]
        public void InvalidDraftFailsBeforeConfigWriteAndCanBeRepaired()
        {
            var bytes = File.ReadAllBytes(path);
            using var edit = new LocalizationProjectAssetEdit(config);
            var draft = edit.Edit(table);
            draft.Entries[1].key = "Icon";
            edit.Draft.AddLanguage("de");
            StringAssert.Contains(path, Assert.Throws<InvalidOperationException>(() => edit.Commit()).Message);
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(path));
            Assert.AreEqual(1, config.Languages.Count);
            draft.Entries[1].key = "Other";
            edit.Commit();
            Assert.AreEqual(2, config.Languages.Count);
        }

        [Test]
        public void RenameRejectsPlaceholderInAnotherTableBeforeChangingDraft()
        {
            var other = ScriptableObject.CreateInstance<LocalizationAssetTable>();
            other.Set("Taken", null);
            var second = new LocalizationSourceReference("resources", source.Address + "_other", LocalizationSourceKind.AssetTable);
            string otherPath = folder + "/Resources/" + second.Address + ".asset";
            AssetDatabase.CreateAsset(other, otherPath);
            config.Sets[0].SetSources("en", source, second);
            EditorUtility.SetDirty(config);
            AssetDatabase.SaveAssetIfDirty(config);
            var before = File.ReadAllBytes(path);
            var extra = File.ReadAllBytes(otherPath);
            using var edit = new LocalizationProjectAssetEdit(config);
            var entry = edit.Draft.Sets[0].Entries[0];
            var error = Assert.Throws<InvalidOperationException>(() => edit.RenameAssetEntry(entry.Id, "Taken"));
            StringAssert.Contains(otherPath, error.Message);
            Assert.AreEqual("Icon", entry.Key);
            Assert.IsFalse(edit.Edit(table).HasKey("Taken"));
            CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
            CollectionAssert.AreEqual(extra, File.ReadAllBytes(otherPath));
        }

        [Test]
        public void OnlyReachableTablesAreCheckedIncludingSetsLoadedOnDemand()
        {
            config.AddLanguage("ru");
            config.MainChannel.SetLanguages(new[] { "en" });
            var missing = new LocalizationSourceReference("resources", source.Address + "_missing", LocalizationSourceKind.TextTable);
            var optional = config.AddSet("Chapter");
            optional.SetSources("en", missing);
            config.Sets[0].SetSources("ru", missing);
            config.Sets[0].AddEntry("Title");
            Assert.AreEqual(1, ProjectTableIntegrity.Check(config));
            config.MainChannel.IncludeSet(optional.Id);
            Assert.AreEqual(1, ProjectTableIntegrity.Check(config));
            optional.AddEntry("Title");
            var error = Assert.Throws<InvalidOperationException>(() => ProjectTableIntegrity.Check(config));
            StringAssert.Contains("Chapter / en", error.Message);
            StringAssert.Contains(missing.Address, error.Message);
        }

        [Test]
        public void ConflictsBetweenTwoTablesReportBothPathsButCustomProvidersAreNotCalled()
        {
            var other = ScriptableObject.CreateInstance<LocalizationAssetTable>();
            other.Set("Icon", null);
            var second = new LocalizationSourceReference("resources", source.Address + "_other", LocalizationSourceKind.AssetTable);
            string otherPath = folder + "/Resources/" + second.Address + ".asset";
            AssetDatabase.CreateAsset(other, otherPath);
            var custom = new LocalizationSourceReference("external", "remote", LocalizationSourceKind.AssetTable);
            config.Sets[0].SetSources("en", source, custom);
            Assert.AreEqual(1, ProjectTableIntegrity.Check(config));
            config.Sets[0].SetSources("en", source, second);
            var error = Assert.Throws<InvalidOperationException>(() => ProjectTableIntegrity.Check(config));
            StringAssert.Contains(path, error.Message);
            StringAssert.Contains(otherPath, error.Message);
        }
    }
}
