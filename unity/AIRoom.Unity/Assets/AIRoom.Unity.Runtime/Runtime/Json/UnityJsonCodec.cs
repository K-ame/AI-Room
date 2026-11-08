using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text;
using AIRoom.Packaging;

namespace AIRoom.Unity
{
    /// <summary>
    /// IJsonCodec for Unity. The host emits snake_case and ISO-8601 dates (docs/spec/json-conventions.md);
    /// this codec maps those onto the AIRoom.Core/Packaging DTO properties without external JSON packages.
    /// </summary>
    public sealed class UnityJsonCodec : IJsonCodec
    {
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

        public string Serialize(object value)
        {
            var builder = new StringBuilder(256);
            WriteValue(builder, value, 0);
            return builder.ToString();
        }

        public T Deserialize<T>(string json)
        {
            JsonValue value = JsonParser.Parse(json);
            object result = ConvertValue(value, typeof(T), 0);
            return result == null ? default(T) : (T)result;
        }

        private object ConvertValue(JsonValue value, Type type, int depth)
        {
            if (depth > 64) throw new AirJsonException("object graph is nested too deeply");
            if (value == null) return null;

            Type nullable = Nullable.GetUnderlyingType(type);
            if (nullable != null)
            {
                if (value.Kind == JsonKind.Null) return null;
                return ConvertValue(value, nullable, depth + 1);
            }

            if (type == typeof(string)) return value.Kind == JsonKind.Null ? null : value.AsString();
            if (value.Kind == JsonKind.Null)
                return type.IsValueType ? Activator.CreateInstance(type) : null;

            if (type == typeof(bool)) return value.AsBoolean();
            if (type == typeof(int)) return checked((int)value.AsLong());
            if (type == typeof(long)) return value.AsLong();
            if (type == typeof(short)) return checked((short)value.AsLong());
            if (type == typeof(byte)) return checked((byte)value.AsLong());
            if (type == typeof(float)) return (float)value.AsDouble();
            if (type == typeof(double)) return value.AsDouble();
            if (type == typeof(decimal)) return (decimal)value.AsDouble();
            if (type == typeof(DateTime)) return ParseDateTime(value.AsString());
            if (type == typeof(DateTimeOffset)) return DateTimeOffset.Parse(value.AsString(), Invariant, DateTimeStyles.RoundtripKind);
            if (type.IsEnum)
            {
                if (value.Kind == JsonKind.String) return Enum.Parse(type, value.String, true);
                return Enum.ToObject(type, value.AsLong());
            }
            if (type == typeof(object)) return ConvertUntyped(value);
            if (type.IsArray)
            {
                Type element = type.GetElementType();
                if (value.Kind != JsonKind.Array) throw new AirJsonException("expected an array for " + type.Name);
                Array array = Array.CreateInstance(element, value.Array.Count);
                for (int i = 0; i < value.Array.Count; i++)
                    array.SetValue(ConvertValue(value.Array[i], element, depth + 1), i);
                return array;
            }
            if (type.IsGenericType)
            {
                Type definition = type.GetGenericTypeDefinition();
                if (definition == typeof(List<>) || definition == typeof(IList<>) ||
                    definition == typeof(ICollection<>) || definition == typeof(IEnumerable<>) ||
                    definition == typeof(IReadOnlyList<>) || definition == typeof(IReadOnlyCollection<>))
                {
                    Type element = type.GetGenericArguments()[0];
                    if (value.Kind != JsonKind.Array) throw new AirJsonException("expected an array for " + type.Name);
                    var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(element));
                    for (int i = 0; i < value.Array.Count; i++)
                        list.Add(ConvertValue(value.Array[i], element, depth + 1));
                    return list;
                }
                if (definition == typeof(Dictionary<,>))
                {
                    Type[] arguments = type.GetGenericArguments();
                    if (arguments[0] != typeof(string))
                        throw new AirJsonException("only string dictionary keys are supported");
                    if (value.Kind != JsonKind.Object) throw new AirJsonException("expected an object for " + type.Name);
                    var dictionary = (IDictionary)Activator.CreateInstance(type);
                    foreach (var pair in value.Object)
                        dictionary[pair.Key] = ConvertValue(pair.Value, arguments[1], depth + 1);
                    return dictionary;
                }
            }

            if (value.Kind != JsonKind.Object) throw new AirJsonException("expected an object for " + type.Name);
            object instance = Activator.CreateInstance(type);
            var properties = type.GetProperties(BindingFlags.Public | BindingFlags.Instance);
            foreach (var property in properties)
            {
                if (!property.CanWrite || property.GetIndexParameters().Length != 0) continue;
                JsonValue member;
                if (!TryGetMember(value.Object, property.Name, out member)) continue;
                property.SetValue(instance, ConvertValue(member, property.PropertyType, depth + 1), null);
            }

            var fields = type.GetFields(BindingFlags.Public | BindingFlags.Instance);
            foreach (var field in fields)
            {
                JsonValue member;
                if (!TryGetMember(value.Object, field.Name, out member)) continue;
                field.SetValue(instance, ConvertValue(member, field.FieldType, depth + 1));
            }
            return instance;
        }

