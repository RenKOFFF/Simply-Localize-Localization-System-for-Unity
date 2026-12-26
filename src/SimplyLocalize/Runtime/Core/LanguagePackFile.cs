using System;
using System.Collections.Generic;
using System.Text;

namespace SimplyLocalize
{
    // Schema v1 has a fixed shape. Read it directly so untrusted input cannot introduce
    // recursive structures, implicit type conversions or a second copy of the JSON tree.
    internal sealed class LanguagePackFile
    {
        internal const int MaxBytes = 2 * 1024 * 1024;
        internal const int MaxSets = 256;
        internal const int MaxEntries = 20000;
        internal const int MaxStringLength = 65536;
        internal const int MaxDisplayNameLength = 128;
        internal const int MaxCodeLength = 64;
        internal const int MaxPackIdLength = 64;

        internal string ProjectId, PackId, Language, DisplayName = "", Fallback = "";
        internal bool IsAddition;
        internal readonly Dictionary<string, Dictionary<string, string>> Sets = new(StringComparer.Ordinal);

        private static readonly UTF8Encoding Utf8 = new(false, true);

        internal static LanguagePackFile Parse(string json)
        {
            if (string.IsNullOrEmpty(json)) throw new FormatException("Empty language pack.");
            try
            {
                if (json.Length > MaxBytes || Utf8.GetByteCount(json) > MaxBytes)
                    throw new FormatException("Language pack exceeds 2 MiB.");
            }
            catch (EncoderFallbackException) { throw new FormatException("Invalid Unicode in language pack."); }
            return new Reader(json).Read();
        }

