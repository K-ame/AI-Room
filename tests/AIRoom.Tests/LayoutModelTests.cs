using System;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using AIRoom.Workbench;

namespace AIRoom.Tests;

public class LayoutModelTests
{
    // Interleaved POSITION/padding and a byte index accessor at the end of the view.
    private static readonly byte[] Buffer = new float[] {
        0, 0, 0, 9, 1, 0, 0, 9, 0, 1, 0, 9
    }.SelectMany(BitConverter.GetBytes).Concat(new byte[] { 0, 1, 2, 0 }).ToArray();

    private static string Json(bool binary = false) => """
        {
          "asset":{"version":"2.0"},"scenes":[{"nodes":[0]}],"scene":0,
          "nodes":[{"name":"Parent","translation":[2,0,0],"children":[1,2]},
                   {"name":"Piece","scale":[2,1,1],"translation":[1,0,0],"mesh":0},
                   {"name":"Marker"}],
          "meshes":[{"primitives":[{"attributes":{"POSITION":0},"indices":1,"material":0}]}],
          "materials":[{"name":"Ink","pbrMetallicRoughness":{"baseColorFactor":[0.25,1,0,1]}}],
          "buffers":[{"byteLength":52URI}],
          "bufferViews":[{"buffer":0,"byteLength":48,"byteStride":16},
                         {"buffer":0,"byteOffset":48,"byteLength":3}],
          "accessors":[{"bufferView":0,"componentType":5126,"count":3,"type":"VEC3"},
                       {"bufferView":1,"componentType":5121,"count":3,"type":"SCALAR"}]
        }
        """.Replace("URI", binary ? "" : ",\"uri\":\"data:application/octet-stream;base64," +
            Convert.ToBase64String(Buffer) + "\"");

    private static byte[] Glb()
    {
        var json = Encoding.UTF8.GetBytes(Json(true));
        using var data = new MemoryStream();
        using var writer = new BinaryWriter(data);
        int padded = (json.Length + 3) & ~3;
        writer.Write(0x46546C67);
        writer.Write(2);
        writer.Write(28 + padded + Buffer.Length);
        writer.Write(padded);
        writer.Write(0x4e4f534a);
        writer.Write(json);
        for (int i = json.Length; i < padded; i++) writer.Write((byte)32);
        writer.Write(Buffer.Length);
        writer.Write(0x004E4942);
        writer.Write(Buffer);
        return data.ToArray();
    }

    [Spec("E-MESH-01", "both glTF and GLB expose scene paths, geometry, materials and selected subtree transforms")]
    public void Subtree()
    {
        foreach (var source in new[] { Glb(), Encoding.UTF8.GetBytes(Json()) })
        {
            var model = LayoutModel.Decode(source);
            Assert.Null(model.Issue);
            Assert.Equal(3, model.Nodes.Count);
            Assert.True(model.Nodes.Any(n => n.Path == "Parent/Piece" && n.Triangles == 1));
            var part = model.Parts("Parent/Piece").Single();
            Assert.Equal("Ink", part.Mesh.Material);
            Assert.Equal(new Vector3(.25f, 1, 0), part.Mesh.BaseColor);
            Assert.Equal(3, part.Mesh.Indices.Length);
            Assert.Equal(new Vector3(-3, 0, 0), Vector3.Transform(part.Mesh.Positions[1], part.Transform));
            var root = model.Parts(null).Single();
            Assert.Equal(new Vector3(-5, 0, 0), Vector3.Transform(root.Mesh.Positions[1], root.Transform));
            Assert.False(model.Parts("Marker").Any());
            Assert.False(model.Parts("Unknown").Any());
            Assert.True(model.Parts("Piece").Any());
            var bounds = model.Bounds("Parent/Piece");
            Assert.Equal(-3f, bounds.Min[0]);
            Assert.Equal(-1f, bounds.Max[0]);
            Assert.Equal(1f, bounds.Max[1]);
            Assert.Null(model.Bounds("Marker"));
        }
    }

