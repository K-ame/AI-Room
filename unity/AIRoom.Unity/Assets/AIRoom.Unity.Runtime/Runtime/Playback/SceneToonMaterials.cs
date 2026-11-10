using System.Collections.Generic;
using AIRoom.Core;
using UnityEngine;

namespace AIRoom.Unity
{
    /// <summary>
    /// Applies the optional scene look by replacing every imported glTF material with
    /// AIRoom/Toon. Base colour, base map, normal map, emission and culling are carried over,
    /// so the cel ramp sits on top of the authored PBR texture instead of flattening it.
    ///
    /// The conversion runs once per imported template. Scene instances clone renderers that
    /// share those materials, which keeps batching intact and avoids one material per clone.
    /// </summary>
    internal static class SceneToonMaterials
    {
        private const string ToonShaderName = "AIRoom/Toon";

        // URP Lit / generic names.
        private static readonly int BaseMapId = Shader.PropertyToID("_BaseMap");
        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int BaseMapStId = Shader.PropertyToID("_BaseMap_ST");
        private static readonly int MainTexId = Shader.PropertyToID("_MainTex");
        private static readonly int MainTexStId = Shader.PropertyToID("_MainTex_ST");
        private static readonly int BumpMapId = Shader.PropertyToID("_BumpMap");
        private static readonly int BumpMapStId = Shader.PropertyToID("_BumpMap_ST");
        private static readonly int BumpScaleId = Shader.PropertyToID("_BumpScale");
        private static readonly int CutoffId = Shader.PropertyToID("_Cutoff");
        private static readonly int CullId = Shader.PropertyToID("_Cull");
        private static readonly int CullModeId = Shader.PropertyToID("_CullMode");
        private static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");
        private static readonly int EmissionIntensityId = Shader.PropertyToID("_EmissionIntensity");
        private static readonly int EmissionMapId = Shader.PropertyToID("_EmissionMap");
        private static readonly int EmissionMapStId = Shader.PropertyToID("_EmissionMap_ST");

        // glTFast Shader Graph names. Its pbrMetallicRoughness graph does not expose the
        // URP Lit aliases, so a material imported from glb only answers to these.
        private static readonly int GltfBaseMapId = Shader.PropertyToID("baseColorTexture");
        private static readonly int GltfBaseMapStId = Shader.PropertyToID("baseColorTexture_ST");
        private static readonly int GltfBaseColorId = Shader.PropertyToID("baseColorFactor");
        private static readonly int GltfNormalMapId = Shader.PropertyToID("normalTexture");
        private static readonly int GltfNormalMapStId = Shader.PropertyToID("normalTexture_ST");
        private static readonly int GltfNormalScaleId = Shader.PropertyToID("normalTexture_scale");
        private static readonly int GltfEmissiveMapId = Shader.PropertyToID("emissiveTexture");
        private static readonly int GltfEmissiveMapStId = Shader.PropertyToID("emissiveTexture_ST");
        private static readonly int GltfEmissiveColorId = Shader.PropertyToID("emissiveFactor");
        private static readonly int GltfCutoffId = Shader.PropertyToID("alphaCutoff");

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

        private static readonly Color DefaultShadow = new Color(0.42f, 0.36f, 0.50f, 1f);
        private static readonly Color DefaultRim = new Color(1f, 0.88f, 0.72f, 1f);
        private static readonly Color DefaultSpec = Color.white;
        private static readonly Color DefaultOutline = new Color(0.13f, 0.10f, 0.16f, 1f);
        private static readonly Color DefaultAmbient = Color.white;
        private static readonly Color Black = new Color(0f, 0f, 0f, 1f);

        private readonly struct MapSource
        {
            public readonly int TextureId;
            public readonly int StId;

            public MapSource(int textureId, int stId)
            {
                TextureId = textureId;
                StId = stId;
            }
        }

        /// <summary>
        /// Converts every renderer under the template. Returns the number of source materials
        /// replaced; zero means the look was skipped (missing shader or fully transparent set).
        /// </summary>
        public static int Apply(Transform root, SceneLook look, SceneEnvironment environment,
            List<string> warnings)
        {
            if (root == null || look == null) return 0;
            Shader toon = Shader.Find(ToonShaderName);
            if (toon == null)
            {
                warnings?.Add("toon shader not found: " + ToonShaderName);
                return 0;
            }

            Color ambientColor = ParseOrDefault(look.AmbientColor,
                environment != null && !string.IsNullOrEmpty(environment.AmbientColor)
                    ? ColorUtil.ToLinear(ColorUtil.Parse(environment.AmbientColor, DefaultAmbient))
                    : DefaultAmbient);
            float ambientIntensity = look.AmbientIntensity
                ?? (environment != null && environment.AmbientIntensity.HasValue
                    ? environment.AmbientIntensity.Value
                    : 0.35f);

            var converted = new Dictionary<Material, Material>();
            int replaced = 0;
            foreach (Renderer renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                Material[] materials = renderer.sharedMaterials;
                bool changed = false;
                for (int slot = 0; slot < materials.Length; slot++)
                {
                    Material source = materials[slot];
                    if (source == null || source.shader == toon) continue;
                    // Toon owns an opaque pass. Leaving blended props (glass, decals) on their
                    // imported shader keeps them from turning into black cards.
                    if (source.renderQueue >= (int)UnityEngine.Rendering.RenderQueue.Transparent) continue;

                    Material target;
                    if (!converted.TryGetValue(source, out target))
                    {
                        target = Convert(source, toon, look, ambientColor, ambientIntensity);
                        converted.Add(source, target);
                    }
                    materials[slot] = target;
                    changed = true;
                    replaced++;
                }
                if (changed) renderer.sharedMaterials = materials;
            }
            return replaced;
        }

