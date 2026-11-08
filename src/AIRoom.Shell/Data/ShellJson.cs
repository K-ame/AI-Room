using System;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using AIRoom.Packaging;

namespace AIRoom.Shell.Data
{
    /// <summary>The shell uses the same JSON conventions as the rest of AIRoom (json-conventions.md).</summary>
    public static class ShellJson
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
                WriteIndented = indented,
                // Deterministic across Windows and Linux; the sample files use LF.
                NewLine = "\n"
            };
        }

        public static T Read<T>(string path)
        {
            return JsonSerializer.Deserialize<T>(System.IO.File.ReadAllText(path), Compact);
        }

        public static string Write(object value, bool indented = true)
        {
            return JsonSerializer.Serialize(value, value == null ? typeof(object) : value.GetType(),
                indented ? Indented : Compact);
        }
    }

    public sealed class ShellJsonCodec : IJsonCodec
    {
        public string Serialize(object value)
        {
            return JsonSerializer.Serialize(value, value == null ? typeof(object) : value.GetType(), ShellJson.Compact);
        }

        public T Deserialize<T>(string json)
        {
            return JsonSerializer.Deserialize<T>(json, ShellJson.Compact);
        }
    }
}
