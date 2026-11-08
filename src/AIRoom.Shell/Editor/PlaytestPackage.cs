using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using AIRoom.Core;
using AIRoom.Editing;
using AIRoom.Packaging;
using AIRoom.Shell.Data;

namespace AIRoom.Shell.Editor
{
    /// <summary>
    /// Builds the temporary package a playtest runs from. Room and scene are serialized from the in-memory
    /// document, so unsaved edits are tested without touching the project files. Everything else (manifest,
    /// assets, settings) is copied from the project folder by <see cref="PackageBuilder.BuildDirectory"/>.
    /// </summary>
    internal sealed class PlaytestPackage
    {
        public string PackageDirectory { get; private set; }
        public string RoomPath { get; private set; }

        public static PlaytestPackage Build(EditorProject project, RoomDefinition room, SceneDefinition scene,
            AppPaths paths)
        {
            if (project == null) throw new ArgumentNullException(nameof(project));
            if (room == null) throw new ArgumentNullException(nameof(room));
            if (scene == null) throw new ArgumentNullException(nameof(scene));
            if (paths == null) throw new ArgumentNullException(nameof(paths));

            string packageDirectory = Path.Combine(paths.Root, "playtest", "package");
            Directory.CreateDirectory(Path.GetDirectoryName(packageDirectory));

            string roomRelative = RelativePath(project.Directory, project.RoomPath);
            string sceneRelative = RelativePath(project.Directory, project.ScenePath);
            var overrides = new Dictionary<string, byte[]>(StringComparer.Ordinal)
            {
                [roomRelative] = Encode(ShellJson.Write(RoomCanonicalizer.Normalize(room), true)),
                [sceneRelative] = Encode(ShellJson.Write(SceneCanonicalizer.Normalize(scene), true)),
                [ClipManifest.FileName] = ClipPackage.Encode(project.Clips)
            };

            new PackageBuilder(new ShellJsonCodec()).BuildDirectory(project.Directory, packageDirectory, overrides);

            return new PlaytestPackage
            {
                PackageDirectory = packageDirectory,
                RoomPath = Path.Combine(packageDirectory, roomRelative.Replace('/', Path.DirectorySeparatorChar))
            };
        }

        private static string RelativePath(string root, string path)
        {
            return Path.GetRelativePath(Path.GetFullPath(root), Path.GetFullPath(path)).Replace('\\', '/');
        }

        private static byte[] Encode(string text)
        {
            return new UTF8Encoding(false).GetBytes(text);
        }
    }
}
