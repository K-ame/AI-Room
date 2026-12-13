using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using AIRoom.Core;
using AIRoom.Editing.Authoring;

namespace AIRoom.Workbench;

/// <summary>Small index by default. Expand one operation using the actual serializer's field names.</summary>
public static class EditorCatalog
{
    private static readonly JsonSerializerOptions Wire = new(LiveEditor.Json)
        { TypeInfoResolver = new DefaultJsonTypeInfoResolver() };

    public static object Describe(string op = null)
    {
        var entries = AuthoringCatalog.Describe();
        if (op == null) return new { Schema = AuthoringPlan.SchemaId, Operations = entries };
        var entry = entries.SingleOrDefault(e => e.Op == op)
            ?? throw new ArgumentException("Unknown operation. Query the catalog without op for the full list.");
        string[] optional = op switch
        {
            "set_object_zone" => ["zone_id"], "set_object_node" => ["node_id"],
            "remove_camera" => ["camera_id"], "reparent" => ["parent_id"],
            "add_audio" or "update_audio" => ["ambient", "effect"],
            _ => []
        };

        var fields = Wire.GetTypeInfo(typeof(AuthoringOperation)).Properties;
        var properties = new JsonObject { ["op"] = new JsonObject { ["const"] = op } };
        foreach (var name in entry.Required.Concat(optional))
            properties[name] = Shape(fields.Single(f => f.Name == name).PropertyType);
        var schema = new JsonObject
        {
            ["type"] = "object", ["properties"] = properties, ["additionalProperties"] = false,
            ["required"] = JsonSerializer.SerializeToNode(entry.Required.Prepend("op"))
        };
        if (op is "add_audio" or "update_audio") schema["oneOf"] = JsonNode.Parse(
            """[{"required":["ambient"]},{"required":["effect"]}]""");
        if (op == "set_instance_role") properties["role"]["enum"] = Values(SceneInstanceRoles.All.Append(""));
        if (op == "set_camera_role") properties["role"]["enum"] = Values(CameraRoles.All.Append(""));
        if (op == "rename_id") properties["kind"]["enum"] = Values(["zone", "object"]);

        string hint = op switch
        {
            "add_instance" or "add_object_with_instance" =>
                "Use a project-relative asset. instance.node selects a glTF subtree. object.node refers to instance.id. Use asset to discover model paths.",
            "set_affordance" or "add_object" =>
                "An affordance anchor is a local anchor id or object_id/anchor_id. A seated drink requires fill containing half and empty and sets.fill = empty.",
            "set_start" => "For seated rehearsal use start.anchor = object_id/anchor_id with pose sit and a matching sit affordance.",
            "set_camera" => "Pair pos and look_at. The vertical fov_deg is 10 to 120. Set only one primary camera.",
            "set_transform" => "Local position in metres. Apply Y, X, Z rotations in degrees. Scale components must be positive.",
            "add_anchor" or "set_anchor" => "Anchor pos is in world metres. Facing takes either an object id or an absolute yaw in degrees.",
            "set_material_override" => "Target a node or material by name. Use sRGB #RRGGBB for colors.",
            _ => null
        };
        return new { Schema = AuthoringPlan.SchemaId, entry.Op, entry.Description, Hint = hint, InputSchema = schema };
    }

    private static JsonNode Values(IEnumerable<string> values) => JsonSerializer.SerializeToNode(values.ToArray());

    private static JsonObject Shape(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type == typeof(string)) return new JsonObject { ["type"] = "string" };
        if (type == typeof(bool)) return new JsonObject { ["type"] = "boolean" };
        if (type.IsPrimitive) return new JsonObject
        {
            ["type"] = type == typeof(double) || type == typeof(float) ? "number" : "integer"
        };
        if (type.IsArray || type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>))
        {
            var element = type.IsArray ? type.GetElementType() : type.GetGenericArguments()[0];
            var array = new JsonObject { ["type"] = "array", ["items"] = Shape(element) };
            if (type == typeof(float[])) { array["minItems"] = 3; array["maxItems"] = 3; }
            return array;
        }
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Dictionary<,>))
            return new JsonObject { ["type"] = "object", ["additionalProperties"] = Shape(type.GetGenericArguments()[1]) };

        var properties = new JsonObject();
        foreach (var field in Wire.GetTypeInfo(type).Properties.Where(p => p.Set != null))
            properties[field.Name] = Shape(field.PropertyType);
        var schema = new JsonObject { ["type"] = "object", ["properties"] = properties, ["additionalProperties"] = false };
        if (properties.ContainsKey("id")) schema["required"] = Values(["id"]);
        if (type == typeof(SceneInstance))
        {
            schema["required"] = Values(["id", "asset"]);
            properties["role"]["enum"] = Values(SceneInstanceRoles.All.Append(""));
        }
        if (type == typeof(AnchorDef)) schema["required"] = Values(["id", "pose"]);
        if (type == typeof(AffordanceDef)) schema["required"] = Values(["verb"]);
        if (type == typeof(SceneLight))
        {
            schema["required"] = Values(["id", "type"]);
            properties["type"]["enum"] = Values(["ambient", "directional", "point", "spot"]);
        }
        if (type == typeof(CameraDef))
        {
            properties["fov_deg"]["minimum"] = 10;
            properties["fov_deg"]["maximum"] = 120;
            properties["role"]["enum"] = Values(CameraRoles.All.Append(""));
        }
        return schema;
    }
}
