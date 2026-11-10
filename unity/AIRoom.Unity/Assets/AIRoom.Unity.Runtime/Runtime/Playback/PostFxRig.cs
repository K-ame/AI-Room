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
        private LensDistortion _lensDistortion;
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
            // The reference glows: every practical (screens, window, floor lamp) throws a
            // wide, soft halo. A low threshold plus high scatter is what turns hard digital
            // light into the liquid, photographic bloom the reference has. Lowering the
            // threshold past the walls' range is deliberate: the whole frame should carry a
            // faint veil of light, not only the monitors.
            bloom.intensity.Override(0.85f);
            bloom.threshold.Override(0.7f);
            bloom.scatter.Override(0.85f);

            // The reference was shot on a very wide lens and the room edges visibly bow.
            // The distortion is applied only to wide and medium shots; a portrait lens
            // does not bend like this and closeups would suffer.
            _lensDistortion = _profile.Add<LensDistortion>(true);
            _lensDistortion.intensity.Override(0f);
            _lensDistortion.scale.Override(1f);
            _lensDistortion.xMultiplier.Override(1f);
            _lensDistortion.yMultiplier.Override(1f);

            var color = _profile.Add<ColorAdjustments>(true);
            float exposure = 1f;
            if (scene != null && scene.Environment != null && scene.Environment.Exposure.HasValue)
                exposure = scene.Environment.Exposure.Value;
            color.postExposure.Override(Mathf.Log(Mathf.Max(0.01f, exposure), 2f));
            // Soft, not crunchy: the reference lives in the midtones. Heavy contrast turns
            // the room into hard black shapes, which is exactly what made the earlier still
            // read as flat and digital instead of liquid.
            color.contrast.Override(2f);
            color.saturation.Override(3f);
            color.colorFilter.Override(new Color(0.97f, 0.99f, 1.05f, 1f));

            // A filmic black lift. The reference never reaches true black: its darkest pixels
            // sit around 7% grey because the print carries a haze, and that lifted toe is half
            // of why the image reads soft instead of digital. The curve runs in linear space
            // (URP grades before the sRGB encode), so these numbers are small: 0.0045 linear is
            // the 7% sRGB toe. A larger first value fogs the whole frame grey.
            var curves = _profile.Add<ColorCurves>(true);
            curves.master.Override(new TextureCurve(new[]
            {
                new Keyframe(0f, 0.0045f),
                new Keyframe(0.25f, 0.252f),
                new Keyframe(0.6f, 0.60f),
                new Keyframe(1f, 0.985f)
            }, 0f, false, new Vector2(0f, 1f)));

            var balance = _profile.Add<WhiteBalance>(true);
            balance.temperature.Override(-6f);
            balance.tint.Override(1f);

            var split = _profile.Add<SplitToning>(true);
            // Steel and slate, not violet: at a stronger blue the walls drifted into lavender
            // and the whole frame read as a colour filter rather than a night interior.
            split.shadows.Override(new Color(0.20f, 0.25f, 0.33f, 1f));
            split.highlights.Override(new Color(1f, 0.96f, 0.90f, 1f));
            split.balance.Override(-8f);

            // ACES rolls highlights off instead of clipping them, which is what gives the
            // reference its soft, glowing screens and lamps rather than hard white panels.
            var tonemapping = _profile.Add<Tonemapping>(true);
            tonemapping.mode.Override(TonemappingMode.ACES);

            var vignette = _profile.Add<Vignette>(true);
            // Gentle: a heavy vignette crushed the corners to pure black and made the frame
            // read as a game HUD rather than a photographed room.
            vignette.intensity.Override(0.16f);
            vignette.smoothness.Override(0.72f);
            vignette.color.Override(new Color(0.012f, 0.017f, 0.035f, 1f));

            // A whisper of chromatic fringing and grain: imperceptible on its own, but it
            // removes the pin-sharp CG edge and lets the frame sit like photographed film.
            var chroma = _profile.Add<ChromaticAberration>(true);
            chroma.intensity.Override(0.06f);

            var grain = _profile.Add<FilmGrain>(true);
            grain.type.Override(FilmGrainLookup.Thin1);
            grain.intensity.Override(0.12f);
            grain.response.Override(0.75f);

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

        /// <summary>
        /// Applies the wide-angle barrel bow that the reference photography has. Wide and
        /// medium room shots get a gentle amount; closeups are left geometrically clean.
        /// </summary>
        public void SetWideLens(bool wide)
        {
            if (_lensDistortion == null) return;
            _lensDistortion.intensity.Override(wide ? 0.16f : 0f);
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
            _lensDistortion = null;
            _focusPoint = null;
        }
    }
}
