using System.Buffers.Binary;
using System.Numerics;
using System.Text.Json;

namespace AIRoom.Workbench;

public sealed partial class LayoutModel
{
    private sealed class Reader(JsonElement json, ReadOnlyMemory<byte> binary)
    {
        private readonly LayoutModel _model = new();
        private readonly Dictionary<int, ReadOnlyMemory<byte>> _buffers = new();
        private readonly Dictionary<int, LayoutMesh[]> _meshes = new();
        private readonly HashSet<int> _visited = new();
        private readonly Dictionary<int, LayoutImage> _images = new();
        private int _bytes, _vertices, _indices, _parts, _pathLength, _sceneParts, _sceneTriangles;

        private static void Require(bool condition)
        {
            if (!condition) throw new InvalidDataException();
        }

        public static LayoutModel Read(ReadOnlyMemory<byte> source)
        {
            ReadOnlyMemory<byte> data = default;
            var text = source;
            if (source.Span.StartsWith("glTF"u8))
            {
                Require(source.Length >= 20 && Number(source, 4) == 2 && Number(source, 8) == source.Length);
                var rest = source[12..];
                text = Chunk(ref rest, 0x4E4F534A);
                if (rest.Length > 0) data = Chunk(ref rest, 0x004E4942);
            }
            using var doc = JsonDocument.Parse(text);
            var json = doc.RootElement;
            Require(json.GetProperty("asset").GetProperty("version").GetString() == "2.0");
            var reader = new Reader(json, data);
            var scene = json.GetProperty("scenes")[Int(json, "scene")];
            if (scene.TryGetProperty("nodes", out var nodes))
                foreach (var id in nodes.EnumerateArray())
                    reader._model._roots.Add(reader.ReadNode(id.GetInt32(), "", 0, out _));
            return reader._model;
        }

        private static int Number(ReadOnlyMemory<byte> bytes, int at) =>
            BinaryPrimitives.ReadInt32LittleEndian(bytes.Span[at..]);

        private static ReadOnlyMemory<byte> Chunk(ref ReadOnlyMemory<byte> bytes, int type)
        {
            int length = Number(bytes, 0);
            Require(Number(bytes, 4) == type && length > 0 && length % 4 == 0 && length <= bytes.Length - 8);
            var data = bytes.Slice(8, length);
            bytes = bytes[(8 + length)..];
            return data;
        }

        private static int Int(JsonElement element, string key, int fallback = 0) =>
            element.TryGetProperty(key, out var value) ? value.GetInt32() : fallback;

        private static string Name(JsonElement element) =>
            element.TryGetProperty("name", out var name) ? name.GetString() : null;

        private static float[] Values(JsonElement value, int length)
        {
            Require(value.GetArrayLength() == length);
            var values = value.EnumerateArray().Select(n => n.GetSingle()).ToArray();
            Require(values.All(v => Math.Abs(v) <= 1_000_000));
            return values;
        }

        private static Matrix4x4 Local(JsonElement node)
        {
            if (node.TryGetProperty("matrix", out var matrix))
            {
                var a = Values(matrix, 16);
                Require(a[3] == 0 && a[7] == 0 && a[11] == 0 && a[15] == 1);
                return new Matrix4x4(a[0], a[1], a[2], 0, a[4], a[5], a[6], 0,
                    a[8], a[9], a[10], 0, a[12], a[13], a[14], 1);
            }
            var result = Matrix4x4.Identity;
            if (node.TryGetProperty("scale", out var scale))
                result *= Matrix4x4.CreateScale(new Vector3(Values(scale, 3)));
            if (node.TryGetProperty("rotation", out var rotation))
            {
                var v = Values(rotation, 4);
                var q = new Quaternion(v[0], v[1], v[2], v[3]);
                Require(Math.Abs(q.LengthSquared() - 1) < .01f);
                result *= Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(q));
            }
            if (node.TryGetProperty("translation", out var pos))
                result *= Matrix4x4.CreateTranslation(new Vector3(Values(pos, 3)));
            return result;
        }

