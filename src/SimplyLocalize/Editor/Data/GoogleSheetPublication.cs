using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace SimplyLocalize.Editor.Data
{
    internal sealed class GoogleSheetPublication
    {
        private static readonly HashSet<string> Publishing = new(StringComparer.Ordinal);
        private readonly GoogleSheetsApi api;
        private readonly GoogleSheetBinding release, working;
        private readonly GoogleWorksheet target;
        private readonly LocalizationProjectConfig config;
        private readonly string channel;
        private readonly TranslationTableLibrary.Table table;
        private readonly string[] languages;
        private readonly JObject local;
        internal readonly GoogleSheetGrid Grid;
        internal readonly GoogleSheetMerge Diff;

        internal static void CheckPublishedTab(string csvUrl, GoogleWorksheet target)
        {
            if (target == null) return;
            var uri = new Uri(csvUrl);
            if (uri.AbsolutePath.EndsWith("/export", StringComparison.Ordinal) && new GoogleWorksheet(csvUrl).Document != target.Document)
                throw new FormatException("Copy the editable tab link from the file that produced this CSV.");
            var query = uri.Query;
            var match = System.Text.RegularExpressions.Regex.Match(query, @"[?&]gid=(\d+)(?:&|$)");
            if (!match.Success || !int.TryParse(match.Groups[1].Value, out var csvGid) || csvGid != target.Gid)
                throw new FormatException($"The CSV is for tab {match.Groups[1].Value}, but the release link is for tab {target.Gid}. Copy the editable link from the tab that produced this CSV.");
        }

        internal GoogleSheetPublication(LocalizationProjectConfig config, string channel, TranslationTableLibrary.Table table,
            GoogleSheetBinding working, GoogleSheetBinding release, GoogleSheetsApi api, JObject response, JObject localRows = null)
        {
            this.config = config; this.channel = channel; this.table = table;
            this.working = working; this.release = release; this.api = api; target = release.Target;
            languages = config.Channels.Single(c => c.Id == channel).Languages.Where(table.Addresses.ContainsKey).ToArray();
            local = localRows ?? GoogleSheetSync.ReadLocal(config, channel, table, languages);
            Grid = new GoogleSheetGrid(target, response, languages, local, new JObject());
            Diff = new GoogleSheetMerge(Grid.Rows, local, Grid.Rows);
            foreach (var change in Diff.Changes)
                if (change.Unity == null) change.Choice = SheetChoice.Sheet;
        }

        internal static bool NeedsSync(GoogleSheetSync sync) => sync.Merge.Changes.Any(d => d.Choice != SheetChoice.Unity);

        private static async Task CheckWorking(LocalizationProjectConfig config, string channel, TranslationTableLibrary.Table table,
            GoogleSheetBinding working, GoogleSheetsApi api, CancellationToken ct)
        {
            if (working.Target != null && NeedsSync(await GoogleSheetSync.Preview(config, channel, table, working, api, ct)))
                throw new InvalidOperationException("The working worksheet has changes. Review them with Compare with Unity first.");
        }

        internal static async Task<GoogleSheetPublication> Preview(LocalizationProjectConfig config, string channel,
            TranslationTableLibrary.Table table, GoogleSheetBinding working, GoogleSheetBinding release, GoogleSheetsApi api, CancellationToken ct)
        {
            working.CheckCurrent(); release.CheckCurrent();
            var target = release.Target ?? throw new InvalidOperationException("Choose a release worksheet first.");
            if (working.Target?.Url == target.Url)
                throw new InvalidOperationException("This is the working tab. Its edits are already available to players.");
            await CheckWorking(config, channel, table, working, api, ct);
            var response = await api.Read(target, ct);
            ct.ThrowIfCancellationRequested(); release.CheckCurrent(); working.CheckCurrent();
            return new(config, channel, table, working, release, api, response);
        }

        internal async Task Apply(CancellationToken ct)
        {
            if (!Publishing.Add(target.Url)) throw new InvalidOperationException("This worksheet is already being published.");
            try
            {
                var expected = Diff.Result();
                await CheckWorking(config, channel, table, working, api, ct);
                var latest = await api.Read(target, ct);
                ct.ThrowIfCancellationRequested(); release.CheckCurrent(); working.CheckCurrent();
                var now = GoogleSheetSync.ReadLocal(config, channel, table, languages);
                var grid = new GoogleSheetGrid(target, latest, languages, now, new JObject());
                if (release.Target?.Url != target.Url || working.Target?.Url == target.Url ||
                    !JToken.DeepEquals(now, local) || !JToken.DeepEquals(Grid.Snapshot, grid.Snapshot))
                    throw new InvalidOperationException("Translations or release worksheet changed. Preview the publication again.");
                var writes = grid.Writes(expected);
                if (writes.Count == 0) return;
                await api.Write(target, writes, ct);
                var verified = new GoogleSheetGrid(target, await api.Read(target, ct), languages, expected, new JObject());
                if (verified.Writes(expected).Count != 0)
                    throw new InvalidOperationException("Release worksheet changed during publication. Preview again.");
            }
            finally { Publishing.Remove(target.Url); }
        }
    }
}
