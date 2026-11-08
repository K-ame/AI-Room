using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using AIRoom.Core;
using AIRoom.Editing;
using AIRoom.Packaging;
using AIRoom.Settings;

namespace AIRoom.Edit
{
    /// <summary>One reason an export stopped; code matches the authoring/export error table.</summary>
    public sealed class ProjectExportIssue
    {
        public string Code { get; set; }
        public string Path { get; set; }
        public string Message { get; set; }
    }

    /// <summary>The outcome of <see cref="ProjectExporter.Export"/>, shaped for the CLI's JSON output.</summary>
    public sealed class ProjectExportResult
    {
        public const string SchemaId = "airoom.edit-export/0.1";

        public string Schema { get; set; } = SchemaId;
        public bool Ok { get; set; }
        public string Error { get; set; }
        public string Message { get; set; }
        public string Path { get; set; }
        public long Bytes { get; set; }
        public string Id { get; set; }
        public string Version { get; set; }
        public string Title { get; set; }
        public List<string> Warnings { get; set; } = new List<string>();
        public List<ProjectExportIssue> Issues { get; set; } = new List<ProjectExportIssue>();
    }

    /// <summary>
    /// Exports a project the same way the editor's File → Export does: author settings and clip
    /// references are checked first, then <see cref="PackageBuilder"/> regenerates the manifest and
    /// validates the archive. Export reads the project without taking the authoring lock; the package
    /// build itself is atomic and leaves no partial file behind.
    /// </summary>
    public static class ProjectExporter
    {
        public static ProjectExportResult Export(string projectDirectory, string outputPath)
        {
            ProjectFiles files;
            try
            {
                files = ProjectFiles.Load(projectDirectory);
            }
            catch (AuthoringSessionException ex)
            {
                return Failure(ex.Reason, ex.Message);
            }

            if (files.Manifest == null)
                return Failure("manifest_missing", "manifest.airoom.json is required to export");

            var result = new ProjectExportResult
            {
                Id = files.Manifest.Id,
                Version = files.Manifest.Version,
                Title = files.Manifest.Title,
                Warnings = new List<string>(files.Warnings)
            };

            string outputFull;
            try
            {
                outputFull = ResolveOutputPath(files, outputPath);
            }
            catch (Exception ex)
            {
                return Failure("invalid_output", ex.Message);
            }

            string settingsPath = Path.Combine(files.Directory, AuthorSettingsValidator.FileName);
            AuthorSettingsValidation settings = AuthorSettingsValidator.ReadFile(settingsPath);
            foreach (SettingsIssue warning in settings.Warnings)
                result.Warnings.Add(warning.ToString());
            if (settings.HasErrors)
            {
                foreach (SettingsIssue issue in settings.Errors)
                    result.Issues.Add(Issue("settings_invalid", issue.Path, issue.Message));
                return Reject(result, "settings_invalid", "settings.airoom.json has errors");
            }

            List<string> roomProblems = RoomValidator.Validate(files.Room, files.Assets);
            foreach (string warning in RoomValidator.ValidateWarnings(files.Room))
                result.Warnings.Add(warning);
            if (roomProblems.Count > 0)
            {
                foreach (string problem in roomProblems)
                    result.Issues.Add(Issue("room_invalid", null, problem));
                return Reject(result, "room_invalid", "room.airoom.json has errors");
            }

            List<SceneIssue> sceneIssues = SceneValidator.Validate(files.Scene, files.Room, files.Assets);
            foreach (SceneIssue issue in sceneIssues)
            {
                string text = (string.IsNullOrEmpty(issue.Path) ? "" : issue.Path + ": ") + issue.Message;
                if (issue.Severity == SceneIssueSeverity.Error)
                    result.Issues.Add(Issue("scene_invalid", issue.Path, text));
                else
                    result.Warnings.Add(text);
            }
            if (result.Issues.Count > 0)
                return Reject(result, "scene_invalid", "scene.airoom.json has errors");

            var scans = new Dictionary<string, ClipAssetScan>(StringComparer.Ordinal);
            List<ClipPreflightIssue> clipIssues = ClipPreflight.Check(
                files.Room, files.Clips, files.Assets, asset => ScanAsset(files.Directory, asset, scans));
            foreach (ClipPreflightIssue issue in clipIssues)
            {
                string text = Format(issue);
                if (issue.Severity == ClipPreflightSeverity.Error)
                    result.Issues.Add(Issue(issue.Code, issue.Asset, text));
                else
                    result.Warnings.Add(text);
            }
            if (result.Issues.Count > 0)
                return Reject(result, "clip_preflight_failed", "performance clips do not resolve");

            var generated = new Dictionary<string, byte[]>(StringComparer.Ordinal)
            {
                [ClipManifest.FileName] = EncodeClips(files.Clips)
            };

            try
            {
                var builder = new PackageBuilder(new EditJsonCodec());
                builder.Build(files.Directory, outputFull, generated);
            }
            catch (PackageBuildException ex)
            {
                foreach (PackageIssue issue in ex.Issues)
                    result.Issues.Add(Issue(issue.Code, issue.Path, issue.Message));
                return Reject(result, "export_failed", ex.Message);
            }
            catch (Exception ex)
            {
                return Reject(result, "export_failed", "could not write the package: " + ex.Message);
            }

            result.Ok = true;
            result.Path = outputFull;
            try { result.Bytes = new FileInfo(outputFull).Length; }
            catch (Exception) { }
            return result;
        }