    [Spec("E-MESH-04", "Layout meshes preserve embedded image bytes, UVs and unlit material intent")]
    public void Textured()
    {
        var source = Json().Replace("\"POSITION\":0", "\"POSITION\":0,\"TEXCOORD_0\":2")
            .Replace("\"name\":\"Ink\"", """
                "name":"Ink","extensions":{"KHR_materials_unlit":{}}
                """).Replace("\"baseColorFactor\":", "\"baseColorTexture\":{\"index\":0},\"baseColorFactor\":")
            .Replace("\"buffers\":[", """
                "images":[{"uri":"data:image/png;base64,iVBORw0KGgo="}],"textures":[{"source":0}],"buffers":[
                """)
            .Replace("\"type\":\"SCALAR\"}", """
                "type":"SCALAR"},{"bufferView":0,"componentType":5126,"count":3,"type":"VEC2"}
                """);
        LayoutMesh Load(string json) => LayoutModel.Decode(Encoding.UTF8.GetBytes(json)).Parts(null).Single().Mesh;
        var mesh = Load(source);
        Assert.True(mesh.Unlit);
        Assert.Equal(new Vector2(1, 0), mesh.Uv[1]);
        Assert.Equal(new Vector2(0, 1), mesh.Uv[2]);
        Assert.Equal(8, mesh.BaseTexture.Bytes.Length);
        Assert.Null(Load(source.Replace("data:image/png;base64,", "file:///")).BaseTexture);
        Assert.Null(Load(source.Replace("TEXCOORD_0", "TEXCOORD_1")).BaseTexture);

        var packed = source.Replace("\"uri\":\"data:image/png;base64,iVBORw0KGgo=\"", "\"bufferView\":2,\"mimeType\":\"image/png\"")
            .Replace("\"byteLength\":3}", "\"byteLength\":3},{\"buffer\":0,\"byteOffset\":52,\"byteLength\":8}")
            .Replace("\"byteLength\":52", "\"byteLength\":60")
            .Replace(Convert.ToBase64String(Buffer), Convert.ToBase64String(Buffer.Concat(Convert.FromBase64String("iVBORw0KGgo=")).ToArray()));
        Assert.Equal(8, Load(packed).BaseTexture.Bytes.Length);
        var invalid = LayoutModel.Decode(Encoding.UTF8.GetBytes(packed.Replace("\"byteOffset\":52", "\"byteOffset\":200")));
        Assert.NotNull(invalid.Issue);
    }

    [Spec("E-MESH-02", "truncated containers, excessive counts, invalid views and cycles fall back safely")]
    public void Invalid()
    {
        var binary = Glb();
        binary[^2] = 3;
        foreach (var malformed in new[] { binary, binary[..^5], Array.Empty<byte>(),
            Encoding.UTF8.GetBytes(Json().Replace("\"count\":3", "\"count\":2147483647")),
            Encoding.UTF8.GetBytes(Json().Replace("\"byteLength\":48", "\"byteLength\":40")),
            Encoding.UTF8.GetBytes(Json().Replace("\"children\":[1,2]", "\"children\":[1,0]")),
            Encoding.UTF8.GetBytes(Json().Replace("data:application/octet-stream;base64,", "file:///")),
            Encoding.UTF8.GetBytes(Json().Replace("\"scale\":[2,1,1]", "\"scale\":[1e50,1,1]")) })
        {
            var model = LayoutModel.Decode(malformed);
            Assert.NotNull(model.Issue);
            Assert.False(model.Parts(null).Any());
        }
    }

    [Spec("E-MESH-03", "project models expose placeholder node paths and refuse escapes or linked paths")]
    public void Catalog()
    {
        var project = Path.Combine(Fx.RepoRoot, "samples", "projects", "studio_01");
        var catalog = new ProjectModels(project);
        var kit = catalog.Get("assets/studio_kit.gltf");
        Assert.Null(kit.Issue);
        Assert.True(kit.Nodes.Any(n => n.Path == "StudioKit/Desk" && n.Triangles == 0));
        Assert.False(kit.Parts("StudioKit/Desk").Any());
        Assert.True(ReferenceEquals(kit, catalog.Get("assets/studio_kit.gltf")));
        foreach (var path in new[] { "../studio_01/assets/studio_kit.gltf", "assets/nope.glb",
            "/etc/data.glb", "file:foo.glb", "assets\\studio_kit.gltf", "room.airoom.json" })
            Assert.NotNull(catalog.Get(path).Issue);
    }
}