        private static Material Convert(Material source, Shader toon, SceneLook look,
            Color ambientColor, float ambientIntensity)
        {
            var target = new Material(toon)
            {
                name = source.name,
                renderQueue = source.renderQueue
            };

            bool hasBaseMap = TryCopyMap(source, target, BaseMapId, BaseMapStId,
                new MapSource(BaseMapId, BaseMapStId),
                new MapSource(GltfBaseMapId, GltfBaseMapStId),
                new MapSource(MainTexId, MainTexStId));
            if (!hasBaseMap && source.HasProperty(BaseColorId))
            {
                // Some glTF importers bake the albedo into the factor when no map exists.
                target.SetColor(BaseColorId, source.GetColor(BaseColorId));
            }

            Color baseColor = GetColor(source, BaseColorId, GltfBaseColorId, source.color);
            target.SetColor(BaseColorId, baseColor);

            if (TryCopyMap(source, target, BumpMapId, BumpMapStId,
                    new MapSource(BumpMapId, BumpMapStId),
                    new MapSource(GltfNormalMapId, GltfNormalMapStId)))
            {
                target.SetFloat(BumpScaleId,
                    GetFloat(source, BumpScaleId, GltfNormalScaleId, 1f));
            }

            // glTFast emits an alpha-test material for MASK; keep the cutout and its threshold.
            if (source.IsKeywordEnabled("_ALPHATEST_ON"))
            {
                target.EnableKeyword("_ALPHATEST_ON");
                target.SetFloat(CutoffId, GetFloat(source, CutoffId, GltfCutoffId, 0.5f));
            }

            float cull = GetFloat(source, CullId, CullModeId, 2f);
            target.SetFloat(CullModeId, cull);

            bool hasEmissionMap = TryCopyMap(source, target, EmissionMapId, EmissionMapStId,
                new MapSource(EmissionMapId, EmissionMapStId),
                new MapSource(GltfEmissiveMapId, GltfEmissiveMapStId));
            Color emission = GetColor(source, EmissionColorId, GltfEmissiveColorId, Black);
            if (hasEmissionMap || emission.maxColorComponent > 0f)
            {
                target.SetColor(EmissionColorId, emission);
                target.SetFloat(EmissionIntensityId, 1f);
            }

            ApplyLook(target, look, ambientColor, ambientIntensity);
            return target;
        }

        private static bool TryCopyMap(Material source, Material target, int targetTextureId,
            int targetStId, params MapSource[] candidates)
        {
            foreach (MapSource candidate in candidates)
            {
                if (!source.HasProperty(candidate.TextureId)) continue;
                Texture texture = source.GetTexture(candidate.TextureId);
                if (texture == null) continue;

                target.SetTexture(targetTextureId, texture);
                if (candidate.StId != 0 && source.HasProperty(candidate.StId))
                    target.SetVector(targetStId, source.GetVector(candidate.StId));
                return true;
            }
            return false;
        }

        private static Color GetColor(Material source, int primary, int fallback, Color defaultColor)
        {
            if (source.HasProperty(primary)) return source.GetColor(primary);
            if (source.HasProperty(fallback)) return source.GetColor(fallback);
            return defaultColor;
        }

        private static float GetFloat(Material source, int primary, int fallback, float defaultFloat)
        {
            if (source.HasProperty(primary)) return source.GetFloat(primary);
            if (source.HasProperty(fallback)) return source.GetFloat(fallback);
            return defaultFloat;
        }

        private static void ApplyLook(Material material, SceneLook look, Color ambientColor,
            float ambientIntensity)
        {
            material.SetColor(ShadowColorId, ParseOrDefault(look.ShadowColor, DefaultShadow));
            material.SetFloat(ShadowThresholdId, look.ShadowThreshold ?? 0.42f);
            material.SetFloat(ShadowSoftnessId, look.ShadowSoftness ?? 0.06f);

            material.SetColor(RimColorId, ParseOrDefault(look.RimColor, DefaultRim));
            material.SetFloat(RimPowerId, look.RimPower ?? 5f);
            material.SetFloat(RimIntensityId, look.RimIntensity ?? 0.55f);

            material.SetColor(SpecColorId, ParseOrDefault(look.SpecColor, DefaultSpec));
            material.SetFloat(SpecIntensityId, look.SpecIntensity ?? 0.2f);
            material.SetFloat(SpecThresholdId, look.SpecThreshold ?? 0.55f);
            material.SetFloat(SpecSoftnessId, look.SpecSoftness ?? 0.05f);
            material.SetFloat(SpecPowerId, look.SpecPower ?? 24f);

            material.SetColor(OutlineColorId, ParseOrDefault(look.OutlineColor, DefaultOutline));
            material.SetFloat(OutlineWidthId, look.OutlineWidth ?? 0.01f);

            material.SetColor(AmbientColorId, ambientColor);
            material.SetFloat(AmbientIntensityId, ambientIntensity);
        }

        private static Color ParseOrDefault(string html, Color fallback)
        {
            Color parsed = ColorUtil.Parse(html, fallback);
            return ColorUtil.ToLinear(parsed);
        }
    }
}
