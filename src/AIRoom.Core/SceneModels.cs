using System.Collections.Generic;

namespace AIRoom.Core
{
    // =====================================================================
    //  Scene definition  (scene.airoom.json, v0.2 target, pure data)
    //  Normative behavior: docs/spec/scene-composition.md
    // =====================================================================

    public static class SceneSchemas
    {
        public const string Scene = "airoom.scene/0.1";
        public const string RoomV1 = "airoom.room/0.1";
        public const string RoomV2 = "airoom.room/0.2";
    }

    public class SceneDefinition
    {
        public string Schema { get; set; }
        public SceneEnvironment Environment { get; set; }
        /// <summary>
        /// Optional cel-shading pass for imported scene materials. Null keeps the glTF PBR
        /// materials untouched; a present block converts every scene material to the toon
        /// shader while preserving its base texture and colour.
        /// </summary>
        public SceneLook Look { get; set; }
        /// <summary>
        /// Optional package-authored look for the camera/print and the avatar. Null means the
        /// player renders with neutral defaults: no stylised post grade and no avatar grade.
        /// A package that wants a particular aesthetic declares it; the product ships none of
        /// its own. <see cref="Look"/> only covers scene-material shading, so the two stay
        /// independent.
        /// </summary>
        public SceneGrade Grade { get; set; }
        public List<SceneInstance> Instances { get; set; } = new List<SceneInstance>();
        public List<SceneLight> Lights { get; set; } = new List<SceneLight>();
    }

    /// <summary>
    /// Package-authored grade. <see cref="Post"/> is a URP volume recipe; <see cref="Character"/>
    /// grades MToon avatars. Both are opt-in: a null block leaves the corresponding renderer at
    /// its neutral defaults. Colours are sRGB #RRGGBB.
    /// </summary>
    public class SceneGrade
    {
        public ScenePostGrade Post { get; set; }
        public SceneCharacterGrade Character { get; set; }
    }

    /// <summary>
    /// Camera/print grade. Values map onto URP volume overrides; the player only writes the
    /// components the author declared, so an absent field keeps the pipeline default.
    /// </summary>
    public class ScenePostGrade
    {
        public float? BloomIntensity { get; set; }
        public float? BloomThreshold { get; set; }
        public float? BloomScatter { get; set; }
        /// <summary>Linear-space black lift, around 0.0045 for a 7% sRGB toe.</summary>
        public float? BlackLift { get; set; }
        public string SplitShadowColor { get; set; }
        public string SplitHighlightColor { get; set; }
        public float? SplitBalance { get; set; }
        public float? WhiteTemperature { get; set; }
        public float? WhiteTint { get; set; }
        public float? Contrast { get; set; }
        public float? Saturation { get; set; }
        /// <summary>sRGB multiplier; values above 1 are not expressible, by design.</summary>
        public string ColorFilter { get; set; }
        public float? VignetteIntensity { get; set; }
        public float? VignetteSmoothness { get; set; }
        public string VignetteColor { get; set; }
        public float? GrainIntensity { get; set; }
        public float? GrainResponse { get; set; }
        public float? ChromaticAberration { get; set; }
        /// <summary>Barrel bow on wide and medium shots; 0 keeps the frame geometrically clean.</summary>
        public float? LensDistortion { get; set; }
        /// <summary>Bokeh is enabled on portrait shots only when an aperture is authored.</summary>
        public float? DofAperture { get; set; }
        public float? DofFocalLength { get; set; }
    }

    /// <summary>
    /// Avatar grade for MToon materials. Presence opts the package in: the player applies the
    /// authored ramp, rim and contour to body, hair and face. Known-broken legacy imports are
    /// repaired regardless, because that is a correctness fix rather than a style choice.
    /// </summary>
    public class SceneCharacterGrade
    {
        public string ShadeClothColor { get; set; }
        public string ShadeHairColor { get; set; }
        public string ShadeFaceColor { get; set; }
        /// <summary>Multiplied into the face atlas; a warm bias keeps skin readable under cool light.</summary>
        public string FaceTint { get; set; }
        public float? ShadeToony { get; set; }
        public float? ShadeShift { get; set; }
        public float? FaceToony { get; set; }
        public float? FaceShift { get; set; }
        /// <summary>
        /// Whether the avatar receives the key light's realtime shadow. Defaults to true (MToon
        /// behaviour). A stylised avatar already carries its shading in the cel ramp, and moving
        /// spring-bone hair casts a shadow that sweeps cel bands across the face and collar, so a
        /// scene that wants stable cel shading sets this to false.
        /// </summary>
        public bool? ReceiveShadows { get; set; }
        public string RimColor { get; set; }
        public float? RimPower { get; set; }
        public float? RimLift { get; set; }
        public string OutlineColor { get; set; }
        /// <summary>World-space outline scale on the body, in metres.</summary>
        public float? OutlineBodyScale { get; set; }
        /// <summary>World-space outline scale on the hair, in metres.</summary>
        public float? OutlineHairScale { get; set; }
    }

