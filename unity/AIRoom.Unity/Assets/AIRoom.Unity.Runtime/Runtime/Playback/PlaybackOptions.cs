using System;
using System.Globalization;

namespace AIRoom.Unity
{
    /// <summary>
    /// Command line for the standalone player. The desktop shell launches it with an installed package
    /// directory, a loopback host URL and a token file; the token itself never appears on the command line.
    /// </summary>
    public sealed class PlaybackOptions
    {
        public string PackageDirectory;
        public string HostUrl;
        public string TokenFile;
        /// <summary>Null means "use the last surface from local state"; invalid values also become null.</summary>
        public string Surface;
        public bool SurfaceInvalid;
        public string DisplayMode = "windowed";
        public bool DisplayModeInvalid;
        /// <summary>Runtime settings (settings.md section 6) were passed by the shell.</summary>
        public bool RuntimeProvided;
        public string Quality;
        // Advanced graphics values (settings.md section 6.1). Negative or null means "not passed";
        // the player then uses the quality preset's value.
        public int RenderScale = -1;
        public int Msaa = -1;
        public string PostAa;
        public string TextureQuality;
        public int AnisotropicFiltering = -1;
        public string Shadows;
        public bool VSync;
        public int FpsCap = 60;
        public bool PauseOnFocusLoss = true;
        /// <summary>Off by default: the player shows the authored and directed shots only.</summary>
        public bool CameraNavigation;
        public bool ReduceMotion;
        /// <summary>Negative means "not passed"; the player then keeps its saved audio values.</summary>
        public float MasterVolume = -1f;
        public bool Muted;
        /// <summary>The shared settings.json, read for room overrides and used to persist changes.</summary>
        public string SettingsFile;
        /// <summary>Room id keying the user's author-setting overrides (settings.md R-SET-4).</summary>
        public string RoomId;
        public string CameraId;
        public string Title;
        /// <summary>UI language passed by the shell; empty follows the OS UI language.</summary>
        public string Language;
        public string CapturePath;
        /// <summary>
        /// Diagnostic animation render: writes <c>CaptureDirectory/frame_0000.png</c> … at a fixed
        /// step instead of a single still. Time is driven by the capture frame rate, so the
        /// resulting sequence plays back at the correct speed no matter how slow PNG encoding is.
        /// </summary>
        public string CaptureDirectory;
        public int CaptureFps = 30;
        public int CaptureFrames = 120;
        public float CaptureDelay = 2f;
        public string AutoPauseAt;
        /// <summary>Diagnostics: opens a pause-layer settings page at startup (common/runtime/room).</summary>
        public string OpenSettings;
        /// <summary>Logs renderer/draw-call estimates and frame timing for performance acceptance.</summary>
        public bool Stats;
        /// <summary>Starts with the monitor wall for diagnostics; normal launches keep the saved state.</summary>
        public bool Wall;
        public int Width;
        public int Height;
        /// <summary>The desktop shell launched this player for an editor playtest.</summary>
        public bool Playtest;
        /// <summary>The desktop shell owns the session and relaunches the player when its window dies.</summary>
        public bool Supervised;
        /// <summary>Marker file the shell waits for before stepping aside; written once the loading page is painted.</summary>
        public string ReadyFile;
        /// <summary>How many times this player already restarted itself without a supervisor.</summary>
        public int RelaunchCount;

        public static PlaybackOptions Parse(string[] args)
        {
            var options = new PlaybackOptions();
            if (args == null) return options;
            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i] ?? string.Empty;
                if (!arg.StartsWith("--", StringComparison.Ordinal)) continue;
                string key = arg.Substring(2);
                string inline = null;
                int equals = key.IndexOf('=');
                if (equals >= 0)
                {
                    inline = key.Substring(equals + 1);
                    key = key.Substring(0, equals);
                }

