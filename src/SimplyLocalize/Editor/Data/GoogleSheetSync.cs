using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;

namespace SimplyLocalize.Editor.Data
{
    internal sealed class GoogleSheetBinding
    {
        private const string DirectoryName = "ProjectSettings/SimplyLocalize/GoogleSheets";
        internal readonly string Path;
        private byte[] before;
        internal GoogleWorksheet Target { get; private set; }
        internal JObject Baseline { get; private set; } = new();

        internal static PlayerSheetLink GameLink(LocalizationProjectConfig config, string channel, TranslationTableLibrary.Table table) =>
            config.PlayerSheets?.FirstOrDefault(s => s.Channel == channel && s.Set == table.SetId &&
                s.Columns.Any(c => table.Addresses.TryGetValue(c.Language, out string address) && c.Address == address));

        internal GoogleSheetBinding(LocalizationProjectConfig config, string channel, TranslationTableLibrary.Table table, bool release = false)
        {
            string key = string.Join("\n", AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(config)), channel, table.SetId, table.Provider, table.Pattern);
            Path = (release ? DirectoryName + "/Release" : DirectoryName) + "/" + GoogleWorksheet.Hash(key) + ".json";
            before = EditorFileTransaction.Read(Path);
            if (before == null) return;
            var saved = GoogleSheetsApi.Parse(Encoding.UTF8.GetString(before));
            Target = new GoogleWorksheet((string)saved["worksheet"]);
            Baseline = saved["baseline"] as JObject ?? throw new FormatException("Invalid Google Sheets baseline at " + Path);
        }

        internal void Link(GoogleWorksheet target)
        {
            if (target.Url == Target?.Url) return;
            string directory = System.IO.Path.GetDirectoryName(Path);
            if (Directory.Exists(directory))
                foreach (string file in Directory.GetFiles(directory, "*.json"))
                    if (System.IO.Path.GetFullPath(file) != System.IO.Path.GetFullPath(Path) &&
                        (string)GoogleSheetsApi.Parse(File.ReadAllText(file))["worksheet"] == target.Url)
                        throw new InvalidOperationException("This worksheet is already linked to another table in this project.");
            Save(target, new JObject());
        }

        internal void CheckCurrent()
        {
            if (!EditorFileTransaction.Equal(before, EditorFileTransaction.Read(Path)))
                throw new InvalidOperationException("Worksheet settings changed. Preview the changes again.");
        }

        internal void Unlink()
        {
            using var transaction = new EditorFileTransaction();
            transaction.Add(Path, before, null); transaction.Execute();
            before = null; Target = null; Baseline = new JObject();
        }

