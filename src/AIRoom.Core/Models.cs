using System.Collections.Generic;

namespace AIRoom.Core
{
    // =====================================================================
    //  Room definition  (room.airoom.json, pure data, no executable code)
    // =====================================================================

    public class RoomDefinition
    {
        public string Schema { get; set; }
        public string Id { get; set; }
        public string Name { get; set; }
        /// <summary>Where the character is when the room first starts (optional).</summary>
        public StartDef Start { get; set; }
        public List<ZoneDef> Zones { get; set; } = new List<ZoneDef>();
        public List<ObjectDef> Objects { get; set; } = new List<ObjectDef>();
        /// <summary>Fixed viewing cameras (ADR-0009). List order matters: the first one is the fallback primary.</summary>
        public List<CameraDef> Cameras { get; set; } = new List<CameraDef>();
        /// <summary>Body, prop, micro-action and sound bindings for logical segments (ADR-0016, performance-layer.md).</summary>
        public List<PerformanceDef> Performances { get; set; }
        /// <summary>Camera cuts triggered by segments, gaze and object-state changes (ADR-0016).</summary>
        public List<CueDef> Cues { get; set; }
        /// <summary>Room-level ambient and effect audio declarations (ADR-0011, audio.md). Data only.</summary>
        public AudioDef Audio { get; set; }

        /// <summary>The camera the Agent treats as "the camera": the one marked primary, else the first one.</summary>
        public CameraDef PrimaryCamera()
        {
            if (Cameras == null || Cameras.Count == 0) return null;
            foreach (var camera in Cameras)
                if (camera != null && camera.Primary == true) return camera;
            return Cameras[0];
        }
    }

    public class StartDef
    {
        /// <summary>Anchor key in the form "objectId/anchorId".</summary>
        public string Anchor { get; set; }
        public string Zone { get; set; }
        public string Posture { get; set; }
    }

    public class ZoneDef
    {
        public string Id { get; set; }
        public string Label { get; set; }
        public List<string> Purposes { get; set; } = new List<string>();
        public string Light { get; set; }
    }

    public class ObjectDef
    {
        public string Id { get; set; }
        public string Type { get; set; }
        public string Label { get; set; }
        /// <summary>Scene node path in the host engine (opaque to the core).</summary>
        public string Node { get; set; }
        public string Zone { get; set; }
        public List<AnchorDef> Anchors { get; set; } = new List<AnchorDef>();
        public List<AffordanceDef> Affordances { get; set; } = new List<AffordanceDef>();
        /// <summary>Allowed values per state key, e.g. fill: [empty, half, full].</summary>
        public Dictionary<string, List<string>> States { get; set; }
        /// <summary>Initial values per state key.</summary>
        public Dictionary<string, string> State { get; set; }
        /// <summary>Optional visual mapping per state value (engine side).</summary>
        public Dictionary<string, Dictionary<string, string>> StateVisuals { get; set; }
        /// <summary>True when produced by automatic inference.</summary>
        public bool Inferred { get; set; }
        /// <summary>True when a creator confirmed the inferred data.</summary>
        public bool Confirmed { get; set; }
    }

    public class AnchorDef
    {
        public string Id { get; set; }
        /// <summary>sit | lie | stand | touch | lean</summary>
        public string Pose { get; set; }
        /// <summary>[x, y, z] in meters (y is up). Optional.</summary>
        public float[] Pos { get; set; }
        /// <summary>Where the character faces: an object id or an absolute yaw. Optional.</summary>
        public FacingDef Facing { get; set; }
    }

    public class AffordanceDef
    {
        public string Verb { get; set; }
        /// <summary>Local anchor id, or "otherObject/anchorId" to reuse another object's anchor.</summary>
        public string Anchor { get; set; }
        /// <summary>State changes applied to this object when the activity completes.</summary>
        public Dictionary<string, string> Sets { get; set; }
        public double? DefaultDurationMin { get; set; }
    }

    /// <summary>Explicit facing (ADR-0009): exactly one of <see cref="Object"/> or <see cref="Yaw"/> is set.</summary>
    public class FacingDef
    {
        /// <summary>Object id to face on the horizontal plane.</summary>
        public string Object { get; set; }
        /// <summary>Absolute yaw in degrees, 0 to less than 360, measured from +Z toward +X.</summary>
        public double? Yaw { get; set; }
    }

