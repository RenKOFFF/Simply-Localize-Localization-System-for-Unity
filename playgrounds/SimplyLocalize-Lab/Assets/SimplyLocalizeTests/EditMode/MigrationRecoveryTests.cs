using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using SimplyLocalize.Editor.Data;
using SimplyLocalize.Editor.Windows;
using UnityEditor;
using UnityEngine.UIElements;

namespace SimplyLocalize.Tests
{
    public class MigrationRecoveryTests
    {
        private string folder, source, target;
        private LocalizationProjectConfig config;

        [SetUp]
        public void Setup()
        {
            folder = "Assets/SLRecovery_" + Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(folder);
            source = folder + "/voice.bytes";
            target = folder + "/chapter/voice.bytes";
            File.WriteAllText(source, "original");
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            config = LocalizationProjectConfig.Create(new[] { "en" });
            AssetDatabase.CreateAsset(config, folder + "/Config.asset");
        }

        [TearDown]
        public void Cleanup()
        {
            MigrationBackup.TestFault = null;
            string owner = MigrationBackup.Estimate(config, Array.Empty<string>()).Directory;
            if (Directory.Exists(owner)) Directory.Delete(owner, true);
            AssetDatabase.DeleteAsset(folder);
        }

        private string[] Paths => new[] { source, source + ".meta", target, target + ".meta" };

        private MigrationBackup Move(bool record = true)
        {
            var backup = MigrationBackup.Begin(config, Paths);
            backup.PlanMove(source, target);
            AssetDatabase.CreateFolder(folder, "chapter");
            Assert.AreEqual("", AssetDatabase.MoveAsset(source, target));
            if (record) backup.RecordMove(source, target);
            return backup;
        }

        [TestCase("copy")]
        [TestCase("begin")]
        public void FailedBackupCannotHidePreviousCheckpoint(string stage)
        {
            var old = MigrationBackup.Begin(config, new[] { source });
            File.WriteAllText(source, "new");
            old.Record(source);
            old.Seal();
            string prior = MigrationBackup.Latest(config);
            int copies = 0;
            MigrationBackup.TestFault = s =>
            {
                if (s == stage && (s != "copy" || ++copies == 2)) throw new IOException("injected");
            };
            Assert.Throws<IOException>(() => MigrationBackup.Begin(config, Paths));
            Assert.AreEqual(prior, MigrationBackup.Latest(config));
            Assert.AreEqual("new", File.ReadAllText(source));
            Assert.AreEqual(1, Directory.GetDirectories(Path.GetDirectoryName(Path.GetDirectoryName(prior))).Length);
        }

        [Test]
        public void ManifestWriteFailureRollsBackWithoutTryingToSealAgain()
        {
            string guid = AssetDatabase.AssetPathToGUID(source);
            var backup = Move();
            int attempts = 0;
            MigrationBackup.TestFault = s => { if (s == "seal") { attempts++; throw new IOException("injected"); } };
            Assert.Throws<IOException>(() => backup.Seal());
            backup.Rollback();
            Assert.AreEqual(1, attempts);
            Assert.AreEqual("original", File.ReadAllText(source));
            Assert.AreEqual(guid, AssetDatabase.AssetPathToGUID(source));
            Assert.IsFalse(Directory.Exists(folder + "/chapter"));
            Assert.IsNull(MigrationBackup.Latest(config));
        }

        [Test]
        public void InterruptedMoveSurvivesReopeningAndRejectsSubsequentEdits()
        {
            string guid = AssetDatabase.AssetPathToGUID(source);
            Move();
            Assert.IsTrue(MigrationBackup.Pending(config));
            var settings = new ProjectSettingsView(config);
            StringAssert.Contains("Recover", settings.Q<Button>("restoreMigration").text);
            Assert.Throws<IOException>(() => MigrationBackup.Begin(config, Paths));
            File.WriteAllText(target, "other changes");
            Assert.Throws<IOException>(() => MigrationBackup.RestoreLast(config));
            Assert.IsFalse(File.Exists(source));
            Assert.AreEqual("other changes", File.ReadAllText(target));
            File.WriteAllText(target, "original");
            File.WriteAllText(folder + "/chapter/keep.txt", "keep");
            MigrationBackup.RestoreLast(config);
            Assert.AreEqual(guid, AssetDatabase.AssetPathToGUID(source));
            Assert.IsTrue(File.Exists(folder + "/chapter/keep.txt"));
            Assert.IsFalse(File.Exists(target));
            Assert.IsNull(MigrationBackup.Latest(config));
        }

