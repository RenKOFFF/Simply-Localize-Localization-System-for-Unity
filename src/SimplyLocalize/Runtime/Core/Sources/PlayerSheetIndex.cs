using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace SimplyLocalize
{
    internal sealed partial class PlayerSheetSchema
    {
        private string indexedFingerprint;
        internal bool IsIndexed => indexedFingerprint != null;

        internal static string IndexPath(string cacheId) => "SimplyLocalize/Sheets/" + cacheId + ".sli";

        // The build produces a new index from the imported TextAssets every time. Reject an index
        // from a different catalog, including edits to the startup config made by the game.
        internal static string Binding(string cacheId, Dictionary<string, LocalizationSourceReference> sources,
            Dictionary<string, string> ids)
        {
            var data = new StringBuilder("SL1\n").Append(cacheId).Append('\n');
            foreach (var column in sources)
                data.Append(column.Key).Append('\n').Append(column.Value.ProviderId).Append('\n')
                    .Append(column.Value.Address).Append('\n').Append(column.Value.LoadKey).Append('\n');
            foreach (var pair in ids) data.Append(pair.Value).Append(pair.Key).Append('\n');
            return PlayerSheetDownload.Hash(data.ToString());
        }

        // Parameter names can contain commas, tabs or line breaks. Encode each separately.
        private static string Signature(string text) => string.IsNullOrEmpty(text) || !text.Contains("{") ? "" :
            string.Join(",", Parameters(text).OrderBy(p => p, StringComparer.Ordinal)
                .Select(p => Convert.ToBase64String(PlayerSheetDownload.Utf8.GetBytes(p))));

        internal string EncodeIndex(int longestSource, int mostEntries, long mostCharacters)
        {
            if (entries.Count == 0) throw new InvalidDataException("No registered entries in the linked table.");
            var data = new StringBuilder(Fingerprint()).Append('\t').Append(longestSource)
                .Append('\t').Append(mostEntries).Append('\t').Append(mostCharacters);
            foreach (var pair in entries)
            {
                data.Append('\n').Append(pair.Key);
                // Plain rows need only their ID. Most other rows have one signature across all languages.
                var signatures = languages.Select(l => Signature(Original(pair.Value.originals, l))).ToArray();
                if (signatures.Any(s => s != signatures[0])) data.Append('\t').Append(string.Join("\t", signatures));
                else if (signatures[0].Length != 0) data.Append('\t').Append(signatures[0]);
                if (data.Length > PlayerSheetDownload.MaxBytes)
                    throw new InvalidDataException("Worksheet schema exceeds 2 MiB.");
            }
            return data.ToString(); // GUIDs, decimal counts and Base64 are all ASCII.
        }

        internal static PlayerSheetSchema ReadIndex(string folder, string cacheId,
            Dictionary<string, LocalizationSourceReference> sources, Dictionary<string, string> ids,
            LocalizationRuntimeOptions limits)
        {
            string path = Path.Combine(folder, IndexPath(cacheId));
            if (!File.Exists(path)) return null;
            string payload = PlayerSheetDownload.ReadCache(path, Binding(cacheId, sources, ids));
            if (payload == null || payload.Length == 0 || payload.Length > PlayerSheetDownload.MaxBytes) return null;
            var lines = payload.Split('\n');
            var header = lines[0].Split('\t');
            if (header.Length != 4 || header[0].Length != 64 || !header[0].All(Uri.IsHexDigit)
                || !int.TryParse(header[1], out int size) || size < 0 || size > limits.MaxSourceCharacters
                || !int.TryParse(header[2], out int rows) || rows < 0 || rows > limits.MaxTextEntries
                || !long.TryParse(header[3], out long chars) || chars < 0 || chars > limits.MaxTextCharacters
                || lines.Length < 2 || lines.Length - 1 > ids.Count) return null;
            var schema = new PlayerSheetSchema(sources.Keys) { indexedFingerprint = header[0] };
            var keys = ids.ToDictionary(p => p.Value, p => p.Key, StringComparer.Ordinal);
            for (int i = 1; i < lines.Length; i++)
            {
                var line = lines[i];
                if (line.Length < 32 || line.Length > 32 && line[32] != '\t') return null;
                string id = line.Length == 32 ? line : line.Substring(0, 32);
                string[] signatures = line.Length == 32 ? Array.Empty<string>() : line.Substring(33).Split('\t');
                if (signatures.Length > 1 && signatures.Length != sources.Count || !keys.TryGetValue(id, out var key)
                    || !schema.entries.TryAdd(id, (key, null, signatures))) return null;
            }
            return schema;
        }
    }
}
