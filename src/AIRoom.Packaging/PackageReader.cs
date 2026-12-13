using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using AIRoom.Core;

namespace AIRoom.Packaging
{
    /// <summary>
    /// IPackageSource over a zip archive. The archive is never extracted: entries are read on demand.
    /// Opening a corrupt archive raises PackageException("package_unreadable").
    /// </summary>
    public sealed class ZipPackageSource : IPackageSource, IDisposable
    {
        private readonly ZipArchive _archive;
        private readonly Stream _stream;
        private readonly bool _leaveOpen;
        private readonly List<PackageEntry> _entries = new List<PackageEntry>();
        private readonly Dictionary<string, ZipArchiveEntry> _byPath = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
        private bool _disposed;

        public ZipPackageSource(string path)
        {
            try
            {
                _stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                _archive = new ZipArchive(_stream, ZipArchiveMode.Read, true);
                _leaveOpen = false;
            }
            catch (Exception ex)
            {
                DisposeQuietly();
                throw new PackageException(PackageIssueCodes.PackageUnreadable,
                    "the package is not a readable zip archive: " + ex.Message, ex);
            }
            LoadEntries();
        }

        public ZipPackageSource(Stream stream)
        {
            try
            {
                if (stream == null) throw new ArgumentNullException(nameof(stream));
                // ZipArchive also buffers non-seekable sources. Own that buffer here
                // so the same directory bytes are available for the stored-size check.
                _leaveOpen = stream.CanSeek;
                _stream = _leaveOpen ? stream : new MemoryStream();
                if (!_leaveOpen)
                {
                    stream.CopyTo(_stream);
                    _stream.Position = 0;
                }
                _archive = new ZipArchive(_stream, ZipArchiveMode.Read, true);
            }
            catch (Exception ex)
            {
                DisposeQuietly();
                throw new PackageException(PackageIssueCodes.PackageUnreadable,
                    "the package is not a readable zip archive: " + ex.Message, ex);
            }
            LoadEntries();
        }

        public IReadOnlyList<PackageEntry> Entries
        {
            get { return _entries; }
        }

        public byte[] ReadAllBytes(string path)
        {
            var entry = Find(path);
            if (entry == null) throw new IOException("entry not found: " + path);
            try
            {
                byte[] bytes;
                using (var input = entry.Open())
                using (var output = new MemoryStream())
                {
                    input.CopyTo(output);
                    bytes = output.ToArray();
                }
                VerifyLength(entry, bytes.Length, path);
                return bytes;
            }
            catch (InvalidDataException ex)
            {
                throw new PackageException(PackageIssueCodes.PackageUnreadable,
                    "entry cannot be decompressed: " + path, ex);
            }
        }

        public string ComputeSha256(string path)
        {
            var entry = Find(path);
            if (entry == null) throw new IOException("entry not found: " + path);
            try
            {
                byte[] hash;
                long total = 0;
                using (var input = entry.Open())
                using (var sha = SHA256.Create())
                {
                    var buffer = new byte[81920];
                    int read;
                    while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        sha.TransformBlock(buffer, 0, read, null, 0);
                        total += read;
                    }
                    sha.TransformFinalBlock(buffer, 0, 0);
                    hash = sha.Hash;
                }
                VerifyLength(entry, total, path);
                var text = new StringBuilder(hash.Length * 2);
                foreach (var b in hash) text.Append(b.ToString("x2", System.Globalization.CultureInfo.InvariantCulture));
                return text.ToString();
            }
            catch (InvalidDataException ex)
            {
                throw new PackageException(PackageIssueCodes.PackageUnreadable,
                    "entry cannot be decompressed: " + path, ex);
            }
        }

