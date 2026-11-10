using System;
using System.Collections.Generic;
using System.Globalization;

namespace AIRoom.Core
{
    /// <summary>
    /// Checks a scene document (docs/spec/scene-composition.md section 6). Returns every problem at once;
    /// errors block export, warnings need author confirmation. Never throws on malformed input.
    /// </summary>
    public static class SceneValidator
    {
        private const int MaxNonAmbientLights = 32;
        private static readonly HashSet<string> LightTypes = new HashSet<string>(StringComparer.Ordinal)
        {
            SceneLightTypes.Ambient,
            SceneLightTypes.Directional,
            SceneLightTypes.Point,
            SceneLightTypes.Spot
        };

        public static List<SceneIssue> Validate(SceneDefinition scene, RoomDefinition room = null,
            IReadOnlyCollection<string> availableAssets = null)
        {
            var issues = new List<SceneIssue>();
            if (scene == null)
            {
                Error(issues, SceneIssueCodes.SchemaUnsupported, null, "场景为空");
                return issues;
            }

            if (!string.Equals(scene.Schema, SceneSchemas.Scene, StringComparison.Ordinal))
                Error(issues, SceneIssueCodes.SchemaUnsupported, null, "不支持的场景 schema: " + scene.Schema);

            ValidateEnvironment(scene.Environment, availableAssets, issues);
            ValidateLook(scene.Look, issues);
            ValidateGrade(scene.Grade, issues);
            var instances = ValidateInstances(scene, availableAssets, issues);
            ValidateLights(scene, issues);
            if (room != null) ValidateReferences(room, instances, issues);

            issues.Sort((left, right) =>
            {
                int compare = string.CompareOrdinal(left.Code, right.Code);
                if (compare != 0) return compare;
                compare = string.CompareOrdinal(left.Path, right.Path);
                if (compare != 0) return compare;
                return string.CompareOrdinal(left.Message, right.Message);
            });
            return issues;
        }

        // ---- environment ----------------------------------------------------

        private static void ValidateEnvironment(SceneEnvironment environment,
            IReadOnlyCollection<string> availableAssets, List<SceneIssue> issues)
        {
            if (environment == null) return;

            if (environment.AmbientColor != null && !IsColor(environment.AmbientColor))
                Error(issues, SceneIssueCodes.EnvironmentInvalid, "environment.ambient_color", "颜色必须是 #RRGGBB");
            if (environment.AmbientIntensity.HasValue && !IsNonNegative(environment.AmbientIntensity.Value))
                Error(issues, SceneIssueCodes.EnvironmentInvalid, "environment.ambient_intensity", "强度必须是非负有限数");
            if (!string.IsNullOrEmpty(environment.Sky))
            {
                if (!ScenePaths.IsSafeImage(environment.Sky))
                    Error(issues, SceneIssueCodes.EnvironmentInvalid, "environment.sky", "sky 必须是包内图片路径");
                else if (availableAssets != null && !ContainsAsset(availableAssets, environment.Sky))
                    Error(issues, SceneIssueCodes.AssetMissing, "environment.sky", "sky 不在包内: " + environment.Sky);
            }
            if (environment.Fog != null)
            {
                if (environment.Fog.Color != null && !IsColor(environment.Fog.Color))
                    Error(issues, SceneIssueCodes.EnvironmentInvalid, "environment.fog.color", "颜色必须是 #RRGGBB");
                if (environment.Fog.Density.HasValue
                    && (!IsFinite(environment.Fog.Density.Value) || environment.Fog.Density.Value < 0f || environment.Fog.Density.Value > 1f))
                    Error(issues, SceneIssueCodes.EnvironmentInvalid, "environment.fog.density", "雾密度必须在 [0, 1]");
            }
            if (environment.Exposure.HasValue
                && (!IsFinite(environment.Exposure.Value) || environment.Exposure.Value < 0.1f || environment.Exposure.Value > 8f))
                Error(issues, SceneIssueCodes.EnvironmentInvalid, "environment.exposure", "曝光必须在 [0.1, 8]");
        }

        // ---- look -----------------------------------------------------------

