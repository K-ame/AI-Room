using System;
using System.Collections.Generic;
using AIRoom.Core;
using AIRoom.Editing;
using AIRoom.Packaging;

namespace AIRoom.Shell.Editor
{
    /// <summary>
    /// Runs the export-side clip preflight (performance-layer.md §8.6) with file-system data: the
    /// project folder is re-enumerated, and every referenced asset is scanned for its current
    /// animation names. Errors block the export; warnings are logged and the export continues.
    /// </summary>
    internal sealed class ClipPreflightReport
    {
        public List<string> Errors { get; } = new List<string>();
        public List<string> Warnings { get; } = new List<string>();

        public static ClipPreflightReport Check(EditorProject project, RoomDefinition room)
        {
            var report = new ClipPreflightReport();
            if (project == null || room == null) return report;

            // The asset list is cached at open/import time; the folder is the truth at export time.
            project.ReloadAssets();

            var scans = new Dictionary<string, ClipAssetScan>(StringComparer.Ordinal);
            var issues = ClipPreflight.Check(room, project.Clips, project.Assets, asset =>
            {
                ClipAssetScan scan;
                if (!scans.TryGetValue(asset, out scan))
                {
                    scan = ScanAsset(project.Directory, asset);
                    scans.Add(asset, scan);
                }
                return scan;
            });

            foreach (var issue in issues)
            {
                string text = Format(issue);
                if (issue.Severity == ClipPreflightSeverity.Error) report.Errors.Add(text);
                else report.Warnings.Add(text);
            }
            return report;
        }

        private static ClipAssetScan ScanAsset(string projectDirectory, string asset)
        {
            if (!EditorClipScanner.IsAnimationAsset(asset))
            {
                // A modeled file type without animation data: readable, but it can never provide the clip.
                return new ClipAssetScan();
            }

            EditorClipScan scan = EditorClipScanner.Scan(projectDirectory, new[] { asset });
            var result = new ClipAssetScan();
            foreach (var issue in scan.Issues)
            {
                if (issue.Animation != null) continue;
                result.Readable = false;
                result.Error = issue.Error;
                return result;
            }
            foreach (var clip in scan.Clips)
                if (string.Equals(clip.Asset, asset, StringComparison.Ordinal))
                    result.Animations.Add(clip.Animation.Name);
            return result;
        }

        private static string Format(ClipPreflightIssue issue)
        {
            switch (issue.Code)
            {
                case ClipPreflight.CodeMissing:
                    return EditorText.F("editor.validation.clipMissing", ("clip", issue.Clip));
                case ClipPreflight.CodeDuplicateId:
                    return EditorText.F("editor.validation.clipDuplicateId", ("clip", issue.Clip));
                case ClipPreflight.CodeDefinitionInvalid:
                    return EditorText.F("editor.validation.clipDefinitionInvalid", ("clip", issue.Clip));
                case ClipPreflight.CodeAssetMissing:
                    return EditorText.F("editor.validation.clipAssetMissing",
                        ("clip", issue.Clip), ("asset", issue.Asset));
                case ClipPreflight.CodeAnimationMissing:
                    return EditorText.F("editor.validation.clipAnimationMissing",
                        ("clip", issue.Clip), ("asset", issue.Asset), ("animation", issue.Animation));
                case ClipPreflight.CodeAssetUnreadable:
                    return EditorText.F("editor.validation.clipAssetUnreadable",
                        ("clip", issue.Clip), ("asset", issue.Asset),
                        ("message", issue.Detail ?? string.Empty));
                default:
                    return issue.Code + ": " + issue.Clip;
            }
        }
    }
}
