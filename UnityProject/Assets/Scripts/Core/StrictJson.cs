using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace PhotonVR.Core
{
    // Small bounded reader for the update manifest and persisted format preferences.
    // Numbers stay distinct from quoted strings, including in unknown nested fields.
    internal sealed class StrictJson
    {
        private readonly string text;
        private int pos;
        private sealed class Number { public string Raw; }
        private static readonly Regex Numeric = new Regex(@"\G-?(?:0|[1-9][0-9]*)(?:\.[0-9]+)?(?:[eE][+-]?[0-9]+)?");
        private StrictJson(string input) { text = input; }

        internal static object Parse(string input)
        {
            if (string.IsNullOrEmpty(input)) throw new FormatException();
            var reader = new StrictJson(input);
            object value = reader.Value(0);
            reader.Space();
            if (reader.pos != input.Length) throw new FormatException();
            return value;
        }

        internal static T Field<T>(Dictionary<string, object> map, string name, T fallback)
        {
            object value;
            if (!map.TryGetValue(name, out value)) return fallback;
            if (!(value is T)) throw new FormatException();
            return (T)value;
        }

        internal static long Integer(Dictionary<string, object> map, string key, long fallback)
        {
            var n = Field<Number>(map, key, null);
            return n == null ? fallback : long.Parse(n.Raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        }

        internal static string Quote(string value)
        {
            var result = new StringBuilder("\"");
            foreach (char c in value)
            {
                if (c == '"' || c == '\\') result.Append('\\').Append(c);
                else if (c < 32 || char.IsSurrogate(c)) result.Append("\\u").Append(((int)c).ToString("x4"));
                else result.Append(c);
            }
            return result.Append('"').ToString();
        }

        private void Space() { while (pos < text.Length && " \t\r\n".IndexOf(text[pos]) >= 0) pos++; }
        private bool Take(char c)
        {
            Space();
            if (pos >= text.Length || text[pos] != c) return false;
            pos++;
            return true;
        }
        private string ReadString()
        {
            if (!Take('"')) throw new FormatException();
            var result = new StringBuilder();
            while (pos < text.Length)
            {
                char c = text[pos++];
                if (c == '"') return result.ToString();
                if (c < 32) throw new FormatException();
                if (c == '\\')
                {
                    c = text[pos++];
                    if (c == 'u')
                    {
                        c = (char)int.Parse(text.Substring(pos, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
                        pos += 4;
                    }
                    else
                    {
                        int escape = "\"\\/bfnrt".IndexOf(c);
                        if (escape < 0) throw new FormatException();
                        c = "\"\\/\b\f\n\r\t"[escape];
                    }
                }
                result.Append(c);
            }
            throw new FormatException();
        }
        private object Value(int depth)
        {
            if (depth > 32) throw new FormatException();
            if (Take('{'))
            {
                var map = new Dictionary<string, object>(StringComparer.Ordinal);
                if (Take('}')) return map;
                do
                {
                    string key = ReadString();
                    if (!Take(':')) throw new FormatException();
                    map.Add(key, Value(depth + 1));
                } while (Take(','));
                if (!Take('}')) throw new FormatException();
                return map;
            }
            if (Take('['))
            {
                var list = new List<object>();
                if (Take(']')) return list;
                do { list.Add(Value(depth + 1)); } while (Take(','));
                if (!Take(']')) throw new FormatException();
                return list;
            }
            if (pos >= text.Length) throw new FormatException();
            if (text[pos] == '"') return ReadString();
            if (string.CompareOrdinal(text, pos, "true", 0, 4) == 0) { pos += 4; return true; }
            if (string.CompareOrdinal(text, pos, "false", 0, 5) == 0) { pos += 5; return false; }
            if (string.CompareOrdinal(text, pos, "null", 0, 4) == 0) { pos += 4; return null; }
            var match = Numeric.Match(text, pos);
            if (!match.Success) throw new FormatException();
            pos += match.Length;
            return new Number { Raw = match.Value };
        }
    }
}
