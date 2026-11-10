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
    /// texture, so painted detail survives. Eyes and face decals stay untouched; face skin gets
    /// a much softer ramp than cloth because a hard terminator across a face reads as dirt,
    /// while no ramp at all leaves the near-white skin texture a flat mask in close-ups.
    /// </summary>
    internal static class CharacterLook
    {
        // Linear-space tints: the shade side is the authored texture multiplied by these, so they
        // read as a cool night bounce on cream cloth rather than a flat colour fill.
        private static readonly Color ClothShadeTint = new Color(0.58f, 0.49f, 0.69f, 1f);
        private static readonly Color HairShadeTint = new Color(0.66f, 0.57f, 0.76f, 1f);
        // Face skin keeps most of its authored warmth: this reads as a rosy shadow under the
        // jaw and the far cheek, not as a grey terminator down the middle of the face.
        private static readonly Color FaceShadeTint = new Color(0.88f, 0.74f, 0.76f, 1f);

        // A stylised rim: MToon's rim is Fresnel-driven and added on top, independent of the
        // scene lights (RimLightingMix 0) so the silhouette keeps its warm edge in a dark room.
        private static readonly Color RimColor = new Color(0.62f, 0.30f, 0.36f, 1f);
        private const float RimPower = 5.5f;
        private const float RimLift = 0.06f;

        // The authored world-width outline is hardcoded to 0.01 x _OutlineWidth in MToon; lifting
        // the scale turns the hairline into a readable anime contour at portrait distance.
        private static readonly Color OutlineColor = new Color(0.020f, 0.014f, 0.028f, 1f);
        private const float OutlineWidthScale = 0.03f;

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

            string name = material.name ?? string.Empty;
            bool eye = Contains(name, "Eye");
            bool face = Contains(name, "Face") || eye;
            bool hair = Contains(name, "Hair");

            if (!face) ApplyCelRamp(material, hair);
            else if (!eye && Contains(name, "Skin")) ApplyFaceRamp(material);
            if (!face) ApplyRim(material);
            ApplyOutline(material, face, hair);
            ApplyAlphaToCoverage(material);
        }

        /// <summary>
        /// Gives the authored "unlit" materials a two-tone ramp. A material counts as unlit when
        /// its shade colour is white (shade == lit) or its ramp is fully open (toony 1, shift -1).
        /// Authored toon ramps are kept: the model's own look wins wherever it exists.
        /// </summary>
        private static void ApplyCelRamp(Material material, bool hair)
        {
            float toony = material.GetFloat("_ShadeToony");
            float shift = material.GetFloat("_ShadeShift");
            Color shade = material.GetColor("_ShadeColor");
            bool whiteShade = shade.r > 0.9f && shade.g > 0.9f && shade.b > 0.9f;
            bool openRamp = toony > 0.92f && shift < -0.9f;
            if (!whiteShade && !openRamp) return;

            material.SetColor("_ShadeColor", hair ? HairShadeTint : ClothShadeTint);
            material.SetFloat("_ShadeToony", 0.88f);
            // Hair keeps a slightly earlier terminator so the painted gradient does not fight it.
            material.SetFloat("_ShadeShift", hair ? 0.12f : 0.30f);
        }

        /// <summary>
        /// Face skin only: a wide, soft ramp. Toony 0.92 spreads the terminator over roughly ten
        /// degrees so it reads as a cheek shadow rather than a cut-out, and the late shift keeps
        /// the front of the face lit under the room's side lighting. Decals (mouth, lashes,
        /// brows) and eyes are not touched — they are pure texture and would band badly.
        /// </summary>
        private static void ApplyFaceRamp(Material material)
        {
            float toony = material.GetFloat("_ShadeToony");
            float shift = material.GetFloat("_ShadeShift");
            Color shade = material.GetColor("_ShadeColor");
            bool whiteShade = shade.r > 0.9f && shade.g > 0.9f && shade.b > 0.9f;
            bool openRamp = toony > 0.92f && shift < -0.9f;
            if (!whiteShade && !openRamp) return; // an authored face ramp wins

            material.SetColor("_ShadeColor", FaceShadeTint);
            material.SetFloat("_ShadeToony", 0.92f);
            material.SetFloat("_ShadeShift", 0.22f);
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
        private static void ApplyOutline(Material material, bool face, bool hair)
        {
            float mode = material.GetFloat("_OutlineWidthMode");
            if (mode < 0.5f)
            {
                if (!hair) return; // authored "none" on body/cloth stays none
                material.SetFloat("_OutlineWidthMode", 1f);
                material.SetFloat("_OutlineWidth", 0.05f);
            }
            material.SetColor("_OutlineColor", OutlineColor);
            material.SetFloat("_OutlineWidthScale", OutlineWidthScale);
            // Faces usually ship a thinner contour than the body; keep their authored weight.
            if (face) material.SetFloat("_OutlineWidthScale", OutlineWidthScale * 0.7f);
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
