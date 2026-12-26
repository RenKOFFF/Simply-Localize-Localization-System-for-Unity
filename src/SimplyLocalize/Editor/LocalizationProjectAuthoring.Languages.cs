using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SimplyLocalize.Data;
using SimplyLocalize.Editor.Data;
using UnityEditor;
using UnityEngine;

namespace SimplyLocalize.Editor
{
    public static partial class LocalizationProjectAuthoring
    {
        /// <summary>Read-only projection until Apply. A set shared by several channels is prepared once.</summary>
        internal sealed class LanguageAddition
        {
            internal sealed class Table
            {
                internal readonly string SetId, Path;
                internal readonly bool Migrated;
                internal string Issue;
                internal bool Selected;
                internal byte[] Existing, Meta;
                internal string[] Keys;
                internal Table(string setId, string path, bool migrated)
                { SetId = setId; Path = path; Migrated = migrated; }
            }

            private readonly LocalizationProjectConfig config;
            private readonly LocalizationDraftBaseline baseline;
            private readonly string displayName;
            internal readonly string Code;
            internal readonly List<Table> Tables = new();
            internal readonly HashSet<string> ManualSets = new(StringComparer.Ordinal);
            internal readonly Dictionary<string, string> Channels = new(StringComparer.Ordinal);
            internal HashSet<string> SelectedSets() => new(config.Channels.Where(c => Channels.ContainsKey(c.Id))
                .SelectMany(c => c.SetIds), StringComparer.Ordinal);
            internal bool NeedsReview => config.Channels.Count != 1 || config.MainChannel.SetIds.Count != 1 || ManualSets.Count != 0
                || Tables.Count != 1 || !Tables[0].Selected || Tables[0].Migrated || Tables[0].Existing != null
                || ResourcesEditorTextReader.ResourceAddress(Tables[0].Path) != DefaultCommonPattern.Replace("\0", EditorDataPath.StorageName(Code, "lang"));

