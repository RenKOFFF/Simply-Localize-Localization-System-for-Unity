using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using SimplyLocalize.Editor;
using SimplyLocalize.Editor.Data;
using SimplyLocalize.Editor.Windows;
using SimplyLocalize.Integrations.Editor;
using TMPro;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace SimplyLocalize.Tests
{
    public sealed class LocalPackingTests
    {
        private const string SettingsKey = AddressableAssetSettingsDefaultObject.kDefaultConfigObjectName;
        private AddressableAssetSettings settings, previous;
        private AddressableAssetSettingsDefaultObject previousObject;
        private LocalizationProjectConfig config;
        private string folder, resources, destination, fixture;
        private AddressableAssetGroup[] initialGroups;
        private bool hadRoot, hadLocal;
        private int projectNumber;

        [OneTimeSetUp]
        public void CreateCatalog()
        {
            hadRoot = Directory.Exists("Assets/SimplyLocalize");
            hadLocal = Directory.Exists("Assets/SimplyLocalize/Local");
            previous = AddressableAssetSettingsDefaultObject.Settings;
            EditorBuildSettings.TryGetConfigObject(SettingsKey, out previousObject);
            fixture = "Assets/SLPacking_" + Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(fixture);
            AssetDatabase.Refresh();
            // Assign through our own wrapper, so the project's default object is never rewritten.
            var wrapper = ScriptableObject.CreateInstance<AddressableAssetSettingsDefaultObject>();
            AssetDatabase.CreateAsset(wrapper, fixture + "/Default.asset");
            settings = AddressableAssetSettings.Create(fixture + "/Catalog", "Settings", true, true);
            EditorBuildSettings.AddConfigObject(SettingsKey, wrapper, true);
            AddressableAssetSettingsDefaultObject.Settings = settings;
            initialGroups = settings.groups.ToArray();
        }

        [OneTimeTearDown]
        public void RestoreCatalog()
        {
            if (settings)
            {
                AddressableAssetSettingsDefaultObject.Settings = previous;
                if (previousObject) EditorBuildSettings.AddConfigObject(SettingsKey, previousObject, true);
                else EditorBuildSettings.RemoveConfigObject(SettingsKey);
            }
            if (fixture != null && AssetDatabase.IsValidFolder(fixture)) AssetDatabase.DeleteAsset(fixture);
            // Other fixtures exercise first-time setup. Leave no empty migration folders behind.
            if (!hadLocal) RemoveEmptyFolder("Assets/SimplyLocalize/Local");
            if (!hadRoot) RemoveEmptyFolder("Assets/SimplyLocalize");
        }

        private static void RemoveEmptyFolder(string path)
        {
            if (AssetDatabase.IsValidFolder(path) && !Directory.EnumerateFileSystemEntries(path).Any())
                AssetDatabase.DeleteAsset(path);
        }

        [SetUp]
        public void CreateProject()
        {
            // Unity can recycle a deleted path's GUID. Give each test its own checkpoint history.
            folder = fixture + "/P" + ++projectNumber;
            config = LocalizationProjectConfig.Create(new[] { "en", "ru" });
            resources = folder + "/Resources/" + config.MainChannelId + "/";
            Directory.CreateDirectory(resources);
            AssetDatabase.Refresh();
            AssetDatabase.CreateAsset(config, folder + "/Config.asset");
            destination = "Assets/SimplyLocalize/Local/" + GuidOf(config);
            AddText(config.Sets.Single());
        }

        [TearDown]
        public void Clean()
        {
            foreach (var group in settings.groups.Except(initialGroups).ToArray()) settings.RemoveGroup(group);
            AssetDatabase.SaveAssetIfDirty(settings);
            if (destination != null && AssetDatabase.IsValidFolder(destination)) AssetDatabase.DeleteAsset(destination);
            if (folder != null && AssetDatabase.IsValidFolder(folder)) AssetDatabase.DeleteAsset(folder);
        }

        private static string GuidOf(UnityEngine.Object asset) => AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(asset));
        private LocalizationSourceReference Source(string name, LocalizationSourceKind kind) =>
            new(LocalizationSourceReference.ResourcesProvider, config.MainChannelId + "/" + name, kind);

        private void AddText(LocalizationContentSet set)
        {
            set.AddEntry("title");
            foreach (var language in config.Languages)
            {
                string name = set.Id + "_" + language.Code;
                File.WriteAllText(resources + name + ".json", "{\"translations\":{\"title\":\"" + name + "\"}}");
                AssetDatabase.ImportAsset(resources + name + ".json");
                set.SetSources(language.Code, Source(name, LocalizationSourceKind.TextTable));
            }
            Save();
        }

        private void Save()
        {
            EditorUtility.SetDirty(config);
            AssetDatabase.SaveAssets();
        }

        private void AddSecondSet()
        {
            var second = config.AddSet("Battle");
            config.MainChannel.IncludeSet(second.Id, true);
            AddText(second);
        }

        private AddressableAssetGroup Group(string guid)
        {
            var entry = settings.FindAssetEntry(guid);
            Assert.IsNotNull(entry, guid);
            return entry.parentGroup;
        }

        private AddressableAssetGroup TextGroup(int index, string code)
        {
            var source = config.Sets[index].Sources.Single(l => l.Language == code).Sources.Single(s => s.Kind == LocalizationSourceKind.TextTable);
            Assert.AreEqual(LocalizationSourceReference.AddressablesProvider, source.ProviderId);
            var group = Group(source.LoadKey);
            Assert.AreEqual(BundledAssetGroupSchema.BundlePackingMode.PackTogether, group.GetSchema<BundledAssetGroupSchema>().BundleMode);
            return group;
        }

        private Dictionary<string, byte[]> FilesBeforeMigration() =>
            Directory.GetFiles(fixture, "*", SearchOption.AllDirectories)
                .ToDictionary(path => path.Replace('\\', '/'), File.ReadAllBytes);

        private void AssertRestored(Dictionary<string, byte[]> before, Dictionary<string, string> guids)
        {
            var now = FilesBeforeMigration();
            CollectionAssert.AreEquivalent(before.Keys, now.Keys);
            foreach (var pair in before) CollectionAssert.AreEqual(pair.Value, now[pair.Key], pair.Key);
            Assert.IsFalse(Directory.Exists(destination));
            Assert.IsFalse(File.Exists(destination + ".meta"));
            Assert.IsNull(MigrationBackup.Latest(config));
            Assert.IsFalse(EditorUtility.IsDirty(config));
            Assert.IsFalse(EditorUtility.IsDirty(settings));
            foreach (var source in config.Sets.Single().Sources.SelectMany(s => s.Sources))
                Assert.AreEqual(LocalizationSourceReference.ResourcesProvider, source.ProviderId);
            foreach (var pair in guids)
            {
                Assert.AreEqual(pair.Value, AssetDatabase.AssetPathToGUID(pair.Key));
                Assert.AreEqual(pair.Key, AssetDatabase.GUIDToAssetPath(pair.Value));
                Assert.IsNull(settings.FindAssetEntry(pair.Value, true), pair.Key);
            }
        }

        [TestCase(nameof(LocalMigration.WriteStep.AssetMoved))]
        [TestCase(nameof(LocalMigration.WriteStep.GroupCreated))]
        [TestCase(nameof(LocalMigration.WriteStep.SchemasSaved))]
        [TestCase(nameof(LocalMigration.WriteStep.GroupsSaved))]
        [TestCase(nameof(LocalMigration.WriteStep.SettingsSaved))]
        [TestCase(nameof(LocalMigration.WriteStep.ConfigSaved))]
        public void FailedMigrationRestoresFilesCatalogAndGuidsThenAllowsRetry(string step)
        {
            var plan = new LocalMigration(config);
            var before = FilesBeforeMigration();
            var guids = plan.Items.ToDictionary(i => i.Path, i => i.Guid);
            var fault = new IOException("Injected after " + step);
            var error = Assert.Throws<IOException>(() => plan.Apply(written =>
            {
                if (written.ToString() != step) return;
                if (written == LocalMigration.WriteStep.AssetMoved)
                    Assert.AreEqual(1, guids.Keys.Count(path => !File.Exists(path)));
                if (written == LocalMigration.WriteStep.ConfigSaved)
                    foreach (string guid in guids.Values) Assert.IsNotNull(settings.FindAssetEntry(guid));
                throw fault;
            }));
            Assert.AreSame(fault, error);
            AssertRestored(before, guids);
            CollectionAssert.AreEquivalent(initialGroups, settings.groups);

            var retry = new LocalMigration(config);
            retry.Apply();
            foreach (string guid in guids.Values) Assert.IsNotNull(settings.FindAssetEntry(guid));
            var checkpoint = MigrationBackup.Latest(config);
            Assert.IsNotNull(checkpoint);
            Assert.Throws<InvalidOperationException>(() => retry.Apply());
            var next = new LocalMigration(config);
            Assert.IsFalse(next.Changes);
            next.Apply();
            Assert.AreEqual(checkpoint, MigrationBackup.Latest(config));
        }

        [Test]
        public void EditingNextTableDuringMovePreservesThatEditAndRestoresTheFirstTable()
        {
            var plan = new LocalMigration(config);
            var before = FilesBeforeMigration();
            var guids = plan.Items.ToDictionary(i => i.Path, i => i.Guid);
            string second = plan.Items[1].Path;
            bool edited = false;
            Assert.Throws<IOException>(() => plan.Apply(written =>
            {
                if (written != LocalMigration.WriteStep.AssetMoved || edited) return;
                File.WriteAllText(second, "{\"translations\":{\"title\":\"outside\"}}");
                before[second] = File.ReadAllBytes(second);
                edited = true;
            }));
            Assert.IsTrue(edited);
            AssertRestored(before, guids);
        }

        [Test]
        public void FailureBeforeSavingExistingGroupDiscardsOnlyTheNewEntries()
        {
            var group = settings.CreateGroup("Custom", false, false, false, null, typeof(BundledAssetGroupSchema));
            var other = ScriptableObject.CreateInstance<LocalizationAssetTable>();
            AssetDatabase.CreateAsset(other, folder + "/Other.asset");
            string existing = GuidOf(other);
            settings.CreateOrMoveEntry(existing, group);
            Save();
            var plan = new LocalMigration(config, LocalPacking.Manual);
            foreach (string name in plan.ProposedGroups) plan.SelectGroup(name, group);
            var before = FilesBeforeMigration();
            var guids = plan.Items.ToDictionary(i => i.Path, i => i.Guid);
            var fault = new IOException("Injected before saving group");
            Assert.AreSame(fault, Assert.Throws<IOException>(() => plan.Apply(written =>
            {
                if (written != LocalMigration.WriteStep.EntriesCreated) return;
                foreach (string guid in guids.Values) Assert.AreSame(group, Group(guid));
                throw fault;
            })));
            AssertRestored(before, guids);
            Assert.IsFalse(EditorUtility.IsDirty(group));
            Assert.AreEqual(1, group.entries.Count);
            Assert.AreSame(group, Group(existing));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void RestoreLastClearsCachedEntriesForNewAndReusedGroups(bool reuse)
        {
            var target = reuse ? settings.CreateGroup("Custom", false, false, false, null, typeof(BundledAssetGroupSchema)) : null;
            Save();
            var plan = new LocalMigration(config, reuse ? LocalPacking.Manual : LocalPacking.ByLanguage);
            if (reuse)
                foreach (string name in plan.ProposedGroups) plan.SelectGroup(name, target);
            var before = FilesBeforeMigration();
            var guids = plan.Items.ToDictionary(i => i.Path, i => i.Guid);
            plan.Apply();
            foreach (string guid in guids.Values) Assert.IsNotNull(settings.FindAssetEntry(guid, true));
            MigrationBackup.RestoreLast(config);
            AssertRestored(before, guids);
            if (reuse)
            {
                Assert.IsTrue(settings.groups.Contains(target));
                Assert.IsEmpty(target.entries);
            }
            else CollectionAssert.AreEquivalent(initialGroups, settings.groups);
        }

        [Test]
        public void UnimportedTextEditMakesPreviewStaleWithoutMovingFiles()
        {
            var plan = new LocalMigration(config);
            string path = plan.Items.First().Path;
            File.WriteAllText(path, "{\"translations\":{\"title\":\"outside\"}}");
            var before = FilesBeforeMigration();
            Assert.Throws<InvalidOperationException>(() => plan.Apply());
            AssertRestored(before, plan.Items.ToDictionary(i => i.Path, i => i.Guid));
        }

        [Test]
        public void SavedChangesToManualSchemaRequireAnotherPreview()
        {
            var target = settings.CreateGroup("Custom", false, false, false, null, typeof(BundledAssetGroupSchema));
            var schema = target.GetSchema<BundledAssetGroupSchema>();
            schema.BundleMode = BundledAssetGroupSchema.BundlePackingMode.PackTogether;
            Save();
            var plan = new LocalMigration(config, LocalPacking.Manual);
            foreach (string name in plan.ProposedGroups) plan.SelectGroup(name, target);
            schema.BundleMode = BundledAssetGroupSchema.BundlePackingMode.PackSeparately;
            AssetDatabase.SaveAssets();
            var before = FilesBeforeMigration();
            Assert.Throws<InvalidOperationException>(() => plan.Apply());
            AssertRestored(before, plan.Items.ToDictionary(i => i.Path, i => i.Guid));
        }

        [Test]
        public void OrphanedSchemaFileIsNeverClaimedOrRemoved()
        {
            var plan = new LocalMigration(config);
            string name = plan.ProposedGroups.First();
            string path = settings.GroupSchemaFolder + "/" + name + "_BundledAssetGroupSchema.asset";
            AssetDatabase.CreateAsset(ScriptableObject.CreateInstance<LocalizationAssetTable>(), path);
            try
            {
                string guid = AssetDatabase.AssetPathToGUID(path);
                byte[] original = File.ReadAllBytes(path);
                Assert.Throws<InvalidOperationException>(() => plan.Apply());
                var next = new LocalMigration(config);
                CollectionAssert.DoesNotContain(next.ProposedGroups.ToArray(), name);
                next.Apply();
                CollectionAssert.AreEqual(original, File.ReadAllBytes(path));
                MigrationBackup.RestoreLast(config);
                Assert.AreEqual(guid, AssetDatabase.AssetPathToGUID(path));
                CollectionAssert.AreEqual(original, File.ReadAllBytes(path));
            }
            finally { AssetDatabase.DeleteAsset(path); }
        }

        [Test]
        public void DefaultPacksByLanguageAndReusesGroupsWhenAddingAnotherSet()
        {
            new LocalMigration(config).Apply();
            var english = TextGroup(0, "en");
            var russian = TextGroup(0, "ru");
            Assert.AreNotSame(english, russian);
            var labels = new ProjectSettingsView(config).Query<Label>().ToList();
            foreach (var binding in config.Sets.Single().Sources)
            {
                var path = AssetDatabase.GUIDToAssetPath(binding.Sources.Single().LoadKey);
                Assert.That(path, Is.Not.Empty);
                Assert.That(labels.Any(l => l.tooltip == path && l.text.Contains(Path.GetFileNameWithoutExtension(path))), Is.True, path);
            }
            AddSecondSet();
            new LocalMigration(config).Apply();
            Assert.AreSame(english, TextGroup(1, "en"));
            Assert.AreSame(russian, TextGroup(1, "ru"));
            Assert.AreEqual(2, settings.groups.Except(initialGroups).Count());
            Assert.IsFalse(new LocalMigration(config, LocalPacking.ByLanguageAndSet).Changes);
        }

        [Test]
        public void NewMainLanguagesCanCreateOrReuseCommonThenMigrateWithoutChangingOriginalGroups()
        {
            string FileFor(string code) => resources + code + "/Common.json";
            LocalizationSourceReference Route(string code) =>
                config.Sets.Single().Sources.Single(b => b.Language == code).Sources.Single();
            void Write(string code, string contents)
            {
                Directory.CreateDirectory(resources + code);
                File.WriteAllText(FileFor(code), contents);
            }
            foreach (var language in config.Languages)
            {
                Write(language.Code, "{\"translations\":{\"title\":\"" + language.Code + "\"}}");
                config.Sets.Single().SetSources(language.Code, Source(language.Code + "/Common", LocalizationSourceKind.TextTable));
            }
            Save();
            AssetDatabase.Refresh();
            new LocalMigration(config).Apply();
            var english = TextGroup(0, "en");
            string englishKey = Route("en").LoadKey;
            LocalizationProjectAuthoring.AddLanguage(config, "fr");
            Assert.IsFalse(config.Sets.Single().Sources.Any(s => s.Language == "fr"));
            Assert.IsFalse(File.Exists(FileFor("fr")));

            var change = LocalizationProjectAuthoring.AddLanguage(config, "pl", "Polski", includeCommonJson: true);
            Assert.AreEqual("resources", Route("pl").ProviderId);
            Assert.AreEqual(config.MainChannelId + "/pl/Common", Route("pl").Address);
            string guid = AssetDatabase.AssetPathToGUID(FileFor("pl"));
            Assert.IsNotEmpty(guid);
            change.Undo();
            Assert.IsFalse(File.Exists(FileFor("pl")));
            Assert.IsFalse(config.MainChannel.Languages.Contains("pl"));
            change.Redo();
            Assert.AreEqual(guid, AssetDatabase.AssetPathToGUID(FileFor("pl")));

            Write("de", "{}");
            AssetDatabase.Refresh();
            Assert.Throws<FormatException>(() => LocalizationProjectAuthoring.AddLanguage(config, "de", null, includeCommonJson: true));
            Assert.AreEqual("{}", File.ReadAllText(FileFor("de")));
            Assert.IsFalse(config.MainChannel.Languages.Contains("de"));
            Write("de", "{\"translations\":{\"title\":\"Titel\"}}");
            AssetDatabase.Refresh();
            string existing = AssetDatabase.AssetPathToGUID(FileFor("de"));
            byte[] before = File.ReadAllBytes(FileFor("de"));
            LocalizationProjectAuthoring.AddLanguage(config, "de", null, includeCommonJson: true);
            CollectionAssert.AreEqual(before, File.ReadAllBytes(FileFor("de")));
            Assert.AreEqual(existing, AssetDatabase.AssetPathToGUID(FileFor("de")));
            new LocalMigration(config).Apply();
            Assert.AreSame(english, TextGroup(0, "en"));
            Assert.AreEqual(englishKey, Route("en").LoadKey);
            Assert.AreEqual(guid, Route("pl").LoadKey);
            Assert.AreEqual(existing, Route("de").LoadKey);
            var texts = EditorProjectTextData.Load(config);
            Assert.IsTrue(texts.TryGetDirect(config.Sets.Single().Entries.Single().Id, "de", out var cell));
            Assert.AreEqual("Titel", cell.Value);
        }

#if UNITY_EDITOR_WIN
        [Test]
        public void DeepSourcesKeepTheirNamesAndRemainReadableAfterMigration()
        {
            var set = config.Sets.Single();
            int padding = 216 - Path.GetFullPath(resources.TrimEnd('/')).Length;
            Assert.That(padding, Is.Positive);
            string segment = new string('d', padding);
            string directory = resources + segment;
            Directory.CreateDirectory(directory);
            foreach (string language in new[] { "en", "ru" })
            {
                string name = language + ".json";
                File.WriteAllText(directory + "/" + name, "{\"translations\":{\"title\":\"" + language + "\"}}");
                set.SetSources(language, Source(segment + "/" + language, LocalizationSourceKind.TextTable));
            }
            AssetDatabase.Refresh();
            Save();
            var plan = new LocalMigration(config);
            Assert.That(plan.Conflicts, Is.Empty);
            Assert.That(plan.Notices.Any(message => message.Contains("shorter destination")), Is.True);
            plan.Apply();
            foreach (var binding in config.Sets.Single().Sources)
            {
                string path = AssetDatabase.GUIDToAssetPath(binding.Sources.Single().LoadKey);
                Assert.That(Path.GetFileName(path), Is.EqualTo(binding.Language + ".json"));
                Assert.That(File.ReadAllText(path), Does.Contain(binding.Language));
                Assert.That(File.ReadAllText(path + ".meta"), Does.Contain(binding.Sources.Single().LoadKey));
            }
        }
#endif

        [UnityTest]
        public System.Collections.IEnumerator SwitchingPackingInPreviewKeepsManualChoicesAndDoesNotMoveFiles()
        {
            AddSecondSet();
            var target = settings.CreateGroup("Custom", false, false, false, null, typeof(BundledAssetGroupSchema));
            Save();
            var type = typeof(LocalMigration).Assembly.GetType("SimplyLocalize.Integrations.Editor.LocalMigrationWindow", true);
            var window = (EditorWindow)ScriptableObject.CreateInstance(type);
            try
            {
                type.GetField("config", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                    .SetValue(window, config);
                window.ShowUtility();
                var root = window.rootVisualElement;
                var until = EditorApplication.timeSinceStartup + 90;
                while (root.Q<Label>("localPackingSummary") == null && EditorApplication.timeSinceStartup < until)
                    yield return null;
                var mode = root.Q<DropdownField>("localPacking");
                string Summary() => root.Q<Label>("localPackingSummary")?.text;
                Assert.AreEqual("By language", mode.value);
                StringAssert.Contains("Library/SimplyLocalize/Migrations/" + GuidOf(config), root.Q<Label>("localBackupEstimate").text);
                StringAssert.Contains("New groups · 2", Summary());
                mode.value = "By language and set";
                StringAssert.Contains("New groups · 4", Summary());
                mode.value = "Manual";
                var field = root.Query<DropdownField>().ToList().First(d => d.label == "Destination");
                field.value = target.Name;
                StringAssert.Contains("New groups · 3", Summary());
                StringAssert.Contains("Reused groups · 1", Summary());
                mode.value = "By language";
                StringAssert.Contains("Reused groups · 0", Summary());
                mode.value = "Manual";
                StringAssert.Contains("Reused groups · 1", Summary());
                Assert.IsTrue(root.Q<Button>("applyLocalMigration").enabledSelf);
                Assert.AreEqual(0, target.entries.Count);
                Assert.AreEqual(4, Directory.GetFiles(resources, "*.json").Length);
                Assert.AreEqual(initialGroups.Length + 1, settings.groups.Count);
            }
            finally { window.Close(); }
        }

        [Test]
        public void LanguageAndSetCreatesDistinctGroupsWithoutChangingExistingOnes()
        {
            AddSecondSet();
            var plan = new LocalMigration(config, LocalPacking.ByLanguageAndSet);
            Assert.AreEqual(4, plan.ProposedGroups.Count());
            Assert.Throws<InvalidOperationException>(() => plan.SelectGroup(plan.ProposedGroups.First(), settings.DefaultGroup));
            CollectionAssert.AreEquivalent(initialGroups, settings.groups);
            plan.Apply();
            var groups = new[] { TextGroup(0, "en"), TextGroup(0, "ru"), TextGroup(1, "en"), TextGroup(1, "ru") };
            Assert.AreEqual(4, groups.Distinct().Count());
            Assert.IsEmpty(groups.Intersect(initialGroups));
            Assert.IsFalse(new LocalMigration(config).Changes);
        }

        [Test]
        public void ManualCanTargetOneExistingGroupAndPreservesItsPackingRules()
        {
            AddSecondSet();
            var target = settings.CreateGroup("Custom", false, false, false, null, typeof(BundledAssetGroupSchema));
            var schema = target.GetSchema<BundledAssetGroupSchema>();
            schema.BundleMode = BundledAssetGroupSchema.BundlePackingMode.PackSeparately;
            var disabled = settings.CreateGroup("Disabled", false, false, false, null, typeof(BundledAssetGroupSchema));
            disabled.GetSchema<BundledAssetGroupSchema>().IncludeInBuild = false;
            Save();
            var plan = new LocalMigration(config, LocalPacking.Manual);
            Assert.AreEqual(4, plan.ProposedGroups.Count());
            Assert.Throws<ArgumentException>(() => plan.SelectGroup(plan.ProposedGroups.First(), disabled));
            foreach (var name in plan.ProposedGroups.ToArray()) plan.SelectGroup(name, target);
            plan.Apply();
            Assert.AreEqual(4, target.entries.Count);
            Assert.AreEqual(0, disabled.entries.Count);
            Assert.AreEqual(BundledAssetGroupSchema.BundlePackingMode.PackSeparately, schema.BundleMode);
            Assert.AreEqual(2, settings.groups.Except(initialGroups).Count());
            foreach (var source in config.Sets.SelectMany(s => s.Sources).SelectMany(l => l.Sources))
                Assert.AreSame(target, Group(source.LoadKey));
        }

        [Test]
        public void NameCollisionDoesNotClaimAnUnrelatedLocalGroup()
        {
            var name = new LocalMigration(config).ProposedGroups.First();
            var existing = settings.CreateGroup(name, false, false, false, null, typeof(BundledAssetGroupSchema));
            Save();
            var plan = new LocalMigration(config, LocalPacking.ByLanguage);
            CollectionAssert.DoesNotContain(plan.ProposedGroups.ToArray(), name);
            plan.Apply();
            Assert.AreEqual(0, existing.entries.Count);
            Assert.AreEqual(name, existing.Name);
            Assert.AreEqual(3, settings.groups.Except(initialGroups).Count());
        }

        [Test]
        public void ProjectContentAddedToAutomaticGroupStopsAutomaticReuse()
        {
            new LocalMigration(config).Apply();
            var english = TextGroup(0, "en");
            var russian = TextGroup(0, "ru");
            var custom = ScriptableObject.CreateInstance<LocalizationAssetTable>();
            AssetDatabase.CreateAsset(custom, folder + "/Other.asset");
            string guid = GuidOf(custom);
            settings.CreateOrMoveEntry(guid, english);
            AddSecondSet();
            new LocalMigration(config).Apply();
            Assert.AreSame(english, Group(guid));
            Assert.AreSame(english, TextGroup(0, "en"));
            Assert.AreNotSame(english, TextGroup(1, "en"));
            Assert.AreSame(russian, TextGroup(1, "ru"));
        }

        [TestCase(LocalPacking.ByLanguage)]
        [TestCase(LocalPacking.ByLanguageAndSet)]
        [TestCase(LocalPacking.Manual)]
        public void AppearanceAndAssetTablesFollowPackingAndSharePhysicalDependencies(LocalPacking packing)
        {
            var font = ScriptableObject.CreateInstance<TMP_FontAsset>();
            AssetDatabase.CreateAsset(font, folder + "/SharedFont.asset");
            var texture = new Texture2D(4, 4);
            AssetDatabase.CreateAsset(texture, resources + "SharedIcon.asset");
            string fontId = GuidOf(font), textureId = GuidOf(texture);
            var common = config.Sets.Single();
            common.AddEntry("icon", LocalizationEntryKind.Asset);
            foreach (var language in config.Languages)
            {
                string appearanceName = "Appearance_" + language.Code, tableName = "Assets_" + language.Code;
                var appearance = ScriptableObject.CreateInstance<LocalizationAppearance>();
                appearance.overrideFont = true;
                appearance.primaryFont = font;
                AssetDatabase.CreateAsset(appearance, resources + appearanceName + ".asset");
                language.Appearance = Source(appearanceName, LocalizationSourceKind.Appearance);
                var table = ScriptableObject.CreateInstance<LocalizationAssetTable>();
                table.Set("icon", texture);
                AssetDatabase.CreateAsset(table, resources + tableName + ".asset");
                var text = common.Sources.Single(l => l.Language == language.Code).Sources.Single();
                common.SetSources(language.Code, text, Source(tableName, LocalizationSourceKind.AssetTable));
            }
            Save();
            var plan = new LocalMigration(config, packing);
            Assert.IsEmpty(plan.Conflicts);
            plan.Apply();
            var shared = Group(fontId);
            Assert.AreSame(shared, Group(textureId));
            Assert.AreEqual(2, shared.entries.Count);
            StringAssert.DoesNotContain("/Resources/", AssetDatabase.GUIDToAssetPath(textureId));
            foreach (var language in config.Languages)
            {
                var group = TextGroup(0, language.Code);
                Assert.AreNotSame(shared, group);
                var fonts = Group(language.Appearance.LoadKey);
                Assert.AreNotSame(shared, fonts);
                if (packing == LocalPacking.ByLanguage) Assert.AreSame(group, fonts);
                else Assert.AreNotSame(group, fonts);
                var asset = config.Sets.Single().Sources.Single(s => s.Language == language.Code).Sources.Single(s => s.Kind == LocalizationSourceKind.AssetTable);
                Assert.AreSame(group, Group(asset.LoadKey));
            }
            Assert.AreEqual(packing == LocalPacking.ByLanguage ? 3 : 5, settings.groups.Except(initialGroups).Count());
        }

        [TestCase(LocalPacking.ByLanguage)]
        [TestCase(LocalPacking.ByLanguageAndSet)]
        public void TwoSetsSharingAnIconWithinOneLanguageRespectThePackingBoundary(LocalPacking packing)
        {
            AddSecondSet();
            var texture = new Texture2D(4, 4);
            AssetDatabase.CreateAsset(texture, resources + "Icon.asset");
            string guid = GuidOf(texture);
            foreach (var set in config.Sets)
            {
                string assetName = set.Id + "_Assets";
                var table = ScriptableObject.CreateInstance<LocalizationAssetTable>();
                table.Set("icon", texture);
                AssetDatabase.CreateAsset(table, resources + assetName + ".asset");
                set.AddEntry("icon", LocalizationEntryKind.Asset);
                var text = set.Sources.Single(l => l.Language == "en").Sources.Single();
                set.SetSources("en", text, Source(assetName, LocalizationSourceKind.AssetTable));
            }
            Save();
            new LocalMigration(config, packing).Apply();
            var icon = Group(guid);
            if (packing == LocalPacking.ByLanguage)
            {
                Assert.AreSame(TextGroup(0, "en"), icon);
                Assert.AreSame(TextGroup(1, "en"), icon);
                Assert.AreEqual(2, settings.groups.Except(initialGroups).Count());
            }
            else
            {
                Assert.AreNotSame(TextGroup(0, "en"), icon);
                Assert.AreNotSame(TextGroup(1, "en"), icon);
                Assert.AreEqual(5, settings.groups.Except(initialGroups).Count());
            }
        }
    }
}
