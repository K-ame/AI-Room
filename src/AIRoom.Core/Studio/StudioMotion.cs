using System;
using System.Numerics;

namespace AIRoom.Core
{
    internal enum StudioContact { Gripped, MissedGrip, RimAtMouth, MissedRim, Released, Finished, Recovered }

    /// <summary>
    /// Body clock and contact sampling. A motion owns no world state, inventory or goal.
    /// Its events are consumed by World even when no renderer is attached.
    /// </summary>
    internal sealed class StudioMotion
    {
        private const int GripMs = 600, LiftMs = 950, ContactMs = 1800;
        private const int LeaveMs = 2400, LowerMs = 2850, ReleaseMs = 3200, SettleMs = 4000;
        private const int LookMs = 3000, RecoveryMs = 800;
        private readonly DateTime _start;
        private readonly StudioReach _arm;
        private DateTime _recoveryStart;
        private float _recoveryDistance;
        private string _phase;
        private DateTime _deadline;

        private StudioMotion(DateTime start, StudioReach arm)
        {
            _start = start;
            _arm = arm;
            if (arm == null) Set("look", LookMs);
            else Set("reach", GripMs);
        }

        public static StudioMotion Look(DateTime start) => new StudioMotion(start, null);
        public static StudioMotion Drink(DateTime start, StudioReach arm) =>
            new StudioMotion(start, arm ?? throw new ArgumentNullException(nameof(arm)));

        public bool ReservesHand => _arm != null;
        public string[] Reservations => ReservesHand ? new[] { "gaze", "right_hand", "support" } : new[] { "gaze" };

        public void Describe(StudioAction action)
        {
            action.Phase = _phase;
            action.NextAt = _deadline;
        }

        private void Set(string phase, int offsetMs)
        {
            _phase = phase;
            _deadline = _start.AddMilliseconds(offsetMs);
        }

        public void Recover(DateTime now)
        {
            _recoveryDistance = Travel((now - _start).TotalMilliseconds);
            _recoveryStart = now;
            _phase = "recover";
            _deadline = now.AddMilliseconds(RecoveryMs);
        }

        public StudioContact Advance()
        {
            switch (_phase)
            {
                case "reach":
                    if (!_arm.HasGrip()) return StudioContact.MissedGrip;
                    Set("lift", ContactMs);
                    return StudioContact.Gripped;
                case "lift":
                    if (!_arm.AtMouth()) return StudioContact.MissedRim;
                    Set("sip", ReleaseMs);
                    return StudioContact.RimAtMouth;
                case "sip":
                    Set("settle", SettleMs);
                    return StudioContact.Released;
                case "look":
                case "settle":
                    return StudioContact.Finished;
                case "recover":
                    return StudioContact.Recovered;
                default:
                    throw new InvalidOperationException("Invalid studio motion phase.");
            }
        }

        private static float Ease(double elapsed, int from, int to)
        {
            float t = (float)Math.Clamp((elapsed - from) / (to - from), 0, 1);
            return t * t * (3 - 2 * t);
        }

        // 0 at the support, 1 above it, 2 at the mouth. Recovery reverses only the path actually travelled.
        private static float Travel(double ms)
        {
            if (ms < LiftMs) return Ease(ms, GripMs, LiftMs);
            if (ms < LeaveMs) return 1 + Ease(ms, LiftMs, ContactMs);
            if (ms < LowerMs) return 2 - Ease(ms, LeaveMs, LowerMs);
            return 1 - Ease(ms, LowerMs, ReleaseMs);
        }

        public StudioArmPose Sample(DateTime now, bool held)
        {
            if (_arm == null) return null;
            double ms = (now - _start).TotalMilliseconds;
            Vector3 target;
            if (_phase == "reach") target = Vector3.Lerp(_arm.Rest, _arm.Grip, Ease(ms, 0, GripMs));
            else if (_phase == "settle") target = Vector3.Lerp(_arm.Grip, _arm.Rest, Ease(ms, ReleaseMs, SettleMs));
            else
            {
                float distance = _phase == "recover"
                    ? _recoveryDistance * (1 - Ease((now - _recoveryStart).TotalMilliseconds, 0, RecoveryMs))
                    : Travel(ms);
                target = distance < 1 ? Vector3.Lerp(_arm.Grip, _arm.Lifted, distance)
                    : Vector3.Lerp(_arm.Lifted, _arm.Mouth, distance - 1);
            }
            return _arm.Solve(target, held);
        }
    }
}