        private Node ReadNode(int id, string prefix, int depth, out int triangles)
        {
            Require(depth < 64 && _visited.Count < 4096 && _visited.Add(id));
            var definition = json.GetProperty("nodes")[id];
            string name = Name(definition) ?? ("Node-" + id);
            string path = prefix + name;
            Require(path.Length <= 1024 && (_pathLength += path.Length) <= 256 * 1024);
            Require(!definition.TryGetProperty("skin", out _));
            var meshes = definition.TryGetProperty("mesh", out var index) ? Meshes(index.GetInt32()) : [];
            var node = new Node(name, Local(definition), meshes, new());
            _model._paths.TryAdd(path, node);
            int slot = _model._nodes.Count;
            _model._nodes.Add(null);
            triangles = meshes.Sum(m => m.Indices.Length / 3);
            Require((_sceneParts += meshes.Length) <= 4096 && (_sceneTriangles += triangles) <= 500_000);
            if (definition.TryGetProperty("children", out var children))
                foreach (var child in children.EnumerateArray())
                {
                    node.Children.Add(ReadNode(child.GetInt32(), path + "/", depth + 1, out int count));
                    triangles = checked(triangles + count);
                }
            _model._nodes[slot] = new LayoutNode(path, triangles);
            return node;
        }

        private LayoutMesh[] Meshes(int id)
        {
            if (_meshes.TryGetValue(id, out var cached)) return cached;
            var meshes = new List<LayoutMesh>();
            var mesh = json.GetProperty("meshes")[id];
            foreach (var p in mesh.GetProperty("primitives").EnumerateArray())
            {
                Require(++_parts <= 2048 && Int(p, "mode", 4) == 4);
                int accessor = p.GetProperty("attributes").GetProperty("POSITION").GetInt32();
                var positions = Positions(accessor);
                var indices = p.TryGetProperty("indices", out var ix)
                    ? Indices(ix.GetInt32(), positions.Length) : Enumerable.Range(0, positions.Length).ToArray();
                Require(indices.Length % 3 == 0);
                string material = null;
                var color = new Vector3(.75f);
                bool unlit = false;
                LayoutImage texture = null;
                Vector2[] uv = null;
                if (p.TryGetProperty("material", out var materialIndex))
                {
                    var m = json.GetProperty("materials")[materialIndex.GetInt32()];
                    material = Name(m);
                    unlit = m.TryGetProperty("extensions", out var extensions) &&
                        extensions.TryGetProperty("KHR_materials_unlit", out _);
                    color = Vector3.One;
                    if (m.TryGetProperty("pbrMetallicRoughness", out var pbr))
                    {
                        if (pbr.TryGetProperty("baseColorFactor", out var factor))
                            color = Vector3.Clamp(new Vector3(Values(factor, 4)), Vector3.Zero, Vector3.One);
                        if (pbr.TryGetProperty("baseColorTexture", out var map) &&
                            p.GetProperty("attributes").TryGetProperty("TEXCOORD_" + Int(map, "texCoord"), out var coords))
                        {
                            texture = Image(map.GetProperty("index").GetInt32());
                            if (texture != null) uv = TextureCoordinates(coords.GetInt32(), positions.Length);
                        }
                    }
                }
                meshes.Add(new LayoutMesh(positions, indices, material, color) { Uv = uv, BaseTexture = texture, Unlit = unlit });
            }
            return _meshes[id] = meshes.ToArray();
        }

        // Only read contained payloads. A layout preview never resolves URLs or relative file paths.
        private LayoutImage Image(int textureIndex)
        {
            var texture = json.GetProperty("textures")[textureIndex];
            if (!texture.TryGetProperty("source", out var source)) return null;
            int id = source.GetInt32();
            if (_images.TryGetValue(id, out var cached)) return cached;
            var image = json.GetProperty("images")[id];
            ReadOnlyMemory<byte> data;
            if (image.TryGetProperty("bufferView", out var viewIndex))
            {
                var view = json.GetProperty("bufferViews")[viewIndex.GetInt32()];
                data = Buffer(Int(view, "buffer")).Slice(Int(view, "byteOffset"), Int(view, "byteLength"));
            }
            else
            {
                if (!image.TryGetProperty("uri", out var uri)) return null;
                string text = uri.GetString() ?? "";
                if (!text.StartsWith("data:image/png;base64,", StringComparison.OrdinalIgnoreCase) &&
                    !text.StartsWith("data:image/jpeg;base64,", StringComparison.OrdinalIgnoreCase)) return null;
                data = Convert.FromBase64String(text[(text.IndexOf(',') + 1)..]);
                Require(data.Length <= FileLimit - _bytes);
                _bytes += data.Length;
            }
            var bytes = data.Span;
            if (bytes.Length < 8 || !(BinaryPrimitives.ReadUInt64LittleEndian(bytes) == 0x0a1a0a0d474e5089UL ||
                (bytes[0] == 0xff && bytes[1] == 0xd8 && bytes[2] == 0xff))) return null;
            return _images[id] = new LayoutImage(data);
        }

