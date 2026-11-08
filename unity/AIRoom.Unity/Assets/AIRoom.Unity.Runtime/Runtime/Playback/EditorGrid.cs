using UnityEngine;
using UnityEngine.Rendering;

namespace AIRoom.Unity
{
    /// <summary>
    /// Ground grid and origin axes for the editor viewport (ADR-0023). Parameters match the WPF
    /// proxy viewport: the step follows editor.grid_size (clamped at 0.1 m), whole-metre lines are
    /// major, extents are -4..10 and the axes are 1.1 m.
    /// </summary>
    public static class EditorGrid
    {
        private const float Y = 0.03f;
        // World-space width: 0.008 m is sub-pixel at normal camera distances, so the grid all but
        // disappears. 0.02 m reads like the WPF proxy viewport's screen-space lines at 3-8 m.
        private const float Thickness = 0.02f;
        public const float MinStep = 0.1f;

        public static GameObject Create(Transform parent, float step)
        {
            step = Mathf.Max(MinStep, step);
            var root = new GameObject("Editor Grid");
            root.transform.SetParent(parent, false);

            Material minor = Unlit(new Color(0.17f, 0.18f, 0.21f));
            Material major = Unlit(new Color(0.23f, 0.25f, 0.29f));
            AddMesh(root.transform, "Minor grid", Build(false, step), minor);
            AddMesh(root.transform, "Major grid", Build(true, step), major);
            AddAxis(root.transform, "X", new Vector3(1.1f, 0.03f, 0.03f),
                new Vector3(0.55f, Y + 0.015f, 0f), new Color(0.84f, 0.36f, 0.41f));
            AddAxis(root.transform, "Y", new Vector3(0.03f, 1.1f, 0.03f),
                new Vector3(0f, Y + 0.55f, 0f), new Color(0.41f, 0.76f, 0.51f));
            AddAxis(root.transform, "Z", new Vector3(0.03f, 0.03f, 1.1f),
                new Vector3(0f, Y + 0.015f, 0.55f), new Color(0.36f, 0.56f, 0.84f));
            return root;
        }

        private static Mesh Build(bool major, float step)
        {
            var vertices = new System.Collections.Generic.List<Vector3>(256);
            var triangles = new System.Collections.Generic.List<int>(512);
            for (float x = -4f; x <= 10.001f; x += step)
            {
                if (IsMajor(x) != major) continue;
                AddLine(vertices, triangles, new Vector3(x, Y, -4f), new Vector3(x, Y, 10f), Thickness);
            }
            for (float z = -4f; z <= 10.001f; z += step)
            {
                if (IsMajor(z) != major) continue;
                AddLine(vertices, triangles, new Vector3(-4f, Y, z), new Vector3(10f, Y, z), Thickness);
            }

            var mesh = new Mesh { name = major ? "AIRoom Grid Major" : "AIRoom Grid Minor" };
            mesh.SetVertices(vertices);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        private static bool IsMajor(float value)
        {
            return Mathf.Abs(value - Mathf.Round(value)) < 0.001f;
        }

        private static void AddLine(System.Collections.Generic.List<Vector3> vertices,
            System.Collections.Generic.List<int> triangles, Vector3 from, Vector3 to, float width)
        {
            float half = width * 0.5f;
            int index = vertices.Count;
            if (Mathf.Abs(to.x - from.x) < 0.0001f)
            {
                vertices.Add(new Vector3(from.x - half, Y, from.z));
                vertices.Add(new Vector3(from.x + half, Y, from.z));
                vertices.Add(new Vector3(from.x + half, Y, to.z));
                vertices.Add(new Vector3(from.x - half, Y, to.z));
            }
            else
            {
                vertices.Add(new Vector3(from.x, Y, from.z - half));
                vertices.Add(new Vector3(to.x, Y, from.z - half));
                vertices.Add(new Vector3(to.x, Y, from.z + half));
                vertices.Add(new Vector3(from.x, Y, from.z + half));
            }
            // Facing up: the first strip listed above winds clockwise seen from +Y, so swap to keep
            // the triangles in front of the default back-face culling.
            triangles.Add(index);
            triangles.Add(index + 2);
            triangles.Add(index + 1);
            triangles.Add(index);
            triangles.Add(index + 3);
            triangles.Add(index + 2);
        }

        private static void AddMesh(Transform parent, string name, Mesh mesh, Material material)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
        }

        private static void AddAxis(Transform parent, string name, Vector3 scale, Vector3 position, Color color)
        {
            GameObject cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.name = "Axis " + name;
            Collider collider = cube.GetComponent<Collider>();
            if (collider != null) Object.Destroy(collider);
            cube.transform.SetParent(parent, false);
            cube.transform.localPosition = position;
            cube.transform.localScale = scale;
            var renderer = cube.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = Unlit(color);
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
        }

        private static Material Unlit(Color color)
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Unlit");
            if (shader == null) shader = Shader.Find("Unlit/Color");
            var material = new Material(shader) { name = "AIRoom Editor Grid" };
            Color linear = ColorUtil.ToLinear(color);
            material.SetColor("_BaseColor", linear);
            material.color = linear;
            return material;
        }
    }
}
