using System.Collections.Generic;
using UnityEngine;

namespace AIRoom.Unity
{
    /// <summary>
    /// Applies a <see cref="LookProfile"/> to every material used by this subtree.
    /// Per-material _BaseColor and _BaseMap are intentionally left alone so one
    /// look can style the whole room without flattening its palette.
    /// </summary>
    [ExecuteAlways]
    public sealed class ToonLookApplier : MonoBehaviour
    {
        public LookProfile look = new LookProfile();
        public Material[] materials;

        private static readonly int ShadowColorId = Shader.PropertyToID("_ShadowColor");
        private static readonly int ShadowThresholdId = Shader.PropertyToID("_ShadowThreshold");
        private static readonly int ShadowSoftnessId = Shader.PropertyToID("_ShadowSoftness");
        private static readonly int RimColorId = Shader.PropertyToID("_RimColor");
        private static readonly int RimPowerId = Shader.PropertyToID("_RimPower");
        private static readonly int RimIntensityId = Shader.PropertyToID("_RimIntensity");
        private static readonly int SpecColorId = Shader.PropertyToID("_SpecColor");
        private static readonly int SpecIntensityId = Shader.PropertyToID("_SpecIntensity");
        private static readonly int SpecThresholdId = Shader.PropertyToID("_SpecThreshold");
        private static readonly int SpecSoftnessId = Shader.PropertyToID("_SpecSoftness");
        private static readonly int SpecPowerId = Shader.PropertyToID("_SpecPower");
        private static readonly int OutlineColorId = Shader.PropertyToID("_OutlineColor");
        private static readonly int OutlineWidthId = Shader.PropertyToID("_OutlineWidth");
        private static readonly int AmbientColorId = Shader.PropertyToID("_AmbientColor");
        private static readonly int AmbientIntensityId = Shader.PropertyToID("_AmbientIntensity");

        private void OnEnable()
        {
            Apply();
        }

        private void OnValidate()
        {
            Apply();
        }

        public void Apply()
        {
            Apply(look);
        }

        public void Apply(LookProfile profile)
        {
            if (profile == null) return;
            look = profile;

            foreach (Material material in ResolveMaterials())
            {
                if (material == null) continue;
                material.SetColor(ShadowColorId, Parse(profile.shadowColor, Color.magenta));
                material.SetFloat(ShadowThresholdId, profile.shadowThreshold);
                material.SetFloat(ShadowSoftnessId, profile.shadowSoftness);
                material.SetColor(RimColorId, Parse(profile.rimColor, Color.white));
                material.SetFloat(RimPowerId, profile.rimPower);
                material.SetFloat(RimIntensityId, profile.rimIntensity);
                material.SetColor(SpecColorId, Parse(profile.specColor, Color.white));
                material.SetFloat(SpecIntensityId, profile.specIntensity);
                material.SetFloat(SpecThresholdId, profile.specThreshold);
                material.SetFloat(SpecSoftnessId, profile.specSoftness);
                material.SetFloat(SpecPowerId, profile.specPower);
                material.SetColor(OutlineColorId, Parse(profile.outlineColor, Color.black));
                material.SetFloat(OutlineWidthId, profile.outlineWidth);
                material.SetColor(AmbientColorId, Parse(profile.ambientColor, Color.white));
                material.SetFloat(AmbientIntensityId, profile.ambientIntensity);
            }
        }

        private IEnumerable<Material> ResolveMaterials()
        {
            if (materials != null && materials.Length > 0)
            {
                foreach (Material material in materials)
                {
                    yield return material;
                }
                yield break;
            }

            var seen = new HashSet<Material>();
            foreach (Renderer renderer in GetComponentsInChildren<Renderer>(true))
            {
                foreach (Material material in renderer.sharedMaterials)
                {
                    if (material != null && seen.Add(material))
                    {
                        yield return material;
                    }
                }
            }
        }

        private static Color Parse(string html, Color fallback)
        {
            // Presets are authored in sRGB; material properties are linear here.
            return ColorUtility.TryParseHtmlString(html, out Color color) ? color.linear : fallback;
        }
    }
}
