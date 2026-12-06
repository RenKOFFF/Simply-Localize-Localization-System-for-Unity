using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using SimplyLocalize.TextProcessing;

namespace SimplyLocalize
{
    [Serializable]
    internal sealed class PlayerSheetLink : UnityEngine.ISerializationCallbackReceiver
    {
        public string Channel, Set, Url;
        [Serializable] internal struct Column { public string Language, Address; }
        public Column[] Columns;

        [UnityEngine.SerializeField] private string cacheId;

        // Baked into player data. Older assets and programmatic links compute the same ID on demand.
        internal string CacheId => cacheId != null && cacheId.Length == 64 && cacheId.All(Uri.IsHexDigit)
            ? cacheId : ComputeCacheId();

        private string ComputeCacheId()
        {
            string identity = string.Join("\n", Columns.Select(c => c.Language + ":" + c.Address).OrderBy(s => s, StringComparer.Ordinal));
            return PlayerSheetDownload.Hash(string.Join("\n", "1", Channel, Set, CsvUrl(Url), identity));
        }

        public void OnBeforeSerialize()
        {
#if UNITY_EDITOR
            try { cacheId = Columns == null ? null : ComputeCacheId(); }
            catch (FormatException) { cacheId = null; }
#endif
        }

        public void OnAfterDeserialize() { }

        internal static string CsvUrl(string url) => WorksheetAddress.Parse(url).DownloadUrl;
    }

    internal sealed class WorksheetAddress
    {
        private const string Root = "https://docs.google.com/spreadsheets/";
        private static readonly Regex PathPattern = new(@"^/spreadsheets/(?:(u/\d+/))?d/(e/)?([A-Za-z0-9_-]+)(?:/(edit|view|export|pub|pubhtml))?/?$");
        private static readonly Regex Tab = new(@"[?#&]gid=(\d+)(?=[&#?]|$)");
        internal readonly string Document, DocumentUrl;
        internal readonly int? Gid;
        internal readonly bool Published, IsCsv;

        private WorksheetAddress(Match path, Uri uri)
        {
            Document = path.Groups[3].Value;
            string endpoint = path.Groups[4].Value;
            Published = path.Groups[2].Success || endpoint == "pub" || endpoint == "pubhtml";
            IsCsv = Published || endpoint == "export";
            DocumentUrl = Root + path.Groups[1].Value + "d/" + path.Groups[2].Value + Document;
            var tab = Tab.Match(uri.Fragment + "&" + uri.Query);
            if (tab.Success && int.TryParse(tab.Groups[1].Value, out int gid)) Gid = gid;
            else if (Regex.IsMatch(uri.Fragment + "&" + uri.Query, @"[?#&]gid="))
                throw new FormatException("The tab ID (gid) must be a non-negative integer.");
        }

        internal string Compact
        {
            get
            {
                string path = DocumentUrl.Substring(Root.Length);
                if (path.StartsWith("u/", StringComparison.Ordinal)) path = "spreadsheets/" + path;
                else if (path.StartsWith("d/e/2PACX-", StringComparison.Ordinal)) path = Document;
                else if (!path.StartsWith("d/2PACX-", StringComparison.Ordinal)) path = path.Substring(2);

                if (Published && !DocumentUrl.Contains("/d/e/")) path += "/pub";
                else if (IsCsv && !Published) path += "/export";
                return path + (Gid.HasValue ? "#gid=" + Gid.Value : "");
            }
        }

        internal string FullLink
        {
            get
            {
                if (Published || IsCsv && Gid.HasValue) return DownloadUrl;
                if (IsCsv) return DocumentUrl + "/export?format=csv";
                return DocumentUrl + "/edit" + (Gid.HasValue ? "#gid=" + Gid.Value : "");
            }
        }

        internal string DownloadUrl
        {
            get
            {
                if (!Published && !Gid.HasValue) throw new FormatException("Copy the tab link including gid.");
                return DocumentUrl + (Published ? "/pub?output=csv&single=true" : "/export?format=csv")
                    + (Gid.HasValue ? "&gid=" + Gid.Value : "");
            }
        }