        private Vector2[] TextureCoordinates(int index, int count)
        {
            var acc = json.GetProperty("accessors")[index];
            int size = Int(acc, "componentType") switch { 5121 => 1, 5123 => 2, 5126 => 4, _ => 0 };
            Require(size > 0 && (size == 4 || acc.GetProperty("normalized").GetBoolean()) &&
                Int(acc, "count") == count && acc.GetProperty("type").GetString() == "VEC2");
            var bytes = View(acc, count, 2 * size, out int stride);
            var result = new Vector2[count];
            float Get(ReadOnlySpan<byte> data) => size switch
            {
                1 => data[0] / 255f, 2 => BinaryPrimitives.ReadUInt16LittleEndian(data) / 65535f,
                _ => BinaryPrimitives.ReadSingleLittleEndian(data)
            };
            for (int i = 0; i < count; i++)
            {
                var value = bytes[(i * stride)..];
                result[i] = new Vector2(Get(value), Get(value[size..]));
                Require(float.IsFinite(result[i].X) && float.IsFinite(result[i].Y));
            }
            return result;
        }

        private Vector3[] Positions(int index)
        {
            var acc = json.GetProperty("accessors")[index];
            int count = Int(acc, "count");
            Require(count > 0 && count <= 250_000 - _vertices && Int(acc, "componentType") == 5126 &&
                acc.GetProperty("type").GetString() == "VEC3");
            _vertices += count;
            var bytes = View(acc, count, 12, out int stride);
            var result = new Vector3[count];
            for (int i = 0; i < count; i++)
            {
                var element = bytes[(i * stride)..];
                result[i] = new Vector3(BinaryPrimitives.ReadSingleLittleEndian(element),
                    BinaryPrimitives.ReadSingleLittleEndian(element[4..]),
                    BinaryPrimitives.ReadSingleLittleEndian(element[8..]));
                Require(result[i].LengthSquared() <= 1e12f);
            }
            return result;
        }

        private int[] Indices(int index, int vertices)
        {
            var acc = json.GetProperty("accessors")[index];
            int count = Int(acc, "count");
            Require(count > 0 && count <= 1_500_000 - _indices && acc.GetProperty("type").GetString() == "SCALAR");
            _indices += count;
            int size = Int(acc, "componentType") switch
            {
                5121 => 1, 5123 => 2, 5125 => 4, _ => throw new InvalidDataException()
            };
            var bytes = View(acc, count, size, out int stride);
            var result = new int[count];
            for (int i = 0; i < count; i++)
            {
                var element = bytes[(i * stride)..];
                result[i] = size switch
                {
                    1 => element[0], 2 => BinaryPrimitives.ReadUInt16LittleEndian(element),
                    _ => BinaryPrimitives.ReadInt32LittleEndian(element)
                };
                Require(result[i] >= 0 && result[i] < vertices);
            }
            return result;
        }

        private ReadOnlySpan<byte> View(JsonElement accessor, int count, int size, out int stride)
        {
            Require(!accessor.TryGetProperty("sparse", out _));
            var view = json.GetProperty("bufferViews")[accessor.GetProperty("bufferView").GetInt32()];
            int offset = Int(accessor, "byteOffset");
            int length = Int(view, "byteLength");
            stride = Int(view, "byteStride", size);
            Require(stride >= size && stride <= 252 && offset >= 0 && offset + (count - 1L) * stride + size <= length);
            return Buffer(view.GetProperty("buffer").GetInt32()).Span.Slice(Int(view, "byteOffset"), length)[offset..];
        }

        private ReadOnlyMemory<byte> Buffer(int index)
        {
            if (_buffers.TryGetValue(index, out var cached)) return cached;
            var info = json.GetProperty("buffers")[index];
            int length = Int(info, "byteLength");
            Require(length > 0 && length <= FileLimit - _bytes);
            _bytes += length;
            ReadOnlyMemory<byte> result = binary;
            if (info.TryGetProperty("uri", out var uri))
            {
                string text = uri.GetString() ?? "";
                Require(text.StartsWith("data:application/octet-stream;base64,", StringComparison.OrdinalIgnoreCase) ||
                    text.StartsWith("data:application/gltf-buffer;base64,", StringComparison.OrdinalIgnoreCase));
                result = Convert.FromBase64String(text[(text.IndexOf(',') + 1)..]);
            }
            else Require(index == 0);
            Require(length <= result.Length);
            return _buffers[index] = result[..length];
        }
    }
}
