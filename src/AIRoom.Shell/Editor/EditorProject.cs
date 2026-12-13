using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using AIRoom.Core;
using AIRoom.Editing;
using AIRoom.Packaging;
using AIRoom.Shell.Data;
using AIRoom.Shell.Localization;

namespace AIRoom.Shell.Editor
{
    /// <summary>Loads and saves the files an editor session owns. All writes are atomic.</summary>
    public sealed class EditorProject
    {
        public string Directory { get; private set; }
        public string RoomPath { get; private set; }
        public string ScenePath { get; private set; }
        public string AssetsDirectory => Path.Combine(Directory, "assets");
        /// <summary>Audio lives under assets/audio/ (audio.md); the validator rejects any other location.</summary>
        public string AudioAssetsDirectory => Path.Combine(AssetsDirectory, "audio");
        public PackageManifest Manifest { get; private set; }
        public RoomDefinition Room { get; private set; }
        public SceneDefinition Scene { get; private set; }
        public List<string> Assets { get; private set; } = new List<string>();
        /// <summary>Editor clip library (performance-layer.md §8.1); editor data, never exported.</summary>
        public EditorClipLibrary Clips { get; private set; } = new EditorClipLibrary();

        public string ClipsPath => Path.Combine(Directory, ".airoom-editor", "clips.json");

        private FileStream _sessionLock;

        /// <summary>
        /// Takes the editor/CLI mutual-exclusion lock (authoring.md section 7). The file is opened with
        /// FileShare.None and never deleted: a leftover empty file does not block a later session.
        /// </summary>
        public void AcquireSessionLock()
        {
            string folder = Path.Combine(Directory, ".airoom-editor");
            System.IO.Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, "session.lock");
            try
            {
                _sessionLock = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (Exception ex)
            {
                throw new IOException(LocalizationManager.Instance.Get("editor.project.locked"), ex);
            }
        }

        public void ReleaseSessionLock()
        {
            if (_sessionLock == null) return;
            try { _sessionLock.Dispose(); }
            catch { }
            _sessionLock = null;
        }

        public string Title
        {
            get
            {
                if (Manifest != null && !string.IsNullOrEmpty(Manifest.Title)) return Manifest.Title;
                if (Room != null && !string.IsNullOrEmpty(Room.Name)) return Room.Name;
                return Path.GetFileName(Directory);
            }
        }

        public static EditorProject Load(string directory)
        {
            if (string.IsNullOrEmpty(directory) || !System.IO.Directory.Exists(directory))
                throw new DirectoryNotFoundException(LocalizationManager.Instance.Format(
                    "editor.project.missingDirectory", ("path", directory)));

            var project = new EditorProject { Directory = Path.GetFullPath(directory) };
            string manifestPath = Path.Combine(project.Directory, "manifest.airoom.json");
            if (File.Exists(manifestPath))
            {
                try { project.Manifest = ShellJson.Read<PackageManifest>(manifestPath); }
                catch (Exception ex) { ShellLog.Error("Could not read project manifest", ex); }
            }

            string roomFile = project.Manifest != null && project.Manifest.Entry != null &&
                              !string.IsNullOrEmpty(project.Manifest.Entry.Room)
                ? project.Manifest.Entry.Room
                : "room.airoom.json";
            project.RoomPath = Path.GetFullPath(Path.Combine(project.Directory, roomFile.Replace('/', Path.DirectorySeparatorChar)));
            if (!IsInside(project.Directory, project.RoomPath))
                throw new InvalidDataException("entry.room must be inside the project.");
            if (!File.Exists(project.RoomPath))
                throw new FileNotFoundException(
                    LocalizationManager.Instance.Get("editor.project.missingRoomFile"), project.RoomPath);
            project.Room = ShellJson.Read<RoomDefinition>(project.RoomPath);
            if (project.Room == null)
                throw new InvalidDataException(LocalizationManager.Instance.Get("editor.project.emptyRoomFile"));

            project.ScenePath = Path.Combine(project.Directory, "scene.airoom.json");
            if (File.Exists(project.ScenePath))
            {
                project.Scene = ShellJson.Read<SceneDefinition>(project.ScenePath);
            }
            if (project.Scene == null)
            {
                project.Scene = new SceneDefinition
                {
                    Schema = SceneSchemas.Scene,
                    Environment = new SceneEnvironment
                    {
                        AmbientColor = "#20242e",
                        AmbientIntensity = 0.35f,
                        Exposure = 1f
                    }
                };
            }

            project.Assets = EnumerateAssets(project.Directory);
            project.LoadClips();
            return project;
        }

