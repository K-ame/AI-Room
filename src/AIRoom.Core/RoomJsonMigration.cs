using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace AIRoom.Core
{
    /// <summary>
    /// Upgrades room JSON text to <see cref="SceneSchemas.RoomV2"/> (ADR-0009, editor-model.md section 4).
    /// Works on the text because a v0.1 document cannot be deserialized into the current DTOs.
    /// Current documents are returned byte-identical; malformed or unknown documents are rejected.
    /// </summary>
    public static class RoomJsonMigrator
    {
        public static bool TryMigrate(string json, out string migrated, out string error)
        {
            migrated = null;
            error = null;

            JsonValue root;
            try
            {
                root = JsonReader.Parse(json);
            }
            catch (FormatException ex)
            {
                error = "房间 JSON 无法解析: " + ex.Message;
                return false;
            }
            if (root.Kind != JsonKind.Object)
            {
                error = "房间 JSON 的根必须是对象";
                return false;
            }

            var schema = root.Get("schema");
            if (schema == null || schema.Kind != JsonKind.String || schema.Text.Length == 0)
            {
                error = "房间 JSON 没有可读取的 schema 字段";
                return false;
            }
            if (string.Equals(schema.Text, SceneSchemas.RoomV2, StringComparison.Ordinal))
            {
                migrated = json;
                return true;
            }
            if (!string.Equals(schema.Text, SceneSchemas.RoomV1, StringComparison.Ordinal))
            {
                error = "不支持的房间 schema: " + schema.Text;
                return false;
            }

            if (!UpgradeV1(root, out error)) return false;
            migrated = root.ToJson(2);
            return true;
        }

        private static bool UpgradeV1(JsonValue root, out string error)
        {
            error = null;
            root.Set("schema", JsonValue.NewString(SceneSchemas.RoomV2));

            var legacy = root.Get("camera");
            if (legacy != null && legacy.Kind == JsonKind.Null)
            {
                root.Remove("camera");
                legacy = null;
            }
            var existing = root.Get("cameras");
            if (existing != null && existing.Kind == JsonKind.Null)
            {
                root.Remove("cameras");
                existing = null;
            }

            if (legacy != null && existing != null)
            {
                error = "房间 JSON 同时包含 camera 与 cameras";
                return false;
            }
            if (legacy != null)
            {
                if (legacy.Kind != JsonKind.Object)
                {
                    error = "camera 必须是对象";
                    return false;
                }
                root.Remove("camera");
                if (legacy.Get("primary") == null)
                    legacy.Set("primary", JsonValue.NewBool(true));
                var cameras = JsonValue.NewArray();
                cameras.Items.Add(legacy);
                root.Set("cameras", cameras);
            }

            var objects = root.Get("objects");
            if (objects != null && objects.Kind == JsonKind.Array)
            {
                foreach (var obj in objects.Items)
                {
                    if (obj.Kind != JsonKind.Object) continue;
                    var anchors = obj.Get("anchors");
                    if (anchors == null || anchors.Kind != JsonKind.Array) continue;
                    foreach (var anchor in anchors.Items)
                        if (anchor.Kind == JsonKind.Object) ConvertFacing(anchor, "object");
                }
            }

            var camerasValue = root.Get("cameras");
            if (camerasValue != null && camerasValue.Kind == JsonKind.Array)
            {
                foreach (var camera in camerasValue.Items)
                {
                    if (camera.Kind != JsonKind.Object) continue;
                    var approach = camera.Get("approach_anchor");
                    if (approach != null && approach.Kind == JsonKind.Object)
                        ConvertFacing(approach, "object");
                }
            }
            return true;
        }

        private static void ConvertFacing(JsonValue owner, string property)
        {
            var facing = owner.Get("facing");
            if (facing == null || facing.Kind != JsonKind.String) return;
            var explicitFacing = JsonValue.NewObject();
            explicitFacing.Set(property, JsonValue.NewString(facing.Text));
            owner.Set("facing", explicitFacing);
        }
    }

    internal enum JsonKind
    {
        Object,
        Array,
        String,
        Number,
        Bool,
        Null
    }

    internal sealed class JsonMember
    {
        public JsonMember(string key, JsonValue value)
        {
            Key = key;
            Value = value;
        }

        public string Key { get; private set; }
        public JsonValue Value { get; set; }
    }

    /// <summary>Minimal JSON tree used only by the room migrator (Core must stay serializer-free).</summary>
    internal sealed class JsonValue
    {
        private JsonValue(JsonKind kind, string text)
        {
            Kind = kind;
            Text = text;
        }

        public JsonKind Kind { get; private set; }
        /// <summary>String content, raw number text, or a literal.</summary>
        public string Text { get; private set; }
        public List<JsonMember> Members { get; private set; }
        public List<JsonValue> Items { get; private set; }

        public static JsonValue NewObject()
        {
            return new JsonValue(JsonKind.Object, null) { Members = new List<JsonMember>() };
        }

        public static JsonValue NewArray()
        {
            return new JsonValue(JsonKind.Array, null) { Items = new List<JsonValue>() };
        }

        public static JsonValue NewString(string value)
        {
            return new JsonValue(JsonKind.String, value ?? "");
        }

        public static JsonValue NewNumber(string raw)
        {
            return new JsonValue(JsonKind.Number, raw);
        }

        public static JsonValue NewBool(bool value)
        {
            return new JsonValue(JsonKind.Bool, value ? "true" : "false");
        }

        public static JsonValue NewNull()
        {
            return new JsonValue(JsonKind.Null, null);
        }

        public JsonValue Get(string key)
        {
            if (Kind != JsonKind.Object) return null;
            foreach (var member in Members)
                if (string.Equals(member.Key, key, StringComparison.Ordinal)) return member.Value;
            return null;
        }

        public void Set(string key, JsonValue value)
        {
            foreach (var member in Members)
            {
                if (!string.Equals(member.Key, key, StringComparison.Ordinal)) continue;
                member.Value = value;
                return;
            }
            Members.Add(new JsonMember(key, value));
        }

        public void Remove(string key)
        {
            for (int i = 0; i < Members.Count; i++)
            {
                if (!string.Equals(Members[i].Key, key, StringComparison.Ordinal)) continue;
                Members.RemoveAt(i);
                return;
            }
        }

        public string ToJson(int indent)
        {
            var builder = new StringBuilder();
            Write(builder, this, indent, 0);
            return builder.ToString();
        }

        private static void Write(StringBuilder builder, JsonValue value, int indent, int depth)
        {
            switch (value.Kind)
            {
                case JsonKind.Object:
                    WriteObject(builder, value, indent, depth);
                    break;
                case JsonKind.Array:
                    WriteArray(builder, value, indent, depth);
                    break;
                case JsonKind.String:
                    WriteString(builder, value.Text);
                    break;
                case JsonKind.Number:
                case JsonKind.Bool:
                    builder.Append(value.Text);
                    break;
                default:
                    builder.Append("null");
                    break;
            }
        }

        private static void WriteObject(StringBuilder builder, JsonValue value, int indent, int depth)
        {
            if (value.Members.Count == 0)
            {
                builder.Append("{}");
                return;
            }
            builder.Append('{');
            for (int i = 0; i < value.Members.Count; i++)
            {
                if (i > 0) builder.Append(',');
                NewLine(builder, indent, depth + 1);
                WriteString(builder, value.Members[i].Key);
                builder.Append(indent > 0 ? ": " : ":");
                Write(builder, value.Members[i].Value, indent, depth + 1);
            }
            NewLine(builder, indent, depth);
            builder.Append('}');
        }

        private static void WriteArray(StringBuilder builder, JsonValue value, int indent, int depth)
        {
            if (value.Items.Count == 0)
            {
                builder.Append("[]");
                return;
            }
            builder.Append('[');
            for (int i = 0; i < value.Items.Count; i++)
            {
                if (i > 0) builder.Append(',');
                NewLine(builder, indent, depth + 1);
                Write(builder, value.Items[i], indent, depth + 1);
            }
            NewLine(builder, indent, depth);
            builder.Append(']');
        }

        private static void NewLine(StringBuilder builder, int indent, int depth)
        {
            if (indent <= 0) return;
            builder.Append('\n');
            builder.Append(' ', indent * depth);
        }

        private static void WriteString(StringBuilder builder, string value)
        {
            builder.Append('"');
            foreach (char c in value)
            {
                switch (c)
                {
                    case '"': builder.Append("\\\""); break;
                    case '\\': builder.Append("\\\\"); break;
                    case '\b': builder.Append("\\b"); break;
                    case '\f': builder.Append("\\f"); break;
                    case '\n': builder.Append("\\n"); break;
                    case '\r': builder.Append("\\r"); break;
                    case '\t': builder.Append("\\t"); break;
                    default:
                        if (c < 0x20)
                            builder.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else
                            builder.Append(c);
                        break;
                }
            }
            builder.Append('"');
        }
    }

    internal sealed class JsonReader
    {
        private readonly string _text;
        private int _index;

        private JsonReader(string text)
        {
            _text = text;
        }

        public static JsonValue Parse(string text)
        {
            if (text == null) throw new FormatException("内容为空");
            var reader = new JsonReader(text);
            reader.SkipWhitespace();
            var value = reader.ReadValue();
            reader.SkipWhitespace();
            if (reader._index != text.Length) reader.Fail("根值之后还有内容");
            return value;
        }

        private JsonValue ReadValue()
        {
            if (_index >= _text.Length) Fail("意外的结尾");
            char c = _text[_index];
            switch (c)
            {
                case '{': return ReadObject();
                case '[': return ReadArray();
                case '"': return JsonValue.NewString(ReadString());
                case 't': Expect("true"); return JsonValue.NewBool(true);
                case 'f': Expect("false"); return JsonValue.NewBool(false);
                case 'n': Expect("null"); return JsonValue.NewNull();
                default:
                    if (c == '-' || (c >= '0' && c <= '9')) return JsonValue.NewNumber(ReadNumber());
                    Fail("无法识别的值");
                    return null;
            }
        }

        private JsonValue ReadObject()
        {
            var value = JsonValue.NewObject();
            _index++;
            SkipWhitespace();
            if (Peek('}')) { _index++; return value; }

            while (true)
            {
                SkipWhitespace();
                if (!Peek('"')) Fail("对象的键必须是字符串");
                var key = ReadString();
                SkipWhitespace();
                if (!Peek(':')) Fail("缺少冒号");
                _index++;
                SkipWhitespace();
                value.Members.Add(new JsonMember(key, ReadValue()));
                SkipWhitespace();
                if (Peek(',')) { _index++; continue; }
                if (Peek('}')) { _index++; return value; }
                Fail("对象缺少逗号或右花括号");
            }
        }

        private JsonValue ReadArray()
        {
            var value = JsonValue.NewArray();
            _index++;
            SkipWhitespace();
            if (Peek(']')) { _index++; return value; }

            while (true)
            {
                SkipWhitespace();
                value.Items.Add(ReadValue());
                SkipWhitespace();
                if (Peek(',')) { _index++; continue; }
                if (Peek(']')) { _index++; return value; }
                Fail("数组缺少逗号或右方括号");
            }
        }

        private string ReadString()
        {
            _index++;
            var builder = new StringBuilder();
            while (_index < _text.Length)
            {
                char c = _text[_index++];
                if (c == '"') return builder.ToString();
                if (c < 0x20) Fail("字符串里有未转义的控制字符");
                if (c != '\\')
                {
                    builder.Append(c);
                    continue;
                }
                if (_index >= _text.Length) Fail("字符串转义不完整");
                char escaped = _text[_index++];
                switch (escaped)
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
                        if (_index + 4 > _text.Length) Fail("\\u 转义不完整");
                        int code;
                        if (!int.TryParse(_text.Substring(_index, 4), NumberStyles.HexNumber,
                                CultureInfo.InvariantCulture, out code))
                            Fail("\\u 转义不是四位十六进制");
                        builder.Append((char)code);
                        _index += 4;
                        break;
                    default:
                        Fail("未知的字符串转义");
                        break;
                }
            }
            Fail("字符串没有结束引号");
            return null;
        }

        private string ReadNumber()
        {
            int start = _index;
            if (Peek('-')) _index++;

            if (Peek('0')) _index++;
            else
            {
                if (_index >= _text.Length || _text[_index] < '1' || _text[_index] > '9') Fail("数字格式不合法");
                while (_index < _text.Length && _text[_index] >= '0' && _text[_index] <= '9') _index++;
            }

            if (Peek('.'))
            {
                _index++;
                if (_index >= _text.Length || _text[_index] < '0' || _text[_index] > '9') Fail("小数部分不合法");
                while (_index < _text.Length && _text[_index] >= '0' && _text[_index] <= '9') _index++;
            }

            if (Peek('e') || Peek('E'))
            {
                _index++;
                if (Peek('+') || Peek('-')) _index++;
                if (_index >= _text.Length || _text[_index] < '0' || _text[_index] > '9') Fail("指数部分不合法");
                while (_index < _text.Length && _text[_index] >= '0' && _text[_index] <= '9') _index++;
            }

            return _text.Substring(start, _index - start);
        }

        private void Expect(string literal)
        {
            if (_index + literal.Length > _text.Length
                || string.CompareOrdinal(_text, _index, literal, 0, literal.Length) != 0)
                Fail("无法识别的字面量");
            _index += literal.Length;
        }

        private bool Peek(char c)
        {
            return _index < _text.Length && _text[_index] == c;
        }

        private void SkipWhitespace()
        {
            while (_index < _text.Length)
            {
                char c = _text[_index];
                if (c != ' ' && c != '\t' && c != '\r' && c != '\n') return;
                _index++;
            }
        }

        private void Fail(string message)
        {
            throw new FormatException(message + "（位置 " + _index + "）");
        }
    }
}