        internal static WorksheetAddress Parse(string input, string current = null)
        {
            string value = input?.Trim() ?? "";
            if (Regex.IsMatch(value, @"^[?#]?gid=\d+$"))
            {
                if (string.IsNullOrEmpty(current)) throw new FormatException("A tab ID needs a spreadsheet. Paste the file link first.");
                var existing = Parse(current);
                value = existing.DocumentUrl + (existing.Published ? "/pub" : existing.IsCsv ? "/export" : "/edit") + "#" + value.TrimStart('#', '?');
            }
            else if (value.StartsWith("docs.google.com/", StringComparison.OrdinalIgnoreCase)) value = "https://" + value;
            else if (!value.Contains("://"))
            {
                string path = value.TrimStart('/');
                if (path.StartsWith("spreadsheets/", StringComparison.Ordinal)) value = "https://docs.google.com/" + path;
                else if (path.StartsWith("d/", StringComparison.Ordinal)) value = Root + path;
                else value = Root + "d/" + (path.StartsWith("2PACX-", StringComparison.Ordinal) ? "e/" : "") + path;
            }
            if (Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == "https" && uri.Host == "docs.google.com"
                && uri.UserInfo.Length == 0 && uri.IsDefaultPort)
            {
                var path = PathPattern.Match(uri.AbsolutePath);
                if (path.Success) return new WorksheetAddress(path, uri);
            }
            throw new FormatException("Paste a Google Sheets tab link, published CSV, or file ID with #gid.");
        }
    }

    internal sealed class PlayerSheetSchema
    {
        private readonly Dictionary<string, (string key, Dictionary<string, string> originals)> entries = new(StringComparer.Ordinal);
        private readonly string[] languages;
        internal PlayerSheetSchema(IEnumerable<string> languages) => this.languages = languages.ToArray();

        internal IEnumerable<string> EntryIds => entries.Keys;

        internal void Add(string id, string key, string language, string value)
        {
            if (!entries.TryGetValue(id, out var entry)) entries.Add(id, entry = (key, new(StringComparer.Ordinal)));
            entry.originals[language] = value;
        }

        internal Dictionary<string, Dictionary<string, string>> Read(string csv, int maxRows, out int matched, bool checkParameters = true)
        {
            var rows = CsvCodec.ParseCsvLines(csv, maxRows: maxRows == int.MaxValue ? maxRows : maxRows + 1, maxColumns: 256);
            if (rows.Count < 2) throw new FormatException("Expected a CSV header and at least one translation.");
            var header = rows[0];
            int Column(string name)
            {
                int index = header.IndexOf(name);
                if (index < 0 || header.LastIndexOf(name) != index) throw new FormatException("Missing or repeated column: " + name);
                return index;
            }
            int idColumn = Column("EntryId"), keyColumn = Column("Key");
            var columns = languages.ToDictionary(l => l, Column, StringComparer.Ordinal);
            var result = languages.ToDictionary(l => l, l => new Dictionary<string, string>(StringComparer.Ordinal));
            var ids = new HashSet<string>(StringComparer.Ordinal);
            var keys = new HashSet<string>(StringComparer.Ordinal);
            matched = 0;
            foreach (var row in rows.Skip(1))
            {
                string Cell(int i) => i < row.Count ? row[i] : "";
                string id = Cell(idColumn), key = Cell(keyColumn);
                if (!row.Any(v => v.Length != 0)) continue;
                if (row.Count > header.Count || !Guid.TryParseExact(id, "N", out _) || string.IsNullOrWhiteSpace(key)
                    || !ids.Add(id) || !keys.Add(key)) throw new FormatException("Invalid or duplicate worksheet row: " + key);
                if (!entries.TryGetValue(id, out var entry)) continue;
                matched++;
                foreach (var pair in columns)
                {
                    string value = Cell(pair.Value);
                    if (value.Length == 0) continue;
                    entry.originals.TryGetValue(pair.Key, out var original);
                    original = string.IsNullOrEmpty(original) ? entry.originals.Values.FirstOrDefault(v => !string.IsNullOrEmpty(v)) : original;
                    if (checkParameters && original != value && !Parameters(original).SetEquals(Parameters(value)))
                        throw new FormatException("Translation parameters differ: " + entry.key + " (" + pair.Key + ").");
                    result[pair.Key].Add(entry.key, value);
                }
            }
            if (matched == 0) throw new FormatException("No EntryId matches this table in the build.");
            return result;
        }

        internal string Fingerprint()
        {
            var data = new StringBuilder();
            void AddPart(string part) => data.Append(part?.Length ?? -1).Append(':').Append(part);
            foreach (var language in languages.OrderBy(l => l, StringComparer.Ordinal)) AddPart(language);
            foreach (var entry in entries.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                AddPart(entry.Key); AddPart(entry.Value.key);
                foreach (var lang in entry.Value.originals.OrderBy(p => p.Key, StringComparer.Ordinal))
                { AddPart(lang.Key); AddPart(lang.Value); }
            }
            return PlayerSheetDownload.Hash(data.ToString());
        }

        private static HashSet<string> Parameters(string value)
        {
            var result = new HashSet<string>(StringComparer.Ordinal);
            if (string.IsNullOrEmpty(value) || !value.Contains("{")) return result;
            foreach (var t in TokenParser.Parse(value).Tokens)
                if (t.Type == TokenType.IndexedParam) result.Add("#" + t.Index);
                else if (t.Type == TokenType.NamedParam) result.Add("$" + t.Name);
            return result;
        }
    }
}