            internal LanguageAddition(LocalizationProjectConfig config, string code, string displayName = null,
                string channelId = null, bool includeCommonJson = false)
            {
                this.config = config;
                Code = LocalizationLanguageCode.Normalize(code);
                this.displayName = displayName;
                if (config.Languages.Any(l => l.Code == Code)) throw new InvalidOperationException("Language already added: " + Code);
                Channels.Add(channelId ?? config.MainChannelId, "");
                using (var edit = new LocalizationProjectEdit(config)) baseline = edit.CaptureBaseline();
                string root = ResourceRoot(AssetDatabase.GetAssetPath(config));
                string common = includeCommonJson ? MigratedCommonPattern(config) : null;
                var reader = new ResourcesEditorTextReader();
                var occupied = new HashSet<string>(config.Sets.SelectMany(s => s.Sources).SelectMany(b => b.Sources)
                    .Where(s => s.IsProjectTable).Select(s => s.Address), StringComparer.OrdinalIgnoreCase);
                var allSets = new HashSet<string>(config.Channels.SelectMany(c => c.SetIds), StringComparer.Ordinal);
                foreach (var set in config.Sets.Where(s => allSets.Contains(s.Id)))
                {
                    var patterns = new Dictionary<string, bool>(StringComparer.Ordinal);
                    foreach (var binding in set.Sources)
                    foreach (var source in binding.Sources.Where(s => s.Kind == LocalizationSourceKind.TextTable))
                    {
                        bool migrated = source.ProviderId == LocalizationSourceReference.AddressablesProvider;
                        // Non-inferable routes can repeat for every existing language. Present one instruction per set.
                        if (!source.IsProjectTable || migrated && string.IsNullOrEmpty(source.AssetGuid))
                        {
                            ManualSets.Add(set.Id);
                            continue;
                        }
                        string pattern = TranslationTableLibrary.AddressPattern(source.Address, binding.Language);
                        if (!pattern.Contains('\0')) { ManualSets.Add(set.Id); continue; }
                        patterns.TryGetValue(pattern, out bool previous);
                        patterns[pattern] = migrated || previous;
                    }
                    if (set.Sources.Count == 0 && (set.Entries.Count == 0 || set.Entries.Any(e => e.Kind == LocalizationEntryKind.Text)))
                        patterns.Add("SimplyLocalize/Translations/\0/" + EditorDataPath.StorageName(set.Name, "Translations"), false);
                    foreach (var pair in patterns)
                    {
                        string path = CommonPath(root, pair.Key, Code);
                        var table = new Table(set.Id, path, pair.Value);
                        try
                        {
                            string address = ResourcesEditorTextReader.ResourceAddress(path);
                            if (!LocalizationResourceAddress.IsValid(address) || TranslationTableLibrary.AddressPattern(address, Code) != pair.Key)
                            { ManualSets.Add(set.Id); continue; }
                            if (occupied.Contains(address)) throw new IOException("Already used by another source.");
                            Inspect(table, address, reader);
                            bool optIn = set.Id == config.MainChannel.DefaultSetId && pair.Key == common;
                            table.Selected = optIn || !table.Migrated && table.Existing == null;
                        }
                        catch (Exception failure) { table.Issue = failure.Message; }
                        Tables.Add(table);
                    }
                }
                foreach (var group in Tables.Where(t => t.Issue == null).GroupBy(t => t.Path, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
                    foreach (var table in group) { table.Selected = false; table.Issue = "Multiple sets target this file. Connect manually in Sources."; }
            }

            private static void Inspect(Table table, string address, ResourcesEditorTextReader reader)
            {
                string path = table.Path;
                ValidatePath(path);
                var source = new LocalizationSourceReference("resources", address, LocalizationSourceKind.TextTable);
                string imported;
                try { imported = reader.ResolveAssetPath(source); }
                catch (FileNotFoundException) { Vacant(path); return; }
                if (imported != path) throw new IOException("Resources address occupied by " + imported);
                table.Existing = File.ReadAllBytes(path);
                table.Meta = File.ReadAllBytes(path + ".meta");
                string json = EditorTextEncoding.Decode(table.Existing, path, out _, out _);
                EditorTranslationJson.Read(json, path);
                table.Keys = LocalizationFileParser.Parse(json).Keys.ToArray();
            }

            internal static void ValidatePath(string path)
            {
                EditorDataPath.ValidateNewAssetPath(path);
                LocalizationProjectChange.ValidateWritable(path);
                EditorDataPath.Resolve(Application.dataPath, path.Substring(7) + ".meta");
            }

            internal LocalizationProjectChange Apply()
            {
                if (Channels.Count == 0) throw new InvalidOperationException("Choose a channel for this language.");
                baseline.Validate();
                var active = SelectedSets();
                var selected = Tables.Where(t => t.Selected && active.Contains(t.SetId));
                using var edit = new LocalizationProjectEdit(config);
                var language = edit.Draft.AddLanguage(Code);
                ApplyCatalogName(language);
                if (!string.IsNullOrWhiteSpace(displayName)) language.DisplayName = displayName;
                foreach (var pair in Channels)
                {
                    var channel = edit.Draft.Channels.Single(c => c.Id == pair.Key);
                    channel.SetLanguages(channel.Languages.Concat(new[] { Code }));
                    channel.SetFallback(Code, pair.Value);
                }
                foreach (var set in selected.GroupBy(t => t.SetId))
                {
                    var keys = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var table in set)
                    {
                        if (table.Issue != null) throw new InvalidOperationException(table.Issue);
                        string path = table.Path;
                        ValidatePath(path);
                        if (table.Existing != null)
                        {
                            if (!EditorFileTransaction.Equal(table.Meta, File.ReadAllBytes(path + ".meta"))
                                || AssetDatabase.GetMainAssetTypeAtPath(path) != typeof(TextAsset))
                                throw new IOException("File changed. Reopen the preview: " + path);
                            foreach (string key in table.Keys)
                                if (!keys.Add(key)) throw new IOException("Duplicate translation in selected files: " + key);
                        }
                        edit.AppendLanguageSource(set.Key, Code, path, table.Existing);
                    }
                }
                return edit.Commit();
            }
        }
    }
}
