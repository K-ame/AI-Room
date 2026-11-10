using System.Collections.Generic;
using UnityEngine;

namespace AIRoom.Unity
{
    /// <summary>
    /// Player-side character grade for MToon avatars.
    ///
    /// Many VRMs ship body, cloth and hair materials as "unlit" MToon — ShadeShift -1 (or a
    /// white shade colour) because the shading is painted into the textures. Under a low-key
    /// night room that reads as a flat sticker. This grade restores a cel ramp, a rim and an
    /// outline without editing the avatar: MToon's shade side multiplies the same authored
    /// texture, so painted detail survives. Face skin gets a much softer ramp than cloth because
    /// a hard terminator across a face reads as dirt, while no ramp at all leaves the near-white
    /// skin texture a flat mask in close-ups. The face atlas is graded as one surface: the
    /// legacy import gives every slot the same black lit colour, so the iris layers cannot be
    /// separated from the skin at runtime, and a soft ramp suits both.
    /// </summary>
    internal static class CharacterLook
    {
        // Linear-space tints: the shade side is the authored texture multiplied by these, so they
        // read as a cool night bounce on cream cloth rather than a flat colour fill.
        private static readonly Color ClothShadeTint = new Color(0.56f, 0.53f, 0.74f, 1f);
        private static readonly Color HairShadeTint = new Color(0.64f, 0.60f, 0.86f, 1f);
        // Face skin keeps most of its authored warmth: this reads as a rosy shadow under the
        // jaw and the far cheek, not as a grey terminator down the middle of the face.
        private static readonly Color FaceShadeTint = new Color(0.96f, 0.86f, 0.82f, 1f);

        // A cool rim, not a warm one: at grazing angles the screen and window light wrap the
        // silhouette, which keeps Miku's cyan hair reading as cyan against the blue room. A
        // warm rim turned the twin tails violet and detached them from the scene.
        private static readonly Color RimColor = new Color(0.30f, 0.48f, 0.68f, 1f);
        private const float RimPower = 5.5f;
        private const float RimLift = 0.06f;

        // World-space outline scales. MToon offsets by _OutlineWidthScale * _OutlineWidth *
        // outlineTexture.r; with the authored width forced to 0.5 below these read as roughly
        // 2 mm on the body and 3 mm on the hair — an anime contour at portrait distance that
        // disappears naturally in the wide shot instead of outlining every polygon.
        private static readonly Color OutlineColor = new Color(0.020f, 0.014f, 0.028f, 1f);
        private const float BodyOutlineScale = 0.004f;
        private const float HairOutlineScale = 0.006f;

        // Material names are not a reliable classification key: this Tda VRM ships them as
        // "0".."17", so the name lookup below never found a face or a hair material and every
        // slot received the cloth ramp with its outline left off — the avatar rendered exactly
        // as imported. The base texture name is what the artist named: body00 / face_Mikuv4x /
        // hair_Mikuv4x / body02_MikuAp. Tinted materials on the face atlas are the iris layers
        // (Miku's teal eyes); they must never get a shading ramp or they band into stripes.
        private enum SurfaceKind
        {
            Cloth,
            Hair,
            Face
        }

        public static void Apply(IEnumerable<Material> materials)
        {
            if (materials == null) return;
            foreach (Material material in materials) ApplyTo(material);
        }

