using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using AIRoom.Core;
using AIRoom.Editing;
using AIRoom.Packaging;

namespace AIRoom.Edit
{
    /// <summary>
    /// Read-only snapshot of the files an authoring or export call needs: room, scene, project assets
    /// and the editor clip library. Loading never writes and never takes the session lock, so export can
    /// run while the editor has the project open; writers still go through <see cref="AuthoringSession"/>.
    /// </summary>
    public sealed class ProjectFiles
    {
        private const string LockDirectory = ".airoom-editor";
        private const string ManifestFileName = "manifest.airoom.json";
        public const string RoomFileName = "room.airoom.json";
        public const string SceneFileName = "scene.airoom.json";

        public string Directory { get; private set; }
        public string RoomPath { get; private set; }
        public string ScenePath { get; private set; }
        /// <summary>Manifest as read from disk; null when the project has no manifest yet.</summary>
        public PackageManifest Manifest { get; private set; }
        public RoomDefinition Room { get; private set; }
        public SceneDefinition Scene { get; private set; }
        /// <summary>Project-relative files plus clip ids (the editor treats authored clips as existing).</summary>
        public List<string> Assets { get; private set; }
        public EditorClipLibrary Clips { get; private set; }
        public List<string> Warnings { get; private set; }

        private ProjectFiles() { }

        public static ProjectFiles Load(string directory)
        {
            if (string.IsNullOrWhiteSpace(directory))
                throw new AuthoringSessionException("project_missing", "project directory is required");
            string full = Path.GetFullPath(directory);
            if (!System.IO.Directory.Exists(full))
                throw new AuthoringSessionException("project_missing", "project directory does not exist: " + directory);

            var files = new ProjectFiles
            {
                Directory = full,
                Warnings = new List<string>(),
                Clips = new EditorClipLibrary()
            };
            files.LoadCore();
            return files;
        }

        private void LoadCore()
        {
            Manifest = ReadManifest();
            string roomFile = Manifest != null && Manifest.Entry != null &&
                              !string.IsNullOrEmpty(Manifest.Entry.Room)
                ? Manifest.Entry.Room
                : RoomFileName;

            RoomPath = Path.GetFullPath(Path.Combine(Directory, roomFile.Replace('/', Path.DirectorySeparatorChar)));
            if (!IsInside(Directory, RoomPath))
                throw new AuthoringSessionException("room_invalid", "entry.room escapes the project: " + roomFile);
            if (!File.Exists(RoomPath))
                throw new AuthoringSessionException("room_missing", "room file is missing: " + roomFile);

            Room = Read<RoomDefinition>(RoomPath, "room_invalid");
            if (Room == null)
                throw new AuthoringSessionException("room_invalid", "room file is empty: " + roomFile);

            ScenePath = Path.Combine(Directory, SceneFileName);
            if (File.Exists(ScenePath))
            {
                Scene = Read<SceneDefinition>(ScenePath, "scene_invalid");
            }
            if (Scene == null) Scene = DefaultScene();

            Assets = EnumerateAssets();
            LoadClips();
        }

        private PackageManifest ReadManifest()
        {
            string path = Path.Combine(Directory, ManifestFileName);
            if (!File.Exists(path)) return null;
            return Read<PackageManifest>(path, "manifest_invalid");
        }

        private static T Read<T>(string path, string reason) where T : class
        {
            try
            {
                T value = JsonSerializer.Deserialize<T>(File.ReadAllText(path), EditJson.Compact);
                if (value == null)
                    throw new AuthoringSessionException(reason, "file is empty: " + Path.GetFileName(path));
                return value;
            }
            catch (AuthoringSessionException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new AuthoringSessionException(reason,
                    "could not read " + Path.GetFileName(path) + ": " + ex.Message, ex);
            }
        }

        private static SceneDefinition DefaultScene()
        {
            return new SceneDefinition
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

        private List<string> EnumerateAssets()
        {
            var assets = new List<string>();
            try
            {
                foreach (string file in System.IO.Directory.EnumerateFiles(Directory, "*", SearchOption.AllDirectories))
                {
                    string relative = Path.GetRelativePath(Directory, file).Replace('\\', '/');
                    if (relative.StartsWith(LockDirectory + "/", StringComparison.OrdinalIgnoreCase)) continue;
                    if (relative.StartsWith(".git/", StringComparison.OrdinalIgnoreCase)) continue;
                    if (string.Equals(relative, "settings.airoom.json", StringComparison.OrdinalIgnoreCase)) continue;
                    assets.Add(relative);
                }
            }
            catch (Exception ex)
            {
                throw new AuthoringSessionException("project_missing",
                    "could not list project files: " + ex.Message, ex);
            }
            assets.Sort(StringComparer.OrdinalIgnoreCase);
            return assets;
        }

        private void LoadClips()
        {
            string path = Path.Combine(Directory, LockDirectory, "clips.json");
            if (!File.Exists(path)) return;
            try
            {
                EditorClipLibrary library = JsonSerializer.Deserialize<EditorClipLibrary>(
                    File.ReadAllText(path), EditJson.Compact);
                if (library == null) return;
                if (library.Clips == null) library.Clips = new List<EditorClipDef>();
                Clips = library;
                foreach (EditorClipDef clip in library.Clips)
                    if (clip != null && !string.IsNullOrEmpty(clip.Id) && !Assets.Contains(clip.Id))
                        Assets.Add(clip.Id);
            }
            catch (Exception ex)
            {
                Warnings.Add("ignored .airoom-editor/clips.json: " + ex.Message);
            }
        }

        private static bool IsInside(string root, string path)
        {
            string prefix = root.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal)
                ? root
                : root + Path.DirectorySeparatorChar;
            StringComparison comparison = OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;
            return path.StartsWith(prefix, comparison);
        }
    }
}
