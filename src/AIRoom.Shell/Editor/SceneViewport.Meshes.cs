using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using AIRoom.Core;
using AIRoom.Workbench;

namespace AIRoom.Shell.Editor;

public sealed partial class SceneViewport
{
    private ProjectModels _models;
    private readonly Dictionary<string, LayoutModel> _assets = new(StringComparer.Ordinal);
    private static readonly ConditionalWeakTable<LayoutMesh, MeshGeometry3D> Geometry = new();
    private int _triangleCount;
    private int _partCount;

    private readonly List<string> _meshInstances = new();
    private readonly List<string> _proxyInstances = new();
    public IReadOnlyList<string> MeshInstances => _meshInstances;
    public IReadOnlyList<string> ProxyInstances => _proxyInstances;

    private bool TryBuildMesh(SceneInstance instance, Transform3D transform)
    {
        if (_models == null || string.IsNullOrEmpty(instance.Asset)) return false;
        if (!_assets.TryGetValue(instance.Asset, out var asset))
            _assets[instance.Asset] = asset = _models.Get(instance.Asset);

        var parts = asset.Parts(instance.Node).ToArray();
        // Keep a large scene interactive. A partial mesh could make an obstruction invisible.
        if (parts.Length == 0 || _partCount + parts.Length > 4096) return false;
        int triangles = parts.Sum(p => p.Mesh.Indices.Length / 3);
        if (_triangleCount + triangles > 750_000) return false;
        _triangleCount += triangles;
        _partCount += parts.Length;
        foreach (var part in parts)
        {
            var mesh = Geometry.GetValue(part.Mesh, BuildGeometry);
            var m = part.Transform;
            var matrix = new Matrix3D(m.M11, m.M12, m.M13, 0, m.M21, m.M22, m.M23, 0,
                m.M31, m.M32, m.M33, 0, m.M41, m.M42, m.M43, 1);
            matrix.Append(transform.Value);
            var linear = part.Mesh.BaseColor;
            var color = Color.FromScRgb(1, linear.X, linear.Y, linear.Z);
            AddGeometry(_world, mesh, new MatrixTransform3D(matrix), OverrideColor(instance, color, part), instance, false);
        }
        return true;
    }

    private static MeshGeometry3D BuildGeometry(LayoutMesh source)
    {
        var mesh = new MeshGeometry3D
        {
            Positions = new Point3DCollection(source.Positions.Select(p => new Point3D(p.X, p.Y, p.Z))),
            TriangleIndices = new Int32Collection(source.Indices)
        };
        mesh.Freeze();
        return mesh;
    }

    private static Color OverrideColor(SceneInstance instance, Color original, LayoutPart part = null)
    {
        var color = original;
        if (instance.MaterialOverrides == null) return color;
        foreach (var entry in instance.MaterialOverrides)
        {
            if (string.IsNullOrEmpty(entry?.Node)) continue;
            bool Matches(string name) => string.Equals(entry.Node, name, StringComparison.OrdinalIgnoreCase);
            if (Matches(instance.Id) || Matches(instance.Node) || Matches(part?.Node) || Matches(part?.Mesh.Material))
                color = ParseColor(entry.BaseColor, color);
        }
        return color;
    }
}
