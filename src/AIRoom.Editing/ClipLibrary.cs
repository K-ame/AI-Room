using System;
using System.Collections.Generic;
using System.Text;
using AIRoom.Core;

namespace AIRoom.Editing
{
    /// <summary>
    /// One clip in the editor's project clip library. The manifest lives in
    /// <c>.airoom-editor/clips.json</c>; it is editor data and is never exported. The clip id is a
    /// package-relative reference that performances use as <c>body.clip</c> / <c>props[].clip</c>.
    /// </summary>
    public sealed class EditorClipDef
    {
        public string Id { get; set; }
        public string Asset { get; set; }
        public string Animation { get; set; }
        public bool Loop { get; set; } = true;
        public double DurationS { get; set; }
        public List<string> Bones { get; set; } = new List<string>();
    }

    /// <summary>The persisted clip library (performance-layer.md §8.1). Loading and saving is the shell's job.</summary>
    public sealed class EditorClipLibrary
    {
        public const string SchemaId = "airoom.editor.clips/1";

        public string Schema { get; set; } = SchemaId;
        public List<EditorClipDef> Clips { get; set; } = new List<EditorClipDef>();

        public EditorClipDef Find(string id)
        {
            if (string.IsNullOrEmpty(id) || Clips == null) return null;
            foreach (var clip in Clips)
                if (clip != null && string.Equals(clip.Id, id, StringComparison.Ordinal)) return clip;
            return null;
        }

        public bool Contains(string id)
        {
            return Find(id) != null;
        }

        public EditorClipDef FindBySource(string asset, string animation)
        {
            if (Clips == null) return null;
            foreach (var clip in Clips)
                if (clip != null &&
                    string.Equals(clip.Asset, asset, StringComparison.Ordinal) &&
                    string.Equals(clip.Animation, animation, StringComparison.Ordinal))
                    return clip;
            return null;
        }

        /// <summary>
        /// Adds a scanned animation. An asset/name pair already in the library keeps its id and loop flag:
        /// scanning is idempotent and never overwrites the author's edits.
        /// </summary>
        public EditorClipDef Add(string asset, string animation, bool loop, double durationS,
            IEnumerable<string> bones)
        {
            if (string.IsNullOrEmpty(asset) || string.IsNullOrEmpty(animation))
                throw new EditException("invalid_argument", "clip 必须带有资产与动画名");
            var existing = FindBySource(asset, animation);
            if (existing != null) return existing;

            var clip = new EditorClipDef
            {
                Id = SuggestId(this, asset, animation),
                Asset = asset,
                Animation = animation,
                Loop = loop,
                DurationS = durationS,
                Bones = bones == null ? new List<string>() : new List<string>(bones)
            };
            if (Clips == null) Clips = new List<EditorClipDef>();
            Clips.Add(clip);
            return clip;
        }

        public bool Rename(string oldId, string newId, out string error)
        {
            error = null;
            var clip = Find(oldId);
            if (clip == null)
            {
                error = "找不到 clip: " + oldId;
                return false;
            }
            if (string.Equals(oldId, newId, StringComparison.Ordinal)) return true;
            if (!ClipIds.IsValid(newId))
            {
                error = "clip id 必须是包内相对路径: " + newId;
                return false;
            }
            if (Find(newId) != null)
            {
                error = "clip id 已存在: " + newId;
                return false;
            }
            clip.Id = newId;
            return true;
        }

        public bool Remove(string id)
        {
            if (Clips == null) return false;
            for (int i = 0; i < Clips.Count; i++)
            {
                if (Clips[i] == null || !string.Equals(Clips[i].Id, id, StringComparison.Ordinal)) continue;
                Clips.RemoveAt(i);
                return true;
            }
            return false;
        }

        /// <summary>Ids the validator should treat as existing clips, alongside the project's files.</summary>
        public List<string> Ids()
        {
            var ids = new List<string>();
            foreach (var clip in Clips ?? new List<EditorClipDef>())
                if (clip != null && !string.IsNullOrEmpty(clip.Id)) ids.Add(clip.Id);
            return ids;
        }