        private static void VerifyLength(ZipArchiveEntry entry, long actual, string path)
        {
            if (entry.Length >= 0 && actual != entry.Length)
                throw new PackageException(PackageIssueCodes.PackageUnreadable,
                    "entry size does not match the archive directory: " + path);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_archive != null) _archive.Dispose();
            if (!_leaveOpen && _stream != null) _stream.Dispose();
        }

        private void LoadEntries()
        {
            try
            {
                ZipStoredSizes.Validate(_stream, _archive.Entries);
                foreach (var entry in _archive.Entries)
                {
                    string path = entry.FullName;
                    _entries.Add(new PackageEntry
                    {
                        Path = path,
                        Size = entry.Length,
                        CompressedSize = entry.CompressedLength,
                        IsDirectory = path.EndsWith("/", StringComparison.Ordinal),
                        IsSymlink = IsSymlink(entry)
                    });
                    if (!_byPath.ContainsKey(path)) _byPath.Add(path, entry);
                }
            }
            catch (Exception ex)
            {
                DisposeQuietly();
                throw new PackageException(PackageIssueCodes.PackageUnreadable,
                    "the package directory is not readable: " + ex.Message, ex);
            }
        }

        private ZipArchiveEntry Find(string path)
        {
            if (path == null) return null;
            ZipArchiveEntry entry;
            return _byPath.TryGetValue(path, out entry) ? entry : null;
        }

        private static bool IsSymlink(ZipArchiveEntry entry)
        {
            int mode = (entry.ExternalAttributes >> 16) & 0xFFFF;
            return (mode & 0xF000) == 0xA000;
        }

        private void DisposeQuietly()
        {
            try
            {
                if (_archive != null) _archive.Dispose();
            }
            catch (Exception)
            {
            }
            try
            {
                if (!_leaveOpen && _stream != null) _stream.Dispose();
            }
            catch (Exception)
            {
            }
        }
    }

    /// <summary>Opens package archives, reads their manifests/rooms, and imports them safely.</summary>
    public static class PackageReader
    {
        private const string ScenePath = "scene.airoom.json";

        public static ZipPackageSource Open(string path)
        {
            return new ZipPackageSource(path);
        }

        public static PackageManifest ReadManifest(IPackageSource source, IJsonCodec json)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (json == null) throw new ArgumentNullException(nameof(json));

            PackageEntry entry = null;
            foreach (var candidate in source.Entries)
                if (candidate != null && !candidate.IsDirectory && string.Equals(candidate.Path, "manifest.airoom.json", StringComparison.Ordinal))
                {
                    entry = candidate;
                    break;
                }

            if (entry == null) throw new PackageException(PackageIssueCodes.ManifestMissing, "manifest.airoom.json is missing");
            try
            {
                var manifest = json.Deserialize<PackageManifest>(Encoding.UTF8.GetString(source.ReadAllBytes(entry.Path)));
                if (manifest == null) throw new PackageException(PackageIssueCodes.ManifestInvalid, "manifest.airoom.json is null");
                return manifest;
            }
            catch (PackageException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new PackageException(PackageIssueCodes.ManifestInvalid, "manifest.airoom.json is not valid: " + ex.Message, ex);
            }
        }

        public static RoomDefinition ReadRoom(IPackageSource source, PackageManifest manifest, IJsonCodec json)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (manifest == null) throw new ArgumentNullException(nameof(manifest));
            if (json == null) throw new ArgumentNullException(nameof(json));

            string roomPath = manifest.Entry == null ? null : manifest.Entry.Room;
            if (string.IsNullOrEmpty(roomPath))
                throw new PackageException(PackageIssueCodes.EntryMissing, "the manifest has no room entry");
            try
            {
                var room = json.Deserialize<RoomDefinition>(Encoding.UTF8.GetString(source.ReadAllBytes(roomPath)));
                if (room == null) throw new PackageException(PackageIssueCodes.RoomInvalid, "room.airoom.json is null");
                return room;
            }
            catch (PackageException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new PackageException(PackageIssueCodes.RoomInvalid, "room.airoom.json is not valid: " + ex.Message, ex);
            }
        }

        /// <summary>
        /// Reads the optional scene composition document. A package without scene.airoom.json returns null
        /// (room schema v0.1 packages are still playable). Malformed JSON raises package_unreadable-style
        /// errors via <see cref="PackageException"/> with the scene_invalid code.
        /// </summary>
        public static SceneDefinition ReadScene(IPackageSource source, IJsonCodec json)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (json == null) throw new ArgumentNullException(nameof(json));

            PackageEntry entry = null;
            foreach (var candidate in source.Entries)
                if (candidate != null && !candidate.IsDirectory && string.Equals(candidate.Path, ScenePath, StringComparison.Ordinal))
                {
                    entry = candidate;
                    break;
                }

            if (entry == null) return null;
            try
            {
                var scene = json.Deserialize<SceneDefinition>(Encoding.UTF8.GetString(source.ReadAllBytes(entry.Path)));
                if (scene == null) throw new PackageException(PackageIssueCodes.SceneInvalid, "scene.airoom.json is null");
                return scene;
            }
            catch (PackageException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new PackageException(PackageIssueCodes.SceneInvalid, "scene.airoom.json is not valid: " + ex.Message, ex);
            }
        }

        /// <summary>Opens the archive and validates it; a corrupt archive becomes a package_unreadable issue instead of an exception.</summary>
        public static List<PackageIssue> ValidateArchive(string path, IJsonCodec json, PackageValidationOptions options = null, PackageLimits limits = null)
        {
            try
            {
                using (var source = Open(path))
                {
                    return new PackageValidator(json, limits).Validate(source, options);
                }
            }
            catch (Exception ex)
            {
                return new List<PackageIssue>
                {
                    new PackageIssue
                    {
                        Code = PackageIssueCodes.PackageUnreadable,
                        Path = null,
                        Message = "the package is not readable: " + ex.Message
                    }
                };
            }
        }

        /// <summary>Validates the archive, then extracts it to a project folder. The target must not exist.</summary>
        public static void Import(string packagePath, string projectDirectory, IJsonCodec json, PackageLimits limits = null)
        {
            string target = Path.GetFullPath(projectDirectory);
            if (Directory.Exists(target) || File.Exists(target))
                throw new PackageException("target_exists", "the target already exists: " + target);

            using (var source = Open(packagePath))
            {
                var issues = new PackageValidator(json, limits).Validate(source);
                if (issues.Count > 0)
                    throw new PackageException(issues[0].Code, "package failed validation: " + issues[0], issues);

                string staging = target + ".tmp-" + Guid.NewGuid().ToString("N");
                try
                {
                    SafeExtractor.Extract(source, staging);
                }
                catch (Exception ex)
                {
                    SafeExtractor.DeleteQuietly(staging);
                    if (ex is PackageException) throw;
                    throw new PackageException("extract_failed", "could not extract the package: " + ex.Message, ex);
                }

                try
                {
                    string parent = Path.GetDirectoryName(target);
                    if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                    Directory.Move(staging, target);
                }
                catch (Exception ex)
                {
                    SafeExtractor.DeleteQuietly(staging);
                    throw new PackageException("extract_failed", "could not create the project folder: " + ex.Message, ex);
                }
            }
        }
    }

    /// <summary>Extraction that treats every archive path as hostile. Targets must stay under the destination root.</summary>
    internal static class SafeExtractor
    {
        public static void Extract(IPackageSource source, string targetDirectory)
        {
            string root = TrimSeparator(Path.GetFullPath(targetDirectory));
            Directory.CreateDirectory(root);
            string prefix = root + Path.DirectorySeparatorChar;
            var comparison = Path.DirectorySeparatorChar == '\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

            foreach (var entry in source.Entries)
            {
                if (entry == null) continue;
                if (entry.IsSymlink)
                    throw new PackageException(PackageIssueCodes.Symlink, "symbolic links cannot be extracted: " + entry.Path);
                if (!PackageValidator.IsSafePath(entry.Path))
                    throw new PackageException(PackageIssueCodes.UnsafePath, "unsafe path cannot be extracted: " + entry.Path);

                string relative = entry.Path.Replace('/', Path.DirectorySeparatorChar);
                string destination = TrimSeparator(Path.GetFullPath(Path.Combine(root, relative)));
                if (!string.Equals(destination, root, comparison) && !destination.StartsWith(prefix, comparison))
                    throw new PackageException(PackageIssueCodes.UnsafePath, "path escapes the target directory: " + entry.Path);

                if (entry.IsDirectory)
                {
                    Directory.CreateDirectory(destination);
                    continue;
                }

                string parent = Path.GetDirectoryName(destination);
                if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                File.WriteAllBytes(destination, source.ReadAllBytes(entry.Path));
            }
        }

        public static void DeleteQuietly(string directory)
        {
            try
            {
                if (Directory.Exists(directory)) Directory.Delete(directory, true);
            }
            catch (Exception)
            {
            }
        }

        private static string TrimSeparator(string path)
        {
            return path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
    }
}
