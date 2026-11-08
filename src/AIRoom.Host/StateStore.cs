using System;
using System.IO;
using System.Text;
using System.Text.Json;
using AIRoom.Core;

namespace AIRoom.Host
{
    /// <summary>Atomic snapshot file (host-api section 5).</summary>
    internal sealed class StateStore
    {
        private readonly string _path;
        private readonly TextWriter _output;
        private readonly object _lock = new object();

        public StateStore(string path, TextWriter output)
        {
            _path = path;
            _output = output;
        }

        /// <summary>
        /// Copies a v0.1 state file from the working directory into the data directory once. The
        /// old file is kept; a state for another room is set aside by the normal load path.
        /// </summary>
        public static void MigrateLegacy(string path, string legacyPath, Action<string> notice)
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(legacyPath)) return;
            if (File.Exists(path) || !File.Exists(legacyPath)) return;

            try
            {
                var directory = Path.GetDirectoryName(Path.GetFullPath(path));
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                File.Copy(legacyPath, path, false);
                if (notice != null)
                    notice("migrated the v0.1 state file from " + legacyPath + " to " + path
                        + " (the old file is kept)");
            }
            catch (Exception)
            {
                // A migration that fails must not stop the host; it starts with a fresh world.
            }
        }

        public bool Enabled
        {
            get { return !string.IsNullOrEmpty(_path); }
        }

        public void Save(World world)
        {
            if (!Enabled) return;
            lock (_lock)
            {
                var snapshot = world.ExportSnapshot();
                var json = JsonSerializer.Serialize(snapshot, AirJson.Indented);
                var full = Path.GetFullPath(_path);
                var directory = Path.GetDirectoryName(full);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

                var temp = full + ".tmp";
                File.WriteAllText(temp, json, new UTF8Encoding(false));
                File.Move(temp, full, true);
            }
        }

        public bool TryLoad(World world)
        {
            if (!Enabled || !File.Exists(_path)) return false;

            try
            {
                var json = File.ReadAllText(_path);
                var snapshot = JsonSerializer.Deserialize<WorldSnapshot>(json, AirJson.Indented);
                if (snapshot == null) throw new JsonException("empty snapshot");
                if (snapshot.Schema != null
                    && !string.Equals(snapshot.Schema, SnapshotSchemas.Current, StringComparison.Ordinal))
                {
                    SetAside("state file has unsupported schema " + snapshot.Schema);
                    return false;
                }
                if (!string.Equals(snapshot.RoomId, world.Room.Id, StringComparison.Ordinal))
                {
                    SetAside("state file belongs to another room");
                    return false;
                }
                world.ImportSnapshot(snapshot);
                // The plan from before the restart is not replayed: the world resumes at the local
                // clock, and the agent observes and plans again (R-TIME-4).
                world.AbandonPlan();
                return true;
            }
            catch (Exception)
            {
                SetAside("state file is unreadable");
                return false;
            }
        }

        private void SetAside(string reason)
        {
            try
            {
                if (File.Exists(_path)) File.Move(_path, _path + ".bak", true);
                _output.WriteLine("airoom-host: warning: " + reason + "; starting with a fresh world");
            }
            catch (Exception)
            {
                _output.WriteLine("airoom-host: warning: " + reason);
            }
        }
    }
}
