using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace SimplyLocalize.Editor.Utilities
{
    // This is a source search for explicitly named APIs, not a C# symbol resolver.
    internal static class LocalizationCodeScan
    {
        internal enum Status { Found, Missing, Dynamic, ReadError }

        internal sealed class Hit
        {
            internal string File, Method, Key;
            internal int Line;
            internal Status State;
        }

        internal sealed class Catalog
        {
            private readonly Dictionary<string, LocalizationEntryKind> main = new(StringComparer.Ordinal);
            private readonly HashSet<string> all = new(StringComparer.Ordinal);
            private readonly Dictionary<string, HashSet<string>> texts = new(StringComparer.Ordinal);

            internal Catalog(LocalizationProjectConfig config)
            {
                string defaultSet = config.MainChannel.DefaultSetId;
                foreach (var set in config.Sets)
                    foreach (var entry in set.Entries)
                    {
                        all.Add(entry.Key);
                        if (entry.Kind == LocalizationEntryKind.Text && config.MainChannel.SetIds.Contains(set.Id))
                        {
                            if (!texts.TryGetValue(set.Id, out var keys)) texts[set.Id] = keys = new HashSet<string>(StringComparer.Ordinal);
                            keys.Add(entry.Key);
                        }
                        if (set.Id == defaultSet) main[entry.Key] = entry.Kind;
                    }
            }

            internal bool ContainsText(string set, string key) => texts.TryGetValue(set, out var keys) && keys.Contains(key);
            internal bool Contains(string key, LocalizationEntryKind? kind) => kind.HasValue
                ? main.TryGetValue(key, out var actual) && actual == kind : all.Contains(key);
        }

        internal sealed class Report
        {
            internal int Files, Calls, Dynamic, Missing;
            internal readonly List<Hit> Hits = new();
            internal readonly List<Hit> Literals = new();
        }

        internal static Report Run(IEnumerable<string> paths, Catalog catalog, IEnumerable<string> wrappers, CancellationToken token = default,
            ISet<string> reviewKeys = null, IReadOnlyDictionary<string, string> sources = null)
        {
            var methods = new Dictionary<string, (LocalizationEntryKind? Kind, int Position)>(StringComparer.Ordinal);
            foreach (string prefix in new[] { "Localization.", "SimplyLocalize.Localization." })
            {
                methods[prefix + "Get"] = methods[prefix + "HasKey"] = (LocalizationEntryKind.Text, 1);
                methods[prefix + "GetFromSet"] = methods[prefix + "HasKeyInSet"] = (LocalizationEntryKind.Text, 2);
                methods[prefix + "GetAsset"] = (LocalizationEntryKind.Asset, 1);
            }
            foreach (string wrapper in wrappers)
            {
                int colon = wrapper.IndexOf(':');
                string name = colon < 0 ? wrapper : wrapper.Substring(0, colon);
                if (!methods.ContainsKey(name)) methods.Add(name, (null, colon < 0 ? 1 : int.Parse(wrapper.Substring(colon + 1))));
            }
            var receivers = new HashSet<string>(methods.Keys.Select(m => m.Split('.')[0]), StringComparer.Ordinal);
            var report = new Report();
            foreach (string path in paths)
            {
                token.ThrowIfCancellationRequested();
                string source;
                try { source = sources == null ? File.ReadAllText(path) : sources[path]; }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    report.Hits.Add(new Hit { File = path, Key = ex.Message, State = Status.ReadError });
                    continue;
                }
                report.Files++;
                var tokens = new Lexer(source, token).Read();
                if (reviewKeys != null)
                    foreach (var t in tokens.Where(t => t.Literal && reviewKeys.Contains(t.Value)))
                        report.Literals.Add(new Hit { File = path, Line = t.Line, Key = t.Value, Method = "Check literal" });
                for (int i = 0; i + 2 < tokens.Count; i++)
                {
                    if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
                    if (!tokens[i].Identifier || !receivers.Contains(tokens[i].Value)) continue;
                    if (i > 0 && tokens[i - 1].Value == ".") continue;
                    if (i >= 3 && tokens[i - 1].Value == ":" && tokens[i - 2].Value == ":" && tokens[i - 3].Value != "global") continue;
                    int end = i;
                    while (end + 2 < tokens.Count && tokens[end + 1].Value == "." && tokens[end + 2].Identifier) end += 2;
                    string method = string.Concat(tokens.GetRange(i, end - i + 1).Select(t => t.Value));
                    if (!methods.TryGetValue(method, out var lookup)) continue;
                    int open = end + 1;
                    if (open < tokens.Count && tokens[open].Value == "<")
                    {
                        int depth = 1;
                        while (++open < tokens.Count && depth > 0)
                        {
                            if (tokens[open].Value == "<") depth++;
                            else if (tokens[open].Value == ">") depth--;
                        }
                    }
                    if (open + 1 >= tokens.Count || tokens[open].Value != "(" || tokens[open + 1].Value == ")") continue;
                    int arg = open + 1;
                    if (lookup.Position > 1 || !method.Contains("."))
                    {
                        arg = PositionalArgument(tokens, open, lookup.Position, out int close);
                        if (close + 1 < tokens.Count && (tokens[close + 1].Value == "{" || tokens[close + 1].Value == "where"
                            || (tokens[close + 1].Value == "=" && close + 2 < tokens.Count && tokens[close + 2].Value == ">"))) continue;
                    }
                    bool namedArgument = arg + 1 < tokens.Count && tokens[arg + 1].Value == ":";
                    if (namedArgument || (open + 2 < tokens.Count && tokens[open + 2].Value == ":"))
                    {
                        int namedKey = NamedKey(tokens, open + 1);
                        if (namedKey < tokens.Count || namedArgument) arg = namedKey;
                    }
                    bool literal = arg + 1 < tokens.Count && tokens[arg].Literal &&
                        (tokens[arg + 1].Value == "," || tokens[arg + 1].Value == ")");
                    report.Calls++;
                    if (!literal) report.Dynamic++;
                    string value = literal ? tokens[arg].Value : null;
                    var state = !literal ? Status.Dynamic : catalog.Contains(value, lookup.Kind) ? Status.Found : Status.Missing;
                    if (literal && lookup.Kind == LocalizationEntryKind.Text && lookup.Position == 2)
                    {
                        state = !tokens[open + 1].Literal || tokens[open + 2].Value != "," ? Status.Dynamic
                            : catalog.ContainsText(tokens[open + 1].Value, value) ? Status.Found : Status.Missing;
                        if (state == Status.Dynamic) report.Dynamic++;
                    }
                    if (state == Status.Missing) report.Missing++;
                    report.Hits.Add(new Hit { File = path, Line = tokens[i].Line, Method = method, Key = value, State = state });
                }
            }
            return report;
        }

        private static int PositionalArgument(List<Token> tokens, int open, int position, out int close)
        {
            int depth = 0, index = 1, argument = position == 1 ? open + 1 : tokens.Count;
            for (close = open + 1; close < tokens.Count; close++)
            {
                var token = tokens[close];
                if (token.Literal) continue;
                if (depth == 0)
                {
                    if (token.Value == ")") break;
                    if (token.Value == "," && ++index == position) argument = close + 1;
                    if (token.Value == "<" && close > open && tokens[close - 1].Identifier)
                    {
                        int end = close + 1;
                        while (end < tokens.Count && (tokens[end].Identifier || ".,<[]>?".Contains(tokens[end].Value ?? "\0")))
                        {
                            if (tokens[end].Value == ">" && end + 1 < tokens.Count && "(.[],)".Contains(tokens[end + 1].Value ?? "\0"))
                            {
                                close = end;
                                break;
                            }
                            end++;
                        }
                    }
                }
                if (token.Value == "(" || token.Value == "[" || token.Value == "{") depth++;
                else if (token.Value == ")" || token.Value == "]" || token.Value == "}") depth--;
            }
            return argument;
        }

        private static int NamedKey(List<Token> tokens, int start)
        {
            int depth = 0;
            for (int i = start; i + 1 < tokens.Count; i++)
            {
                var t = tokens[i];
                if (t.Literal) continue;
                if (depth == 0 && (i == start || tokens[i - 1].Value == ",") && t.Value == "key" && tokens[i + 1].Value == ":") return i + 2;
                if (t.Value == "(" || t.Value == "[" || t.Value == "{") depth++;
                if (t.Value == ")" || t.Value == "]" || t.Value == "}") depth--;
                if (depth < 0) break;
            }
            return tokens.Count;
        }

        internal static IEnumerable<(int line, string value)> StringLiterals(string source) =>
            new Lexer(source).Read().Where(t => t.Literal).Select(t => (t.Line, t.Value));

        private readonly struct Token
        {
            internal readonly string Value;
            internal readonly int Line;
            internal readonly bool Identifier, Literal;
            internal Token(string value, int line, bool identifier = false, bool literal = false)
            { Value = value; Line = line; Identifier = identifier; Literal = literal; }
        }

        private sealed class Lexer
        {
            private readonly string source;
            private readonly CancellationToken cancellation;
            private int pos, line = 1;
            private readonly List<Token> embedded = new();
            internal Lexer(string source, CancellationToken cancellation = default) { this.source = source; this.cancellation = cancellation; }
            private char At(int offset = 0) => pos + offset < source.Length ? source[pos + offset] : '\0';
            private void Skip()
            {
                if ((pos & 4095) == 0) cancellation.ThrowIfCancellationRequested();
                if (At() == '\n' || (At() == '\r' && At(1) != '\n')) line++;
                pos++;
            }

            internal List<Token> Read()
            {
                var tokens = new List<Token>();
                ReadInto(tokens, false);
                tokens.AddRange(embedded);
                return tokens;
            }

            private void ReadInto(List<Token> tokens, bool hole)
            {
                int braces = 0;
                while (pos < source.Length)
                {
                    int start = pos, firstLine = line;
                    char ch = At();
                    if (char.IsWhiteSpace(ch)) { Skip(); continue; }
                    if (hole && ch == '}' && braces == 0) { Skip(); return; }
                    if (ch == '{') braces++;
                    else if (ch == '}') braces--;
                    if (SkipComment()) continue;
                    if (TryString(out string value))
                    {
                        tokens.Add(new Token(value, firstLine, literal: value != null));
                        continue;
                    }
                    if (ch == '@' || ch == '_' || char.IsLetter(ch))
                    {
                        Skip();
                        while (At() == '_' || char.IsLetterOrDigit(At())) Skip();
                        tokens.Add(new Token(source.Substring(start, pos - start).TrimStart('@'), firstLine, identifier: true));
                        continue;
                    }
                    Skip();
                    tokens.Add(new Token(ch.ToString(), firstLine));
                }
            }

            private bool SkipComment()
            {
                if (At() != '/') return false;
                if (At(1) == '/')
                {
                    while (pos < source.Length && At() != '\r' && At() != '\n') Skip();
                    return true;
                }
                if (At(1) != '*') return false;
                Skip(); Skip();
                while (pos < source.Length && !(At() == '*' && At(1) == '/')) Skip();
                if (pos < source.Length) { Skip(); Skip(); }
                return true;
            }

            private bool TryString(out string value)
            {
                value = null;
                int prefix = 0;
                bool verbatim = false, interpolated = false;
                while (At(prefix) == '$' || At(prefix) == '@')
                {
                    verbatim |= At(prefix) == '@';
                    interpolated |= At(prefix) == '$';
                    prefix++;
                }
                char quote = At(prefix);
                if (quote != '"' && !(prefix == 0 && quote == '\'')) return false;
                pos += prefix;
                int quotes = 0;
                while (quote == '"' && At(quotes) == '"') quotes++;
                if (quotes >= 3 && !verbatim)
                {
                    pos += quotes;
                    int start = pos;
                    while (pos < source.Length)
                    {
                        int end = 0;
                        while (At(end) == '"') end++;
                        if (end >= quotes)
                        {
                            if (!interpolated) value = RawValue(source.Substring(start, pos - start));
                            pos += end;
                            return true;
                        }
                        if (end > 0) pos += end;
                        else Skip();
                    }
                    return true;
                }
                Skip();
                var text = new StringBuilder();
                bool constant = !interpolated && quote == '"';
                while (pos < source.Length)
                {
                    char ch = At();
                    if (ch == quote)
                    {
                        Skip();
                        if (verbatim && At() == quote) { text.Append(quote); Skip(); continue; }
                        if (constant) value = text.ToString();
                        return true;
                    }
                    if (!verbatim && ch == '\\')
                    {
                        Skip();
                        if (!Escape(text)) constant = false;
                        continue;
                    }
                    if (interpolated && ch == '{')
                    {
                        Skip();
                        if (At() == '{') Skip();
                        else SkipInterpolation();
                        continue;
                    }
                    if (!verbatim && (ch == '\r' || ch == '\n')) return true;
                    text.Append(ch); Skip();
                }
                return true;
            }

            private static string RawValue(string content)
            {
                int first = content.IndexOfAny(new[] { '\r', '\n' });
                if (first < 0) return content;
                int last = Math.Max(content.LastIndexOf('\n'), content.LastIndexOf('\r'));
                string indent = content.Substring(last + 1);
                int start = first + (content[first] == '\r' && first + 1 < content.Length && content[first + 1] == '\n' ? 2 : 1);
                if (last > 0 && content[last] == '\n' && content[last - 1] == '\r') last--;
                if (last <= start) return "";
                string body = content.Substring(start, last - start);
                if (indent.Length == 0) return body;
                return System.Text.RegularExpressions.Regex.Replace(body, @"(?m)^([ \t]*)", m =>
                    m.Value.StartsWith(indent, StringComparison.Ordinal) ? m.Value.Substring(indent.Length) : "");
            }

            private void SkipInterpolation()
            {
                var expression = new List<Token>();
                ReadInto(expression, true);
                embedded.Add(new Token(null, line));
                embedded.AddRange(expression);
                embedded.Add(new Token(null, line));
            }

            private bool Escape(StringBuilder text)
            {
                if (pos >= source.Length) return false;
                char code = At(); Skip();
                const string codes = "'\"\\0abfnrtv", values = "'\"\\\0\a\b\f\n\r\t\v";
                int index = codes.IndexOf(code);
                if (index >= 0) { text.Append(values[index]); return true; }
                int max = code == 'U' ? 8 : code == 'u' || code == 'x' ? 4 : 0;
                long number = 0;
                int digits = 0;
                while (digits < max && Uri.IsHexDigit(At()))
                { number = number * 16 + Uri.FromHex(At()); digits++; Skip(); }
                if (digits == 0 || (code != 'x' && digits != max) || number > 0x10ffff) return false;
                if (number <= char.MaxValue) text.Append((char)number);
                else text.Append(char.ConvertFromUtf32((int)number));
                return true;
            }
        }
    }
}