        private static string ResolveOutputPath(ProjectFiles files, string outputPath)
        {
            if (string.IsNullOrWhiteSpace(outputPath))
                throw new ArgumentException("--out is required");
            string full = Path.GetFullPath(outputPath);
            if (Directory.Exists(full))
            {
                string id = string.IsNullOrEmpty(files.Manifest.Id) ? "package" : files.Manifest.Id;
                string version = string.IsNullOrEmpty(files.Manifest.Version) ? "0.0.0" : files.Manifest.Version;
                full = Path.Combine(full, id + "-" + version + ".airoom");
            }
            string parent = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
            return full;
        }

        /// <summary>Same mapping the editor uses; kept here so the CLI has no shell dependency.</summary>
        private static ClipAssetScan ScanAsset(string projectDirectory, string asset,
            Dictionary<string, ClipAssetScan> cache)
        {
            ClipAssetScan scan;
            if (cache.TryGetValue(asset, out scan)) return scan;
            scan = ReadAssetScan(projectDirectory, asset);
            cache.Add(asset, scan);
            return scan;
        }

        private static ClipAssetScan ReadAssetScan(string projectDirectory, string asset)
        {
            string extension = Path.GetExtension(asset ?? string.Empty);
            bool animationAsset = string.Equals(extension, ".gltf", StringComparison.OrdinalIgnoreCase) ||
                                  string.Equals(extension, ".glb", StringComparison.OrdinalIgnoreCase) ||
                                  string.Equals(extension, ".vrm", StringComparison.OrdinalIgnoreCase);
            if (!animationAsset) return new ClipAssetScan();

            var result = new ClipAssetScan();
            byte[] bytes;
            try
            {
                string full = Path.Combine(projectDirectory, asset.Replace('/', Path.DirectorySeparatorChar));
                bytes = File.ReadAllBytes(full);
            }
            catch (Exception ex)
            {
                result.Readable = false;
                result.Error = ex.Message;
                return result;
            }

            GltfAnimationScan scan = GltfAnimationReader.TryRead(bytes);
            if (scan.Error != null)
            {
                result.Readable = false;
                result.Error = scan.Error;
                return result;
            }
            foreach (GltfAnimationInfo animation in scan.Animations)
                if (animation.Error == null)
                    result.Animations.Add(animation.Name);
            return result;
        }

        /// <summary>Builds the runtime clip map exactly like the editor's export.</summary>
        private static byte[] EncodeClips(EditorClipLibrary library)
        {
            var manifest = new ClipManifest();
            foreach (EditorClipDef clip in library == null ? null : library.Clips)
            {
                if (clip == null || string.IsNullOrEmpty(clip.Id) ||
                    string.IsNullOrEmpty(clip.Asset) || string.IsNullOrEmpty(clip.Animation))
                    continue;
                manifest.Clips.Add(new PackageClipDef
                {
                    Id = clip.Id,
                    Asset = clip.Asset,
                    Animation = clip.Animation,
                    Loop = clip.Loop
                });
            }
            return new UTF8Encoding(false).GetBytes(JsonSerializer.Serialize(manifest, EditJson.Indented));
        }

        private static string Format(ClipPreflightIssue issue)
        {
            string text = issue.Code + " clip=" + issue.Clip;
            if (!string.IsNullOrEmpty(issue.Asset)) text += " asset=" + issue.Asset;
            if (!string.IsNullOrEmpty(issue.Animation)) text += " animation=" + issue.Animation;
            if (!string.IsNullOrEmpty(issue.Detail)) text += " (" + issue.Detail + ")";
            return text;
        }

        private static ProjectExportIssue Issue(string code, string path, string message)
        {
            return new ProjectExportIssue { Code = code, Path = path, Message = message };
        }

        private static ProjectExportResult Failure(string error, string message)
        {
            return new ProjectExportResult { Ok = false, Error = error, Message = message };
        }

        private static ProjectExportResult Reject(ProjectExportResult result, string error, string message)
        {
            result.Ok = false;
            result.Error = error;
            result.Message = message;
            return result;
        }
    }
}
