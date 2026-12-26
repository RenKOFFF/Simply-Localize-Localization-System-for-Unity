using System;
using System.Collections.Generic;
using System.Linq;

namespace SimplyLocalize.Editor.Data
{
    // A view of configured sources. An exact locale directory can pair sibling language files;
    // a matching basename alone is never sufficient to route a write.
    internal sealed class TranslationTableLibrary
    {
        internal sealed class Table
        {
            internal string SetId, Provider, Pattern, Path;
            internal readonly Dictionary<string, string> Addresses = new(StringComparer.Ordinal);
            private readonly Dictionary<string, LocalizationSourceReference> sources = new(StringComparer.Ordinal);
            internal bool IsProjectTable => sources.Values.All(s => s.IsProjectTable);

            internal void Add(string language, LocalizationSourceReference source)
            {
                if (Addresses.TryGetValue(language, out var previous))
                    throw new InvalidOperationException($"Ambiguous table for {language}. Check '{previous}' and '{source.Address}' in Settings.");
                Addresses.Add(language, source.Address);
                sources.Add(language, source.Copy());
            }

            internal bool Matches(string language, LocalizationSourceReference source) =>
                sources.TryGetValue(language, out var saved) && saved.Kind == source.Kind && saved.ProviderId == source.ProviderId &&
                saved.Address == source.Address && saved.LoadKey == source.LoadKey;

            internal bool SameSources(Table other) => sources.Count == other.sources.Count &&
                sources.All(pair => other.Matches(pair.Key, pair.Value));
        }

        internal sealed class Scope
        {
            internal string Path;
            internal Table Table;
            internal readonly List<Table> Tables = new();
        }

        private readonly Dictionary<(string set, string language, string provider, string address), Table> owners = new();
        internal Table Owner(string set, string language, LocalizationSourceReference source) =>
            owners.TryGetValue((set, language, source.ProviderId, source.Address), out var table) &&
            table.Matches(language, source) ? table : null;

        internal readonly List<Table> Tables = new();
        internal readonly List<Scope> Scopes = new();

        // Only a single, complete directory can identify the language. Unity projects use
        // portable names such as lang-con when the language code is a reserved filename.
        internal static string AddressPattern(string address, string language)
        {
            var parts = address.Split('/');
            string storage = address.Contains("lang-") ? EditorDataPath.StorageName(language, "lang") : language;
            int locale = -1;
            for (int i = 0; i < parts.Length - 1; i++)
            {
                if (parts[i] != language && parts[i] != storage) continue;
                if (locale >= 0) return address;
                locale = i;
            }
            if (locale < 0) return address;
            parts[locale] = "\0";
            return string.Join("/", parts);
        }

        internal TranslationTableLibrary(LocalizationProjectConfig config, string channelId,
            LocalizationSourceKind kind = LocalizationSourceKind.TextTable, string onlySet = null)
        {
            var channel = config.Channels.Single(c => c.Id == channelId);
            var sets = config.Sets.Where(s => channel.SetIds.Contains(s.Id) && (onlySet == null || s.Id == onlySet)).ToList();
            var routes = new Dictionary<(string, string, string), Table>();
            foreach (var set in sets)
            {
                foreach (var binding in set.Sources.Where(b => channel.Languages.Contains(b.Language)))
                {
                    var addresses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var source in binding.Sources.Where(s => s.Kind == kind))
                    {
                        // Keep the original table and worksheet identity while languages migrate independently.
                        // Each column still resolves through its actual provider and load key.
                        bool projectText = kind == LocalizationSourceKind.TextTable && source.IsProjectTable;
                        if (projectText && !addresses.Add(source.Address))
                            throw new InvalidOperationException($"Duplicate text address '{source.Address}' for {binding.Language} in {set.Name}. Disconnect one source in Settings.");
                        string provider = projectText ? LocalizationSourceReference.ResourcesProvider : source.ProviderId;
                        string pattern = source.IsProjectTable ? AddressPattern(source.Address, binding.Language) : source.Address;
                        var route = (set.Id, provider, pattern);
                        if (!routes.TryGetValue(route, out var table))
                        {
                            table = new Table { SetId = set.Id, Provider = provider, Pattern = pattern };
                            routes.Add(route, table);
                            Tables.Add(table);
                        }
                        table.Add(binding.Language, source);
                        owners[(set.Id, binding.Language, source.ProviderId, source.Address)] = table;
                    }
                }
                var local = Tables.Where(t => t.SetId == set.Id).ToList();
                if (local.Count == 0) continue;
                var paths = local.Select(t => t.Pattern.Split('/').Where(part => part != "\0" && part.Length > 0).ToArray()).ToArray();
                for (int i = 0; i < paths.Length; i++)
                    if (paths[i].Length == 0) paths[i] = new[] { local[i].Pattern };
                int prefix = 0;
                while (paths.All(p => p.Length > prefix + 1 && p[prefix] == paths[0][prefix])) prefix++;
                for (int i = 0; i < local.Count; i++)
                {
                    var t = local[i];
                    string path = (t.Provider == LocalizationSourceReference.ResourcesProvider ? "" : t.Provider + "/") +
                        string.Join("/", paths[i].Skip(prefix));
                    bool sameName = local.Count == 1 && path == set.Name && sets.Count(s => s.Name == set.Name) == 1;
                    t.Path = sets.Count > 1 && !sameName ? set.Name + "/" + path : path;
                }
            }

            // Nonstandard layouts can have the same abbreviated name. Keep both origins visible.
            foreach (var duplicate in Tables.GroupBy(t => t.Path).Where(g => g.Count() > 1).ToArray())
                foreach (var table in duplicate)
                    table.Path = table.Path + " · " + table.Addresses.First().Value.Replace("/", " › ");

            var folders = new Dictionary<string, Scope>(StringComparer.Ordinal);
            foreach (var table in Tables.OrderBy(t => t.Path, StringComparer.Ordinal))
            {
                for (int i = table.Path.IndexOf('/'); i >= 0; i = table.Path.IndexOf('/', i + 1))
                {
                    string path = table.Path.Substring(0, i);
                    if (!folders.TryGetValue(path, out var folder))
                    {
                        folders.Add(path, folder = new Scope { Path = path });
                        Scopes.Add(folder);
                    }
                    folder.Tables.Add(table);
                }
                var leaf = new Scope { Path = table.Path, Table = table };
                leaf.Tables.Add(table); Scopes.Add(leaf);
            }
        }

        internal static bool Contains(Table table, string setId, string language, LocalizationSourceReference source) =>
            table.SetId == setId && table.Matches(language, source);
    }
}
