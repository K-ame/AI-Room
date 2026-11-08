using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using AIRoom.Packaging;

namespace AIRoom.Edit
{
    /// <summary>
    /// The same JSON shape as the project files (docs/spec/json-conventions.md). Kept local because the
    /// shell's copy lives in a Windows-only assembly; the options object is the contract, not the type.
    /// </summary>
    internal static class EditJson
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
    }

    /// <summary>The packaging layer's codec, wired to the same conventions as the project files.</summary>
    internal sealed class EditJsonCodec : IJsonCodec
    {
        public string Serialize(object value)
        {
            return JsonSerializer.Serialize(value, value == null ? typeof(object) : value.GetType(), EditJson.Compact);
        }

        public T Deserialize<T>(string json)
        {
            return JsonSerializer.Deserialize<T>(json, EditJson.Compact);
        }
    }
}
