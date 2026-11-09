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

        private readonly List<Camera> _cameras = new List<Camera>();
        private readonly List<CameraDef> _definitions = new List<CameraDef>();
        private readonly List<int> _wallIndices = new List<int>();
        private AudioListener _listener;
        private int _active = -1;
        private int _primary;
        private bool _wall;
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

        public string ActiveLabel
        {
            get { return LabelAt(_active); }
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
            if (room.Cameras != null)
            {
                foreach (var definition in room.Cameras)
                {
                    if (definition == null) continue;
                    Camera camera = CreateCamera(definition, scene, background, parent);
                    if (camera == null) continue;
                    _definitions.Add(definition);
                    _cameras.Add(camera);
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
            _wallIndices.Clear();
            _wall = false;
        }
    }
}
