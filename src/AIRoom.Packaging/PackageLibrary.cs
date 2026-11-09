using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using AIRoom.Core;

namespace AIRoom.Packaging
{
    /// <summary>One installed package (package-format.md section 9).</summary>
    public sealed class LibraryEntry
    {
        public string Id { get; set; }
        public string Version { get; set; }
        public string Title { get; set; }
        public string InstalledAt { get; set; }
        public string Source { get; set; }
    }

    /// <summary>{library}/index.json.</summary>
    public sealed class LibraryIndex
    {
        public const string CurrentSchema = "airoom.library/0.1";

        public string Schema { get; set; } = CurrentSchema;
        public List<LibraryEntry> Packages { get; set; } = new List<LibraryEntry>();
    }

    /// <summary>
    /// {library}/{id}/{version}/ plus index.json. Installation validates first, extracts into a staging
    /// directory inside the library and renames it into place; failures leave no partial package.
    /// The library never executes package content.
    /// </summary>
    public sealed class PackageLibrary
    {
        private const string IndexFileName = "index.json";

        private readonly string _root;
        private readonly IJsonCodec _json;
        private readonly IClock _clock;

        public PackageLibrary(string root, IJsonCodec json, IClock clock = null)
        {
            if (string.IsNullOrEmpty(root)) throw new ArgumentException("root is required", nameof(root));
            _root = Path.GetFullPath(root);
            _json = json ?? throw new ArgumentNullException(nameof(json));
            _clock = clock ?? new SystemClock();
        }

        public string Root
        {
            get { return _root; }
        }

        public IReadOnlyList<LibraryEntry> List()
        {
            var entries = new List<LibraryEntry>(ReadIndex().Packages);
            entries.Sort((left, right) =>
            {
                int compare = string.CompareOrdinal(left.Id, right.Id);
                return compare != 0 ? compare : CompareVersions(left.Version, right.Version);
            });
            return entries;
        }

        public LibraryEntry Install(string packagePath)
        {
            return Install(packagePath, false);
        }

        /// <summary>
        /// Installs a package. When the same id and version is already installed, a plain install fails
        /// with <c>already_installed</c> (never a silent overwrite); <paramref name="replace"/> swaps in
        /// the new copy and keeps the previous one until the index has been written.
        /// </summary>
        public LibraryEntry Install(string packagePath, bool replace)
        {
            string packageFullPath = Path.GetFullPath(packagePath);
            using (var source = PackageReader.Open(packageFullPath))
            {
                var issues = new PackageValidator(_json).Validate(source);
                if (issues.Count > 0)
                    throw new PackageException(issues[0].Code, "package failed validation: " + issues[0], issues);

                var manifest = PackageReader.ReadManifest(source, _json);
                string id = manifest.Id;
                string version = manifest.Version;
                string target = Path.Combine(_root, id, version);
                if (Directory.Exists(target) && !replace)
                    throw new PackageException("already_installed", "package " + id + " " + version + " is already installed");

                Directory.CreateDirectory(_root);
                string staging = Path.Combine(_root, ".tmp-" + Guid.NewGuid().ToString("N"));
                string previous = Path.Combine(_root, ".old-" + Guid.NewGuid().ToString("N"));
                bool movedPrevious = false;
                try
                {
                    SafeExtractor.Extract(source, staging);
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    if (Directory.Exists(target))
                    {
                        Directory.Move(target, previous);
                        movedPrevious = true;
                    }
                    Directory.Move(staging, target);
                }
                catch (Exception ex)
                {
                    SafeExtractor.DeleteQuietly(staging);
                    if (movedPrevious && !Directory.Exists(target))
                    {
                        try { Directory.Move(previous, target); }
                        catch (Exception) { }
                    }
                    if (ex is PackageException) throw;
                    throw new PackageException("install_failed", "could not install the package: " + ex.Message, ex);
                }

                var entry = new LibraryEntry
                {
                    Id = id,
                    Version = version,
                    Title = manifest.Title,
                    InstalledAt = _clock.Now.ToString("o", CultureInfo.InvariantCulture),
                    Source = packageFullPath
                };

                try
                {
                    var index = ReadIndex();
                    index.Packages.RemoveAll(p => p.Id == id && p.Version == version);
                    index.Packages.Add(entry);
                    WriteIndex(index);
                }
                catch (Exception ex)
                {
                    SafeExtractor.DeleteQuietly(target);
                    if (movedPrevious)
                    {
                        try { Directory.Move(previous, target); }
                        catch (Exception) { }
                    }
                    if (ex is PackageException) throw;
                    throw new PackageException("install_failed", "could not update index.json: " + ex.Message, ex);
                }

                if (movedPrevious) SafeExtractor.DeleteQuietly(previous);
                return entry;
            }
        }

