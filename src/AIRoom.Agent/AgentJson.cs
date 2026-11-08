using System;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace AIRoom.Agent
{
    /// <summary>JSON conventions shared with the rest of AIRoom (docs/spec/json-conventions.md).</summary>
    public static class AgentJson
    {
        public static readonly JsonSerializerOptions Compact = Create(false);
        public static readonly JsonSerializerOptions Indented = Create(true);

        private static JsonSerializerOptions Create(bool indented)
        {
            return new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
                PropertyNameCaseInsensitive = true,
                DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                WriteIndented = indented
            };
        }

        public static JsonObject ParseObject(string text, string what)
        {
            if (text == null) throw new AgentException(what + " is empty");
            JsonNode node;
            try
            {
                node = JsonNode.Parse(text);
            }
            catch (JsonException ex)
            {
                throw new AgentException(what + " is not valid JSON: " + ex.Message);
            }

            var obj = node as JsonObject;
            if (obj == null) throw new AgentException(what + " is not a JSON object");
            return obj;
        }

        public static string String(JsonNode node)
        {
            if (node is JsonValue value && value.TryGetValue(out string text)) return text;
            return null;
        }

        public static long? Long(JsonNode node)
        {
            if (node is JsonValue value)
            {
                long l;
                if (value.TryGetValue(out l)) return l;
                int i;
                if (value.TryGetValue(out i)) return i;
                double d;
                if (value.TryGetValue(out d)) return (long)d;
                decimal m;
                if (value.TryGetValue(out m)) return (long)m;
            }
            return null;
        }

        public static int? Int(JsonNode node)
        {
            long? value = Long(node);
            if (!value.HasValue) return null;
            if (value.Value < int.MinValue) return int.MinValue;
            if (value.Value > int.MaxValue) return int.MaxValue;
            return (int)value.Value;
        }

        public static bool? Bool(JsonNode node)
        {
            if (node is JsonValue value && value.TryGetValue(out bool b)) return b;
            return null;
        }

        public static JsonObject Object(JsonNode node)
        {
            return node as JsonObject;
        }

        public static JsonArray Array(JsonNode node)
        {
            return node as JsonArray;
        }

        public static string Short(string text, int limit = 400)
        {
            if (text == null) return "";
            return text.Length <= limit ? text : text.Substring(0, limit) + "...";
        }
    }

    public sealed class AgentException : Exception
    {
        public AgentException(string message) : base(message)
        {
        }
    }
}
