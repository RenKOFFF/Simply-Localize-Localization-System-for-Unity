using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace SimplyLocalize.Editor.Data
{
    // A batch is one preview. Working sync is selected per table, publication is selectable per change.
    internal sealed class GoogleSheetBatch
    {
        internal sealed class Row
        {
            internal readonly TranslationTableLibrary.Table Table;
            internal GoogleSheetBinding Working, Release;
            internal string GameUrl, Error;
            internal int Keys;
            internal bool SyncFirst, Selected, Applied;
            internal GoogleSheetSync Sync;
            internal GoogleSheetPublication Publication;
            internal readonly List<SheetDifference> Changes = new();
            internal List<string> Setup => (Sync?.Grid ?? Publication?.Grid)?.Setup;
            internal bool Direct => Release?.Target != null && Release.Target.Url == Working?.Target?.Url;
            internal string ReleaseStatus => Direct ? "Direct" : Release?.Target != null ? GameUrl == null ? "Publish only" : "Linked"
                : GameUrl != null ? "CSV only" : "Not linked";
            internal int Conflicts => Changes.Count(d => d.Choice == SheetChoice.Unresolved);
            internal bool CanSelect => !Applied && Error == null && (Publication != null
                ? Changes.Count > 0 || Setup.Count > 0 : Sync?.NeedsApply == true && Conflicts == 0);
            internal int SelectedCount => !Selected ? 0 : Publication == null ? Changes.Count : Changes.Count(d => d.Choice == SheetChoice.Unity);

            internal Row(TranslationTableLibrary.Table table) => Table = table;

            internal void Select(bool value)
            {
                Selected = value && CanSelect;
                if (Publication != null)
                    foreach (var d in Changes) d.Choice = Selected ? SheetChoice.Unity : SheetChoice.Sheet;
            }

            internal void Choose(SheetDifference change, SheetChoice choice)
            {
                change.Choice = choice;
                Selected = CanSelect && (Publication == null || Changes.Any(d => d.Choice == SheetChoice.Unity));
            }
        }

        private readonly LocalizationProjectConfig config;
        private readonly string channel;
        internal readonly List<Row> Rows;
        internal bool Publishing { get; private set; }

        internal GoogleSheetBatch(LocalizationProjectConfig config, string channel, IEnumerable<TranslationTableLibrary.Table> tables)
        {
            this.config = config; this.channel = channel;
            Rows = tables.Select(t => new Row(t)).ToList();
            foreach (var row in Rows)
            {
                try
                {
                    row.Working = new GoogleSheetBinding(config, channel, row.Table);
                    row.Release = new GoogleSheetBinding(config, channel, row.Table, release: true);
                    row.GameUrl = GoogleSheetBinding.GameLink(config, channel, row.Table)?.Url;
                }
                catch (Exception e) { row.Error = e.Message; }
            }
        }

        internal void CountKeys(TranslationTableLibrary library)
        {
            var counts = Rows.ToDictionary(r => r.Table, r => new HashSet<string>());
            foreach (var set in Rows.GroupBy(r => r.Table.SetId))
            {
                var data = EditorProjectTextData.Load(config, channel, set.Key);
                foreach (string id in data.Entries.Keys)
                    foreach (string lang in data.Languages)
                        if (data.TryGetDirect(id, lang, out var cell))
                        {
                            var owner = library.Owner(set.Key, lang, cell.Source);
                            if (owner != null && counts.TryGetValue(owner, out var keys)) keys.Add(id);
                        }
                foreach (var row in set) row.Keys = counts[row.Table].Count;
            }
        }

        internal async Task Preview(bool publish, GoogleSheetsApi api, CancellationToken ct)
        {
            Publishing = publish;
            var active = Rows.Where(r => r.Error == null && (publish ? r.Release.Target != null && !r.Direct : r.Working.Target != null)).ToList();
            var targets = active.Select(r => r.Working.Target);
            if (publish) targets = targets.Concat(active.Select(r => r.Release.Target));

            // Fetch each workbook once. A failed file must not prevent reviewing other files.
            var responses = new Dictionary<string, JObject>();
            var errors = new Dictionary<string, string>();
            foreach (var group in targets.Where(t => t != null).GroupBy(t => t.Document))
            {
                try { responses[group.Key] = await api.Read(group.ToList(), ct); }
                catch (Exception e) when (!ct.IsCancellationRequested) { errors[group.Key] = e.Message; }
                ct.ThrowIfCancellationRequested();
            }

            var snapshots = new Dictionary<string, EditorProjectTextData>();
            foreach (var row in active)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var table = row.Table;
                    row.Working.CheckCurrent();
                    if (publish)
                    {
                        row.Release.CheckCurrent();
                        if (row.GameUrl != null) GoogleSheetPublication.CheckPublishedTab(row.GameUrl, row.Release.Target);
                    }
                    if (!snapshots.TryGetValue(table.SetId, out var data))
                        snapshots[table.SetId] = data = EditorProjectTextData.Load(config, channel, table.SetId);
                    var local = GoogleSheetSync.LocalRows(data, table, data.Languages.Where(table.Addresses.ContainsKey).ToArray());
                    if (row.Working.Target != null)
                    {
                        var sync = new GoogleSheetSync(config, channel, table, row.Working, api, Response(row.Working), local);
                        if (!publish) row.Sync = sync;
                        else if (GoogleSheetPublication.NeedsSync(sync)) { row.SyncFirst = true; continue; }
                    }
                    if (publish)
                        row.Publication = new GoogleSheetPublication(config, channel, table, row.Working, row.Release, api, Response(row.Release), local);
                    var changes = publish ? row.Publication.Diff.Changes : row.Sync.Merge.Changes;
                    row.Changes.AddRange(changes.OrderByDescending(d => d.Conflict).ThenBy(d => d.Key, StringComparer.Ordinal).ThenBy(d => d.Column));
                    row.Selected = row.CanSelect && (!publish || row.Setup.Count > 0 || changes.Any(d => d.Choice == SheetChoice.Unity));
                }
                catch (Exception e) { row.Error = e.Message; }
            }

            JObject Response(GoogleSheetBinding binding)
            {
                string doc = binding.Target.Document;
                if (errors.TryGetValue(doc, out string error)) throw new InvalidOperationException(error);
                return responses[doc];
            }
        }

        internal async Task Apply(CancellationToken ct, Action<string> progress = null)
        {
            foreach (var row in Rows.Where(r => r.Selected && r.CanSelect))
            {
                ct.ThrowIfCancellationRequested();
                progress?.Invoke(row.Table.Path);
                try
                {
                    if (Publishing)
                    {
                        if (GoogleSheetBinding.GameLink(config, channel, row.Table)?.Url != row.GameUrl)
                            throw new InvalidOperationException("The game link changed. Preview again.");
                        await row.Publication.Apply(ct);
                    }
                    else await row.Sync.Apply(ct);
                    row.Applied = true;
                }
                catch (Exception e) when (!ct.IsCancellationRequested) { row.Error = e.Message; }
                finally { row.Selected = false; }
            }
        }
    }
}
