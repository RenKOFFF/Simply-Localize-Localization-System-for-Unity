using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SimplyLocalize.Editor.Data
{
    // One selected set. Index paths and editor registrations without deserializing
    // JSON, loading dependencies or invoking a custom reader.
    internal static class SourceCatalog
    {
        internal sealed class Group
        {
            internal string Code, Title;
            internal bool OfferAppearance;
            internal readonly List<Item> Rows = new();
        }

        internal sealed class Item
        {
            internal LocalizationSourceReference Source;
            internal string Kind, Provider, Path, Warning, Terms, Missing;
            internal bool Linked;
            internal bool Issue => Missing != null || Warning != null;
        }

        internal static IEnumerable<Group> Read(LocalizationProjectConfig config,
            LocalizationChannelDefinition channel, LocalizationContentSet set)
        {
            var availableLanguages = new HashSet<string>(channel.Languages, StringComparer.Ordinal);
            var byLanguage = set.Sources.ToDictionary(s => s.Language, s => s.Sources, StringComparer.Ordinal);
            var kinds = new HashSet<LocalizationEntryKind>(set.Entries.Select(e => e.Kind));
            var sheets = new HashSet<(string, string)>();
            if (config.PlayerSheets != null)
                foreach (var link in config.PlayerSheets.Where(link => link.Channel == channel.Id && link.Set == set.Id && link.Columns != null))
                    foreach (var column in link.Columns) sheets.Add((column.Language, column.Address));

            foreach (var language in config.Languages)
            {
                string code = language.Code;
                bool available = availableLanguages.Contains(code);
                if (!byLanguage.TryGetValue(code, out var tables)) tables = Array.Empty<LocalizationSourceReference>();
                if (!available && tables.Count == 0) continue;
                string languageTitle = string.IsNullOrEmpty(language.DisplayName) || language.DisplayName == code
                    ? code : language.DisplayName + "  ·  " + code;
                if (!available) languageTitle += "  ·  Disabled in " + channel.Name;
                var group = new Group { Code = code, Title = languageTitle, OfferAppearance = available && language.Appearance == null };
                foreach (var source in tables)
                {
                    bool linked = available && source.Kind == LocalizationSourceKind.TextTable && source.IsProjectTable && sheets.Contains((code, source.Address));
                    group.Rows.Add(Describe(source, linked));
                }
                if (available)
                {
                    var missing = new List<string>();
                    if (kinds.Contains(LocalizationEntryKind.Text) && !tables.Any(t => t.Kind == LocalizationSourceKind.TextTable)) missing.Add("text");
                    if (kinds.Contains(LocalizationEntryKind.Asset) && !tables.Any(t => t.Kind == LocalizationSourceKind.AssetTable)) missing.Add("asset");
                    if (tables.Count == 0 || missing.Count > 0)
                    {
                        string message = missing.Count == 0 ? "No tables connected yet."
                            : "No " + string.Join(" or ", missing) + " table for " + code + ". Check fallback or connect a table.";
                        group.Rows.Add(new Item { Missing = message, Terms = message });
                    }
                    if (language.Appearance != null) group.Rows.Add(Describe(language.Appearance, false));
                }
                yield return group;
            }
        }

        private static Item Describe(LocalizationSourceReference source, bool linked)
        {
            bool appearance = source.Kind == LocalizationSourceKind.Appearance;
            string kind = appearance ? "Appearance" : source.Kind == LocalizationSourceKind.TextTable ? "Text" : "Assets";
            string provider = source.ProviderId == LocalizationSourceReference.ResourcesProvider ? "Resources"
                : source.ProviderId == LocalizationSourceReference.AddressablesProvider ? "Addressables" : source.ProviderId;
            string path = null, warning = null;
            if (!LocalizationEditorReaders.HasReader(source))
                warning = source.ProviderId == LocalizationSourceReference.AddressablesProvider
                    ? "The Addressables adapter is unavailable. Check Content delivery in Project settings."
                    : "No editor reader for " + source.ProviderId + ". The game can still use its registered provider.";
            else if (source.IsProjectTable)
            {
                try
                {
                    path = source.ProviderId == LocalizationSourceReference.ResourcesProvider
                        ? LocalizationEditorReaders.ResolveResourcePath(source)
                        : LocalizationEditorReaders.ResolveWritableTable(source);
                    if (source.ProviderId == LocalizationSourceReference.AddressablesProvider)
                    {
                        Type expected = appearance ? typeof(LocalizationAppearance)
                            : source.Kind == LocalizationSourceKind.TextTable ? typeof(TextAsset) : typeof(LocalizationAssetTable);
                        if (string.IsNullOrEmpty(path) || !expected.IsAssignableFrom(AssetDatabase.GetMainAssetTypeAtPath(path)))
                            warning = "Expected " + expected.Name + " at " + (path ?? source.Address);
                    }
                }
                catch (Exception ex) { warning = ex.Message; }
            }

            return new Item
            {
                Source = source, Kind = kind, Provider = provider, Path = path, Warning = warning, Linked = linked,
                Terms = string.Join(" ", kind, provider, path, source.LoadKey, source.Address, warning, linked ? "Sheets" : "")
            };
        }
    }
}
