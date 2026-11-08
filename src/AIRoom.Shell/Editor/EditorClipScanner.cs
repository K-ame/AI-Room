using System;
using System.Collections.Generic;
using System.IO;
using AIRoom.Packaging;

namespace AIRoom.Shell.Editor
{
    internal sealed class ScannedClip
    {
        public string Asset { get; set; }
        public GltfAnimationInfo Animation { get; set; }
    }

    internal sealed class EditorClipScanIssue
    {
        public string Asset { get; set; }
        /// <summary>Animation name, or null when the whole file could not be read.</summary>
        public string Animation { get; set; }
        public string Error { get; set; }
    }

    internal sealed class EditorClipScan
    {
        public List<ScannedClip> Clips { get; } = new List<ScannedClip>();
        public List<EditorClipScanIssue> Issues { get; } = new List<EditorClipScanIssue>();
    }

    /// <summary>
    /// Scans the project's glTF/GLB/VRM files for animations (performance-layer.md §8.1). Only the JSON
    /// chunk of each file is parsed; a broken animation becomes an issue naming its asset and track.
    /// </summary>
    internal static class EditorClipScanner
    {
        public static EditorClipScan Scan(string projectDirectory, IEnumerable<string> assets)
        {
            var result = new EditorClipScan();
            foreach (string relative in assets ?? new List<string>())
            {
                if (!IsAnimationAsset(relative)) continue;
                byte[] bytes;
                try
                {
                    string full = Path.Combine(projectDirectory, relative.Replace('/', Path.DirectorySeparatorChar));
                    bytes = File.ReadAllBytes(full);
                }
                catch (Exception ex)
                {
                    result.Issues.Add(new EditorClipScanIssue { Asset = relative, Error = ex.Message });
                    continue;
                }

                GltfAnimationScan scan = GltfAnimationReader.TryRead(bytes);
                if (scan.Error != null)
                {
                    result.Issues.Add(new EditorClipScanIssue { Asset = relative, Error = scan.Error });
                    continue;
                }
                foreach (var animation in scan.Animations)
                {
                    if (animation.Error != null)
                        result.Issues.Add(new EditorClipScanIssue
                        {
                            Asset = relative,
                            Animation = animation.Name,
                            Error = animation.Error
                        });
                    else
                        result.Clips.Add(new ScannedClip { Asset = relative, Animation = animation });
                }
            }
            return result;
        }

        public static bool IsAnimationAsset(string relative)
        {
            string extension = Path.GetExtension(relative ?? string.Empty);
            return string.Equals(extension, ".gltf", StringComparison.OrdinalIgnoreCase)
                || string.Equals(extension, ".glb", StringComparison.OrdinalIgnoreCase)
                || string.Equals(extension, ".vrm", StringComparison.OrdinalIgnoreCase);
        }
    }
}
