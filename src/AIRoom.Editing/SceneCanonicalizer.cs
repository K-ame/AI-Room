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
