using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using AIRoom.Core;
using AIRoom.Packaging;
using AIRoom.Settings;
using AIRoom.Shell.Localization;

namespace AIRoom.Shell.Data
{
    public sealed class LibraryService
    {
        private readonly AppPaths _paths;
        private readonly UsageStore _usage;
        private readonly ShellJsonCodec _json = new ShellJsonCodec();
        private readonly PackageLibrary _library;

        public LibraryService(AppPaths paths, UsageStore usage)
        {
            _paths = paths ?? throw new ArgumentNullException(nameof(paths));
            _usage = usage ?? throw new ArgumentNullException(nameof(usage));
            _library = new PackageLibrary(paths.LibraryRoot, _json);
        }

        public string LastSeedError { get; private set; }

        public IReadOnlyList<LibraryItem> Load()
        {
            var items = new List<LibraryItem>();
            IReadOnlyList<LibraryEntry> entries;
            try
            {
                entries = _library.List();
            }
            catch (Exception ex)
            {
                ShellLog.Error("Could not read the package library", ex);
                return items;
            }

            // One card per package id; PackageLibrary.List is sorted by id then version.
            foreach (var group in entries.GroupBy(entry => entry.Id, StringComparer.Ordinal))
            {
                var entry = group.Last();
                try
                {
                    items.Add(ReadEntry(entry));
                }
                catch (Exception ex)
                {
                    ShellLog.Error("Could not read installed package " + entry.Id, ex);
                }
            }

            return items
                .OrderBy(item => item.Title, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }

        public LibraryEntry Install(string packagePath)
        {
            ValidateAuthorSettings(packagePath);
            return _library.Install(packagePath);
        }

        /// <summary>
        /// Author-declaration errors block installation (settings.md section 7.5). The package validator
        /// lives in the netstandard Packaging assembly and cannot read settings, so the shell checks the
        /// archive entry before handing it to the library.
        /// </summary>
        private static void ValidateAuthorSettings(string packagePath)
        {
            try
            {
                using (var archive = ZipFile.OpenRead(packagePath))
                {
                    var entry = archive.GetEntry(AuthorSettingsValidator.FileName);
                    if (entry == null) return;
                    if (entry.Length > 512 * 1024)
                        throw new PackageException("settings_invalid",
                            LocalizationManager.Instance.Get("data.settingsTooLarge"));

                    string text;
                    using (var reader = new StreamReader(entry.Open(), Encoding.UTF8, true))
                        text = reader.ReadToEnd();

                    var validation = AuthorSettingsValidator.Validate(text);
                    if (!validation.HasErrors) return;

                    var message = new StringBuilder(LocalizationManager.Instance.Get("data.settingsInvalidImport"));
                    foreach (var issue in validation.Errors.Take(8))
                        message.AppendLine().Append(LocalizationManager.Instance.Format("data.settingsIssueLine",
                            ("code", issue.Code), ("message", issue.Message)));
                    throw new PackageException("settings_invalid", message.ToString());
                }
            }
            catch (PackageException)
            {
                throw;
            }
            catch (InvalidDataException ex)
            {
                throw new PackageException("invalid_archive",
                    LocalizationManager.Instance.Format("data.archiveUnreadable", ("message", ex.Message)), ex);
            }
        }

        public void Uninstall(LibraryItem item)
        {
            _library.Uninstall(item.Id, item.Version);
            _usage.ForgetRoom(item.Id);
        }

        public string InstalledDirectory(LibraryItem item)
        {
            return _library.OpenPath(item.Id, item.Version);
        }

        public bool SeedIfNeeded()
        {
            if (File.Exists(_paths.InitializedPath)) return false;

            _paths.Ensure();
            bool seeded = false;
            try
            {
                if (Directory.Exists(_paths.SeedRoot))
                {
                    string projectDirectory = Path.Combine(_paths.ProjectsRoot, "studio_01");
                    if (!Directory.Exists(projectDirectory))
                    {
                        CopyDirectory(_paths.SeedRoot, projectDirectory);
                    }

                    if (_library.List().Count == 0)
                    {
                        string packagePath = Path.Combine(Path.GetTempPath(), "airoom-seed-" + Guid.NewGuid().ToString("N") + ".airoom");
                        try
                        {
                            new PackageBuilder(_json).Build(projectDirectory, packagePath);
                            Install(packagePath);
                            seeded = true;
                        }
                        finally
                        {
                            try { if (File.Exists(packagePath)) File.Delete(packagePath); }
                            catch { }
                        }
                    }
                }
                else
                {
                    LastSeedError = LocalizationManager.Instance.Get("data.seedRoomMissing");
                    ShellLog.Error(LastSeedError + " " + _paths.SeedRoot);
                }
            }
            catch (Exception ex)
            {
                LastSeedError = ex.Message;
                ShellLog.Error("Could not seed the sample room", ex);
            }
            finally
            {
                try
                {
                    Directory.CreateDirectory(_paths.Root);
                    File.WriteAllText(_paths.InitializedPath, DateTimeOffset.Now.ToString("o"));
                }
                catch (Exception ex)
                {
                    ShellLog.Error("Could not write the first-run marker", ex);
                }
            }

            return seeded;
        }

        private LibraryItem ReadEntry(LibraryEntry entry)
        {
            string directory = _library.OpenPath(entry.Id, entry.Version);
            string manifestPath = Path.Combine(directory, "manifest.airoom.json");
            PackageManifest manifest = null;
            if (File.Exists(manifestPath))
            {
                try { manifest = ShellJson.Read<PackageManifest>(manifestPath); }
                catch (Exception ex) { ShellLog.Error("Could not parse " + manifestPath, ex); }
            }

            var item = new LibraryItem
            {
                Id = entry.Id,
                Version = entry.Version,
                Title = manifest == null || string.IsNullOrEmpty(manifest.Title) ? entry.Title ?? entry.Id : manifest.Title,
                Author = manifest == null || manifest.Author == null ? null : manifest.Author.Name,
                Description = manifest == null ? null : manifest.Description,
                License = manifest == null || manifest.License == null ? null : manifest.License.Id,
                Rating = manifest == null ? null : manifest.Rating,
                Kind = manifest == null ? PackageKinds.Room : manifest.Kind,
                Tags = manifest == null || manifest.Tags == null ? new List<string>() : manifest.Tags,
                PackagePath = directory,
                Entry = entry,
                Manifest = manifest,
                InstalledAt = ParseTimestamp(entry.InstalledAt),
                LastPlayed = _usage.LastPlayed(entry.Id),
                SizeBytes = ModelFormatting.DirectorySize(directory)
            };

            if (string.IsNullOrEmpty(item.Description))
                item.Description = LocalizationManager.Instance.Get("data.roomNoDescription");
            item.Glyph = ModelFormatting.Glyph(item.Title);
            item.CoverBrush = CoverFactory.ForId(item.Id);
            string preview = Path.Combine(directory, "preview.png");
            if (File.Exists(preview))
            {
                item.PreviewPath = preview;
                item.CoverImage = CoverFactory.LoadImage(preview);
            }

            string roomFile = manifest != null && manifest.Entry != null && !string.IsNullOrEmpty(manifest.Entry.Room)
                ? manifest.Entry.Room
                : "room.airoom.json";
            string roomPath = Path.Combine(directory, roomFile.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(roomPath))
            {
                try
                {
                    item.Room = ShellJson.Read<RoomDefinition>(roomPath);
                    if (item.Room != null)
                    {
                        item.ZoneCount = item.Room.Zones == null ? 0 : item.Room.Zones.Count;
                        item.ObjectCount = item.Room.Objects == null ? 0 : item.Room.Objects.Count;
                        item.CameraCount = item.Room.Cameras == null ? 0 : item.Room.Cameras.Count;
                        item.AnchorCount = item.Room.Objects == null
                            ? 0
                            : item.Room.Objects.Where(o => o != null && o.Anchors != null).Sum(o => o.Anchors.Count);
                        if (string.IsNullOrEmpty(item.Title) || item.Title == entry.Id)
                            item.Title = item.Room.Name;
                        item.Glyph = ModelFormatting.Glyph(item.Title);
                    }
                }
                catch (Exception ex)
                {
                    ShellLog.Error("Could not parse room " + roomPath, ex);
                }
            }

            item.AuthorSettings = AuthorSettingsReader.Read(directory);
            return item;
        }

        private static DateTimeOffset? ParseTimestamp(string value)
        {
            DateTimeOffset parsed;
            return DateTimeOffset.TryParse(value, out parsed) ? parsed : (DateTimeOffset?)null;
        }

        public static void CopyDirectory(string source, string target)
        {
            Directory.CreateDirectory(target);
            foreach (string directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(source, directory);
                Directory.CreateDirectory(Path.Combine(target, relative));
            }
            foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(source, file);
                string destination = Path.Combine(target, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(destination));
                File.Copy(file, destination, false);
            }
        }
    }
}
