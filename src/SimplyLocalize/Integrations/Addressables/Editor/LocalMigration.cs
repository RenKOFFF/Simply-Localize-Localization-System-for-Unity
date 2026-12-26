using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SimplyLocalize.Editor.Data;
using SimplyLocalize.Editor.Utilities;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEngine;
using Settings = UnityEditor.AddressableAssets.Settings.AddressableAssetSettings;

namespace SimplyLocalize.Integrations.Editor
{
    public enum LocalPacking { ByLanguage, ByLanguageAndSet, Manual }

    // Preview has no side effects. One physical asset may serve multiple tables or languages.
    public sealed class LocalMigration
    {
        internal enum WriteStep { AssetMoved, GroupCreated, SchemasSaved, EntriesCreated, GroupsSaved, SettingsSaved, ConfigSaved }

        internal sealed class Item
        {
            internal string Guid, Path, Destination, Group, Existing;
            internal bool Dependency, Shared;
            internal readonly HashSet<string> Owners = new();
        }

        internal readonly List<Item> Items = new();
        internal readonly List<string> Warnings = new();
        internal readonly List<string> Errors = new();
        public IReadOnlyList<string> Conflicts => Errors;
        internal ResourcePathReview PathReview { get; private set; }
        public IReadOnlyList<string> Notices
        {
            get
            {
                if (PathReview == null) return Warnings;
                var notices = new List<string>(Warnings);
                if (PathReview.Notice != null) notices.Add(PathReview.Notice);
                foreach (var hit in PathReview.Hits)
                    notices.Add(hit.File + ":" + hit.Line + " " + hit.Method + " " +
                        (hit.Confirmed ? "direct reference" : hit.Unknown ? "unresolved path" : "possible match") + " " + hit.Pattern);
                return notices;
            }
        }
        internal readonly Dictionary<string, AddressableAssetGroup> Choices = new();
        public LocalPacking Packing { get; }
        public IReadOnlyList<string> ProposedGroups => Choices.Keys.ToArray();

        /// <summary>Assign a compatible group in Manual mode. Null creates a separate local group.</summary>
        public void SelectGroup(string proposedGroup, AddressableAssetGroup group)
        {
            if (Packing != LocalPacking.Manual) throw new InvalidOperationException("Select Manual packing to assign groups.");
            if (!Choices.ContainsKey(proposedGroup)) throw new ArgumentException("Unknown proposed group.", nameof(proposedGroup));
            if (!ReferenceEquals(group, null) && (!group || !Compatible.Contains(group)))
                throw new ArgumentException("Choose a writable local group with GUIDs.", nameof(group));
            if (group && !groupSignatures.ContainsKey(group)) groupSignatures.Add(group, GroupSignature(group));
            Choices[proposedGroup] = group;
        }

        private readonly Dictionary<string, Item> byGuid = new();
        private readonly Dictionary<string, Item> sources = new();
        private readonly HashSet<string> connected = new();
        private readonly HashSet<string> connectedDependencies = new();
        private readonly LocalizationProjectConfig config;
        private readonly Settings settings;
        private readonly string snapshot;
        private readonly ResourcesEditorTextReader index = new();
        private readonly string root;
        private readonly Dictionary<string, string> groups = new();
        private readonly Dictionary<string, string> markers = new();
        private readonly Dictionary<AddressableAssetGroup, string> groupSignatures = new();

        public LocalMigration(LocalizationProjectConfig config) : this(config, LocalPacking.ByLanguage) { }

        public LocalMigration(LocalizationProjectConfig config, LocalPacking packing) : this(config, packing, true)
        {
            PathReview?.Scan();
        }

        internal static async Task<LocalMigration> PreviewAsync(LocalizationProjectConfig config, LocalPacking packing = LocalPacking.ByLanguage)
        {
            var plan = new LocalMigration(config, packing, true);
            if (plan.PathReview != null) await Task.Run(plan.PathReview.Scan);
            return plan;
        }

        // Packing changes no Resources paths. Reuse the script review and its original freshness checks.
        internal LocalMigration WithPacking(LocalPacking packing)
        {
            var next = new LocalMigration(config, packing, false);
            if (settings != next.settings || !MovingPaths().SequenceEqual(next.MovingPaths()))
                throw new InvalidOperationException("Project changed. Refresh the preview.");
            next.PathReview = PathReview;
            return next;
        }

