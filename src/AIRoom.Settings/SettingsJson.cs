using System;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AIRoom.Settings
{
    /// <summary>JSON conventions shared with the rest of AIRoom: snake_case keys, UTF-8 text kept readable.</summary>
    public static class SettingsJson
    {
        public static readonly JsonSerializerOptions Compact = Create(false);
        public static readonly JsonSerializerOptions Indented = Create(true);

        private static JsonSerializerOptions Create(bool indented)
        {
            return new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
                PropertyNameCaseInsensitive = true,
                DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                WriteIndented = indented
            };
        }

        public static JsonNode Parse(string json)
        {
            return JsonNode.Parse(json, null, new JsonDocumentOptions
            {
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow
            });
        }

        public static string Write(JsonNode node, bool indented = true)
        {
            return node == null ? "null" : node.ToJsonString(indented ? Indented : Compact);
        }

        public static JsonObject ObjectOrNull(JsonNode node)
        {
            return node as JsonObject;
        }

        public static string StringOrNull(JsonNode node)
        {
            if (node == null) return null;
            try { return node.GetValue<string>(); }
            catch (Exception) { return null; }
        }

        public static bool TryGetBool(JsonNode node, out bool value)
        {
            value = false;
            if (node == null) return false;
            JsonValueKind kind = node.GetValueKind();
            if (kind != JsonValueKind.True && kind != JsonValueKind.False) return false;
            value = node.GetValue<bool>();
            return true;
        }

        public static bool TryGetDouble(JsonNode node, out double value)
        {
            value = 0;
            if (node == null || node.GetValueKind() != JsonValueKind.Number) return false;
            return node.AsValue().TryGetValue(out value);
        }

        /// <summary>True when the value is a JSON string that matches one of the allowed ids.</summary>
        public static bool TryGetChoice(JsonNode node, string[] allowed, out string value)
        {
            value = StringOrNull(node);
            if (value == null || allowed == null) return false;
            foreach (string candidate in allowed)
                if (string.Equals(candidate, value, StringComparison.Ordinal)) return true;
            value = null;
            return false;
        }
    }
}