        /// <summary>Generates <c>anim/&lt;slug&gt;</c>, suffixed until unique inside this library.</summary>
        public static string SuggestId(EditorClipLibrary library, string asset, string animation)
        {
            string stem = ClipIds.Slug(animation);
            if (stem.Length == 0) stem = ClipIds.Slug(FileNameStem(asset));
            if (stem.Length == 0) stem = "clip";

            string baseId = "anim/" + stem;
            string candidate = baseId;
            int counter = 2;
            while (library != null && library.Contains(candidate))
                candidate = baseId + "_" + counter++.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return candidate;
        }

        private static string FileNameStem(string path)
        {
            if (string.IsNullOrEmpty(path)) return string.Empty;
            int slash = path.LastIndexOf('/');
            string name = slash >= 0 ? path.Substring(slash + 1) : path;
            int dot = name.LastIndexOf('.');
            return dot > 0 ? name.Substring(0, dot) : name;
        }
    }

    public static class ClipIds
    {
        /// <summary>Clip ids follow the clip reference rules: package-relative, no extension required.</summary>
        public static bool IsValid(string id)
        {
            return ScenePaths.IsSafeClip(id);
        }

        /// <summary>ASCII lower-case slug; runs of unsupported characters collapse to one underscore.</summary>
        public static string Slug(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            var builder = new StringBuilder(text.Length);
            foreach (char c in text)
            {
                char lower = c >= 'A' && c <= 'Z' ? (char)(c + 32) : c;
                bool keep = (lower >= 'a' && lower <= 'z') || (lower >= '0' && lower <= '9');
                if (keep)
                {
                    builder.Append(lower);
                }
                else if (builder.Length > 0 && builder[builder.Length - 1] != '_')
                {
                    builder.Append('_');
                }
            }
            int length = builder.Length;
            while (length > 0 && builder[length - 1] == '_') length--;
            if (length > 60) length = 60;
            return builder.ToString(0, length).Trim('_');
        }
    }

    /// <summary>Which performances reference a clip: the editor's object/verb filter (§8.1).</summary>
    public sealed class ClipUsage
    {
        public string Clip { get; set; }
        public List<string> Objects { get; set; } = new List<string>();
        public List<string> Verbs { get; set; } = new List<string>();
    }

    public static class ClipUsageIndex
    {
        public static Dictionary<string, ClipUsage> Build(RoomDefinition room)
        {
            var result = new Dictionary<string, ClipUsage>(StringComparer.Ordinal);
            List<PerformanceDef> performances = room == null ? null : room.Performances;
            if (performances == null) return result;
            foreach (var performance in performances)
            {
                if (performance == null) continue;
                var match = performance.Match;
                string objectId = match == null ? null : match.Object;
                string verb = match == null ? null : match.Verb;

                foreach (string clip in ReferencedClips(performance))
                {
                    ClipUsage usage;
                    if (!result.TryGetValue(clip, out usage))
                    {
                        usage = new ClipUsage { Clip = clip };
                        result.Add(clip, usage);
                    }
                    AddDistinct(usage.Objects, objectId);
                    AddDistinct(usage.Verbs, verb);
                }
            }
            return result;
        }

        private static IEnumerable<string> ReferencedClips(PerformanceDef performance)
        {
            var clips = new List<string>();
            if (performance.Body != null && !string.IsNullOrEmpty(performance.Body.Clip))
                clips.Add(performance.Body.Clip);
            foreach (var prop in performance.Props ?? new List<PropClipDef>())
                if (prop != null && !string.IsNullOrEmpty(prop.Clip)) clips.Add(prop.Clip);
            foreach (var micro in performance.Micro ?? new List<MicroActionDef>())
                if (micro != null && !string.IsNullOrEmpty(micro.Clip)) clips.Add(micro.Clip);
            return clips;
        }

        private static void AddDistinct(List<string> list, string value)
        {
            if (!string.IsNullOrEmpty(value) && !list.Contains(value)) list.Add(value);
        }
    }
}
