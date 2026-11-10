using System;
using System.Collections.Generic;
using AIRoom.Core;

namespace AIRoom.Editing.Commands
{
    /// <summary>Everything a scene command may read. The document builds one per execute/revert.</summary>
    public sealed class SceneContext
    {
        public SceneContext(SceneDefinition scene, RoomDefinition room, IReadOnlyCollection<string> availableAssets)
        {
            Scene = scene ?? throw new ArgumentNullException(nameof(scene));
            Room = room;
            AvailableAssets = availableAssets;
        }

        public SceneDefinition Scene { get; }
        public RoomDefinition Room { get; }
        /// <summary>Null means "do not check asset existence" (headless editing without a project folder).</summary>
        public IReadOnlyCollection<string> AvailableAssets { get; }

        public bool AssetExists(string path)
        {
            if (AvailableAssets == null) return true;
            foreach (var asset in AvailableAssets)
                if (string.Equals(asset, path, StringComparison.Ordinal)) return true;
            return false;
        }
    }

    /// <summary>
    /// One reversible scene edit. Apply must throw <see cref="EditException"/> before modifying anything when its
    /// preconditions are not met. Revert must restore exactly the state before Apply, including list positions.
    /// </summary>
    public interface ISceneCommand
    {
        string Name { get; }
        void Apply(SceneContext context);
        void Revert(SceneContext context);
    }

    internal static class SceneEditUtil
    {
        public static int IndexOfInstance(List<SceneInstance> instances, string id)
        {
            if (instances == null) return -1;
            for (int i = 0; i < instances.Count; i++)
                if (instances[i] != null && string.Equals(instances[i].Id, id, StringComparison.Ordinal)) return i;
            return -1;
        }

        public static SceneInstance FindInstance(SceneContext context, string id)
        {
            int index = IndexOfInstance(context.Scene.Instances, id);
            if (index < 0) throw new EditException("unknown_target", "找不到场景实例: " + id);
            return context.Scene.Instances[index];
        }

        public static int IndexOfLight(List<SceneLight> lights, string id)
        {
            if (lights == null) return -1;
            for (int i = 0; i < lights.Count; i++)
                if (lights[i] != null && string.Equals(lights[i].Id, id, StringComparison.Ordinal)) return i;
            return -1;
        }

        public static SceneLight FindLight(SceneContext context, string id)
        {
            int index = IndexOfLight(context.Scene.Lights, id);
            if (index < 0) throw new EditException("unknown_target", "找不到灯光: " + id);
            return context.Scene.Lights[index];
        }

        public static void ValidateTransform(float[] pos, float[] rotEulerDeg, float[] scale)
        {
            if (!IsVector(pos)) throw new EditException("invalid_argument", "pos 必须是三个有限数");
            if (!IsVector(rotEulerDeg)) throw new EditException("invalid_argument", "rot_euler_deg 必须是三个有限数");
            if (!IsVector(scale)) throw new EditException("invalid_argument", "scale 必须是三个有限数");
            foreach (var value in scale)
                if (value <= 0f) throw new EditException("invalid_argument", "scale 的每个轴必须大于 0");
        }

        public static void ValidateInstance(SceneInstance instance)
        {
            if (instance == null || !SceneIds.IsValid(instance.Id))
                throw new EditException("invalid_argument", "实例必须带有合法 id");
            if (!ScenePaths.IsSafeModel(instance.Asset))
                throw new EditException("invalid_argument", "asset 必须是包内 .glb/.gltf 路径");
            ValidateTransform(instance.Pos, instance.RotEulerDeg, instance.Scale);
            foreach (var material in instance.MaterialOverrides ?? new List<MaterialOverrideDef>())
                ValidateMaterial(material);
        }

        public static void ValidateMaterial(MaterialOverrideDef material)
        {
            if (material == null) throw new EditException("invalid_argument", "材质覆盖不能为空");
            if (string.IsNullOrEmpty(material.Node)) throw new EditException("invalid_argument", "材质覆盖必须指定 node");
            if (material.BaseColor != null && !IsColor(material.BaseColor))
                throw new EditException("invalid_argument", "base_color 必须是 #RRGGBB");
            if (material.EmissiveColor != null && !IsColor(material.EmissiveColor))
                throw new EditException("invalid_argument", "emissive_color 必须是 #RRGGBB");
            if (material.EmissiveIntensity.HasValue && !IsNonNegative(material.EmissiveIntensity.Value))
                throw new EditException("invalid_argument", "emissive_intensity 必须是非负有限数");
            if (material.Roughness.HasValue && !IsUnit(material.Roughness.Value))
                throw new EditException("invalid_argument", "roughness 必须在 [0, 1]");
            if (material.Metallic.HasValue && !IsUnit(material.Metallic.Value))
                throw new EditException("invalid_argument", "metallic 必须在 [0, 1]");
        }

