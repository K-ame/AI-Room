using System;
using System.Collections.Generic;
using AIRoom.Core;

namespace AIRoom.Editing
{
    /// <summary>
    /// Deep-copies a scene into canonical form: instances and lights sorted by id, floats rounded to six decimal
    /// places (scene-composition.md section 5). Equal content therefore serializes to identical bytes.
    /// </summary>
    public static class SceneCanonicalizer
    {
        public static SceneDefinition Normalize(SceneDefinition scene)
        {
            var copy = SceneCloner.Scene(scene);
            if (copy == null) return null;

            copy.Instances?.Sort(CompareInstances);
            copy.Lights?.Sort(CompareLights);
            RoundScene(copy);
            return copy;
        }

        /// <summary>True when both scenes are field-for-field identical after normalization.</summary>
        public static bool AreEqual(SceneDefinition a, SceneDefinition b)
        {
            var left = Normalize(a);
            var right = Normalize(b);
            if (ReferenceEquals(left, right)) return true;
            if (left == null || right == null) return false;

            if (left.Schema != right.Schema || !EqEnvironment(left.Environment, right.Environment)) return false;
            if (!EqLook(left.Look, right.Look)) return false;
            if (!EqGrade(left.Grade, right.Grade)) return false;
            if (!EqList(left.Instances, right.Instances, EqInstance)) return false;
            return EqList(left.Lights, right.Lights, EqLight);
        }

        // ---- ordering -------------------------------------------------------

        private static int CompareInstances(SceneInstance left, SceneInstance right)
        {
            if (ReferenceEquals(left, right)) return 0;
            if (left == null) return -1;
            if (right == null) return 1;
            return string.CompareOrdinal(left.Id, right.Id);
        }

        private static int CompareLights(SceneLight left, SceneLight right)
        {
            if (ReferenceEquals(left, right)) return 0;
            if (left == null) return -1;
            if (right == null) return 1;
            return string.CompareOrdinal(left.Id, right.Id);
        }

        // ---- rounding -------------------------------------------------------

        private static void RoundScene(SceneDefinition scene)
        {
            if (scene.Environment != null)
            {
                scene.Environment.AmbientIntensity = Round(scene.Environment.AmbientIntensity);
                if (scene.Environment.Fog != null)
                    scene.Environment.Fog.Density = Round(scene.Environment.Fog.Density);
                scene.Environment.Exposure = Round(scene.Environment.Exposure);
            }

            if (scene.Look != null)
            {
                scene.Look.ShadowThreshold = Round(scene.Look.ShadowThreshold);
                scene.Look.ShadowSoftness = Round(scene.Look.ShadowSoftness);
                scene.Look.RimPower = Round(scene.Look.RimPower);
                scene.Look.RimIntensity = Round(scene.Look.RimIntensity);
                scene.Look.SpecIntensity = Round(scene.Look.SpecIntensity);
                scene.Look.SpecThreshold = Round(scene.Look.SpecThreshold);
                scene.Look.SpecSoftness = Round(scene.Look.SpecSoftness);
                scene.Look.SpecPower = Round(scene.Look.SpecPower);
                scene.Look.OutlineWidth = Round(scene.Look.OutlineWidth);
                scene.Look.AmbientIntensity = Round(scene.Look.AmbientIntensity);
            }

            if (scene.Grade != null)
            {
                ScenePostGrade post = scene.Grade.Post;
                if (post != null)
                {
                    post.BloomIntensity = Round(post.BloomIntensity);
                    post.BloomThreshold = Round(post.BloomThreshold);
                    post.BloomScatter = Round(post.BloomScatter);
                    post.BlackLift = Round(post.BlackLift);
                    post.SplitBalance = Round(post.SplitBalance);
                    post.WhiteTemperature = Round(post.WhiteTemperature);
                    post.WhiteTint = Round(post.WhiteTint);
                    post.Contrast = Round(post.Contrast);
                    post.Saturation = Round(post.Saturation);
                    post.VignetteIntensity = Round(post.VignetteIntensity);
                    post.VignetteSmoothness = Round(post.VignetteSmoothness);
                    post.GrainIntensity = Round(post.GrainIntensity);
                    post.GrainResponse = Round(post.GrainResponse);
                    post.ChromaticAberration = Round(post.ChromaticAberration);
                    post.LensDistortion = Round(post.LensDistortion);
                    post.DofAperture = Round(post.DofAperture);
                    post.DofFocalLength = Round(post.DofFocalLength);
                }
                SceneCharacterGrade character = scene.Grade.Character;
                if (character != null)
                {
                    character.ShadeToony = Round(character.ShadeToony);
                    character.ShadeShift = Round(character.ShadeShift);
                    character.FaceToony = Round(character.FaceToony);
                    character.FaceShift = Round(character.FaceShift);
                    character.RimPower = Round(character.RimPower);
                    character.RimLift = Round(character.RimLift);
                    character.OutlineBodyScale = Round(character.OutlineBodyScale);
                    character.OutlineHairScale = Round(character.OutlineHairScale);
                }
            }

            foreach (var instance in scene.Instances ?? new List<SceneInstance>())
            {
                if (instance == null) continue;
                instance.Pos = Round(instance.Pos);
                instance.RotEulerDeg = Round(instance.RotEulerDeg);
                instance.Scale = Round(instance.Scale);
                foreach (var material in instance.MaterialOverrides ?? new List<MaterialOverrideDef>())
                {
                    if (material == null) continue;
                    material.EmissiveIntensity = Round(material.EmissiveIntensity);
                    material.Roughness = Round(material.Roughness);
                    material.Metallic = Round(material.Metallic);
                }
            }

            foreach (var light in scene.Lights ?? new List<SceneLight>())
            {
                if (light == null) continue;
                light.Pos = Round(light.Pos);
                light.RotEulerDeg = Round(light.RotEulerDeg);
                light.LookAt = Round(light.LookAt);
                light.Intensity = Round(light.Intensity);
                light.RangeM = Round(light.RangeM);
                light.SpotAngleDeg = Round(light.SpotAngleDeg);
            }
        }

