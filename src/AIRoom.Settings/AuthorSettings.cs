using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;

namespace AIRoom.Settings
{
    /// <summary>The author declaration file (settings.md section 7). Pure data: no scripts, paths or URLs.</summary>
    public sealed class AuthorSettingsDocument
    {
        public const string SchemaId = "airoom.settings/0.1";

        public string Schema { get; set; } = SchemaId;
        public List<AuthorFeature> Features { get; set; } = new List<AuthorFeature>();
        public List<AuthorSetting> Settings { get; set; } = new List<AuthorSetting>();

        /// <summary>Human-readable warnings, kept for the shell's existing detail panel.</summary>
        public List<string> Warnings { get; set; } = new List<string>();

        public int VisibleCount
        {
            get { return Features.Count + Settings.Count; }
        }
    }

    public sealed class AuthorFeature
    {
        public string Id { get; set; }
        public string Label { get; set; }
        public string Description { get; set; }
        public bool Default { get; set; }
        public string Binding { get; set; }
        public List<string> Requires { get; set; } = new List<string>();
        public string Group { get; set; }
        public int Order { get; set; }

        /// <summary>Alias kept for the shell's row builder; the stored value is the same boolean.</summary>
        public bool DefaultValue { get { return Default; } }
    }

    public sealed class AuthorSetting
    {
        public string Id { get; set; }
        public string Label { get; set; }
        public string Description { get; set; }
        public string Type { get; set; }
        public JsonNode Default { get; set; }
        public string Binding { get; set; }
        public List<string> Requires { get; set; } = new List<string>();
        public string Group { get; set; }
        public int Order { get; set; }

        // Type-specific fields (null when not applicable).
        public List<AuthorChoice> Choices { get; set; } = new List<AuthorChoice>();
        public double? Min { get; set; }
        public double? Max { get; set; }
        public double? Step { get; set; }
        public string Unit { get; set; }

        public bool DefaultBool
        {
            get { return Default != null && Default.GetValueKind() == System.Text.Json.JsonValueKind.True; }
        }

        public string DefaultString
        {
            get
            {
                if (Default == null || Default.GetValueKind() != System.Text.Json.JsonValueKind.String) return null;
                return Default.GetValue<string>();
            }
        }

        public double DefaultNumber
        {
            get
            {
                if (Default == null || Default.GetValueKind() != System.Text.Json.JsonValueKind.Number) return 0;
                return Default.GetValue<double>();
            }
        }
    }

    public sealed class AuthorChoice
    {
        public string Id { get; set; }
        public string Label { get; set; }

        public override string ToString()
        {
            return Label ?? Id ?? string.Empty;
        }
    }
}