        private static void ValidateLook(SceneLook look, List<SceneIssue> issues)
        {
            if (look == null) return;

            CheckColor(issues, SceneIssueCodes.LookInvalid, "look.shadow_color", look.ShadowColor);
            CheckColor(issues, SceneIssueCodes.LookInvalid, "look.rim_color", look.RimColor);
            CheckColor(issues, SceneIssueCodes.LookInvalid, "look.spec_color", look.SpecColor);
            CheckColor(issues, SceneIssueCodes.LookInvalid, "look.outline_color", look.OutlineColor);
            CheckColor(issues, SceneIssueCodes.LookInvalid, "look.ambient_color", look.AmbientColor);

            CheckUnit(issues, SceneIssueCodes.LookInvalid, "look.shadow_threshold", look.ShadowThreshold);
            CheckUnit(issues, SceneIssueCodes.LookInvalid, "look.spec_threshold", look.SpecThreshold);
            // Outlines are metres (R-LOOK-5); 5 cm is the authored maximum, not 1 m.
            CheckRange(issues, SceneIssueCodes.LookInvalid, "look.outline_width", look.OutlineWidth, 0f, 0.05f);

            CheckRange(issues, SceneIssueCodes.LookInvalid, "look.shadow_softness", look.ShadowSoftness, 0.001f, 0.5f);
            CheckRange(issues, SceneIssueCodes.LookInvalid, "look.spec_softness", look.SpecSoftness, 0.001f, 0.2f);
            CheckRange(issues, SceneIssueCodes.LookInvalid, "look.rim_power", look.RimPower, 0.5f, 16f);
            CheckRange(issues, SceneIssueCodes.LookInvalid, "look.spec_power", look.SpecPower, 1f, 256f);

            CheckNonNegative(issues, SceneIssueCodes.LookInvalid, "look.rim_intensity", look.RimIntensity);
            CheckNonNegative(issues, SceneIssueCodes.LookInvalid, "look.spec_intensity", look.SpecIntensity);
            CheckNonNegative(issues, SceneIssueCodes.LookInvalid, "look.ambient_intensity", look.AmbientIntensity);
        }

        /// <summary>
        /// The grade is untrusted package data like everything else. Ranges are the URP volume
        /// ranges: anything outside them is a validation error, not a silently clamped value, so
        /// an author never exports a scene whose look differs from what they previewed.
        /// </summary>
        private static void ValidateGrade(SceneGrade grade, List<SceneIssue> issues)
        {
            if (grade == null) return;
            const string code = SceneIssueCodes.GradeInvalid;

            ScenePostGrade post = grade.Post;
            if (post != null)
            {
                CheckRange(issues, code, "grade.post.bloom_intensity", post.BloomIntensity, 0f, 4f);
                CheckRange(issues, code, "grade.post.bloom_threshold", post.BloomThreshold, 0f, 2f);
                CheckUnit(issues, code, "grade.post.bloom_scatter", post.BloomScatter);
                CheckRange(issues, code, "grade.post.black_lift", post.BlackLift, 0f, 0.2f);
                CheckColor(issues, code, "grade.post.split_shadow_color", post.SplitShadowColor);
                CheckColor(issues, code, "grade.post.split_highlight_color", post.SplitHighlightColor);
                CheckRange(issues, code, "grade.post.split_balance", post.SplitBalance, -100f, 100f);
                CheckRange(issues, code, "grade.post.white_temperature", post.WhiteTemperature, -100f, 100f);
                CheckRange(issues, code, "grade.post.white_tint", post.WhiteTint, -100f, 100f);
                CheckRange(issues, code, "grade.post.contrast", post.Contrast, -100f, 100f);
                CheckRange(issues, code, "grade.post.saturation", post.Saturation, -100f, 100f);
                CheckColor(issues, code, "grade.post.color_filter", post.ColorFilter);
                CheckUnit(issues, code, "grade.post.vignette_intensity", post.VignetteIntensity);
                CheckRange(issues, code, "grade.post.vignette_smoothness", post.VignetteSmoothness, 0.01f, 1f);
                CheckColor(issues, code, "grade.post.vignette_color", post.VignetteColor);
                CheckUnit(issues, code, "grade.post.grain_intensity", post.GrainIntensity);
                CheckUnit(issues, code, "grade.post.grain_response", post.GrainResponse);
                CheckUnit(issues, code, "grade.post.chromatic_aberration", post.ChromaticAberration);
                CheckUnit(issues, code, "grade.post.lens_distortion", post.LensDistortion);
                CheckRange(issues, code, "grade.post.dof_aperture", post.DofAperture, 1f, 32f);
                CheckRange(issues, code, "grade.post.dof_focal_length", post.DofFocalLength, 10f, 300f);
            }

            SceneCharacterGrade character = grade.Character;
            if (character != null)
            {
                CheckColor(issues, code, "grade.character.shade_cloth_color", character.ShadeClothColor);
                CheckColor(issues, code, "grade.character.shade_hair_color", character.ShadeHairColor);
                CheckColor(issues, code, "grade.character.shade_face_color", character.ShadeFaceColor);
                CheckColor(issues, code, "grade.character.face_tint", character.FaceTint);
                CheckUnit(issues, code, "grade.character.shade_toony", character.ShadeToony);
                CheckRange(issues, code, "grade.character.shade_shift", character.ShadeShift, -1f, 1f);
                CheckUnit(issues, code, "grade.character.face_toony", character.FaceToony);
                CheckRange(issues, code, "grade.character.face_shift", character.FaceShift, -1f, 1f);
                CheckColor(issues, code, "grade.character.rim_color", character.RimColor);
                CheckRange(issues, code, "grade.character.rim_power", character.RimPower, 0.5f, 16f);
                CheckUnit(issues, code, "grade.character.rim_lift", character.RimLift);
                CheckColor(issues, code, "grade.character.outline_color", character.OutlineColor);
                CheckRange(issues, code, "grade.character.outline_body_scale", character.OutlineBodyScale, 0f, 0.05f);
                CheckRange(issues, code, "grade.character.outline_hair_scale", character.OutlineHairScale, 0f, 0.05f);
            }
        }

