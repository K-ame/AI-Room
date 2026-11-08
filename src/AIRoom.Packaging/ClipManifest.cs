using System;
using System.Collections.Generic;

namespace AIRoom.Packaging
{
    /// <summary>
    /// The runtime clip map shipped inside a package (<c>clips.airoom.json</c>). The editor's authoring
    /// manifest lives in <c>.airoom-editor/clips.json</c> and is never exported; the shell generates this
    /// file from it so performances can resolve <c>body.clip</c> ids to an asset and an animation name
    /// without shipping editor data.
    /// </summary>
    public sealed class ClipManifest
    {
        public const string SchemaId = "airoom.clips/1";
        public const string FileName = "clips.airoom.json";

        public string Schema { get; set; } = SchemaId;
        public List<PackageClipDef> Clips { get; set; } = new List<PackageClipDef>();

        public PackageClipDef Find(string id)
        {
            if (string.IsNullOrEmpty(id) || Clips == null) return null;
            foreach (PackageClipDef clip in Clips)
                if (clip != null && string.Equals(clip.Id, id, StringComparison.Ordinal)) return clip;
            return null;
        }
    }

    /// <summary>One clip id → source asset + glTF animation name. Loop is the author's import default.</summary>
    public sealed class PackageClipDef
    {
        public string Id { get; set; }
        public string Asset { get; set; }
        public string Animation { get; set; }
        public bool? Loop { get; set; }
    }
}
