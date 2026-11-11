using System.Collections.Generic;
using UnityEngine;

namespace AIRoom.Unity
{
    /// <summary>
    /// Player-side avatar handling for MToon materials.
    ///
    /// Two things happen here, and only one of them is a product default:
    ///
    /// 1. Repair. Some legacy VRM imports arrive as "lit colour = black, emission = white ×
    ///    texture" because the old shader was unlit. Left alone the avatar is pure emission:
    ///    it ignores every room light and reads as a sticker. That is a correctness fix and
    ///    applies to every package.
    ///
    /// 2. Grade. The cel ramp, tinted shade side, rim and contour are a style, so they only
    ///    apply when the package declares <see cref="AIRoom.Core.SceneCharacterGrade"/>. A
    ///    scene without that block gets the repaired avatar with a smooth, untinted ramp and
    ///    nothing else — the avatar keeps its authored look.
    ///
    /// The grade is applied on top of the authored texture: MToon's shade side multiplies
    /// the same texture, so painted detail survives.
    /// </summary>
    internal static class CharacterLook
    {
        // Fallbacks for a declared grade that omits individual fields. They describe a generic
        // cel ramp, not a particular room: no tint (white shade), a readable terminator, and a
        // soft face ramp. A package that wants a specific look writes its own values.
        private static readonly Color NeutralShade = Color.white;
        private const float DefaultShadeToony = 0.9f;
        private const float DefaultShadeShift = 0.3f;
        private const float DefaultFaceToony = 0.95f;
        private const float DefaultFaceShift = 0.35f;
        private const float DefaultRimPower = 5f;

        // The authored MToon outline width (metres) is treated as a unit multiplier; the grade
        // supplies the world-space scale per surface.
        private const float OutlineWidth = 0.5f;

        // Material names are not a reliable classification key: MMD-converted VRMs ship them as
        // "0".."17", so a name lookup finds no face or hair material and every slot receives the
        // cloth ramp. The artist's naming usually survives in the base texture instead
        // (face_Mikuv4x / hair_Mikuv4x); VRoid exports do the opposite and keep the meaning in
        // the material while naming every atlas "_01".."_21", so both are read.
        private enum SurfaceKind
        {
            Cloth,
            Hair,
            Face,
            Skin,
            Detail
        }

        public static void Apply(IEnumerable<Material> materials, AIRoom.Core.SceneCharacterGrade grade)
        {
            if (materials == null) return;
            foreach (Material material in materials) ApplyTo(material, grade);
        }

