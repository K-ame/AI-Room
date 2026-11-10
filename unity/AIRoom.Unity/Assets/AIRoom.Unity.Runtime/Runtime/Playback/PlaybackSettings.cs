using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace AIRoom.Unity
{
    /// <summary>
    /// What the pause-layer settings pages read and write. The player implements this; the overlay
    /// only knows these operations so it stays independent of playback and window state.
    /// </summary>
    public interface IPlaybackSettingsHost
    {
        string Language { get; }
        /// <summary>Null (or "system") follows the operating system language.</summary>
        void SetLanguage(string code);

        bool ReduceMotion { get; }
        void SetReduceMotion(bool value);

        string DisplayMode { get; }
        void SetDisplayMode(string mode);

        string Quality { get; }
        void SetQuality(string quality);

        int RenderScale { get; }
        void SetRenderScale(int value);

        int Msaa { get; }
        void SetMsaa(int value);

        string PostAa { get; }
        void SetPostAa(string value);

        string TextureQuality { get; }
        void SetTextureQuality(string value);

        int AnisotropicFiltering { get; }
        void SetAnisotropicFiltering(int value);

        string Shadows { get; }
        void SetShadows(string value);

        bool VSync { get; }
        void SetVSync(bool value);

        int FpsCap { get; }
        void SetFpsCap(int cap);

        bool PauseOnFocusLoss { get; }
        void SetPauseOnFocusLoss(bool value);

        bool CameraNavigation { get; }
        void SetCameraNavigation(bool value);

        float MasterVolume { get; }
        void SetMasterVolume(float value);

        bool Muted { get; }
        void SetMuted(bool value);

        /// <summary>Author declarations resolved for the current room; never null.</summary>
        AuthorSettingsRuntime RoomSettings { get; }
    }

    /// <summary>Everything the player changed that must survive into settings.json.</summary>
    internal sealed class PlaybackSettingsSnapshot
    {
        public string RoomId;
        /// <summary>Null keeps the stored value; "system" clears it so the OS language applies.</summary>
        public string Language;
        public bool? ReduceMotion;
        public bool IncludeRuntime;
        public string DisplayMode;
        public string Quality;
        public int RenderScale;
        public int Msaa;
        public string PostAa;
        public string TextureQuality;
        public int AnisotropicFiltering;
        public string Shadows;
        public bool VSync;
        public int FpsCap;
        public bool PauseOnFocusLoss;
        public bool CameraNavigation;
        public float MasterVolume;
        public bool Muted;
        /// <summary>True when the user touched room settings; an empty map clears all overrides.</summary>
        public bool IncludeRoom;
        public Dictionary<string, object> Room;
    }

    /// <summary>
    /// Writes the player's change set next to settings.json (settings.md section 3.1). The player
    /// must not rewrite settings.json itself: the file is owned by the shell, which preserves
    /// unknown keys (R-SET-2). The shell merges this file when playback ends.
    /// </summary>
    internal static class PlaybackSettingsWriter
    {
        public const string SchemaId = "airoom.pending-settings/0.1";
        private static bool _warned;

        public static string PathFor(string settingsFile)
        {
            if (string.IsNullOrEmpty(settingsFile)) return null;
            string directory = Path.GetDirectoryName(Path.GetFullPath(settingsFile));
            return Path.Combine(directory ?? string.Empty, "state", "runtime-pending.json");
        }

        /// <summary>Writes atomically enough for a transient file; failures are logged once.</summary>
        public static bool Write(string settingsFile, PlaybackSettingsSnapshot snapshot)
        {
            string path = PathFor(settingsFile);
            if (path == null || snapshot == null) return false;
            try
            {
                string directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

                var root = new Dictionary<string, object>();
                root["schema"] = SchemaId;
                if (!string.IsNullOrEmpty(snapshot.RoomId)) root["room_id"] = snapshot.RoomId;

                var common = new Dictionary<string, object>();
                if (snapshot.Language != null) common["language"] = snapshot.Language;
                if (snapshot.ReduceMotion.HasValue) common["reduce_motion"] = snapshot.ReduceMotion.Value;
                if (common.Count > 0) root["common"] = common;

                if (snapshot.IncludeRuntime)
                {
                    var runtime = new Dictionary<string, object>();
                    runtime["display_mode"] = snapshot.DisplayMode;
                    runtime["quality"] = snapshot.Quality;
                    runtime["render_scale"] = snapshot.RenderScale;
                    runtime["msaa"] = snapshot.Msaa;
                    runtime["post_aa"] = snapshot.PostAa;
                    runtime["texture_quality"] = snapshot.TextureQuality;
                    runtime["anisotropic_filtering"] = snapshot.AnisotropicFiltering;
                    runtime["shadows"] = snapshot.Shadows;
                    runtime["vsync"] = snapshot.VSync;
                    runtime["fps_cap"] = snapshot.FpsCap;
                    runtime["pause_on_focus_loss"] = snapshot.PauseOnFocusLoss;
                    runtime["camera_navigation"] = snapshot.CameraNavigation;
                    // The shell rounds the slider to two decimals; the player must write the same
                    // precision or settings.json ends up with 0.800000011920929.
                    runtime["master_volume"] = Math.Round((double)snapshot.MasterVolume, 2);
                    runtime["muted"] = snapshot.Muted;
                    root["runtime"] = runtime;
                }

                if (snapshot.IncludeRoom && !string.IsNullOrEmpty(snapshot.RoomId))
                {
                    var room = new Dictionary<string, object>();
                    if (snapshot.Room != null)
                        foreach (var pair in snapshot.Room)
                            if (pair.Value != null) room[pair.Key] = pair.Value;
                    root["room"] = room;
                }

                string temporary = path + ".tmp";
                File.WriteAllText(temporary, new UnityJsonCodec().Serialize(root));
                File.Copy(temporary, path, true);
                File.Delete(temporary);
                return true;
            }
            catch (Exception ex)
            {
                if (!_warned)
                {
                    _warned = true;
                    Debug.LogWarning("[AIRoom] settings: could not write the player change set: " + ex.Message);
                }
                return false;
            }
        }
    }
}
