using System;
using AIRoom.Core;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace AIRoom.Unity
{
    /// <summary>
    /// Player-side post-processing. The rig owns the photographic mechanics — exposure from
    /// environment.exposure, ACES tone mapping, optional bokeh depth of field — and applies the
    /// package-authored <see cref="ScenePostGrade"/> on top. Style is not a product default:
    /// a scene without a grade block renders with the pipeline's neutral values, so the same
    /// player can present a warm daylight room and a cool night room without shipping either
    /// look as "the" look. The editor viewport uses the same rig but keeps depth of field off,
    /// so editing stays sharp. Package data is never modified by how it is photographed.
    /// </summary>
    public sealed class PostFxRig : IDisposable
    {
        private GameObject _root;
        private VolumeProfile _profile;
        private DepthOfField _depthOfField;
        private LensDistortion _lensDistortion;
        private Func<Vector3> _focusPoint;
        private float _wideLensIntensity;
        private bool _bokehAuthored;

        public void Build(SceneDefinition scene, Transform parent)
        {
            _root = new GameObject("Post FX");
            _root.transform.SetParent(parent, false);

            var volume = _root.AddComponent<Volume>();
            volume.isGlobal = true;
            volume.priority = 0f;

            _profile = ScriptableObject.CreateInstance<VolumeProfile>();
            _profile.name = "AIRoom Post FX";

            ScenePostGrade grade = scene != null && scene.Grade != null ? scene.Grade.Post : null;

            // Every component below keeps its URP default unless the package authored a value.
            // Bloom defaults to intensity 0, split toning's grey is normalised to neutral,
            // vignette and grain default to 0 — so an absent or partial grade is a clean frame,
            // not a hidden house style.
            var bloom = _profile.Add<Bloom>(true);
            if (grade != null)
            {
                if (grade.BloomIntensity.HasValue) bloom.intensity.Override(grade.BloomIntensity.Value);
                if (grade.BloomThreshold.HasValue) bloom.threshold.Override(grade.BloomThreshold.Value);
                if (grade.BloomScatter.HasValue) bloom.scatter.Override(grade.BloomScatter.Value);
            }

            // A package can ask for a wide lens whose edges bow. The bow applies only to wide
            // and medium shots; a portrait lens does not bend like this and closeups would
            // suffer. Without a value the frame stays geometrically clean.
            _wideLensIntensity = grade != null && grade.LensDistortion.HasValue
                ? Mathf.Clamp01(grade.LensDistortion.Value)
                : 0f;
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
            if (grade != null)
            {
                if (grade.Contrast.HasValue) color.contrast.Override(grade.Contrast.Value);
                if (grade.Saturation.HasValue) color.saturation.Override(grade.Saturation.Value);
                if (!string.IsNullOrEmpty(grade.ColorFilter))
                    color.colorFilter.Override(ParseLinear(grade.ColorFilter, Color.white));
            }

            // A filmic black lift. URP grades before the sRGB encode, so the authored value is
            // linear: 0.0045 linear is roughly a 7% sRGB toe. The anchors above the toe are
            // fixed because the shape is the effect: a single toe value on a plain 0→1 segment
            // reads as a flat brightness change, while the flattened 0.25 anchor keeps the lift
            // inside the shadows and leaves the midtones alone.
            var curves = _profile.Add<ColorCurves>(true);
            if (grade != null && grade.BlackLift.HasValue && grade.BlackLift.Value > 0f)
            {
                float lift = grade.BlackLift.Value;
                curves.master.Override(new TextureCurve(new[]
                {
                    new Keyframe(0f, lift),
                    new Keyframe(0.25f, 0.252f),
                    new Keyframe(0.6f, 0.60f),
                    new Keyframe(1f, 0.985f)
                }, 0f, false, new Vector2(0f, 1f)));
            }

            var balance = _profile.Add<WhiteBalance>(true);
            if (grade != null)
            {
                if (grade.WhiteTemperature.HasValue) balance.temperature.Override(grade.WhiteTemperature.Value);
                if (grade.WhiteTint.HasValue) balance.tint.Override(grade.WhiteTint.Value);
            }

            var split = _profile.Add<SplitToning>(true);
            if (grade != null)
            {
                if (!string.IsNullOrEmpty(grade.SplitShadowColor))
                    split.shadows.Override(ParseLinear(grade.SplitShadowColor, new Color(0.5f, 0.5f, 0.5f, 1f)));
                if (!string.IsNullOrEmpty(grade.SplitHighlightColor))
                    split.highlights.Override(ParseLinear(grade.SplitHighlightColor, new Color(0.5f, 0.5f, 0.5f, 1f)));
                if (grade.SplitBalance.HasValue) split.balance.Override(grade.SplitBalance.Value);
            }

            // ACES rolls highlights off instead of clipping them. This is a technical tone
            // mapping choice shared by every package, not a colour style.
            var tonemapping = _profile.Add<Tonemapping>(true);
            tonemapping.mode.Override(TonemappingMode.ACES);

            var vignette = _profile.Add<Vignette>(true);
            if (grade != null)
            {
                if (grade.VignetteIntensity.HasValue) vignette.intensity.Override(grade.VignetteIntensity.Value);
                if (grade.VignetteSmoothness.HasValue) vignette.smoothness.Override(grade.VignetteSmoothness.Value);
                if (!string.IsNullOrEmpty(grade.VignetteColor))
                    vignette.color.Override(ParseLinear(grade.VignetteColor, Color.black));
            }

            // A whisper of chromatic fringing and grain is imperceptible on its own, but it
            // removes the pin-sharp CG edge. Both default to zero intensity.
            var chroma = _profile.Add<ChromaticAberration>(true);
            if (grade != null && grade.ChromaticAberration.HasValue)
                chroma.intensity.Override(grade.ChromaticAberration.Value);

            var grain = _profile.Add<FilmGrain>(true);
            if (grade != null)
            {
                grain.type.Override(FilmGrainLookup.Thin1);
                if (grade.GrainIntensity.HasValue) grain.intensity.Override(grade.GrainIntensity.Value);
                if (grade.GrainResponse.HasValue) grain.response.Override(grade.GrainResponse.Value);
            }

            _depthOfField = _profile.Add<DepthOfField>(true);
            _depthOfField.mode.Override(DepthOfFieldMode.Off);
            _depthOfField.focusDistance.Override(2.5f);
            // URP's Bokeh is a physical model: the subject keeps its face, hair and clothes sharp
            // only when the f-number leaves enough depth. Bokeh is opt-in through the authored
            // aperture; a package with no camera grade stays sharp at every shot.
            _bokehAuthored = grade != null && grade.DofAperture.HasValue;
            if (_bokehAuthored) _depthOfField.aperture.Override(grade.DofAperture.Value);
            if (grade != null && grade.DofFocalLength.HasValue)
                _depthOfField.focalLength.Override(grade.DofFocalLength.Value);
            _depthOfField.highQualitySampling.Override(true);
            _depthOfField.bladeCount.Override(6);
            _depthOfField.bladeCurvature.Override(1f);
            _depthOfField.bladeRotation.Override(0f);

            volume.sharedProfile = _profile;
        }

        private static Color ParseLinear(string html, Color fallback)
        {
            return ColorUtil.ToLinear(ColorUtil.Parse(html, fallback));
        }

        /// <summary>
        /// Enables bokeh depth of field and supplies the point it should stay focused on.
        /// Passing null turns depth of field off again.
        /// </summary>
        public void SetFocusTarget(Func<Vector3> focusPoint)
        {
            _focusPoint = focusPoint;
            if (_depthOfField != null)
                _depthOfField.mode.Override(focusPoint != null && _bokehAuthored
                    ? DepthOfFieldMode.Bokeh
                    : DepthOfFieldMode.Off);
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
            bool enabled = _bokehAuthored && allowBokeh && _focusPoint != null && camera != null;
            _depthOfField.mode.Override(enabled ? DepthOfFieldMode.Bokeh : DepthOfFieldMode.Off);
            if (!enabled) return;
            Vector3 target = _focusPoint();
            _depthOfField.focusDistance.value =
                Mathf.Max(0.1f, Vector3.Distance(camera.transform.position, target));
        }

        /// <summary>
        /// Applies the authored wide-angle barrel bow. Wide and medium room shots get the
        /// authored amount; closeups are left geometrically clean.
        /// </summary>
        public void SetWideLens(bool wide)
        {
            if (_lensDistortion == null) return;
            _lensDistortion.intensity.Override(wide ? _wideLensIntensity : 0f);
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
