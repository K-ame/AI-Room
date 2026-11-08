using System;
using System.Collections.Generic;
using UniGLTF;
using UniGLTF.Extensions.VRMC_materials_mtoon;
using UniVRM10;
using UnityEngine;
using ColorSpace = UniGLTF.ColorSpace;

namespace AIRoom.Unity
{
    /// <summary>
    /// Material generator for VRM 1.0 avatars.
    ///
    /// MToon 1.0 materials are rebuilt on AIRoom/MToonURP: the MToon10 parameter set (linear
    /// colour factors, shading shift/toony, GI equalization, matcap, rim, outline, alpha and UV
    /// animation) is converted into the property names that shader consumes. The conversions keep
    /// the authored ramp window and the authored outline width in metres, and flip the two
    /// textures whose channel changed between VRM 0.x and MToon 1.0. Non-MToon materials go
    /// through UniVRM's URP unlit/pbr importers; the Built-in RP importers are never used because
    /// their shaders render magenta under URP.
    /// </summary>
    internal sealed class AirRoomVrm10MaterialGenerator : IMaterialDescriptorGenerator
    {
        // MToon 1.0 keywords consumed by AIRoom/MToonURP.
        private const string AlphaTestKeyword = "_ALPHATEST_ON";
        private const string AlphaBlendKeyword = "_ALPHABLEND_ON";
        private const string NormalMapKeyword = "_NORMALMAP";
        private const string OutlineWorldKeyword = "MTOON_OUTLINE_WIDTH_WORLD";
        private const string OutlineScreenKeyword = "MTOON_OUTLINE_WIDTH_SCREEN";
        private const string OutlineMixedKeyword = "MTOON_OUTLINE_COLOR_MIXED";

        // MToon 1.0 defaults from the VRMC_materials_mtoon specification; AIRoom/MToonURP has
        // VRM 0.x defaults, so every field the author omitted must be set explicitly.
        private const float DefaultShadingShift = -0.05f;
        private const float DefaultShadingToony = 0.95f;
        private const float DefaultGiEqualization = 0.9f;
        private const float DefaultRimFresnelPower = 5f;
        private const float DefaultShadingShiftTextureScale = 1f;

        private readonly Shader _mtoonShader;
        private readonly BuiltInGltfUnlitMaterialImporter _unlit = new BuiltInGltfUnlitMaterialImporter();
        private readonly UrpGltfPbrMaterialImporter _pbr = new UrpGltfPbrMaterialImporter();
        private readonly UrpGltfDefaultMaterialImporter _default = new UrpGltfDefaultMaterialImporter();

        public AirRoomVrm10MaterialGenerator(Shader mtoonShader)
        {
            // Passing null would make UniVRM fall back to the Built-in RP MToon10 shader, which
            // cannot render correctly under URP; degrade to unlit/pbr instead.
            _mtoonShader = mtoonShader;
        }

        public MaterialDescriptor Get(GltfData data, int i)
        {
            if (_mtoonShader != null && TryGetMToon(data, i, out VRMC_materials_mtoon mtoon))
                return CreateMToon(data, i, mtoon);

            if (_unlit.TryCreateParam(data, i, out MaterialDescriptor unlit)) return unlit;
            if (_pbr.TryCreateParam(data, i, out MaterialDescriptor pbr)) return pbr;
            return _default.CreateParam(GltfMaterialImportUtils.ImportMaterialName(i, null));
        }

        public MaterialDescriptor GetGltfDefault(string materialName = null)
        {
            return _default.CreateParam(materialName);
        }

        private static bool TryGetMToon(GltfData data, int index, out VRMC_materials_mtoon mtoon)
        {
            mtoon = null;
            if (index < 0 || data.GLTF.materials == null || index >= data.GLTF.materials.Count)
                return false;
            glTFMaterial material = data.GLTF.materials[index];
            return material != null &&
                   UniGLTF.Extensions.VRMC_materials_mtoon.GltfDeserializer.TryGet(
                       material.extensions, out mtoon) &&
                   mtoon != null;
        }