        private static void ApplyTo(Material material, AIRoom.Core.SceneCharacterGrade grade)
        {
            if (material == null || material.shader == null) return;
            if (!string.Equals(material.shader.name, AirRoomVrmMaterialGenerator.MToonShaderName,
                    System.StringComparison.Ordinal)) return;

            bool unlitFallback = ConvertLegacyUnlit(material);
            if (unlitFallback)
            {
                // VRM/UnlitTransparentZWrite declared every slot BLEND. That puts the whole
                // character after the opaque pass, so it is absent from URP's camera depth
                // texture: bokeh focuses on the wall behind the face, and SSAO has no character
                // depth to occlude against. Alpha-test keeps the authored cutouts (lashes, hair
                // tips) while writing depth; with MSAA, alpha-to-coverage smooths those edges.
                ConvertToCutout(material);
                // The legacy shade values describe "unlit", not a ramp. Reset them to a smooth,
                // untinted ramp so the repaired material is lit like a normal MToon surface.
                material.SetColor("_ShadeColor", NeutralShade);
                material.SetFloat("_ShadeToony", 0f);
                material.SetFloat("_ShadeShift", 0f);
            }

            if (grade == null) return;

            // The authored 0.1 drops almost all ambient/indirect light, which leaves a white
            // VRoid face flat grey in this dark room. The room grade owns the mood; the avatar
            // needs the ambient term to stay readable.
            material.SetFloat("_IndirectLightIntensity", 1f);

            // Received shadow is opt-out. MToon rides the shadow attenuation on the cel ramp
            // input, so with spring-bone hair moving every frame the hair's own shadow sweeps
            // the terminator across the face and collar — the avatar appears to change colour.
            // A toon avatar carries its shading in the ramp anyway, so a package can take it out
            // of shadow reception; leaving the value unset keeps MToon's behaviour.
            material.SetFloat("_ReceiveShadowIgnore", grade.ReceiveShadows == false ? 1f : 0f);

            SurfaceKind kind = Classify(material);
            switch (kind)
            {
                case SurfaceKind.Hair:
                    ApplyCelRamp(material,
                        ParseLinear(grade.ShadeHairColor, NeutralShade),
                        grade.ShadeToony ?? DefaultShadeToony,
                        grade.ShadeShift ?? DefaultShadeShift);
                    ApplyRim(material, grade);
                    ApplyOutline(material, grade, true);
                    break;
                case SurfaceKind.Face:
                    ApplyFaceRamp(material, grade);
                    // Multiplied into the face atlas so skin keeps its authored warmth under a
                    // cool key. Only written when the package asked for it.
                    if (!string.IsNullOrEmpty(grade.FaceTint))
                        material.SetColor("_Color", ParseLinear(grade.FaceTint, Color.white));
                    // No rim and no outline on skin: a Fresnel band across the cheek reads as
                    // dirt, and the hair mesh already supplies the head silhouette. VRoid face
                    // materials author an outline pass, so switch the pass off explicitly.
                    if (material.GetShaderPassEnabled("MToonOutline"))
                        material.SetShaderPassEnabled("MToonOutline", false);
                    break;
                case SurfaceKind.Skin:
                    // Arms and legs share the face's authored skin ramp. Keep the body contour:
                    // unlike the face, limbs need the outline to separate from the clothes.
                    ApplyFaceRamp(material, grade);
                    if (!string.IsNullOrEmpty(grade.FaceTint))
                        material.SetColor("_Color", ParseLinear(grade.FaceTint, Color.white));
                    ApplyOutline(material, grade, false);
                    break;
                case SurfaceKind.Cloth:
                    ApplyCelRamp(material,
                        ParseLinear(grade.ShadeClothColor, NeutralShade),
                        grade.ShadeToony ?? DefaultShadeToony,
                        grade.ShadeShift ?? DefaultShadeShift);
                    ApplyRim(material, grade);
                    ApplyOutline(material, grade, false);
                    break;
                case SurfaceKind.Detail:
                    // Eyes, mouth, brows and lash overlays carry their own authored colour and
                    // usually ship with the outline pass disabled. A cel ramp, face tint or
                    // outline across them reads as dirty eyes, so leave the imported material
                    // alone apart from the depth/alpha repair below.
                    if (material.GetShaderPassEnabled("MToonOutline"))
                        material.SetShaderPassEnabled("MToonOutline", false);
                    break;
            }
            ApplyAlphaToCoverage(material);
        }

        /// <summary>
        /// Repairs the legacy VRM/UnlitTransparentZWrite migration. UniVRM imports those
        /// materials as "lit colour = black, emission = white × texture", because the old shader
        /// was unlit. Kept as-is, the avatar is pure emission: it ignores every room light, has
        /// no shadow shape at all, and its whites clip (emission is added on top of the lit cap,
        /// so the shirt lands near 2× its albedo). Moving the texture from emission to albedo
        /// is what makes the character part of the scene. Returns true when the material was in
        /// that state.
        /// </summary>
        private static bool ConvertLegacyUnlit(Material material)
        {
            Color lit = material.GetColor("_Color");
            Color emission = material.GetColor("_EmissionColor");
            if (lit.maxColorComponent > 0.01f || emission.maxColorComponent < 0.9f) return false;
            material.SetColor("_Color", Color.white);
            material.SetColor("_EmissionColor", Color.black);
            return true;
        }

        private static void ConvertToCutout(Material material)
        {
            material.SetFloat("_SrcBlend", 1f);   // One
            material.SetFloat("_DstBlend", 0f);   // Zero
            material.SetFloat("_ZWrite", 1f);
            material.SetFloat("_Cutoff", 0.5f);
            material.SetFloat("_AlphaToMask", 1f);
            material.EnableKeyword("_ALPHATEST_ON");
            material.DisableKeyword("_ALPHABLEND_ON");
            material.renderQueue = (int)UnityEngine.Rendering.RenderQueue.AlphaTest;
        }

