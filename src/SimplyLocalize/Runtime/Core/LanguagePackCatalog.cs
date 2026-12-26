using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SimplyLocalize.TextProcessing;

namespace SimplyLocalize
{
    // One catalog per runtime. Only managed data crosses the worker boundary. No providers or Unity objects.
    internal sealed class LanguagePackCatalog
    {
        private readonly string projectId;
        private readonly HashSet<string> main, builtIn;
        private readonly LocalizationEntryIndex index;
        private readonly Dictionary<string, LanguagePackFile> active = new(StringComparer.Ordinal);
        private readonly List<string> messages = new();
        private string[] documents;
        internal IReadOnlyList<LocalizationLanguagePackInfo> Packs { get; private set; }
        internal IReadOnlyList<string> Messages { get; }

        internal LanguagePackCatalog(LocalizationProjectConfig config, LocalizationEntryIndex index, IReadOnlyList<string> input)
        {
            this.index = index;
            projectId = config.MainChannelId;
            main = new(config.MainChannel.Languages, StringComparer.Ordinal);
            builtIn = new(config.Languages.Select(l => l.Code), StringComparer.Ordinal);
            documents = input?.Take(LocalizationLanguagePacks.MaxFiles + 1).ToArray();
            Messages = messages.AsReadOnly();
        }

        // Replace authoring IDs with the current runtime keys once. The supplied key and original are hints only.
        internal int Bind(LanguagePackFile pack)
        {
            if (pack.ProjectId != projectId) throw new FormatException("This pack belongs to a different project.");
            if (pack.IsAddition)
            {
                if (builtIn.Contains(pack.Language)) throw new FormatException("Language already exists in this project. Export an override.");
                if (!main.Contains(pack.Fallback)) throw new FormatException("Fallback must be a built-in Main language.");
                if (pack.DisplayName.Contains("<")) throw new FormatException("Markup is not allowed in displayName.");
            }
            else if (!main.Contains(pack.Language)) throw new FormatException("Only a built-in Main language can be overridden.");

            int skipped = 0, matched = 0;
            foreach (string setId in pack.Sets.Keys.ToArray())
            {
                var translations = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var row in pack.Sets[setId])
                {
                    if (row.Value.Length == 0) continue;
                    if (index.Resolve(new LocalizationEntryReference(projectId, row.Key), out var entry) != LocalizationReferenceStatus.Found
                        || entry.SetId != setId || entry.Kind != LocalizationEntryKind.Text) { skipped++; continue; }
                    translations.Add(entry.Key, row.Value);
                    matched++;
                }
                if (translations.Count == 0) pack.Sets.Remove(setId);
                else pack.Sets[setId] = translations;
            }
            if (matched == 0) throw new FormatException("No non-empty translations match the project's Main text entries.");
            return skipped;
        }

        internal async Task LoadAsync(LocalizationRuntimeDefinition.Channel channel, Dictionary<string, string> names, CancellationToken token)
        {
            if (Packs != null) return;
            token.ThrowIfCancellationRequested();
            string directory = documents == null ? LocalizationLanguagePacks.DirectoryPath : null;
            var issues = new List<string>();
#if UNITY_WEBGL && !UNITY_EDITOR
            var candidates = await ReadAsync(directory, issues, true, token);
#else
            var candidates = await Task.Run(() => ReadAsync(directory, issues, false, token), token);
#endif
            token.ThrowIfCancellationRequested();
            var valid = new List<LocalizationLanguagePackInfo>();
            foreach (var pack in candidates)
            {
                if (candidates.Any(other => other != pack && (other.Language == pack.Language || other.PackId == pack.PackId)))
                {
                    issues.Add("Conflicting pack ID or language. Skipped " + pack.PackId + " (" + pack.Language + ").");
                    continue;
                }
                if (pack.IsAddition) names.Add(pack.Language, pack.DisplayName);
                active.Add(pack.Language, pack);
                valid.Add(new(pack, names[pack.Language]));
            }
            Packs = valid.AsReadOnly();
            channel.AddLanguages(Packs);
            documents = null;
            foreach (var issue in issues) Warn(issue);
        }

