using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using AIRoom.Core;
using AIRoom.Packaging;
using AIRoom.Shell.Localization;

namespace AIRoom.Shell.Data
{
    public sealed class ProjectIndex
    {
        public string Schema { get; set; } = "airoom.shell-projects/0.1";
        public List<string> Paths { get; set; } = new List<string>();

        [JsonExtensionData]
        public Dictionary<string, JsonElement> Extra { get; set; }
    }

    public sealed class ProjectService
    {
        private const string ManifestName = "manifest.airoom.json";
        private const string RoomName = "room.airoom.json";

        private readonly AppPaths _paths;
        private readonly UsageStore _usage;
        private readonly List<string> _indexedPaths = new List<string>();

        public ProjectService(AppPaths paths, UsageStore usage)
        {
            _paths = paths ?? throw new ArgumentNullException(nameof(paths));
            _usage = usage ?? throw new ArgumentNullException(nameof(usage));
        }

        public IReadOnlyList<ProjectItem> Load()
        {
            ReadIndex();

            // Pick up projects that were added by hand or created by an older version.
            try
            {
                if (Directory.Exists(_paths.ProjectsRoot))
                {
                    foreach (string directory in Directory.EnumerateDirectories(_paths.ProjectsRoot))
                    {
                        if (File.Exists(Path.Combine(directory, ManifestName)) ||
                            File.Exists(Path.Combine(directory, RoomName)))
                            AddPath(directory);
                    }
                }
            }
            catch (Exception ex)
            {
                ShellLog.Error("Could not scan the projects folder", ex);
            }

            var items = new List<ProjectItem>();
            var existing = new List<string>();
            foreach (string path in _indexedPaths.Distinct(StringComparer.OrdinalIgnoreCase).ToList())
            {
                if (!Directory.Exists(path)) continue;
                existing.Add(path);
                try
                {
                    items.Add(ReadProject(path));
                }
                catch (Exception ex)
                {
                    ShellLog.Error("Could not read project " + path, ex);
                }
            }

            if (existing.Count != _indexedPaths.Count)
            {
                _indexedPaths.Clear();
                _indexedPaths.AddRange(existing);
                SaveIndex();
            }

            return items
                .OrderByDescending(item => item.LastEdited ?? DateTimeOffset.MinValue)
                .ThenBy(item => item.Title, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }

        public ProjectItem Register(string directory)
        {
            var project = ReadProject(Path.GetFullPath(directory));
            if (project.Room == null || project.Manifest == null || !string.IsNullOrEmpty(project.Problem))
                throw new InvalidDataException(LocalizationManager.Instance.Get("library.invalidProject"));
            AddPath(directory);
            SaveIndex();
            return project;
        }

        public ProjectItem CreateProject(string name, bool blank = false)
        {
            if (!blank && !Directory.Exists(_paths.SeedRoot))
                throw new DirectoryNotFoundException(LocalizationManager.Instance.Get("data.seedProjectMissing"));

            string title = string.IsNullOrWhiteSpace(name)
                ? LocalizationManager.Instance.Get("data.untitledProject")
                : name.Trim();
            string directory = UniqueDirectory(SafeName(title));
            if (blank)
                Workbench.ProjectFactory.Create(directory, "room-" + Guid.NewGuid().ToString("N")[..12], title);
            else
                LibraryService.CopyDirectory(_paths.SeedRoot, directory);
            AddPath(directory);
            SaveIndex();
            _usage.MarkEdited(directory);
            return ReadProject(directory);
        }

        public ProjectItem CreateEditableCopy(LibraryItem item)
        {
            if (item == null) throw new ArgumentNullException(nameof(item));
            if (!Directory.Exists(item.PackagePath))
                throw new DirectoryNotFoundException(LocalizationManager.Instance.Format(
                    "data.installDirMissing", ("path", item.PackagePath)));

            string directory = UniqueDirectory(SafeName(item.Title
                + LocalizationManager.Instance.Get("data.copySuffix")));
            LibraryService.CopyDirectory(item.PackagePath, directory);
            AddPath(directory);
            SaveIndex();
            _usage.MarkEdited(directory);
            return ReadProject(directory);
        }

        public void OpenFolder(string path)
        {
            if (string.IsNullOrEmpty(path) || !Directory.Exists(path)) return;
            Process.Start(new ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true
            });
        }

        public void MarkEdited(ProjectItem item)
        {
            if (item == null) return;
            _usage.MarkEdited(item.Path);
            item.LastEdited = DateTimeOffset.Now;
        }

