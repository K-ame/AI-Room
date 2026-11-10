using System;
using System.Collections.Generic;
using AIRoom.Core;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace AIRoom.Unity
{
    /// <summary>
    /// Fixed cameras from room.cameras[]. All views share the one scene; switching only changes
    /// which camera renders (ADR-0009). The first camera is the fallback primary.
    /// </summary>
    public sealed class RoomCameraRig : IDisposable
    {
        /// <summary>Upper bound for the monitor wall (performance.md R-PERF-20).</summary>
        public const int MaxWallViews = 9;

        /// <summary>How far a drag can tilt the view away from level, in degrees.</summary>
        private const float MaxViewPitch = 80f;

        /// <summary>
        /// Largest orbit radius. The authored look target can be several metres away; orbiting that
        /// far swings the viewpoint across the whole room and straight into a wall, so the pivot is
        /// kept close to the current view instead.
        /// </summary>
        private const float DefaultOrbitDistance = 1.5f;

        /// <summary>How far inside the room shell the user camera stops, in metres.</summary>
        private const float NavigationMargin = 0.15f;

        /// <summary>Movement allowance around a camera the author placed outside the room.</summary>
        private const float NavigationBubbleRadius = 1f;

        private readonly List<Camera> _cameras = new List<Camera>();
        private readonly List<CameraDef> _definitions = new List<CameraDef>();
        private readonly List<Vector3> _basePositions = new List<Vector3>();
        private readonly List<Quaternion> _baseRotations = new List<Quaternion>();
        private readonly List<float> _baseFovs = new List<float>();
        private readonly List<Vector3> _lookTargets = new List<Vector3>();
        private readonly List<bool> _authoredInsideRoom = new List<bool>();
        private readonly List<int> _wallIndices = new List<int>();
        private Bounds _navigationBounds;
        private bool _hasNavigationBounds;
        private AudioListener _listener;
        private int _active = -1;
        private int _primary;
        private bool _wall;
        private Vector3 _posePosition;
        private Quaternion _poseRotation = Quaternion.identity;
        private float _poseFov = 60f;
        private float _targetFov = 60f;
        private Vector3 _orbitPivot;
        private float _orbitRadius = DefaultOrbitDistance;
        private float _orbitYaw;
        private float _orbitPitch;
        private float _lookYaw;
        private float _lookPitch;
        private AntialiasingMode _antialiasing = AntialiasingMode.SubpixelMorphologicalAntiAliasing;

        public int Count
        {
            get { return _cameras.Count; }
        }

        /// <summary>True while every displayed wall camera stays enabled.</summary>
        public bool WallMode
        {
            get { return _wall; }
        }

        /// <summary>Camera indices shown on the wall, in tile order.</summary>
        public IReadOnlyList<int> WallIndices
        {
            get { return _wallIndices; }
        }

        public int ActiveIndex
        {
            get { return _active; }
        }

        public Camera Active
        {
            get { return _active >= 0 && _active < _cameras.Count ? _cameras[_active] : null; }
        }

        /// <summary>
        /// Authored aim point of the active camera. The playback camera's depth of field falls
        /// back to it when the character is outside the shot.
        /// </summary>
        public Vector3 ActiveLookTarget
        {
            get
            {
                if (_active >= 0 && _active < _lookTargets.Count) return _lookTargets[_active];
                Camera camera = Active;
                return camera != null
                    ? camera.transform.position + camera.transform.forward * DefaultOrbitDistance
                    : Vector3.zero;
            }
        }

        public string ActiveLabel
        {
            get { return LabelAt(_active); }
        }

        /// <summary>Authored role of the active camera (wide, medium, closeup or insert).</summary>
        public string ActiveRole
        {
            get
            {
                if (_active < 0 || _active >= _definitions.Count) return CameraRoles.Wide;
                var definition = _definitions[_active];
                return definition != null && !string.IsNullOrEmpty(definition.Role)
                    ? definition.Role
                    : CameraRoles.Wide;
            }
        }

        /// <summary>Label for one camera; the active camera keeps the same label on the wall.</summary>
        public string LabelAt(int index)
        {
            if (index < 0 || index >= _definitions.Count) return PlayerText.T("player.camera.none");
            var definition = _definitions[index];
            return string.IsNullOrEmpty(definition.Label) ? definition.Id : definition.Label;
        }

        public Camera CameraAt(int index)
        {
            return index >= 0 && index < _cameras.Count ? _cameras[index] : null;
        }

        public void Build(RoomDefinition room, SceneBuildResult scene, Color background, Transform parent)
        {
            // The room shell bounds limit user navigation; authored cameras may still sit outside
            // (an overview through the missing wall), which RememberPose records per camera.
            ComputeNavigationBounds(scene);

            if (room.Cameras != null)
            {
                foreach (var definition in room.Cameras)
                {
                    if (definition == null) continue;
                    Camera camera = CreateCamera(definition, scene, background, parent);
                    if (camera == null) continue;
                    _definitions.Add(definition);
                    _cameras.Add(camera);
                    RememberPose(camera, definition);
                }
            }

            if (_cameras.Count == 0)
            {
                var fallback = new CameraDef
                {
                    Id = "fallback",
                    Label = PlayerText.T("player.camera.default"),
                    Pos = new[] { 1.6f, 1.55f, 3.8f },
                    LookAt = new[] { 1.2f, 1.0f, 0.9f },
                    FovDeg = 60
                };
                Camera camera = CreateCamera(fallback, scene, background, parent);
                if (camera != null)
                {
                    _definitions.Add(fallback);
                    _cameras.Add(camera);
                    RememberPose(camera, fallback);
                }
            }

            if (_cameras.Count > 0)
            {
                // The listener must live on its own object. Taking it from the camera GameObject and
                // reparenting that transform to itself zeroed the camera's position and rotation.
                var listenerObject = new GameObject("AudioListener");
                _listener = listenerObject.AddComponent<AudioListener>();
                _primary = FindPrimaryIndex(room);
                Activate(_primary);
                if (_hasNavigationBounds)
                    Debug.Log("[AIRoom] navigation bounds min=" +
                              _navigationBounds.min.ToString("0.00") + " max=" +
                              _navigationBounds.max.ToString("0.00") + " cameras=" + _cameras.Count);
            }
        }

        /// <summary>Index of the room's primary camera; the fixed view when auto-director is off.</summary>
        public int PrimaryIndex
        {
            get { return _primary; }
        }

        /// <summary>Returns to the primary camera (settings.md camera.auto_director = false).</summary>
        public bool ActivatePrimary()
        {
            return Activate(_primary);
        }

        private Camera CreateCamera(CameraDef definition, SceneBuildResult scene, Color background, Transform parent)
        {
            var go = new GameObject(string.IsNullOrEmpty(definition.Id) ? "Camera" : definition.Id);
            go.transform.SetParent(parent, false);
            var camera = go.AddComponent<Camera>();
            camera.fieldOfView = definition.FovDeg.HasValue ? (float)definition.FovDeg.Value : 60f;
            camera.nearClipPlane = 0.05f;
            camera.farClipPlane = 200f;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = background;
            camera.allowHDR = true;
            camera.allowMSAA = true;

            Vector3 position;
            bool hasPosition = TryVector(definition.Pos, out position);
            Quaternion rotation = Quaternion.identity;
            if (hasPosition)
            {
                go.transform.localPosition = position;
            }
            else if (!string.IsNullOrEmpty(definition.Node))
            {
                Transform pivot;
                if (scene.Pivots.TryGetValue(definition.Node, out position))
                {
                    go.transform.localPosition = position;
                    Transform instance;
                    if (scene.Instances.TryGetValue(definition.Node, out instance))
                        rotation = instance.rotation;
                }
            }

            Vector3 lookAt;
            if (TryVector(definition.LookAt, out lookAt))
                rotation = Quaternion.LookRotation(lookAt - go.transform.position, Vector3.up);
            go.transform.localRotation = rotation;

            var data = go.GetComponent<UniversalAdditionalCameraData>();
            if (data == null) data = go.AddComponent<UniversalAdditionalCameraData>();
            data.renderPostProcessing = true;
            data.antialiasing = _antialiasing;
            data.antialiasingQuality = AntialiasingQuality.Medium;
            return camera;
        }

        /// <summary>
        /// Turns the active camera by a user drag, in degrees, without moving it. The authored
        /// position is kept, so looking around never changes the shot's viewpoint.
        /// </summary>
        public void Look(float yawDegrees, float pitchDegrees)
        {
            if (Active == null) return;
            _poseRotation = _poseRotation * Quaternion.Euler(0f, yawDegrees, 0f);
            float pitch = Mathf.Asin(Mathf.Clamp((_poseRotation * Vector3.forward).y, -1f, 1f)) *
                          Mathf.Rad2Deg;
            float allowed = Mathf.Clamp(pitchDegrees, -MaxViewPitch - pitch, MaxViewPitch - pitch);
            if (!Mathf.Approximately(allowed, 0f))
                _poseRotation = _poseRotation * Quaternion.Euler(-allowed, 0f, 0f);
            _lookYaw += yawDegrees;
            _lookPitch += allowed;
            ApplyPose();
        }

        /// <summary>
        /// Captures the orbit sphere when a drag begins. Angles then accumulate inside the rig
        /// instead of being re-derived from the (possibly wall-clamped) position every frame,
        /// which used to make orbiting along a wall feel like it sped up and drifted.
        /// </summary>
        public void BeginOrbit()
        {
            if (Active == null) return;
            // The pivot sits on the current view ray, at the authored look target when it is close
            // enough and at a room-sized cap when it is not. Orbiting around a far-away target is
            // what threw the camera across the room. Cameras authored outside the room orbit within
            // their movement bubble instead.
            float cap = DefaultOrbitDistance;
            if (_active >= 0 && _active < _authoredInsideRoom.Count && !_authoredInsideRoom[_active])
                cap = Mathf.Min(cap, NavigationBubbleRadius * 0.8f);
            float targetDistance = DefaultOrbitDistance;
            if (_active >= 0 && _active < _lookTargets.Count)
                targetDistance = Vector3.Distance(_posePosition, _lookTargets[_active]);
            float distance = Mathf.Clamp(targetDistance, 0.6f, cap);
            Vector3 forward = _poseRotation * Vector3.forward;
            _orbitPivot = _posePosition + forward * distance;
            // Shrink the sphere so the whole orbit fits between the pivot and the room walls.
            // A radius larger than that pins the camera against a wall mid-drag, which feels
            // like the view skates away instead of turning.
            if (_hasNavigationBounds && _active >= 0 && _active < _authoredInsideRoom.Count &&
                _authoredInsideRoom[_active])
            {
                Vector3 min = _navigationBounds.min;
                Vector3 max = _navigationBounds.max;
                float fit = Mathf.Min(
                    Mathf.Min(_orbitPivot.x - min.x, max.x - _orbitPivot.x),
                    Mathf.Min(
                        Mathf.Min(_orbitPivot.y - min.y, max.y - _orbitPivot.y),
                        Mathf.Min(_orbitPivot.z - min.z, max.z - _orbitPivot.z)));
                _orbitRadius = Mathf.Clamp(fit * 0.95f, 0.6f, distance);
            }
            else
            {
                _orbitRadius = distance;
            }
            _orbitYaw = Mathf.Atan2(-forward.x, -forward.z) * Mathf.Rad2Deg;
            _orbitPitch = Mathf.Asin(Mathf.Clamp(-forward.y, -1f, 1f)) * Mathf.Rad2Deg;
        }

        /// <summary>
        /// Orbits the active camera around the pivot captured by <see cref="BeginOrbit"/>. The
        /// camera keeps aiming at that pivot, so the subject stays framed while the viewpoint moves.
        /// </summary>
        public void Orbit(float dx, float dy)
        {
            if (Active == null) return;
            float lens = LensScale;
            _orbitYaw -= dx * 0.20f * lens;
            _orbitPitch = Mathf.Clamp(_orbitPitch - dy * 0.18f * lens, -89f, 89f);
            float yawRad = _orbitYaw * Mathf.Deg2Rad;
            float pitchRad = _orbitPitch * Mathf.Deg2Rad;
            _posePosition = ConstrainPosition(_orbitPivot + new Vector3(
                Mathf.Cos(pitchRad) * Mathf.Sin(yawRad),
                Mathf.Sin(pitchRad),
                Mathf.Cos(pitchRad) * Mathf.Cos(yawRad)) * _orbitRadius);
            Vector3 aim = _orbitPivot - _posePosition;
            if (aim.sqrMagnitude > 0.000001f)
                _poseRotation = Quaternion.LookRotation(aim, Vector3.up);
            _lookYaw = 0f;
            _lookPitch = 0f;
            ApplyPose();
        }

        /// <summary>Slides the camera and its orbit pivot together in the view plane.</summary>
        public void Pan(float dx, float dy)
        {
            if (Active == null) return;
            float distance = Mathf.Max(0.6f, Vector3.Distance(_posePosition, _orbitPivot));
            float scale = distance * 0.0012f * LensScale;
            Vector3 delta = _poseRotation * Vector3.right * (-dx * scale) +
                            _poseRotation * Vector3.up * (-dy * scale);
            MovePose(delta);
        }

        /// <summary>Moves the camera and its orbit pivot by a delta in camera-local space.</summary>
        public void Move(Vector3 localDelta)
        {
            if (Active == null) return;
            MovePose(_poseRotation * localDelta);
        }

        /// <summary>Applies a world-space move, keeping the orbit pivot with the camera and the
        /// camera inside the navigation volume.</summary>
        private void MovePose(Vector3 delta)
        {
            Vector3 before = _posePosition;
            _posePosition = ConstrainPosition(before + delta);
            _orbitPivot += _posePosition - before;
            ApplyPose();
        }

        /// <summary>
        /// Zoom lens: narrows or widens the field of view without moving the camera. The range is
        /// anchored on the authored lens so a camera can never be pushed to a fisheye or a telephoto.
        /// </summary>
        public void Zoom(float scroll)
        {
            if (Active == null || _active < 0 || _active >= _baseFovs.Count) return;
            if (Mathf.Abs(scroll) < 0.01f) return;
            float authored = _baseFovs[_active];
            float min = Mathf.Max(8f, authored * 0.5f);
            float max = Mathf.Min(110f, authored * 1.8f);
            _targetFov = Mathf.Clamp(_targetFov * Mathf.Exp(-scroll * 0.05f), min, max);
        }

        /// <summary>
        /// Eases the lens toward the wheel target. Notches arrive in steps of one to three ticks,
        /// so applying them directly reads as jumps; a short glide makes zooming feel continuous.
        /// </summary>
        public void Tick(float delta)
        {
            Camera camera = Active;
            if (camera == null) return;
            if (Mathf.Abs(_poseFov - _targetFov) < 0.01f)
            {
                if (!Mathf.Approximately(_poseFov, _targetFov))
                {
                    _poseFov = _targetFov;
                    camera.fieldOfView = _poseFov;
                }
                return;
            }
            float k = 1f - Mathf.Exp(-delta / 0.08f);
            _poseFov = Mathf.Lerp(_poseFov, _targetFov, k);
            camera.fieldOfView = _poseFov;
        }

        /// <summary>
        /// Screen-space scale of the current lens against the authored one. Drags multiply their
        /// sensitivity by it, so a zoomed-in view turns at the same on-screen speed as the wide shot.
        /// </summary>
        public float LensScale
        {
            get
            {
                if (_active < 0 || _active >= _baseFovs.Count) return 1f;
                float authored = Mathf.Max(1f, _baseFovs[_active]);
                return Mathf.Tan(_poseFov * 0.5f * Mathf.Deg2Rad) /
                       Mathf.Tan(authored * 0.5f * Mathf.Deg2Rad);
            }
        }

        /// <summary>Horizontal view rotation applied since the last cut, in degrees.</summary>
        public float LookYaw
        {
            get { return _lookYaw; }
        }

        /// <summary>Vertical view rotation applied since the last cut, in degrees.</summary>
        public float LookPitch
        {
            get { return _lookPitch; }
        }

        /// <summary>Returns the active camera to its authored pose (position, aim and lens).</summary>
        public void ResetView()
        {
            ResetPose();
        }

        private void RememberPose(Camera camera, CameraDef definition)
        {
            _basePositions.Add(camera.transform.localPosition);
            _baseRotations.Add(camera.transform.localRotation);
            _baseFovs.Add(camera.fieldOfView);
            _authoredInsideRoom.Add(_hasNavigationBounds && _navigationBounds.Contains(camera.transform.position));
            Vector3 lookAt;
            if (definition != null && TryVector(definition.LookAt, out lookAt))
                _lookTargets.Add(lookAt);
            else
                _lookTargets.Add(camera.transform.localPosition +
                                 camera.transform.forward * DefaultOrbitDistance);
        }

        /// <summary>
        /// The navigation volume is the room shell's renderer bounds pulled in from the walls.
        /// It is what keeps user movement inside the room; authored camera poses are not clamped.
        /// </summary>
        private void ComputeNavigationBounds(SceneBuildResult scene)
        {
            bool first = true;
            Bounds bounds = default(Bounds);
            if (scene != null && scene.Instances != null)
            {
                foreach (Transform instance in scene.Instances.Values)
                {
                    if (instance == null) continue;
                    foreach (Renderer renderer in instance.GetComponentsInChildren<Renderer>())
                    {
                        if (renderer == null) continue;
                        if (first)
                        {
                            bounds = renderer.bounds;
                            first = false;
                        }
                        else
                        {
                            bounds.Encapsulate(renderer.bounds);
                        }
                    }
                }
            }
            if (first) return;
            bounds.Expand(-2f * NavigationMargin);
            if (bounds.size.x < 0.4f || bounds.size.y < 0.4f || bounds.size.z < 0.4f) return;
            _navigationBounds = bounds;
            _hasNavigationBounds = true;
        }

        /// <summary>
        /// Keeps a user-moved camera in the room. A camera authored inside the room may roam the
        /// room interior; one authored outside it (an overview through the missing wall) gets a
        /// small bubble around its authored viewpoint instead of being pulled into the room.
        /// </summary>
        private Vector3 ConstrainPosition(Vector3 position)
        {
            if (!_hasNavigationBounds || _active < 0 || _active >= _basePositions.Count)
                return position;
            if (_active < _authoredInsideRoom.Count && _authoredInsideRoom[_active])
            {
                Vector3 min = _navigationBounds.min;
                Vector3 max = _navigationBounds.max;
                return new Vector3(
                    Mathf.Clamp(position.x, min.x, max.x),
                    Mathf.Clamp(position.y, min.y, max.y),
                    Mathf.Clamp(position.z, min.z, max.z));
            }

            Vector3 anchor = _basePositions[_active];
            Vector3 offset = position - anchor;
            if (offset.sqrMagnitude <= NavigationBubbleRadius * NavigationBubbleRadius) return position;
            return anchor + offset.normalized * NavigationBubbleRadius;
        }

        private void ResetPose()
        {
            Camera camera = Active;
            if (camera == null || _active < 0 || _active >= _basePositions.Count) return;
            _posePosition = _basePositions[_active];
            _poseRotation = _baseRotations[_active];
            _poseFov = _baseFovs[_active];
            _targetFov = _poseFov;
            BeginOrbit();
            _lookYaw = 0f;
            _lookPitch = 0f;
            ApplyPose();
        }

        private void ApplyPose()
        {
            Camera camera = Active;
            if (camera == null) return;
            camera.transform.localPosition = _posePosition;
            camera.transform.localRotation = _poseRotation;
            camera.fieldOfView = _poseFov;
        }

        /// <summary>Switches every camera's post anti-aliasing (settings.md runtime.post_aa).</summary>
        public void SetAntialiasing(AntialiasingMode mode)
        {
            _antialiasing = mode;
            for (int i = 0; i < _cameras.Count; i++)
            {
                Camera camera = _cameras[i];
                if (camera == null) continue;
                var data = camera.GetComponent<UniversalAdditionalCameraData>();
                if (data != null) data.antialiasing = mode;
            }
        }

        public bool Activate(int index)
        {
            if (index < 0 || index >= _cameras.Count) return false;
            _active = index;
            // Every cut starts from the authored shot again; user navigation belongs to one shot.
            ResetPose();
            // In wall mode the active camera is only the highlighted/director view; every tile stays
            // enabled so the grid keeps rendering.
            if (_wall) RebuildWallIndices();
            ApplyCameraState();
            if (_listener != null)
            {
                _listener.transform.SetParent(_cameras[index].transform, false);
                _listener.transform.localPosition = Vector3.zero;
                _listener.transform.localRotation = Quaternion.identity;
            }
            return true;
        }

        /// <summary>
        /// Switches between one full-screen camera and the monitor wall. The wall always shows the
        /// active camera; cameras beyond the ninth slot replace the last tile, so tile order stays
        /// stable while the director moves the active view.
        /// </summary>
        public void SetWall(bool wall)
        {
            _wall = wall;
            if (wall) RebuildWallIndices();
            else _wallIndices.Clear();
            ApplyCameraState();
        }

        /// <summary>Drops every camera's render target when the wall is turned off.</summary>
        public void ClearRenderTargets()
        {
            for (int i = 0; i < _cameras.Count; i++)
            {
                if (_cameras[i] == null) continue;
                _cameras[i].targetTexture = null;
                _cameras[i].rect = new Rect(0f, 0f, 1f, 1f);
            }
        }

        private void RebuildWallIndices()
        {
            _wallIndices.Clear();
            if (_cameras.Count == 0) return;
            int slots = Mathf.Min(_cameras.Count, MaxWallViews);
            for (int i = 0; i < slots; i++) _wallIndices.Add(i);
            int active = _active >= 0 ? _active : 0;
            if (_cameras.Count > MaxWallViews && active >= MaxWallViews)
            {
                _wallIndices.RemoveAt(_wallIndices.Count - 1);
                _wallIndices.Add(active);
            }
        }

        private void ApplyCameraState()
        {
            for (int i = 0; i < _cameras.Count; i++)
            {
                bool on = i == _active;
                if (_wall)
                {
                    for (int w = 0; w < _wallIndices.Count; w++)
                    {
                        if (_wallIndices[w] != i) continue;
                        on = true;
                        break;
                    }
                }
                _cameras[i].enabled = on;
                _cameras[i].tag = i == _active ? "MainCamera" : "Untagged";
            }
        }

        public bool Activate(string id)
        {
            if (string.IsNullOrEmpty(id)) return false;
            for (int i = 0; i < _definitions.Count; i++)
                if (string.Equals(_definitions[i].Id, id, StringComparison.Ordinal)) return Activate(i);
            return false;
        }

        public string IdAt(int index)
        {
            return index >= 0 && index < _definitions.Count ? _definitions[index].Id : null;
        }

        public void Cycle()
        {
            Cycle(1);
        }

        /// <summary>Moves the active camera by <paramref name="delta"/> slots, wrapping at both ends.</summary>
        public void Cycle(int delta)
        {
            if (_cameras.Count <= 1) return;
            int next = (_active + delta) % _cameras.Count;
            if (next < 0) next += _cameras.Count;
            Activate(next);
        }

        /// <summary>
        /// The primary camera is the playback default (performance-layer.md 4.1). The room model already
        /// resolves a missing <c>primary</c> flag to cameras[0], so the fallback here is only for an
        /// unexpected mismatch between room data and successfully created cameras.
        /// </summary>
        private int FindPrimaryIndex(RoomDefinition room)
        {
            CameraDef primary = room == null ? null : room.PrimaryCamera();
            if (primary != null)
            {
                for (int i = 0; i < _definitions.Count; i++)
                    if (string.Equals(_definitions[i].Id, primary.Id, StringComparison.Ordinal)) return i;
            }
            return 0;
        }

        private static bool TryVector(float[] values, out Vector3 result)
        {
            if (values == null || values.Length < 3)
            {
                result = Vector3.zero;
                return false;
            }
            result = new Vector3(values[0], values[1], values[2]);
            return true;
        }

        public void Dispose()
        {
            for (int i = 0; i < _cameras.Count; i++)
                if (_cameras[i] != null) UnityEngine.Object.Destroy(_cameras[i].gameObject);
            _cameras.Clear();
            _definitions.Clear();
            _basePositions.Clear();
            _baseRotations.Clear();
            _baseFovs.Clear();
            _lookTargets.Clear();
            _authoredInsideRoom.Clear();
            _wallIndices.Clear();
            _hasNavigationBounds = false;
            _posePosition = Vector3.zero;
            _poseRotation = Quaternion.identity;
            _poseFov = 60f;
            _orbitPivot = Vector3.zero;
            _lookYaw = 0f;
            _lookPitch = 0f;
            _wall = false;
        }
    }
}
