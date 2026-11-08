using System;
using System.Collections.Generic;
using AIRoom.Core;

namespace AIRoom.Editing
{
    public enum ClipPreflightSeverity
    {
        Warning = 0,
        Error = 1
    }

    /// <summary>One problem found by the export-side clip preflight. The shell owns the wording.</summary>
    public sealed class ClipPreflightIssue
    {
        public ClipPreflightSeverity Severity { get; set; }
        /// <summary>Stable machine code; see the constants on <see cref="ClipPreflight"/>.</summary>
        public string Code { get; set; }
        public string Clip { get; set; }
        public string Asset { get; set; }
        public string Animation { get; set; }
        /// <summary>Reader error for <see cref="ClipPreflight.CodeAssetUnreadable"/>; null otherwise.</summary>
        public string Detail { get; set; }
    }

    /// <summary>
    /// What the shell found inside one referenced asset: its usable animation names, or why the file
    /// could not be read. Supplied by the shell because the editing model never touches the file system.
    /// </summary>
    public sealed class ClipAssetScan
    {
        public bool Readable { get; set; } = true;
        public string Error { get; set; }
        public List<string> Animations { get; set; } = new List<string>();

        public bool HasAnimation(string animation)
        {
            if (string.IsNullOrEmpty(animation) || Animations == null) return false;
            foreach (string name in Animations)
                if (string.Equals(name, animation, StringComparison.Ordinal)) return true;
            return false;
        }
    }

    /// <summary>
    /// Export-side check for performance clip references (performance-layer.md §8.6, ADR-0024).
    /// Every referenced id must resolve to exactly one library entry, the entry must name an asset and
    /// an animation, and the asset must still be part of the project. When a scan resolver is supplied,
    /// the animation name is checked against the asset's current contents as well. A missing or renamed
    /// animation blocks the export; an asset that cannot be read only warns, because packaging and the
    /// runtime keep their own fallbacks.
    /// </summary>
    public static class ClipPreflight
    {
        public const string CodeMissing = "clip_missing";
        public const string CodeDuplicateId = "clip_duplicate_id";
        public const string CodeDefinitionInvalid = "clip_definition_invalid";
        public const string CodeAssetMissing = "clip_asset_missing";
        public const string CodeAnimationMissing = "clip_animation_missing";
        public const string CodeAssetUnreadable = "clip_asset_unreadable";

        public static List<ClipPreflightIssue> Check(RoomDefinition room, EditorClipLibrary library,
            IReadOnlyCollection<string> projectAssets, Func<string, ClipAssetScan> scanAsset = null)
        {
            var issues = new List<ClipPreflightIssue>();
            List<string> referenced = ReferencedIds(room);
            if (referenced.Count == 0) return issues;

            HashSet<string> available = null;
            if (projectAssets != null)
            {
                available = new HashSet<string>(StringComparer.Ordinal);
                foreach (string asset in projectAssets)
                    if (!string.IsNullOrEmpty(asset)) available.Add(asset);
            }

            var scans = new Dictionary<string, ClipAssetScan>(StringComparer.Ordinal);
            foreach (string id in referenced)
            {
                List<EditorClipDef> entries = FindEntries(library, id);
                if (entries.Count == 0)
                {
                    issues.Add(Error(CodeMissing, id, null));
                    continue;
                }
                if (entries.Count > 1)
                {
                    // The runtime resolves a duplicated id to the first entry, but which one wins is
                    // invisible to the author. Stop here instead of reporting checks against a guess.
                    issues.Add(Error(CodeDuplicateId, id, entries[0]));
                    continue;
                }

                EditorClipDef def = entries[0];
                if (string.IsNullOrEmpty(def.Asset) || string.IsNullOrEmpty(def.Animation))
                {
                    issues.Add(Error(CodeDefinitionInvalid, id, def));
                    continue;
                }
                if (available != null && !available.Contains(def.Asset))
                {
                    issues.Add(Error(CodeAssetMissing, id, def));
                    continue;
                }
                if (scanAsset == null) continue;

                ClipAssetScan scan;
                if (!scans.TryGetValue(def.Asset, out scan))
                {
                    scan = scanAsset(def.Asset);
                    scans.Add(def.Asset, scan);
                }
                if (scan == null) continue;
                if (!scan.Readable)
                {
                    issues.Add(Warning(CodeAssetUnreadable, id, def, scan.Error));
                    continue;
                }
                if (!scan.HasAnimation(def.Animation))
                    issues.Add(Error(CodeAnimationMissing, id, def));
            }
            return issues;
        }

        private static List<string> ReferencedIds(RoomDefinition room)
        {
            var ids = new List<string>();
            foreach (var pair in ClipUsageIndex.Build(room))
                ids.Add(pair.Key);
            ids.Sort(StringComparer.Ordinal);
            return ids;
        }

        private static List<EditorClipDef> FindEntries(EditorClipLibrary library, string id)
        {
            var entries = new List<EditorClipDef>();
            List<EditorClipDef> clips = library == null ? null : library.Clips;
            if (clips == null) return entries;
            foreach (var clip in clips)
                if (clip != null && string.Equals(clip.Id, id, StringComparison.Ordinal))
                    entries.Add(clip);
            return entries;
        }

        private static ClipPreflightIssue Error(string code, string id, EditorClipDef def)
        {
            return new ClipPreflightIssue
            {
                Severity = ClipPreflightSeverity.Error,
                Code = code,
                Clip = id,
                Asset = def == null ? null : def.Asset,
                Animation = def == null ? null : def.Animation
            };
        }

        private static ClipPreflightIssue Warning(string code, string id, EditorClipDef def, string detail)
        {
            ClipPreflightIssue issue = Error(code, id, def);
            issue.Severity = ClipPreflightSeverity.Warning;
            issue.Detail = detail;
            return issue;
        }
    }
}