    /// <summary>
    /// Scene-wide toon look. The values mirror the runtime LookProfile (snake_case in JSON).
    /// Colours are sRGB #RRGGBB.
    /// </summary>
    public class SceneLook
    {
        public string ShadowColor { get; set; }
        public float? ShadowThreshold { get; set; }
        public float? ShadowSoftness { get; set; }
        public string RimColor { get; set; }
        public float? RimPower { get; set; }
        public float? RimIntensity { get; set; }
        public string SpecColor { get; set; }
        public float? SpecIntensity { get; set; }
        public float? SpecThreshold { get; set; }
        public float? SpecSoftness { get; set; }
        public float? SpecPower { get; set; }
        public string OutlineColor { get; set; }
        public float? OutlineWidth { get; set; }
        public string AmbientColor { get; set; }
        public float? AmbientIntensity { get; set; }
    }

    public class SceneEnvironment
    {
        public string AmbientColor { get; set; }
        public float? AmbientIntensity { get; set; }
        /// <summary>Optional package-relative image path; empty falls back to the ambient color.</summary>
        public string Sky { get; set; }
        public SceneFog Fog { get; set; }
        public float? Exposure { get; set; }
    }

    public class SceneFog
    {
        public string Color { get; set; }
        public float? Density { get; set; }
    }

    public class SceneInstance
    {
        public string Id { get; set; }
        /// <summary>Package-relative glTF/GLB path.</summary>
        public string Asset { get; set; }
        /// <summary>Node path inside the asset; empty means the asset root.</summary>
        public string Node { get; set; }
        /// <summary>Another instance id, or empty for a root instance.</summary>
        public string Parent { get; set; }
        /// <summary>[x, y, z] in meters.</summary>
        public float[] Pos { get; set; }
        /// <summary>[x, y, z] in degrees, applied Y-X-Z.</summary>
        public float[] RotEulerDeg { get; set; }
        /// <summary>[x, y, z]; every component must be greater than zero.</summary>
        public float[] Scale { get; set; }
        /// <summary>Defaults to true.</summary>
        public bool Visible { get; set; } = true;
        /// <summary>
        /// Semantic role of the placed model; see <see cref="SceneInstanceRoles"/>. Empty for ordinary
        /// content. Roles let an author mark a model they built (walls as room_shell, a slab as floor)
        /// instead of the engine assuming a shell or floor exists.
        /// </summary>
        public string Role { get; set; }
        public List<MaterialOverrideDef> MaterialOverrides { get; set; }
    }

    public class MaterialOverrideDef
    {
        /// <summary>glTF node or material name.</summary>
        public string Node { get; set; }
        /// <summary>#RRGGBB.</summary>
        public string BaseColor { get; set; }
        /// <summary>#RRGGBB.</summary>
        public string EmissiveColor { get; set; }
        public float? EmissiveIntensity { get; set; }
        public float? Roughness { get; set; }
        public float? Metallic { get; set; }
    }

    public class SceneLight
    {
        public string Id { get; set; }
        /// <summary>ambient | directional | point | spot</summary>
        public string Type { get; set; }
        /// <summary>[x, y, z] in meters; not used by ambient.</summary>
        public float[] Pos { get; set; }
        /// <summary>[x, y, z] in degrees; one of rotation or look_at for directional/spot.</summary>
        public float[] RotEulerDeg { get; set; }
        /// <summary>[x, y, z] in meters; alternative to rot_euler_deg.</summary>
        public float[] LookAt { get; set; }
        /// <summary>#RRGGBB.</summary>
        public string ColorSrgb { get; set; }
        public float? Intensity { get; set; }
        /// <summary>Point/spot only; must be greater than zero.</summary>
        public float? RangeM { get; set; }
        /// <summary>Spot only; degrees in [1, 179].</summary>
        public float? SpotAngleDeg { get; set; }
        public bool Shadows { get; set; }
    }

    /// <summary>
    /// Roles an author can give a placed model so the engine knows what it is. A room shell is optional
    /// content the author builds and tags; nothing is generated or required by default. Several
    /// instances may share a role (a shell is usually several wall pieces).
    /// </summary>
    public static class SceneInstanceRoles
    {
        public const string RoomShell = "room_shell";
        public const string Floor = "floor";