        public void Uninstall(string id, string version)
        {
            if (string.IsNullOrEmpty(id)) throw new ArgumentException("id is required", nameof(id));
            if (string.IsNullOrEmpty(version)) throw new ArgumentException("version is required", nameof(version));

            var index = ReadIndex();
            index.Packages.RemoveAll(p => string.Equals(p.Id, id, StringComparison.Ordinal) &&
                                          string.Equals(p.Version, version, StringComparison.Ordinal));

            string target = Path.Combine(_root, id, version);
            if (Directory.Exists(target)) Directory.Delete(target, true);

            string idDirectory = Path.Combine(_root, id);
            if (Directory.Exists(idDirectory) && !Directory.EnumerateFileSystemEntries(idDirectory).Any()) Directory.Delete(idDirectory);

            WriteIndex(index);
        }

        /// <summary>The highest installed version when version is null.</summary>
        public LibraryEntry Open(string id, string version = null)
        {
            var index = ReadIndex();
            LibraryEntry best = null;
            foreach (var entry in index.Packages)
            {
                if (entry == null || !string.Equals(entry.Id, id, StringComparison.Ordinal)) continue;
                if (version != null)
                {
                    if (string.Equals(entry.Version, version, StringComparison.Ordinal)) return entry;
                    continue;
                }
                if (best == null || CompareVersions(entry.Version, best.Version) > 0) best = entry;
            }

            if (version != null)
                throw new PackageException("not_installed", "package " + id + " " + version + " is not installed");
            if (best == null)
                throw new PackageException("not_installed", "package " + id + " is not installed");
            return best;
        }

        public string OpenPath(string id, string version = null)
        {
            var entry = Open(id, version);
            return Path.Combine(_root, entry.Id, entry.Version);
        }

        private LibraryIndex ReadIndex()
        {
            string path = Path.Combine(_root, IndexFileName);
            if (!File.Exists(path)) return new LibraryIndex();
            try
            {
                var index = _json.Deserialize<LibraryIndex>(File.ReadAllText(path));
                if (index == null) return new LibraryIndex();
                if (index.Packages == null) index.Packages = new List<LibraryEntry>();
                return index;
            }
            catch (Exception ex)
            {
                throw new PackageException("index_invalid", "index.json is not valid: " + ex.Message, ex);
            }
        }

        private void WriteIndex(LibraryIndex index)
        {
            Directory.CreateDirectory(_root);
            string path = Path.Combine(_root, IndexFileName);
            string temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
            File.WriteAllText(temporary, _json.Serialize(index), new UTF8Encoding(false));
            if (File.Exists(path))
                File.Replace(temporary, path, null);
            else
                File.Move(temporary, path);
        }

        private static int CompareVersions(string left, string right)
        {
            if (string.Equals(left, right, StringComparison.Ordinal)) return 0;
            var l = ParseVersion(left);
            var r = ParseVersion(right);
            int compare = l.Major.CompareTo(r.Major);
            if (compare != 0) return compare;
            compare = l.Minor.CompareTo(r.Minor);
            if (compare != 0) return compare;
            compare = l.Patch.CompareTo(r.Patch);
            if (compare != 0) return compare;
            if (l.PreRelease == null && r.PreRelease == null) return 0;
            if (l.PreRelease == null) return 1;
            if (r.PreRelease == null) return -1;
            return string.CompareOrdinal(l.PreRelease, r.PreRelease);
        }

        private static (int Major, int Minor, int Patch, string PreRelease) ParseVersion(string version)
        {
            if (string.IsNullOrEmpty(version)) return (0, 0, 0, null);
            string core = version;
            string preRelease = null;
            int dash = version.IndexOf('-');
            if (dash >= 0)
            {
                core = version.Substring(0, dash);
                preRelease = version.Substring(dash + 1);
            }

            var parts = core.Split('.');
            return (ParseNumber(parts, 0), ParseNumber(parts, 1), ParseNumber(parts, 2), preRelease);
        }

        private static int ParseNumber(string[] parts, int index)
        {
            int value;
            return index < parts.Length && int.TryParse(parts[index], NumberStyles.None, CultureInfo.InvariantCulture, out value)
                ? value
                : 0;
        }
    }
}