        public static void ValidateLight(SceneLight light)
        {
            if (light == null || !SceneIds.IsValid(light.Id))
                throw new EditException("invalid_argument", "灯光必须带有合法 id");
            if (string.IsNullOrEmpty(light.Type)) throw new EditException("invalid_argument", "灯光必须有 type");
            if (light.Type != SceneLightTypes.Ambient && light.Type != SceneLightTypes.Directional
                && light.Type != SceneLightTypes.Point && light.Type != SceneLightTypes.Spot)
                throw new EditException("invalid_argument", "未知灯光类型: " + light.Type);
            if (!IsColor(light.ColorSrgb)) throw new EditException("invalid_argument", "color_srgb 必须是 #RRGGBB");
            if (!light.Intensity.HasValue || !IsNonNegative(light.Intensity.Value))
                throw new EditException("invalid_argument", "intensity 必须是非负有限数");

            if (light.Type == SceneLightTypes.Ambient) return;

            if (!IsVector(light.Pos)) throw new EditException("invalid_argument", "非环境灯必须有 pos");
            bool directional = light.Type == SceneLightTypes.Directional;
            bool spot = light.Type == SceneLightTypes.Spot;
            if ((directional || spot) && !IsVector(light.RotEulerDeg) && !IsVector(light.LookAt))
                throw new EditException("invalid_argument", "必须有 rot_euler_deg 或 look_at");
            if (light.RangeM.HasValue)
            {
                if (!IsFinite(light.RangeM.Value) || light.RangeM.Value <= 0f)
                    throw new EditException("invalid_argument", "range_m 必须大于 0");
            }
            else if (!directional)
            {
                throw new EditException("invalid_argument", "range_m 必填");
            }

            if (spot && (!light.SpotAngleDeg.HasValue || !IsFinite(light.SpotAngleDeg.Value)
                || light.SpotAngleDeg.Value < 1f || light.SpotAngleDeg.Value > 179f))
                throw new EditException("invalid_argument", "spot_angle_deg 必须在 [1, 179]");
        }

        public static void ValidateEnvironment(SceneEnvironment environment)
        {
            if (environment == null) throw new EditException("invalid_argument", "环境不能为空");
            if (environment.AmbientColor != null && !IsColor(environment.AmbientColor))
                throw new EditException("invalid_argument", "ambient_color 必须是 #RRGGBB");
            if (environment.AmbientIntensity.HasValue && !IsNonNegative(environment.AmbientIntensity.Value))
                throw new EditException("invalid_argument", "ambient_intensity 必须是非负有限数");
            if (!string.IsNullOrEmpty(environment.Sky) && !ScenePaths.IsSafeImage(environment.Sky))
                throw new EditException("invalid_argument", "sky 必须是包内图片路径");
            if (environment.Fog != null)
            {
                if (environment.Fog.Color != null && !IsColor(environment.Fog.Color))
                    throw new EditException("invalid_argument", "fog.color 必须是 #RRGGBB");
                if (environment.Fog.Density.HasValue
                    && (!IsFinite(environment.Fog.Density.Value) || environment.Fog.Density.Value < 0f
                        || environment.Fog.Density.Value > 1f))
                    throw new EditException("invalid_argument", "fog.density 必须在 [0, 1]");
            }
            if (environment.Exposure.HasValue
                && (!IsFinite(environment.Exposure.Value) || environment.Exposure.Value < 0.1f
                    || environment.Exposure.Value > 8f))
                throw new EditException("invalid_argument", "exposure 必须在 [0.1, 8]");
        }

        public static bool IsVector(float[] values)
        {
            if (values == null || values.Length != 3) return false;
            foreach (var value in values)
                if (!IsFinite(value)) return false;
            return true;
        }

        public static bool IsFinite(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }

        public static bool IsColor(string value)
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

        public static bool IsNonNegative(float value)
        {
            return IsFinite(value) && value >= 0f;
        }

        public static bool IsUnit(float value)
        {
            return IsFinite(value) && value >= 0f && value <= 1f;
        }
    }

    public sealed class AddInstance : ISceneCommand
    {
        private readonly SceneInstance _instance;
        private bool _wasNull;
        private int _index;

        public AddInstance(SceneInstance instance) { _instance = instance; }

        public string Name => "Add instance";

