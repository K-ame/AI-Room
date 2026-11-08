using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AIRoom.Shell.Data
{
    public sealed class UsageFile
    {
        public string Schema { get; set; } = "airoom.shell-usage/0.1";
        public Dictionary<string, DateTimeOffset> Rooms { get; set; } =
            new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        public Dictionary<string, DateTimeOffset> Projects { get; set; } =
            new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);

        [JsonExtensionData]
        public Dictionary<string, JsonElement> Extra { get; set; }
    }

    public sealed class UsageStore
    {
        private readonly AppPaths _paths;
        private UsageFile _file;

        public UsageStore(AppPaths paths)
        {
            _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        }

        public void Load()
        {
            try
            {
                _file = File.Exists(_paths.UsagePath)
                    ? JsonSerializer.Deserialize<UsageFile>(File.ReadAllText(_paths.UsagePath), ShellJson.Compact)
                    : new UsageFile();
            }
            catch (Exception ex)
            {
                ShellLog.Error("Could not read usage.json", ex);
                _file = new UsageFile();
            }

            if (_file == null) _file = new UsageFile();
            if (_file.Rooms == null) _file.Rooms = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
            if (_file.Projects == null) _file.Projects = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        }

        public DateTimeOffset? LastPlayed(string id)
        {
            DateTimeOffset value;
            return id != null && _file.Rooms.TryGetValue(id, out value) ? value : (DateTimeOffset?)null;
        }

        public DateTimeOffset? LastEdited(string path)
        {
            DateTimeOffset value;
            return path != null && _file.Projects.TryGetValue(path, out value) ? value : (DateTimeOffset?)null;
        }

        public void MarkPlayed(string id)
        {
            if (string.IsNullOrEmpty(id)) return;
            _file.Rooms[id] = DateTimeOffset.Now;
            Save();
        }

        public void MarkEdited(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            _file.Projects[path] = DateTimeOffset.Now;
            Save();
        }

        public void ForgetRoom(string id)
        {
            if (string.IsNullOrEmpty(id)) return;
            _file.Rooms.Remove(id);
            Save();
        }

        public void ForgetProject(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            _file.Projects.Remove(path);
            Save();
        }

        private void Save()
        {
            try
            {
                _paths.Ensure();
                string temporary = _paths.UsagePath + ".tmp-" + Guid.NewGuid().ToString("N");
                File.WriteAllText(temporary, JsonSerializer.Serialize(_file, ShellJson.Indented));
                File.Move(temporary, _paths.UsagePath, true);
            }
            catch (Exception ex)
            {
                ShellLog.Error("Could not write usage.json", ex);
            }
        }
    }
}