    public class CameraDef
    {
        public string Id { get; set; }
        public string Label { get; set; }
        /// <summary>Scene instance id, when the camera view follows an authored node.</summary>
        public string Node { get; set; }
        /// <summary>Camera position [x, y, z] in meters. Must be paired with <see cref="LookAt"/>.</summary>
        public float[] Pos { get; set; }
        /// <summary>Point the camera looks at [x, y, z] in meters.</summary>
        public float[] LookAt { get; set; }
        /// <summary>Vertical field of view in degrees, 10 to 120.</summary>
        public double? FovDeg { get; set; }
        /// <summary>True for the camera the Agent treats as "the camera". At most one camera may set it.</summary>
        public bool? Primary { get; set; }
        /// <summary>Camera role for the director (ADR-0016): wide, medium, closeup or insert. Defaults to wide.</summary>
        public string Role { get; set; }
        /// <summary>Where the character stands when walking up to this camera. Only the primary camera uses it.</summary>
        public ApproachAnchorDef ApproachAnchor { get; set; }
    }

    public static class CameraRoles
    {
        public const string Wide = "wide";
        public const string Medium = "medium";
        public const string Closeup = "closeup";
        public const string Insert = "insert";

        public static readonly string[] All = { Wide, Medium, Closeup, Insert };
    }

    public class ApproachAnchorDef
    {
        public float[] Pos { get; set; }
        public FacingDef Facing { get; set; }
    }

    // =====================================================================
    //  Performance layer and camera director (ADR-0016, performance-layer.md)
    //  Pure declarative data: clips are package-relative references, never code.
    // =====================================================================

    /// <summary>How a logical segment is performed: body clip, paired prop clips, micro-actions and sound cues.</summary>
    public class PerformanceDef
    {
        public string Id { get; set; }
        public PerformanceMatchDef Match { get; set; }
        public PerformanceBodyDef Body { get; set; }
        /// <summary>Optional facial expression held for the whole segment.</summary>
        public PerformanceExpressionDef Expression { get; set; }
        public List<PropClipDef> Props { get; set; }
        public List<MicroActionDef> Micro { get; set; }
        public List<SoundCueDef> Sounds { get; set; }
    }

    /// <summary>
    /// A facial expression bound to a performance. The name is a VRM expression preset
    /// (happy/angry/sad/relaxed/surprised/neutral) or a custom expression authored on the avatar.
    /// Procedural channels (blink, mouth, eye look) belong to the player and may not be bound.
    /// </summary>
    public class PerformanceExpressionDef
    {
        public string Name { get; set; }
        /// <summary>0..1; playback defaults to 1.</summary>
        public double? Weight { get; set; }
    }

    /// <summary>Canonical expression names shared by the room format, the editor and the player.</summary>
    public static class FacialExpressions
    {
        public const string Happy = "happy";
        public const string Angry = "angry";
        public const string Sad = "sad";
        public const string Relaxed = "relaxed";
        public const string Surprised = "surprised";
        public const string Neutral = "neutral";

        public static readonly string[] Presets = { Happy, Angry, Sad, Relaxed, Surprised, Neutral };

        /// <summary>
        /// Channels the player drives itself (blink, mouth shapes, eye look), normalized:
        /// lower-case with separators removed. Both VRM 0.x and 1.0 spellings are listed.
        /// </summary>
        public static readonly string[] ReservedChannels =
        {
            "blink", "blinkl", "blinkr", "blinkleft", "blinkright",
            "a", "i", "u", "e", "o",
            "aa", "ih", "ou", "ee", "oh",
            "lookup", "lookdown", "lookleft", "lookright"
        };

        /// <summary>True when the name matches a procedural channel; ignores case, '_', '-' and spaces.</summary>
        public static bool IsReservedChannel(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            string normalized = NormalizeChannel(name);
            foreach (string channel in ReservedChannels)
                if (string.Equals(channel, normalized, System.StringComparison.Ordinal)) return true;
            return false;
        }

        private static string NormalizeChannel(string name)
        {
            string lower = name.ToLowerInvariant()
                .Replace("_", string.Empty)
                .Replace("-", string.Empty)
                .Replace(".", string.Empty)
                .Replace(" ", string.Empty);
            return lower;
        }
    }

    /// <summary>Binding rule. More specific matches win: verb+object+anchor &gt; verb+object &gt; verb+anchor &gt; verb.</summary>
    public class PerformanceMatchDef
    {
        public string Verb { get; set; }
        public string Object { get; set; }
        /// <summary>Local anchor id, or objectId/anchorId.</summary>
        public string Anchor { get; set; }
    }

    public class PerformanceBodyDef
    {
        /// <summary>Package-relative clip reference.</summary>
        public string Clip { get; set; }
        /// <summary>Defaults to false: the clip plays once and settles.</summary>
        public bool? Loop { get; set; }
    }

