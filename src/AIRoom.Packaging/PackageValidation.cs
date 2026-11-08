using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using AIRoom.Core;

namespace AIRoom.Packaging
{
    /// <summary>Serialization seam: the host uses System.Text.Json, the Unity layer can use its own library.</summary>
    public interface IJsonCodec
    {
        string Serialize(object value);
        T Deserialize<T>(string json);
    }

    public class PackageEntry
    {
        /// <summary>Entry name exactly as stored (not normalized); the validator decides whether it is safe.</summary>
        public string Path { get; set; }
        /// <summary>Uncompressed size in bytes.</summary>
        public long Size { get; set; }
        public long CompressedSize { get; set; }
        public bool IsDirectory { get; set; }
        public bool IsSymlink { get; set; }
    }

    /// <summary>
    /// A read-only view of an (untrusted) package. Nothing is ever extracted to disk to validate it.
    /// ReadAllBytes is only used for small files (manifest, room and body descriptions).
    /// </summary>
    public interface IPackageSource
    {
        IReadOnlyList<PackageEntry> Entries { get; }
        byte[] ReadAllBytes(string path);
        /// <summary>Lowercase hexadecimal SHA-256 of the entry's content.</summary>
        string ComputeSha256(string path);
    }

    public class PackageLimits
    {
        public long MaxPackageBytes { get; set; } = 512L * 1024 * 1024;
        public long MaxTotalUncompressedBytes { get; set; } = 1024L * 1024 * 1024;
        public long MaxFileBytes { get; set; } = 256L * 1024 * 1024;
        public int MaxFiles { get; set; } = 5000;
        public double MaxCompressionRatio { get; set; } = 100;
        public int MaxPathLength { get; set; } = 200;
        public long MaxJsonBytes { get; set; } = 5L * 1024 * 1024;
        public long MaxPreviewBytes { get; set; } = 1024L * 1024;
        /// <summary>R-AUD-3: one .ogg/.wav file, 20 MiB by default.</summary>
        public long MaxAudioFileBytes { get; set; } = 20L * 1024 * 1024;
        /// <summary>R-AUD-3: all .ogg/.wav files together, 256 MiB by default.</summary>
        public long MaxAudioTotalBytes { get; set; } = 256L * 1024 * 1024;
    }

    public class PackageValidationOptions
    {
        /// <summary>True when the package will be distributed (export, install from outside): enables the model license rules (R-PKG-12).</summary>
        public bool ForDistribution { get; set; }
    }

    public class PackageIssue
    {
        public string Code { get; set; }
        public string Path { get; set; }
        public string Message { get; set; }

        public override string ToString()
        {
            return Code + (string.IsNullOrEmpty(Path) ? "" : " [" + Path + "]") + ": " + Message;
        }
    }

    /// <summary>Reason codes from docs/spec/package-format.md section 6.</summary>
    public static class PackageIssueCodes
    {
        public const string PackageUnreadable = "package_unreadable";
        public const string ManifestMissing = "manifest_missing";
        public const string ManifestInvalid = "manifest_invalid";
        public const string UnsafePath = "unsafe_path";
        public const string Symlink = "symlink";
        public const string DuplicatePath = "duplicate_path";
        public const string ForbiddenType = "forbidden_type";
        public const string NestedArchive = "nested_archive";
        public const string UnknownType = "unknown_type";
        public const string TooLarge = "too_large";
        public const string TooManyFiles = "too_many_files";
        public const string ZipBomb = "zip_bomb";
        public const string FileMissing = "file_missing";
        public const string FileNotListed = "file_not_listed";
        public const string HashMismatch = "hash_mismatch";
        public const string SizeMismatch = "size_mismatch";
        public const string UnsupportedSchema = "unsupported_schema";
        public const string IdInvalid = "id_invalid";
        public const string VersionInvalid = "version_invalid";
        public const string KindInvalid = "kind_invalid";
        public const string TitleInvalid = "title_invalid";
        public const string LicenseMissing = "license_missing";
        public const string RatingNotAllowed = "rating_not_allowed";
        public const string EntryMissing = "entry_missing";
        public const string RoomInvalid = "room_invalid";
        public const string RedistributionForbidden = "redistribution_forbidden";
        public const string ModelNotListed = "model_not_listed";
        public const string CreditsMissing = "credits_missing";
        public const string EditorDataInPackage = "editor_data_in_package";
        public const string SceneMissing = "scene_missing";
        public const string SceneInvalid = "scene_invalid";
        public const string AssetMissing = "asset_missing";
        public const string ClipManifestInvalid = "clip_manifest_invalid";
    }