        /// <summary>
        /// Reads <c>.airoom-editor/clips.json</c>. A malformed manifest is logged and replaced by an empty
        /// library instead of blocking the project; the file is only rewritten when the author scans or renames.
        /// </summary>
        private void LoadClips()
        {
            Clips = new EditorClipLibrary();
            string path = ClipsPath;
            if (!File.Exists(path)) return;
            try
            {
                var loaded = ShellJson.Read<EditorClipLibrary>(path);
                if (loaded != null) Clips = loaded;
                if (Clips.Clips == null) Clips.Clips = new List<EditorClipDef>();
            }
            catch (Exception ex)
            {
                ShellLog.Error("Could not read the editor clip library", ex);
            }
        }

        /// <summary>Writes the clip manifest atomically. Editor data; never part of an exported package.</summary>
        public void SaveClips()
        {
            try
            {
                WriteAtomic(ClipsPath, ShellJson.Write(Clips, true));
            }
            catch (Exception ex)
            {
                ShellLog.Error("Could not save the editor clip library", ex);
                throw;
            }
        }

        /// <summary>
        /// Files plus manifest clip ids. Passing both to <see cref="AIRoom.Editing.ProjectDocument"/> keeps
        /// <c>RoomValidator</c> semantics unchanged while letting authored clips count as existing.
        /// </summary>
        public List<string> AvailableAssetsForValidation()
        {
            var all = new List<string>(Assets ?? new List<string>());
            foreach (string id in Clips == null ? new List<string>() : Clips.Ids())
                if (!all.Contains(id)) all.Add(id);
            return all;
        }

        public void Save(RoomDefinition room, SceneDefinition scene)
        {
            if (room == null) throw new ArgumentNullException(nameof(room));
            if (scene == null) throw new ArgumentNullException(nameof(scene));

            RoomDefinition canonicalRoom = RoomCanonicalizer.Normalize(room);
            SceneDefinition canonicalScene = SceneCanonicalizer.Normalize(scene);
            WriteAtomic(RoomPath, ShellJson.Write(canonicalRoom, true));
            WriteAtomic(ScenePath, ShellJson.Write(canonicalScene, true));
            Room = canonicalRoom;
            Scene = canonicalScene;
        }

