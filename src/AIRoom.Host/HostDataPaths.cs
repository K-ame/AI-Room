using System;
using System.IO;

namespace AIRoom.Host
{
    /// <summary>
    /// The v0.2 user-data layout (docs/spec/operations.md section 1): state/, logs/, crashes/,
    /// settings.json and token. Windows uses %LOCALAPPDATA%\AIRoom, Linux follows XDG_STATE_HOME,
    /// macOS uses Application Support. Portable mode lives in airoom-data next to the executable
    /// and must be requested explicitly (--portable or --data-dir).
    /// </summary>
    internal static class HostDataPaths
    {
        public static string ResolveDataDirectory(string configured, bool portable)
        {
            if (!string.IsNullOrEmpty(configured)) return Path.GetFullPath(configured);
            if (portable) return Path.Combine(AppContext.BaseDirectory, "airoom-data");
            return DefaultDataDirectory();
        }

        public static string DefaultDataDirectory()
        {
            if (OperatingSystem.IsWindows())
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AIRoom");
            if (OperatingSystem.IsMacOS())
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    "Library", "Application Support", "AIRoom");

            var xdg = Environment.GetEnvironmentVariable("XDG_STATE_HOME");
            if (!string.IsNullOrEmpty(xdg)) return Path.Combine(xdg, "airoom");
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".local", "state", "airoom");
        }

        public static string TokenFile(string dataDirectory)
        {
            return Path.Combine(dataDirectory, "token");
        }

        public static string StateFile(string dataDirectory)
        {
            return Path.Combine(dataDirectory, "state", "airoom-state.json");
        }

        public static string LogDirectory(string dataDirectory)
        {
            return Path.Combine(dataDirectory, "logs");
        }

        public static string CrashDirectory(string dataDirectory)
        {
            return Path.Combine(dataDirectory, "crashes");
        }

        public static string LockFile(string dataDirectory)
        {
            return Path.Combine(dataDirectory, "host.lock");
        }

        public static string SettingsFile(string dataDirectory)
        {
            return Path.Combine(dataDirectory, "settings.json");
        }

        /// <summary>The v0.1 token location, read once as a migration source and kept in place.</summary>
        public static string LegacyTokenFile()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".airoom", "token");
        }

        /// <summary>The v0.1 state location (working directory), migrated into state/ once.</summary>
        public static string LegacyStateFile()
        {
            return Path.Combine(Directory.GetCurrentDirectory(), "airoom-state.json");
        }
    }
}