    /// <summary>A prop animation paired with the body clip. Start/end are normalized segment progress in [0, 1].</summary>
    public class PropClipDef
    {
        public string Object { get; set; }
        public string Clip { get; set; }
        public double? Start { get; set; }
        public double? End { get; set; }
    }

    public static class MicroActionPhases
    {
        public const string Early = "early";
        public const string Mid = "mid";
        public const string Late = "late";

        /// <summary>End of the early phase: [0, 0.34). Playback and the editor timeline share this boundary.</summary>
        public const double EarlyEnd = 0.34;
        /// <summary>End of the mid phase: [0.34, 0.67).</summary>
        public const double MidEnd = 0.67;

        public static readonly string[] All = { Early, Mid, Late };
    }

    public class MicroActionDef
    {
        public string Clip { get; set; }
        /// <summary>early, mid or late.</summary>
        public string At { get; set; }
    }

    /// <summary>An optional sound cue (ADR-0011). Absent sounds mean silence; no assets are built in.</summary>
    public class SoundCueDef
    {
        /// <summary>start, end, micro:&lt;clipId&gt;, state:&lt;objectId&gt; or gaze.</summary>
        public string On { get; set; }
        public string Clip { get; set; }
        public double? Volume { get; set; }
        public bool? Loop { get; set; }
        public bool? Spatial { get; set; }
    }

    // =====================================================================
    //  Room audio (ADR-0011, audio.md)
    //  Declarations only. Core never opens, decodes or plays a file; the
    //  playback layer (Unity) owns all reading and device handling.
    // =====================================================================

    /// <summary>Optional room-wide audio. Absent or empty means silence, which is always valid.</summary>
    public class AudioDef
    {
        public List<AmbientAudioDef> Ambient { get; set; }
        public List<EffectAudioDef> Effects { get; set; }
    }

    /// <summary>A looping (or once-through) environment track.</summary>
    public class AmbientAudioDef
    {
        public string Id { get; set; }
        /// <summary>Package-relative path under assets/audio/.</summary>
        public string File { get; set; }
        /// <summary>0 to 1; the playback layer defaults to 0.5.</summary>
        public double? Volume { get; set; }
        /// <summary>The playback layer defaults to true.</summary>
        public bool? Loop { get; set; }
        /// <summary>Fade in and out in milliseconds, 0 to 10000; default 500.</summary>
        public int? FadeMs { get; set; }
    }

    /// <summary>A one-shot effect bound to an object verb.</summary>
    public class EffectAudioDef
    {
        public string Id { get; set; }
        /// <summary>Package-relative path under assets/audio/.</summary>
        public string File { get; set; }
        /// <summary>0 to 1; the playback layer defaults to 0.7.</summary>
        public double? Volume { get; set; }
        public AudioOnDef On { get; set; }
        /// <summary>start or finish; default start.</summary>
        public string When { get; set; }
    }

    public class AudioOnDef
    {
        public string Object { get; set; }
        public string Verb { get; set; }
    }

    public static class AudioWhen
    {
        public const string Start = "start";
        public const string Finish = "finish";

        public static readonly string[] All = { Start, Finish };
    }

    public static class CueEvents
    {
        public const string SegmentStarted = "segment_started";
        public const string SegmentFinished = "segment_finished";
        public const string GazeChanged = "gaze_changed";
        public const string StateChanged = "state_changed";

        public static readonly string[] All = { SegmentStarted, SegmentFinished, GazeChanged, StateChanged };
    }

    /// <summary>A camera cut triggered by a segment, gaze or object-state change. Priority 20+ may cut during travel.</summary>
    public class CueDef
    {
        public string Id { get; set; }
        /// <summary>segment_started, segment_finished, gaze_changed or state_changed.</summary>
        public string On { get; set; }
        /// <summary>Segment shape such as use:draw or emote:laugh. Required by the segment events.</summary>
        public string Segment { get; set; }
        /// <summary>Object id, observer, camera or away. Required by gaze_changed.</summary>
        public string Gaze { get; set; }
        /// <summary>objectId:key=value. Required by state_changed.</summary>
        public string State { get; set; }
        /// <summary>Target camera id. Required.</summary>
        public string Camera { get; set; }
        public int? Priority { get; set; }
        /// <summary>Longest dwell in seconds for this shot.</summary>
        public double? HoldS { get; set; }
        /// <summary>Overrides the default shortest dwell. Never below 0.5 seconds.</summary>
        public double? MinDwellS { get; set; }
    }

