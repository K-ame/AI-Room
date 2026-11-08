using System.Windows.Media;
using AIRoom.Core;
using AIRoom.Editing;

namespace AIRoom.Shell.Editor
{
    /// <summary>An anchor is not an independent object in the room model, so the editor wraps its owner.</summary>
    public sealed class EditorAnchorSelection
    {
        public EditorAnchorSelection(ObjectDef owner, AnchorDef anchor)
        {
            Owner = owner;
            Anchor = anchor;
        }

        public ObjectDef Owner { get; }
        public AnchorDef Anchor { get; }
    }

    public sealed class EditorSceneEnvironment
    {
        public EditorSceneEnvironment(SceneEnvironment environment)
        {
            Environment = environment;
        }

        public SceneEnvironment Environment { get; }
    }

    /// <summary>One row in the left editor tree. Flat rows keep search and selection simple.</summary>
    public sealed class EditorTreeRow
    {
        public string Key { get; set; }
        public string Label { get; set; }
        public string Detail { get; set; }
        public string Glyph { get; set; }
        public Brush GlyphBrush { get; set; }
        public string Group { get; set; }
        public System.Windows.Thickness Indent { get; set; }
        public object Tag { get; set; }
        public bool IsHeader { get; set; }
        public bool IsGroup { get; set; }
        public bool HasChildren { get; set; }
        public bool IsExpanded { get; set; }
        public bool ShowVisibility { get; set; }
        public bool IsVisible { get; set; } = true;
        public bool IsDimmed { get; set; }

        public string ExpanderGlyph
        {
            get
            {
                if (!HasChildren) return string.Empty;
                return IsExpanded ? "▾" : "▸";
            }
        }

        public string VisibilityGlyph
        {
            get { return IsVisible ? "●" : "○"; }
        }
    }

    public sealed class EditorValidationRow
    {
        public string Glyph { get; set; }
        public string Text { get; set; }
        public Brush Foreground { get; set; }
        public object Tag { get; set; }
    }

    /// <summary>One row of the camera-cue timeline (performance-layer.md 8.4).</summary>
    public sealed class EditorCueTimelineRow
    {
        public string Glyph { get; set; }
        public int Number { get; set; }
        public string Trigger { get; set; }
        public string Shot { get; set; }
        public string Note { get; set; }
        public Brush Foreground { get; set; }
        public Brush NoteBrush { get; set; }
        public bool Playable { get; set; }
        public CueDef Cue { get; set; }
        public CameraDef Camera { get; set; }
    }

    /// <summary>A row in the clip library (performance-layer.md §8.1).</summary>
    public sealed class EditorClipRow
    {
        public string Glyph { get; set; }
        public string Id { get; set; }
        /// <summary>Source asset and animation name.</summary>
        public string Source { get; set; }
        public string Duration { get; set; }
        public string Bones { get; set; }
        public string Note { get; set; }
        public Brush Foreground { get; set; }
        public Brush NoteBrush { get; set; }
        public EditorClipDef Clip { get; set; }
    }

    /// <summary>A tile in the project browser.</summary>
    public sealed class EditorAssetTile
    {
        public string Name { get; set; }
        public string RelativePath { get; set; }
        public string Kind { get; set; }
        /// <summary>True for .gltf / .glb, the only files that can become scene instances.</summary>
        public bool IsModel { get; set; }
        public Brush Accent { get; set; }
    }

    public sealed class EditorConsoleEntry
    {
        public string Time { get; set; }
        public string Level { get; set; }
        public string Glyph { get; set; }
        public string Message { get; set; }
        public Brush Foreground { get; set; }
    }
}