    /// <summary>
    /// Validates an untrusted package without extracting it. Normative rules: docs/spec/package-format.md section 6.
    /// Executable specification: tests/AIRoom.Tests (P-* tests).
    /// </summary>
    public sealed class PackageValidator
    {
        private const string ManifestPath = "manifest.airoom.json";
        private const string ScenePath = "scene.airoom.json";
        private const string PackageSchema = "airoom.package/0.1";

        private static readonly HashSet<string> SupportedSchemas = new HashSet<string>(StringComparer.Ordinal)
        {
            "airoom.room/0.1",
            "airoom.room/0.2",
            "airoom.scene/0.1"
        };

        private static readonly Regex IdPattern = new Regex("^[a-z0-9](?:[a-z0-9._-]{0,62}[a-z0-9])?$", RegexOptions.CultureInvariant);
        private static readonly Regex VersionPattern = new Regex(
            "^(0|[1-9][0-9]*)\\.(0|[1-9][0-9]*)\\.(0|[1-9][0-9]*)(?:-[0-9A-Za-z.-]+)?$", RegexOptions.CultureInvariant);
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        private readonly IJsonCodec _json;
        private readonly PackageLimits _limits;

        public PackageValidator(IJsonCodec json, PackageLimits limits = null)
        {
            _json = json ?? throw new ArgumentNullException(nameof(json));
            _limits = limits ?? new PackageLimits();
        }

        /// <summary>
        /// Returns every problem found; an empty list means the package passes.
        /// Never throws for any input, however malformed.
        /// </summary>
        public List<PackageIssue> Validate(IPackageSource source, PackageValidationOptions options = null)
        {
            var issues = new List<PackageIssue>();
            try
            {
                ValidateCore(source, options ?? new PackageValidationOptions(), issues);
            }
            catch (Exception ex)
            {
                issues.Add(Issue(PackageIssueCodes.PackageUnreadable, null, "package could not be read: " + ex.GetType().Name + ": " + ex.Message));
            }
            return Normalize(issues);
        }

        private void ValidateCore(IPackageSource source, PackageValidationOptions options, List<PackageIssue> issues)
        {
            if (source == null)
            {
                issues.Add(Issue(PackageIssueCodes.PackageUnreadable, null, "package source is null"));
                return;
            }

            IReadOnlyList<PackageEntry> raw = source.Entries;
            if (raw == null)
            {
                issues.Add(Issue(PackageIssueCodes.PackageUnreadable, null, "package entries could not be read"));
                return;
            }

            var entries = new List<PackageEntry>();
            foreach (var entry in raw)
                if (entry != null) entries.Add(entry);

            var actual = new Dictionary<string, PackageEntry>(StringComparer.Ordinal);
            var skipContent = new HashSet<string>(StringComparer.Ordinal);
            AnalyzeEntries(entries, issues, actual, skipContent);

            PackageEntry manifestEntry = Find(entries, ManifestPath);
            PackageManifest manifest = null;
            if (manifestEntry == null)
                issues.Add(Issue(PackageIssueCodes.ManifestMissing, ManifestPath, "manifest.airoom.json is missing"));
            else
                manifest = ReadManifest(source, manifestEntry, issues);

            if (manifest == null) return;

            CheckMetadata(manifest, issues);
            CheckFiles(source, manifest, actual, skipContent, issues);
            var room = CheckEntryPoints(source, manifest, actual, skipContent, issues);
            CheckScene(source, manifest, actual, skipContent, room, issues);
            if (options.ForDistribution) CheckModels(manifest, actual, issues);
        }

