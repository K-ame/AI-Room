using System;
using System.Collections.Generic;
using System.Numerics;

namespace AIRoom.Core
{
    /// <summary>Fixed seated fixture. Y is up, the actor faces -Z. No Unity dependencies,
    /// random sampling or per-frame integration. Distances are in metres.</summary>
    internal sealed class StudioReach
    {
        private const float Margin = .01f;
        private readonly Vector3 _shoulder;
        private readonly Vector3 _mouth;
        private readonly Vector3 _grip;
        private readonly Vector3 _lipOffset = new Vector3(.03f, .07f, .02f);
        private readonly float _upper, _lower, _gripError, _rimError;
        public bool Visible { get; }
        public bool Reachable { get; }

        public StudioReach(SceneDefinition scene, string node, float[] seat, StudioRig rig)
        {
            if (seat == null || seat.Length != 3 || !ValidLength(rig.UpperArmM) ||
                !ValidLength(rig.ForearmM) || !Finite(rig.GripErrorM) || !Finite(rig.RimErrorM))
                throw new ArgumentException("Invalid studio rig or seat.");
            _upper = rig.UpperArmM;
            _lower = rig.ForearmM;
            _gripError = rig.GripErrorM;
            _rimError = rig.RimErrorM;
            var anchor = Vector(seat);
            _shoulder = anchor + new Vector3(-.17f, .60f, -.04f);
            _mouth = anchor + new Vector3(0f, .74f, -.15f);
            var grip = WorldPoint(scene, node, new Vector3(0f, .08f, 0f));
            if (!grip.HasValue) return;
            Visible = true;
            _grip = grip.Value;
            var rest = anchor + new Vector3(-.20f, .35f, -.15f);
            var lifted = _grip + new Vector3(0f, .12f, 0f);
            Reachable = CanTraverse(rest, _grip) && CanTraverse(_grip, lifted) &&
                CanTraverse(lifted, _mouth - _lipOffset);
        }

        private static bool ValidLength(float length) => length > .01f && length < 2f;
        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        private static Vector3 Vector(float[] v) => new Vector3(v[0], v[1], v[2]);

        // SceneValidator has checked ids, cycles, component counts and units.
        private static Vector3? WorldPoint(SceneDefinition scene, string node, Vector3 point)
        {
            var nodes = new Dictionary<string, SceneInstance>(StringComparer.Ordinal);
            foreach (var instance in scene.Instances) nodes.Add(instance.Id, instance);
            if (string.IsNullOrEmpty(node)) throw new ArgumentException("Missing cup node.");
            for (int depth = 0; !string.IsNullOrEmpty(node); depth++)
            {
                if (depth >= nodes.Count || !nodes.TryGetValue(node, out var part) || !part.Visible)
                    return null;
                var scale = part.Scale == null ? Vector3.One : Vector(part.Scale);
                var euler = part.RotEulerDeg == null ? Vector3.Zero : Vector(part.RotEulerDeg) * ((float)Math.PI / 180);
                var rotation = Quaternion.CreateFromYawPitchRoll(euler.Y, euler.X, euler.Z);
                point = Vector3.Transform(point * scale, rotation) + (part.Pos == null ? Vector3.Zero : Vector(part.Pos));
                node = part.Parent;
            }
            return point;
        }

        // The reachable shell is convex on the outside, but has an inner exclusion sphere.
        // The two endpoints and the closest point test the entire straight segment.
        private bool CanTraverse(Vector3 a, Vector3 b)
        {
            float max = _upper + _lower - Margin;
            float min = Math.Abs(_upper - _lower) + Margin;
            var ab = b - a;
            float t = ab.LengthSquared() == 0 ? 0 :
                Math.Clamp(Vector3.Dot(_shoulder - a, ab) / ab.LengthSquared(), 0f, 1f);
            return Vector3.Distance(a, _shoulder) <= max && Vector3.Distance(b, _shoulder) <= max &&
                Vector3.Distance(a + t * ab, _shoulder) >= min;
        }

        // Solve the two links in the elbow pole plane. Check the end point after
        // calibration rather than snapping a prop to a requested hand position.
        private bool Contact(Vector3 target, float error, float tolerance)
        {
            if (!Reachable) return false;
            var arm = target - _shoulder;
            float d = arm.Length();
            var forward = arm / d;
            var normal = Vector3.Cross(forward, new Vector3(-1f, -1f, 0f));
            if (normal.LengthSquared() < 1e-10f) return false;
            var side = Vector3.Normalize(Vector3.Cross(normal, forward));
            float along = (_upper * _upper - _lower * _lower + d * d) / (2f * d);
            float height = (float)Math.Sqrt(Math.Max(0f, _upper * _upper - along * along));
            var elbow = _shoulder + forward * along + side * height;
            var wrist = elbow + Vector3.Normalize(target - elbow) * _lower;
            return Vector3.Distance(wrist + Vector3.UnitY * error, target) <= tolerance + 1e-6f;
        }

        public bool HasGrip() => Contact(_grip, _gripError, .01f);
        public bool AtMouth() => Contact(_mouth - _lipOffset, _rimError, .015f);
    }
}
