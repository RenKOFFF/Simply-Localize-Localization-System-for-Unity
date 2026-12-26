using System;
using System.Collections.Generic;
using System.Linq;

namespace SimplyLocalize
{
    // Private copies: authoring edits cannot change an in-flight runtime.
    internal sealed class LocalizationRuntimeDefinition
    {
        internal sealed class Channel
        {
            internal readonly string Id, Name, DefaultLanguage, FallbackLanguage, DefaultSetId;
            internal readonly LocalizationChannelMode Mode;
            internal string[] Languages { get; private set; }
            internal readonly string[] SetIds, StartupSetIds;
            internal readonly Dictionary<string, string> Fallbacks;
            internal Channel(LocalizationChannelDefinition source)
            {
                Id = source.Id; Name = source.Name; Mode = source.Mode;
                DefaultLanguage = source.DefaultLanguage; FallbackLanguage = source.FallbackLanguage; DefaultSetId = source.DefaultSetId;
                Languages = source.Languages.ToArray(); SetIds = source.SetIds.ToArray(); StartupSetIds = source.StartupSetIds.ToArray();
                Fallbacks = source.Fallbacks.ToDictionary(f => f.Language, f => f.Fallback, StringComparer.Ordinal);
            }
            internal void AddLanguages(IReadOnlyList<LocalizationLanguagePackInfo> packs)
            {
                if (!packs.Any(p => p.IsAddition)) return;
                var codes = Languages.ToList();
                foreach (var pack in packs)
                    if (pack.IsAddition) { codes.Add(pack.Language); Fallbacks.Add(pack.Language, pack.Fallback); }
                Languages = codes.ToArray();
            }
            internal string[] Chain(string requested)
            {
                string language = Languages.Contains(requested) ? requested : DefaultLanguage;
                var result = new List<string>();
                while (!string.IsNullOrEmpty(language) && !result.Contains(language))
                {
                    result.Add(language);
                    language = Fallbacks.TryGetValue(language, out var next) ? next : language == FallbackLanguage ? null : FallbackLanguage;
                }
                return result.ToArray();
            }
        }
        internal sealed class Set
        {
            internal readonly string Id;
            internal readonly LocalizationSourceKeys TextKeys, AssetKeys;
            internal readonly Dictionary<string, LocalizationSourceReference[]> Sources;
            internal Set(LocalizationContentSet source)
            {
                Id = source.Id;
                var entries = source.Entries;
                TextKeys = new(entries.Where(e => e.Kind == LocalizationEntryKind.Text).Select(e => e.Key));
                AssetKeys = new(entries.Where(e => e.Kind == LocalizationEntryKind.Asset).Select(e => e.Key));
                Sources = source.Sources.ToDictionary(s => s.Language, s => s.Sources.Select(Copy).ToArray(), StringComparer.Ordinal);
            }
            internal bool HasEntry(string key, LocalizationEntryKind kind) => kind switch
            {
                LocalizationEntryKind.Text => TextKeys.Includes(key),
                LocalizationEntryKind.Asset => AssetKeys.Includes(key),
                _ => false
            };
        }
        internal readonly string MainId;
        internal readonly Dictionary<string, Channel> Channels;
        internal readonly Dictionary<string, Set> Sets;
        internal readonly Dictionary<string, LocalizationSourceReference> Appearances;
        internal readonly LocalizationEntryIndex Index;
        internal LocalizationRuntimeDefinition(LocalizationProjectConfig source)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            Index = source.CreateEntryIndex(); // Validates the complete catalog before indexing.
            MainId = source.MainChannelId;
            Channels = source.Channels.ToDictionary(c => c.Id, c => new Channel(c), StringComparer.Ordinal);
            Sets = source.Sets.ToDictionary(s => s.Id, s => new Set(s), StringComparer.Ordinal);
            Appearances = source.Languages.Where(l => l.Appearance != null).ToDictionary(l => l.Code, l => Copy(l.Appearance), StringComparer.Ordinal);
        }
        private static LocalizationSourceReference Copy(LocalizationSourceReference source) => source.Copy();
    }
}
