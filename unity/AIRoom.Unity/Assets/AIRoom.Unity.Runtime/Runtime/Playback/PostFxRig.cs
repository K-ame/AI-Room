using System;
using AIRoom.Core;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace AIRoom.Unity
{
    /// <summary>
    /// Player-only grade. A global URP volume maps environment.exposure and adds a restrained
    /// bloom/contrast/vignette pass; package data is never modified by how it is photographed.
    /// </summary>
    public sealed class PostFxRig : IDisposable
    {
        private GameObject _root;
        private VolumeProfile _profile;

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
            bloom.intensity.Override(0.25f);
            bloom.threshold.Override(1.05f);
            bloom.scatter.Override(0.55f);

            var color = _profile.Add<ColorAdjustments>(true);
            float exposure = 1f;
            if (scene != null && scene.Environment != null && scene.Environment.Exposure.HasValue)
                exposure = scene.Environment.Exposure.Value;
            color.postExposure.Override(Mathf.Log(Mathf.Max(0.01f, exposure), 2f));
            color.contrast.Override(10f);
            color.saturation.Override(6f);
            color.colorFilter.Override(new Color(1f, 0.98f, 0.95f, 1f));

            var tonemapping = _profile.Add<Tonemapping>(true);
            tonemapping.mode.Override(TonemappingMode.Neutral);

            var vignette = _profile.Add<Vignette>(true);
            vignette.intensity.Override(0.22f);
            vignette.smoothness.Override(0.45f);
            vignette.color.Override(new Color(0.02f, 0.025f, 0.05f, 1f));

            volume.sharedProfile = _profile;
        }

        public void Dispose()
        {
            if (_root != null) UnityEngine.Object.Destroy(_root);
            if (_profile != null) UnityEngine.Object.Destroy(_profile);
            _root = null;
            _profile = null;
        }
    }
}