        // ---- entries, paths and limits --------------------------------------

        private void AnalyzeEntries(List<PackageEntry> entries, List<PackageIssue> issues,
            Dictionary<string, PackageEntry> actual, HashSet<string> skipContent)
        {
            int fileCount = 0;
            foreach (var entry in entries)
            {
                string path = entry.Path;
                if (!entry.IsDirectory) fileCount++;

                bool safePath = IsSafePath(path);
                if (!safePath) issues.Add(Issue(PackageIssueCodes.UnsafePath, path, "path is not safe"));
                if (path != null && path.Length > _limits.MaxPathLength)
                {
                    if (safePath) issues.Add(Issue(PackageIssueCodes.UnsafePath, path, "path is longer than " + _limits.MaxPathLength + " characters"));
                    issues.Add(Issue(PackageIssueCodes.TooLarge, path, "path is longer than " + _limits.MaxPathLength + " characters"));
                }

                if (!safePath) continue;

                if (entry.IsSymlink)
                {
                    issues.Add(Issue(PackageIssueCodes.Symlink, path, "symbolic links are not allowed"));
                    skipContent.Add(path);
                }

                if (path.StartsWith(".airoom-editor/", StringComparison.OrdinalIgnoreCase))
                    issues.Add(Issue(PackageIssueCodes.EditorDataInPackage, path, "editor data must not be packaged"));

                if (!entry.IsDirectory)
                {
                    string extension = ExtensionOf(path);
                    if (extension == null)
                        issues.Add(Issue(PackageIssueCodes.UnknownType, path, "file has no extension"));
                    else if (IsForbidden(extension))
                        issues.Add(Issue(PackageIssueCodes.ForbiddenType, path, "executables and scripts are not allowed"));
                    else if (IsNestedArchive(extension))
                        issues.Add(Issue(PackageIssueCodes.NestedArchive, path, "nested archives are not allowed"));
                    else if (!IsAllowed(extension))
                        issues.Add(Issue(PackageIssueCodes.UnknownType, path, "extension ." + extension + " is not allowed"));

                    if (!actual.ContainsKey(path)) actual.Add(path, entry);
                }
            }

            DetectDuplicatePaths(entries, issues, skipContent);

            if (fileCount > _limits.MaxFiles)
                issues.Add(Issue(PackageIssueCodes.TooManyFiles, null,
                    "the package has " + fileCount + " files, the limit is " + _limits.MaxFiles));

            long total = 0, compressedTotal = 0, audioTotal = 0;
            foreach (var entry in entries)
            {
                if (entry.IsDirectory) continue;
                string path = entry.Path;
                long size = entry.Size;
                long compressed = entry.CompressedSize;

                if (size < 0 || compressed < 0)
                    issues.Add(Issue(PackageIssueCodes.TooLarge, path, "negative size"));

                if (size > _limits.MaxFileBytes)
                    issues.Add(Issue(PackageIssueCodes.TooLarge, path, "file is larger than " + _limits.MaxFileBytes + " bytes"));

                if (string.Equals(path, "preview.png", StringComparison.OrdinalIgnoreCase) && size > _limits.MaxPreviewBytes)
                    issues.Add(Issue(PackageIssueCodes.TooLarge, path, "preview is larger than " + _limits.MaxPreviewBytes + " bytes"));

                if (size > 0)
                {
                    if (compressed <= 0)
                        issues.Add(Issue(PackageIssueCodes.ZipBomb, path, "compressed size is zero for a non-empty file"));
                    else if ((double)size / compressed > _limits.MaxCompressionRatio)
                        issues.Add(Issue(PackageIssueCodes.ZipBomb, path,
                            "compression ratio " + ((double)size / compressed).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) +
                            " exceeds " + _limits.MaxCompressionRatio.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                }

                string extension = ExtensionOf(path);
                if (extension == "json" && size > _limits.MaxJsonBytes)
                    issues.Add(Issue(PackageIssueCodes.TooLarge, path, "JSON file is larger than " + _limits.MaxJsonBytes + " bytes"));

                if (extension == "ogg" || extension == "wav")
                {
                    if (size > _limits.MaxAudioFileBytes)
                        issues.Add(Issue(PackageIssueCodes.TooLarge, path,
                            "audio file is larger than " + _limits.MaxAudioFileBytes + " bytes"));
                    if (size > 0) audioTotal = SaturatingAdd(audioTotal, size);
                }

                if (size > 0) total = SaturatingAdd(total, size);
                if (compressed > 0) compressedTotal = SaturatingAdd(compressedTotal, compressed);
            }

            if (total > _limits.MaxTotalUncompressedBytes)
                issues.Add(Issue(PackageIssueCodes.TooLarge, null,
                    "uncompressed total " + total + " exceeds " + _limits.MaxTotalUncompressedBytes + " bytes"));
            if (compressedTotal > _limits.MaxPackageBytes)
                issues.Add(Issue(PackageIssueCodes.TooLarge, null,
                    "compressed total " + compressedTotal + " exceeds " + _limits.MaxPackageBytes + " bytes"));
            if (audioTotal > _limits.MaxAudioTotalBytes)
                issues.Add(Issue(PackageIssueCodes.TooLarge, null,
                    "audio total " + audioTotal + " exceeds " + _limits.MaxAudioTotalBytes + " bytes"));
        }

        private static void DetectDuplicatePaths(List<PackageEntry> entries, List<PackageIssue> issues, HashSet<string> skipContent)
        {
            var groups = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in entries)
            {
                if (entry.Path == null || !IsSafePath(entry.Path)) continue;
                List<string> group;
                if (!groups.TryGetValue(entry.Path, out group))
                {
                    group = new List<string>();
                    groups.Add(entry.Path, group);
                }
                group.Add(entry.Path);
            }

            foreach (var group in groups.Values)
            {
                var distinct = new List<string>();
                foreach (var path in group)
                    if (!distinct.Contains(path)) distinct.Add(path);
                if (group.Count == distinct.Count && distinct.Count == 1) continue;

                distinct.Sort(StringComparer.Ordinal);
                issues.Add(Issue(PackageIssueCodes.DuplicatePath, distinct[0], "path appears more than once"));
                foreach (var path in distinct) skipContent.Add(path);
            }
        }

