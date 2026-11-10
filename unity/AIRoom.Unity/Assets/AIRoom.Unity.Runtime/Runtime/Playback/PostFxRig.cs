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
            bloom.intensity.Override(0.3f);
            bloom.threshold.Override(1.3f);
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
            vignette.intensity.Override(0.36f);
            vignette.smoothness.Override(0.55f);
            vignette.color.Override(new Color(0.008f, 0.012f, 0.03f, 1f));

            _depthOfField = _profile.Add<DepthOfField>(true);
            _depthOfField.mode.Override(DepthOfFieldMode.Off);
            _depthOfField.focusDistance.Override(2.5f);
            // F-number: 1.8 at portrait distance made the whole face a bokeh smear. 4.0 keeps the
            // eyes sharp at 0.6 m while the room still falls off.
            _depthOfField.aperture.Override(4.0f);
            _depthOfField.focalLength.Override(55f);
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

        /// <summary>Re-focuses on the character head for the camera that is actually rendering.</summary>
        public void UpdateFocus()
        {
            if (_depthOfField == null || _focusPoint == null) return;
            Camera camera = Camera.main;
            if (camera == null) return;
            Vector3 target = _focusPoint();
            _depthOfField.focusDistance.value =
                Mathf.Max(0.1f, Vector3.Distance(camera.transform.position, target));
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
