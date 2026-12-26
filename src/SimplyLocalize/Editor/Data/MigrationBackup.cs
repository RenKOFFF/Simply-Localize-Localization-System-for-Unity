using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace SimplyLocalize.Editor.Data
{
    // One disk checkpoint per operation. The initial manifest is durable before the
    // first asset write. A small append-only journal avoids rewriting all N paths per move.
    [Serializable]
    internal sealed class MigrationBackup
    {
        [Serializable]
        private sealed class Item
        {
            public string path, before, original, after;
            public bool directory;
            [NonSerialized] internal int index;
            [NonSerialized] internal bool recorded, writing, dirty;
        }

        internal sealed class SizeEstimate
        {
            internal string Directory;
            internal long Bytes, AvailableBytes;
            internal string Description => "Backup: " + EditorUtility.FormatBytes(Bytes) +
                (AvailableBytes >= 0 ? "  ·  " + EditorUtility.FormatBytes(AvailableBytes) + " free" : "") + "\n" + Directory;
        }

        internal static event Action<IReadOnlyList<string>> Restored;
        internal static Action<string> TestFault;
        [SerializeField] private List<Item> items = new();
        [SerializeField] private bool complete;
        [SerializeField] private int format;
        [NonSerialized] private string manifest;
        [NonSerialized] private Dictionary<string, Item> byPath;
        private const string Root = "Library/SimplyLocalize/Migrations";
        private static readonly UTF8Encoding Utf8 = new(false, true);
        private string DirectoryPath => Path.GetDirectoryName(manifest);
        private string Journal => Path.Combine(DirectoryPath, "changes.log");

        private static string Owner(LocalizationProjectConfig config)
        {
            string guid = config ? AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(config)) : null;
            if (string.IsNullOrEmpty(guid)) return null;
            string owner = Root + "/" + guid;
            EditorDataPath.Resolve("Library", owner.Substring(8));
            return owner;
        }

        internal static string Fingerprint(string path) => EditorFileTransaction.Fingerprint(path);

        private static string Check(string path)
        {
            path = path?.Replace('\\', '/');
            if (string.IsNullOrEmpty(path) || !path.StartsWith("Assets/", StringComparison.Ordinal) ||
                path.Split('/').Any(s => s.Length == 0 || s == ".." || s == "." || s.Contains(":") || s.TrimEnd(' ', '.') != s))
                throw new IOException("Migration requires a writable project asset: " + path);
            EditorDataPath.Resolve("Assets", path.Substring(7));
            return path;
        }

        private string CopyPath(Item item)
        {
            if (string.IsNullOrEmpty(item.before)) return null;
            if (!item.before.EndsWith(".bak", StringComparison.Ordinal) ||
                !int.TryParse(item.before.Substring(0, item.before.Length - 4), out int number) ||
                number < 0 || number + ".bak" != item.before)
                throw new IOException("Invalid checkpoint file name: " + item.before);
            return EditorDataPath.Resolve(DirectoryPath, item.before);
        }

        private static IEnumerable<string> Paths(LocalizationProjectConfig config, IEnumerable<string> paths) =>
            paths.Prepend(AssetDatabase.GetAssetPath(config)).Select(Check).Distinct(StringComparer.OrdinalIgnoreCase);

        internal static SizeEstimate Estimate(LocalizationProjectConfig config, IEnumerable<string> paths)
        {
            // Callers include only the affected groups and schemas, including proposed new files.
            var result = new SizeEstimate { Directory = Owner(config) ?? throw new IOException("Save the project config first."), AvailableBytes = -1 };
            foreach (string path in Paths(config, paths))
                if (File.Exists(path)) result.Bytes += new FileInfo(path).Length;
            try { result.AvailableBytes = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(result.Directory))).AvailableFreeSpace; }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is NotSupportedException) { }
            return result;
        }

        private void Save(bool finished)
        {
            string temporary = manifest + ".tmp";
            try
            {
                complete = finished;
                byte[] bytes = Utf8.GetBytes(JsonUtility.ToJson(this));
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }
                TestFault?.Invoke(finished ? "seal" : "begin");
                if (File.Exists(manifest)) File.Replace(temporary, manifest, null);
                else File.Move(temporary, manifest);
            }
            catch { complete = false; throw; }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        internal static MigrationBackup Begin(LocalizationProjectConfig config, IEnumerable<string> paths)
        {
            var targets = Paths(config, paths).ToList();
            var size = Estimate(config, targets);
            if (size.AvailableBytes >= 0 && size.AvailableBytes < size.Bytes)
                throw new IOException("Not enough disk space. " + size.Description);
            if (Pending(config)) throw new IOException("Resolve the interrupted migration in Settings before starting another.");
            string directory = size.Directory + "/" + DateTime.UtcNow.Ticks;
            if (Directory.Exists(directory)) throw new IOException("Checkpoint already exists: " + directory);
            Directory.CreateDirectory(directory);
            var backup = new MigrationBackup { format = 2, manifest = directory + "/checkpoint.json",
                byPath = new Dictionary<string, Item>(StringComparer.OrdinalIgnoreCase) };
            try
            {
                foreach (string path in targets)
                {
                    if (Directory.Exists(path)) throw new IOException("Expected a file: " + path);
                    var item = backup.Add(path, false);
                    if (File.Exists(path))
                    {
                        item.before = item.index + ".bak";
                        string copy = backup.CopyPath(item);
                        TestFault?.Invoke("copy");
                        File.Copy(path, copy);
                        item.original = Fingerprint(copy);
                        if (item.original.Length == 0 || item.original != Fingerprint(path))
                            throw new IOException("File changed during backup: " + path);
                    }
                    // Folder .meta files belong to this operation only when neither existed.
                    for (string parent = Parent(path); parent != "Assets" && !Directory.Exists(parent); parent = Parent(parent))
                    {
                        string meta = parent + ".meta";
                        if (File.Exists(meta)) throw new IOException("An orphaned folder metadata file exists: " + meta);
                        if (!backup.byPath.ContainsKey(meta)) backup.Add(meta, true);
                    }
                }
                backup.Save(false);
                return backup;
            }
            catch { backup.Cleanup(); throw; }
        }

        private static string Parent(string path) => path.Substring(0, path.LastIndexOf('/'));
        private Item Add(string path, bool directory)
        {
            var item = new Item { index = items.Count, path = path, directory = directory, original = "", after = "" };
            byPath.Add(path, item);
            items.Add(item);
            return item;
        }

        private Item Lookup(string path) => byPath.TryGetValue(path.Replace('\\', '/'), out var item) ? item
            : throw new IOException("Path was not in the migration plan: " + path);

        internal void TrackDirty(IEnumerable<string> paths)
        {
            foreach (string path in paths) Lookup(path).dirty = true;
        }

        // Native Unity saves may fail after modifying a file but before Record.
        // Limit live rollback to the files actually handed to Unity.
        internal void BeginWrite(IEnumerable<string> paths)
        {
            var claimed = paths.Select(Lookup).Distinct().ToArray();
            foreach (var item in claimed)
                if (Fingerprint(item.path) != (item.recorded ? item.after : item.original))
                    throw new IOException("File changed before saving: " + item.path);
            foreach (var item in claimed)
            {
                item.writing = true;
                ClaimParents(item);
            }
        }

        private void ClaimParents(Item item)
        {
            for (string parent = Parent(item.path); parent != "Assets"; parent = Parent(parent))
                if (byPath.TryGetValue(parent + ".meta", out var meta) && meta.directory && !meta.recorded)
                    meta.writing = true;
        }

        internal void PlanMove(string from, string to)
        {
            var changes = new List<(Item item, string hash)>();
            foreach (string suffix in new[] { "", ".meta" })
            {
                var source = Lookup(from + suffix);
                var target = Lookup(to + suffix);
                if (source.original.Length == 0 || Fingerprint(source.path) != source.original ||
                    target.original.Length != 0 || File.Exists(target.path))
                    throw new IOException("Move conflicts with the checkpoint: " + source.path + " → " + target.path);
                changes.Add((source, ""));
                changes.Add((target, source.original));
            }
            Append(changes);
            ClaimParents(Lookup(to));
        }

        internal void RecordMove(string from, string to)
        {
            var paths = new[] { from, from + ".meta", to, to + ".meta" };
            RecordPaths(paths, verifyMove: true);
        }

        internal void PlanWrites(IEnumerable<LocalizationProjectChange.FileChange> files)
        {
            using var hash = System.Security.Cryptography.SHA256.Create();
            Append(files.Where(f => !EditorFileTransaction.Equal(f.Before, f.After)).Select(f =>
                (Lookup(f.Path), f.After == null ? "" : Convert.ToBase64String(hash.ComputeHash(f.After)))));
        }

        internal void Record(params string[] paths) => RecordPaths(paths, verifyMove: false);

        private void RecordPaths(IEnumerable<string> paths, bool verifyMove)
        {
            var changes = new List<(Item item, string hash)>();
            foreach (string path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var item = Lookup(path);
                string hash = Fingerprint(item.path);
                if (verifyMove && (!item.recorded || hash != item.after))
                    throw new IOException("Unexpected file change during move: " + item.path);
                changes.Add((item, hash));
                for (string parent = Parent(item.path); parent != "Assets"; parent = Parent(parent))
                    if (byPath.TryGetValue(parent + ".meta", out var meta) && meta.directory && !meta.recorded && File.Exists(meta.path))
                        changes.Add((meta, Fingerprint(meta.path)));
            }
            Append(changes);
        }

        private void Append(IEnumerable<(Item item, string hash)> changes)
        {
            var lines = new StringBuilder();
            foreach (var (item, hash) in changes)
            {
                item.after = hash; item.recorded = true; item.writing = false;
                lines.Append(item.index).Append('\t').Append(hash).Append('\n');
            }
            if (lines.Length == 0) return;
            byte[] data = Utf8.GetBytes(lines.ToString());
            using var file = new FileStream(Journal, FileMode.Append, FileAccess.Write, FileShare.Read);
            file.Write(data, 0, data.Length);
            file.Flush(true);
        }

        internal void Seal()
        {
            var all = items;
            foreach (var item in all)
            {
                string current = Fingerprint(item.path);
                if ((item.recorded ? item.after : item.original) != current)
                    throw new IOException("File changed before completing migration: " + item.path);
                item.after = current;
            }
            items = all.Where(i => i.original != i.after).ToList();
            if (items.Count == 0) { items = all; Cleanup(); return; }
            try { Save(true); }
            catch { items = all; throw; }
            DeleteBackupFile(Journal);
            foreach (var item in all.Where(i => i.original == i.after && !string.IsNullOrEmpty(i.before)))
                DeleteBackupFile(CopyPath(item));
        }

        internal static string Latest(LocalizationProjectConfig config)
        {
            string owner = Owner(config);
            if (owner == null || !Directory.Exists(owner)) return null;
            foreach (var directory in Directory.GetDirectories(owner).OrderByDescending(p => p, StringComparer.Ordinal))
            {
                string path = EditorDataPath.Resolve(owner, Path.Combine(Path.GetFileName(directory), "checkpoint.json"));
                if (File.Exists(path)) return path;
            }
            return null;
        }

        private static MigrationBackup Read(string path)
        {
            var backup = JsonUtility.FromJson<MigrationBackup>(File.ReadAllText(path, Utf8));
            if (backup?.items == null || (backup.format != 0 && backup.format != 2))
                throw new IOException("Invalid migration checkpoint: " + path);
            backup.manifest = path;
            if (backup.format == 0) throw new IOException("This older backup has no checksums for the originals. Review and restore the files manually in " + backup.DirectoryPath);
            if (backup.complete) return backup;
            if (File.Exists(backup.Journal))
            {
                EditorDataPath.Resolve(backup.DirectoryPath, "changes.log");
                foreach (string line in File.ReadLines(backup.Journal, Utf8))
                {
                    int tab = line.IndexOf('\t');
                    if (tab < 1 || !int.TryParse(line.Substring(0, tab), out int i) || i < 0 || i >= backup.items.Count)
                        throw new IOException("Damaged migration journal: " + backup.Journal);
                    var item = backup.items[i];
                    item.recorded = true;
                    item.after = line.Substring(tab + 1);
                }
            }
            return backup;
        }

        internal static bool Pending(LocalizationProjectConfig config)
        {
            string path = Latest(config);
            return path != null && !Read(path).complete;
        }

        internal static string Describe(string path)
        {
            long bytes = Directory.EnumerateFiles(Path.GetDirectoryName(path), "*.bak").Sum(p => new FileInfo(p).Length);
            return EditorUtility.FormatBytes(bytes) + "  ·  " + File.GetCreationTime(path).ToString("g") + "\n" +
                Path.GetDirectoryName(path) + "\n\nStored locally in Library until restored or the Library is cleared.";
        }

        internal static void Retire(LocalizationProjectConfig config, string path)
        {
            if (path == null || Latest(config) != path) throw new IOException("The checkpoint changed. Refresh Settings.");
            // A user who recovered manually can keep the files without blocking a future migration.
            File.Move(path, Path.Combine(Path.GetDirectoryName(path), "retired.json"));
        }

        internal static void RestoreLast(LocalizationProjectConfig config)
        {
            string path = Latest(config) ?? throw new InvalidOperationException("No migration to restore.");
            Read(path).Restore(false);
        }

        internal void CancelIfUnchanged()
        {
            if (items.All(i => Fingerprint(i.path) == i.original)) Cleanup();
        }

        // Only the live operation may unwind writes made by Unity before an exception.
        // On reopening, an unknown write must always be resolved by the user.
        internal void Rollback() => Restore(true);
        internal void Restore() => Restore(false);
        private void Restore(bool live)
        {
            var dirty = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using var transaction = new EditorFileTransaction();
            foreach (var item in items)
            {
                string path = Check(item.path);
                if (item.directory && (!path.EndsWith(".meta", StringComparison.Ordinal) || !string.IsNullOrEmpty(item.before)))
                    throw new IOException("Invalid folder record: " + path);
                if (item.directory) Check(path.Substring(0, path.Length - ".meta".Length));
                if (live && item.dirty) dirty.Add(path);
                if (!complete && !item.recorded && !item.writing && (live || item.directory)) continue;
                string copy = CopyPath(item);
                if (copy != null && !File.Exists(copy)) throw new IOException("Missing migration backup: " + copy);
                string original = item.original;
                if (original == null || (copy == null) != (original.Length == 0))
                    throw new IOException("Damaged migration checkpoint: " + path);
                string current = Fingerprint(path);
                if (!item.directory && !path.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)
                    && AssetDatabase.IsMainAssetAtPathLoaded(path))
                {
                    var asset = AssetDatabase.LoadMainAssetAtPath(path);
                    if (asset && EditorUtility.IsDirty(asset))
                    {
                        if (!live) throw new IOException("Unsaved edits: " + path);
                        dirty.Add(path);
                    }
                }
                if (current == original && (!complete || live)) continue;
                if (!(live && item.writing) && ((!complete && !item.recorded) || current != (item.after ?? "")))
                    throw new IOException("Changed since migration. Resolve the conflict first: " + path);
                if (!item.directory) transaction.RestoreFromFile(path, current, original, copy);
            }
            transaction.Execute();
            foreach (var item in items.Where(i => i.directory && (complete || i.recorded || live && i.writing))
                                      .OrderByDescending(i => i.path.Length))
            {
                string folderPath = item.path.Substring(0, item.path.Length - ".meta".Length);
                if (Directory.Exists(folderPath) && Directory.EnumerateFileSystemEntries(folderPath).Any()) continue;
                if (Directory.Exists(folderPath)) Directory.Delete(folderPath);
                if ((live && item.writing || Fingerprint(item.path) == item.after) && File.Exists(item.path)) File.Delete(item.path);
            }
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            foreach (string path in dirty)
                if (File.Exists(path)) AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
            Restored?.Invoke(items.Select(i => i.path).ToArray());
            LocalizationEditorReaders.Invalidate();
            Cleanup();
        }

        // Only remove this operation's own files. Unknown files and other snapshots survive.
        private void Cleanup()
        {
            if (File.Exists(manifest)) File.Delete(manifest);
            DeleteBackupFile(Journal);
            foreach (var item in items)
                if (!string.IsNullOrEmpty(item.before)) DeleteBackupFile(CopyPath(item));
            if (Directory.Exists(DirectoryPath) && !Directory.EnumerateFileSystemEntries(DirectoryPath).Any())
                Directory.Delete(DirectoryPath);
        }

        private static void DeleteBackupFile(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch (IOException e) { Debug.LogWarning("Keep migration backup: " + e.Message); }
            catch (UnauthorizedAccessException e) { Debug.LogWarning("Keep migration backup: " + e.Message); }
        }
    }
}