        private static SurfaceKind Classify(Material material)
        {
            // Texture and material name together: older atlases only carry the artist's naming
            // in the texture (body00 / face_Mikuv4x), while VRoid exports keep it in the material
            // (N00_000_00_Face_00_SKIN) and name every atlas "_01".."_21".
            Texture main = material.GetTexture("_MainTex");
            string key = ((main != null ? main.name : string.Empty) + "|" +
                          (material.name ?? string.Empty)).ToLowerInvariant();

            if (Contains(key, "hair")) return SurfaceKind.Hair;
            // Overlays, not skin: the face ramp and tint would recolour the iris and mouth.
            if (Contains(key, "eye") || Contains(key, "mouth") || Contains(key, "brow") ||
                Contains(key, "eyeline") || Contains(key, "highlight") || Contains(key, "lash"))
                return SurfaceKind.Detail;
            if (Contains(key, "face")) return SurfaceKind.Face;
            // VRoid body skin (N00_000_00_Body_00_SKIN) is the same painted material as the
            // face; a cloth ramp turns the arms and neck blue-grey next to a warm face.
            if (Contains(key, "skin")) return SurfaceKind.Skin;
            return SurfaceKind.Cloth;
        }

        /// <summary>
        /// Authored two-tone ramp. The shade side multiplies the same base texture, so the
        /// package's tint reads as a coloured bounce rather than a flat fill. A 0.3 shift puts
        /// the terminator about 73 degrees from the light, and toony 0.9 finishes the
        /// transition over a few degrees — a cel edge instead of a smooth falloff.
        /// </summary>
        private static void ApplyCelRamp(Material material, Color shade, float toony, float shift)
        {
            material.SetColor("_ShadeColor", shade);
            material.SetFloat("_ShadeToony", toony);
            material.SetFloat("_ShadeShift", shift);
        }

        /// <summary>
        /// Face skin only: a wide, soft ramp. A hard terminator across a face reads as dirt, so
        /// the default face ramp spreads the transition over roughly ten degrees and keeps the
        /// front of the face lit under side lighting. Eyes and decals share the atlas and are
        /// not separable at runtime; the soft ramp keeps them from banding.
        /// </summary>
        private static void ApplyFaceRamp(Material material, AIRoom.Core.SceneCharacterGrade grade)
        {
            material.SetColor("_ShadeColor", ParseLinear(grade.ShadeFaceColor, NeutralShade));
            material.SetFloat("_ShadeToony", grade.FaceToony ?? DefaultFaceToony);
            material.SetFloat("_ShadeShift", grade.FaceShift ?? DefaultFaceShift);
        }

        private static void ApplyRim(Material material, AIRoom.Core.SceneCharacterGrade grade)
        {
            if (string.IsNullOrEmpty(grade.RimColor)) return; // no rim unless the package asked
            material.SetColor("_RimColor", ParseLinear(grade.RimColor, Color.white));
            material.SetFloat("_RimFresnelPower", grade.RimPower ?? DefaultRimPower);
            material.SetFloat("_RimLift", grade.RimLift ?? 0f);
            material.SetFloat("_RimLightingMix", 0f);
        }

        /// <summary>
        /// Keeps the authored outline mode but makes the contour readable. Keyword writes
        /// matter: the material float alone does not compile the world-width pass, and a
        /// mode-1 material without the keyword draws no outline at all. The authored alpha
        /// still clips the expanded pass, so strand tips keep their shape.
        /// </summary>
        private static void ApplyOutline(Material material, AIRoom.Core.SceneCharacterGrade grade, bool hair)
        {
            float scale = (hair ? grade.OutlineHairScale : grade.OutlineBodyScale) ?? 0f;
            if (scale <= 0f) return; // no contour unless the package asked
            material.SetFloat("_OutlineWidthMode", 1f);
            material.SetFloat("_OutlineWidth", OutlineWidth);
            material.SetFloat("_OutlineWidthScale", scale);
            material.SetColor("_OutlineColor", ParseLinear(grade.OutlineColor, Color.black));
            material.DisableKeyword("MTOON_OUTLINE_WIDTH_SCREEN");
            material.EnableKeyword("MTOON_OUTLINE_WIDTH_WORLD");
            material.EnableKeyword("MTOON_OUTLINE_COLOR_FIXED");
        }

        /// <summary>
        /// Alpha-test edges (hair, lashes) are the last aliased thing on an anime avatar. With
        /// MSAA on, alpha-to-coverage turns the cutoff into a four-step coverage mask; the
        /// forward pass returns the clipped alpha instead of forcing it to one for exactly this.
        /// </summary>
        private static void ApplyAlphaToCoverage(Material material)
        {
            if (!material.IsKeywordEnabled("_ALPHATEST_ON")) return;
            material.SetFloat("_AlphaToMask", 1f);
        }

        private static Color ParseLinear(string html, Color fallback)
        {
            return ColorUtil.ToLinear(ColorUtil.Parse(html, fallback));
        }

        private static bool Contains(string name, string token)
        {
            return name.IndexOf(token, System.StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }
}
