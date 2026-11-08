using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace AIRoom.Unity
{
    /// <summary>Strict, allocation-conscious recursive-descent JSON parser. Depth is capped against hostile input.</summary>
    internal sealed class JsonParser
    {
        private const int MaxDepth = 128;
        private readonly string _text;
        private int _index;

        private JsonParser(string text)
        {
            _text = text ?? string.Empty;
        }

        public static JsonValue Parse(string text)
        {
            var parser = new JsonParser(text);
            parser.SkipWhitespace();
            JsonValue value = parser.ParseValue(0);
            parser.SkipWhitespace();
            if (!parser.AtEnd) throw parser.Error("trailing characters");
            return value;
        }

        private bool AtEnd
        {
            get { return _index >= _text.Length; }
        }

        private char Current
        {
            get { return AtEnd ? '\0' : _text[_index]; }
        }

        private JsonValue ParseValue(int depth)
        {
            if (depth > MaxDepth) throw Error("JSON is nested too deeply");
            SkipWhitespace();
            if (AtEnd) throw Error("unexpected end of input");
            switch (Current)
            {
                case '{': return ParseObject(depth + 1);
                case '[': return ParseArray(depth + 1);
                case '"': return new JsonValue { Kind = JsonKind.String, String = ParseString() };
                case 't': Expect("true"); return new JsonValue { Kind = JsonKind.Boolean, Boolean = true };
                case 'f': Expect("false"); return new JsonValue { Kind = JsonKind.Boolean, Boolean = false };
                case 'n': Expect("null"); return JsonValue.Null;
                default:
                    if (Current == '-' || (Current >= '0' && Current <= '9')) return ParseNumber();
                    throw Error("unexpected character '" + Current + "'");
            }
        }

        private JsonValue ParseObject(int depth)
        {
            var result = new JsonValue { Kind = JsonKind.Object, Object = new Dictionary<string, JsonValue>(StringComparer.Ordinal) };
            _index++; // {
            SkipWhitespace();
            if (Current == '}') { _index++; return result; }
            while (true)
            {
                SkipWhitespace();
                if (Current != '"') throw Error("expected a property name");
                string key = ParseString();
                SkipWhitespace();
                if (Current != ':') throw Error("expected ':'");
                _index++;
                result.Object[key] = ParseValue(depth);
                SkipWhitespace();
                if (Current == ',') { _index++; continue; }
                if (Current == '}') { _index++; return result; }
                throw Error("expected ',' or '}'");
            }
        }

        private JsonValue ParseArray(int depth)
        {
            var result = new JsonValue { Kind = JsonKind.Array, Array = new List<JsonValue>() };
            _index++; // [
            SkipWhitespace();
            if (Current == ']') { _index++; return result; }
            while (true)
            {
                result.Array.Add(ParseValue(depth));
                SkipWhitespace();
                if (Current == ',') { _index++; continue; }
                if (Current == ']') { _index++; return result; }
                throw Error("expected ',' or ']'");
            }
        }

        private string ParseString()
        {
            _index++; // opening quote
            var builder = new StringBuilder();
            while (!AtEnd)
            {
                char c = _text[_index++];
                if (c == '"') return builder.ToString();
                if (c == '\\')
                {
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
                            if (_index + 4 > _text.Length) throw Error("truncated unicode escape");
                            int code;
                            if (!int.TryParse(_text.Substring(_index, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
                                throw Error("invalid unicode escape");
                            builder.Append((char)code);
                            _index += 4;
                            break;
                        default: throw Error("invalid escape '\\" + escape + "'");
                    }
                    continue;
                }
                if (c < 0x20) throw Error("control character in string");
                builder.Append(c);
            }
            throw Error("unterminated string");
        }

        private JsonValue ParseNumber()
        {
            int start = _index;
            if (Current == '-') _index++;
            if (AtEnd) throw Error("invalid number");
            if (Current == '0') _index++;
            else if (Current >= '1' && Current <= '9')
                while (!AtEnd && char.IsDigit(Current)) _index++;
            else
                throw Error("invalid number");
            if (!AtEnd && Current == '.')
            {
                _index++;
                if (AtEnd || !char.IsDigit(Current)) throw Error("invalid fraction");
                while (!AtEnd && char.IsDigit(Current)) _index++;
            }
            if (!AtEnd && (Current == 'e' || Current == 'E'))
            {
                _index++;
                if (!AtEnd && (Current == '+' || Current == '-')) _index++;
                if (AtEnd || !char.IsDigit(Current)) throw Error("invalid exponent");
                while (!AtEnd && char.IsDigit(Current)) _index++;
            }
            return new JsonValue { Kind = JsonKind.Number, RawNumber = _text.Substring(start, _index - start) };
        }

        private void Expect(string literal)
        {
            if (_index + literal.Length > _text.Length ||
                string.CompareOrdinal(_text, _index, literal, 0, literal.Length) != 0)
                throw Error("expected '" + literal + "'");
            _index += literal.Length;
        }

        private void SkipWhitespace()
        {
            while (!AtEnd)
            {
                char c = Current;
                if (c != ' ' && c != '\t' && c != '\r' && c != '\n') return;
                _index++;
            }
        }

        private AirJsonException Error(string message)
        {
            return new AirJsonException(message + " at offset " + _index);
        }
    }
}