        // ---- manifest --------------------------------------------------------

        private PackageManifest ReadManifest(IPackageSource source, PackageEntry entry, List<PackageIssue> issues)
        {
            if (entry.IsDirectory || entry.IsSymlink)
            {
                issues.Add(Issue(PackageIssueCodes.ManifestInvalid, ManifestPath, "manifest.airoom.json is not a regular file"));
                return null;
            }
            if (entry.Size > _limits.MaxJsonBytes)
            {
                issues.Add(Issue(PackageIssueCodes.TooLarge, ManifestPath, "manifest is larger than " + _limits.MaxJsonBytes + " bytes"));
                return null;
            }

            byte[] bytes;
            try
            {
                bytes = source.ReadAllBytes(ManifestPath);
            }
            catch (Exception ex)
            {
                issues.Add(Issue(PackageIssueCodes.PackageUnreadable, ManifestPath, "cannot read the manifest: " + ex.Message));
                return null;
            }

            string text;
            try
            {
                if (bytes == null) throw new InvalidOperationException("no content");
                if (bytes.Length > _limits.MaxJsonBytes)
                {
                    issues.Add(Issue(PackageIssueCodes.TooLarge, ManifestPath, "manifest is larger than " + _limits.MaxJsonBytes + " bytes"));
                    return null;
                }
                text = StrictUtf8.GetString(bytes);
            }
            catch (Exception)
            {
                issues.Add(Issue(PackageIssueCodes.ManifestInvalid, ManifestPath, "manifest.airoom.json is not valid UTF-8"));
                return null;
            }

            try
            {
                var manifest = _json.Deserialize<PackageManifest>(text);
                if (manifest == null)
                {
                    issues.Add(Issue(PackageIssueCodes.ManifestInvalid, ManifestPath, "manifest.airoom.json is null"));
                    return null;
                }
                return manifest;
            }
            catch (Exception ex)
            {
                issues.Add(Issue(PackageIssueCodes.ManifestInvalid, ManifestPath, "manifest.airoom.json is not valid JSON: " + ex.Message));
                return null;
            }
        }

