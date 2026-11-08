using System.Text.Json;
using AIRoom.Packaging;

namespace AIRoom.Host
{
    /// <summary>IJsonCodec backed by System.Text.Json with the project-wide options (docs/spec/json-conventions.md).</summary>
    public sealed class SystemTextJsonCodec : IJsonCodec
    {
        private readonly JsonSerializerOptions _options;

        public SystemTextJsonCodec() : this(AirJson.Compact)
        {
        }

        public SystemTextJsonCodec(JsonSerializerOptions options)
        {
            _options = options;
        }

        public string Serialize(object value)
        {
            return JsonSerializer.Serialize(value, value == null ? typeof(object) : value.GetType(), _options);
        }

        public T Deserialize<T>(string json)
        {
            return JsonSerializer.Deserialize<T>(json, _options);
        }
    }
}