        public void Apply(SceneContext context)
        {
            SceneEditUtil.ValidateInstance(_instance);
            var instances = context.Scene.Instances;
            if (SceneEditUtil.IndexOfInstance(instances, _instance.Id) >= 0)
                throw new EditException("duplicate_id", "实例 id 已存在: " + _instance.Id);
            if (!string.IsNullOrEmpty(_instance.Parent))
            {
                if (SceneEditUtil.IndexOfInstance(instances, _instance.Parent) < 0)
                    throw new EditException("unknown_target", "父实例不存在: " + _instance.Parent);
                if (string.Equals(_instance.Parent, _instance.Id, StringComparison.Ordinal))
                    throw new EditException("parent_cycle", "实例不能以自己为父实例");
            }
            if (!context.AssetExists(_instance.Asset))
                throw new EditException("asset_missing", "asset 不在包内: " + _instance.Asset);

            _wasNull = instances == null;
            if (_wasNull)
            {
                instances = new List<SceneInstance>();
                context.Scene.Instances = instances;
            }
            _index = instances.Count;
            instances.Add(SceneCloner.Instance(_instance));
        }

        public void Revert(SceneContext context)
        {
            var instances = context.Scene.Instances;
            instances.RemoveAt(_index);
            if (_wasNull && instances.Count == 0) context.Scene.Instances = null;
        }
    }

    public sealed class RemoveInstance : ISceneCommand
    {
        private readonly string _id;
        private SceneInstance _removed;
        private int _index;

        public RemoveInstance(string id) { _id = id; }

        public string Name => "Remove instance";

        public void Apply(SceneContext context)
        {
            var instances = context.Scene.Instances;
            _index = SceneEditUtil.IndexOfInstance(instances, _id);
            if (_index < 0) throw new EditException("unknown_target", "找不到场景实例: " + _id);

            foreach (var instance in instances)
                if (instance != null && string.Equals(instance.Parent, _id, StringComparison.Ordinal))
                    throw new EditException("referenced", "实例 " + instance.Id + " 以它为父实例");

            if (context.Room != null)
            {
                foreach (var obj in context.Room.Objects ?? new List<ObjectDef>())
                    if (obj != null && string.Equals(obj.Node, _id, StringComparison.Ordinal))
                        throw new EditException("referenced", "物件 " + obj.Id + " 引用该实例");
                foreach (var camera in context.Room.Cameras ?? new List<CameraDef>())
                    if (camera != null && string.Equals(camera.Node, _id, StringComparison.Ordinal))
                        throw new EditException("referenced", "机位 " + camera.Id + " 引用该实例");
            }

            _removed = instances[_index];
            instances.RemoveAt(_index);
        }

        public void Revert(SceneContext context)
        {
            var instances = context.Scene.Instances;
            if (instances == null)
            {
                instances = new List<SceneInstance>();
                context.Scene.Instances = instances;
            }
            instances.Insert(_index, _removed);
        }
    }

    public sealed class SetTransform : ISceneCommand
    {
        private readonly string _id;
        private readonly float[] _pos;
        private readonly float[] _rotEulerDeg;
        private readonly float[] _scale;
        private float[] _oldPos;
        private float[] _oldRotEulerDeg;
        private float[] _oldScale;

        public SetTransform(string id, float[] pos, float[] rotEulerDeg, float[] scale)
        {
            _id = id;
            _pos = pos;
            _rotEulerDeg = rotEulerDeg;
            _scale = scale;
        }

        public string Name => "Set transform";

        public void Apply(SceneContext context)
        {
            var instance = SceneEditUtil.FindInstance(context, _id);
            SceneEditUtil.ValidateTransform(_pos, _rotEulerDeg, _scale);

            _oldPos = instance.Pos;
            _oldRotEulerDeg = instance.RotEulerDeg;
            _oldScale = instance.Scale;
            instance.Pos = (float[])_pos.Clone();
            instance.RotEulerDeg = (float[])_rotEulerDeg.Clone();
            instance.Scale = (float[])_scale.Clone();
        }

        public void Revert(SceneContext context)
        {
            var instance = SceneEditUtil.FindInstance(context, _id);
            instance.Pos = _oldPos;
            instance.RotEulerDeg = _oldRotEulerDeg;
            instance.Scale = _oldScale;
        }
    }

    public sealed class SetVisible : ISceneCommand
    {
        private readonly string _id;
        private readonly bool _visible;
        private bool _previous;

        public SetVisible(string id, bool visible)
        {
            _id = id;
            _visible = visible;
        }

        public string Name => "Set visible";

        public void Apply(SceneContext context)
        {
            var instance = SceneEditUtil.FindInstance(context, _id);
            _previous = instance.Visible;
            instance.Visible = _visible;
        }