        private void CheckMetadata(PackageManifest manifest, List<PackageIssue> issues)
        {
            if (!string.Equals(manifest.Schema, PackageSchema, StringComparison.Ordinal))
                issues.Add(Issue(PackageIssueCodes.UnsupportedSchema, ManifestPath, "unsupported package schema: " + (manifest.Schema ?? "(missing)")));

            if (manifest.Requires != null && manifest.Requires.Schemas != null)
                foreach (var schema in manifest.Requires.Schemas)
                    if (schema == null || !SupportedSchemas.Contains(schema))
                        issues.Add(Issue(PackageIssueCodes.UnsupportedSchema, ManifestPath, "unsupported schema: " + (schema ?? "(missing)")));

            if (manifest.Id == null || !IdPattern.IsMatch(manifest.Id))
                issues.Add(Issue(PackageIssueCodes.IdInvalid, ManifestPath, "id must be 1-64 characters of a-z, 0-9, '.', '_' or '-', not starting or ending with a symbol"));

            if (manifest.Version == null || !VersionPattern.IsMatch(manifest.Version))
                issues.Add(Issue(PackageIssueCodes.VersionInvalid, ManifestPath, "version must be MAJOR.MINOR.PATCH with an optional pre-release suffix"));

            if (!string.Equals(manifest.Kind, PackageKinds.Room, StringComparison.Ordinal) &&
                !string.Equals(manifest.Kind, PackageKinds.Body, StringComparison.Ordinal) &&
                !string.Equals(manifest.Kind, PackageKinds.Bundle, StringComparison.Ordinal))
                issues.Add(Issue(PackageIssueCodes.KindInvalid, ManifestPath, "kind must be room, body or bundle"));

            if (string.IsNullOrWhiteSpace(manifest.Title) || manifest.Title.Length > 80)
                issues.Add(Issue(PackageIssueCodes.TitleInvalid, ManifestPath, "title must be 1-80 characters"));

            if (manifest.License == null || string.IsNullOrWhiteSpace(manifest.License.Id))
                issues.Add(Issue(PackageIssueCodes.LicenseMissing, ManifestPath, "license is required"));
            else if (string.Equals(manifest.License.Id, "custom", StringComparison.OrdinalIgnoreCase) &&
                     string.IsNullOrWhiteSpace(manifest.License.Url))
                issues.Add(Issue(PackageIssueCodes.LicenseMissing, ManifestPath, "a custom license requires a url"));

            if (!string.Equals(manifest.Rating, "everyone", StringComparison.Ordinal))
                issues.Add(Issue(PackageIssueCodes.RatingNotAllowed, ManifestPath, "v0.1 only accepts the rating everyone"));
        }

        // ---- file listing and integrity --------------------------------------

        private void CheckFiles(IPackageSource source, PackageManifest manifest,
            Dictionary<string, PackageEntry> actual, HashSet<string> skipContent, List<PackageIssue> issues)
        {
            var listed = new HashSet<string>(StringComparer.Ordinal);
            var files = manifest.Files ?? new List<PackageFile>();
            foreach (var file in files)
            {
                if (file == null)
                {
                    issues.Add(Issue(PackageIssueCodes.FileMissing, null, "null entry in files"));
                    continue;
                }

                string path = file.Path;
                if (string.IsNullOrEmpty(path) || !IsSafePath(path))
                {
                    issues.Add(Issue(PackageIssueCodes.UnsafePath, path, "files entry has an unsafe path"));
                    continue;
                }
                listed.Add(path);

                PackageEntry entry;
                if (!actual.TryGetValue(path, out entry))
                {
                    issues.Add(Issue(PackageIssueCodes.FileMissing, path, "listed file is missing from the package"));
                    continue;
                }

                if (file.Size != entry.Size)
                    issues.Add(Issue(PackageIssueCodes.SizeMismatch, path, "listed size " + file.Size + " but the package has " + entry.Size));

                if (skipContent.Contains(path)) continue;

                string hash;
                try
                {
                    hash = source.ComputeSha256(path);
                }
                catch (Exception ex)
                {
                    issues.Add(Issue(PackageIssueCodes.PackageUnreadable, path, "cannot read file content: " + ex.Message));
                    continue;
                }

                if (hash == null || !string.Equals(hash, file.Sha256, StringComparison.OrdinalIgnoreCase))
                    issues.Add(Issue(PackageIssueCodes.HashMismatch, path, "sha256 does not match the manifest"));
            }

            foreach (var pair in actual)
            {
                if (string.Equals(pair.Key, ManifestPath, StringComparison.Ordinal)) continue;
                if (!listed.Contains(pair.Key))
                    issues.Add(Issue(PackageIssueCodes.FileNotListed, pair.Key, "file is not listed in the manifest"));
            }
        }