        private MaterialDescriptor CreateMToon(GltfData data, int index, VRMC_materials_mtoon mtoon)
        {
            glTFMaterial material = data.GLTF.materials[index];
            const ColorSpace gltfColorSpace = ColorSpace.Linear;

            var textures = new Dictionary<string, TextureDescriptor>();
            foreach (var entry in Vrm10MToonTextureImporter.EnumerateAllTextures(data, material, mtoon))
            {
                string slot = MapTextureSlot(entry.key);
                if (slot != null) textures[slot] = entry.Item2.Item2;
            }

            var floats = new Dictionary<string, float>();
            var colors = new Dictionary<string, Color>();

            // Base and shade colour. The glTF default is white; our shader's shade default is a
            // VRM 0.x pink, so it must always be overridden for a 1.0 material.
            colors["_Color"] = material.pbrMetallicRoughness?.baseColorFactor
                ?.ToColor4(gltfColorSpace, ColorSpace.sRGB) ?? Color.white;
            colors["_ShadeColor"] = mtoon.ShadeColorFactor
                ?.ToColor3(gltfColorSpace, ColorSpace.sRGB) ?? Color.white;

            Color? emissive = GltfMaterialImportUtils.ImportLinearEmissiveFactor(data, material);
            if (emissive.HasValue) colors["_EmissionColor"] = emissive.Value;

            colors["_RimColor"] = mtoon.ParametricRimColorFactor
                ?.ToColor3(gltfColorSpace, ColorSpace.sRGB) ?? Color.black;
            // UniVRM keeps the 1.0 matcap factor black when absent, matching avatars exported by
            // UniVRM before the factor was written out.
            colors["_SphereColor"] = mtoon.MatcapFactor
                ?.ToColor3(gltfColorSpace, ColorSpace.sRGB) ?? Color.black;
            colors["_OutlineColor"] = mtoon.OutlineColorFactor
                ?.ToColor3(gltfColorSpace, ColorSpace.sRGB) ?? Color.black;

            floats["_Cutoff"] = material.alphaCutoff;
            if (material.normalTexture != null) floats["_BumpScale"] = material.normalTexture.scale;

            ConvertShading(mtoon, textures.ContainsKey("_ShadingShiftTexture"), floats);
            // MToon 1.0 ramps the raw N.L and applies shadow attenuation afterwards.
            floats["_ShadeAttenuationMode"] = 1f;
            floats["_IndirectLightIntensity"] = Mathf.Clamp01(
                1f - (mtoon.GiEqualizationFactor ?? DefaultGiEqualization));
            // The 0.x shader models received shadow as a squared attenuation when the receive
            // rate is 1; MToon 1.0 multiplies by the shadow attenuation once.
            floats["_ReceiveShadowRate"] = 0f;
            floats["_ShadingGradeRate"] = 0f;

            floats["_RimFresnelPower"] = mtoon.ParametricRimFresnelPowerFactor ?? DefaultRimFresnelPower;
            floats["_RimLift"] = mtoon.ParametricRimLiftFactor ?? 0f;
            floats["_RimLightingMix"] = mtoon.RimLightingMixFactor ?? 1f;
            floats["_MatcapRimMode"] = 1f;

            OutlineWidthMode outlineMode = mtoon.OutlineWidthMode;
            floats["_OutlineWidthMode"] = (float)outlineMode;
            floats["_OutlineWidth"] = mtoon.OutlineWidthFactor ?? 0f;
            floats["_OutlineWidthScale"] = outlineMode == OutlineWidthMode.worldCoordinates ? 1f : 2f;
            floats["_OutlineWidthTexUseGreen"] = 1f;
            floats["_OutlineLightingMix"] = mtoon.OutlineLightingMixFactor ?? 1f;

            floats["_UvAnimMaskUseBlue"] = 1f;
            floats["_UvAnimScrollX"] = mtoon.UvAnimationScrollXSpeedFactor ?? 0f;
            floats["_UvAnimScrollY"] = mtoon.UvAnimationScrollYSpeedFactor ?? 0f;
            floats["_UvAnimRotation"] = mtoon.UvAnimationRotationSpeedFactor ?? 0f;

            bool cutout = string.Equals(material.alphaMode, "MASK", StringComparison.Ordinal);
            bool transparent = string.Equals(material.alphaMode, "BLEND", StringComparison.Ordinal);
            bool doubleSided = material.doubleSided;
            bool transparentWithZWrite = transparent && (mtoon.TransparentWithZWrite ?? false);

            // MToonValidator's pass settings, expressed with the property names this shader uses.
            floats["_CullMode"] = doubleSided ? 0f : 2f; // Cull Off vs Cull Back
            floats["_OutlineCullMode"] = doubleSided ? 0f : 1f;
            if (transparent)
            {
                floats["_BlendMode"] = transparentWithZWrite ? 3f : 2f;
                floats["_SrcBlend"] = (float)UnityEngine.Rendering.BlendMode.SrcAlpha;
                floats["_DstBlend"] = (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha;
                floats["_ZWrite"] = transparentWithZWrite ? 1f : 0f;
                floats["_AlphaToMask"] = 0f;
            }
            else if (cutout)
            {
                floats["_BlendMode"] = 1f;
                floats["_SrcBlend"] = (float)UnityEngine.Rendering.BlendMode.One;
                floats["_DstBlend"] = (float)UnityEngine.Rendering.BlendMode.Zero;
                floats["_ZWrite"] = 1f;
                floats["_AlphaToMask"] = 1f;
            }
            else
            {
                floats["_BlendMode"] = 0f;
                floats["_SrcBlend"] = (float)UnityEngine.Rendering.BlendMode.One;
                floats["_DstBlend"] = (float)UnityEngine.Rendering.BlendMode.Zero;
                floats["_ZWrite"] = 1f;
                floats["_AlphaToMask"] = 0f;
            }

            int renderQueue = ComputeRenderQueue(transparent, cutout, transparentWithZWrite,
                mtoon.RenderQueueOffsetNumber ?? 0);
            string name = material.name;
            if (string.IsNullOrEmpty(name))
                name = GltfMaterialImportUtils.ImportMaterialName(index, null);

            return new MaterialDescriptor(
                name,
                _mtoonShader,
                renderQueue,
                textures,
                floats,
                colors,
                new Dictionary<string, Vector4>(),
                new Action<Material>[]
                {
                    m => ApplyKeywords(m, cutout, transparent, textures, outlineMode)
                });
        }

        /// <summary>
        /// Matches MToon 1.0's ramp window exactly: MToon10 evaluates
        /// linearstep(-1 + toony, 1 - toony, N.L + shift), so its ramp starts at
        /// N.L = toony - 1 - shift and ends at N.L = 1 - toony - shift. The 0.x ramp used by
        /// AIRoom/MToonURP is linearstep(_ShadeShift, lerp(1, _ShadeShift, _ShadeToony), N.L),
        /// so the two parameters are solved from the 1.0 window instead of copied across.
        /// This is the inverse of UniVRM's MToon10Migrator; feeding it migrated values
        /// reproduces the author's original 0.x thresholds.
        /// </summary>
        private static void ConvertShading(VRMC_materials_mtoon mtoon, bool hasShiftTexture,
            Dictionary<string, float> floats)
        {
            float shift = mtoon.ShadingShiftFactor ?? DefaultShadingShift;
            float toony = mtoon.ShadingToonyFactor ?? DefaultShadingToony;
            float lower = toony - 1f - shift;
            float upper = 1f - toony - shift;

            float span = 1f - lower;
            // _ShadeShift is a Range property, but ranges are inspector-only, so a threshold
            // outside [-1, 1] stays intact when assigned through Material.SetFloat.
            float shadeToony = span > 1e-4f ? (1f - upper) / span : 0f;

            floats["_ShadeShift"] = lower;
            floats["_ShadeToony"] = shadeToony;
            floats["_ShadingShiftTextureScale"] = hasShiftTexture
                ? mtoon.ShadingShiftTexture?.Scale ?? DefaultShadingShiftTextureScale
                : 0f;
        }

        private static int ComputeRenderQueue(bool transparent, bool cutout, bool transparentWithZWrite,
            int offset)
        {
            if (transparent)
            {
                if (transparentWithZWrite)
                    return (int)UnityEngine.Rendering.RenderQueue.GeometryLast + 1 +
                           Mathf.Clamp(offset, 0, 9);
                return (int)UnityEngine.Rendering.RenderQueue.Transparent + Mathf.Clamp(offset, -9, 0);
            }
            if (cutout) return (int)UnityEngine.Rendering.RenderQueue.AlphaTest;
            return (int)UnityEngine.Rendering.RenderQueue.Geometry;
        }

        private static void ApplyKeywords(Material material, bool cutout, bool transparent,
            IReadOnlyDictionary<string, TextureDescriptor> textures, OutlineWidthMode outlineMode)
        {
            SetKeyword(material, AlphaTestKeyword, cutout);
            SetKeyword(material, AlphaBlendKeyword, transparent);
            SetKeyword(material, NormalMapKeyword, textures.ContainsKey("_BumpMap"));
            SetKeyword(material, OutlineWorldKeyword, outlineMode == OutlineWidthMode.worldCoordinates);
            SetKeyword(material, OutlineScreenKeyword, outlineMode == OutlineWidthMode.screenCoordinates);
            // The mix factor controls the blend, so the mixed variant is correct even at 0 or 1.
            SetKeyword(material, OutlineMixedKeyword, outlineMode != OutlineWidthMode.none);

            material.SetOverrideTag("RenderType", transparent
                ? "Transparent"
                : cutout ? "TransparentCutout" : "Opaque");
        }

        private static void SetKeyword(Material material, string keyword, bool enabled)
        {
            if (enabled) material.EnableKeyword(keyword);
            else material.DisableKeyword(keyword);
        }

        private static string MapTextureSlot(string mtoonSlot)
        {
            switch (mtoonSlot)
            {
                case "_MainTex": return "_MainTex";
                case "_ShadeTex": return "_ShadeTexture";
                case "_BumpMap": return "_BumpMap";
                case "_EmissionMap": return "_EmissionMap";
                case "_MatcapTex": return "_SphereAdd";
                case "_RimTex": return "_RimTexture";
                case "_OutlineWidthTex": return "_OutlineWidthTexture";
                case "_ShadingShiftTex": return "_ShadingShiftTexture";
                case "_UvAnimMaskTex": return "_UvAnimMaskTexture";
                default: return null;
            }
        }
    }
}