        private static bool TryGetMember(Dictionary<string, JsonValue> members, string propertyName, out JsonValue value)
        {
            string snake = ToSnakeCase(propertyName);
            if (members.TryGetValue(snake, out value)) return true;
            if (members.TryGetValue(propertyName, out value)) return true;

            // Accept slightly different separators (e.g. "lookAt" or "look-at") without weakening safety.
            string normalized = Normalize(propertyName);
            foreach (var pair in members)
                if (Normalize(pair.Key) == normalized)
                {
                    value = pair.Value;
                    return true;
                }
            value = null;
            return false;
        }

        private static string Normalize(string name)
        {
            var builder = new StringBuilder(name.Length);
            foreach (char c in name)
                if (c != '_' && c != '-') builder.Append(char.ToLowerInvariant(c));
            return builder.ToString();
        }

        internal static string ToSnakeCase(string name)
        {
            if (string.IsNullOrEmpty(name)) return name;
            var builder = new StringBuilder(name.Length + 8);
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                if (char.IsUpper(c) && i > 0)
                {
                    char previous = name[i - 1];
                    bool nextIsLower = i + 1 < name.Length && char.IsLower(name[i + 1]);
                    if (char.IsLower(previous) || char.IsDigit(previous) || nextIsLower) builder.Append('_');
                }
                builder.Append(char.ToLowerInvariant(c));
            }
            return builder.ToString();
        }

        private static DateTime ParseDateTime(string text)
        {
            if (string.IsNullOrEmpty(text)) return default(DateTime);
            return DateTime.Parse(text, Invariant, DateTimeStyles.RoundtripKind);
        }

        private static object ConvertUntyped(JsonValue value)
        {
            switch (value.Kind)
            {
                case JsonKind.Null: return null;
                case JsonKind.String: return value.String;
                case JsonKind.Boolean: return value.Boolean;
                case JsonKind.Number:
                    long integer;
                    if (value.RawNumber.IndexOf('.') < 0 && value.RawNumber.IndexOf('e') < 0 &&
                        value.RawNumber.IndexOf('E') < 0 && long.TryParse(value.RawNumber, NumberStyles.Integer, Invariant, out integer))
                        return integer;
                    return value.AsDouble();
                default: return value;
            }
        }

        // ---- serialization -------------------------------------------------

        private void WriteValue(StringBuilder builder, object value, int depth)
        {
            if (depth > 64) throw new AirJsonException("object graph is nested too deeply");
            if (value == null) { builder.Append("null"); return; }
            Type type = value.GetType();
            if (type == typeof(string)) { WriteString(builder, (string)value); return; }
            if (type == typeof(bool)) { builder.Append((bool)value ? "true" : "false"); return; }
            if (type == typeof(float)) { builder.Append(((float)value).ToString("R", Invariant)); return; }
            if (type == typeof(double)) { builder.Append(((double)value).ToString("R", Invariant)); return; }
            if (type == typeof(decimal)) { builder.Append(((decimal)value).ToString(Invariant)); return; }
            if (type == typeof(DateTime)) { WriteString(builder, ((DateTime)value).ToString("o", Invariant)); return; }
            if (type == typeof(DateTimeOffset)) { WriteString(builder, ((DateTimeOffset)value).ToString("o", Invariant)); return; }
            if (type.IsEnum) { WriteString(builder, value.ToString()); return; }
            if (value is int || value is long || value is short || value is byte || value is uint || value is ulong)
            {
                builder.Append(Convert.ToString(value, Invariant));
                return;
            }
            if (value is IDictionary)
            {
                builder.Append('{');
                bool first = true;
                foreach (DictionaryEntry pair in (IDictionary)value)
                {
                    if (!first) builder.Append(',');
                    first = false;
                    WriteString(builder, Convert.ToString(pair.Key, Invariant));
                    builder.Append(':');
                    WriteValue(builder, pair.Value, depth + 1);
                }
                builder.Append('}');
                return;
            }
            if (value is IEnumerable)
            {
                builder.Append('[');
                bool first = true;
                foreach (object item in (IEnumerable)value)
                {
                    if (!first) builder.Append(',');
                    first = false;
                    WriteValue(builder, item, depth + 1);
                }
                builder.Append(']');
                return;
            }

            builder.Append('{');
            bool wrote = false;
            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (!property.CanRead || property.GetIndexParameters().Length != 0) continue;
                object member = property.GetValue(value, null);
                if (member == null) continue;
                if (wrote) builder.Append(',');
                wrote = true;
                WriteString(builder, ToSnakeCase(property.Name));
                builder.Append(':');
                WriteValue(builder, member, depth + 1);
            }
            builder.Append('}');
        }

        private static void WriteString(StringBuilder builder, string text)
        {
            builder.Append('"');
            if (text != null)
            {
                foreach (char c in text)
                {
                    switch (c)
                    {
                        case '"': builder.Append("\\\""); break;
                        case '\\': builder.Append("\\\\"); break;
                        case '\n': builder.Append("\\n"); break;
                        case '\r': builder.Append("\\r"); break;
                        case '\t': builder.Append("\\t"); break;
                        default:
                            if (c < 0x20) builder.Append("\\u").Append(((int)c).ToString("x4", Invariant));
                            else builder.Append(c);
                            break;
                    }
                }
            }
            builder.Append('"');
        }
    }
}
