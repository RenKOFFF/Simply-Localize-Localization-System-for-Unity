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
        // Runtimes can share the same persistent cache. Serialize read/compare/replace for
        // a given worksheet without holding a lock across awaits or retaining a lock per URL.
        private static readonly object[] CacheLocks = Enumerable.Range(0, 32).Select(_ => new object()).ToArray();

        private sealed class Table
        {
            internal string Channel, Set, Url;
            internal PlayerSheetLink Link;
            internal Dictionary<string, LocalizationSourceReference> Sources;
            internal Dictionary<string, string> Ids;
            internal bool Checked, RefreshPending, IndexChecked;
            internal Task RefreshTask;
            internal Dictionary<string, Dictionary<string, string>> Values;
            internal string PendingCsv, StagedCsv, CacheId, CachePath, Fingerprint;
            internal PlayerSheetSchema Schema, VerifiedCacheSchema;
            internal object CacheLock => CacheLocks[CacheId.GetHashCode() & (CacheLocks.Length - 1)];
            internal Table ForRefresh() => (Table)MemberwiseClone();
        }

        private readonly List<Table> tables = new();
        private readonly Dictionary<(string channel, string set, string language, string address), Table> routes = new();
        private readonly LocalizationRuntimeOptions limits;
        private readonly Func<LocalizationSourceRegistry> currentProviders;
        private readonly Func<string, Stopwatch, CancellationToken, Task<string>> fetch;
        private readonly string cacheDirectory, streamingAssets, buildGuid;
        private readonly bool waitAtStartup;

        internal PlayerSheetUpdates(LocalizationProjectConfig config, LocalizationRuntimeOptions limits,
            Func<LocalizationSourceRegistry> currentProviders,
            Func<string, Stopwatch, CancellationToken, Task<string>> fetch = null, string cacheDirectory = null,
            string streamingAssets = null)
        {
            this.limits = limits;
            this.currentProviders = currentProviders;
            waitAtStartup = config.SheetUpdates == SheetUpdateMode.WaitAtStartup;
            this.fetch = fetch ?? PlayerSheetDownload.Fetch;
            this.cacheDirectory = cacheDirectory ?? Path.Combine(Application.persistentDataPath, "SimplyLocalize", "Sheets");
            buildGuid = Application.isEditor ? null : Application.buildGUID;
            string root = streamingAssets ?? (Application.isEditor ? null : Application.streamingAssetsPath);
            // StreamingAssets can be a URL or part of an APK. Never issue an extra network request.
            if (!string.IsNullOrEmpty(root) && !root.Contains("://") && !root.StartsWith("jar:", StringComparison.OrdinalIgnoreCase))
                this.streamingAssets = root;
            var ids = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
            foreach (var link in config.PlayerSheets)
            {
                var set = config.Sets.FirstOrDefault(s => s.Id == link.Set);
                var channel = config.Channels.FirstOrDefault(c => c.Id == link.Channel);
                if (set == null || channel == null || !channel.SetIds.Contains(set.Id)) continue;
                var sources = link.ResolveSources(channel, set);
                if (sources.Count == 0) continue;
                if (!ids.TryGetValue(set.Id, out var entries))
                    ids.Add(set.Id, entries = set.Entries.Where(e => e.Kind == LocalizationEntryKind.Text).ToDictionary(e => e.Key, e => e.Id));
                var table = new Table { Channel = channel.Id, Set = set.Id, Url = link.Url, Link = link, Ids = entries, Sources = sources };
                foreach (var column in sources)
                    routes.Add((channel.Id, set.Id, column.Key, column.Value.Address), table);
                tables.Add(table);
            }
        }

        internal Task Prepare(Func<string, string, bool> active, CancellationToken token)
        {
            var elapsed = Stopwatch.StartNew();
            return Task.WhenAll(tables.Where(t => !t.Checked && active(t.Channel, t.Set)).Select(t => Load(t, elapsed, token)));
        }

        private async Task Load(Table table, Stopwatch elapsed, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            table.Values = null;
            table.PendingCsv = table.StagedCsv = null;
            try
            {
                table.CacheId = table.Link.CacheId;
                string path = Path.Combine(cacheDirectory, table.CacheId + ".csv");
                table.CachePath = path;
                try
                {
                    if (File.Exists(path) || File.Exists(path + ".next"))
                        await WithSchema(table, true, warnings => ReadLocal(table, warnings, token), token);
                }
                catch (Exception e) when (!(e is OperationCanceledException))
                {
                    UnityEngine.Debug.LogWarning("[SimplyLocalize] Ignoring unreadable worksheet cache. " + e.Message);
                }
                table.RefreshPending = !waitAtStartup;
                if (!table.RefreshPending)
                {
                    string csv = await fetch(PlayerSheetLink.CsvUrl(table.Url), elapsed, token);
                    token.ThrowIfCancellationRequested();
                    await WithSchema(table, false, _ => {
                        table.Values = Parse(table.Schema, csv, token);
                        table.PendingCsv = csv;
                    }, token);
                }
            }
            catch (Exception e) when (!(e is OperationCanceledException))
            {
                UnityEngine.Debug.LogWarning("[SimplyLocalize] Worksheet or cache unavailable. " + e.Message);
            }
            token.ThrowIfCancellationRequested();
            table.Checked = true;
        }

        private void ReadLocal(Table table, List<string> warnings, CancellationToken token)
        {
            string staged;
            lock (table.CacheLock) staged = PlayerSheetDownload.ReadCache(table.CachePath + ".next", table.Fingerprint);
            if (staged != null)
            {
                try { table.Values = ParseCached(table, staged, token); table.PendingCsv = table.StagedCsv = staged; return; }
                catch (FormatException e) { warnings.Add("Ignoring staged worksheet. " + e.Message); }
            }
            string cached;
            lock (table.CacheLock) cached = PlayerSheetDownload.ReadCache(table.CachePath, table.Fingerprint);
            if (cached != null) table.Values = ParseCached(table, cached, token);
        }

        private bool UseBuildIndex(Table table, List<string> warnings)
        {
            table.IndexChecked = true;
            try
            {
                table.Schema = PlayerSheetSchema.ReadIndex(streamingAssets, table.CacheId, table.Sources, table.Ids, limits);
                if (table.Schema == null) return false;
                table.Fingerprint = table.Schema.Fingerprint();
                return true;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException)
            {
                warnings.Add("Ignoring unreadable bundled worksheet index. " + e.Message);
                return false;
            }
        }

        private async Task WithSchema(Table table, bool cached, Action<List<string>> process, CancellationToken token)
        {
            // Resolve the registry on Unity's thread once, even if providers are replaced while loading.
            var providers = currentProviders();
            bool bundled = table.Schema == null && !table.IndexChecked && streamingAssets != null
                && table.Sources.Values.All(providers.UsesBundledTableProvider);
            var warnings = new List<string>();
            try
            {
                // A verified cache index only validates previously accepted data, never a download.
                if (table.Schema != null || bundled || cached && !string.IsNullOrEmpty(buildGuid))
                {
                    bool done = await PlayerSheetDownload.Run(() =>
                    {
                        if (table.Schema == null && !(bundled && UseBuildIndex(table, warnings))
                            && !(cached && RestoreSchemaIndex(table))) return false;
                        token.ThrowIfCancellationRequested();
                        process(warnings);
                        return true;
                    }, token);
                    if (done) return;
                }

                // Consume each managed text dictionary before loading the next language.
                // Only registered strings survive in the schema. Leases stay on Unity's thread.
                var schema = new PlayerSheetSchema(table.Sources.Keys);
                int remaining = table.Sources.Count;
                foreach (var source in table.Sources)
                {
                    var lease = await providers.LoadAsync(new LocalizationSourceRequest(source.Value, source.Key, null, limits), token);
                    IReadOnlyDictionary<string, string> column;
                    try { column = lease.Data.Text; }
                    finally { await lease.ReleaseAsync(); }
                    bool last = --remaining == 0;
                    await PlayerSheetDownload.Run(() =>
                    {
                        foreach (var cell in column)
                        {
                            token.ThrowIfCancellationRequested();
                            if (table.Ids.TryGetValue(cell.Key, out string id)) schema.Add(id, cell.Key, source.Key, cell.Value);
                        }
                        if (!last) return false;
                        table.Fingerprint = schema.Fingerprint(token);
                        table.Schema = schema;
                        if (cached) lock (table.CacheLock) SaveSchemaIndex(table, warnings, token);
                        process(warnings);
                        return true;
                    }, token);
                }
            }
            finally { Report(warnings); }
        }

        private static void Report(List<string> warnings)
        {
            foreach (string message in warnings) UnityEngine.Debug.LogWarning("[SimplyLocalize] " + message);
        }

        // Reuse the build's verified worksheet membership for bundled tables
        // so opening a cached translation does not load every bundled language before the first scene.
        private bool RestoreSchemaIndex(Table table)
        {
            if (string.IsNullOrEmpty(buildGuid)) return false;
            string index;
            try { lock (table.CacheLock) index = PlayerSheetDownload.ReadCache(table.CachePath + ".index", buildGuid); }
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

        private void SaveSchemaIndex(Table table, List<string> warnings, CancellationToken token)
        {
            if (table.Schema == null || table.Schema.IsIndexed || string.IsNullOrEmpty(buildGuid)) return;
            string index = table.Fingerprint + "\n" + string.Join("\n", table.Schema.EntryIds);
            string path = table.CachePath + ".index";
            try
            {
                if (PlayerSheetDownload.ReadCache(path, buildGuid) != index)
                    PlayerSheetDownload.SaveCache(path, index, buildGuid, token);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                warnings.Add("Could not cache worksheet schema. " + e.Message);
            }
        }

        private Dictionary<string, Dictionary<string, string>> ParseCached(Table table, string csv, CancellationToken token) =>
            Parse(table.VerifiedCacheSchema ?? table.Schema, csv, token, checkParameters: table.VerifiedCacheSchema == null);

        internal void StartRefresh(CancellationToken lifetime)
        {
            foreach (var table in tables.Where(t => t.Checked && t.RefreshPending))
            {
                table.RefreshPending = false;
                table.RefreshTask = Refresh(table.ForRefresh(), lifetime);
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
                await WithSchema(table, false, warnings =>
                {
                    Parse(table.Schema, csv, token);
                    // Only a new runtime consumes this file. The current session keeps its selected values.
                    lock (table.CacheLock)
                    {
                        token.ThrowIfCancellationRequested();
                        string staged = table.CachePath + ".next";
                        string previous = PlayerSheetDownload.ReadCache(staged, table.Fingerprint)
                            ?? PlayerSheetDownload.ReadCache(table.CachePath, table.Fingerprint);
                        if (previous != csv) PlayerSheetDownload.SaveCache(staged, csv, table.Fingerprint, token);
                        SaveSchemaIndex(table, warnings, token);
                    }
                }, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception e) { UnityEngine.Debug.LogWarning("[SimplyLocalize] Background worksheet update skipped. " + e.Message); }
        }

        private Dictionary<string, Dictionary<string, string>> Parse(PlayerSheetSchema schema, string csv, CancellationToken token, bool checkParameters = true)
        {
            if (csv.Length > limits.MaxSourceCharacters || csv.Length > limits.MaxTextCharacters)
                throw new FormatException("Worksheet exceeds runtime text limits.");
            return schema.Read(csv, limits.MaxTextEntries, out _, checkParameters, token);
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
                if (source.IsProjectTable)
                    owner.routes.TryGetValue((channel, set, language, source.Address), out table);
                sources.Add((language, table, text));
            }

            internal async Task<(long entries, long characters)> ApplyAsync(Dictionary<string, LocalizationTextValue> text,
                long entries, long characters, CancellationToken token)
            {
                var warnings = new List<string>();
                try
                {
                    // This set belongs exclusively to the channel's preparation until the await completes.
                    return await PlayerSheetDownload.Run(() => Apply(text, entries, characters, warnings, token), token);
                }
                finally { Report(warnings); }
            }

            private (long, long) Apply(Dictionary<string, LocalizationTextValue> text, long entries, long characters,
                List<string> warnings, CancellationToken token)
            {
                bool accepted = TryMerge(text, ref entries, ref characters, token);
                var pending = sources.Select(s => s.table).Where(t => t?.PendingCsv != null).Distinct().ToList();
                // A fresh worksheet may exceed the combined set budget even if individually valid.
                // Keep the original references so cancellation cannot discard a pending candidate.
                if (!accepted && pending.Count != 0)
                {
                    var originals = pending.Select(t => (table: t, t.Values, t.PendingCsv)).ToList();
                    try
                    {
                        if (pending.Any(t => t.StagedCsv != null && t.PendingCsv != t.StagedCsv))
                        {
                            foreach (var table in pending) Restore(table, table.StagedCsv, warnings, token);
                            accepted = TryMerge(text, ref entries, ref characters, token);
                        }
                        if (!accepted)
                        {
                            foreach (var table in pending) Restore(table, null, warnings, token);
                            TryMerge(text, ref entries, ref characters, token);
                        }
                        token.ThrowIfCancellationRequested();
                    }
                    catch (OperationCanceledException)
                    {
                        foreach (var original in originals)
                            (original.table.Values, original.table.PendingCsv) = (original.Values, original.PendingCsv);
                        throw;
                    }
                }
                foreach (var table in pending)
                {
                    try
                    {
                        lock (table.CacheLock)
                        {
                            token.ThrowIfCancellationRequested();
                            if (accepted && table.PendingCsv != null)
                            {
                                PlayerSheetDownload.SaveCache(table.CachePath, table.PendingCsv, table.Fingerprint, token);
                                owner.SaveSchemaIndex(table, warnings, token);
                            }
                            string staged = table.CachePath + ".next";
                            if (table.StagedCsv != null && PlayerSheetDownload.ReadCache(staged, table.Fingerprint) == table.StagedCsv)
                                File.Delete(staged);
                        }
                    }
                    catch (Exception e) when (!(e is OperationCanceledException)) { warnings.Add("Worksheet cache unavailable. " + e.Message); }
                    table.PendingCsv = table.StagedCsv = null;
                }
                return (entries, characters);
            }

            private void Restore(Table table, string staged, List<string> warnings, CancellationToken token)
            {
                table.Values = null; table.PendingCsv = null;
                try
                {
                    string previous = staged;
                    if (previous == null)
                        lock (table.CacheLock) previous = PlayerSheetDownload.ReadCache(table.CachePath, table.Fingerprint);
                    if (previous != null) table.Values = owner.ParseCached(table, previous, token);
                    table.PendingCsv = staged;
                }
                catch (Exception e) when (!(e is OperationCanceledException)) { warnings.Add("Worksheet cache unavailable. " + e.Message); }
            }

            private bool TryMerge(Dictionary<string, LocalizationTextValue> baseline, ref long totalEntries, ref long totalCharacters, CancellationToken token)
            {
                long entries = totalEntries, characters = totalCharacters;
                var updates = new Dictionary<string, LocalizationTextValue>(StringComparer.Ordinal);
#if UNITY_EDITOR
                var origins = new Dictionary<string, LocalizationSourceReference>(StringComparer.Ordinal);
#endif
                var earlierLanguages = new HashSet<string>(StringComparer.Ordinal);
                foreach (var group in sources.GroupBy(s => s.language))
                {
#if UNITY_EDITOR
                    origins.Clear();
#endif
                    var cells = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (var source in group)
                    {
                        if (source.table?.Values == null || !source.table.Values.TryGetValue(group.Key, out var values)) continue;
                        foreach (var p in values)
                        {
                            token.ThrowIfCancellationRequested();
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
#if UNITY_EDITOR
                            origins[p.Key] = source.table.Sources[group.Key];
#endif
                        }
                    }
                    foreach (var p in cells)
                        if (p.Value != null && (!baseline.TryGetValue(p.Key, out var bundled) || !earlierLanguages.Contains(bundled.Language)))
#if UNITY_EDITOR
                            updates.TryAdd(p.Key, new(p.Value, group.Key, requested, origins[p.Key]));
#else
                            updates.TryAdd(p.Key, new(p.Value, group.Key, requested));
#endif
                    earlierLanguages.Add(group.Key);
                }
                if (entries > owner.limits.MaxTextEntries || characters > owner.limits.MaxTextCharacters) return false;
                token.ThrowIfCancellationRequested();
                totalEntries = entries;
                totalCharacters = characters;
                foreach (var p in updates) baseline[p.Key] = p.Value;
                return true;
            }
        }
    }
}