        private IEnumerable<string> MovingPaths() => Items.Where(i => i.Path != i.Destination).Select(i => i.Path);

        private LocalMigration(LocalizationProjectConfig config, LocalPacking packing, bool captureScripts)
        {
            if (!Enum.IsDefined(typeof(LocalPacking), packing)) throw new ArgumentOutOfRangeException(nameof(packing));
            Packing = packing;
            this.config = config;
            config.ValidateOrThrow();
            settings = AddressableAssetSettingsDefaultObject.Settings;
            if (!settings) throw new InvalidOperationException("Create Addressables settings first.");
            string path = AssetDatabase.GetAssetPath(config);
            if (!path.StartsWith("Assets/") || EditorUtility.IsDirty(config)) throw new InvalidOperationException("Save the project config in Assets before migration.");
            root = "Assets/SimplyLocalize/Local/" + AssetDatabase.AssetPathToGUID(path);
            foreach (var set in config.Sets)
                foreach (var language in set.Sources)
                    foreach (var source in language.Sources)
                        Register(source, packing == LocalPacking.ByLanguage ? language.Language :
                            language.Language + " - " + set.Name + " - " + set.Id.Substring(0, 8));
            foreach (var language in config.Languages)
                if (language.Appearance != null) Register(language.Appearance, packing == LocalPacking.ByLanguage ?
                    language.Code : language.Code + " - Fonts");

            // Inspect the whole delivery graph, including tables that are already connected.
            foreach (var pathInCatalog in connected)
                foreach (string dependency in AssetDatabase.GetDependencies(pathInCatalog, true))
                {
                    if (dependency == pathInCatalog) continue;
                    connectedDependencies.Add(dependency);
                    var entry = settings.FindAssetEntry(AssetDatabase.AssetPathToGUID(dependency), true);
                    if (entry != null && !Local(entry.parentGroup, false))
                        Errors.Add("Non-local or disabled dependency of " + pathInCatalog + ": " + dependency);
                    if (ResourcesEditorTextReader.ResourceAddress(dependency) != null)
                        Warnings.Add("Check for duplicate Resources data in existing bundle: " + dependency);
                }
            foreach (var item in byGuid.Values.ToArray())
            {
                foreach (string dependency in AssetDatabase.GetDependencies(item.Path, true))
                {
                    if (dependency == item.Path || !dependency.StartsWith("Assets/") || dependency.EndsWith(".cs") || dependency.EndsWith(".dll")) continue;
                    string guid = AssetDatabase.AssetPathToGUID(dependency);
                    var entry = settings.FindAssetEntry(guid, true);
                    if (dependency == path)
                    {
                        Errors.Add("Startup config referenced from " + item.Path + " must stay outside the bundles.");
                        continue;
                    }
                    if (entry != null)
                    {
                        if (!Local(entry.parentGroup, false)) Errors.Add("Non-local or disabled dependency: " + dependency);
                        continue;
                    }
                    if (ResourcesEditorTextReader.ResourceAddress(dependency) == null && !byGuid.ContainsKey(guid))
                    {
                        // Require explicit packing only for shared dependencies outside Resources.
                        byGuid.Add(guid, new Item { Guid = guid, Path = dependency, Destination = dependency, Dependency = true });
                    }
                    foreach (var owner in item.Owners.ToArray()) Add(dependency, owner, true);
                }
            }
            foreach (var item in byGuid.Values)
            {
                item.Shared = item.Owners.Count > 1 || connectedDependencies.Contains(item.Path);
                if (item.Dependency && !item.Shared && item.Path == item.Destination) continue;
                var original = AssetDatabase.LoadMainAssetAtPath(item.Path);
                if (original && EditorUtility.IsDirty(original)) Errors.Add("Save unsaved asset changes: " + item.Path);
                if (item.Owners.Count > 1)
                    Warnings.Add("Shared by " + string.Join(", ", item.Owners) + ": " + item.Path);
                if (connectedDependencies.Contains(item.Path))
                    Warnings.Add("Also referenced by an existing Addressables source: " + item.Path);
                if (item.Dependency && item.Path != item.Destination)
                    Warnings.Add("Resources dependency will move. Check direct loads: " + item.Path);
                item.Group = item.Existing ?? DestinationGroup(item.Shared ? "Shared" : item.Owners.Single());
                Items.Add(item);
            }
            CheckCatalog();
            var moving = MovingPaths().ToArray();
            if (captureScripts && moving.Length > 0) PathReview = new ResourcePathReview(moving);
            CheckOtherConfigs();
            snapshot = Signature();
        }