        public void Revert(SceneContext context)
        {
            SceneEditUtil.FindInstance(context, _id).Visible = _previous;
        }
    }

    /// <summary>
    /// Marks a placed model with a semantic role (room_shell, floor) or clears it. Roles are author
    /// intent only: nothing is generated for the room and no role is required.
    /// </summary>
    public sealed class SetInstanceRole : ISceneCommand
    {
        private readonly string _id;
        private readonly string _role;
        private string _previous;

        public SetInstanceRole(string id, string role)
        {
            _id = id;
            _role = string.IsNullOrEmpty(role) ? null : role;
        }

        public string Name => "Set instance role";

        public void Apply(SceneContext context)
        {
            if (!SceneInstanceRoles.IsValid(_role))
                throw new EditException("invalid_argument", "role 只能是 room_shell、floor 或留空");
            var instance = SceneEditUtil.FindInstance(context, _id);
            _previous = instance.Role;
            instance.Role = _role;
        }

        public void Revert(SceneContext context)
        {
            SceneEditUtil.FindInstance(context, _id).Role = _previous;
        }
    }

    /// <summary>
    /// Binds a room object to a scene instance (v0.2 semantics: object.node is an instance id). An empty node
    /// unbinds. The command never guesses a binding; callers pass the instance the author chose.
    /// </summary>
    public sealed class SetObjectNode : ISceneCommand
    {
        private readonly string _objectId;
        private readonly string _nodeId;
        private string _oldNode;

        public SetObjectNode(string objectId, string nodeId)
        {
            _objectId = objectId;
            _nodeId = nodeId;
        }

        public string Name => "Bind object node";

        public void Apply(SceneContext context)
        {
            var obj = FindObject(context);
            if (!string.IsNullOrEmpty(_nodeId) && SceneEditUtil.IndexOfInstance(context.Scene.Instances, _nodeId) < 0)
                throw new EditException("unknown_target", "场景实例不存在: " + _nodeId);

            _oldNode = obj.Node;
            obj.Node = string.IsNullOrEmpty(_nodeId) ? null : _nodeId;
        }

        public void Revert(SceneContext context)
        {
            FindObject(context).Node = _oldNode;
        }

        private ObjectDef FindObject(SceneContext context)
        {
            if (context.Room == null) throw new EditException("invalid_argument", "房间为空");
            foreach (var obj in context.Room.Objects ?? new List<ObjectDef>())
                if (obj != null && string.Equals(obj.Id, _objectId, StringComparison.Ordinal)) return obj;
            throw new EditException("unknown_target", "找不到物件: " + _objectId);
        }
    }

    public sealed class Reparent : ISceneCommand
    {
        private readonly string _id;
        private readonly string _parentId;
        private string _oldParent;

        public Reparent(string id, string parentId) { _id = id; _parentId = parentId; }

        public string Name => "Reparent instance";

        public void Apply(SceneContext context)
        {
            var instance = SceneEditUtil.FindInstance(context, _id);
            if (!string.IsNullOrEmpty(_parentId))
            {
                if (string.Equals(_parentId, _id, StringComparison.Ordinal))
                    throw new EditException("parent_cycle", "实例不能以自己为父实例");
                if (SceneEditUtil.IndexOfInstance(context.Scene.Instances, _parentId) < 0)
                    throw new EditException("unknown_target", "父实例不存在: " + _parentId);

                var visited = new HashSet<string>(StringComparer.Ordinal);
                string current = _parentId;
                while (!string.IsNullOrEmpty(current))
                {
                    if (string.Equals(current, _id, StringComparison.Ordinal))
                        throw new EditException("parent_cycle", "parent 链形成环");
                    if (!visited.Add(current)) break;
                    int index = SceneEditUtil.IndexOfInstance(context.Scene.Instances, current);
                    if (index < 0) break;
                    current = context.Scene.Instances[index].Parent;
                }
            }

            _oldParent = instance.Parent;
            instance.Parent = _parentId;
        }

        public void Revert(SceneContext context)
        {
            SceneEditUtil.FindInstance(context, _id).Parent = _oldParent;
        }
    }

    public sealed class SetMaterialOverride : ISceneCommand
    {
        private readonly string _id;
        private readonly List<MaterialOverrideDef> _overrides;
        private List<MaterialOverrideDef> _old;

        public SetMaterialOverride(string id, List<MaterialOverrideDef> overrides)
        {
            _id = id;
            _overrides = overrides;
        }

        public string Name => "Set material overrides";

        public void Apply(SceneContext context)
        {
            var instance = SceneEditUtil.FindInstance(context, _id);
            foreach (var material in _overrides ?? new List<MaterialOverrideDef>())
                SceneEditUtil.ValidateMaterial(material);

            _old = instance.MaterialOverrides;
            instance.MaterialOverrides = SceneCloner.Materials(_overrides);
        }

