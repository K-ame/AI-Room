using System.Collections.Generic;

namespace AIRoom.Unity
{
    internal enum JsonKind
    {
        Object,
        Array,
        String,
        Number,
        Boolean,
        Null
    }

    /// <summary>Minimal JSON tree used by the Unity side; no dependency on System.Text.Json or Newtonsoft.</summary>
    internal sealed class JsonValue
    {
        public JsonKind Kind;
        public Dictionary<string, JsonValue> Object;
        public List<JsonValue> Array;
        public string String;
        public string RawNumber;
        public bool Boolean;

        public static readonly JsonValue Null = new JsonValue { Kind = JsonKind.Null };

        public double AsDouble()
        {
            double value;
            if (Kind != JsonKind.Number || !double.TryParse(RawNumber,
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out value))
                throw new AirJsonException("expected a number");
            return value;
        }

        public long AsLong()
        {
            long value;
            if (Kind != JsonKind.Number || !long.TryParse(RawNumber,
                    System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out value))
                throw new AirJsonException("expected an integer");
            return value;
        }

        public string AsString()
        {
            if (Kind == JsonKind.Null) return null;
            if (Kind != JsonKind.String) throw new AirJsonException("expected a string");
            return String;
        }

        public bool AsBoolean()
        {
            if (Kind != JsonKind.Boolean) throw new AirJsonException("expected a boolean");
            return Boolean;
        }
    }

    public sealed class AirJsonException : System.Exception
    {
        public AirJsonException(string message) : base(message)
        {
        }

        public AirJsonException(string message, System.Exception inner) : base(message, inner)
        {
        }
    }
}
