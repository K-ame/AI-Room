using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;

namespace AIRoom.Settings
{
    public static class BindingTypes
    {
        public const string Toggle = "toggle";
        public const string Choice = "choice";
        public const string Number = "number";
    }

    public sealed class BindingDefinition
    {
        public string Id { get; set; }
        public string Type { get; set; }
        /// <summary>Allowed ids for a choice binding; null for other types.</summary>
        public string[] Choices { get; set; }
        /// <summary>Allowed range for a number binding; null means unbounded.</summary>
        public double? Min { get; set; }
        public double? Max { get; set; }
        /// <summary>Value used when the author does not declare this binding.</summary>
        public JsonNode Fallback { get; set; }

        public bool IsNumber { get { return string.Equals(Type, BindingTypes.Number, StringComparison.Ordinal); } }
        public bool IsChoice { get { return string.Equals(Type, BindingTypes.Choice, StringComparison.Ordinal); } }
        public bool IsToggle { get { return string.Equals(Type, BindingTypes.Toggle, StringComparison.Ordinal); } }
    }

    /// <summary>
    /// The closed binding whitelist from settings.md section 7.4. Adding a binding requires changing the spec.
    /// </summary>
    public static class BindingCatalog
    {
        private static readonly BindingDefinition[] Definitions =
        {
            Toggle("camera.auto_director", true),
            Toggle("camera.user_switch", true),
            Toggle("audio.ambient.enabled", true),
            Number("audio.ambient.volume", 0, 1, 1.0),
            Toggle("audio.effects.enabled", true),
            Number("audio.effects.volume", 0, 1, 1.0),
            Toggle("ui.hints", true),
            Choice("ui.hint_style", new[] { "minimal", "detailed" }, "minimal"),
            Toggle("observer.visible", true)
        };

        public static IReadOnlyList<BindingDefinition> All { get { return Definitions; } }

        public static BindingDefinition Find(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            foreach (var definition in Definitions)
                if (string.Equals(definition.Id, id, StringComparison.Ordinal)) return definition;
            return null;
        }

        private static BindingDefinition Toggle(string id, bool fallback)
        {
            return new BindingDefinition
            {
                Id = id,
                Type = BindingTypes.Toggle,
                Fallback = JsonValue.Create(fallback)
            };
        }

        private static BindingDefinition Choice(string id, string[] choices, string fallback)
        {
            return new BindingDefinition
            {
                Id = id,
                Type = BindingTypes.Choice,
                Choices = choices,
                Fallback = JsonValue.Create(fallback)
            };
        }

        private static BindingDefinition Number(string id, double min, double max, double fallback)
        {
            return new BindingDefinition
            {
                Id = id,
                Type = BindingTypes.Number,
                Min = min,
                Max = max,
                Fallback = JsonValue.Create(fallback)
            };
        }
    }
}