        private ProjectItem ReadProject(string directory)
        {
            string manifestPath = Path.Combine(directory, ManifestName);
            string roomPath = Path.Combine(directory, RoomName);
            PackageManifest manifest = null;
            RoomDefinition room = null;
            string problem = null;

            if (File.Exists(manifestPath))
            {
                try
                {
                    manifest = ShellJson.Read<PackageManifest>(manifestPath);
                    if (manifest != null && manifest.Entry != null && !string.IsNullOrEmpty(manifest.Entry.Room))
                    {
                        string entryPath = Path.GetFullPath(Path.Combine(directory, manifest.Entry.Room.Replace('/', Path.DirectorySeparatorChar)));
                        string within = Path.GetRelativePath(directory, entryPath);
                        if (Path.IsPathRooted(within) || within == ".." ||
                            within.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                            throw new InvalidDataException("entry.room must be inside the project.");
                        if (File.Exists(entryPath)) roomPath = entryPath;
                    }
                }
                catch (Exception ex)
                {
                    problem = LocalizationManager.Instance.Get("data.manifestUnreadable");
                    ShellLog.Error("Could not parse " + manifestPath, ex);
                }
            }
            else
            {
                problem = LocalizationManager.Instance.Get("data.missingManifest");
            }

            if (File.Exists(roomPath))
            {
                try { room = ShellJson.Read<RoomDefinition>(roomPath); }
                catch (Exception ex)
                {
                    problem = LocalizationManager.Instance.Get("data.roomUnreadable");
                    ShellLog.Error("Could not parse " + roomPath, ex);
                }
            }
            else if (problem == null)
            {
                problem = LocalizationManager.Instance.Get("data.missingRoom");
            }

            string title = manifest != null && !string.IsNullOrEmpty(manifest.Title)
                ? manifest.Title
                : room != null ? room.Name : Path.GetFileName(directory);

            var item = new ProjectItem
            {
                Path = Path.GetFullPath(directory),
                Title = title,
                Author = manifest == null || manifest.Author == null ? null : manifest.Author.Name,
                Description = manifest == null ? null : manifest.Description,
                Tags = manifest == null || manifest.Tags == null ? new List<string>() : manifest.Tags,
                Manifest = manifest,
                Room = room,
                HasManifest = File.Exists(manifestPath),
                Problem = problem,
                LastEdited = _usage.LastEdited(Path.GetFullPath(directory)) ?? LastWrite(directory, roomPath),
                Glyph = ModelFormatting.Glyph(title),
                CoverBrush = CoverFactory.ForId(Path.GetFileName(directory))
            };

            if (string.IsNullOrEmpty(item.Description))
                item.Description = LocalizationManager.Instance.Get("data.localProject");
            if (room != null)
            {
                item.ZoneCount = room.Zones == null ? 0 : room.Zones.Count;
                item.ObjectCount = room.Objects == null ? 0 : room.Objects.Count;
                item.CameraCount = room.Cameras == null ? 0 : room.Cameras.Count;
            }

            string preview = Path.Combine(directory, "preview.png");
            item.CoverImage = CoverFactory.BuiltIn(manifest);
            if (File.Exists(preview))
            {
                item.PreviewPath = preview;
                item.CoverImage = CoverFactory.LoadImage(preview);
            }

            item.AuthorSettings = AuthorSettingsReader.Read(directory);
            return item;
        }

        private static DateTimeOffset LastWrite(string directory, string preferredFile)
        {
            try
            {
                string path = File.Exists(preferredFile) ? preferredFile : directory;
                return new DateTimeOffset(File.GetLastWriteTime(path));
            }
            catch
            {
                return DateTimeOffset.MinValue;
            }
        }

        private string UniqueDirectory(string stem)
        {
            Directory.CreateDirectory(_paths.ProjectsRoot);
            string candidate = Path.Combine(_paths.ProjectsRoot, stem);
            int suffix = 2;
            while (Directory.Exists(candidate))
            {
                candidate = Path.Combine(_paths.ProjectsRoot, stem + "-" + suffix);
                suffix++;
            }
            return candidate;
        }

        private static string SafeName(string name)
        {
            string value = string.IsNullOrWhiteSpace(name)
                ? LocalizationManager.Instance.Get("data.untitledProject")
                : name.Trim();
            foreach (char invalid in Path.GetInvalidFileNameChars())
                value = value.Replace(invalid, '-');
            value = value.Trim('.', ' ');
            if (value.Length == 0) value = LocalizationManager.Instance.Get("data.untitledProject");
            if (value.Length > 60) value = value.Substring(0, 60);
            return value;
        }

        private void AddPath(string path)
        {
            string full = Path.GetFullPath(path);
            if (!_indexedPaths.Any(existing => string.Equals(existing, full, StringComparison.OrdinalIgnoreCase)))
                _indexedPaths.Add(full);
        }

        private void ReadIndex()
        {
            _indexedPaths.Clear();
            try
            {
                if (!File.Exists(_paths.ProjectsIndexPath)) return;
                var index = JsonSerializer.Deserialize<ProjectIndex>(
                    File.ReadAllText(_paths.ProjectsIndexPath), ShellJson.Compact);
                if (index != null && index.Paths != null)
                    foreach (string path in index.Paths)
                        if (!string.IsNullOrWhiteSpace(path)) AddPath(path);
            }
            catch (Exception ex)
            {
                ShellLog.Error("Could not read projects.json", ex);
            }
        }

        private void SaveIndex()
        {
            try
            {
                _paths.Ensure();
                string temporary = _paths.ProjectsIndexPath + ".tmp-" + Guid.NewGuid().ToString("N");
                File.WriteAllText(temporary, JsonSerializer.Serialize(new ProjectIndex { Paths = _indexedPaths }, ShellJson.Indented));
                File.Move(temporary, _paths.ProjectsIndexPath, true);
            }
            catch (Exception ex)
            {
                ShellLog.Error("Could not write projects.json", ex);
            }
        }
    }
}