        // ---- entry points ----------------------------------------------------

        private RoomDefinition CheckEntryPoints(IPackageSource source, PackageManifest manifest,
            Dictionary<string, PackageEntry> actual, HashSet<string> skipContent, List<PackageIssue> issues)
        {
            bool needRoom = string.Equals(manifest.Kind, PackageKinds.Room, StringComparison.Ordinal) ||
                            string.Equals(manifest.Kind, PackageKinds.Bundle, StringComparison.Ordinal);
            bool needBody = string.Equals(manifest.Kind, PackageKinds.Body, StringComparison.Ordinal) ||
                            string.Equals(manifest.Kind, PackageKinds.Bundle, StringComparison.Ordinal);

            RoomDefinition room = null;
            if (needRoom)
            {
                string roomPath = manifest.Entry != null ? manifest.Entry.Room : null;
                PackageEntry roomEntry = null;
                if (string.IsNullOrEmpty(roomPath) || !actual.TryGetValue(roomPath, out roomEntry))
                {
                    issues.Add(Issue(PackageIssueCodes.EntryMissing, roomPath, "room entry is missing"));
                }
                else if (roomEntry.Size <= _limits.MaxJsonBytes && !skipContent.Contains(roomPath))
                {
                    room = CheckRoom(source, roomPath, actual, issues);
                }
            }

            if (needBody)
            {
                string bodyPath = manifest.Entry != null ? manifest.Entry.Body : null;
                if (string.IsNullOrEmpty(bodyPath) || !actual.ContainsKey(bodyPath))
                    issues.Add(Issue(PackageIssueCodes.EntryMissing, bodyPath, "body entry is missing"));
            }

            return room;
        }

        private RoomDefinition CheckRoom(IPackageSource source, string roomPath,
            Dictionary<string, PackageEntry> actual, List<PackageIssue> issues)
        {
            byte[] bytes;
            try
            {
                bytes = source.ReadAllBytes(roomPath);
            }
            catch (Exception ex)
            {
                issues.Add(Issue(PackageIssueCodes.RoomInvalid, roomPath, "cannot read room: " + ex.Message));
                return null;
            }

            string migrated;
            string migrationError;
            try
            {
                if (!RoomJsonMigrator.TryMigrate(StrictUtf8.GetString(bytes), out migrated, out migrationError))
                {
                    issues.Add(Issue(PackageIssueCodes.RoomInvalid, roomPath, migrationError));
                    return null;
                }
            }
            catch (Exception)
            {
                issues.Add(Issue(PackageIssueCodes.RoomInvalid, roomPath, "room.airoom.json is not valid UTF-8 JSON"));
                return null;
            }

            RoomDefinition room;
            try
            {
                room = _json.Deserialize<RoomDefinition>(migrated);
            }
            catch (Exception)
            {
                issues.Add(Issue(PackageIssueCodes.RoomInvalid, roomPath, "room.airoom.json is not valid JSON"));
                return null;
            }

            if (room == null)
            {
                issues.Add(Issue(PackageIssueCodes.RoomInvalid, roomPath, "room.airoom.json is null"));
                return null;
            }

            foreach (var problem in RoomValidator.Validate(room))
                issues.Add(Issue(PackageIssueCodes.RoomInvalid, roomPath, problem));
            CheckAudioReferences(room, actual, issues);
            return room;
        }

