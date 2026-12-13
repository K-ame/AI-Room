using System.Numerics;
using System.Text.Json;
using AIRoom.Core;

namespace AIRoom.Workbench;

/// <summary>One solid in model-local editor coordinates. Size is the full extent in metres.</summary>
public sealed record ModelPart
{
    public string Name { get; init; }
    public string Shape { get; init; }
    public float[] Center { get; init; }
    public float[] Size { get; init; }
    public float[] RotEulerDeg { get; init; }
    public string Color { get; init; }
}

/// <summary>Builds a self-contained GLB. Named nodes remain addressable by the editor and player.</summary>
public static class ModelBuilder
{
    public const int MaxParts = 128;

    public static byte[] Build(IReadOnlyList<ModelPart> parts)
    {
        if (parts == null || parts.Count is < 1 or > MaxParts)
            throw new ArgumentException($"Use 1 to {MaxParts} model parts.");
        var names = new HashSet<string>(StringComparer.Ordinal);
        var sources = new Dictionary<string, (int Position, int Normal, int Indices)>();
        var materialIds = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var materials = new List<object>();
        var meshes = new List<object>();
        var nodes = new List<object>();
        var accessors = new List<object>();
        var views = new List<object>();
        using var stream = new MemoryStream();
        using var data = new BinaryWriter(stream);

        int View(int offset, int target)
        {
            int length = (int)stream.Position - offset;
            views.Add(new { buffer = 0, byteOffset = offset, byteLength = length, target });
            while (stream.Position % 4 != 0) data.Write((byte)0);
            return views.Count - 1;
        }

        int Vectors(List<Vector3> values, bool position)
        {
            int offset = (int)stream.Position;
            var min = new Vector3(float.PositiveInfinity);
            var max = new Vector3(float.NegativeInfinity);
            foreach (var vector in values)
            {
                data.Write(vector.X); data.Write(vector.Y); data.Write(vector.Z);
                min = Vector3.Min(min, vector);
                max = Vector3.Max(max, vector);
            }
            int bufferView = View(offset, 34962);
            accessors.Add(position
                ? new { bufferView, componentType = 5126, count = values.Count, type = "VEC3",
                    min = new[] { min.X, min.Y, min.Z }, max = new[] { max.X, max.Y, max.Z } }
                : new { bufferView, componentType = 5126, count = values.Count, type = "VEC3" });
            return accessors.Count - 1;
        }

        int Triangles(List<int> indices)
        {
            int offset = (int)stream.Position;
            foreach (int i in indices) data.Write(checked((ushort)i));
            accessors.Add(new { bufferView = View(offset, 34963), componentType = 5123, count = indices.Count, type = "SCALAR" });
            return accessors.Count - 1;
        }

        foreach (var part in parts)
        {
            if (part == null || !SceneIds.IsValid(part.Name) || part.Name.Length > 64 || !names.Add(part.Name))
                throw new ArgumentException("Each part needs a unique ASCII id of up to 64 letters, digits, underscores or hyphens.");
            if (part.Shape is not ("box" or "cylinder" or "sphere")) throw new ArgumentException("Unknown solid.");
            if (!Triple(part.Size) || part.Size.Any(c => c <= 0) ||
                part.Center != null && !Triple(part.Center) || part.RotEulerDeg != null && !Triple(part.RotEulerDeg))
                throw new ArgumentException("Provide finite XYZ triples, positive sizes, and components within ±10000.");
            if (part.Color?.Length != 7 || part.Color[0] != '#' || !part.Color.Skip(1).All(Uri.IsHexDigit))
                throw new ArgumentException("Use an sRGB color in #RRGGBB format.");

            if (!sources.TryGetValue(part.Shape, out var source))
            {
                var solid = UnitSolid.Create(part.Shape);
                source = (Vectors(solid.Vertices, true), Vectors(solid.Normals, false), Triangles(solid.Indices));
                sources.Add(part.Shape, source);
            }
            if (!materialIds.TryGetValue(part.Color, out int material))
            {
                float[] color = Convert.FromHexString(part.Color[1..]).Select(Linear).Append(1f).ToArray();
                material = materials.Count;
                materialIds[part.Color] = material;
                materials.Add(new { name = part.Color, pbrMetallicRoughness = new
                    { baseColorFactor = color, metallicFactor = 0, roughnessFactor = .8 } });
            }
            var attributes = new { POSITION = source.Position, NORMAL = source.Normal };
            meshes.Add(new { primitives = new[] { new { attributes, indices = source.Indices, material } } });

            var p = part.Center ?? [0, 0, 0];
            var angles = new Vector3(part.RotEulerDeg ?? [0, 0, 0]) * (MathF.PI / 180);
            var q = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitZ, angles.Z) *
                Quaternion.CreateFromAxisAngle(Vector3.UnitX, angles.X) * Quaternion.CreateFromAxisAngle(Vector3.UnitY, angles.Y));
            // Symmetric solids are unchanged by the glTF X reflection. Reflect node transforms on write.
            nodes.Add(new { name = part.Name, mesh = meshes.Count - 1, translation = new[] { -p[0], p[1], p[2] },
                rotation = new[] { q.X, -q.Y, -q.Z, q.W }, scale = part.Size });
        }
        var json = JsonSerializer.SerializeToUtf8Bytes(new
        {
            asset = new { version = "2.0", generator = "AIRoom Studio" }, scene = 0,
            scenes = new[] { new { nodes = Enumerable.Range(0, nodes.Count) } },
            nodes, meshes, materials, accessors, bufferViews = views, buffers = new[] { new { byteLength = stream.Length } }
        });
        int padded = (json.Length + 3) & ~3;
        using var result = new MemoryStream();
        using var glb = new BinaryWriter(result);
        glb.Write(0x46546c67); glb.Write(2); glb.Write(checked(28 + padded + (int)stream.Length));
        glb.Write(padded); glb.Write(0x4e4f534a); glb.Write(json);
        while (result.Position % 4 != 0) glb.Write((byte)32);
        glb.Write((int)stream.Length); glb.Write(0x004e4942); stream.WriteTo(result);
        return result.ToArray();
    }

    private static bool Triple(float[] values) => values?.Length == 3 && values.All(v => Math.Abs(v) <= 10000);
    private static float Linear(byte value)
    {
        float c = value / 255f;
        return c <= .04045f ? c / 12.92f : MathF.Pow((c + .055f) / 1.055f, 2.4f);
    }
}