        internal void Save(GoogleWorksheet target, JObject baseline)
        {
            var json = new JObject { ["worksheet"] = target.Url, ["baseline"] = baseline };
            var bytes = Encoding.UTF8.GetBytes(json.ToString(Formatting.Indented) + "\n");
            using var transaction = new EditorFileTransaction();
            transaction.Add(Path, before, bytes); transaction.Execute();
            before = bytes; Target = target; Baseline = baseline;
        }
    }

    internal sealed class GoogleSheetSync
    {
        private readonly LocalizationProjectConfig config;
        private readonly string channel;
        private readonly TranslationTableLibrary.Table table;
        private readonly GoogleSheetBinding binding;
        private readonly GoogleWorksheet target;
        private readonly GoogleSheetsApi api;
        private readonly JObject local;
        private readonly string[] languages;
        private static readonly HashSet<string> Applying = new(StringComparer.Ordinal);
        internal readonly GoogleSheetGrid Grid;
        internal readonly GoogleSheetMerge Merge;
        internal bool NeedsApply => Grid.Setup.Count != 0 || Merge.Changes.Count != 0 || !JToken.DeepEquals(local, binding.Baseline);

        internal GoogleSheetSync(LocalizationProjectConfig config, string channel, TranslationTableLibrary.Table table,
            GoogleSheetBinding binding, GoogleSheetsApi api, JObject response, JObject localRows = null)
        {
            this.config = config; this.channel = channel; this.table = table; this.binding = binding; target = binding.Target; this.api = api;
            languages = config.Channels.Single(c => c.Id == channel).Languages.Where(table.Addresses.ContainsKey).ToArray();
            local = localRows ?? ReadLocal();
            Grid = new GoogleSheetGrid(target, response, languages, local, binding.Baseline);
            Merge = new GoogleSheetMerge(binding.Baseline, local, Grid.Rows);
        }

        internal static async Task<GoogleSheetSync> Preview(LocalizationProjectConfig config, string channel, TranslationTableLibrary.Table table,
            GoogleSheetBinding binding, GoogleSheetsApi api, CancellationToken ct)
        {
            binding.CheckCurrent();
            var target = binding.Target ?? throw new InvalidOperationException("Link a worksheet first.");
            var response = await api.Read(target, ct);
            ct.ThrowIfCancellationRequested(); binding.CheckCurrent();
            if (binding.Target.Url != target.Url) throw new InvalidOperationException("Worksheet changed. Preview again.");
            return new GoogleSheetSync(config, channel, table, binding, api, response);
        }

        private JObject ReadLocal() => ReadLocal(config, channel, table, languages);

        internal static JObject ReadLocal(LocalizationProjectConfig config, string channel, TranslationTableLibrary.Table table, string[] languages)
        {
            var library = new TranslationTableLibrary(config, channel, onlySet: table.SetId);
            var current = library.Tables.SingleOrDefault(t => t.Provider == table.Provider && t.Pattern == table.Pattern);
            if (current == null || current.Addresses.Count != table.Addresses.Count ||
                !table.Addresses.All(p => current.Addresses.TryGetValue(p.Key, out var address) && address == p.Value))
                throw new InvalidOperationException("Table sources changed. Reopen the Tools tab.");
            var data = EditorProjectTextData.Load(config, channel, table.SetId);
            return LocalRows(data, table, languages);
        }

        internal static JObject LocalRows(EditorProjectTextData data, TranslationTableLibrary.Table table, IEnumerable<string> languages)
        {
            var rows = new JObject();
            foreach (var entry in data.Entries)
            {
                JObject row = null;
                foreach (string lang in languages)
                    if (data.TryGetDirect(entry.Key, lang, out var cell) && TranslationTableLibrary.Contains(table, table.SetId, lang, cell.Source))
                    {
                        row ??= new JObject { ["Key"] = entry.Value };
                        if (!string.IsNullOrEmpty(cell.Value)) row[lang] = cell.Value;
                    }
                if (row != null) rows.Add(entry.Key, row);
            }
            return rows;
        }

        // Local edits use the same validated, undoable transaction as the Translations editor.
        private void Stage(LocalizationProjectEdit edit, JObject result)
        {
            var set = edit.Draft.Sets.Single(s => s.Id == table.SetId);
            var reader = new ResourcesEditorTextReader();
            var sharedAddresses = new HashSet<string>(edit.Draft.Sets
                .SelectMany(s => s.Sources).SelectMany(r => r.Sources)
                .Where(s => s.Kind == LocalizationSourceKind.TextTable && s.ProviderId == table.Provider)
                .GroupBy(s => s.Address, StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() > 1).Select(g => g.Key), StringComparer.OrdinalIgnoreCase);
            var protectedKeys = new HashSet<string>(StringComparer.Ordinal);
            var unregistered = new HashSet<string>(StringComparer.Ordinal);
            var registered = new HashSet<string>(set.Entries.Where(e => e.Kind == LocalizationEntryKind.Text).Select(e => e.Key), StringComparer.Ordinal);
            foreach (var route in set.Sources)
                foreach (var source in route.Sources.Where(s => s.Kind == LocalizationSourceKind.TextTable))
                {
                    bool belongs = languages.Contains(route.Language) && TranslationTableLibrary.Contains(table, set.Id, route.Language, source);
                    foreach (string key in reader.Read(source).Values.Keys)
                    {
                        if (!belongs || sharedAddresses.Contains(source.Address)) protectedKeys.Add(key);
                        if (!registered.Contains(key)) unregistered.Add(key);
                    }
                }
            foreach (var deleted in local.Properties().Where(p => result[p.Name] == null))
            {
                string key = (string)deleted.Value["Key"];
                if (protectedKeys.Contains(key)) throw new InvalidOperationException("Removing " + key + " would affect another table.");
                edit.RemoveTextEntry(deleted.Name);
            }
            foreach (var pair in result.Properties())
            {
                var old = (JObject)local[pair.Name];
                var row = (JObject)pair.Value;
                if (JToken.DeepEquals(old, row)) continue;
                string key = (string)row["Key"];
                if (unregistered.Contains(key)) throw new InvalidOperationException("Register the existing source key in Unity before syncing: " + key);
                if (old == null)
                {
                    if (edit.Draft.Sets.Any(s => s.Entries.Any(e => e.Id == pair.Name))) throw new InvalidOperationException("Entry ID belongs to another table: " + key);
                    set.AddEntry(key, LocalizationEntryKind.Text, pair.Name);
                }
                else if (key != (string)old["Key"])
                {
                    if (protectedKeys.Contains((string)old["Key"])) throw new InvalidOperationException("Renaming " + old["Key"] + " would affect another table.");
                    edit.RenameTextEntry(pair.Name, key);
                }
                foreach (string lang in languages)
                {
                    string value = (string)row[lang] ?? "";
                    if (value != ((string)old?[lang] ?? "") || old == null && row.Count == 1 && lang == languages[0])
                    {
                        if (sharedAddresses.Contains(table.Addresses[lang]))
                            throw new InvalidOperationException("This translation uses a shared source: " + table.Addresses[lang]);
                        edit.SetTranslation(pair.Name, lang, value, table.Addresses[lang]);
                    }
                }
            }
            edit.Draft.ValidateOrThrow();
        }

        internal async Task Apply(CancellationToken ct)
        {
            if (!Applying.Add(binding.Path)) throw new InvalidOperationException("This table is already synchronizing.");
            try
            {
                var result = Merge.Result();
                var latest = await api.Read(target, ct);
                ct.ThrowIfCancellationRequested(); binding.CheckCurrent();
                var now = ReadLocal();
                var grid = new GoogleSheetGrid(target, latest, languages, now, binding.Baseline);
                if (binding.Target.Url != target.Url || !JToken.DeepEquals(local, now) || !JToken.DeepEquals(Grid.Snapshot, grid.Snapshot))
                    throw new InvalidOperationException("Unity or the worksheet changed since preview. Preview again.");
                using var edit = JToken.DeepEquals(local, result) ? null : new LocalizationProjectEdit(config, table.SetId);
                if (edit != null) Stage(edit, result);
                var writes = grid.Writes(result);
                if (writes.Count > 0)
                {
                    await api.Write(target, writes, ct);
                    var verified = new GoogleSheetGrid(target, await api.Read(target, ct), languages, result, binding.Baseline);
                    if (verified.Writes(result).Count != 0) throw new InvalidOperationException("Worksheet changed during sync. Preview again.");
                }
                ct.ThrowIfCancellationRequested(); binding.CheckCurrent();
                if (edit != null) LocalizationProjectUndo.Record(edit.Commit(), "Sync Google Sheets translations");
                if (!JToken.DeepEquals(ReadLocal(), result)) throw new InvalidOperationException("Unity changed during sync. Preview again.");
                binding.Save(target, result);
            }
            finally { Applying.Remove(binding.Path); }
        }
    }
}