        private static void WriteAtomic(string path, string text)
        {
            string directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory)) System.IO.Directory.CreateDirectory(directory);
            string temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(temporary, text);
                File.Move(temporary, path, true);
            }
            finally
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); }
                catch { }
            }
        }

        private static List<string> EnumerateAssets(string root)
        {
            var assets = new List<string>();
            try
            {
                foreach (string file in System.IO.Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                {
                    string relative = Path.GetRelativePath(root, file).Replace('\\', '/');
                    if (relative.StartsWith(".airoom-editor/", StringComparison.OrdinalIgnoreCase)) continue;
                    if (relative.StartsWith(".git/", StringComparison.OrdinalIgnoreCase)) continue;
                    if (string.Equals(relative, "settings.airoom.json", StringComparison.OrdinalIgnoreCase)) continue;
                    assets.Add(relative);
                }
            }
            catch (Exception ex)
            {
                ShellLog.Error("Could not enumerate project assets", ex);
            }
            assets.Sort(StringComparer.OrdinalIgnoreCase);
            return assets;
        }

        /// <summary>Re-scans the project folder; call after importing or deleting files on disk.</summary>
        public void ReloadAssets()
        {
            Assets = EnumerateAssets(Directory);
        }

        /// <summary>Scene assets are glTF/GLB only; VRM is a character model, not a scene instance (WP-21 scope).</summary>
        public static bool IsSupportedModel(string path)
        {
            string extension = Path.GetExtension(path ?? string.Empty);
            return string.Equals(extension, ".gltf", StringComparison.OrdinalIgnoreCase)
                || string.Equals(extension, ".glb", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Audio files the editor accepts; the playback layer supports Ogg Vorbis and PCM WAV.</summary>
        public static bool IsSupportedAudio(string path)
        {
            string extension = Path.GetExtension(path ?? string.Empty);
            return string.Equals(extension, ".ogg", StringComparison.OrdinalIgnoreCase)
                || string.Equals(extension, ".wav", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Files the asset panel accepts: scene models, VRM character models and audio.</summary>
        public static bool IsImportableAsset(string path)
        {
            return IsSupportedModel(path) || IsVrm(path) || IsSupportedAudio(path);
        }

        /// <summary>
        /// Audio files in <c>assets/audio/</c>, sorted like <see cref="Assets"/>. Files with an audio
        /// extension elsewhere are left out because the validator would reject every binding to them.
        /// </summary>
        public List<string> AudioAssets()
        {
            var audio = new List<string>();
            foreach (string path in Assets ?? new List<string>())
                if (IsSupportedAudio(path)
                    && path.StartsWith("assets/audio/", StringComparison.OrdinalIgnoreCase))
                    audio.Add(path);
            return audio;
        }

        /// <summary>
        /// Destination for an imported file. Audio must land in <c>assets/audio/</c> because the room
        /// validator only accepts that prefix; everything else stays in <c>assets/</c>.
        /// </summary>
        public string ImportTargetPath(string fileName)
        {
            string name = fileName ?? string.Empty;
            if (!IsPlainFileName(name) || !IsImportableAsset(name))
                throw new InvalidDataException("Invalid asset file name: " + name);
            string folder = IsSupportedAudio(name) ? AudioAssetsDirectory : AssetsDirectory;
            return Path.GetFullPath(Path.Combine(folder, name));
        }

        public static bool IsVrm(string path)
        {
            return string.Equals(Path.GetExtension(path ?? string.Empty), ".vrm", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Copies an asset into <c>assets/</c> (audio into <c>assets/audio/</c>) atomically (temporary file, then
        /// rename) and returns its project-relative path. The destination is confined to the assets directory;
        /// <paramref name="overwrite"/> is the caller's answer to a name collision. Importing is IO and is not an
        /// undoable document command.
        /// </summary>
        public string ImportAsset(string sourcePath, string fileName, bool overwrite)
        {
            if (string.IsNullOrEmpty(sourcePath) || !File.Exists(sourcePath))
                throw new FileNotFoundException("Asset file not found", sourcePath);
            if (!IsImportableAsset(sourcePath))
                throw new InvalidDataException("Only .gltf, .glb, .vrm, .ogg and .wav can be imported: " + sourcePath);

            string name = fileName ?? Path.GetFileName(sourcePath);
            string target = ImportTargetPath(name);

            string assetsRoot = Path.GetFullPath(AssetsDirectory);
            System.IO.Directory.CreateDirectory(AssetsDirectory);
            if ((File.GetAttributes(assetsRoot) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Linked asset directories are not supported.");
            if (!IsInside(assetsRoot, target))
                throw new InvalidDataException("Asset path escapes the project: " + name);

            string source = Path.GetFullPath(sourcePath);
            string relative = IsSupportedAudio(name) ? "assets/audio/" + name : "assets/" + name;
            if (string.Equals(source, target, StringComparison.OrdinalIgnoreCase))
                return relative;

            if (IsSupportedAudio(name))
            {
                long limit = new PackageLimits().MaxAudioFileBytes;
                if (new FileInfo(source).Length > limit)
                    throw new InvalidDataException(
                        "Audio file is larger than " + limit + " bytes: " + name);
            }

            System.IO.Directory.CreateDirectory(Path.GetDirectoryName(target));
            if ((File.GetAttributes(Path.GetDirectoryName(target)) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Linked asset directories are not supported.");
            if (File.Exists(target) && !overwrite)
                throw new IOException("Asset already exists: " + name);

            string temporary = target + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                File.Copy(source, temporary, false);
                File.Move(temporary, target, overwrite);
            }
            finally
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); }
                catch { }
            }

            if (IsVrm(name))
            {
                try { RecordVrmLicense(target, relative); }
                catch
                {
                    // Keep the project consistent: a model without its license entry must not stay behind.
                    try { File.Delete(target); } catch { }
                    throw;
                }
            }
            return relative;
        }

        /// <summary>
        /// Reads the VRM's own license metadata (package-format.md section 7) and records it in
        /// <c>manifest.models[]</c>. An unreadable model still gets an entry with an unknown redistribution
        /// flag, so a distribution build refuses it instead of shipping it unreviewed.
        /// </summary>
        private void RecordVrmLicense(string filePath, string relative)
        {
            ModelLicense license = VrmLicenseReader.TryRead(File.ReadAllBytes(filePath));
            if (license == null)
                license = new ModelLicense { Name = Path.GetFileNameWithoutExtension(filePath) };
            license.Path = relative;

            if (Manifest == null) return; // a project without a manifest cannot record licenses
            if (Manifest.Models == null) Manifest.Models = new List<ModelLicense>();
            int existing = Manifest.Models.FindIndex(model =>
                model != null && string.Equals(model.Path, relative, StringComparison.Ordinal));
            if (existing >= 0) Manifest.Models[existing] = license;
            else Manifest.Models.Add(license);

            WriteAtomic(Path.Combine(Directory, "manifest.airoom.json"), ShellJson.Write(Manifest, true));
        }

        /// <summary>The recorded license for a project-relative model path, or null.</summary>
        public ModelLicense FindModelLicense(string relativePath)
        {
            if (Manifest == null || Manifest.Models == null || string.IsNullOrEmpty(relativePath)) return null;
            return Manifest.Models.Find(model =>
                model != null && string.Equals(model.Path, relativePath, StringComparison.Ordinal));
        }

        /// <summary>
        /// Returns a free file name in the asset's own folder: <c>chair.gltf</c> becomes <c>chair-2.gltf</c>;
        /// audio imports check <c>assets/audio/</c>.
        /// </summary>
        public string UniqueAssetFileName(string fileName)
        {
            string name = Path.GetFileName(fileName ?? string.Empty);
            string stem = Path.GetFileNameWithoutExtension(name);
            string extension = Path.GetExtension(name);
            if (string.IsNullOrEmpty(stem)) stem = "asset";
            string folder = IsSupportedAudio(name) ? AudioAssetsDirectory : AssetsDirectory;
            string candidate = name;
            int index = 2;
            while (File.Exists(Path.Combine(folder, candidate)))
                candidate = stem + "-" + index++.ToString(CultureInfo.InvariantCulture) + extension;
            return candidate;
        }

        /// <summary>
        /// Derives a legal scene instance id from an asset name and makes it unique in the scene. The result only
        /// contains ASCII letters, digits, underscore and hyphen (SceneIds.IsValid).
        /// </summary>
        public static string UniqueInstanceId(SceneDefinition scene, string assetPath)
        {
            string stem = Path.GetFileNameWithoutExtension(assetPath ?? string.Empty);
            var builder = new StringBuilder(stem.Length);
            foreach (char c in stem)
                builder.Append(IsIdChar(c) ? c : '_');
            string id = builder.ToString().Trim('_');
            if (id.Length == 0) id = "instance";

            var used = new HashSet<string>(StringComparer.Ordinal);
            foreach (var instance in scene == null ? new List<SceneInstance>() : scene.Instances ?? new List<SceneInstance>())
                if (instance != null && !string.IsNullOrEmpty(instance.Id)) used.Add(instance.Id);

            string candidate = id;
            int index = 2;
            while (used.Contains(candidate))
                candidate = id + "_" + index++.ToString(CultureInfo.InvariantCulture);
            return candidate;
        }

        private static bool IsIdChar(char c)
        {
            return (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_' || c == '-';
        }

        private static bool IsPlainFileName(string name)
        {
            return !string.IsNullOrEmpty(name)
                && string.Equals(name, Path.GetFileName(name), StringComparison.Ordinal)
                && name != "."
                && name != "..";
        }

        private static bool IsInside(string root, string path)
        {
            string prefix = root.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal)
                ? root
                : root + Path.DirectorySeparatorChar;
            return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }

        public static string DisplayName(SceneInstance instance)
        {
            if (instance == null) return string.Empty;
            if (!string.IsNullOrEmpty(instance.Node))
            {
                int slash = instance.Node.LastIndexOf('/');
                return slash >= 0 ? instance.Node.Substring(slash + 1) : instance.Node;
            }
            return instance.Id;
        }
    }
}
