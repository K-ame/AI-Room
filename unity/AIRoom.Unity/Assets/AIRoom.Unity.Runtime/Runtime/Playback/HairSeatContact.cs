using System.Collections.Generic;
using UnityEngine;
using VRM;

namespace AIRoom.Unity
{
    /// <summary>
    /// Keeps hair chains out of the seat when the character sits.
    ///
    /// A VRM spring chain only knows the avatar's own collider groups; it has no idea a sofa is
    /// underneath. This model's hair is authored with zero gravity, so the twin tails keep their
    /// standing shape when the character sits and pass straight through the cushion. This runs
    /// after UniVRM's simulation (execution order 11000) and folds any hair segment that ends
    /// below the seat plane onto that plane. Each segment keeps its authored length: the parent
    /// joint is rotated toward a point on the plane at the same distance from it.
    ///
    /// The fold runs along the character's own left/right axis, per tail. Folding straight back
    /// would slide the hair through the chairback; folding sideways sends each twin tail over
    /// the cushion beside the body, which is where a seated twin tail actually lands. A tail that
    /// leaves the seat footprint is left alone, so it can hang over the edge instead of hovering.
    ///
    /// Only hair is touched. Skirts and coat tails are short enough to stay above a seat when
    /// seated, and folding them would crease the garment instead of solving anything.
    /// </summary>
    [DefaultExecutionOrder(12000)]
    public sealed class HairSeatContact : MonoBehaviour
    {
        // Joints are the mesh's guide points, not the surface; a little clearance keeps the
        // strands themselves from being cut by the cushion top.
        private const float Margin = 0.015f;

        private readonly List<Bone> _bones = new List<Bone>();
        private bool _active;
        private Vector3 _center;
        private Vector3 _right = Vector3.right;
        private float _planeY;
        private float _radiusSq;

        private struct Bone
        {
            public Transform Transform;
            /// <summary>+1 for a chain on the character's right, -1 on the left.</summary>
            public float Side;
        }

        /// <summary>
        /// Collects every descendant of a spring group marked "Hair". Groups are sorted by
        /// hierarchy depth so a parent is corrected before its children: rotating a joint moves
        /// the whole subtree, and the child pass has to see the new positions.
        /// </summary>
        public void Bind(Transform avatarRoot)
        {
            _bones.Clear();
            if (avatarRoot == null) return;

            foreach (VRMSpringBone spring in avatarRoot.GetComponentsInChildren<VRMSpringBone>(true))
            {
                if (spring == null) continue;
                string comment = spring.m_comment ?? string.Empty;
                if (comment.IndexOf("hair", System.StringComparison.OrdinalIgnoreCase) < 0) continue;
                foreach (Transform root in spring.RootBones)
                {
                    if (root == null) continue;
                    // Avatar space is +Z forward, so a root at +X hangs off the right side.
                    float side = avatarRoot.InverseTransformPoint(root.position).x < 0f ? -1f : 1f;
                    foreach (Transform bone in root.GetComponentsInChildren<Transform>(true))
                    {
                        if (bone == root) continue;
                        _bones.Add(new Bone { Transform = bone, Side = side });
                    }
                }
            }

            _bones.Sort((a, b) => Depth(a.Transform).CompareTo(Depth(b.Transform)));
        }

        public void SetSeat(bool active, Vector3 center, Vector3 right, float planeY, float radius)
        {
            _active = active;
            _center = center;
            _right = new Vector3(right.x, 0f, right.z);
            if (_right.sqrMagnitude < 1e-6f) _right = Vector3.right;
            _right.Normalize();
            _planeY = planeY;
            _radiusSq = radius * radius;
        }

        private void LateUpdate()
        {
            if (!_active) return;
            float limit = _planeY + Margin;

            for (int i = 0; i < _bones.Count; i++)
            {
                Transform bone = _bones[i].Transform;
                if (bone == null) continue;

                Vector3 point = bone.position;
                if (point.y >= limit) continue;
                float dx = point.x - _center.x;
                float dz = point.z - _center.z;
                if (dx * dx + dz * dz > _radiusSq) continue;

                Transform parent = bone.parent;
                if (parent == null) continue;
                Vector3 offset = point - parent.position;
                float length = offset.magnitude;
                if (length < 1e-5f) continue;

                // Height the tip needs relative to the joint above it. When the joint is itself
                // below the plane the segment cannot reach it; the parent pass failed (for
                // example the chain leaves the seat footprint), so leave it alone rather than
                // invert the segment.
                float vertical = limit - parent.position.y;
                if (vertical <= -length || vertical >= length) continue;

                float horizontal = Mathf.Sqrt(length * length - vertical * vertical);
                Vector3 heading = _bones[i].Side >= 0f ? _right : -_right;
                Vector3 target = heading * horizontal + Vector3.up * vertical;
                parent.rotation = Quaternion.FromToRotation(offset, target) * parent.rotation;
            }
        }

        private static int Depth(Transform t)
        {
            int depth = 0;
            for (Transform p = t.parent; p != null; p = p.parent) depth++;
            return depth;
        }
    }
}
