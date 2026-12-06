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
        }

        internal sealed class Scope
        {
            internal string Path;
            internal Table Table;
            internal readonly List<Table> Tables = new();
        }

        private readonly Dictionary<(string set, string language, string provider, string address), Table> owners = new();
        internal Table Owner(string set, string language, LocalizationSourceReference source) =>
            owners.TryGetValue((set, language, source.ProviderId, source.Address), out var table) ? table : null;

        internal readonly List<Table> Tables = new();
        internal readonly List<Scope> Scopes = new();
        internal TranslationTableLibrary(LocalizationProjectConfig config, string channelId,
            LocalizationSourceKind kind = LocalizationSourceKind.TextTable, string onlySet = null)
        {
            var channel = config.Channels.Single(c => c.Id == channelId);
            var sets = config.Sets.Where(s => channel.SetIds.Contains(s.Id) && (onlySet == null || s.Id == onlySet)).ToList();
            var routes = new Dictionary<(string, string, string), Table>();
            foreach (var set in sets)
            {
                foreach (var binding in set.Sources.Where(b => channel.Languages.Contains(b.Language)))
                    foreach (var source in binding.Sources.Where(s => s.Kind == kind))
                    {
                        var parts = source.Address.Split('/');
                        int locale = Array.FindIndex(parts, 0, parts.Length - 1, p => p == binding.Language);
                        // Preserve the directory position and every other segment in the grouping identity.
                        if (source.ProviderId == LocalizationSourceReference.ResourcesProvider && locale >= 0 &&
                            Array.LastIndexOf(parts, binding.Language, parts.Length - 2, parts.Length - 1) == locale)
                            parts[locale] = "\0";
                        string pattern = string.Join("/", parts);
                        var route = (set.Id, source.ProviderId, pattern);
                        if (!routes.TryGetValue(route, out var table))
                        {
                            table = new Table { SetId = set.Id, Provider = source.ProviderId, Pattern = pattern };
                            routes.Add(route, table);
                            Tables.Add(table);
                        }
                        table.Addresses[binding.Language] = source.Address;
                        owners[(set.Id, binding.Language, source.ProviderId, source.Address)] = table;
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
            table.SetId == setId && table.Provider == source.ProviderId &&
            table.Addresses.TryGetValue(language, out var address) && address == source.Address;
    }
}
