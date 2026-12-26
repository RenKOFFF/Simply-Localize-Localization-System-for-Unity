using System;
using System.Collections.Generic;
using System.Linq;

namespace SimplyLocalize.Editor.Data
{
    // Do not initialize a runtime, call external providers or inspect disconnected content.
    internal static class ProjectTableIntegrity
    {
        internal static int Check(LocalizationProjectConfig config, Action<int, int, string> progress = null)
        {
            int count = 0;
            LocalizationEditorReaders.ResetResources();
            var active = config.Channels.SelectMany(c => c.SetIds.Select(id => (id, channel: c))).ToLookup(x => x.id, x => x.channel);
            int index = 0;
            foreach (var set in config.Sets)
            {
                var languages = new HashSet<string>(active[set.Id].SelectMany(c => c.Languages), StringComparer.Ordinal);
                int number = index++;
                if (languages.Count == 0) continue;
                var text = new HashSet<string>(set.Entries.Where(e => e.Kind == LocalizationEntryKind.Text).Select(e => e.Key), StringComparer.Ordinal);
                var assets = new HashSet<string>(set.Entries.Where(e => e.Kind == LocalizationEntryKind.Asset).Select(e => e.Key), StringComparer.Ordinal);
                foreach (var binding in set.Sources)
                {
                    if (!languages.Contains(binding.Language)) continue;
                    var owners = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (var source in binding.Sources.Where(s => s.IsProjectTable))
                    {
                        bool isText = source.Kind == LocalizationSourceKind.TextTable;
                        var keys = isText ? text : assets;
                        if (keys.Count == 0) continue;
                        progress?.Invoke(number, config.Sets.Count, source.Address);
                        try
                        {
                            IEnumerable<string> found;
                            string path;
                            if (isText)
                            {
                                var table = LocalizationEditorReaders.ReadText(source);
                                found = table.Values.Keys;
                                path = table.AssetPath;
                            }
                            else
                            {
                                var table = LocalizationEditorReaders.ReadAssets(source);
                                found = table.Values.Keys;
                                path = table.AssetPath;
                            }
                            count++;
                            foreach (string key in found)
                            {
                                if (!keys.Contains(key)) continue;
                                if (owners.TryGetValue(key, out string first))
                                    throw new InvalidOperationException($"Duplicate {(isText ? "text" : "asset")} key '{key}' at {first} and {path}.");
                                owners.Add(key, path ?? source.Address);
                            }
                        }
                        catch (Exception ex)
                        {
                            throw new InvalidOperationException($"{set.Name} / {binding.Language} / {source.ProviderId}:{source.Address} — {ex.Message}", ex);
                        }
                    }
                }
            }
            return count;
        }
    }
}
