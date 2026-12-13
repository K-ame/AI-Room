using System;
using System.Collections.Generic;

namespace AIRoom.Core
{
    /// <summary>Seated rig in metres in the studio frame. The two final values are
    /// residuals of the hand and prop calibration relative to the planned contacts.</summary>
    public sealed class StudioRig
    {
        public float UpperArmM { get; set; } = 0.30f;
        public float ForearmM { get; set; } = 0.28f;
        public float GripErrorM { get; set; }
        public float RimErrorM { get; set; }
    }

    /// <summary>The only part chosen by an agent. The client supplies the request envelope.</summary>
    public sealed class StudioChoice
    {
        internal StudioChoice Copy() => (StudioChoice)MemberwiseClone();

        internal bool Matches(StudioChoice other) => other != null && Kind == other.Kind &&
            Verb == other.Verb && Target == other.Target && ActionId == other.ActionId;

        public string Kind { get; set; }
        public string Verb { get; set; }
        public string Target { get; set; }
        public string ActionId { get; set; }
    }

    public sealed class StudioRequest
    {
        public string SessionId { get; set; }
        public long RequestId { get; set; }
        public long? IfRevision { get; set; }
        public string GoalId { get; set; }
        public StudioChoice Choice { get; set; }
    }

    public sealed class StudioReceipt
    {
        internal StudioReceipt Copy() => (StudioReceipt)MemberwiseClone();
        public long RequestId { get; set; }
        public long Revision { get; set; }
        public bool Accepted { get; set; }
        public string Reason { get; set; }
        public string GoalId { get; set; }
        public string ActionId { get; set; }
    }

    public sealed class StudioTarget
    {
        public string Id { get; set; }
        public string Label { get; set; }
        public string Verb { get; set; }
        public string Status { get; set; }
        public string Fill { get; set; }
        public StudioReachInfo Reach { get; set; }
    }

    /// <summary>World-space measurements for a specific body and authored prop. All lengths are metres.</summary>
    public sealed class StudioReachInfo
    {
        public float[] Shoulder { get; set; }
        public float[] Grip { get; set; }
        public float DistanceM { get; set; }
        public float MaxReachM { get; set; }
        public float MinReachM { get; set; }
        public string Failure { get; set; }
        public float[] SuggestedWorldDelta { get; set; }
    }

    public sealed class StudioGoal
    {
        public string Id { get; set; }
        public string Verb { get; set; }
        public string Target { get; set; }
        public long ProgressMs { get; set; }
        public long DurationMs { get; set; }
        public bool Paused { get; set; }
    }

    public sealed class StudioAction
    {
        internal StudioAction Copy() => (StudioAction)MemberwiseClone();
        public string Id { get; set; }
        public string Verb { get; set; }
        public string Target { get; set; }
        public string Phase { get; set; }
        public DateTime StartedAt { get; set; }
        public DateTime NextAt { get; set; }
        public string Outcome { get; set; }
        public string EffectId { get; set; }
    }

    public sealed class StudioReplay
    {
        public string GoalId { get; set; }
        public StudioChoice Choice { get; set; }
        public StudioReceipt Receipt { get; set; }
    }

    public sealed class StudioArmPose
    {
        public float[] Shoulder { get; set; }
        public float[] Elbow { get; set; }
        public float[] Wrist { get; set; }
        public float[] PropGrip { get; set; }
    }

    public sealed class StudioObservation
    {
        public string SessionId { get; set; }
        public long NextRequestId { get; set; }
        public long Revision { get; set; }
        public DateTime At { get; set; }
        public StudioGoal Goal { get; set; }
        public StudioAction Action { get; set; }
        public StudioAction LastAction { get; set; }
        public StudioArmPose Arm { get; set; }
        public string[] Reservations { get; set; }
        public string Gaze { get; set; }
        public string Holder { get; set; }
        public string Fill { get; set; }
        public string DrinkStatus { get; set; }
        public List<StudioTarget> Targets { get; set; }
        public List<string> Recent { get; set; }
        public List<StudioChoice> Options { get; set; } = new List<StudioChoice>();
    }
}
