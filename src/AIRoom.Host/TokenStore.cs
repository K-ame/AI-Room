using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace AIRoom.Host
{
    /// <summary>
    /// Reads or creates the local bearer token (host-api section 1, operations section 1). A v0.1
    /// token is copied into the v0.2 data directory once; the old file stays in place.
    /// </summary>
    internal static class TokenStore
    {
        public static string ResolvePath(string configured, string dataDirectory)
        {
            if (!string.IsNullOrEmpty(configured)) return configured;
            return HostDataPaths.TokenFile(dataDirectory);
        }

        public static string LoadOrCreate(string path, string legacyPath = null, Action<string> notice = null)
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

            if (File.Exists(path))
            {
                var existing = File.ReadAllText(path).Trim();
                if (existing.Length > 0) return existing;
            }

            if (!string.IsNullOrEmpty(legacyPath) && File.Exists(legacyPath))
            {
                var legacy = File.ReadAllText(legacyPath).Trim();
                if (legacy.Length > 0)
                {
                    File.WriteAllText(path, legacy + Environment.NewLine, new UTF8Encoding(false));
                    RestrictToUser(path);
                    if (notice != null)
                        notice("migrated the v0.1 token from " + legacyPath + " to " + path
                            + " (the old file is kept)");
                    return legacy;
                }
            }

            var bytes = new byte[32];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            var token = Convert.ToHexString(bytes).ToLowerInvariant();

            File.WriteAllText(path, token + Environment.NewLine, new UTF8Encoding(false));
            RestrictToUser(path);
            return token;
        }

        private static void RestrictToUser(string path)
        {
            if (OperatingSystem.IsWindows()) return;
            try { File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite); }
            catch { /* best effort; the spec only requires it where the platform supports it */ }
        }
    }
}