        [Test]
        public void MissingProgressRecordRejectsUnknownChangesAndCanBeArchived()
        {
            MigrationBackup.Begin(config, Paths);
            File.Delete(source);
            string path = MigrationBackup.Latest(config);
            Assert.Throws<IOException>(() => MigrationBackup.RestoreLast(config));
            Assert.IsFalse(File.Exists(source));
            MigrationBackup.Retire(config, path);
            Assert.IsNull(MigrationBackup.Latest(config));
            Assert.IsTrue(File.Exists(Path.Combine(Path.GetDirectoryName(path), "retired.json")));
        }

        [Test]
        public void MoveCanBeRecoveredBetweenMoveAssetAndItsJournalConfirmation()
        {
            string guid = AssetDatabase.AssetPathToGUID(source);
            Move(record: false);
            MigrationBackup.RestoreLast(config);
            Assert.AreEqual("original", File.ReadAllText(source));
            Assert.AreEqual(guid, AssetDatabase.AssetPathToGUID(source));
            Assert.IsFalse(File.Exists(target));
        }

        [Test]
        public void CannotClaimPostprocessorChangesOrUnknownFilesAsPartOfAMigration()
        {
            var backup = Move(record: false);
            File.WriteAllText(target, "other");
            Assert.Throws<IOException>(() => backup.RecordMove(source, target));
            Assert.Throws<IOException>(() => backup.Rollback());
            Assert.AreEqual("other", File.ReadAllText(target));
            File.WriteAllText(target, "original");
            MigrationBackup.RestoreLast(config);
            var unclaimed = MigrationBackup.Begin(config, new[] { source });
            File.WriteAllText(source, "unrelated");
            Assert.Throws<IOException>(() => unclaimed.Seal());
            unclaimed.Rollback();
            Assert.AreEqual("unrelated", File.ReadAllText(source));
        }

        [Test]
        public void UnverifiedLegacyCopiesAreOnlyAvailableForManualRecovery()
        {
            MigrationBackup.Begin(config, new[] { source });
            string path = MigrationBackup.Latest(config);
            File.WriteAllText(path, "{\"complete\":true,\"items\":[]}");
            StringAssert.Contains("older backup", Assert.Throws<IOException>(() => MigrationBackup.RestoreLast(config)).Message);
            Assert.IsTrue(File.Exists(path));
            Assert.IsNotNull(new ProjectSettingsView(config).Q<Button>("retireMigration"));
        }

        [Test]
        public void CorruptMediaBackupCannotPartiallyRestoreOtherFiles()
        {
            File.WriteAllBytes(source, new byte[2 * 1024 * 1024]);
            var estimate = MigrationBackup.Estimate(config, Paths.Concat(Paths));
            Assert.AreEqual(Paths.Where(File.Exists).Sum(p => new FileInfo(p).Length)
                + new FileInfo(AssetDatabase.GetAssetPath(config)).Length, estimate.Bytes);
            string other = folder + "/other.txt";
            File.WriteAllText(other, "initial");
            var backup = MigrationBackup.Begin(config, Paths.Append(other));
            File.WriteAllText(source, "after");
            File.WriteAllText(other, "after-other");
            backup.Record(source, other);
            backup.Seal();
            var files = Directory.GetFiles(Path.GetDirectoryName(MigrationBackup.Latest(config)), "*.bak");
            Assert.AreEqual(2, files.Length, "Unchanged config copy should have been released.");
            var media = files.Single(f => new FileInfo(f).Length > 1024);
            File.WriteAllText(media, "corrupt");
            Assert.Throws<IOException>(() => MigrationBackup.RestoreLast(config));
            Assert.AreEqual("after", File.ReadAllText(source));
            Assert.AreEqual("after-other", File.ReadAllText(other));
            Assert.IsTrue(File.Exists(media));
            File.WriteAllBytes(media, new byte[2 * 1024 * 1024]);
            MigrationBackup.RestoreLast(config);
            Assert.AreEqual(2 * 1024 * 1024, new FileInfo(source).Length);
            Assert.IsFalse(File.Exists(media));
        }
    }
}