        // Persist ownership on the group importer, never as a runtime label or a project-wide setting.
        private string DestinationGroup(string owner)
        {
            if (groups.TryGetValue(owner, out var known)) return known;
            string name = "Simply Localize - " + string.Concat(owner.Select(c => char.IsLetterOrDigit(c) || c == '-' ? c : '_'));
            string marker = "SimplyLocalize/" + root.Substring(root.LastIndexOf('/') + 1) + "/" + owner;
            for (int i = 1; ; i++)
            {
                string candidate = i == 1 ? name : name + " " + i;
                if (groups.Values.Contains(candidate, StringComparer.OrdinalIgnoreCase)) continue;
                var existing = settings.FindGroup(candidate);
                if (existing && (Packing == LocalPacking.Manual || !CanExtend(existing, marker))) continue;
                // CreateAsset can replace an unrelated file. A schema without a group is also occupied.
                if (!existing && NewGroupPaths(candidate).Any(Occupied)) continue;
                if (existing) groupSignatures.Add(existing, GroupSignature(existing));
                groups.Add(owner, candidate);
                markers.Add(candidate, marker);
                Choices.Add(candidate, existing);
                return candidate;
            }
        }

        private bool CanExtend(AddressableAssetGroup group, string marker)
        {
            if (group.ReadOnly || !Local(group, true)) return false;
            var schema = group.GetSchema<BundledAssetGroupSchema>();
            if (schema.BundleMode != BundledAssetGroupSchema.BundlePackingMode.PackTogether ||
                AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(group))?.userData != marker ||
                group == settings.DefaultGroup) return false;
            // A group edited to include unrelated entries now belongs to the project.
            return group.entries.All(e => connected.Contains(e.AssetPath) || connectedDependencies.Contains(e.AssetPath));
        }

        private void CheckCatalog()
        {
            // New entries use their path as address, and source lookups use the GUID.
            var reserved = new HashSet<string>(Items.SelectMany(i => new[] { i.Guid, i.Destination }), StringComparer.Ordinal);
            var registered = new HashSet<string>(connected.Select(p => AssetDatabase.AssetPathToGUID(p)));
            reserved.UnionWith(registered);
            foreach (var group in settings.groups.Where(g => g))
                foreach (var entry in group.entries)
                {
                    if (registered.Contains(entry.guid)) continue;
                    if (reserved.Contains(entry.address) || entry.labels.Any(reserved.Contains))
                        Errors.Add("Catalog address or label conflicts with a localization key: " + entry.address + " in " + group.Name);
                    if (entry.IsFolder && Items.Any(i => i.Destination.StartsWith(entry.AssetPath + "/", StringComparison.OrdinalIgnoreCase)))
                        Errors.Add("Migration destination is inside an Addressables folder: " + entry.AssetPath);
                }
        }

