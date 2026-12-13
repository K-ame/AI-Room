using System.Numerics;
using System.Text.Json;
using AIRoom.Core;

namespace AIRoom.Workbench;

public sealed record LayoutNode(string Path, int Triangles);
public sealed record LayoutBounds(float[] Min, float[] Max);
public sealed record LayoutImage(ReadOnlyMemory<byte> Bytes);
public sealed record LayoutMesh(Vector3[] Positions, int[] Indices, string Material, Vector3 BaseColor)
{
    public Vector2[] Uv { get; init; }
    public LayoutImage BaseTexture { get; init; }
    public bool Unlit { get; init; }
}
public sealed record LayoutPart(string Node, LayoutMesh Mesh, Matrix4x4 Transform);

/// <summary>Static geometry for layout and asset inspection. No file or network resolvers in the decoder.</summary>
public sealed partial class LayoutModel
{
    internal const int FileLimit = 32 * 1024 * 1024;
    private sealed record Node(string Name, Matrix4x4 Local, LayoutMesh[] Meshes, List<Node> Children);
    private readonly Dictionary<string, Node> _paths = new(StringComparer.Ordinal);
    private readonly List<LayoutNode> _nodes = new();
    private readonly List<Node> _roots = new();

    public IReadOnlyList<LayoutNode> Nodes => _nodes;
    public string Issue { get; private init; }
    internal static LayoutModel Missing(string reason) => new() { Issue = reason };

    public static LayoutModel Decode(byte[] source)
    {
        if (source == null || source.Length > FileLimit) return Missing("asset_too_large");
        try { return Reader.Read(source); }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or InvalidOperationException
            or KeyNotFoundException or IndexOutOfRangeException or ArgumentException or OverflowException or FormatException)
        {
            return Missing("invalid_or_unsupported_gltf");
        }
    }

    public LayoutBounds Bounds(string path)
    {
        Vector3 min = new(float.PositiveInfinity), max = new(float.NegativeInfinity);
        foreach (var part in Parts(path))
            foreach (var index in part.Mesh.Indices)
            {
                var p = Vector3.Transform(part.Mesh.Positions[index], part.Transform);
                min = Vector3.Min(min, p);
                max = Vector3.Max(max, p);
            }
        return float.IsFinite(min.X) ? new LayoutBounds([min.X, min.Y, min.Z], [max.X, max.Y, max.Z]) : null;
    }

    public IEnumerable<LayoutPart> Parts(string path)
    {
        // glTF is right handed. Convert X once, after composing glTF node transforms.
        var mirror = Matrix4x4.CreateScale(-1, 1, 1);
        if (string.IsNullOrEmpty(path))
        {
            foreach (var root in _roots)
                foreach (var part in Walk(root, mirror)) yield return part;
            yield break;
        }
        // The player clones the selected node with its local transform, without the ancestors.
        if (!_paths.TryGetValue(path, out var selected))
            selected = _paths.FirstOrDefault(item => item.Key.EndsWith("/" + path, StringComparison.Ordinal)).Value;
        if (selected != null)
            foreach (var part in Walk(selected, mirror)) yield return part;
    }

    private static IEnumerable<LayoutPart> Walk(Node node, Matrix4x4 parent)
    {
        var transform = node.Local * parent;
        if (!(Vector3.Transform(Vector3.Zero, transform).LengthSquared() <= 1e16f &&
            Vector3.TransformNormal(Vector3.UnitX, transform).LengthSquared() <= 1e16f &&
            Vector3.TransformNormal(Vector3.UnitY, transform).LengthSquared() <= 1e16f &&
            Vector3.TransformNormal(Vector3.UnitZ, transform).LengthSquared() <= 1e16f)) yield break;
        foreach (var mesh in node.Meshes) yield return new LayoutPart(node.Name, mesh, transform);
        foreach (var child in node.Children)
            foreach (var part in Walk(child, transform)) yield return part;
    }
}

/// <summary>One per open project. Reuse decoded models across drags and offscreen captures.</summary>
public sealed class ProjectModels(string directory)
{
    private readonly Dictionary<string, (DateTime Stamp, long Size, LayoutModel Model)> _cache = new();
    public LayoutModel Get(string asset)
    {
        if (!ScenePaths.IsSafeModel(asset) || asset.Contains(':')) return LayoutModel.Missing("invalid_asset_path");
        try
        {
            string path = directory;
            foreach (var component in asset.Split('/'))
            {
                if (component.TrimEnd(' ', '.') != component) return LayoutModel.Missing("invalid_asset_path");
                path = Path.Combine(path, component);
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    return LayoutModel.Missing("linked_asset");
            }
            var file = new FileInfo(path);
            if (file.Length > LayoutModel.FileLimit) return LayoutModel.Missing("asset_too_large");
            if (_cache.TryGetValue(asset, out var item) && item.Stamp == file.LastWriteTimeUtc && item.Size == file.Length)
                return item.Model;

            using var stream = file.OpenRead();
            var bytes = new byte[(int)file.Length];
            stream.ReadExactly(bytes);
            var model = LayoutModel.Decode(bytes);
            if (_cache.Count >= 64 || _cache.Values.Sum(e => e.Size) + file.Length > 2 * LayoutModel.FileLimit)
                _cache.Clear();
            _cache[asset] = (file.LastWriteTimeUtc, file.Length, model);
            return model;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return LayoutModel.Missing("unreadable_asset");
        }
    }
}
