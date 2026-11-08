using UnityEngine;

namespace AIRoom.Unity
{
    /// <summary>Right-drag orbit and wheel dolly for the showcase scene.</summary>
    public sealed class OrbitCamera : MonoBehaviour
    {
        public Vector3 target = new Vector3(0.3f, 1.15f, 1.3f);
        public float distance = 6.2f;
        public float yaw = 26f;
        public float pitch = 13f;
        public float minDistance = 2f;
        public float maxDistance = 14f;

        private void Start()
        {
            SnapToPose();
        }

        private void Update()
        {
            if (Input.GetMouseButton(1))
            {
                yaw += Input.GetAxis("Mouse X") * 4f;
                pitch -= Input.GetAxis("Mouse Y") * 4f;
                pitch = Mathf.Clamp(pitch, -5f, 75f);
            }

            float scroll = Input.mouseScrollDelta.y;
            if (Mathf.Abs(scroll) > 0.01f)
            {
                distance = Mathf.Clamp(distance - scroll * 0.6f, minDistance, maxDistance);
            }

            SnapToPose();
        }

        /// <summary>Positions the camera from target/distance/yaw/pitch.</summary>
        public void SnapToPose()
        {
            Quaternion rotation = Quaternion.Euler(pitch, yaw, 0f);
            transform.position = target + rotation * new Vector3(0f, 0f, -distance);
            transform.rotation = rotation;
        }
    }
}
