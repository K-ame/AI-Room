using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media.Imaging;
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
    private static readonly ConditionalWeakTable<LayoutImage, SurfaceMap> SurfaceMaps = new();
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
            color = OverrideColor(instance, color, part);
            Material map = part.Mesh.BaseTexture == null ? null :
                SurfaceMaps.GetValue(part.Mesh.BaseTexture, image => new SurfaceMap(image)).Material(color, part.Mesh.Unlit);
            AddGeometry(_world, mesh, new MatrixTransform3D(matrix), color, instance, part.Mesh.Unlit, map);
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
        if (source.Uv != null)
            mesh.TextureCoordinates = new PointCollection(source.Uv.Select(uv => new Point(uv.X, uv.Y)));
        mesh.Freeze();
        return mesh;
    }

    private sealed class SurfaceMap
    {
        private readonly BitmapSource _image;
        private readonly Dictionary<(Color, bool), Material> _materials = new();

        public SurfaceMap(LayoutImage source)
        {
            try
            {
                using var stream = new MemoryStream(source.Bytes.ToArray(), false);
                var frame = BitmapFrame.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                if (frame.PixelWidth <= 0 || frame.PixelHeight <= 0 || frame.PixelWidth > 8192 ||
                    frame.PixelHeight > 8192 || (long)frame.PixelWidth * frame.PixelHeight > 16_777_216) return;
                stream.Position = 0;
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = stream;
                image.EndInit();
                image.Freeze();
                _image = image;
            }
            catch (Exception ex) when (ex is IOException or NotSupportedException or ArgumentException or
                InvalidOperationException or FormatException or System.Runtime.InteropServices.COMException)
            {
                // An unreadable embedded image still leaves usable geometry and the material's base colour.
            }
        }

        public Material Material(Color factor, bool unlit)
        {
            if (_image == null) return null;
            if (_materials.TryGetValue((factor, unlit), out var cached)) return cached;
            var brush = new ImageBrush(Tinted(factor))
            {
                ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, 1, 1),
                Stretch = Stretch.Fill, TileMode = TileMode.Tile
            };
            brush.Freeze();
            var material = new MaterialGroup();
            if (unlit)
            {
                material.Children.Add(new DiffuseMaterial(Brushes.Black));
                material.Children.Add(new EmissiveMaterial(brush));
            }
            else material.Children.Add(new DiffuseMaterial(brush));
            material.Freeze();
            if (_materials.Count < 8) _materials[(factor, unlit)] = material;
            return material;
        }

        private BitmapSource Tinted(Color factor)
        {
            if (factor.R == 255 && factor.G == 255 && factor.B == 255) return _image;
            int width = _image.PixelWidth, height = _image.PixelHeight;
            var pixels = new byte[width * height * 4];
            new FormatConvertedBitmap(_image, PixelFormats.Bgra32, null, 0).CopyPixels(pixels, width * 4, 0);
            var map = new Color[256];
            for (int i = 0; i < 256; i++)
            {
                float value = Color.FromRgb((byte)i, 0, 0).ScR;
                map[i] = Color.FromScRgb(1, factor.ScR * value, factor.ScG * value, factor.ScB * value);
            }
            for (int i = 0; i < pixels.Length; i += 4)
            {
                pixels[i] = map[pixels[i]].B;
                pixels[i + 1] = map[pixels[i + 1]].G;
                pixels[i + 2] = map[pixels[i + 2]].R;
            }
            var tinted = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
            tinted.Freeze();
            return tinted;
        }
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