        private static void CheckColor(List<SceneIssue> issues, string code, string path, string value)
        {
            if (value != null && !IsColor(value))
                Error(issues, code, path, "颜色必须是 #RRGGBB");
        }

        private static void CheckUnit(List<SceneIssue> issues, string code, string path, float? value)
        {
            if (value.HasValue && !IsUnit(value.Value))
                Error(issues, code, path, "值必须在 [0, 1]");
        }

        private static void CheckRange(List<SceneIssue> issues, string code, string path, float? value, float min, float max)
        {
            if (value.HasValue && (!IsFinite(value.Value) || value.Value < min || value.Value > max))
                Error(issues, code, path,
                    "值必须在 [" + min.ToString(CultureInfo.InvariantCulture) + ", " +
                    max.ToString(CultureInfo.InvariantCulture) + "]");
        }

        private static void CheckNonNegative(List<SceneIssue> issues, string code, string path, float? value)
        {
            if (value.HasValue && !IsNonNegative(value.Value))
                Error(issues, code, path, "值必须是非负有限数");
        }

        // ---- instances ------------------------------------------------------

        private static Dictionary<string, SceneInstance> ValidateInstances(SceneDefinition scene,
            IReadOnlyCollection<string> availableAssets, List<SceneIssue> issues)
        {
            var byId = new Dictionary<string, SceneInstance>(StringComparer.Ordinal);
            foreach (var instance in scene.Instances ?? new List<SceneInstance>())
            {
                if (instance == null)
                {
                    Error(issues, SceneIssueCodes.IdInvalid, null, "场景中存在空实例");
                    continue;
                }

                if (!SceneIds.IsValid(instance.Id))
                {
                    Error(issues, SceneIssueCodes.IdInvalid, instance.Id, "实例 id 只能包含字母、数字、_、-");
                }
                else if (byId.ContainsKey(instance.Id))
                {
                    Error(issues, SceneIssueCodes.DuplicateId, instance.Id, "实例 id 重复");
                }
                else
                {
                    byId.Add(instance.Id, instance);
                }

                if (!ScenePaths.IsSafeModel(instance.Asset))
                {
                    Error(issues, SceneIssueCodes.AssetInvalid, instance.Id, "asset 必须是包内 .glb/.gltf 路径");
                }
                else if (availableAssets != null && !ContainsAsset(availableAssets, instance.Asset))
                {
                    Error(issues, SceneIssueCodes.AssetMissing, instance.Id, "asset 不在包内: " + instance.Asset);
                }

                if (!IsVector(instance.Pos, false))
                    Error(issues, SceneIssueCodes.TransformInvalid, instance.Id, "pos 必须是三个有限数");
                if (!IsVector(instance.RotEulerDeg, false))
                    Error(issues, SceneIssueCodes.TransformInvalid, instance.Id, "rot_euler_deg 必须是三个有限数");
                if (!IsVector(instance.Scale, true))
                    Error(issues, SceneIssueCodes.TransformInvalid, instance.Id, "scale 的每个轴必须是大于 0 的有限数");

                if (!SceneInstanceRoles.IsValid(instance.Role))
                    Error(issues, SceneIssueCodes.RoleInvalid, instance.Id,
                        "role 只能是 room_shell、floor 或留空");

                ValidateMaterials(instance, issues);
            }

            foreach (var instance in byId.Values)
            {
                if (string.IsNullOrEmpty(instance.Parent)) continue;
                if (!byId.ContainsKey(instance.Parent))
                {
                    Error(issues, SceneIssueCodes.ParentMissing, instance.Id, "父实例不存在: " + instance.Parent);
                }
                else if (HasCycle(byId, instance.Id))
                {
                    Error(issues, SceneIssueCodes.ParentCycle, instance.Id, "parent 链形成环");
                }
            }

            return byId;
        }

