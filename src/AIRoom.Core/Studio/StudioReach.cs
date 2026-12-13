using System;
using System.Numerics;

namespace AIRoom.Core
{
    /// <summary>Seated fixture oriented by the authored anchor. Y is up. No Unity dependencies,
    /// random sampling or per-frame integration. Distances are in metres.</summary>
    internal sealed class StudioReach
    {
        private const float Margin = .01f;
        private readonly Vector3 _shoulder;
        private readonly Vector3 _mouth;
        private readonly Vector3 _grip;
        private readonly Vector3 _rest, _pole;
        private readonly float _upper, _lower, _gripError, _rimError;
        private readonly string _failure;
        private readonly Vector3? _suggestion;
        private float Max => _upper + _lower - Margin;
        private float Min => Math.Abs(_upper - _lower) + Margin;
        public bool Reachable => _failure == null;
        public Vector3 Rest => _rest;
        public Vector3 Grip => _grip;
        public Vector3 Lifted => _grip + LiftOffset;
        public Vector3 Mouth => _mouth;
        private static readonly Vector3 LiftOffset = Vector3.UnitY * .12f;

        public StudioReach(Vector3 grip, float[] seat, Vector3 forward, StudioRig rig)
        {
            if (seat == null || seat.Length != 3 || !ValidLength(rig.UpperArmM) ||
                !ValidLength(rig.ForearmM) || !Finite(rig.GripErrorM) || !Finite(rig.RimErrorM))
                throw new ArgumentException("Invalid studio rig or seat.");
            _upper = rig.UpperArmM;
            _lower = rig.ForearmM;
            _gripError = rig.GripErrorM;
            _rimError = rig.RimErrorM;
            var up = Vector3.UnitY;
            var right = Vector3.Cross(up, forward);
            var anchor = new Vector3(seat[0], seat[1], seat[2]);
            _shoulder = anchor + right * .17f + up * .60f + forward * .04f;
            _rest = anchor + right * .20f + up * .35f + forward * .15f;
            _pole = right - up;
            // The desired wrist position accounts for the offset from grip to cup rim.
            _mouth = anchor + right * .03f + up * .67f + forward * .17f;
            _grip = grip;
            _failure = Check(_grip);
            if (_failure == "too_far" || _failure == "lift_path") _suggestion = Suggest();
        }

        private static bool ValidLength(float length) => length > .01f && length < 2f;
        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        private static float[] Components(Vector3 v) => new[] { v.X, v.Y, v.Z };

        public StudioReachInfo Describe() => new StudioReachInfo
        {
            Shoulder = Components(_shoulder), Grip = Components(_grip),
            DistanceM = Vector3.Distance(_shoulder, _grip), MaxReachM = Max, MinReachM = Min,
            Failure = _failure, SuggestedWorldDelta = _suggestion.HasValue ? Components(_suggestion.Value) : null
        };

        private string Check(Vector3 grip)
        {
            float distance = Vector3.Distance(_shoulder, grip);
            if (distance > Max) return "too_far";
            if (distance < Min) return "too_close";
            if (!CanTraverse(_rest, grip)) return "approach_path";
            var lifted = grip + LiftOffset;
            if (!CanTraverse(grip, lifted)) return "lift_path";
            return CanTraverse(lifted, _mouth) ? null : "sip_path";
        }

        private Vector3? Suggest()
        {
            // Keep the support height. Only return a candidate that passes all three segments.
            var direction = _shoulder - _grip;
            direction.Y = 0;
            if (direction.LengthSquared() < 1e-8f) return null;
            for (int step = 1; step <= 32; step++)
            {
                var delta = direction * (step / 32f);
                if (Check(_grip + delta) == null) return delta;
            }
            return null;
        }

        // The reachable shell is convex on the outside, but has an inner exclusion sphere.
        // The two endpoints and the closest point test the entire straight segment.
        private bool CanTraverse(Vector3 a, Vector3 b)
        {
            var ab = b - a;
            float t = ab.LengthSquared() == 0 ? 0 :
                Math.Clamp(Vector3.Dot(_shoulder - a, ab) / ab.LengthSquared(), 0f, 1f);
            return Vector3.Distance(a, _shoulder) <= Max && Vector3.Distance(b, _shoulder) <= Max &&
                Vector3.Distance(a + t * ab, _shoulder) >= Min;
        }

        // Solve the two links in the elbow pole plane. Check the end point after
        // calibration rather than snapping a prop to a requested hand position.
        private Vector3 Wrist(Vector3 target, out Vector3 elbow)
        {
            var arm = target - _shoulder;
            float d = arm.Length();
            var forward = arm / d;
            var normal = Vector3.Cross(forward, _pole);
            if (normal.LengthSquared() < 1e-10f) normal = Vector3.Cross(forward, Vector3.UnitY);
            var side = Vector3.Normalize(Vector3.Cross(normal, forward));
            float along = (_upper * _upper - _lower * _lower + d * d) / (2f * d);
            float height = (float)Math.Sqrt(Math.Max(0f, _upper * _upper - along * along));
            elbow = _shoulder + forward * along + side * height;
            return elbow + Vector3.Normalize(target - elbow) * _lower;
        }

        public StudioArmPose Solve(Vector3 point, bool held)
        {
            var wrist = Wrist(point, out var elbow);
            return new StudioArmPose
            {
                Shoulder = Components(_shoulder), Elbow = Components(elbow),
                Wrist = Components(wrist), PropGrip = Components(held ? wrist : _grip)
            };
        }

        private bool Contact(Vector3 target, float error, float tolerance) =>
            Reachable && Vector3.Distance(Wrist(target, out _) + Vector3.UnitY * error, target) <= tolerance + 1e-6f;

        public bool HasGrip() => Contact(_grip, _gripError, .01f);
        public bool AtMouth() => Contact(_mouth, _rimError, .015f);
    }
}
