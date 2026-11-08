using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace AIRoom.Packaging
{
    /// <summary>
    /// IPackageSource over an unpacked project or installed package directory.
    /// Paths are exposed with forward slashes exactly like a zip package, and every read is confined
    /// to the source root. Reparse points (symlinks/junctions) are reported but never followed.
    /// </summary>
    public sealed class DirectoryPackageSource : IPackageSource
    {
        private readonly string _root;
        private readonly string _rootWithSeparator;
        private readonly List<PackageEntry> _entries = new List<PackageEntry>();

        public DirectoryPackageSource(string root)
        {
            if (string.IsNullOrEmpty(root)) throw new ArgumentException("root is required", nameof(root));
            _root = Path.GetFullPath(root);
            if (!Directory.Exists(_root))
                throw new PackageException(PackageIssueCodes.PackageUnreadable, "package directory does not exist: " + _root);
            _rootWithSeparator = _root.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal)
                ? _root
                : _root + Path.DirectorySeparatorChar;
            LoadEntries();
        }

        public string Root
        {
            get { return _root; }
        }

        public IReadOnlyList<PackageEntry> Entries
        {
            get { return _entries; }
        }

        public byte[] ReadAllBytes(string path)
        {
            string fullPath = ResolveReadable(path);
            try
            {
                return File.ReadAllBytes(fullPath);
            }
            catch (Exception ex)
            {
                throw new PackageException(PackageIssueCodes.PackageUnreadable,
                    "entry cannot be read: " + path, ex);
            }
        }

        public string ComputeSha256(string path)
        {
            string fullPath = ResolveReadable(path);
            try
            {
                using (var input = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var sha = SHA256.Create())
                {
                    byte[] hash = sha.ComputeHash(input);
                    var text = new StringBuilder(hash.Length * 2);
                    foreach (byte b in hash)
                        text.Append(b.ToString("x2", System.Globalization.CultureInfo.InvariantCulture));
                    return text.ToString();
                }
            }
            catch (Exception ex)
            {
                throw new PackageException(PackageIssueCodes.PackageUnreadable,
                    "entry cannot be hashed: " + path, ex);
            }
        }

        private void LoadEntries()
        {
            try
            {
                foreach (string file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
                {
                    string relative = file.Substring(_rootWithSeparator.Length).Replace('\\', '/');
                    var info = new FileInfo(file);
                    _entries.Add(new PackageEntry
                    {
                        Path = relative,
                        Size = info.Length,
                        CompressedSize = info.Length,
                        IsDirectory = false,
                        IsSymlink = (info.Attributes & FileAttributes.ReparsePoint) != 0
                    });
                }
            }
            catch (Exception ex)
            {
                throw new PackageException(PackageIssueCodes.PackageUnreadable,
                    "the package directory is not readable: " + ex.Message, ex);
            }
        }

        /// <summary>
        /// Resolves a package-relative path without allowing rooted paths, drive letters, "..", or reparse points.
        /// The resolved full path must stay under the source root.
        /// </summary>
        private string ResolveReadable(string path)
        {
            if (!IsSafeRelativePath(path))
                throw new PackageException(PackageIssueCodes.UnsafePath, "path is not safe: " + path);

            string fullPath = Path.GetFullPath(Path.Combine(_root, path.Replace('/', Path.DirectorySeparatorChar)));
            if (!fullPath.StartsWith(_rootWithSeparator, StringComparison.OrdinalIgnoreCase))
                throw new PackageException(PackageIssueCodes.UnsafePath, "path escapes the package root: " + path);
            if (!File.Exists(fullPath) || Directory.Exists(fullPath))
                throw new PackageException(PackageIssueCodes.FileMissing, "entry not found: " + path);
            if ((File.GetAttributes(fullPath) & FileAttributes.ReparsePoint) != 0)
                throw new PackageException(PackageIssueCodes.Symlink, "symbolic links are not allowed: " + path);
            return fullPath;
        }

        private static bool IsSafeRelativePath(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            if (path[0] == '/' || path.IndexOf('\\') >= 0) return false;
            if (path.IndexOf("://", StringComparison.Ordinal) >= 0) return false;
            if (path.Length >= 2 && char.IsLetter(path[0]) && path[1] == ':') return false;
            foreach (char c in path)
                if (c < 0x20 || c == 0x7F) return false;

            string[] segments = path.Split('/');
            foreach (string segment in segments)
                if (segment.Length == 0 || segment == "." || segment == "..") return false;
            return true;
        }
    }
}