        public static readonly string[] All = { RoomShell, Floor };

        public static bool IsValid(string role)
        {
            if (string.IsNullOrEmpty(role)) return true;
            return role == RoomShell || role == Floor;
        }
    }

    public static class SceneIds
    {
        /// <summary>Scene ids are ASCII letters, digits, underscore and hyphen.</summary>
        public static bool IsValid(string id)
        {
            if (string.IsNullOrEmpty(id)) return false;
            foreach (char c in id)
            {
                bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')
                          || c == '_' || c == '-';
                if (!ok) return false;
            }
            return true;
        }
    }

    /// <summary>Package-relative path rules for scene assets (scene-composition.md R-SC-2, R-SC-7).</summary>
    public static class ScenePaths
    {
        public const int MaxLength = 200;

        private static readonly string[] ModelExtensions = { ".glb", ".gltf" };
        private static readonly string[] ImageExtensions = { ".png", ".jpg", ".jpeg", ".webp" };
        private static readonly string[] AudioExtensions = { ".ogg", ".wav" };

        public static bool IsSafeModel(string path)
        {
            return IsSafe(path, ModelExtensions, false);
        }

        public static bool IsSafeImage(string path)
        {
            return IsSafe(path, ImageExtensions, false);
        }

        public static bool IsSafeAudio(string path)
        {
            return IsSafe(path, AudioExtensions, false);
        }

        /// <summary>
        /// A body, prop or micro-action clip reference. Animations are imported from glTF/VRM assets and are
        /// addressed by clip id, so the reference may omit a file extension; path safety rules still apply.
        /// </summary>
        public static bool IsSafeClip(string path)
        {
            return IsSafe(path, null, true);
        }

        private static bool IsSafe(string path, string[] extensions, bool allowNoExtension)
        {
            if (string.IsNullOrEmpty(path) || path.Length > MaxLength) return false;
            if (path[0] == '/' || path.IndexOf('\\') >= 0) return false;
            if (path.IndexOf("://", System.StringComparison.Ordinal) >= 0) return false;
            if (path.Length >= 2 && char.IsLetter(path[0]) && path[1] == ':') return false;

            foreach (char c in path)
                if (c < 0x20 || c == 0x7F) return false;

            var segments = path.Split('/');
            foreach (var segment in segments)
                if (segment.Length == 0 || segment == "." || segment == "..") return false;

            string last = segments[segments.Length - 1];
            int dot = last.LastIndexOf('.');
            if (dot < 0) return allowNoExtension;
            if (dot == 0 || dot == last.Length - 1) return false;
            if (extensions == null) return true;
            string extension = last.Substring(dot).ToLowerInvariant();
            foreach (var allowed in extensions)
                if (string.Equals(extension, allowed, System.StringComparison.Ordinal)) return true;
            return false;
        }
    }

    public static class SceneLightTypes
    {
        public const string Ambient = "ambient";
        public const string Directional = "directional";
        public const string Point = "point";
        public const string Spot = "spot";

        public static readonly string[] All = { Ambient, Directional, Point, Spot };
    }

    public enum SceneIssueSeverity
    {
        Error,
        Warning
    }

    /// <summary>One scene problem. Errors block export; warnings need author confirmation.</summary>
    public sealed class SceneIssue
    {
        public string Code { get; set; }
        public string Path { get; set; }
        public string Message { get; set; }
        public SceneIssueSeverity Severity { get; set; }

        public override string ToString()
        {
            return string.IsNullOrEmpty(Path) ? Code + ": " + Message : Code + " [" + Path + "]: " + Message;
        }
    }

    public static class SceneIssueCodes
    {
        public const string SchemaUnsupported = "schema_unsupported";
        public const string IdInvalid = "id_invalid";
        public const string DuplicateId = "duplicate_id";
        public const string AssetInvalid = "asset_invalid";
        public const string AssetMissing = "asset_missing";
        public const string ParentMissing = "parent_missing";
        public const string ParentCycle = "parent_cycle";
        public const string TransformInvalid = "transform_invalid";
        public const string MaterialInvalid = "material_invalid";
        public const string LightInvalid = "light_invalid";
        public const string TooManyLights = "too_many_lights";
        public const string AmbientDuplicate = "ambient_duplicate";
        public const string EnvironmentInvalid = "environment_invalid";
        public const string LookInvalid = "look_invalid";
        public const string GradeInvalid = "grade_invalid";
        public const string RoleInvalid = "role_invalid";
        public const string MissingSceneInstance = "missing_scene_instance";
        public const string HiddenInstanceReferenced = "hidden_instance_referenced";
    }
}
