using System.Collections.Generic;
using System.Text;
using AIRoom.Editing;
using AIRoom.Packaging;
using AIRoom.Shell.Data;

namespace AIRoom.Shell.Editor
{
    /// <summary>
    /// Generates the runtime clip map (<c>clips.airoom.json</c>) from the editor's clip library. The
    /// authoring manifest in <c>.airoom-editor/clips.json</c> never enters a package; preview, playtest
    /// and export all inject this generated file instead.
    /// </summary>
    internal static class ClipPackage
    {
        public static ClipManifest Build(EditorClipLibrary library)
        {
            var manifest = new ClipManifest();
            foreach (var clip in library == null ? null : library.Clips)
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
            return manifest;
        }

        public static byte[] Encode(EditorClipLibrary library)
        {
            return new UTF8Encoding(false).GetBytes(ShellJson.Write(Build(library), true));
        }
    }
}