        private static float? Round(float? value)
        {
            return value.HasValue ? Round(value.Value) : (float?)null;
        }

        private static float[] Round(float[] values)
        {
            if (values == null) return null;
            var result = new float[values.Length];
            for (int i = 0; i < values.Length; i++) result[i] = Round(values[i]);
            return result;
        }

        private static float Round(float value)
        {
            if (float.IsNaN(value) || float.IsInfinity(value)) return value;
            double rounded = Math.Round(value, 6, MidpointRounding.AwayFromZero);
            if (rounded == 0d) return 0f; // normalize negative zero
            return (float)rounded;
        }

        // ---- equality -------------------------------------------------------

        private static bool EqEnvironment(SceneEnvironment a, SceneEnvironment b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            return a.AmbientColor == b.AmbientColor
                && Nullable.Equals(a.AmbientIntensity, b.AmbientIntensity)
                && a.Sky == b.Sky
                && EqFog(a.Fog, b.Fog)
                && Nullable.Equals(a.Exposure, b.Exposure);
        }

        private static bool EqFog(SceneFog a, SceneFog b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            return a.Color == b.Color && Nullable.Equals(a.Density, b.Density);
        }

        private static bool EqLook(SceneLook a, SceneLook b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            return a.ShadowColor == b.ShadowColor
                && Nullable.Equals(a.ShadowThreshold, b.ShadowThreshold)
                && Nullable.Equals(a.ShadowSoftness, b.ShadowSoftness)
                && a.RimColor == b.RimColor
                && Nullable.Equals(a.RimPower, b.RimPower)
                && Nullable.Equals(a.RimIntensity, b.RimIntensity)
                && a.SpecColor == b.SpecColor
                && Nullable.Equals(a.SpecIntensity, b.SpecIntensity)
                && Nullable.Equals(a.SpecThreshold, b.SpecThreshold)
                && Nullable.Equals(a.SpecSoftness, b.SpecSoftness)
                && Nullable.Equals(a.SpecPower, b.SpecPower)
                && a.OutlineColor == b.OutlineColor
                && Nullable.Equals(a.OutlineWidth, b.OutlineWidth)
                && a.AmbientColor == b.AmbientColor
                && Nullable.Equals(a.AmbientIntensity, b.AmbientIntensity);
        }

        private static bool EqGrade(SceneGrade a, SceneGrade b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            return EqPost(a.Post, b.Post) && EqCharacter(a.Character, b.Character);
        }

