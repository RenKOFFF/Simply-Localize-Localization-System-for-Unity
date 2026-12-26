using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using SimplyLocalize.Editor.Utilities;
using UnityEditor;
using UnityEngine;

namespace SimplyLocalize.Editor.Data
{
    internal sealed class TextSetSplit : IDisposable
    {
        private readonly LocalizationProjectConfig config;
        private readonly LocalizationProjectEdit edit;
        private readonly LocalizationDraftBaseline baseline;
        private readonly HashSet<string> selection, keys, assets;
        private readonly Dictionary<string, byte[]> bindingHashes = new(StringComparer.Ordinal);
        private HashSet<string> files;
        private bool reviewed, disposed;
        internal readonly SetCodeReview Code;
        internal readonly List<string> Notes = new();
        internal readonly List<string> Bindings = new();

        internal TextSetSplit(LocalizationProjectConfig config, string from, string to, IEnumerable<string> ids,
            IReadOnlyDictionary<string, string> destinations = null, bool deferReview = false)
        {
            this.config = config;
            if (from == to) throw new ArgumentException("Choose another set.");
            selection = new HashSet<string>(ids, StringComparer.Ordinal);
            var source = config.Sets.Single(s => s.Id == from);
            var target = config.Sets.Single(s => s.Id == to);
            var entries = source.Entries.Where(e => selection.Contains(e.Id) && e.Kind == LocalizationEntryKind.Text).ToArray();
            if (entries.Length == 0 || selection.Count != entries.Length) throw new ArgumentException("Select text entries from the source set.");
            foreach (var channel in config.Channels.Where(c => c.SetIds.Contains(from)))
            {
                if (!channel.SetIds.Contains(to)) throw new InvalidOperationException("Connect " + target.Name + " to " + channel.Name + " before splitting.");
                if (!channel.StartupSetIds.Contains(to)) Notes.Add(channel.Name + ": acquire the target set before reading it in code. The proposed calls do not load it.");
            }
            keys = new HashSet<string>(entries.Select(e => e.Key), StringComparer.Ordinal);
            var duplicate = target.Entries.FirstOrDefault(e => keys.Contains(e.Key));
            if (duplicate != null) throw new InvalidOperationException("Duplicate key in the destination: " + duplicate.Key);
            edit = new LocalizationProjectEdit(config, from, to);
            try
            {
                baseline = edit.CaptureBaseline();
                foreach (var entry in entries) edit.MoveTextEntry(entry.Id, to, destinations);
                edit.Draft.ValidateOrThrow();
                Notes.Add(entries.Length + " keys · " + source.Name + " → " + target.Name + " · " +
                    string.Join(", ", source.Sources.Select(l => l.Language)));
                Notes.AddRange(edit.TextPaths);
                Code = new SetCodeReview(config, from, to, keys);
                assets = AssetPaths();
                if (!deferReview) { Scan(default, null); reviewed = true; }
            }
            catch { edit.Dispose(); throw; }
        }

        internal async Task ReviewAsync(CancellationToken token, IProgress<string> progress = null)
        {
            if (disposed || reviewed) throw new InvalidOperationException("Create a new split preview to rescan.");
            await Task.Run(() => Scan(token, progress), token);
            token.ThrowIfCancellationRequested();
            ValidateProject();
            reviewed = true;
        }

        private static bool BindingFile(string path) => path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(".unity", StringComparison.OrdinalIgnoreCase);
        private static bool Relevant(string path) => BindingFile(path) || path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);
        private static HashSet<string> AssetPaths() => new(AssetDatabase.GetAllAssetPaths().Where(p =>
            p.StartsWith("Assets/", StringComparison.Ordinal) && Relevant(p)), StringComparer.Ordinal);