        public void Revert(SceneContext context)
        {
            SceneEditUtil.FindInstance(context, _id).MaterialOverrides = _old;
        }
    }

    public sealed class AddLight : ISceneCommand
    {
        private readonly SceneLight _light;
        private bool _wasNull;
        private int _index;

        public AddLight(SceneLight light) { _light = light; }

        public string Name => "Add light";

        public void Apply(SceneContext context)
        {
            SceneEditUtil.ValidateLight(_light);
            var lights = context.Scene.Lights;
            if (SceneEditUtil.IndexOfLight(lights, _light.Id) >= 0)
                throw new EditException("duplicate_id", "灯光 id 已存在: " + _light.Id);

            int ambient = 0;
            int nonAmbient = 0;
            foreach (var light in lights ?? new List<SceneLight>())
            {
                if (light == null) continue;
                if (light.Type == SceneLightTypes.Ambient) ambient++;
                else nonAmbient++;
            }
            if (_light.Type == SceneLightTypes.Ambient && ambient > 0)
                throw new EditException("ambient_duplicate", "ambient 灯最多一盏");
            if (_light.Type != SceneLightTypes.Ambient && nonAmbient >= 32)
                throw new EditException("too_many_lights", "非环境灯最多 32 盏");

            _wasNull = lights == null;
            if (_wasNull)
            {
                lights = new List<SceneLight>();
                context.Scene.Lights = lights;
            }
            _index = lights.Count;
            lights.Add(SceneCloner.Light(_light));
        }

        public void Revert(SceneContext context)
        {
            var lights = context.Scene.Lights;
            lights.RemoveAt(_index);
            if (_wasNull && lights.Count == 0) context.Scene.Lights = null;
        }
    }

    public sealed class SetLight : ISceneCommand
    {
        private readonly SceneLight _light;
        private SceneLight _old;
        private int _index;

        public SetLight(SceneLight light) { _light = light; }

        public string Name => "Set light";

        public void Apply(SceneContext context)
        {
            SceneEditUtil.ValidateLight(_light);
            _index = SceneEditUtil.IndexOfLight(context.Scene.Lights, _light.Id);
            if (_index < 0) throw new EditException("unknown_target", "找不到灯光: " + _light.Id);

            int ambient = 0;
            int nonAmbient = 0;
            var lights = context.Scene.Lights;
            for (int i = 0; i < lights.Count; i++)
            {
                if (i == _index || lights[i] == null) continue;
                if (lights[i].Type == SceneLightTypes.Ambient) ambient++;
                else nonAmbient++;
            }
            if (_light.Type == SceneLightTypes.Ambient && ambient > 0)
                throw new EditException("ambient_duplicate", "ambient 灯最多一盏");
            if (_light.Type != SceneLightTypes.Ambient && nonAmbient >= 32)
                throw new EditException("too_many_lights", "非环境灯最多 32 盏");

            _old = lights[_index];
            lights[_index] = SceneCloner.Light(_light);
        }

        public void Revert(SceneContext context)
        {
            context.Scene.Lights[_index] = _old;
        }
    }

    public sealed class RemoveLight : ISceneCommand
    {
        private readonly string _id;
        private SceneLight _removed;
        private int _index;

        public RemoveLight(string id) { _id = id; }

        public string Name => "Remove light";

        public void Apply(SceneContext context)
        {
            _index = SceneEditUtil.IndexOfLight(context.Scene.Lights, _id);
            if (_index < 0) throw new EditException("unknown_target", "找不到灯光: " + _id);
            _removed = context.Scene.Lights[_index];
            context.Scene.Lights.RemoveAt(_index);
        }

        public void Revert(SceneContext context)
        {
            var lights = context.Scene.Lights;
            if (lights == null)
            {
                lights = new List<SceneLight>();
                context.Scene.Lights = lights;
            }
            lights.Insert(_index, _removed);
        }
    }

    public sealed class SetEnvironment : ISceneCommand
    {
        private readonly SceneEnvironment _environment;
        private SceneEnvironment _old;

        public SetEnvironment(SceneEnvironment environment) { _environment = environment; }

        public string Name => "Set environment";

        public void Apply(SceneContext context)
        {
            SceneEditUtil.ValidateEnvironment(_environment);
            _old = context.Scene.Environment;
            context.Scene.Environment = SceneCloner.Environment(_environment);
        }

        public void Revert(SceneContext context)
        {
            context.Scene.Environment = _old;
        }
    }
}
