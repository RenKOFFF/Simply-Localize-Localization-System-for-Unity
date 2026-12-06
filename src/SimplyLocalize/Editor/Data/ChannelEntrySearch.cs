using System;
using System.Collections.Generic;
using System.Linq;

namespace SimplyLocalize.Editor.Data
{
    // A search snapshot loads localized values when first needed for a query or table filter.
    internal sealed class ChannelEntrySearch
    {
        internal sealed class Entry
        {
            internal readonly string Id, Key, SetId, SetName;
            internal readonly Dictionary<string, string> Values = new(StringComparer.Ordinal);
            internal Dictionary<string, LocalizationSourceReference> Sources;
            internal Entry(LocalizationContentSet set, LocalizationEntryDefinition entry)
            { Id = entry.Id; Key = entry.Key; SetId = set.Id; SetName = set.Name; }
        }

        internal readonly struct Match
        {
            internal readonly Entry Entry;
            internal readonly string Key, Text, Language;
            internal readonly int Rank;
            internal Match(Entry entry, string key, string text, string language, int rank)
            { Entry = entry; Key = key; Text = text; Language = language; Rank = rank; }
        }

        private readonly LocalizationProjectConfig config;
        private readonly LocalizationChannelDefinition channel;
        private readonly ILocalizationEditorTextReader reader;
        private readonly LocalizationEntryKind kind;
        private readonly Dictionary<string, Entry> byId = new(StringComparer.Ordinal);
        internal bool TrackSources;
        internal Func<EditorProjectAssetData> AssetData;
        private bool loaded;
        internal readonly List<Entry> Entries = new();
        internal readonly List<string> Errors = new();

        internal ChannelEntrySearch(LocalizationProjectConfig config, string channelId, LocalizationEntryKind kind, ILocalizationEditorTextReader reader, string onlySet = null)
        {
            this.config = config; this.kind = kind; this.reader = reader;
            channel = config.Channels.Single(c => c.Id == channelId);
            foreach (var set in config.Sets.Where(s => channel.SetIds.Contains(s.Id) && (onlySet == null || s.Id == onlySet)))
                foreach (var definition in set.Entries.Where(e => e.Kind == kind))
                {
                    var entry = new Entry(set, definition);
                    Entries.Add(entry);
                    byId.Add(entry.Id, entry);
                }
        }

        internal void LoadValues()
        {
            if (loaded) return;
            loaded = true;
            if (kind == LocalizationEntryKind.Asset)
            {
                var assets = AssetData?.Invoke();
                if (assets == null) return;
                foreach (var entry in Entries)
                    foreach (string language in assets.Languages)
                        if (assets.Entries.ContainsKey(entry.Id) && assets.TryGetDirect(entry.Id, language, out var cell))
                        {
                            if (TrackSources) (entry.Sources ??= new()).Add(language, cell.Source);
                            if (cell.Asset != null) entry.Values.Add(language, cell.Asset.name);
                        }
                return;
            }
            foreach (var group in Entries.GroupBy(e => e.SetId))
            {
                try
                {
                    var data = EditorProjectTextData.Load(config, channel.Id, group.Key, reader);
                    foreach (var entry in group)
                        foreach (string language in data.Languages)
                            if (data.TryGetDirect(entry.Id, language, out var cell))
                            {
                                if (TrackSources) (entry.Sources ??= new()).Add(language, cell.Source);
                                if (!string.IsNullOrEmpty(cell.Value)) entry.Values.Add(language, cell.Value);
                            }
                }
                catch (Exception error) { Errors.Add(group.First().SetName + ": " + error.Message); }
            }
        }

        internal static bool IsId(string query, out Guid id) =>
            Guid.TryParseExact(query, "N", out id) || Guid.TryParseExact(query, "D", out id);

        internal List<Match> Find(string query, Func<Entry, string> draftKey = null, Func<Entry, string, string, string> draftText = null)
        {
            query = query.Trim();
            var result = new List<Match>();
            if (IsId(query, out var id))
            {
                if (byId.TryGetValue(id.ToString("N"), out var found))
                    result.Add(new Match(found, draftKey?.Invoke(found) ?? found.Key, null, null, 0));
                return result;
            }
            LoadValues();
            foreach (var entry in Entries)
            {
                string key = draftKey?.Invoke(entry) ?? entry.Key;
                int best = Rank(key, query);
                string preview = null, matchedLanguage = null;
                if (kind == LocalizationEntryKind.Text || AssetData != null)
                    foreach (string language in channel.Languages)
                    {
                        entry.Values.TryGetValue(language, out var value);
                        if (draftText != null) value = draftText(entry, language, value);
                        if (matchedLanguage == null && !string.IsNullOrEmpty(value) && (preview == null || language == channel.DefaultLanguage)) preview = value;
                        int rank = Rank(value, query);
                        if (rank == int.MaxValue || rank > best || rank == best && matchedLanguage != null) continue;
                        best = rank; preview = value; matchedLanguage = language;
                    }
                if (best < int.MaxValue) result.Add(new Match(entry, key, preview, matchedLanguage, best));
            }
            result.Sort((a, b) =>
            {
                int order = a.Rank.CompareTo(b.Rank);
                if (order == 0) order = string.CompareOrdinal(a.Key, b.Key);
                if (order == 0) order = string.CompareOrdinal(a.Entry.SetName, b.Entry.SetName);
                return order == 0 ? string.CompareOrdinal(a.Entry.Id, b.Entry.Id) : order;
            });
            return result;
        }

        private static int Rank(string text, string term)
        {
            if (string.IsNullOrEmpty(text)) return int.MaxValue;
            int at = text.IndexOf(term, StringComparison.OrdinalIgnoreCase);
            if (at < 0) return int.MaxValue;
            if (term.Length == text.Length) return 0;
            return at == 0 ? 1 : 2;
        }
    }
}
