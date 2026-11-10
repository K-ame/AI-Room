using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace AIRoom.Settings
{
    /// <summary>
    /// Settings changed inside the out-of-process Unity player (settings.md section 3.1). The player
    /// cannot rewrite settings.json itself: unknown keys must survive (R-SET-2) and the file is owned
    /// by the shell. So it drops this small change set next to the app settings file, and the shell
    /// merges it through <see cref="AppSettingsStore"/> when playback ends (or at the next start, if
    /// the player exited without the shell noticing).
    /// </summary>
    public sealed class PendingSettings
    {
        public const string SchemaId = "airoom.pending-settings/0.1";

        public string Schema { get; set; } = SchemaId;

        /// <summary>Room whose author-setting overrides follow; null means "no room changes".</summary>
        public string RoomId { get; set; }

        public PendingCommonSettings Common { get; set; }

        public PendingRuntimeSettings Runtime { get; set; }

        /// <summary>Binding id to value. An empty object removes the room's overrides.</summary>
        public Dictionary<string, JsonNode> Room { get; set; }
    }

    public sealed class PendingCommonSettings
    {
        public string Language { get; set; }
        public bool? ReduceMotion { get; set; }
    }

    public sealed class PendingRuntimeSettings
    {
        public string DisplayMode { get; set; }
        public string Quality { get; set; }

        // SnakeCaseLower would map VSync to v_sync; the player and settings.json both use "vsync".
        [JsonPropertyName("vsync")]
        public bool? VSync { get; set; }
        public int? FpsCap { get; set; }
        public bool? PauseOnFocusLoss { get; set; }
        public bool? CameraNavigation { get; set; }
        public double? MasterVolume { get; set; }
        public bool? Muted { get; set; }
        public int? RenderScale { get; set; }
        public int? Msaa { get; set; }
        public string PostAa { get; set; }
        public string TextureQuality { get; set; }
        public int? AnisotropicFiltering { get; set; }
        public string Shadows { get; set; }
    }

    /// <summary>
    /// Reads, applies and removes the player change set. Merging goes through the same normalization
    /// as settings.json, so a malformed player value falls back instead of poisoning the app settings.
    /// </summary>
    public static class PendingSettingsStore
    {
        private static readonly string[] Languages = { "en", "zh-CN", "ja", "zh-TW", "ko" };

        /// <summary>The player writes next to settings.json: {data}/state/runtime-pending.json.</summary>
        public static string PathFor(string settingsFilePath)
        {
            if (string.IsNullOrEmpty(settingsFilePath)) return null;
            string directory = Path.GetDirectoryName(Path.GetFullPath(settingsFilePath));
            return Path.Combine(directory ?? string.Empty, "state", "runtime-pending.json");
        }

        /// <summary>Returns null when the file is missing or unreadable; never throws.</summary>
        public static PendingSettings Load(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
            try
            {
                PendingSettings pending = JsonSerializer.Deserialize<PendingSettings>(
                    File.ReadAllText(path), SettingsJson.Indented);
                if (pending == null) return null;
                if (!string.Equals(pending.Schema, PendingSettings.SchemaId, StringComparison.Ordinal)) return null;
                return pending;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// Merges the change set into <paramref name="settings"/> (mutating it) and normalizes. Returns
        /// false when the file carried nothing applicable.
        /// </summary>
        public static bool Apply(AppSettings settings, PendingSettings pending)
        {
            if (settings == null || pending == null) return false;
            settings.Normalize();
            bool changed = false;

            if (pending.Common != null)
            {
                // The player writes "system" when the user follows the OS language again (null here).
                if (string.Equals(pending.Common.Language, "system", StringComparison.Ordinal))
                {
                    if (settings.Common.Language != null) changed = true;
                    settings.Common.Language = null;
                }
                else if (!string.IsNullOrEmpty(pending.Common.Language) &&
                         Array.IndexOf(Languages, pending.Common.Language) >= 0 &&
                         !string.Equals(settings.Common.Language, pending.Common.Language, StringComparison.Ordinal))
                {
                    settings.Common.Language = pending.Common.Language;
                    changed = true;
                }
                if (pending.Common.ReduceMotion.HasValue)
                {
                    settings.Common.ReduceMotion = pending.Common.ReduceMotion.Value;
                    changed = true;
                }
            }

            if (pending.Runtime != null)
            {
                PendingRuntimeSettings runtime = pending.Runtime;
                if (!string.IsNullOrEmpty(runtime.DisplayMode))
                    settings.Runtime.DisplayMode = runtime.DisplayMode;
                if (!string.IsNullOrEmpty(runtime.Quality))
                    settings.Runtime.Quality = runtime.Quality;
                if (runtime.VSync.HasValue) settings.Runtime.VSync = runtime.VSync.Value;
                if (runtime.FpsCap.HasValue) settings.Runtime.FpsCap = runtime.FpsCap.Value;
                if (runtime.PauseOnFocusLoss.HasValue)
                    settings.Runtime.PauseOnFocusLoss = runtime.PauseOnFocusLoss.Value;
                if (runtime.CameraNavigation.HasValue)
                    settings.Runtime.CameraNavigation = runtime.CameraNavigation.Value;
                if (runtime.MasterVolume.HasValue) settings.Runtime.MasterVolume = runtime.MasterVolume.Value;
                if (runtime.Muted.HasValue) settings.Runtime.Muted = runtime.Muted.Value;
                if (runtime.RenderScale.HasValue) settings.Runtime.RenderScale = runtime.RenderScale.Value;
                if (runtime.Msaa.HasValue) settings.Runtime.Msaa = runtime.Msaa.Value;
                if (!string.IsNullOrEmpty(runtime.PostAa)) settings.Runtime.PostAa = runtime.PostAa;
                if (!string.IsNullOrEmpty(runtime.TextureQuality))
                    settings.Runtime.TextureQuality = runtime.TextureQuality;
                if (runtime.AnisotropicFiltering.HasValue)
                    settings.Runtime.AnisotropicFiltering = runtime.AnisotropicFiltering.Value;
                if (!string.IsNullOrEmpty(runtime.Shadows)) settings.Runtime.Shadows = runtime.Shadows;
                // An older player writes only the preset name. Expand it so the preset label and the
                // advanced values stay consistent; a set carrying any advanced key is authoritative.
                bool anyAdvanced = runtime.RenderScale.HasValue || runtime.Msaa.HasValue
                    || !string.IsNullOrEmpty(runtime.PostAa)
                    || !string.IsNullOrEmpty(runtime.TextureQuality)
                    || runtime.AnisotropicFiltering.HasValue
                    || !string.IsNullOrEmpty(runtime.Shadows);
                if (!anyAdvanced && GraphicsPresets.IsPreset(settings.Runtime.Quality))
                    GraphicsPresets.Apply(settings.Runtime, settings.Runtime.Quality);
                // A player value outside the allowed set falls back to the built-in default (R-SET-3).
                settings.Runtime.Normalize();
                changed = true;
            }

            if (pending.Room != null && !string.IsNullOrEmpty(pending.RoomId))
            {
                if (pending.Room.Count == 0)
                {
                    settings.Rooms.Remove(pending.RoomId);
                }
                else
                {
                    var values = new Dictionary<string, JsonNode>(StringComparer.Ordinal);
                    foreach (var pair in pending.Room)
                        if (pair.Value != null) values[pair.Key] = pair.Value.DeepClone();
                    settings.Rooms[pending.RoomId] = values;
                }
                changed = true;
            }

            settings.Normalize();
            return changed;
        }

        /// <summary>Deletes the change set; a missing file is not an error.</summary>
        public static void Delete(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            try { if (File.Exists(path)) File.Delete(path); }
            catch (Exception) { }
        }
    }
}