        private void CheckOtherConfigs()
        {
            var moving = new HashSet<string>(Items.Where(i => i.Path != i.Destination)
                .Select(i => ResourcesEditorTextReader.ResourceAddress(i.Path)), StringComparer.OrdinalIgnoreCase);
            if (moving.Count == 0) return;
            foreach (string guid in AssetDatabase.FindAssets("t:LocalizationProjectConfig", new[] { "Assets" }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                var other = AssetDatabase.LoadAssetAtPath<LocalizationProjectConfig>(path);
                if (!other || other == config) continue;
                foreach (var source in other.Sets.SelectMany(s => s.Sources).SelectMany(l => l.Sources)
                    .Concat(other.Languages.Select(l => l.Appearance)))
                    if (source != null && source.ProviderId == LocalizationSourceReference.ResourcesProvider && moving.Contains(source.Address))
                        Errors.Add("Also used by " + path + ". Give this config its own Resources source before moving " + source.Address);
            }
        }

        private static string AssetSignature(UnityEngine.Object asset)
        {
            string path = AssetDatabase.GetAssetPath(asset);
            return path + "|" + MigrationBackup.Fingerprint(path) + "|" + MigrationBackup.Fingerprint(path + ".meta");
        }

        private static string GroupSignature(AddressableAssetGroup group) => string.Join("\n",
            group.Schemas.Where(s => s).Select(s => AssetSignature(s)).Prepend(AssetSignature(group)));

        // Dependency hashes only reflect the last import. Check pending disk edits too, without
        // rereading large audio clips and textures on the editor thread during preview.
        private static string SourceSignature(string path) =>
            AssetDatabase.GetAssetDependencyHash(path) + "|" + MigrationBackup.Fingerprint(path + ".meta") + "|" +
            (path.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? MigrationBackup.Fingerprint(path) :
                File.GetLastWriteTimeUtc(path).Ticks.ToString());

        private string Signature() => string.Join("\n", new[] { EditorJsonUtility.ToJson(config), AssetSignature(config),
            settings.activeProfileId, EditorJsonUtility.ToJson(settings), AssetSignature(settings) }
            .Concat(Items.Select(i => i.Path + "|" + i.Destination + "|" + i.Guid + "|" +
                i.Group + "|" + i.Existing + "|" + SourceSignature(i.Path)))
            .Concat(Choices.Select(pair => pair.Key + "|" + (pair.Value ? pair.Value.Guid : ""))));

        private void Register(LocalizationSourceReference source, string owner)
        {
            if (source.ProviderId == AddressableTableProvider.Id)
            {
                var entry = settings.FindAssetEntry(source.LoadKey, true);
                if (entry == null || !Local(entry.parentGroup, true))
                    Errors.Add("Existing source requires a local group with GUIDs: " + source.Address);
                else
                {
                    connected.Add(entry.AssetPath);
                    Warnings.Add("Keep " + entry.AssetPath + " in " + entry.parentGroup.Name);
                }
                return;
            }
            if (source.ProviderId != LocalizationSourceReference.ResourcesProvider)
            {
                Warnings.Add("Keep custom source " + source.ProviderId + ": " + source.Address);
                return;
            }
            string path = index.ResolveSourceAssetPath(source);
            if (source.Kind == LocalizationSourceKind.TextTable) index.Read(source);
            sources[source.Kind + ":" + source.Address] = Add(path, owner, false);
        }

        // Unity may move a file that the Windows Mono file APIs cannot open afterwards.
        // Check the asset, its .meta and the sibling staging file used by rollback.
        private static bool FitsFileOperations(string path)
        {
#if UNITY_EDITOR_WIN
            int projectPrefix = Application.dataPath.Length - "Assets".Length;
            int file = path.Length + ".meta".Length;
            int staging = path.LastIndexOf('/') + 1 + ".sl-xxxxxxxx.xxx.tmp".Length;
            return projectPrefix + Math.Max(file, staging) < 260;
#else
            return true;
#endif
        }

        private Item Add(string path, string owner, bool dependency)
        {
            string guid = AssetDatabase.AssetPathToGUID(path);
            if (!byGuid.TryGetValue(guid, out var item))
            {
                var entry = settings.FindAssetEntry(guid, true);
                string destination = ResourcesEditorTextReader.ResourceAddress(path) == null ? path : root + "/" + path.Substring(7).Replace("/Resources/", "/Tables/");
                if (destination.Contains("/Resources/")) destination = destination.Replace("/Resources/", "/Tables/");
                if (path != destination && !FitsFileOperations(destination))
                {
                    // Keep the original file name and separate same-named assets by GUID.
                    destination = root + "/Tables/" + guid + "/" + Path.GetFileName(path);
                    Warnings.Add("Using a shorter destination for " + path + ": " + destination);
                }
                if (path != destination && (!FitsFileOperations(path) || !FitsFileOperations(destination)))
                    Errors.Add("Path too long for migration and rollback. Shorten the path or project folder: " + path);
                if (!path.StartsWith("Assets/") || path.Contains("/Editor/") || path.Contains("/StreamingAssets/"))
                    Errors.Add("Choose a project runtime asset: " + path);
                if (entry != null && (!Local(entry.parentGroup, !dependency) || path != destination))
                    Errors.Add("Existing entry cannot be moved automatically: " + path);
                if (path != destination && (File.Exists(destination) || File.Exists(destination + ".meta") ||
                    byGuid.Values.Any(i => string.Equals(i.Destination, destination, StringComparison.OrdinalIgnoreCase))))
                    Errors.Add("Destination already exists: " + destination);
                item = new Item { Guid = guid, Path = path, Destination = destination, Dependency = dependency, Existing = entry?.parentGroup.Name };
                byGuid.Add(guid, item);
            }
            item.Owners.Add(owner);
            return item;
        }

        internal bool Local(AddressableAssetGroup group, bool requireGuid) => Local(settings, group, requireGuid);

        internal static bool Local(AddressableAssetSettings settings, AddressableAssetGroup group, bool requireGuid)
        {
            var schema = group ? group.GetSchema<BundledAssetGroupSchema>() : null;
            if (!schema || !schema.IncludeInBuild || (requireGuid && !schema.IncludeGUIDInCatalog)) return false;
            return LocalPath(settings.profileSettings.GetValueById(settings.activeProfileId, schema.BuildPath.Id)) && LocalPath(settings.profileSettings.GetValueById(settings.activeProfileId, schema.LoadPath.Id));
        }

        private static bool LocalPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            return path.StartsWith("{UnityEngine.AddressableAssets.Addressables.RuntimePath}/", StringComparison.Ordinal) ||
                path.StartsWith("[UnityEngine.AddressableAssets.Addressables.BuildPath]/", StringComparison.Ordinal) ||
                path.StartsWith("Library/", StringComparison.Ordinal) || path.StartsWith("Assets/StreamingAssets/", StringComparison.Ordinal);
        }