                switch (key)
                {
                    case "package": options.PackageDirectory = Value(args, ref i, inline); break;
                    case "host": options.HostUrl = TrimSlash(Value(args, ref i, inline)); break;
                    case "token-file": options.TokenFile = Value(args, ref i, inline); break;
                    case "surface": options.Surface = Value(args, ref i, inline) ?? "window"; break;
                    case "display-mode": options.DisplayMode = Value(args, ref i, inline) ?? "windowed"; options.RuntimeProvided = true; break;
                    case "quality": options.Quality = Value(args, ref i, inline); options.RuntimeProvided = true; break;
                    case "render-scale":
                        options.RenderScale = ParseInt(Value(args, ref i, inline));
                        options.RuntimeProvided = true;
                        break;
                    case "msaa":
                        options.Msaa = ParseInt(Value(args, ref i, inline));
                        options.RuntimeProvided = true;
                        break;
                    case "post-aa":
                        options.PostAa = Value(args, ref i, inline);
                        options.RuntimeProvided = true;
                        break;
                    case "texture-quality":
                        options.TextureQuality = Value(args, ref i, inline);
                        options.RuntimeProvided = true;
                        break;
                    case "aniso":
                        options.AnisotropicFiltering = ParseInt(Value(args, ref i, inline));
                        options.RuntimeProvided = true;
                        break;
                    case "shadows":
                        options.Shadows = Value(args, ref i, inline);
                        options.RuntimeProvided = true;
                        break;
                    case "vsync": options.VSync = ParseBool(Value(args, ref i, inline), false); options.RuntimeProvided = true; break;
                    case "fps-cap": options.FpsCap = ParseInt(Value(args, ref i, inline)); options.RuntimeProvided = true; break;
                    case "pause-on-focus-loss":
                        options.PauseOnFocusLoss = ParseBool(Value(args, ref i, inline), true);
                        options.RuntimeProvided = true;
                        break;
                    case "camera-navigation":
                        options.CameraNavigation = ParseBool(Value(args, ref i, inline), false);
                        options.RuntimeProvided = true;
                        break;
                    case "reduce-motion":
                        options.ReduceMotion = ParseBool(Value(args, ref i, inline), false);
                        break;
                    case "master-volume":
                        options.MasterVolume = ParseFloat(Value(args, ref i, inline), -1f);
                        options.RuntimeProvided = true;
                        break;
                    case "muted": options.Muted = ParseBool(Value(args, ref i, inline), false); options.RuntimeProvided = true; break;
                    case "settings-file": options.SettingsFile = Value(args, ref i, inline); break;
                    case "room-id": options.RoomId = Value(args, ref i, inline); break;
                    case "camera": options.CameraId = Value(args, ref i, inline); break;
                    case "title": options.Title = Value(args, ref i, inline); break;
                    case "language": options.Language = Value(args, ref i, inline); break;
                    case "capture": options.CapturePath = Value(args, ref i, inline); break;
                    case "capture-dir": options.CaptureDirectory = Value(args, ref i, inline); break;
                    case "capture-fps": options.CaptureFps = ParseInt(Value(args, ref i, inline)); break;
                    case "capture-frames": options.CaptureFrames = ParseInt(Value(args, ref i, inline)); break;
                    case "capture-delay": options.CaptureDelay = ParseFloat(Value(args, ref i, inline), 2f); break;
                    case "auto-pause": options.AutoPauseAt = Value(args, ref i, inline); break;
                    case "open-settings": options.OpenSettings = Value(args, ref i, inline); break;
                    case "stats": options.Stats = true; break;
                    case "wall": options.Wall = true; break;
                    case "width": options.Width = ParseInt(Value(args, ref i, inline)); break;
                    case "height": options.Height = ParseInt(Value(args, ref i, inline)); break;
                    case "playtest": options.Playtest = true; break;
                    case "supervised": options.Supervised = true; break;
                    case "ready-file": options.ReadyFile = Value(args, ref i, inline); break;
                    case "relaunch-count": options.RelaunchCount = ParseInt(Value(args, ref i, inline)); break;
                }
            }

            string requestedSurface = options.Surface;
            options.Surface = NormalizeSurface(requestedSurface);
            options.SurfaceInvalid = requestedSurface != null && options.Surface == null;
            if (options.SurfaceInvalid) options.Surface = "window";

            string requestedDisplay = options.DisplayMode;
            options.DisplayMode = PlaybackSurface.NormalizeDisplayMode(requestedDisplay);
            options.DisplayModeInvalid = requestedDisplay != null &&
                                         requestedDisplay != "windowed" &&
                                         requestedDisplay != "borderless" &&
                                         requestedDisplay != "fullscreen";
            return options;
        }

        private static string NormalizeSurface(string value)
        {
            if (string.IsNullOrEmpty(value)) return null;
            if (string.Equals(value, "window", StringComparison.OrdinalIgnoreCase)) return "window";
            if (string.Equals(value, "pet", StringComparison.OrdinalIgnoreCase)) return "pet";
            if (string.Equals(value, "wallpaper", StringComparison.OrdinalIgnoreCase)) return "wallpaper";
            return null;
        }

        private static string Value(string[] args, ref int index, string inline)
        {
            if (inline != null) return inline;
            if (index + 1 < args.Length && !(args[index + 1] ?? string.Empty).StartsWith("--", StringComparison.Ordinal))
                return args[++index];
            return null;
        }

        private static string TrimSlash(string value)
        {
            if (string.IsNullOrEmpty(value)) return value;
            return value.TrimEnd('/');
        }

        private static float ParseFloat(string value, float fallback)
        {
            float parsed;
            return float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed) ? parsed : fallback;
        }

        private static bool ParseBool(string value, bool fallback)
        {
            if (string.IsNullOrEmpty(value)) return fallback;
            if (value == "1" || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase)) return true;
            if (value == "0" || string.Equals(value, "false", StringComparison.OrdinalIgnoreCase)) return false;
            return fallback;
        }

        private static int ParseInt(string value)
        {
            int parsed;
            return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed) ? parsed : 0;
        }
    }
}
