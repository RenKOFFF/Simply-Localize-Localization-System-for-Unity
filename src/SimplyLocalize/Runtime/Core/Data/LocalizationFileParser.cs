using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace SimplyLocalize.Data
{
    /// <summary>
    /// Minimal JSON parser for localization files.
    /// Parses the "translations" dictionary from a JSON string without external dependencies.
    ///
    /// Expected file format:
    /// {
    ///   "translations": {
    ///     "key": "value",
    ///     "other/key": "other value with {0} params"
    ///   }
    /// }
    /// </summary>
    public static class LocalizationFileParser
    {
        /// <summary>
        /// Parses a localization JSON file and returns the translations dictionary.
        /// </summary>
        /// <exception cref="FormatException">Malformed document, duplicate properties,
        /// unsupported translation values or missing translations object.</exception>
        public static Dictionary<string, string> Parse(string json)
        {
            if (string.IsNullOrEmpty(json)) throw new FormatException("Empty localization JSON.");

            var parser = new JsonTokenizer(json);
            var root = parser.ParseDocument();

            if (root.TryGetValue("translations", out var translationsObj)
                && translationsObj is Dictionary<string, object> translations)
            {
                var result = new Dictionary<string, string>(translations.Count);

                foreach (var kvp in translations)
                {
                    if (kvp.Value is string strValue)
                        result[kvp.Key] = strValue;
                    else if (kvp.Value is Dictionary<string, object> || kvp.Value is List<object>)
                        throw new FormatException($"Expected a scalar translation for '{kvp.Key}'.");
                    else if (kvp.Value != null)
                        result[kvp.Key] = Convert.ToString(kvp.Value, CultureInfo.InvariantCulture);
                }

                return result;
            }

            throw new FormatException("Expected a translations object.");
        }

        private sealed class JsonTokenizer
        {
            private readonly string _json;
            private int _pos;

            public JsonTokenizer(string json)
            {
                _json = json;
                _pos = 0;
            }

            public Dictionary<string, object> ParseDocument()
            {
                var root = ParseObject(1);
                SkipWhitespace();
                if (_pos != _json.Length) throw new FormatException($"Trailing JSON content at position {_pos}.");
                return root;
            }

            private Dictionary<string, object> ParseObject(int depth)
            {
                if (depth > 64) throw new FormatException("JSON nesting exceeds 64 levels.");
                SkipWhitespace();
                Expect('{');

                var dict = new Dictionary<string, object>();
                SkipWhitespace();

                if (Peek() == '}')
                {
                    _pos++;
                    return dict;
                }

                while (true)
                {
                    SkipWhitespace();
                    string key = ParseString();
                    SkipWhitespace();
                    Expect(':');
                    SkipWhitespace();
                    object value = ParseValue(depth);
                    if (!dict.TryAdd(key, value))
                        throw new FormatException($"Duplicate JSON key '{key}' at position {_pos}.");
                    SkipWhitespace();

                    if (Peek() == ',')
                    {
                        _pos++;
                        continue;
                    }

                    break;
                }

                SkipWhitespace();
                Expect('}');
                return dict;
            }

            private object ParseValue(int depth)
            {
                SkipWhitespace();
                char c = Peek();

                return c switch
                {
                    '"' => ParseString(),
                    '{' => ParseObject(depth + 1),
                    '[' => ParseArray(depth + 1),
                    't' or 'f' => ParseBool(),
                    'n' => ParseNull(),
                    _ => ParseNumber()
                };
            }

            private string ParseString()
            {
                Expect('"');
                int start = _pos;
                StringBuilder sb = null;

                while (_pos < _json.Length)
                {
                    char c = _json[_pos++];
                    if (c < ' ') throw new FormatException($"Unescaped control character at position {_pos - 1}.");

                    if (c == '"')
                    {
                        int length = _pos - start - 1;
                        return sb == null ? _json.Substring(start, length) : sb.Append(_json, start, length).ToString();
                    }

                    if (c == '\\')
                    {
                        if (_pos >= _json.Length)
                            throw new FormatException("Unexpected end of string escape");

                        sb ??= new StringBuilder();
                        sb.Append(_json, start, _pos - start - 1);
                        char escaped = _json[_pos++];

                        switch (escaped)
                        {
                            case '"': sb.Append('"'); break;
                            case '\\': sb.Append('\\'); break;
                            case '/': sb.Append('/'); break;
                            case 'b': sb.Append('\b'); break;
                            case 'f': sb.Append('\f'); break;
                            case 'n': sb.Append('\n'); break;
                            case 'r': sb.Append('\r'); break;
                            case 't': sb.Append('\t'); break;
                            case 'u':
                                if (_pos + 4 > _json.Length)
                                    throw new FormatException("Invalid unicode escape");
                                string hex = _json.Substring(_pos, 4);
                                sb.Append((char)int.Parse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture));
                                _pos += 4;
                                break;
                            default:
                                throw new FormatException($"Invalid string escape at position {_pos - 1}.");
                        }
                        start = _pos;
                    }
                }

                throw new FormatException("Unterminated string");
            }

            private List<object> ParseArray(int depth)
            {
                if (depth > 64) throw new FormatException("JSON nesting exceeds 64 levels.");
                Expect('[');
                var list = new List<object>();
                SkipWhitespace();

                if (Peek() == ']')
                {
                    _pos++;
                    return list;
                }

                while (true)
                {
                    SkipWhitespace();
                    list.Add(ParseValue(depth));
                    SkipWhitespace();

                    if (Peek() == ',')
                    {
                        _pos++;
                        continue;
                    }

                    break;
                }

                SkipWhitespace();
                Expect(']');
                return list;
            }

            private bool Take(char c)
            {
                if (_pos >= _json.Length || _json[_pos] != c) return false;
                _pos++;
                return true;
            }

            private void Digits()
            {
                int start = _pos;
                while (_pos < _json.Length && _json[_pos] >= '0' && _json[_pos] <= '9') _pos++;
                if (start == _pos) throw new FormatException($"Expected a digit at position {_pos}.");
            }

            private object ParseNumber()
            {
                int start = _pos;
                Take('-');
                if (!Take('0')) Digits();
                bool real = Take('.');
                if (real) Digits();
                if (Take('e') || Take('E'))
                {
                    real = true;
                    if (!Take('+')) Take('-');
                    Digits();
                }
                string number = _json.Substring(start, _pos - start);
                if (!real && long.TryParse(number, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long integer))
                    return integer;
                if (real && double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
                    && !double.IsInfinity(value)) return value;
                throw new FormatException($"Number out of range at position {start}.");
            }

            private bool ParseBool()
            {
                bool value = Peek() == 't';
                Literal(value ? "true" : "false");
                return value;
            }

            private object ParseNull()
            {
                Literal("null");
                return null;
            }

            private void Literal(string text)
            {
                if (_pos + text.Length > _json.Length || string.CompareOrdinal(_json, _pos, text, 0, text.Length) != 0)
                    throw new FormatException($"Expected {text} at position {_pos}.");
                _pos += text.Length;
            }

            private void SkipWhitespace()
            {
                while (_pos < _json.Length && (_json[_pos] is ' ' or '\t' or '\r' or '\n'))
                    _pos++;
            }

            private char Peek()
            {
                if (_pos >= _json.Length)
                    throw new FormatException("Unexpected end of JSON");
                return _json[_pos];
            }

            private void Expect(char expected)
            {
                if (_pos >= _json.Length || _json[_pos] != expected)
                    throw new FormatException(
                        $"Expected '{expected}' at position {_pos}, got '{(_pos < _json.Length ? _json[_pos] : '?')}'");
                _pos++;
            }
        }
    }
}
