using System.Collections.Generic;
using AIRoom.Core;

namespace AIRoom.Editing
{
    /// <summary>Hand-written deep copy (the editing library has no serializer by design).</summary>
    internal static class SceneCloner
    {
        public static SceneDefinition Scene(SceneDefinition scene)
        {
            if (scene == null) return null;
            return new SceneDefinition
            {
                Schema = scene.Schema,
                Environment = Environment(scene.Environment),
                Look = Look(scene.Look),
                Grade = Grade(scene.Grade),
                Instances = List(scene.Instances, Instance),
                Lights = List(scene.Lights, Light)
            };
        }

        internal static SceneLook Look(SceneLook look)
        {
            if (look == null) return null;
            return new SceneLook
            {
                ShadowColor = look.ShadowColor,
                ShadowThreshold = look.ShadowThreshold,
                ShadowSoftness = look.ShadowSoftness,
                RimColor = look.RimColor,
                RimPower = look.RimPower,
                RimIntensity = look.RimIntensity,
                SpecColor = look.SpecColor,
                SpecIntensity = look.SpecIntensity,
                SpecThreshold = look.SpecThreshold,
                SpecSoftness = look.SpecSoftness,
                SpecPower = look.SpecPower,
                OutlineColor = look.OutlineColor,
                OutlineWidth = look.OutlineWidth,
                AmbientColor = look.AmbientColor,
                AmbientIntensity = look.AmbientIntensity
            };
        }

        internal static SceneGrade Grade(SceneGrade grade)
        {
            if (grade == null) return null;
            return new SceneGrade
            {
                Post = Post(grade.Post),
                Character = Character(grade.Character)
            };
        }

        private static ScenePostGrade Post(ScenePostGrade post)
        {
            if (post == null) return null;
            return new ScenePostGrade
            {
                BloomIntensity = post.BloomIntensity,
                BloomThreshold = post.BloomThreshold,
                BloomScatter = post.BloomScatter,
                BlackLift = post.BlackLift,
                SplitShadowColor = post.SplitShadowColor,
                SplitHighlightColor = post.SplitHighlightColor,
                SplitBalance = post.SplitBalance,
                WhiteTemperature = post.WhiteTemperature,
                WhiteTint = post.WhiteTint,
                Contrast = post.Contrast,
                Saturation = post.Saturation,
                ColorFilter = post.ColorFilter,
                VignetteIntensity = post.VignetteIntensity,
                VignetteSmoothness = post.VignetteSmoothness,
                VignetteColor = post.VignetteColor,
                GrainIntensity = post.GrainIntensity,
                GrainResponse = post.GrainResponse,
                ChromaticAberration = post.ChromaticAberration,
                LensDistortion = post.LensDistortion,
                DofAperture = post.DofAperture,
                DofFocalLength = post.DofFocalLength
            };
        }

        private static SceneCharacterGrade Character(SceneCharacterGrade character)
        {
            if (character == null) return null;
            return new SceneCharacterGrade
            {
                ShadeClothColor = character.ShadeClothColor,
                ShadeHairColor = character.ShadeHairColor,
                ShadeFaceColor = character.ShadeFaceColor,
                FaceTint = character.FaceTint,
                ShadeToony = character.ShadeToony,
                ShadeShift = character.ShadeShift,
                FaceToony = character.FaceToony,
                FaceShift = character.FaceShift,
                ReceiveShadows = character.ReceiveShadows,
                RimColor = character.RimColor,
                RimPower = character.RimPower,
                RimLift = character.RimLift,
                OutlineColor = character.OutlineColor,
                OutlineBodyScale = character.OutlineBodyScale,
                OutlineHairScale = character.OutlineHairScale
            };
        }

        internal static SceneEnvironment Environment(SceneEnvironment environment)
        {
            if (environment == null) return null;
            return new SceneEnvironment
            {
                AmbientColor = environment.AmbientColor,
                AmbientIntensity = environment.AmbientIntensity,
                Sky = environment.Sky,
                Fog = Fog(environment.Fog),
                Exposure = environment.Exposure
            };
        }

        private static SceneFog Fog(SceneFog fog)
        {
            if (fog == null) return null;
            return new SceneFog { Color = fog.Color, Density = fog.Density };
        }

        internal static SceneInstance Instance(SceneInstance instance)
        {
            if (instance == null) return null;
            return new SceneInstance
            {
                Id = instance.Id,
                Asset = instance.Asset,
                Node = instance.Node,
                Parent = instance.Parent,
                Pos = Floats(instance.Pos),
                RotEulerDeg = Floats(instance.RotEulerDeg),
                Scale = Floats(instance.Scale),
                Visible = instance.Visible,
                Role = instance.Role,
                MaterialOverrides = List(instance.MaterialOverrides, Material)
            };
        }

        internal static MaterialOverrideDef Material(MaterialOverrideDef material)
        {
            if (material == null) return null;
            return new MaterialOverrideDef
            {
                Node = material.Node,
                BaseColor = material.BaseColor,
                EmissiveColor = material.EmissiveColor,
                EmissiveIntensity = material.EmissiveIntensity,
                Roughness = material.Roughness,
                Metallic = material.Metallic
            };
        }

        internal static SceneLight Light(SceneLight light)
        {
            if (light == null) return null;
            return new SceneLight
            {
                Id = light.Id,
                Type = light.Type,
                Pos = Floats(light.Pos),
                RotEulerDeg = Floats(light.RotEulerDeg),
                LookAt = Floats(light.LookAt),
                ColorSrgb = light.ColorSrgb,
                Intensity = light.Intensity,
                RangeM = light.RangeM,
                SpotAngleDeg = light.SpotAngleDeg,
                Shadows = light.Shadows
            };
        }

        internal static List<MaterialOverrideDef> Materials(List<MaterialOverrideDef> source)
        {
            return List(source, Material);
        }

        internal static List<SceneInstance> Instances(List<SceneInstance> source)
        {
            return List(source, Instance);
        }

        internal static List<SceneLight> Lights(List<SceneLight> source)
        {
            return List(source, Light);
        }

        internal static float[] Floats(float[] source)
        {
            return source == null ? null : (float[])source.Clone();
        }

        private static List<T> List<T>(List<T> source, System.Func<T, T> copy)
        {
            if (source == null) return null;
            var result = new List<T>(source.Count);
            foreach (var item in source) result.Add(item == null ? default(T) : copy(item));
            return result;
        }
    }
}
