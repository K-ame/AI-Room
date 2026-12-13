using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace AIRoom.Packaging
{
    /// <summary>
    /// Exports a project folder to a deterministic .airoom (package-format.md sections 3 and 7).
    /// Entries are sorted by ordinal path, timestamps are fixed and the archive is validated before it is published.
    /// </summary>
    public sealed class PackageBuilder
    {
        private const string ManifestPath = "manifest.airoom.json";
        private const string CreditsPath = "CREDITS.md";
        private static readonly DateTimeOffset FixedTimestamp = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);

        private readonly IJsonCodec _json;
        private readonly PackageValidator _validator;

        public PackageBuilder(IJsonCodec json, PackageValidator validator = null)
        {
            _json = json ?? throw new ArgumentNullException(nameof(json));
            _validator = validator ?? new PackageValidator(json);
        }

        /// <summary>Raised for every file written to the temporary archive (progress/diagnostics).</summary>
        public event Action<string> FileWriting;

        /// <summary>
        /// Builds the package; on any failure no output file is left behind. <paramref name="extraFiles"/>
        /// adds generated files (currently the runtime clip map) without writing them into the project folder.
        /// </summary>
        public void Build(string projectDirectory, string outputPath,
            IReadOnlyDictionary<string, byte[]> extraFiles = null)
        {
            string projectRoot = Path.GetFullPath(projectDirectory);
            if (!Directory.Exists(projectRoot))
                throw new PackageBuildException("project directory does not exist: " + projectRoot);

            string outputFull = Path.GetFullPath(outputPath);
            string outputDirectory = Path.GetDirectoryName(outputFull);
            if (string.IsNullOrEmpty(outputDirectory) || !Directory.Exists(outputDirectory))
                throw new PackageBuildException("output directory does not exist: " + outputDirectory);

            PackageManifest manifest = ReadManifest(projectRoot);
            var files = CollectFiles(projectRoot, outputFull);
            var extras = NormalizeExtras(extraFiles, files);
            CheckModelLicenses(manifest, files);
            manifest.Files = BuildFileList(files, extras);
            byte[] manifestBytes = Encoding.UTF8.GetBytes(_json.Serialize(manifest));

            string temporary = outputFull + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                WriteArchive(temporary, files, extras, manifestBytes);

                var issues = PackageReader.ValidateArchive(temporary, _json, new PackageValidationOptions { ForDistribution = true });
                if (issues.Count > 0)
                    throw new PackageBuildException("export did not pass validation: " + issues[0], issues);

                Publish(temporary, outputFull);
                temporary = null;
            }
            finally
            {
                DeleteFileQuietly(temporary);
            }
        }

        /// <summary>
        /// Writes an unpacked package directory from a project folder for local preview (editor playtest).
        /// It applies the same file-collection rules and manifest regeneration as <see cref="Build"/>, but skips
        /// the distribution-only licence checks, and callers may replace individual file contents with unsaved
        /// editor state. The output directory is recreated and must not overlap the project directory.
        /// </summary>
        public void BuildDirectory(string projectDirectory, string outputDirectory,
            IReadOnlyDictionary<string, byte[]> overrides = null)
        {
            string projectRoot = Path.GetFullPath(projectDirectory);
            if (!Directory.Exists(projectRoot))
                throw new PackageBuildException("project directory does not exist: " + projectRoot);

            string outputFull = Path.GetFullPath(outputDirectory);
            if (IsSameOrInside(projectRoot, outputFull) || IsSameOrInside(outputFull, projectRoot))
                throw new PackageBuildException("preview output must be outside the project directory: " + outputFull);

            var replacements = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            if (overrides != null)
            {
                foreach (var pair in overrides)
                {
                    if (!IsSafePackagePath(pair.Key))
                        throw new PackageBuildException("override path is not a safe package path: " + pair.Key);
                    if (string.Equals(pair.Key, ManifestPath, StringComparison.Ordinal))
                        throw new PackageBuildException("the manifest cannot be overridden");
                    replacements[pair.Key] = pair.Value ?? Array.Empty<byte>();
                }
            }

            PackageManifest manifest = ReadManifest(projectRoot);
            var files = CollectFiles(projectRoot, null);
            foreach (var pair in replacements) files[pair.Key] = null;

            if (Directory.Exists(outputFull)) Directory.Delete(outputFull, true);
            Directory.CreateDirectory(outputFull);
            try
            {
                foreach (var pair in files)
                {
                    string target = Path.Combine(outputFull, pair.Key.Replace('/', Path.DirectorySeparatorChar));
                    string directory = Path.GetDirectoryName(target);
                    if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                    if (pair.Value != null) File.Copy(pair.Value, target, true);
                    else File.WriteAllBytes(target, replacements[pair.Key]);
                }

                var written = new SortedDictionary<string, string>(StringComparer.Ordinal);
                foreach (string file in Directory.EnumerateFiles(outputFull, "*", SearchOption.AllDirectories))
                {
                    string relative = Path.GetRelativePath(outputFull, file).Replace(Path.DirectorySeparatorChar, '/');
                    if (string.Equals(relative, ManifestPath, StringComparison.Ordinal)) continue;
                    written[relative] = file;
                }
                manifest.Files = BuildFileList(written);
                File.WriteAllText(Path.Combine(outputFull, ManifestPath), _json.Serialize(manifest), new UTF8Encoding(false));

                var issues = _validator.Validate(new DirectoryPackageSource(outputFull),
                    new PackageValidationOptions { ForDistribution = false });
                if (issues.Count > 0)
                    throw new PackageBuildException("preview package did not pass validation: " + issues[0], issues);
            }
            catch
            {
                DeleteDirectoryQuietly(outputFull);
                throw;
            }
        }

        private static bool IsSameOrInside(string root, string path)
        {
            string rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string pathFull = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return string.Equals(pathFull, rootFull, StringComparison.OrdinalIgnoreCase)
                || pathFull.StartsWith(rootFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsSafePackagePath(string path)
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

        private static void DeleteDirectoryQuietly(string path)
        {
            try
            {
                if (Directory.Exists(path)) Directory.Delete(path, true);
            }
            catch (Exception)
            {
            }
        }

        private PackageManifest ReadManifest(string projectRoot)
        {
            string path = Path.Combine(projectRoot, ManifestPath);
            if (!File.Exists(path))
                throw new PackageBuildException("manifest.airoom.json is missing from the project");
            try
            {
                var manifest = _json.Deserialize<PackageManifest>(File.ReadAllText(path));
                if (manifest == null) throw new PackageBuildException("manifest.airoom.json is null");
                return manifest;
            }
            catch (PackageBuildException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new PackageBuildException("manifest.airoom.json is not valid: " + ex.Message, ex);
            }
        }

        private static SortedDictionary<string, string> CollectFiles(string projectRoot, string outputPath)
        {
            var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
            string outputFull = string.IsNullOrEmpty(outputPath) ? null : Path.GetFullPath(outputPath);
            string outputTemporary = outputFull == null ? null : outputFull + ".tmp-";
            foreach (var file in Directory.EnumerateFiles(projectRoot, "*", SearchOption.AllDirectories))
            {
                string full = Path.GetFullPath(file);
                // A package exported into the project folder (or a leftover temporary) must never be
                // packed into the next export.
                if (outputFull != null &&
                    (string.Equals(full, outputFull, StringComparison.OrdinalIgnoreCase) ||
                     full.StartsWith(outputTemporary, StringComparison.OrdinalIgnoreCase)))
                    continue;

                string relative = Path.GetRelativePath(projectRoot, file).Replace(Path.DirectorySeparatorChar, '/');
                if (relative.StartsWith(".airoom-editor/", StringComparison.OrdinalIgnoreCase)) continue;
                if (relative.StartsWith(".git/", StringComparison.OrdinalIgnoreCase)) continue;
                files[relative] = file;
            }
            return files;
        }

        /// <summary>Generated files win over a stale copy left in the project folder.</summary>
        private static Dictionary<string, byte[]> NormalizeExtras(IReadOnlyDictionary<string, byte[]> extraFiles,
            SortedDictionary<string, string> files)
        {
            var extras = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            if (extraFiles == null) return extras;
            foreach (var pair in extraFiles)
            {
                if (!IsSafePackagePath(pair.Key))
                    throw new PackageBuildException("extra file path is not a safe package path: " + pair.Key);
                if (string.Equals(pair.Key, ManifestPath, StringComparison.Ordinal))
                    throw new PackageBuildException("the manifest cannot be generated as an extra file");
                extras[pair.Key] = pair.Value ?? Array.Empty<byte>();
                files.Remove(pair.Key);
            }
            return extras;
        }

        private static List<PackageFile> BuildFileList(SortedDictionary<string, string> files)
        {
            return BuildFileList(files, new Dictionary<string, byte[]>(StringComparer.Ordinal));
        }

        private static List<PackageFile> BuildFileList(SortedDictionary<string, string> files,
            Dictionary<string, byte[]> extras)
        {
            var keys = new SortedSet<string>(files.Keys, StringComparer.Ordinal);
            keys.UnionWith(extras.Keys);

            var list = new List<PackageFile>();
            foreach (string key in keys)
            {
                if (string.Equals(key, ManifestPath, StringComparison.Ordinal)) continue;
                byte[] bytes;
                if (extras.TryGetValue(key, out bytes))
                {
                    list.Add(new PackageFile { Path = key, Sha256 = ComputeHash(bytes), Size = bytes.Length });
                    continue;
                }
                list.Add(new PackageFile
                {
                    Path = key,
                    Sha256 = ComputeHash(files[key]),
                    Size = new FileInfo(files[key]).Length
                });
            }
            return list;
        }

        private static string ComputeHash(string filePath)
        {
            using (var stream = File.OpenRead(filePath))
            {
                return ComputeHash(stream);
            }
        }

        private static string ComputeHash(byte[] bytes)
        {
            using (var sha = SHA256.Create())
            {
                return ToHex(sha.ComputeHash(bytes));
            }
        }

        private static string ComputeHash(Stream stream)
        {
            using (var sha = SHA256.Create())
            {
                return ToHex(sha.ComputeHash(stream));
            }
        }

        private static string ToHex(byte[] hash)
        {
            var text = new StringBuilder(hash.Length * 2);
            foreach (var b in hash) text.Append(b.ToString("x2", System.Globalization.CultureInfo.InvariantCulture));
            return text.ToString();
        }

        private static void CheckModelLicenses(PackageManifest manifest, SortedDictionary<string, string> files)
        {
            if (manifest.Models == null || manifest.Models.Count == 0) return;
            string credits = files.TryGetValue(CreditsPath, out string path) ? File.ReadAllText(path) : null;
            var issues = ModelIssues(manifest.Models, credits);
            if (issues.Count > 0)
                throw new PackageBuildException("export blocked: " + issues[0].Message, issues);
        }

        /// <summary>Preflight the same models that will ship, including characters not currently displayed.</summary>
        public static IReadOnlyList<PackageIssue> ModelIssues(IEnumerable<ModelLicense> models, string credits)
        {
            var issues = new List<PackageIssue>();
            if (models == null) return issues;
            foreach (var model in models)
            {
                if (model == null) continue;
                if (model.AllowRedistribution != true)
                    issues.Add(new PackageIssue
                    {
                        Code = PackageIssueCodes.RedistributionForbidden,
                        Path = model.Path,
                        Message = "model does not allow redistribution"
                    });

                if (string.Equals(model.CreditNotation, "required", StringComparison.OrdinalIgnoreCase) &&
                    !HasCredits(model, credits))
                    issues.Add(new PackageIssue
                    {
                        Code = PackageIssueCodes.CreditsMissing,
                        Path = CreditsPath,
                        Message = "CREDITS.md is required and must credit " + (model.Name ?? model.Path ?? "the model")
                    });
            }

            return issues;
        }

        private static bool HasCredits(ModelLicense model, string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            if (!string.IsNullOrEmpty(model.Name) && text.IndexOf(model.Name, StringComparison.Ordinal) >= 0) return true;
            if (model.Authors != null)
                foreach (var author in model.Authors)
                    if (!string.IsNullOrEmpty(author) && text.IndexOf(author, StringComparison.Ordinal) >= 0) return true;
            return false;
        }

        private void WriteArchive(string temporaryPath, SortedDictionary<string, string> files,
            Dictionary<string, byte[]> extras, byte[] manifestBytes)
        {
            var keys = new SortedSet<string>(files.Keys, StringComparer.Ordinal);
            keys.UnionWith(extras.Keys);

            using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                bool manifestWritten = false;
                foreach (string key in keys)
                {
                    if (string.Equals(key, ManifestPath, StringComparison.Ordinal)) continue;
                    if (!manifestWritten && string.CompareOrdinal(ManifestPath, key) < 0)
                    {
                        WriteEntry(archive, ManifestPath, manifestBytes);
                        manifestWritten = true;
                    }

                    byte[] bytes;
                    if (extras.TryGetValue(key, out bytes)) WriteEntry(archive, key, bytes);
                    else WriteEntryFromFile(archive, key, files[key]);
                }
                if (!manifestWritten) WriteEntry(archive, ManifestPath, manifestBytes);
            }
        }

        private void WriteEntry(ZipArchive archive, string path, byte[] bytes)
        {
            var entry = CreateEntry(archive, path);
            using (var target = entry.Open())
                target.Write(bytes, 0, bytes.Length);
            Report(path);
        }

        private void WriteEntryFromFile(ZipArchive archive, string path, string filePath)
        {
            var entry = CreateEntry(archive, path);
            using (var source = File.OpenRead(filePath))
            using (var target = entry.Open())
                source.CopyTo(target);
            Report(path);
        }

        private static ZipArchiveEntry CreateEntry(ZipArchive archive, string path)
        {
            var entry = archive.CreateEntry(path, CompressionLevel.Optimal);
            entry.LastWriteTime = FixedTimestamp;
            entry.ExternalAttributes = 0;
            return entry;
        }

        private void Report(string path)
        {
            var hook = FileWriting;
            if (hook != null) hook(path);
        }

        private static void Publish(string temporaryPath, string outputPath)
        {
            if (File.Exists(outputPath))
                File.Replace(temporaryPath, outputPath, null);
            else
                File.Move(temporaryPath, outputPath);
        }

        private static void DeleteFileQuietly(string path)
        {
            if (path == null) return;
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch (Exception)
            {
            }
        }
    }
}