        private async Task<List<LanguagePackFile>> ReadAsync(string directory, List<string> issues, bool yieldBetweenFiles, CancellationToken token)
        {
            var result = new List<LanguagePackFile>();
            try
            {
                var inputs = documents == null ? LocalizationLanguagePacks.Discover(directory)
                    : documents.Select((json, i) => (name: "Document " + (i + 1), read: new Func<string>(() => json)));
                int files = 0, bytes = 0;
                foreach (var input in inputs)
                {
                    if (++files > LocalizationLanguagePacks.MaxFiles) throw new FormatException("More than 32 language packs.");
                    if (yieldBetweenFiles && files > 1) await Task.Yield();
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        string json = input.read();
                        if (json?.Length > LanguagePackFile.MaxBytes) throw new FormatException("Language pack exceeds 2 MiB.");
                        if (documents != null) bytes += Encoding.UTF8.GetByteCount(json ?? "");
                        if (bytes > LocalizationLanguagePacks.MaxTotalBytes) break;
                        var pack = LanguagePackFile.Parse(json);
                        int skipped = Bind(pack);
                        if (skipped > 0) issues.Add(pack.PackId + " skipped " + skipped + " unavailable text entries.");
                        result.Add(pack);
                    }
                    catch (Exception error) when (IsInputError(error))
                    {
                        issues.Add(input.name + " skipped. " + error.Message);
                    }
                }
                if (bytes > LocalizationLanguagePacks.MaxTotalBytes) throw new FormatException("Language packs exceed 8 MiB in total.");
            }
            catch (Exception error) when (IsInputError(error) || error is InvalidOperationException)
            {
                // Refuse the whole ambiguous batch: never pick a winner by directory enumeration order.
                result.Clear();
                issues.Add("Cannot read language packs. " + error.Message);
            }
            return result;
        }

        private static bool IsInputError(Exception error) => error is FormatException or IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException or System.Security.SecurityException;

        internal bool IsAddition(string language) => active.TryGetValue(language, out var pack) && pack.IsAddition;

        internal void Warn(string message)
        {
            if (messages.Count >= 16) return;
            message = new string(message.Take(300).Where(c => !char.IsControl(c) && c != '<' && c != '>').ToArray());
            if (messages.Contains(message)) return;
            messages.Add(message);
            UnityEngine.Debug.LogWarning("[Simply Localize] " + message);
        }

        // Per-language priority: pack > Sheets > shipped content. An earlier language always wins.
        internal void Apply(string setId, string[] chain, string requested, Dictionary<string, LocalizationTextValue> text,
            LocalizationRuntimeOptions options, long count, long characters)
        {
            for (int i = 0; i < chain.Length; i++)
            {
                if (!active.TryGetValue(chain[i], out var pack) || !pack.Sets.TryGetValue(setId, out var entries)) continue;
                int skipped = 0;
                foreach (var pair in entries)
                {
                    bool exists = text.TryGetValue(pair.Key, out var original);
                    if (exists && Array.IndexOf(chain, original.Language) < i) continue;
                    long next = characters + pair.Value.Length + (exists ? -original.Text.Length : pair.Key.Length);
                    if (next > options.MaxTextCharacters || (!exists && count >= options.MaxTextEntries)
                        || pair.Value.Length > options.MaxSourceCharacters || !Compatible(original.Text, pair.Value))
                    { skipped++; continue; }
                    text[pair.Key] = new(pair.Value, chain[i], requested, pack.PackId);
                    if (!exists) count++;
                    characters = next;
                }
                if (skipped > 0) Warn(pack.PackId + " skipped " + skipped + " rows in set " + setId + " (parameters, markup or size limit).");
            }
        }

        private static bool Compatible(string original, string value)
        {
            if (value == original) return true;
            if (value.Contains("{") || original?.Contains("{") == true)
            {
                var source = Parameters(original);
                var translated = Parameters(value);
                // Allow e.g. splitting a plural token into a number and a noun, but never expand an argument thousands of times.
                if (source.Count != translated.Count) return false;
                foreach (var parameter in translated)
                    if (!source.TryGetValue(parameter.Key, out int times) || parameter.Value > Math.Max(times, 4)) return false;
            }
            if (!value.Contains("<")) return original == null || !original.Contains("<");
            if (original == null) return false;
            int a = 0, b = 0;
            while ((b = value.IndexOf('<', b)) >= 0)
            {
                a = original.IndexOf('<', a);
                int end = value.IndexOf('>', b);
                if (a < 0 || end < 0 || value.IndexOf('<', b + 1, end - b - 1) >= 0
                    || string.CompareOrdinal(original, a, value, b, end - b + 1) != 0) return false;
                a += end - b + 1;
                b = end + 1;
            }
            return original.IndexOf('<', a) < 0;
        }

        private static Dictionary<string, int> Parameters(string value)
        {
            var result = new Dictionary<string, int>(StringComparer.Ordinal);
            if (string.IsNullOrEmpty(value)) return result;
            foreach (var token in TokenParser.Parse(value).Tokens)
            {
                string key;
                if (token.Type == TokenType.IndexedParam) key = "#" + token.Index;
                else if (token.Type == TokenType.NamedParam) key = "$" + token.Name;
                else continue;
                result.TryGetValue(key, out int count);
                result[key] = count + 1;
            }
            return result;
        }
    }
}
