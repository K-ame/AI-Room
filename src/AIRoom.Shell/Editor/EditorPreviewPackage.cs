using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using AIRoom.Core;
using AIRoom.Editing;
using AIRoom.Packaging;
using AIRoom.Shell.Data;

namespace AIRoom.Shell.Editor
{
    /// <summary>
    /// The package directory the editor viewport renderer loads (ADR-0023). The first build copies
    /// the project with the in-memory room/scene; later updates rewrite only those two files and
    /// their manifest entries, so dragging does not copy the asset tree again.
    /// </summary>
    internal sealed class EditorPreviewPackage
    {
        private string _roomRelative;
        private string _sceneRelative;
        private string _manifestPath;

        public string PackageDirectory { get; private set; }

        public static EditorPreviewPackage Build(EditorProject project, RoomDefinition room, SceneDefinition scene,
            AppPaths paths)
        {
            if (project == null) throw new ArgumentNullException(nameof(project));
            if (room == null) throw new ArgumentNullException(nameof(room));
            if (scene == null) throw new ArgumentNullException(nameof(scene));
            if (paths == null) throw new ArgumentNullException(nameof(paths));

            string packageDirectory = Path.Combine(paths.Root, "editor-viewport", "package");
            System.IO.Directory.CreateDirectory(Path.GetDirectoryName(packageDirectory));

            string roomRelative = RelativePath(project.Directory, project.RoomPath);
            string sceneRelative = RelativePath(project.Directory, project.ScenePath);
            var overrides = new Dictionary<string, byte[]>(StringComparer.Ordinal)
            {
                [roomRelative] = Encode(room, scene: null),
                [sceneRelative] = Encode(null, scene),
                [ClipManifest.FileName] = ClipPackage.Encode(project.Clips)
            };

            new PackageBuilder(new ShellJsonCodec()).BuildDirectory(project.Directory, packageDirectory, overrides);

            return new EditorPreviewPackage
            {
                PackageDirectory = packageDirectory,
                _roomRelative = roomRelative,
                _sceneRelative = sceneRelative,
                _manifestPath = Path.Combine(packageDirectory, "manifest.airoom.json")
            };
        }

        /// <summary>Rewrites the documents and the generated clip map, plus their manifest entries.</summary>
        public void Update(RoomDefinition room, SceneDefinition scene, EditorClipLibrary clips)
        {
            if (room == null) throw new ArgumentNullException(nameof(room));
            if (scene == null) throw new ArgumentNullException(nameof(scene));
            if (!System.IO.Directory.Exists(PackageDirectory))
                throw new DirectoryNotFoundException("preview package is missing: " + PackageDirectory);

            byte[] roomBytes = Encode(room, null);
            byte[] sceneBytes = Encode(null, scene);
            byte[] clipBytes = ClipPackage.Encode(clips);
            WriteAtomic(Path.Combine(PackageDirectory, _roomRelative.Replace('/', Path.DirectorySeparatorChar)), roomBytes);
            WriteAtomic(Path.Combine(PackageDirectory, _sceneRelative.Replace('/', Path.DirectorySeparatorChar)), sceneBytes);
            WriteAtomic(Path.Combine(PackageDirectory, ClipManifest.FileName), clipBytes);

            var json = new ShellJsonCodec();
            PackageManifest manifest = json.Deserialize<PackageManifest>(File.ReadAllText(_manifestPath));
            if (manifest == null) throw new InvalidDataException("preview manifest is empty");
            if (manifest.Files == null) manifest.Files = new List<PackageFile>();
            UpsertEntry(manifest, _roomRelative, roomBytes);
            UpsertEntry(manifest, _sceneRelative, sceneBytes);
            UpsertEntry(manifest, ClipManifest.FileName, clipBytes);
            WriteAtomic(_manifestPath, Encoding.UTF8.GetBytes(json.Serialize(manifest)));
        }

        private static void UpsertEntry(PackageManifest manifest, string path, byte[] bytes)
        {
            foreach (PackageFile file in manifest.Files)
            {
                if (file == null || !string.Equals(file.Path, path, StringComparison.Ordinal)) continue;
                file.Sha256 = Hash(bytes);
                file.Size = bytes.Length;
                return;
            }

            var entry = new PackageFile { Path = path, Sha256 = Hash(bytes), Size = bytes.Length };
            int index = 0;
            while (index < manifest.Files.Count &&
                   string.CompareOrdinal(manifest.Files[index] == null ? null : manifest.Files[index].Path, path) < 0)
                index++;
            manifest.Files.Insert(index, entry);
        }

        private static byte[] Encode(RoomDefinition room, SceneDefinition scene)
        {
            string text = room != null
                ? ShellJson.Write(RoomCanonicalizer.Normalize(room), true)
                : ShellJson.Write(SceneCanonicalizer.Normalize(scene), true);
            return new UTF8Encoding(false).GetBytes(text);
        }

        private static string Hash(byte[] bytes)
        {
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(bytes);
                var builder = new StringBuilder(hash.Length * 2);
                foreach (byte b in hash) builder.Append(b.ToString("x2", System.Globalization.CultureInfo.InvariantCulture));
                return builder.ToString();
            }
        }

        private static void WriteAtomic(string path, byte[] bytes)
        {
            string directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory)) System.IO.Directory.CreateDirectory(directory);
            string temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllBytes(temporary, bytes);
                File.Move(temporary, path, true);
            }
            finally
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); } catch (Exception) { }
            }
        }

        private static string RelativePath(string root, string path)
        {
            return Path.GetRelativePath(Path.GetFullPath(root), Path.GetFullPath(path)).Replace('\\', '/');
        }
    }
}