    // =====================================================================
    //  Agent-facing API (the only things an agent can see or do)
    // =====================================================================

    public static class StepTypes
    {
        public const string GoTo = "go_to";
        public const string Use = "use";
        public const string Idle = "idle";
        public const string Look = "look";
        public const string Emote = "emote";
        public const string Say = "say";
        public const string ApproachCamera = "approach_camera";

        public static readonly string[] All = { GoTo, Use, Idle, Look, Emote, Say, ApproachCamera };
    }

    public static class Reasons
    {
        public const string UnknownTarget = "unknown_target";
        public const string VerbNotSupported = "verb_not_supported";
        public const string Cooldown = "cooldown";
        public const string ObserverHidden = "observer_hidden";
        public const string ObserverAbsent = "observer_absent";
        public const string NoCamera = "no_camera";
        public const string TooManySteps = "too_many_steps";
        public const string InvalidParam = "invalid_param";
        /// <summary>The plan carried if_revision and the room has changed since that observation.</summary>
        public const string StaleObserve = "stale_observe";
    }

    public class PlanStep
    {
        public string Type { get; set; }
        public string Target { get; set; }
        public string Object { get; set; }
        public string Verb { get; set; }
        public double? DurationMin { get; set; }
        public string Posture { get; set; }
        public string At { get; set; }
        public double? HoldS { get; set; }
        public string Emotion { get; set; }
        public double? Intensity { get; set; }
        public string Symbol { get; set; }
        public string Text { get; set; }
    }

    public class PlanRequest
    {
        public List<PlanStep> Steps { get; set; } = new List<PlanStep>();
        public bool Replace { get; set; }
        /// <summary>Optional client-generated id. Repeating it returns the first result instead of enqueuing twice.</summary>
        public string PlanId { get; set; }
        /// <summary>Optional revision from Observe. When it no longer matches, the plan is refused as stale.</summary>
        public long? IfRevision { get; set; }
    }

    public class RejectedStep
    {
        public int Index { get; set; }
        public string Reason { get; set; }
        public string Detail { get; set; }
    }

    public class PlanResult
    {
        public bool Accepted { get; set; }
        public string ExpectedEnd { get; set; }
        public List<RejectedStep> Rejected { get; set; } = new List<RejectedStep>();
        public int NextWakeHintMin { get; set; }
        /// <summary>Echo of request.plan_id, when one was given.</summary>
        public string PlanId { get; set; }
        /// <summary>Room revision at the time this result was produced.</summary>
        public long Revision { get; set; }
    }

    public class LogRequest
    {
        public string Text { get; set; }
    }

    public class ObserveResult
    {
        public TimeInfo Time { get; set; }
        public SelfInfo Self { get; set; }
        public List<ZoneInfo> Zones { get; set; }
        public List<NearbyObject> Nearby { get; set; }
        /// <summary>Omitted in bystander mode.</summary>
        public ObserverInfo Observer { get; set; }
        /// <summary>Omitted in bystander mode.</summary>
        public CameraInfo Camera { get; set; }
        public List<string> Recent { get; set; }
        public int NextWakeHintMin { get; set; }
        /// <summary>Monotonic room revision. Pass it back as plan.if_revision to refuse a stale plan.</summary>
        public long Revision { get; set; }
    }

    public class TimeInfo
    {
        public string Local { get; set; }
        public string Daypart { get; set; }
    }

    public class SelfInfo
    {
        public string At { get; set; }
        public string Zone { get; set; }
        public string Posture { get; set; }
        /// <summary>Null when the character has nothing to do.</summary>
        public ActivityInfo Activity { get; set; }
        public List<string> Queued { get; set; }
        public string BusyUntil { get; set; }
        public string LastEmotion { get; set; }
    }

    public class ActivityInfo
    {
        public string Verb { get; set; }
        public string Object { get; set; }
        public double RemainingMin { get; set; }
        public bool Interruptible { get; set; }
    }

    public class ZoneInfo
    {
        public string Id { get; set; }
        public string Label { get; set; }
        public List<string> Purposes { get; set; }
    }

    public class NearbyObject
    {
        public string Id { get; set; }
        public string Type { get; set; }
        public string Label { get; set; }
        public string Zone { get; set; }
        public Dictionary<string, string> State { get; set; }
        public List<string> Can { get; set; }
    }

    public class ObserverInfo
    {
        public bool Present { get; set; }
        public int? SinceMin { get; set; }
    }

    public class CameraInfo
    {
        public string Id { get; set; }
        /// <summary>True only when approach_camera would be accepted right now.</summary>
        public bool Approachable { get; set; }
    }
}