        private static void ValidateMaterials(SceneInstance instance, List<SceneIssue> issues)
        {
            int index = 0;
            foreach (var material in instance.MaterialOverrides ?? new List<MaterialOverrideDef>())
            {
                string path = instance.Id + ".material_overrides[" + index.ToString(CultureInfo.InvariantCulture) + "]";
                index++;
                if (material == null)
                {
                    Error(issues, SceneIssueCodes.MaterialInvalid, path, "材质覆盖为空");
                    continue;
                }
                if (string.IsNullOrEmpty(material.Node))
                    Error(issues, SceneIssueCodes.MaterialInvalid, path, "node 不能为空");
                if (material.BaseColor != null && !IsColor(material.BaseColor))
                    Error(issues, SceneIssueCodes.MaterialInvalid, path, "base_color 必须是 #RRGGBB");
                if (material.EmissiveColor != null && !IsColor(material.EmissiveColor))
                    Error(issues, SceneIssueCodes.MaterialInvalid, path, "emissive_color 必须是 #RRGGBB");
                if (material.EmissiveIntensity.HasValue && !IsNonNegative(material.EmissiveIntensity.Value))
                    Error(issues, SceneIssueCodes.MaterialInvalid, path, "emissive_intensity 必须是非负有限数");
                if (material.Roughness.HasValue && !IsUnit(material.Roughness.Value))
                    Error(issues, SceneIssueCodes.MaterialInvalid, path, "roughness 必须在 [0, 1]");
                if (material.Metallic.HasValue && !IsUnit(material.Metallic.Value))
                    Error(issues, SceneIssueCodes.MaterialInvalid, path, "metallic 必须在 [0, 1]");
            }
        }

        private static bool HasCycle(Dictionary<string, SceneInstance> byId, string start)
        {
            var visited = new HashSet<string>(StringComparer.Ordinal);
            string current = start;
            while (!string.IsNullOrEmpty(current))
            {
                if (!visited.Add(current)) return true;
                SceneInstance next;
                if (!byId.TryGetValue(current, out next)) return false;
                current = next.Parent;
            }
            return false;
        }

        // ---- lights ---------------------------------------------------------

        private static void ValidateLights(SceneDefinition scene, List<SceneIssue> issues)
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            int ambient = 0;
            int nonAmbient = 0;

            foreach (var light in scene.Lights ?? new List<SceneLight>())
            {
                if (light == null)
                {
                    Error(issues, SceneIssueCodes.LightInvalid, null, "场景中存在空灯光");
                    continue;
                }

                if (!SceneIds.IsValid(light.Id))
                    Error(issues, SceneIssueCodes.IdInvalid, light.Id, "灯光 id 只能包含字母、数字、_、-");
                else if (!ids.Add(light.Id))
                    Error(issues, SceneIssueCodes.DuplicateId, light.Id, "灯光 id 重复");

                if (string.IsNullOrEmpty(light.Type) || !LightTypes.Contains(light.Type))
                {
                    Error(issues, SceneIssueCodes.LightInvalid, light.Id, "未知灯光类型: " + light.Type);
                    continue;
                }

                if (!IsColor(light.ColorSrgb))
                    Error(issues, SceneIssueCodes.LightInvalid, light.Id, "color_srgb 必须是 #RRGGBB");
                if (!light.Intensity.HasValue || !IsNonNegative(light.Intensity.Value))
                    Error(issues, SceneIssueCodes.LightInvalid, light.Id, "intensity 必须是非负有限数");

                if (string.Equals(light.Type, SceneLightTypes.Ambient, StringComparison.Ordinal))
                {
                    ambient++;
                    if (ambient > 1)
                        Error(issues, SceneIssueCodes.AmbientDuplicate, light.Id, "ambient 灯最多一盏");
                    continue;
                }

                nonAmbient++;
                if (!IsVector(light.Pos, false))
                    Error(issues, SceneIssueCodes.LightInvalid, light.Id, "pos 必须是三个有限数");

                bool directional = string.Equals(light.Type, SceneLightTypes.Directional, StringComparison.Ordinal);
                bool spot = string.Equals(light.Type, SceneLightTypes.Spot, StringComparison.Ordinal);
                if ((directional || spot) && !IsVector(light.RotEulerDeg, false) && !IsVector(light.LookAt, false))
                    Error(issues, SceneIssueCodes.LightInvalid, light.Id, "必须有 rot_euler_deg 或 look_at");

                if (light.RangeM.HasValue && !IsPositive(light.RangeM.Value))
                    Error(issues, SceneIssueCodes.LightInvalid, light.Id, "range_m 必须是大于 0 的有限数");
                else if (!directional && !light.RangeM.HasValue)
                    Error(issues, SceneIssueCodes.LightInvalid, light.Id, "range_m 必填");

                if (spot && (!light.SpotAngleDeg.HasValue || !IsFinite(light.SpotAngleDeg.Value)
                    || light.SpotAngleDeg.Value < 1f || light.SpotAngleDeg.Value > 179f))
                    Error(issues, SceneIssueCodes.LightInvalid, light.Id, "spot_angle_deg 必须在 [1, 179]");
            }

