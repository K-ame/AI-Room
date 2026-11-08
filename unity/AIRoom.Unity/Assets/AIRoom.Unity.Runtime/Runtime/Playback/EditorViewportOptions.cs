using System;
using System.Globalization;

namespace AIRoom.Unity
{
    /// <summary>
    /// Command line for the editor viewport renderer (ADR-0023). The shell owns the camera and the
    /// shared frame buffer; the player only renders the package into that buffer on request.
    /// </summary>
    public sealed class EditorViewportOptions
    {
        public bool Enabled;
        public string PackageDirectory;
        public int ControlPort;
        public string TokenFile;
        public string FrameMap;
        /// <summary>UI language passed by the shell; empty follows the OS UI language.</summary>
        public string Language;

        public string Error
        {
            get
            {
                if (!Enabled) return null;
                if (string.IsNullOrEmpty(PackageDirectory)) return PlayerText.T("player.editor.optionPackage");
                if (ControlPort <= 0 || ControlPort > 65535) return PlayerText.T("player.editor.optionPort");
                if (string.IsNullOrEmpty(TokenFile)) return PlayerText.T("player.editor.optionToken");
                if (string.IsNullOrEmpty(FrameMap)) return PlayerText.T("player.editor.optionFrameMap");
                return null;
            }
        }

        public static bool IsRequested(string[] args)
        {
            if (args == null) return false;
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--editor-viewport", StringComparison.Ordinal)) return true;
            }
            return false;
        }

        public static EditorViewportOptions Parse(string[] args)
        {
            var options = new EditorViewportOptions();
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
                    case "editor-viewport": options.Enabled = true; break;
                    case "package": options.PackageDirectory = Value(args, ref i, inline); break;
                    case "control-port": options.ControlPort = ParseInt(Value(args, ref i, inline)); break;
                    case "token-file": options.TokenFile = Value(args, ref i, inline); break;
                    case "frame-map": options.FrameMap = Value(args, ref i, inline); break;
                    case "language": options.Language = Value(args, ref i, inline); break;
                }
            }
            return options;
        }

        private static string Value(string[] args, ref int index, string inline)
        {
            if (inline != null) return inline;
            if (index + 1 < args.Length && !(args[index + 1] ?? string.Empty).StartsWith("--", StringComparison.Ordinal))
                return args[++index];
            return null;
        }

        private static int ParseInt(string value)
        {
            int parsed;
            return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed) ? parsed : 0;
        }
    }
}