        internal static bool IsValidPackId(string id)
        {
            if (string.IsNullOrEmpty(id) || id.Length > MaxPackIdLength) return false;
            for (int i = 0; i < id.Length; i++)
            {
                char c = id[i];
                if (c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9') continue;
                if (i == 0 || c != '-' && c != '_') return false;
            }
            return true;
        }

        private sealed class Reader
        {
            private readonly string json;
            private int pos, count;
            private readonly HashSet<string> ids = new(StringComparer.Ordinal);
            private readonly HashSet<string> setFields = new(StringComparer.Ordinal);
            private readonly HashSet<string> entryFields = new(StringComparer.Ordinal);

            internal Reader(string json) { this.json = json; pos = json[0] == '\uFEFF' ? 1 : 0; }

            internal LanguagePackFile Read()
            {
                var pack = new LanguagePackFile();
                var fields = new HashSet<string>(StringComparer.Ordinal);
                Expect('{');
                do
                {
                    switch (Field(fields))
                    {
                        case "schemaVersion":
                            if (!Take('1')) throw Error("Expected schemaVersion 1.");
                            break;
                        case "projectId": pack.ProjectId = Id("projectId"); break;
                        case "packId":
                            pack.PackId = Text(MaxPackIdLength);
                            if (!IsValidPackId(pack.PackId)) throw Error("Invalid packId.");
                            break;
                        case "mode":
                            pack.IsAddition = Text(8) switch
                            {
                                "add" => true,
                                "override" => false,
                                _ => throw Error("Expected mode 'add' or 'override'.")
                            };
                            break;
                        case "language": pack.Language = Code("language"); break;
                        case "displayName":
                            string name = Text(MaxDisplayNameLength);
                            foreach (char c in name) if (char.IsControl(c)) throw Error("Invalid displayName.");
                            pack.DisplayName = name.Trim();
                            break;
                        case "fallback": pack.Fallback = Code("fallback", true); break;
                        case "sets": ReadSets(pack); break;
                        default: throw Error("Unknown language pack field.");
                    }
                } while (Take(','));
                Expect('}');
                SkipWhitespace();
                if (pos != json.Length) throw Error("Unexpected content after language pack.");
                if (!fields.Contains("schemaVersion") || !fields.Contains("mode") || !fields.Contains("sets")
                    || pack.ProjectId == null || pack.PackId == null || pack.Language == null)
                    throw Error("Expected schemaVersion, projectId, packId, mode, language and sets.");
                if (pack.IsAddition && (pack.DisplayName.Length == 0 || pack.Fallback.Length == 0))
                    throw Error("Adding a language requires displayName and fallback.");
                return pack;
            }

            private void ReadSets(LanguagePackFile pack)
            {
                Expect('[');
                if (Take(']')) return;
                do
                {
                    if (pack.Sets.Count >= MaxSets) throw Error("Too many language pack sets.");
                    string id = null;
                    var entries = new Dictionary<string, string>(StringComparer.Ordinal);
                    setFields.Clear();
                    Expect('{');
                    do
                    {
                        switch (Field(setFields))
                        {
                            case "setId": id = Id("setId"); break;
                            case "entries": ReadEntries(entries); break;
                            default: throw Error("Unknown set field.");
                        }
                    } while (Take(','));
                    Expect('}');
                    if (id == null || !setFields.Contains("entries")) throw Error("Expected setId and entries.");
                    pack.Sets.Add(id, entries);
                } while (Take(','));
                Expect(']');
            }

            private void ReadEntries(Dictionary<string, string> entries)
            {
                Expect('[');
                if (Take(']')) return;
                do
                {
                    if (++count > MaxEntries) throw Error("Too many language pack entries.");
                    string id = null, value = null;
                    entryFields.Clear();
                    Expect('{');
                    do
                    {
                        switch (Field(entryFields))
                        {
                            case "entryId": id = Id("entryId"); break;
                            case "value": value = Text(MaxStringLength); break;
                            case "key": case "original": case "note": Text(MaxStringLength); break;
                            default: throw Error("Unknown entry field.");
                        }
                    } while (Take(','));
                    Expect('}');
                    if (id == null || value == null) throw Error("Expected entryId and value.");
                    entries.Add(id, value);
                } while (Take(','));
                Expect(']');
            }

            private string Field(HashSet<string> fields)
            {
                string field = Text(32);
                if (!fields.Add(field)) throw Error("Repeated field.");
                Expect(':');
                return field;
            }

            private string Id(string field)
            {
                string id = Text(32);
                if (!LocalizationIdentity.IsValid(id)) throw Error("Invalid " + field + ".");
                if (!ids.Add(id)) throw Error("Repeated " + field + ".");
                return id;
            }

            private string Code(string field, bool optional = false)
            {
                string code = Text(MaxCodeLength);
                if (optional && code.Length == 0) return "";
                try { return LocalizationLanguageCode.Normalize(code); }
                catch (ArgumentException) { throw Error("Invalid " + field + " code."); }
            }

            private string Text(int limit)
            {
                Expect('"');
                int start = pos;
                StringBuilder decoded = null;
                while (pos < json.Length)
                {
                    char c = json[pos++];
                    if (c == '"')
                    {
                        int length = pos - start - 1;
                        return decoded == null ? json.Substring(start, length) : decoded.Append(json, start, length).ToString();
                    }
                    if (c < ' ') throw Error("Unescaped control character.");
                    if (c == '\\')
                    {
                        decoded ??= new StringBuilder();
                        decoded.Append(json, start, pos - start - 1);
                        Escape(decoded);
                        start = pos;
                    }
                    if ((decoded?.Length ?? 0) + pos - start > limit) throw Error("String exceeds its length limit.");
                }
                throw Error("Unterminated string.");
            }

            private void Escape(StringBuilder decoded)
            {
                if (pos == json.Length) throw Error("Incomplete escape.");
                char escape = json[pos++];
                if (escape != 'u')
                {
                    decoded.Append(escape switch
                    {
                        '"' or '\\' or '/' => escape,
                        'b' => '\b', 'f' => '\f', 'n' => '\n', 'r' => '\r', 't' => '\t',
                        _ => throw Error("Invalid escape.")
                    });
                    return;
                }
                char first = HexChar();
                if (char.IsLowSurrogate(first)) throw Error("Unexpected low surrogate.");
                decoded.Append(first);
                if (!char.IsHighSurrogate(first)) return;
                if (pos + 2 > json.Length || json[pos++] != '\\' || json[pos++] != 'u')
                    throw Error("Incomplete Unicode pair.");
                char second = HexChar();
                if (!char.IsLowSurrogate(second)) throw Error("Invalid Unicode pair.");
                decoded.Append(second);
            }

            private char HexChar()
            {
                if (pos + 4 > json.Length) throw Error("Incomplete Unicode escape.");
                int result = 0;
                for (int i = 0; i < 4; i++)
                {
                    char c = json[pos++];
                    int digit = c switch
                    {
                        >= '0' and <= '9' => c - '0',
                        >= 'A' and <= 'F' => c - 'A' + 10,
                        >= 'a' and <= 'f' => c - 'a' + 10,
                        _ => throw Error("Invalid Unicode escape.")
                    };
                    result = result * 16 + digit;
                }
                return (char)result;
            }

            private void SkipWhitespace()
            {
                while (pos < json.Length && json[pos] is ' ' or '\t' or '\r' or '\n') pos++;
            }

            private bool Take(char c)
            {
                SkipWhitespace();
                if (pos == json.Length || json[pos] != c) return false;
                pos++;
                return true;
            }

            private void Expect(char c) { if (!Take(c)) throw Error("Expected '" + c + "'."); }
            private FormatException Error(string reason) => new($"{reason} Position {pos}.");
        }
    }
}