        private static bool EqPost(ScenePostGrade a, ScenePostGrade b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            return Nullable.Equals(a.BloomIntensity, b.BloomIntensity)
                && Nullable.Equals(a.BloomThreshold, b.BloomThreshold)
                && Nullable.Equals(a.BloomScatter, b.BloomScatter)
                && Nullable.Equals(a.BlackLift, b.BlackLift)
                && a.SplitShadowColor == b.SplitShadowColor
                && a.SplitHighlightColor == b.SplitHighlightColor
                && Nullable.Equals(a.SplitBalance, b.SplitBalance)
                && Nullable.Equals(a.WhiteTemperature, b.WhiteTemperature)
                && Nullable.Equals(a.WhiteTint, b.WhiteTint)
                && Nullable.Equals(a.Contrast, b.Contrast)
                && Nullable.Equals(a.Saturation, b.Saturation)
                && a.ColorFilter == b.ColorFilter
                && Nullable.Equals(a.VignetteIntensity, b.VignetteIntensity)
                && Nullable.Equals(a.VignetteSmoothness, b.VignetteSmoothness)
                && a.VignetteColor == b.VignetteColor
                && Nullable.Equals(a.GrainIntensity, b.GrainIntensity)
                && Nullable.Equals(a.GrainResponse, b.GrainResponse)
                && Nullable.Equals(a.ChromaticAberration, b.ChromaticAberration)
                && Nullable.Equals(a.LensDistortion, b.LensDistortion)
                && Nullable.Equals(a.DofAperture, b.DofAperture)
                && Nullable.Equals(a.DofFocalLength, b.DofFocalLength);
        }

        private static bool EqCharacter(SceneCharacterGrade a, SceneCharacterGrade b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            return a.ShadeClothColor == b.ShadeClothColor
                && a.ShadeHairColor == b.ShadeHairColor
                && a.ShadeFaceColor == b.ShadeFaceColor
                && a.FaceTint == b.FaceTint
                && Nullable.Equals(a.ShadeToony, b.ShadeToony)
                && Nullable.Equals(a.ShadeShift, b.ShadeShift)
                && Nullable.Equals(a.FaceToony, b.FaceToony)
                && Nullable.Equals(a.FaceShift, b.FaceShift)
                && Nullable.Equals(a.ReceiveShadows, b.ReceiveShadows)
                && a.RimColor == b.RimColor
                && Nullable.Equals(a.RimPower, b.RimPower)
                && Nullable.Equals(a.RimLift, b.RimLift)
                && a.OutlineColor == b.OutlineColor
                && Nullable.Equals(a.OutlineBodyScale, b.OutlineBodyScale)
                && Nullable.Equals(a.OutlineHairScale, b.OutlineHairScale);
        }

        private static bool EqInstance(SceneInstance a, SceneInstance b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            return a.Id == b.Id
                && a.Asset == b.Asset
                && a.Node == b.Node
                && a.Parent == b.Parent
                && EqFloats(a.Pos, b.Pos)
                && EqFloats(a.RotEulerDeg, b.RotEulerDeg)
                && EqFloats(a.Scale, b.Scale)
                && a.Visible == b.Visible
                && a.Role == b.Role
                && EqList(a.MaterialOverrides, b.MaterialOverrides, EqMaterial);
        }

        private static bool EqMaterial(MaterialOverrideDef a, MaterialOverrideDef b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            return a.Node == b.Node
                && a.BaseColor == b.BaseColor
                && a.EmissiveColor == b.EmissiveColor
                && Nullable.Equals(a.EmissiveIntensity, b.EmissiveIntensity)
                && Nullable.Equals(a.Roughness, b.Roughness)
                && Nullable.Equals(a.Metallic, b.Metallic);
        }

        private static bool EqLight(SceneLight a, SceneLight b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            return a.Id == b.Id
                && a.Type == b.Type
                && EqFloats(a.Pos, b.Pos)
                && EqFloats(a.RotEulerDeg, b.RotEulerDeg)
                && EqFloats(a.LookAt, b.LookAt)
                && a.ColorSrgb == b.ColorSrgb
                && Nullable.Equals(a.Intensity, b.Intensity)
                && Nullable.Equals(a.RangeM, b.RangeM)
                && Nullable.Equals(a.SpotAngleDeg, b.SpotAngleDeg)
                && a.Shadows == b.Shadows;
        }

        private static bool EqFloats(float[] a, float[] b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
                if (a[i] != b[i]) return false;
            return true;
        }

        private static bool EqList<T>(List<T> a, List<T> b, Func<T, T, bool> equal)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
                if (!equal(a[i], b[i])) return false;
            return true;
        }
    }
}
