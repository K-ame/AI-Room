using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace AIRoom.Packaging
{
    /// <summary>
    /// Minimal recursive-descent JSON reader for untrusted headers (the glTF JSON chunk of a VRM file).
    /// Values are null, bool, double, string, List&lt;object&gt; or Dictionary&lt;string, object&gt;.
    /// Depth is capped so hostile input cannot exhaust the stack; any malformed document throws
    /// <see cref="FormatException"/> and the caller decides how to degrade.
    /// </summary>
    internal sealed class JsonLite
    {
        private const int MaxDepth = 128;
        private readonly string _text;
        private int _index;

        private JsonLite(string text)
        {
            _text = text ?? string.Empty;
        }

        public static object Parse(string text)
        {
            var reader = new JsonLite(text);
            reader.SkipWhitespace();
            object value = reader.ReadValue(0);
            reader.SkipWhitespace();
            if (reader._index != reader._text.Length)
                throw reader.Error("trailing characters");
            return value;
        }

        private bool AtEnd => _index >= _text.Length;

        private FormatException Error(string message)
        {
            return new FormatException(message + " at offset " + _index);
        }

        private void SkipWhitespace()
        {
            while (!AtEnd && (_text[_index] == ' ' || _text[_index] == '\t' ||
                              _text[_index] == '\r' || _text[_index] == '\n'))
                _index++;
        }

        private object ReadValue(int depth)
        {
            if (depth > MaxDepth) throw Error("depth limit exceeded");
            SkipWhitespace();
            if (AtEnd) throw Error("unexpected end of input");

            char c = _text[_index];
            switch (c)
            {
                case '{': return ReadObject(depth);
                case '[': return ReadArray(depth);
                case '"': return ReadString();
                case 't': Expect("true"); return true;
                case 'f': Expect("false"); return false;
                case 'n': Expect("null"); return null;
                default:
                    if (c == '-' || (c >= '0' && c <= '9')) return ReadNumber();
                    throw Error("unexpected character '" + c + "'");
            }
        }

        private Dictionary<string, object> ReadObject(int depth)
        {
            var result = new Dictionary<string, object>(StringComparer.Ordinal);
            _index++; // {
            SkipWhitespace();
            if (!AtEnd && _text[_index] == '}')
            {
                _index++;
                return result;
            }
            while (true)
            {
                SkipWhitespace();
                if (AtEnd || _text[_index] != '"') throw Error("expected a property name");
                string key = ReadString();
                SkipWhitespace();
                if (AtEnd || _text[_index] != ':') throw Error("expected ':'");
                _index++;
                object value = ReadValue(depth + 1);
                result[key] = value;
                SkipWhitespace();
                if (AtEnd) throw Error("unterminated object");
                if (_text[_index] == ',')
                {
                    _index++;
                    continue;
                }
                if (_text[_index] == '}')
                {
                    _index++;
                    return result;
                }
                throw Error("expected ',' or '}'");
            }
        }

        private List<object> ReadArray(int depth)
        {
            var result = new List<object>();
            _index++; // [
            SkipWhitespace();
            if (!AtEnd && _text[_index] == ']')
            {
                _index++;
                return result;
            }
            while (true)
            {
                result.Add(ReadValue(depth + 1));
                SkipWhitespace();
                if (AtEnd) throw Error("unterminated array");
                if (_text[_index] == ',')
                {
                    _index++;
                    continue;
                }
                if (_text[_index] == ']')
                {
                    _index++;
                    return result;
                }
                throw Error("expected ',' or ']'");
            }
        }

        private string ReadString()
        {
            _index++; // opening quote
            var builder = new StringBuilder();
            while (true)
            {
                if (AtEnd) throw Error("unterminated string");
                char c = _text[_index++];
                if (c == '"') return builder.ToString();
                if (c < 0x20) throw Error("control character in string");
                if (c != '\\')
                {
                    builder.Append(c);
                    continue;
                }

                if (AtEnd) throw Error("unterminated escape");
                char escape = _text[_index++];
                switch (escape)
                {
                    case '"': builder.Append('"'); break;
                    case '\\': builder.Append('\\'); break;
                    case '/': builder.Append('/'); break;
                    case 'b': builder.Append('\b'); break;
                    case 'f': builder.Append('\f'); break;
                    case 'n': builder.Append('\n'); break;
                    case 'r': builder.Append('\r'); break;
                    case 't': builder.Append('\t'); break;
                    case 'u':
                        if (_index + 4 > _text.Length) throw Error("short unicode escape");
                        int code = 0;
                        for (int i = 0; i < 4; i++)
                        {
                            int digit = HexValue(_text[_index++]);
                            if (digit < 0) throw Error("bad unicode escape");
                            code = (code << 4) | digit;
                        }
                        builder.Append((char)code);
                        break;
                    default: throw Error("bad escape '\\" + escape + "'");
                }
            }
        }

        private static int HexValue(char c)
        {
            if (c >= '0' && c <= '9') return c - '0';
            if (c >= 'a' && c <= 'f') return c - 'a' + 10;
            if (c >= 'A' && c <= 'F') return c - 'A' + 10;
            return -1;
        }

        private double ReadNumber()
        {
            int start = _index;
            if (!AtEnd && _text[_index] == '-') _index++;
            while (!AtEnd && _text[_index] >= '0' && _text[_index] <= '9') _index++;
            if (!AtEnd && _text[_index] == '.')
            {
                _index++;
                while (!AtEnd && _text[_index] >= '0' && _text[_index] <= '9') _index++;
            }
            if (!AtEnd && (_text[_index] == 'e' || _text[_index] == 'E'))
            {
                _index++;
                if (!AtEnd && (_text[_index] == '+' || _text[_index] == '-')) _index++;
                while (!AtEnd && _text[_index] >= '0' && _text[_index] <= '9') _index++;
            }

            string text = _text.Substring(start, _index - start);
            double value;
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
                throw Error("bad number '" + text + "'");
            return value;
        }

        private void Expect(string literal)
        {
            if (_index + literal.Length > _text.Length ||
                string.CompareOrdinal(_text, _index, literal, 0, literal.Length) != 0)
                throw Error("expected '" + literal + "'");
            _index += literal.Length;
        }
    }
}