        internal IEnumerable<AddressableAssetGroup> Compatible => settings.groups.Where(g => g && !g.ReadOnly && Local(g, true));
        public bool Changes => sources.Count != 0;

        private IEnumerable<string> NewGroupPaths(string name)
        {
            yield return settings.GroupFolder + "/" + name + ".asset";
            yield return settings.GroupSchemaFolder + "/" + name + "_" + nameof(BundledAssetGroupSchema) + ".asset";
            yield return settings.GroupSchemaFolder + "/" + name + "_" + nameof(ContentUpdateGroupSchema) + ".asset";
        }

        private static bool Occupied(string path) => File.Exists(path) || File.Exists(path + ".meta") || Directory.Exists(path);
        private static string[] WithMetadata(string path) => new[] { path, path + ".meta" };

        private string[] BackupPaths()
        {
            var paths = Items.Where(i => i.Path != i.Destination).SelectMany(i => new[] { i.Path, i.Destination })
                .Concat(Choices.Values.Where(g => g).Select(g => AssetDatabase.GetAssetPath(g)))
                .Concat(Choices.Where(p => !p.Value).SelectMany(p => NewGroupPaths(p.Key)));
            return paths.SelectMany(WithMetadata).Append(AssetDatabase.GetAssetPath(settings))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }

        internal string BackupDescription() => MigrationBackup.Estimate(config, BackupPaths()).Description;

        // Addressables caches both hits and misses by catalog hash. Reset those hashes after
        // Unity deserializes the restored groups, without marking the assets as edited.
        internal static void InvalidateRestoredCatalog(IReadOnlyList<string> paths)
        {
            foreach (string path in paths)
            {
                if (!path.EndsWith(".asset", StringComparison.OrdinalIgnoreCase) || !File.Exists(path)) continue;
                var type = AssetDatabase.GetMainAssetTypeAtPath(path);
                if (type == typeof(AddressableAssetGroup))
                    AssetDatabase.LoadAssetAtPath<AddressableAssetGroup>(path)?.SetDirty(Settings.ModificationEvent.BatchModification, null, false, false);
                else if (type == typeof(Settings))
                    AssetDatabase.LoadAssetAtPath<Settings>(path)?.SetDirty(Settings.ModificationEvent.BatchModification, null, false, false);
            }
        }

        public void Apply() => Apply(null);

