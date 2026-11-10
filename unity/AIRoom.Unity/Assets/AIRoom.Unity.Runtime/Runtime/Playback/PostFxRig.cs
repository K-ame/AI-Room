using System;
using AIRoom.Core;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace AIRoom.Unity
{
    /// <summary>
    /// Player-only grade. A global URP volume maps environment.exposure and applies the night-room
    /// look (bloom, split toning, vignette, character-focused bokeh); package data is never modified
    /// by how it is photographed. The editor viewport uses the same grade but keeps depth of field
    /// off, so editing stays sharp.
    /// </summary>
    public sealed class PostFxRig : IDisposable
    {
        private GameObject _root;
        private VolumeProfile _profile;
        private DepthOfField _depthOfField;
        private Func<Vector3> _focusPoint;

        public void Build(SceneDefinition scene, Transform parent)
        {
            _root = new GameObject("Post FX");
            _root.transform.SetParent(parent, false);

            var volume = _root.AddComponent<Volume>();
            volume.isGlobal = true;
            volume.priority = 0f;

            _profile = ScriptableObject.CreateInstance<VolumeProfile>();
            _profile.name = "AIRoom Post FX";

            var bloom = _profile.Add<Bloom>(true);
            bloom.intensity.Override(0.18f);
            bloom.threshold.Override(1.5f);
            bloom.scatter.Override(0.55f);

            var color = _profile.Add<ColorAdjustments>(true);
            float exposure = 1f;
            if (scene != null && scene.Environment != null && scene.Environment.Exposure.HasValue)
                exposure = scene.Environment.Exposure.Value;
            color.postExposure.Override(Mathf.Log(Mathf.Max(0.01f, exposure), 2f));
            color.contrast.Override(20f);
            color.saturation.Override(10f);
            color.colorFilter.Override(new Color(1f, 0.99f, 1.01f, 1f));

            var balance = _profile.Add<WhiteBalance>(true);
            balance.temperature.Override(-6f);
            balance.tint.Override(2f);

            var split = _profile.Add<SplitToning>(true);
            split.shadows.Override(new Color(0.26f, 0.32f, 0.48f, 1f));
            split.highlights.Override(new Color(1f, 0.92f, 0.84f, 1f));
            split.balance.Override(0f);

            var tonemapping = _profile.Add<Tonemapping>(true);
            tonemapping.mode.Override(TonemappingMode.Neutral);

            var vignette = _profile.Add<Vignette>(true);
            vignette.intensity.Override(0.28f);
            vignette.smoothness.Override(0.55f);
            vignette.color.Override(new Color(0.008f, 0.012f, 0.03f, 1f));

            _depthOfField = _profile.Add<DepthOfField>(true);
            _depthOfField.mode.Override(DepthOfFieldMode.Off);
            _depthOfField.focusDistance.Override(2.5f);
            // URP's Bokeh is a physical model: the subject keeps its face, hair and clothes sharp
            // only when the f-number leaves enough depth. The reference recommends f/4-5.6 when
            // the subject has depth; 50 mm at f/5.6 keeps a head-and-shoulders shot crisp and
            // still separates the room.
            _depthOfField.aperture.Override(5.6f);
            _depthOfField.focalLength.Override(50f);
            _depthOfField.highQualitySampling.Override(true);
            _depthOfField.bladeCount.Override(6);
            _depthOfField.bladeCurvature.Override(1f);
            _depthOfField.bladeRotation.Override(0f);

            volume.sharedProfile = _profile;
        }

        /// <summary>
        /// Enables bokeh depth of field and supplies the point it should stay focused on.
        /// Passing null turns depth of field off again.
        /// </summary>
        public void SetFocusTarget(Func<Vector3> focusPoint)
        {
            _focusPoint = focusPoint;
            if (_depthOfField != null)
                _depthOfField.mode.Override(focusPoint != null ? DepthOfFieldMode.Bokeh : DepthOfFieldMode.Off);
        }

        /// <summary>
        /// Keeps bokeh on portrait shots only. Room, furniture and insert cameras stay fully
        /// sharp: a shallow depth of field is a closeup convention, not a default for every view.
        /// The camera must be passed in: in the player the shot camera is activated at runtime and
        /// Camera.main is not guaranteed to resolve to it, which silently left the focus distance
        /// at its default and smeared every closeup.
        /// </summary>
        public void UpdateFocus(bool allowBokeh, Camera camera)
        {
            if (_depthOfField == null) return;
            bool enabled = allowBokeh && _focusPoint != null && camera != null;
            _depthOfField.mode.Override(enabled ? DepthOfFieldMode.Bokeh : DepthOfFieldMode.Off);
            if (!enabled) return;
            Vector3 target = _focusPoint();
            _depthOfField.focusDistance.value =
                Mathf.Max(0.1f, Vector3.Distance(camera.transform.position, target));
        }

        /// <summary>Focus distance in metres currently applied, for capture diagnostics.</summary>
        public float FocusDistance
        {
            get { return _depthOfField != null ? _depthOfField.focusDistance.value : 0f; }
        }

        public void Dispose()
        {
            if (_root != null) UnityEngine.Object.Destroy(_root);
            if (_profile != null) UnityEngine.Object.Destroy(_profile);
            _root = null;
            _profile = null;
            _depthOfField = null;
            _focusPoint = null;
        }
    }
}
