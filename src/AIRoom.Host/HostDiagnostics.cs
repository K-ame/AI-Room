using System;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using AIRoom.Core;

namespace AIRoom.Host
{
    /// <summary>
    /// The --diagnose package (operations section 3): logs, a redacted settings copy, a room
    /// validation report and version/runtime information. It is written locally, never uploaded,
    /// and never contains the token, a request body or an absolute home path.
    /// </summary>
    internal static class HostDiagnostics
    {
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        public static string Generate(HostOptions options, string dataDirectory, HostLogger logger)
        {
            var output = ResolveOutputPath(options == null ? null : options.DiagnosePath, dataDirectory);
            var token = ReadToken(options, dataDirectory);

            var directory = Path.GetDirectoryName(Path.GetFullPath(output));
            if (!string.IsNullOrEmpty(directory)) System.IO.Directory.CreateDirectory(directory);

            using (var archive = ZipFile.Open(output, ZipArchiveMode.Create))
            {
                AddText(archive, "info.txt", InfoText(dataDirectory), token);
                AddText(archive, "room-report.txt", RoomReport(options), token);
                AddText(archive, "settings.json",
                    ReadIfExists(HostDataPaths.SettingsFile(dataDirectory))
                        ?? "{\"note\":\"settings.json was not found in the data directory\"}", token);
                AddText(archive, "crashes/last-crash.txt",
                    ReadIfExists(Path.Combine(HostDataPaths.CrashDirectory(dataDirectory), "last-crash.txt")), token);

                var logs = HostDataPaths.LogDirectory(dataDirectory);
                if (System.IO.Directory.Exists(logs))
                {
                    foreach (var file in System.IO.Directory.GetFiles(logs, "host-*.log"))
                        AddText(archive, "logs/" + Path.GetFileName(file), ReadShared(file), token);
                }
            }

            if (logger != null) logger.Info("diagnostic package written to " + output);
            return output;
        }

        private static string ResolveOutputPath(string configured, string dataDirectory)
        {
            if (!string.IsNullOrEmpty(configured))
            {
                if (System.IO.Directory.Exists(configured))
                    return Path.Combine(configured, DefaultFileName());
                return configured;
            }

            return Path.Combine(dataDirectory, DefaultFileName());
        }

        private static string DefaultFileName()
        {
            return "diagnose-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".zip";
        }

        private static string ReadToken(HostOptions options, string dataDirectory)
        {
            var path = options != null && !string.IsNullOrEmpty(options.TokenFile)
                ? options.TokenFile
                : HostDataPaths.TokenFile(dataDirectory);
            try
            {
                if (File.Exists(path)) return File.ReadAllText(path).Trim();
                var legacy = HostDataPaths.LegacyTokenFile();
                if (File.Exists(legacy)) return File.ReadAllText(legacy).Trim();
            }
            catch (Exception)
            {
                // A diagnostic package without the token is still useful; never fail on this.
            }
            return null;
        }

        private static void AddText(ZipArchive archive, string entryName, string text, string token)
        {
            if (text == null) return;
            var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
            using (var stream = entry.Open())
            using (var writer = new StreamWriter(stream, Utf8))
                writer.Write(Redaction.Apply(text, token));
        }

        private static string ReadIfExists(string path)
        {
            try
            {
                return File.Exists(path) ? ReadShared(path) : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>Reads a file another thread may still be appending to (the live log).</summary>
        private static string ReadShared(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(stream, Encoding.UTF8))
                return reader.ReadToEnd();
        }

        private static string InfoText(string dataDirectory)
        {
            var version = typeof(HostDiagnostics).Assembly.GetName().Version;
            var text = new StringBuilder();
            text.AppendLine("AIRoom host diagnostics");
            text.AppendLine("generated: " + DateTimeOffset.Now.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", CultureInfo.InvariantCulture));
            text.AppendLine("host version: " + (version == null ? "unknown" : version.ToString(3)));
            text.AppendLine("os: " + RuntimeInformation.OSDescription);
            text.AppendLine("runtime: " + RuntimeInformation.FrameworkDescription);
            text.AppendLine("data directory: " + dataDirectory);
            text.AppendLine("logs: " + HostDataPaths.LogDirectory(dataDirectory));
            return text.ToString();
        }

        private static string RoomReport(HostOptions options)
        {
            var text = new StringBuilder();
            var path = options == null ? null : options.RoomPath;
            if (string.IsNullOrEmpty(path))
            {
                text.AppendLine("no room was supplied");
                return text.ToString();
            }

            text.AppendLine("room: " + path);
            if (!File.Exists(path))
            {
                text.AppendLine("the room file does not exist");
                return text.ToString();
            }

            try
            {
                string migrated;
                string error;
                string json = File.ReadAllText(path);
                if (!RoomJsonMigrator.TryMigrate(json, out migrated, out error))
                {
                    text.AppendLine("migration failed: " + error);
                    return text.ToString();
                }

                var room = JsonSerializer.Deserialize<RoomDefinition>(migrated, AirJson.Compact);
                if (room == null)
                {
                    text.AppendLine("the room file is empty");
                    return text.ToString();
                }

                text.AppendLine("id: " + room.Id);
                var problems = RoomValidator.Validate(room);
                var warnings = RoomValidator.ValidateWarnings(room);
                text.AppendLine("errors: " + problems.Count);
                foreach (var problem in problems) text.AppendLine("  - " + problem);
                text.AppendLine("warnings: " + warnings.Count);
                foreach (var warning in warnings) text.AppendLine("  - " + warning);
            }
            catch (Exception ex)
            {
                text.AppendLine("the room could not be checked: " + ex.GetType().Name + ": " + ex.Message);
            }

            return text.ToString();
        }
    }
}
