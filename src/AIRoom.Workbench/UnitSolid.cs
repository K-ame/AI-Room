using System.Numerics;

namespace AIRoom.Workbench;

/// <summary>Indexed unit geometry centred on the origin. Winding and normals are in glTF space.</summary>
internal sealed class UnitSolid
{
    public List<Vector3> Vertices { get; } = [];
    public List<Vector3> Normals { get; } = [];
    public List<int> Indices { get; } = [];

    public static UnitSolid Create(string kind)
    {
        var mesh = new UnitSolid();
        switch (kind)
        {
            case "box": mesh.Box(); break;
            case "cylinder": mesh.Revolve(false); break;
            case "sphere": mesh.Revolve(true); break;
            default: throw new ArgumentException("Unknown solid.", nameof(kind));
        }
        return mesh;
    }

    private int Point(Vector3 position, Vector3 normal)
    {
        Vertices.Add(position);
        Normals.Add(normal);
        return Vertices.Count - 1;
    }

    private void Triangle(int a, int b, int c)
    {
        Indices.Add(a);
        Indices.Add(b);
        Indices.Add(c);
    }

    private void Box()
    {
        foreach (var normal in new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ,
            -Vector3.UnitX, -Vector3.UnitY, -Vector3.UnitZ })
        {
            var u = normal.X == 0 ? Vector3.UnitX : Vector3.UnitY;
            var v = Vector3.Cross(normal, u);
            int first = Point((normal - u - v) / 2, normal);
            Point((normal + u - v) / 2, normal);
            Point((normal + u + v) / 2, normal);
            Point((normal - u + v) / 2, normal);
            Triangle(first, first + 1, first + 2);
            Triangle(first, first + 2, first + 3);
        }
    }

    private void Revolve(bool sphere)
    {
        const int segments = 24, bands = 12;
        Vector3 Radial(int i)
        {
            float angle = MathF.Tau * i / segments;
            return new Vector3(MathF.Cos(angle), 0, MathF.Sin(angle));
        }

        // The poles are single vertices. Duplicate cap edges only where the normal is discontinuous.
        int rings = sphere ? bands - 1 : 2;
        for (int ring = 0; ring < rings; ring++)
        {
            float latitude = MathF.PI * ((ring + 1f) / bands - .5f);
            for (int i = 0; i < segments; i++)
            {
                var radial = Radial(i);
                var normal = sphere ? radial * MathF.Cos(latitude) + Vector3.UnitY * MathF.Sin(latitude) : radial;
                Point(sphere ? normal / 2 : radial / 2 + Vector3.UnitY * (ring - .5f), normal);
            }
            if (ring == 0) continue;
            for (int i = 0; i < segments; i++)
            {
                int bottom = (ring - 1) * segments;
                int a = bottom + i, b = bottom + (i + 1) % segments;
                Triangle(a, a + segments, b);
                Triangle(b, a + segments, b + segments);
            }
        }

        foreach (int sign in new[] { -1, 1 })
        {
            var up = Vector3.UnitY * sign;
            int pole = Point(up / 2, up);
            int edge = sign < 0 ? 0 : (rings - 1) * segments;
            if (!sphere)
            {
                edge = Vertices.Count;
                for (int i = 0; i < segments; i++) Point((Radial(i) + up) / 2, up);
            }
            for (int i = 0; i < segments; i++)
            {
                int a = edge + i, b = edge + (i + 1) % segments;
                if (sign < 0) Triangle(pole, a, b);
                else Triangle(pole, b, a);
            }
        }
    }
}