        /// <summary>R-AUD-2: every declared audio file must exist in the package file list.</summary>
        private static void CheckAudioReferences(RoomDefinition room,
            Dictionary<string, PackageEntry> actual, List<PackageIssue> issues)
        {
            if (room.Audio == null) return;
            if (room.Audio.Ambient != null)
                foreach (var track in room.Audio.Ambient)
                    if (track != null) CheckAudioReference(track.File, actual, issues);
            if (room.Audio.Effects != null)
                foreach (var effect in room.Audio.Effects)
                    if (effect != null) CheckAudioReference(effect.File, actual, issues);
        }

        private static void CheckAudioReference(string file,
            Dictionary<string, PackageEntry> actual, List<PackageIssue> issues)
        {
            if (string.IsNullOrEmpty(file)) return; // the room validator reports the empty field
            if (!actual.ContainsKey(file))
                issues.Add(Issue(PackageIssueCodes.AssetMissing, file, "audio file is not in the package"));
        }

        // ---- scene -----------------------------------------------------------

        private void CheckScene(IPackageSource source, PackageManifest manifest,
            Dictionary<string, PackageEntry> actual, HashSet<string> skipContent, RoomDefinition room,
            List<PackageIssue> issues)
        {
            bool needsScene = Declares(manifest, SceneSchemas.Scene) || Declares(manifest, SceneSchemas.RoomV2);
            bool roomOrBundle = string.Equals(manifest.Kind, PackageKinds.Room, StringComparison.Ordinal) ||
                                string.Equals(manifest.Kind, PackageKinds.Bundle, StringComparison.Ordinal);

            PackageEntry entry;
            if (!actual.TryGetValue(ScenePath, out entry))
            {
                if (needsScene && roomOrBundle)
                    issues.Add(Issue(PackageIssueCodes.SceneMissing, ScenePath, "scene.airoom.json is required"));
                return;
            }

            if (entry.Size > _limits.MaxJsonBytes)
            {
                issues.Add(Issue(PackageIssueCodes.TooLarge, ScenePath, "scene is larger than " + _limits.MaxJsonBytes + " bytes"));
                return;
            }
            if (entry.IsSymlink || skipContent.Contains(ScenePath)) return;

            byte[] bytes;
            try
            {
                bytes = source.ReadAllBytes(ScenePath);
            }
            catch (Exception ex)
            {
                issues.Add(Issue(PackageIssueCodes.SceneInvalid, ScenePath, "cannot read scene: " + ex.Message));
                return;
            }

            SceneDefinition scene;
            try
            {
                scene = _json.Deserialize<SceneDefinition>(StrictUtf8.GetString(bytes));
            }
            catch (Exception)
            {
                issues.Add(Issue(PackageIssueCodes.SceneInvalid, ScenePath, "scene.airoom.json is not valid JSON"));
                return;
            }

            if (scene == null)
            {
                issues.Add(Issue(PackageIssueCodes.SceneInvalid, ScenePath, "scene.airoom.json is null"));
                return;
            }

            foreach (var issue in SceneValidator.Validate(scene, room, actual.Keys))
            {
                if (issue == null || issue.Severity != SceneIssueSeverity.Error) continue;
                string code = issue.Code == SceneIssueCodes.AssetMissing
                    ? PackageIssueCodes.AssetMissing
                    : PackageIssueCodes.SceneInvalid;
                issues.Add(Issue(code, ScenePath, issue.ToString()));
            }
        }

        private static bool Declares(PackageManifest manifest, string schema)
        {
            if (manifest.Requires == null || manifest.Requires.Schemas == null) return false;
            foreach (var candidate in manifest.Requires.Schemas)
                if (string.Equals(candidate, schema, StringComparison.Ordinal)) return true;
            return false;
        }

