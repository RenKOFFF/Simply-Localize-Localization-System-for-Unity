using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using SimplyLocalize.Editor.Data;

namespace SimplyLocalize.Editor
{
    /// <summary>Exports a translator template from saved Main text sources without initializing the game.</summary>
    public static class LanguagePackExporter
    {
        /// <summary>Use an existing Main language as the fallback and, by default, as the text sample.</summary>
        public static string ExportNewLanguage(LocalizationProjectConfig config, string language, string displayName,
            string fallback, string originalLanguage = null, string packId = null) =>
            Build(config, true, language, displayName, fallback, originalLanguage ?? fallback, packId);

        /// <summary>Use the target language as the text sample unless a different Main language is supplied.</summary>
        public static string ExportOverrides(LocalizationProjectConfig config, string language,
            string originalLanguage = null, string packId = null) =>
            Build(config, false, language, "", "", originalLanguage ?? language, packId);

        internal static string DefaultId(string language)
        {
            string code = language.ToLowerInvariant();
            return code.Length + "-community".Length <= LanguagePackFile.MaxPackIdLength ? code + "-community" : code;
        }

        private static string Build(LocalizationProjectConfig config, bool add, string language, string displayName,
            string fallback, string originalLanguage, string packId)
        {
            if (!config) throw new ArgumentNullException(nameof(config));
            config.ValidateOrThrow();
            var main = config.MainChannel;
            string MainLanguage(string code)
            {
                code = LocalizationLanguageCode.Normalize(code);
                if (!main.Languages.Contains(code)) throw new ArgumentException("Choose a language enabled in Main: " + code);
                return code;
            }

            if (add)
            {
                language = LocalizationLanguageCode.Normalize(language);
                if (config.Languages.Any(l => l.Code == language))
                    throw new ArgumentException("This language already exists. To edit its Main translations, choose Override translations.");
                if (string.IsNullOrWhiteSpace(displayName) || displayName.Contains("<")) throw new ArgumentException("Enter a display name without markup.");
                displayName = displayName.Trim();
                fallback = MainLanguage(fallback);
            }
            else language = MainLanguage(language);
            originalLanguage = MainLanguage(originalLanguage);
            packId ??= DefaultId(language);
            if (!LanguagePackFile.IsValidPackId(packId))
                throw new ArgumentException("Use 1–64 ASCII letters, digits, hyphens or underscores for the pack ID. Start with a letter or digit.");

            using var output = new StringWriter(CultureInfo.InvariantCulture) { NewLine = "\n" };
            using var json = new JsonTextWriter(output) { Formatting = Formatting.Indented };
            void Field(string key, string value)
            {
                json.WritePropertyName(key);
                json.WriteValue(value ?? "");
            }

            json.WriteStartObject();
            json.WritePropertyName("schemaVersion");
            json.WriteValue(1);
            Field("projectId", config.MainChannelId);
            Field("packId", packId);
            Field("mode", add ? "add" : "override");
            Field("language", language);
            Field("displayName", displayName);
            Field("fallback", fallback);
            json.WritePropertyName("sets");
            json.WriteStartArray();
            var notes = LocalizationProjectNotes.Load(config);
            bool hasEntries = false, hasOriginal = false;
            foreach (var set in config.Sets.Where(s => main.SetIds.Contains(s.Id)))
            {
                var entries = set.Entries.Where(e => e.Kind == LocalizationEntryKind.Text)
                    .OrderBy(e => e.Key, StringComparer.Ordinal).ToArray();
                if (entries.Length == 0) continue;
                hasEntries = true;
                var originals = ReadOriginals(set, originalLanguage, entries);
                json.WriteStartObject();
                Field("setId", set.Id);
                json.WritePropertyName("entries");
                json.WriteStartArray();
                foreach (var entry in entries)
                {
                    originals.TryGetValue(entry.Key, out var original);
                    notes.TryGetValue(entry.Id, out var note);
                    hasOriginal |= !string.IsNullOrEmpty(original);
                    json.WriteStartObject();
                    Field("entryId", entry.Id);
                    Field("key", entry.Key);
                    Field("original", original);
                    Field("note", note);
                    Field("value", "");
                    json.WriteEndObject();
                    // Bound the draft while writing. The runtime parser also checks the exact UTF-8 byte count.
                    if (output.GetStringBuilder().Length > LanguagePackFile.MaxBytes)
                        throw new FormatException("Language pack exceeds 2 MiB.");
                }
                json.WriteEndArray();
                json.WriteEndObject();
            }
            if (!hasEntries) throw new InvalidOperationException("Main has no registered text entries. Add text to a connected set first.");
            if (!hasOriginal) throw new InvalidOperationException("No saved text in Main for " + originalLanguage + ". Choose another sample language.");
            json.WriteEndArray();
            json.WriteEndObject();
            json.Flush();
            string result = output.ToString();
            LanguagePackFile.Parse(result);
            return result;
        }

        // Read only the chosen language. Other languages may use unavailable third-party providers.
        private static Dictionary<string, string> ReadOriginals(LocalizationContentSet set, string language,
            LocalizationEntryDefinition[] entries)
        {
            var originals = new Dictionary<string, string>(StringComparer.Ordinal);
            var binding = set.Sources.FirstOrDefault(b => b.Language == language);
            if (binding == null) return originals;
            var keys = new HashSet<string>(entries.Select(e => e.Key), StringComparer.Ordinal);
            foreach (var source in binding.Sources.Where(s => s.Kind == LocalizationSourceKind.TextTable))
            {
                var data = LocalizationEditorReaders.ReadText(source);
                foreach (var pair in data.Values)
                {
                    if (!keys.Contains(pair.Key)) continue;
                    if (!originals.TryAdd(pair.Key, pair.Value))
                        throw new InvalidOperationException($"Duplicate original '{pair.Key}' in {set.Name} for {language}. Check Sources.");
                }
            }
            return originals;
        }

        internal static void Save(string path, string json)
        {
            if (!path.EndsWith(LocalizationLanguagePacks.Extension, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Choose a file name ending in .slang.json so the game can find it.");
            using var transaction = new EditorFileTransaction();
            transaction.Add(path, EditorFileTransaction.Read(path), new UTF8Encoding(false, true).GetBytes(json));
            transaction.Execute();
        }
    }
}