            if (nonAmbient > MaxNonAmbientLights)
                Error(issues, SceneIssueCodes.TooManyLights, null,
                    "非环境灯最多 " + MaxNonAmbientLights.ToString(CultureInfo.InvariantCulture) + " 盏，实际 " +
                    nonAmbient.ToString(CultureInfo.InvariantCulture));
        }

        // ---- semantic references -------------------------------------------

        private static void ValidateReferences(RoomDefinition room, Dictionary<string, SceneInstance> instances,
            List<SceneIssue> issues)
        {
            foreach (var obj in room.Objects ?? new List<ObjectDef>())
            {
                if (obj == null || string.IsNullOrEmpty(obj.Node)) continue;
                SceneInstance instance;
                if (!instances.TryGetValue(obj.Node, out instance))
                {
                    Error(issues, SceneIssueCodes.MissingSceneInstance, obj.Id, "object.node 引用的实例不存在: " + obj.Node);
                }
                else if (!instance.Visible)
                {
                    Warning(issues, SceneIssueCodes.HiddenInstanceReferenced, obj.Id,
                        "object 引用了隐藏实例: " + obj.Node);
                }
            }

            foreach (var camera in room.Cameras ?? new List<CameraDef>())
            {
                if (camera == null || string.IsNullOrEmpty(camera.Node)) continue;
                SceneInstance instance;
                if (!instances.TryGetValue(camera.Node, out instance))
                {
                    Error(issues, SceneIssueCodes.MissingSceneInstance, camera.Id,
                        "camera.node 引用的实例不存在: " + camera.Node);
                }
                else if (!instance.Visible)
                {
                    Warning(issues, SceneIssueCodes.HiddenInstanceReferenced, camera.Id,
                        "camera 引用了隐藏实例: " + camera.Node);
                }
            }

            // Cue target references are added by WP-18, when cues enter the room model.
        }

        // ---- primitives -----------------------------------------------------

        private static bool ContainsAsset(IReadOnlyCollection<string> assets, string path)
        {
            foreach (var asset in assets)
                if (string.Equals(asset, path, StringComparison.Ordinal)) return true;
            return false;
        }

        private static bool IsColor(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length != 7 || value[0] != '#') return false;
            for (int i = 1; i < value.Length; i++)
            {
                char c = value[i];
                bool hex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                if (!hex) return false;
            }
            return true;
        }

        private static bool IsVector(float[] values, bool strictlyPositive)
        {
            if (values == null || values.Length != 3) return false;
            foreach (var value in values)
            {
                if (!IsFinite(value)) return false;
                if (strictlyPositive && value <= 0f) return false;
            }
            return true;
        }

        private static bool IsFinite(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }

        private static bool IsNonNegative(float value)
        {
            return IsFinite(value) && value >= 0f;
        }

        private static bool IsPositive(float value)
        {
            return IsFinite(value) && value > 0f;
        }

        private static bool IsUnit(float value)
        {
            return IsFinite(value) && value >= 0f && value <= 1f;
        }

        private static void Error(List<SceneIssue> issues, string code, string path, string message)
        {
            issues.Add(new SceneIssue { Code = code, Path = path, Message = message, Severity = SceneIssueSeverity.Error });
        }

        private static void Warning(List<SceneIssue> issues, string code, string path, string message)
        {
            issues.Add(new SceneIssue { Code = code, Path = path, Message = message, Severity = SceneIssueSeverity.Warning });
        }
    }
}
