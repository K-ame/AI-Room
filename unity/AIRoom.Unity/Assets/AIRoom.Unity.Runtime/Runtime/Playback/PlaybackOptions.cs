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
        public string CameraId;
        public string Title;
        /// <summary>UI language passed by the shell; empty follows the OS UI language.</summary>
        public string Language;
        public string CapturePath;
        public float CaptureDelay = 2f;
        public string AutoPauseAt;
        /// <summary>Logs renderer/draw-call estimates and frame timing for performance acceptance.</summary>
        public bool Stats;
        /// <summary>Starts with the monitor wall for diagnostics; normal launches keep the saved state.</summary>
        public bool Wall;
        public int Width;
        public int Height;
        /// <summary>The desktop shell owns the session and relaunches the player when its window dies.</summary>
        public bool Supervised;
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
                    case "display-mode": options.DisplayMode = Value(args, ref i, inline) ?? "windowed"; break;
                    case "camera": options.CameraId = Value(args, ref i, inline); break;
                    case "title": options.Title = Value(args, ref i, inline); break;
                    case "language": options.Language = Value(args, ref i, inline); break;
                    case "capture": options.CapturePath = Value(args, ref i, inline); break;
                    case "capture-delay": options.CaptureDelay = ParseFloat(Value(args, ref i, inline), 2f); break;
                    case "auto-pause": options.AutoPauseAt = Value(args, ref i, inline); break;
                    case "stats": options.Stats = true; break;
                    case "wall": options.Wall = true; break;
                    case "width": options.Width = ParseInt(Value(args, ref i, inline)); break;
                    case "height": options.Height = ParseInt(Value(args, ref i, inline)); break;
                    case "supervised": options.Supervised = true; break;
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

        private static int ParseInt(string value)
        {
            int parsed;
            return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed) ? parsed : 0;
        }
    }
}