        internal void Apply(Action<WriteStep> afterWrite)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling)
                throw new InvalidOperationException("Wait for Edit Mode and a completed compilation.");
            if (!Changes) return;
            PathReview?.Validate();
            var fresh = new LocalMigration(config, Packing, false);
            if (settings != fresh.settings || snapshot != fresh.snapshot || !Warnings.SequenceEqual(fresh.Warnings)) throw new InvalidOperationException("Project changed. Preview again.");
            if (fresh.Errors.Count != 0) throw new InvalidOperationException(string.Join("\n", fresh.Errors));
            if (EditorUtility.IsDirty(settings) || settings.groups.Any(g => g && (EditorUtility.IsDirty(g) || g.Schemas.Any(s => s && EditorUtility.IsDirty(s)))))
                throw new InvalidOperationException("Save pending Addressables edits before migration.");
            foreach (var group in Choices.Values.Distinct())
                if (!ReferenceEquals(group, null) && (!group || !Compatible.Contains(group) ||
                    !groupSignatures.TryGetValue(group, out var saved) || saved != GroupSignature(group)))
                    throw new InvalidOperationException("Destination changed. Preview again.");
            foreach (var choice in Choices.Where(c => !c.Value))
                if (!NewGroupPaths(choice.Key).All(FitsFileOperations))
                    throw new IOException("Group schema path too long. Use a shorter project path or an existing local group: " + choice.Key);
            ProjectTableIntegrity.Check(config);
            using var edit = new LocalizationProjectEdit(config);
            LocalizationSourceReference ConvertSource(LocalizationSourceReference source)
            {
                if (source.ProviderId != LocalizationSourceReference.ResourcesProvider) return source;
                var item = sources[source.Kind + ":" + source.Address];
                return source.Kind == LocalizationSourceKind.TextTable
                    ? new LocalizationSourceReference(AddressableTableProvider.Id, source.Address, source.Kind, item.Guid)
                    : new LocalizationSourceReference(AddressableTableProvider.Id, item.Guid, source.Kind);
            }
            foreach (var set in edit.Draft.Sets)
                foreach (var binding in set.Sources.ToArray())
                    set.SetSources(binding.Language, binding.Sources.Select(ConvertSource).ToArray());
            foreach (var language in edit.Draft.Languages)
                if (language.Appearance != null) language.Appearance = ConvertSource(language.Appearance);
            edit.Draft.ValidateOrThrow();

            var paths = BackupPaths();
            // Probe before Unity starts moving files. A write lock can otherwise stall native asset operations.
            foreach (string path in paths.Append(AssetDatabase.GetAssetPath(config)).Where(File.Exists))
            {
                if ((File.GetAttributes(path) & FileAttributes.ReadOnly) != 0) throw new IOException("Read-only file: " + path);
                using var probe = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
            }
            if (Choices.Values.Any(g => !g) &&
                (!LocalPath(settings.profileSettings.GetValueByName(settings.activeProfileId, Settings.kLocalBuildPath)) ||
                 !LocalPath(settings.profileSettings.GetValueByName(settings.activeProfileId, Settings.kLocalLoadPath))))
                throw new InvalidOperationException("Check the active Local.BuildPath and Local.LoadPath or choose local groups.");
            var cleanGroups = Choices.Values.Where(g => g).Distinct().ToDictionary(g => g, g => EditorJsonUtility.ToJson(g));
            var backup = MigrationBackup.Begin(config, paths);
            try
            {
                foreach (var item in Items.Where(i => i.Path != i.Destination))
                {
                    backup.PlanMove(item.Path, item.Destination);
                    EnsureFolder(Path.GetDirectoryName(item.Destination).Replace('\\', '/'));
                    string error = AssetDatabase.MoveAsset(item.Path, item.Destination);
                    if (!string.IsNullOrEmpty(error)) throw new IOException(error);
                    backup.RecordMove(item.Path, item.Destination);
                    afterWrite?.Invoke(WriteStep.AssetMoved);
                }

                // Creating schemas can save other dirty assets. Finish the groups before adding entries.
                var destinations = new Dictionary<string, AddressableAssetGroup>();
                foreach (var choice in Choices)
                    destinations.Add(choice.Key, choice.Value ? choice.Value : CreateGroup(choice.Key, backup, afterWrite));

                var targets = destinations.Values.Distinct().ToArray();
                backup.TrackDirty(targets.Select(g => AssetDatabase.GetAssetPath(g)).Append(AssetDatabase.GetAssetPath(settings)));
                foreach (var item in Items.Where(i => i.Existing == null))
                    if (settings.FindAssetEntry(item.Guid, true) != null ||
                        settings.CreateOrMoveEntry(item.Guid, destinations[item.Group]) == null)
                        throw new IOException("Entry already owned or not writable: " + item.Destination);
                afterWrite?.Invoke(WriteStep.EntriesCreated);

                foreach (var group in targets) SaveCatalogAsset(group, backup);
                afterWrite?.Invoke(WriteStep.GroupsSaved);
                SaveCatalogAsset(settings, backup);
                afterWrite?.Invoke(WriteStep.SettingsSaved);
                edit.CommitWithBackup(backup);
                afterWrite?.Invoke(WriteStep.ConfigSaved);
                LocalizationEditorReaders.Invalidate();
                backup.Seal();
            }
            catch (Exception failure)
            {
                try
                {
                    backup.Rollback();
                    // The Addressables postprocessor can mark a reused group dirty when
                    // its new entries return to Resources, even if it was never saved.
                    foreach (var pair in cleanGroups)
                        if (pair.Key && EditorUtility.IsDirty(pair.Key) && EditorJsonUtility.ToJson(pair.Key) == pair.Value &&
                            GroupSignature(pair.Key) == groupSignatures[pair.Key])
                            EditorUtility.ClearDirty(pair.Key);
                }
                catch (Exception rollback)
                {
                    throw new AggregateException("Local migration failed and rollback could not finish.", failure, rollback);
                }
                throw;
            }
        }

        private static void SaveCatalogAsset(UnityEngine.Object asset, MigrationBackup backup)
        {
            string path = AssetDatabase.GetAssetPath(asset);
            backup.BeginWrite(new[] { path });
            AssetDatabase.SaveAssetIfDirty(asset);
            backup.Record(path);
            if (EditorUtility.IsDirty(asset) || !File.Exists(path))
                throw new IOException("Unity did not save the Addressables asset: " + path);
        }

        private AddressableAssetGroup CreateGroup(string name, MigrationBackup backup, Action<WriteStep> afterWrite)
        {
            var paths = NewGroupPaths(name).ToArray();
            if (paths.Any(Occupied) || settings.FindGroup(name))
                throw new IOException("Destination changed. Preview again: " + name);
            var groupFiles = paths.SelectMany(WithMetadata).Append(AssetDatabase.GetAssetPath(settings)).ToArray();
            backup.BeginWrite(groupFiles);
            var group = settings.CreateGroup(name, false, false, true, null,
                typeof(BundledAssetGroupSchema), typeof(ContentUpdateGroupSchema));
            backup.Record(groupFiles);
            afterWrite?.Invoke(WriteStep.GroupCreated);
            backup.TrackDirty(paths);
            var schema = group.GetSchema<BundledAssetGroupSchema>();
            schema.BuildPath.SetVariableByName(settings, Settings.kLocalBuildPath);
            schema.LoadPath.SetVariableByName(settings, Settings.kLocalLoadPath);
            schema.BundleMode = BundledAssetGroupSchema.BundlePackingMode.PackTogether;
            if (!Local(group, true)) throw new InvalidOperationException("Local profile paths could not be verified. Select a local group.");
            if (Packing != LocalPacking.Manual)
            {
                string path = AssetDatabase.GetAssetPath(group);
                var importer = AssetImporter.GetAtPath(path);
                if (importer && string.IsNullOrEmpty(importer.userData))
                {
                    backup.BeginWrite(new[] { path + ".meta" });
                    importer.userData = markers[name];
                    AssetDatabase.WriteImportSettingsIfDirty(path);
                    backup.Record(path + ".meta");
                }
            }
            foreach (var part in group.Schemas) SaveCatalogAsset(part, backup);
            SaveCatalogAsset(group, backup);
            afterWrite?.Invoke(WriteStep.SchemasSaved);
            return group;
        }

        private static void EnsureFolder(string path)
        {
            if (AssetDatabase.IsValidFolder(path)) return;
            int slash = path.LastIndexOf('/');
            if (slash < 0) throw new IOException("Invalid asset folder " + path);
            EnsureFolder(path.Substring(0, slash));
            if (string.IsNullOrEmpty(AssetDatabase.CreateFolder(path.Substring(0, slash), path.Substring(slash + 1))))
                throw new IOException("Cannot create " + path);
        }
    }
}