        private static void ApplyTo(Material material)
        {
            if (material == null || material.shader == null) return;
            if (!string.Equals(material.shader.name, AirRoomVrmMaterialGenerator.MToonShaderName,
                    System.StringComparison.Ordinal)) return;

            bool unlitFallback = ConvertLegacyUnlit(material);
            // Only the broken legacy import is rebuilt through alpha-test. An avatar the
            // author actually set up as MToon may use real transparency (lens, veil), and
            // rewriting that to cutout would break an intentional look to fix depth sorting
            // that only the legacy import got wrong.
            if (unlitFallback) ConvertToCutout(material);
            SurfaceKind kind = Classify(material);
            switch (kind)
            {
                case SurfaceKind.Hair:
                    ApplyCelRamp(material, true, unlitFallback);
                    ApplyRim(material);
                    ApplyOutline(material, HairOutlineScale);
                    break;
                case SurfaceKind.Face:
                    ApplyFaceRamp(material, unlitFallback);
                    // The room key is cyan-blue; a small warm bias on the face keeps skin
                    // reading as skin instead of pale blue under it, without touching the eyes'
                    // painted colour much. Authored MToon keeps its own tint.
                    if (unlitFallback)
                        material.SetColor("_Color", new Color(1f, 0.92f, 0.86f, 1f));
                    // No rim and no outline on skin: a Fresnel band across the cheek reads as
                    // dirt, and the hair mesh already supplies the head silhouette.
                    break;
                case SurfaceKind.Cloth:
                    ApplyCelRamp(material, false, unlitFallback);
                    ApplyRim(material);
                    ApplyOutline(material, BodyOutlineScale);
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
        /// that state, so the caller can replace its meaningless unlit shade values.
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

        /// <summary>
        /// Moves a legacy-unlit material out of the transparent queue and into alpha-test.
        ///
        /// VRM/UnlitTransparentZWrite declared every slot BLEND. That puts the whole character
        /// after the opaque pass, so it is absent from URP's camera depth texture: the bokeh
        /// depth of field focuses on the wall behind the face and smears the avatar, and SSAO
        /// has no character depth to occlude against. Alpha-test keeps the authored cutouts
        /// (lashes, hair tips) while writing depth; with MSAA, alpha-to-coverage smooths those
        /// edges. Opaque geometry is also what makes the character sort correctly against
        /// itself.
        /// </summary>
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
            // Prefer the base texture name: it survives importers that rename the material.
            Texture main = material.GetTexture("_MainTex");
            string key = main != null && !string.IsNullOrEmpty(main.name)
                ? main.name
                : material.name ?? string.Empty;

            if (Contains(key, "hair")) return SurfaceKind.Hair;
            if (Contains(key, "face")) return SurfaceKind.Face;
            return SurfaceKind.Cloth;
        }

        /// <summary>
        /// Gives the authored "unlit" materials a two-tone ramp. A material counts as unlit when
        /// its shade colour is white (shade == lit) or its ramp is fully open (toony 1, shift -1).
        /// Authored toon ramps are kept: the model's own look wins wherever it exists.
        /// </summary>
        private static void ApplyCelRamp(Material material, bool hair, bool force)
        {
            float toony = material.GetFloat("_ShadeToony");
            float shift = material.GetFloat("_ShadeShift");
            Color shade = material.GetColor("_ShadeColor");
            bool whiteShade = shade.r > 0.9f && shade.g > 0.9f && shade.b > 0.9f;
            bool openRamp = toony > 0.92f && shift < -0.9f;
            // Legacy unlit materials carry a black shade colour and toony 1; those values mean
            // "no shading", not an authored ramp, so they must be replaced rather than kept.
            if (!force && !whiteShade && !openRamp) return;

            material.SetColor("_ShadeColor", hair ? HairShadeTint : ClothShadeTint);
            // A readable cel terminator. MToon's ramp input is exactly N.L after the shift, so
            // a 0.32 shift puts the shadow edge about 71 degrees from the light; toony 0.85
            // finishes the transition over the next five degrees. The old values kept almost
            // the entire camera-facing body lit, so the avatar carried no shadow shape.
            material.SetFloat("_ShadeToony", 0.85f);
            material.SetFloat("_ShadeShift", hair ? 0.30f : 0.32f);
        }

        /// <summary>
        /// Face skin only: a wide, soft ramp. Toony 0.95 spreads the terminator over roughly ten
        /// degrees so it reads as a cheek shadow rather than a cut-out, and the late shift keeps
        /// the front of the face lit under the room's side lighting. Decals (mouth, lashes,
        /// brows) and eyes are not touched — they are pure texture and would band badly.
        /// </summary>
        private static void ApplyFaceRamp(Material material, bool force)
        {
            float toony = material.GetFloat("_ShadeToony");
            float shift = material.GetFloat("_ShadeShift");
            Color shade = material.GetColor("_ShadeColor");
            bool whiteShade = shade.r > 0.9f && shade.g > 0.9f && shade.b > 0.9f;
            bool openRamp = toony > 0.92f && shift < -0.9f;
            if (!force && !whiteShade && !openRamp) return; // an authored face ramp wins

            material.SetColor("_ShadeColor", FaceShadeTint);
            // Wide and soft: a cheek shadow, never a cut-out mask. A late shift keeps the front
            // of the face fully lit and pushes the terminator onto the far cheek only; at 0.32
            // the shade crept across the eye sockets and read as discoloured skin.
            material.SetFloat("_ShadeToony", 0.95f);
            material.SetFloat("_ShadeShift", 0.44f);
        }

        private static void ApplyRim(Material material)
        {
            Color authored = material.GetColor("_RimColor");
            if (authored.maxColorComponent > 0.01f) return; // the model already has a rim
            material.SetColor("_RimColor", RimColor);
            material.SetFloat("_RimFresnelPower", RimPower);
            material.SetFloat("_RimLift", RimLift);
            material.SetFloat("_RimLightingMix", 0f);
        }

        /// <summary>
        /// Keeps the authored outline mode but makes the contour readable and dark plum instead
        /// of pure black. Keyword writes matter: the material float alone does not compile the
        /// world-width pass, and a mode-1 material without the keyword draws no outline at all.
        /// Hair cards usually ship without an outline; a hairline contour is what separates
        /// anime hair from a smooth blob at portrait distance, and the cutout alpha still clips
        /// the expanded pass so strand tips keep their shape.
        /// </summary>
        private static void ApplyOutline(Material material, float scale)
        {
            // These materials ship with the outline pass off, so both the float and the keyword
            // must be written; a float alone never compiles the world-width variant and draws
            // no contour at all.
            material.SetFloat("_OutlineWidthMode", 1f);
            material.SetFloat("_OutlineWidth", 0.5f);
            material.SetFloat("_OutlineWidthScale", scale);
            material.SetColor("_OutlineColor", OutlineColor);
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

        private static bool Contains(string name, string token)
        {
            return name.IndexOf(token, System.StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }
}
