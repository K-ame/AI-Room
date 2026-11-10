using System;
using System.Collections.Generic;

namespace AIRoom.Core
{
    /// <summary>Where the character is and what it is doing physically.</summary>
    public class SelfState
    {
        /// <summary>"objectId/anchorId", "camera:cameraId" or null when standing somewhere in a zone.</summary>
        public string AnchorKey { get; set; }
        public string Zone { get; set; }
        /// <summary>[x, z] on the floor plane, null when unknown.</summary>
        public float[] Pos { get; set; }
        /// <summary>standing | sitting | lying | leaning</summary>
        public string Posture { get; set; }
        public string LastEmotion { get; set; }
        /// <summary>Strength 0..1 of the last emote; absent means the playback default.</summary>
        public double? LastEmotionIntensity { get; set; }
        /// <summary>When the last emote segment finished; playback times the facial expression from it.</summary>
        public DateTime? LastEmotionAt { get; set; }
        /// <summary>The text of the last say segment; playback drives the speaking mouth from it.</summary>
        public string LastSayText { get; set; }
        /// <summary>When the last say segment finished.</summary>
        public DateTime? LastSayAt { get; set; }
        /// <summary>What the eyes are on right now (object id, "observer", "camera", "away") or null.</summary>
        public string Gaze { get; set; }
    }

    public static class SegKinds
    {
        public const string Travel = "travel";
        public const string Use = "use";
        public const string Idle = "idle";
        public const string Look = "look";
        public const string Emote = "emote";
        public const string Say = "say";
        public const string ApproachHold = "approach_hold";
    }

    /// <summary>One executable piece of a plan step (a step like "use bookshelf" may expand to travel + use).</summary>
    public class Segment
    {
        public string Kind { get; set; }
        public string StepType { get; set; }
        public string Verb { get; set; }
        public string ObjectId { get; set; }
        public string Label { get; set; }
        public double Seconds { get; set; }
        public bool Interruptible { get; set; }
        /// <summary>Do not write this segment to the life log (implicit travel).</summary>
        public bool Silent { get; set; }
        public double StepMinutes { get; set; }

        // Pose effect (travel: applied on arrival; everything else: applied on start)
        public bool HasPose { get; set; }
        public string ToAnchorKey { get; set; }
        public string ToZone { get; set; }
        public float[] ToPos { get; set; }
        public string ToPosture { get; set; }

        // Other effects
        public string SetsObject { get; set; }
        public Dictionary<string, string> Sets { get; set; }
        public string Emotion { get; set; }
        /// <summary>Emote strength 0..1 from the plan step; absent means the playback default.</summary>
        public double? Intensity { get; set; }
        public string SayText { get; set; }
        public string Gaze { get; set; }
        public bool MarksCameraApproach { get; set; }
    }

    public class ActiveSegment
    {
        public Segment Segment { get; set; }
        public DateTime Start { get; set; }
        public DateTime End { get; set; }
    }

    /// <summary>Version tags written into snapshot files. Unknown future versions must be refused.</summary>
    public static class SnapshotSchemas
    {
        public const string Current = "airoom.state/1";
    }

    /// <summary>Everything needed to resume a room after a restart.</summary>
    public class WorldSnapshot
    {
        /// <summary>Null in files written before versioning; such legacy files are still accepted.</summary>
        public string Schema { get; set; }
        public string RoomId { get; set; }
        /// <summary>Monotonic room revision at export time (see ObserveResult.Revision).</summary>
        public long Revision { get; set; }
        public DateTime Cursor { get; set; }
        public SelfState Self { get; set; }
        public Dictionary<string, Dictionary<string, string>> ObjectStates { get; set; }
        public List<PlanStep> Queue { get; set; }
        public List<Segment> Pending { get; set; }
        public ActiveSegment Current { get; set; }
        public bool ObserverPresent { get; set; }
        public DateTime ObserverSince { get; set; }
        public DateTime? LastCameraApproach { get; set; }
        public string LastDaypart { get; set; }
        public List<LifeLogEntry> Log { get; set; }
    }
}
