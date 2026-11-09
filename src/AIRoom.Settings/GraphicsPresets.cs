using System;

namespace AIRoom.Settings
{
    /// <summary>
    /// Advanced runtime graphics values for the four quality presets (settings.md section 6.1).
    /// The Unity player carries the same table because it cannot reference this assembly; keep both
    /// copies and the spec table in sync.
    /// </summary>
    public static class GraphicsPresets
    {
        /// <summary>Stored in <c>quality</c> after an advanced value is changed by hand.</summary>
        public const string Custom = "custom";

        public static readonly string[] Names = { "low", "medium", "high", "ultra" };

        public static bool IsPreset(string quality)
        {
            return quality != null && Array.IndexOf(Names, quality) >= 0;
        }

        /// <summary>True when the six advanced values equal the preset's table.</summary>
        public static bool Matches(RuntimeSettings settings, string preset)
        {
            if (settings == null || !IsPreset(preset)) return false;
            var probe = new RuntimeSettings();
            Apply(probe, preset);
            return settings.RenderScale == probe.RenderScale
                   && settings.Msaa == probe.Msaa
                   && settings.PostAa == probe.PostAa
                   && settings.TextureQuality == probe.TextureQuality
                   && settings.AnisotropicFiltering == probe.AnisotropicFiltering
                   && settings.Shadows == probe.Shadows;
        }

        /// <summary>
        /// Writes the preset's advanced values. The caller stores the preset name (or Custom) in
        /// <see cref="RuntimeSettings.Quality"/> separately; an unknown preset leaves the values alone.
        /// </summary>
        public static void Apply(RuntimeSettings settings, string preset)
        {
            if (settings == null || !IsPreset(preset)) return;

            switch (preset)
            {
                case "low":
                    settings.RenderScale = 75;
                    settings.Msaa = 0;
                    settings.PostAa = "off";
                    settings.TextureQuality = "quarter";
                    settings.AnisotropicFiltering = 1;
                    settings.Shadows = "off";
                    break;
                case "medium":
                    settings.RenderScale = 100;
                    settings.Msaa = 2;
                    settings.PostAa = "fxaa";
                    settings.TextureQuality = "half";
                    settings.AnisotropicFiltering = 2;
                    settings.Shadows = "low";
                    break;
                case "ultra":
                    settings.RenderScale = 100;
                    settings.Msaa = 8;
                    settings.PostAa = "smaa";
                    settings.TextureQuality = "full";
                    settings.AnisotropicFiltering = 16;
                    settings.Shadows = "high";
                    break;
                default: // "high" is the default state of RuntimeSettings.
                    settings.RenderScale = 100;
                    settings.Msaa = 4;
                    settings.PostAa = "smaa";
                    settings.TextureQuality = "full";
                    settings.AnisotropicFiltering = 4;
                    settings.Shadows = "medium";
                    break;
            }
        }
    }
}
