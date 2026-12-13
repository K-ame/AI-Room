using System;
using System.Collections.Generic;
using System.Numerics;

namespace AIRoom.Core
{
    /// <summary>Resolves authored coordinates once per studio session. Scene validation checks cycles and units.</summary>
    internal sealed class StudioSpace
    {
        private readonly Dictionary<string, Matrix4x4> _matrices = new Dictionary<string, Matrix4x4>(StringComparer.Ordinal);
        private readonly HashSet<string> _visible = new HashSet<string>(StringComparer.Ordinal);

        public StudioSpace(SceneDefinition scene)
        {
            var nodes = new Dictionary<string, SceneInstance>(StringComparer.Ordinal);
            foreach (var instance in scene.Instances) nodes.Add(instance.Id, instance);
            var pending = new Stack<SceneInstance>();
            foreach (var start in scene.Instances)
            {
                var current = start;
                while (!_matrices.ContainsKey(current.Id))
                {
                    pending.Push(current);
                    if (pending.Count > nodes.Count) throw new ArgumentException("Scene parent cycle.");
                    if (string.IsNullOrEmpty(current.Parent)) break;
                    current = nodes[current.Parent];
                }
                while (pending.Count != 0)
                {
                    var instance = pending.Pop();
                    var scale = instance.Scale == null ? Vector3.One : Vector(instance.Scale);
                    var angle = Vector(instance.RotEulerDeg) * ((float)Math.PI / 180);
                    var matrix = Matrix4x4.CreateScale(scale) *
                        Matrix4x4.CreateRotationY(angle.Y) * Matrix4x4.CreateRotationX(angle.X) *
                        Matrix4x4.CreateRotationZ(angle.Z) * Matrix4x4.CreateTranslation(Vector(instance.Pos));
                    bool root = string.IsNullOrEmpty(instance.Parent);
                    _matrices.Add(instance.Id, root ? matrix : matrix * _matrices[instance.Parent]);
                    if (instance.Visible && (root || _visible.Contains(instance.Parent))) _visible.Add(instance.Id);
                }
            }
        }

        private static Vector3 Vector(float[] v) => v == null ? Vector3.Zero : new Vector3(v[0], v[1], v[2]);
        public bool Visible(string node) => _visible.Contains(node);
        public Vector3 Point(string node, Vector3 point) => Vector3.Transform(point, _matrices[node]);

        public Vector3 Forward(AnchorDef seat, string targetNode)
        {
            if (seat.Facing?.Yaw is double degrees)
            {
                double radians = degrees * Math.PI / 180;
                return new Vector3((float)Math.Sin(radians), 0, (float)Math.Cos(radians));
            }
            if (!string.IsNullOrEmpty(targetNode) && _matrices.TryGetValue(targetNode, out var target))
            {
                var forward = target.Translation - Vector(seat.Pos);
                forward.Y = 0;
                if (forward.LengthSquared() > 1e-8f) return Vector3.Normalize(forward);
            }
            return -Vector3.UnitZ;
        }
    }
}