        private static void CheckModels(PackageManifest manifest, Dictionary<string, PackageEntry> actual, List<PackageIssue> issues)
        {
            var models = manifest.Models ?? new List<ModelLicense>();
            foreach (var model in models)
            {
                if (model == null) continue;
                if (model.AllowRedistribution != true)
                    issues.Add(Issue(PackageIssueCodes.RedistributionForbidden, model.Path,
                        "model does not allow redistribution"));

                string extension = model.Path == null ? null : ExtensionOf(model.Path);
                if (model.Path == null || extension != "vrm" || !actual.ContainsKey(model.Path))
                    issues.Add(Issue(PackageIssueCodes.ModelNotListed, model.Path,
                        "model entry must reference a .vrm file in the package"));
            }
        }

        // ---- helpers ---------------------------------------------------------

        private static PackageEntry Find(List<PackageEntry> entries, string path)
        {
            foreach (var entry in entries)
                if (!entry.IsDirectory && string.Equals(entry.Path, path, StringComparison.Ordinal)) return entry;
            return null;
        }

        internal static bool IsSafePath(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            if (path[0] == '/') return false;
            if (path.IndexOf('\\') >= 0) return false;
            if (path.Length >= 2 && char.IsLetter(path[0]) && path[1] == ':') return false;
            foreach (var c in path)
                if (c < 0x20 || c == 0x7F) return false;

            var segments = path.Split('/');
            for (int i = 0; i < segments.Length; i++)
            {
                if (segments[i] == "..") return false;
                if (segments[i].Length == 0 && i != segments.Length - 1) return false;
            }
            return true;
        }

        private static string ExtensionOf(string path)
        {
            if (path == null) return null;
            int slash = path.LastIndexOf('/');
            int dot = path.LastIndexOf('.');
            if (dot <= slash || dot == path.Length - 1) return null;
            return path.Substring(dot + 1).ToLowerInvariant();
        }

        private static bool IsAllowed(string extension)
        {
            switch (extension)
            {
                case "json":
                case "png":
                case "jpg":
                case "jpeg":
                case "webp":
                case "gltf":
                case "glb":
                case "bin":
                case "vrm":
                case "txt":
                case "md":
                case "ogg":
                case "wav":
                    return true;
                default:
                    return false;
            }
        }

        private static bool IsForbidden(string extension)
        {
            switch (extension)
            {
                case "exe":
                case "dll":
                case "so":
                case "dylib":
                case "bat":
                case "cmd":
                case "sh":
                case "ps1":
                case "py":
                case "js":
                case "ts":
                case "lua":
                case "cs":
                case "jar":
                case "msi":
                case "com":
                case "scr":
                case "unity3d":
                case "assetbundle":
                case "unitypackage":
                case "asset":
                case "prefab":
                case "unity":
                    return true;
                default:
                    return false;
            }
        }

        private static bool IsNestedArchive(string extension)
        {
            switch (extension)
            {
                case "zip":
                case "7z":
                case "rar":
                case "tar":
                case "gz":
                case "airoom":
                    return true;
                default:
                    return false;
            }
        }

        private static long SaturatingAdd(long left, long right)
        {
            if (right <= 0) return left;
            if (long.MaxValue - left < right) return long.MaxValue;
            return left + right;
        }

        private static PackageIssue Issue(string code, string path, string message)
        {
            return new PackageIssue { Code = code, Path = path, Message = message };
        }

        private static List<PackageIssue> Normalize(List<PackageIssue> issues)
        {
            issues.Sort((a, b) =>
            {
                int compare = string.CompareOrdinal(a.Code, b.Code);
                if (compare != 0) return compare;
                compare = string.CompareOrdinal(a.Path, b.Path);
                return compare != 0 ? compare : string.CompareOrdinal(a.Message, b.Message);
            });

            var result = new List<PackageIssue>(issues.Count);
            string previous = null;
            foreach (var issue in issues)
            {
                string key = issue.Code + "\n" + issue.Path + "\n" + issue.Message;
                if (key == previous) continue;
                result.Add(issue);
                previous = key;
            }
            return result;
        }
    }
}
