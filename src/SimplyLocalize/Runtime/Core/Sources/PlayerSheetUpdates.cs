using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace SimplyLocalize
{
    internal sealed class PlayerSheetUpdates
    {
        private sealed class Table
        {
            internal string Channel, Set, Url;
            internal PlayerSheetLink Link;
            internal Dictionary<string, LocalizationSourceReference> Sources;
            internal Dictionary<string, string> Ids;
            internal bool Checked, RefreshPending;
            internal Task RefreshTask;
            internal Dictionary<string, Dictionary<string, string>> Values;
            internal string PendingCsv, StagedCsv, CachePath, Fingerprint;
            internal PlayerSheetSchema Schema, VerifiedCacheSchema;
        }

        private readonly List<Table> tables = new();
        private readonly Dictionary<(string channel, string set, string language, string address), Table> routes = new();
        private readonly LocalizationRuntimeOptions limits;
        private readonly Func<string, Stopwatch, CancellationToken, Task<string>> fetch;
        private readonly string cacheDirectory;
        private readonly bool waitAtStartup;

        internal PlayerSheetUpdates(LocalizationProjectConfig config, LocalizationRuntimeOptions limits,
            Func<string, Stopwatch, CancellationToken, Task<string>> fetch = null, string cacheDirectory = null)
        {
            this.limits = limits;
            waitAtStartup = config.SheetUpdates == SheetUpdateMode.WaitAtStartup;
            this.fetch = fetch ?? PlayerSheetDownload.Fetch;
            this.cacheDirectory = cacheDirectory ?? Path.Combine(Application.persistentDataPath, "SimplyLocalize", "Sheets");
            foreach (var link in config.PlayerSheets)
            {
                var set = config.Sets.FirstOrDefault(s => s.Id == link.Set);
                var channel = config.Channels.FirstOrDefault(c => c.Id == link.Channel);
                if (set == null || channel == null || !channel.SetIds.Contains(set.Id)) continue;
                var table = new Table { Channel = channel.Id, Set = set.Id, Url = link.Url, Link = link,
                    Ids = set.Entries.Where(e => e.Kind == LocalizationEntryKind.Text).ToDictionary(e => e.Key, e => e.Id),
                    Sources = new(StringComparer.Ordinal) };
                foreach (var column in link.Columns)
                {
                    if (!channel.Languages.Contains(column.Language)) continue;
                    var source = set.Sources.FirstOrDefault(s => s.Language == column.Language)?.Sources.FirstOrDefault(
                        s => s.Kind == LocalizationSourceKind.TextTable && s.ProviderId == LocalizationSourceReference.ResourcesProvider && s.Address == column.Address);
                    if (source == null) continue;
                    table.Sources.Add(column.Language, new(source.ProviderId, source.Address, source.Kind));
                    routes.Add((channel.Id, set.Id, column.Language, source.Address), table);
                }
                if (table.Sources.Count > 0) tables.Add(table);
            }
        }

        internal Task Prepare(Func<string, string, bool> active, CancellationToken token)
        {
            var elapsed = Stopwatch.StartNew();
            return Task.WhenAll(tables.Where(t => !t.Checked && active(t.Channel, t.Set)).Select(t => Load(t, elapsed, token)));
        }

        private async Task Load(Table table, Stopwatch elapsed, CancellationToken token)
        {
            try
            {
                string path = Path.Combine(cacheDirectory, table.Link.CacheId + ".csv");
                table.CachePath = path;
                try { await ReadLocal(table, path, token); }
                catch (Exception e) when (!(e is OperationCanceledException))
                {
                    UnityEngine.Debug.LogWarning("[SimplyLocalize] Ignoring unreadable worksheet cache. " + e.Message);
                }
                table.RefreshPending = !waitAtStartup;
                if (!table.RefreshPending)
                {
                    string csv = await fetch(PlayerSheetLink.CsvUrl(table.Url), elapsed, token);
                    token.ThrowIfCancellationRequested();
                    await PrepareSchema(table, token);
                    SetCandidate(table, csv);
                }
            }
            catch (Exception e) when (!(e is OperationCanceledException))
            {
                UnityEngine.Debug.LogWarning("[SimplyLocalize] Worksheet or cache unavailable. " + e.Message);
            }
            token.ThrowIfCancellationRequested();
            table.Checked = true;
        }

        private async Task ReadLocal(Table table, string path, CancellationToken token)
        {
            if (!File.Exists(path) && !File.Exists(path + ".next")) return;
            if (!RestoreSchemaIndex(table))
            {
                await PrepareSchema(table, token);
                SaveSchemaIndex(table);
            }
            string staged = PlayerSheetDownload.ReadCache(path + ".next", table.Fingerprint);
            if (staged != null)
            {
                try { table.Values = ParseCached(table, staged); table.PendingCsv = table.StagedCsv = staged; }
                catch (FormatException e) { UnityEngine.Debug.LogWarning("[SimplyLocalize] Ignoring staged worksheet. " + e.Message); }
            }
            if (table.Values == null)
            {
                string cached = PlayerSheetDownload.ReadCache(path, table.Fingerprint);
                if (cached != null) table.Values = ParseCached(table, cached);
            }
        }

        private async Task PrepareSchema(Table table, CancellationToken token)
        {
            if (table.Schema != null) return;
            var schema = new PlayerSheetSchema(table.Sources.Keys);
            var provider = new ResourcesLocalizationSourceProvider();
            foreach (var source in table.Sources)
            {
                var lease = await provider.LoadAsync(new LocalizationSourceRequest(source.Value, source.Key, null, limits), token);
                try
                {
                    foreach (var cell in lease.Data.Text)
                        if (table.Ids.TryGetValue(cell.Key, out string id)) schema.Add(id, cell.Key, source.Key, cell.Value);
                }
                finally { await lease.ReleaseAsync(); }
            }
            table.Schema = schema;
            table.Fingerprint = schema.Fingerprint();
        }

        // A built player's Resources never change in place. Reuse its verified worksheet membership
        // so opening a cached translation does not load every bundled language before the first scene.
        private bool RestoreSchemaIndex(Table table)
        {
            if (Application.isEditor || string.IsNullOrEmpty(Application.buildGUID)) return false;
            string index;
            try { index = PlayerSheetDownload.ReadCache(table.CachePath + ".index", Application.buildGUID); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { return false; }
            if (index == null) return false;
            string[] parts = index.Split('\n');
            if (parts.Length < 2 || parts[0].Length != 64) return false;
            var ids = new HashSet<string>(parts.Skip(1), StringComparer.Ordinal);
            var schema = new PlayerSheetSchema(table.Sources.Keys);
            foreach (var entry in table.Ids)
                if (ids.Remove(entry.Value)) schema.Add(entry.Value, entry.Key, "", "");
            if (ids.Count != 0) return false;
            table.Fingerprint = parts[0]; table.VerifiedCacheSchema = schema;
            return true;
        }

        private static void SaveSchemaIndex(Table table)
        {
            if (table.Schema == null || Application.isEditor || string.IsNullOrEmpty(Application.buildGUID)) return;
            string index = table.Fingerprint + "\n" + string.Join("\n", table.Schema.EntryIds);
            string path = table.CachePath + ".index";
            try
            {
                if (PlayerSheetDownload.ReadCache(path, Application.buildGUID) != index)
                    PlayerSheetDownload.SaveCache(path, index, Application.buildGUID);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                UnityEngine.Debug.LogWarning("[SimplyLocalize] Could not cache worksheet schema. " + e.Message);
            }
        }

        private Dictionary<string, Dictionary<string, string>> ParseCached(Table table, string csv) =>
            Parse(table.VerifiedCacheSchema ?? table.Schema, csv, checkParameters: table.VerifiedCacheSchema == null);

        private void SetCandidate(Table table, string csv)
        {
            table.Values = Parse(table.Schema, csv);
            table.PendingCsv = csv;
        }

        internal void StartRefresh(CancellationToken lifetime)
        {
            foreach (var table in tables.Where(t => t.Checked && t.RefreshPending))
            {
                table.RefreshPending = false;
                table.RefreshTask = Refresh(table, lifetime);
            }
        }

        internal Task Drain() => Task.WhenAll(tables.Where(t => t.RefreshTask != null).Select(t => t.RefreshTask));

        private async Task Refresh(Table table, CancellationToken token)
        {
            try
            {
                await Task.Yield();
                token.ThrowIfCancellationRequested();
                string csv = await fetch(PlayerSheetLink.CsvUrl(table.Url), Stopwatch.StartNew(), token);
                token.ThrowIfCancellationRequested();
                await PrepareSchema(table, token);
                Parse(table.Schema, csv);
                token.ThrowIfCancellationRequested();
                // Only a new runtime consumes this file. The current session keeps its selected values.
                string staged = table.CachePath + ".next";
                string previous = PlayerSheetDownload.ReadCache(staged, table.Fingerprint)
                    ?? PlayerSheetDownload.ReadCache(table.CachePath, table.Fingerprint);
                if (previous != csv) PlayerSheetDownload.SaveCache(staged, csv, table.Fingerprint);
                SaveSchemaIndex(table);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception e) { UnityEngine.Debug.LogWarning("[SimplyLocalize] Background worksheet update skipped. " + e.Message); }
        }

        private Dictionary<string, Dictionary<string, string>> Parse(PlayerSheetSchema schema, string csv, bool checkParameters = true)
        {
            if (csv.Length > limits.MaxSourceCharacters || csv.Length > limits.MaxTextCharacters)
                throw new FormatException("Worksheet exceeds runtime text limits.");
            return schema.Read(csv, limits.MaxTextEntries, out _, checkParameters);
        }

        internal SetUpdate ForSet(string channel, string set, string requested) =>
            tables.Any(t => t.Channel == channel && t.Set == set && t.Values != null) ? new SetUpdate(this, channel, set, requested) : null;

        internal sealed class SetUpdate
        {
            private readonly PlayerSheetUpdates owner;
            private readonly string channel, set, requested;
            private readonly List<(string language, Table table, IReadOnlyDictionary<string, string> text)> sources = new();

            internal SetUpdate(PlayerSheetUpdates owner, string channel, string set, string requested)
            { this.owner = owner; this.channel = channel; this.set = set; this.requested = requested; }

            internal void AddSource(string language, LocalizationSourceReference source, IReadOnlyDictionary<string, string> text)
            {
                Table table = null;
                if (source.ProviderId == LocalizationSourceReference.ResourcesProvider)
                    owner.routes.TryGetValue((channel, set, language, source.Address), out table);
                sources.Add((language, table, text));
            }

            internal void Apply(Dictionary<string, LocalizationTextValue> text, long entries, long characters)
            {
                bool accepted = TryMerge(text, entries, characters);
                var pending = sources.Select(s => s.table).Where(t => t?.PendingCsv != null).Distinct().ToList();
                // A fresh worksheet may exceed the combined set budget even if it passed individual validation.
                // Try the previous staged response, then the last accepted cache, before falling back to the build.
                if (!accepted && pending.Any(t => t.StagedCsv != null && t.PendingCsv != t.StagedCsv))
                {
                    foreach (var table in pending) Restore(table, table.StagedCsv);
                    accepted = TryMerge(text, entries, characters);
                }
                if (!accepted)
                {
                    foreach (var table in pending) Restore(table, null);
                    TryMerge(text, entries, characters);
                }
                foreach (var table in pending)
                {
                    try
                    {
                        if (accepted && table.PendingCsv != null)
                        {
                            PlayerSheetDownload.SaveCache(table.CachePath, table.PendingCsv, table.Fingerprint);
                            SaveSchemaIndex(table);
                        }
                        string staged = table.CachePath + ".next";
                        if (table.StagedCsv != null && PlayerSheetDownload.ReadCache(staged, table.Fingerprint) == table.StagedCsv)
                            File.Delete(staged);
                    }
                    catch (Exception e) { UnityEngine.Debug.LogWarning("[SimplyLocalize] Worksheet cache unavailable. " + e.Message); }
                    finally { table.PendingCsv = table.StagedCsv = null; }
                }
            }

            private void Restore(Table table, string staged)
            {
                table.Values = null; table.PendingCsv = staged;
                try
                {
                    string previous = staged ?? PlayerSheetDownload.ReadCache(table.CachePath, table.Fingerprint);
                    if (previous != null) table.Values = owner.ParseCached(table, previous);
                }
                catch (Exception e) { UnityEngine.Debug.LogWarning("[SimplyLocalize] Worksheet cache unavailable. " + e.Message); }
            }

            private bool TryMerge(Dictionary<string, LocalizationTextValue> baseline, long entries, long characters)
            {
                var updates = new Dictionary<string, LocalizationTextValue>(StringComparer.Ordinal);
                var earlierLanguages = new HashSet<string>(StringComparer.Ordinal);
                foreach (var group in sources.GroupBy(s => s.language))
                {
                    var cells = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (var source in group)
                    {
                        if (source.table?.Values == null || !source.table.Values.TryGetValue(group.Key, out var values)) continue;
                        foreach (var p in values)
                        {
                            if (source.text.TryGetValue(p.Key, out var original)) characters += p.Value.Length - (original?.Length ?? 0);
                            else
                            {
                                // Prefer an existing owner. Two inferred owners are ambiguous.
                                if (group.Any(other => other.text.ContainsKey(p.Key))) continue;
                                if (cells.TryGetValue(p.Key, out var prior))
                                {
                                    if (prior != null) { entries--; characters -= p.Key.Length + prior.Length; }
                                    cells[p.Key] = null;
                                    continue;
                                }
                                entries++; characters += p.Key.Length + p.Value.Length;
                            }
                            cells[p.Key] = p.Value;
                        }
                    }
                    foreach (var p in cells)
                        if (p.Value != null && (!baseline.TryGetValue(p.Key, out var bundled) || !earlierLanguages.Contains(bundled.Language)))
                            updates.TryAdd(p.Key, new(p.Value, group.Key, requested));
                    earlierLanguages.Add(group.Key);
                }
                if (entries > owner.limits.MaxTextEntries || characters > owner.limits.MaxTextCharacters) return false;
                foreach (var p in updates) baseline[p.Key] = p.Value;
                return true;
            }
        }
    }
}