        // Include files created on disk before Unity imports them. Imported symlinks are already in assets.
        private HashSet<string> FileList(CancellationToken token)
        {
            var result = new HashSet<string>(assets, StringComparer.Ordinal);
            var folders = new Stack<string>();
            folders.Push("Assets");
            while (folders.Count != 0)
            {
                token.ThrowIfCancellationRequested();
                string folder = folders.Pop();
                foreach (string path in Directory.EnumerateFiles(folder))
                    if (Relevant(path)) result.Add(path.Replace('\\', '/'));
                foreach (string path in Directory.EnumerateDirectories(folder))
                    if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0) folders.Push(path);
            }
            return result;
        }

        private void Scan(CancellationToken token, IProgress<string> progress)
        {
            files = FileList(token);
            Code.Scan(token, progress);
            if (Code.Notice != null) Notes.Add(Code.Notice);
            var bindings = files.Where(BindingFile).OrderBy(p => p, StringComparer.Ordinal).ToArray();
            foreach (string path in bindings)
            {
                token.ThrowIfCancellationRequested();
                if (bindingHashes.Count % 50 == 0) progress?.Report($"Checking scenes and prefabs… {bindingHashes.Count} / {bindings.Length}");
                bindingHashes.Add(path, ReadBinding(path, true, token));
            }
        }

        // Hash and inspect the same bytes. Never open scenes or instantiate user components.
        private byte[] ReadBinding(string path, bool inspect, CancellationToken token)
        {
            using var file = File.OpenRead(path);
            using var hash = SHA256.Create();
            using var stream = new CryptoStream(file, hash, CryptoStreamMode.Read);
            using var input = new StreamReader(stream);
            if (inspect && input.Peek() == '%' && input.ReadLine()?.StartsWith("%YAML", StringComparison.Ordinal) == true)
            {
                int line = 1;
                for (string text; (text = input.ReadLine()) != null;)
                {
                    line++;
                    if ((line & 255) == 0) token.ThrowIfCancellationRequested();
                    string field = text.TrimStart();
                    if (field.StartsWith("_entryId: ") && selection.Contains(field.Substring(10).Trim()))
                        Bindings.Add(path + ":" + line + " · entry ID preserved");
                    else if (field.StartsWith("_key: ") && keys.Contains(field.Substring(6).Trim().Trim('"', '\'')))
                        Bindings.Add(path + ":" + line + " · review string binding " + field.Substring(6));
                    else if (field == "propertyPath: _key" || field.EndsWith("._key") && field.StartsWith("propertyPath:"))
                        Bindings.Add(path + ":" + line + " · check prefab override");
                }
            }
            else
            {
                if (inspect) Bindings.Add(path + " · binary, check manually");
                var buffer = new byte[65536];
                while (stream.Read(buffer, 0, buffer.Length) > 0) token.ThrowIfCancellationRequested();
            }
            return hash.Hash;
        }

        private void ValidateProject()
        {
            if (disposed) throw new ObjectDisposedException(nameof(TextSetSplit));
            if (EditorApplication.isCompiling || EditorApplication.isUpdating || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Wait for Edit Mode and a completed compilation.");
            baseline.Validate();
            Code.ValidateContext();
            if (!assets.SetEquals(AssetPaths())) throw new IOException("Scripts, scenes or prefabs changed. Rescan before applying.");
        }

        private void ValidateFiles(CancellationToken token, IProgress<string> progress)
        {
            if (!reviewed || disposed) throw new InvalidOperationException("Complete the review before applying.");
            progress?.Report("Checking scripts against the preview…");
            if (!files.SetEquals(FileList(token))) throw new IOException("Scripts, scenes or prefabs changed. Rescan before applying.");
            Code.ValidateFiles(token);
            int count = 0;
            foreach (var pair in bindingHashes)
            {
                token.ThrowIfCancellationRequested();
                if (count++ % 50 == 0) progress?.Report($"Verifying scenes and prefabs… {count} / {bindingHashes.Count}");
                if (!EditorFileTransaction.Equal(pair.Value, ReadBinding(pair.Key, false, token)))
                    throw new IOException("Scene or prefab changed since preview. Rescan: " + pair.Key);
            }
        }

        internal string BackupDescription => MigrationBackup.Estimate(config,
            edit.TextPaths.Concat(Code.Suggestions.Where(c => c.selected).Select(c => c.file).Distinct())).Description;

        internal void Apply() { ValidateFiles(default, null); Commit(); }

        internal async Task<bool> ApplyAsync(CancellationToken token, IProgress<string> progress = null, Action<Action> run = null)
        {
            await Task.Run(() => ValidateFiles(token, progress), token);
            token.ThrowIfCancellationRequested();
            bool done = false;
            void Save() { Commit(); done = true; }
            if (run == null) Save(); else run(Save);
            return done;
        }

        private void Commit()
        {
            ValidateProject();
            edit.ScriptChanges.Clear();
            Code.Stage(edit);
            var backup = MigrationBackup.Begin(config, edit.TextPaths.Concat(edit.ScriptChanges.Select(c => c.Path)));
            EditorApplication.LockReloadAssemblies();
            bool committed = false;
            try
            {
                edit.CommitWithBackup(backup);
                committed = true;
                backup.Seal();
            }
            catch
            {
                if (committed) backup.Rollback();
                else backup.CancelIfUnchanged();
                throw;
            }
            finally { EditorApplication.UnlockReloadAssemblies(); }
            LocalizationEditorReaders.Invalidate();
        }

        public void Dispose() { disposed = true; edit.Dispose(); }
    }
}
