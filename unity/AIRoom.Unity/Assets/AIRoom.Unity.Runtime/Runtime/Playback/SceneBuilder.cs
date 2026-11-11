using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using AIRoom.Core;
using GLTFast;
using UnityEngine;
using UnityEngine.Rendering;

namespace AIRoom.Unity
{
    /// <summary>Result of building one scene document; all coordinates are Unity world space (meters).</summary>
    public sealed class SceneBuildResult
    {
        public Transform Root;
        public readonly Dictionary<string, Transform> Instances = new Dictionary<string, Transform>(StringComparer.Ordinal);
        public readonly Dictionary<string, Vector3> Pivots = new Dictionary<string, Vector3>(StringComparer.Ordinal);
        /// <summary>Author-assigned semantic roles (room_shell, floor) keyed by instance id.</summary>
        public readonly Dictionary<string, string> Roles = new Dictionary<string, string>(StringComparer.Ordinal);
        /// <summary>Lights the author marked as shadow casters; runtime graphics can switch them off.</summary>
        public readonly List<Light> ShadowCastingLights = new List<Light>();
        public readonly List<string> Warnings = new List<string>();
        public int ImportedAssets;
        public int Proxies;
        /// <summary>Imported material slots replaced by the scene look's toon shader.</summary>
        public int ToonMaterials;
    }

    /// <summary>
    /// Instantiates `scene.airoom.json` once. Each glTF asset is imported once into a hidden template,
    /// then node subtrees are cloned per instance (ADR-0009 / unity-runtime.md section 3).
    /// Assets that carry no mesh yet (the sample kit is a node tree) get readable proxy volumes,
    /// so a room is never an invisible black screen.
    /// </summary>
    public sealed class SceneBuilder : IDisposable
    {
        private readonly LoadedPackage _package;
        private readonly Transform _parent;
        private readonly List<GltfImport> _imports = new List<GltfImport>();
        private readonly Dictionary<string, AssetTemplate> _templates = new Dictionary<string, AssetTemplate>(StringComparer.Ordinal);
        private readonly HashSet<string> _visiting = new HashSet<string>(StringComparer.Ordinal);
        private bool _disposed;

        // glTF stores no mip chain, and glTFast's default skips generating one. A room is seen
        // at a distance: the sofa weave and the floor planks are high-frequency textures seen at
        // grazing angles, and without mips they beat against the pixel grid — a static render
        // shows moiré bands, and in motion the whole surface crawls. Mipmaps plus anisotropy
        // are image correctness, not styling, so every package gets them.
        private static readonly ImportSettings ImportSettings = new ImportSettings
        {
            GenerateMipMaps = true,
            AnisotropicFilterLevel = 4
        };

        public SceneBuilder(LoadedPackage package, Transform parent)
        {
            _package = package ?? throw new ArgumentNullException(nameof(package));
            _parent = parent != null ? parent : new GameObject("AIRoomScene").transform;
        }

        public async Task<SceneBuildResult> BuildAsync()
        {
            var result = new SceneBuildResult();
            var root = new GameObject("AIRoomScene");
            root.transform.SetParent(_parent, false);
            result.Root = root.transform;

            await ImportAssetsAsync(result);
            BuildInstances(result);
            BuildLights(result);
            BuildEnvironment(result);
            return result;
        }

        // ---- assets ---------------------------------------------------------

        private async Task ImportAssetsAsync(SceneBuildResult result)
        {
            if (_package.Scene == null || _package.Scene.Instances == null) return;
            var assets = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var instance in _package.Scene.Instances)
            {
                if (instance == null || string.IsNullOrEmpty(instance.Asset)) continue;
                if (seen.Add(instance.Asset)) assets.Add(instance.Asset);
            }

            foreach (string asset in assets)
            {
                if (!ScenePaths.IsSafeModel(asset))
                {
                    result.Warnings.Add(PlayerText.F("player.warn.assetUnsafe", ("asset", asset)));
                    continue;
                }

                string fullPath = Path.Combine(_package.Directory, asset.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(fullPath))
                {
                    result.Warnings.Add(PlayerText.F("player.warn.assetMissing", ("asset", asset)));
                    continue;
                }

                var templateRoot = new GameObject("Template:" + asset);
                templateRoot.transform.SetParent(result.Root, false);
                templateRoot.SetActive(false);
                var template = new AssetTemplate { Asset = asset, Root = templateRoot.transform };
                _templates[asset] = template;

                try
                {
                    var import = new GltfImport();
                    _imports.Add(import);
                    string directory = Path.GetDirectoryName(fullPath);
                    var baseUri = new Uri(directory.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal)
                        ? directory
                        : directory + Path.DirectorySeparatorChar);
                    bool loaded = await import.LoadFile(fullPath, baseUri, ImportSettings);
                    if (!loaded)
                    {
                        result.Warnings.Add(PlayerText.F("player.warn.gltfRead", ("asset", asset)));
                        continue;
                    }

                    bool instantiated = await import.InstantiateMainSceneAsync(template.Root);
                    if (!instantiated)
                    {
                        result.Warnings.Add(PlayerText.F("player.warn.gltfInstantiate", ("asset", asset)));
                        continue;
                    }

                    template.Loaded = true;
                    result.ImportedAssets++;
                    if (_package.Scene.Look != null)
                    {
                        result.ToonMaterials += SceneToonMaterials.Apply(
                            template.Root, _package.Scene.Look, _package.Scene.Environment,
                            result.Warnings);
                    }
                }
                catch (Exception ex)
                {
                    result.Warnings.Add(PlayerText.F("player.warn.gltfImport",
                        ("asset", asset), ("message", ex.Message)));
                }
            }
        }

        // ---- instances ------------------------------------------------------

        private void BuildInstances(SceneBuildResult result)
        {
            if (_package.Scene == null || _package.Scene.Instances == null) return;
            for (int i = 0; i < _package.Scene.Instances.Count; i++)
            {
                var instance = _package.Scene.Instances[i];
                if (instance == null) continue;
                string id = string.IsNullOrEmpty(instance.Id) ? "instance_" + i : instance.Id;
                EnsureInstance(instance, id, result);
            }
        }

        private Transform EnsureInstance(SceneInstance instance, string id, SceneBuildResult result)
        {
            string key = string.IsNullOrEmpty(instance.Id) ? id : instance.Id;
            Transform existing;
            if (result.Instances.TryGetValue(key, out existing)) return existing;
            if (!_visiting.Add(key))
            {
                result.Warnings.Add(PlayerText.F("player.warn.parentCycle", ("key", key)));
                return null;
            }

            var go = new GameObject(key);
            Transform transform = go.transform;
            Transform parent = null;
            if (!string.IsNullOrEmpty(instance.Parent))
            {
                SceneInstance parentInstance = FindInstance(instance.Parent);
                if (parentInstance == null)
                {
                    result.Warnings.Add(PlayerText.F("player.warn.parentMissing",
                        ("parent", instance.Parent), ("key", key)));
                }
                else
                {
                    parent = EnsureInstance(parentInstance, instance.Parent, result);
                    if (parent == null) result.Warnings.Add(PlayerText.F("player.warn.parentFailed", ("key", key)));
                }
            }

            transform.SetParent(parent != null ? parent : result.Root, false);
            transform.localPosition = ToVector(instance.Pos, 0f);
            transform.localRotation = RotationFromEuler(instance.RotEulerDeg);
            transform.localScale = ToVector(instance.Scale, 1f);
            result.Instances[key] = transform;
            result.Pivots[key] = transform.position;
            if (!string.IsNullOrEmpty(instance.Role)) result.Roles[key] = instance.Role;

            BuildInstanceContent(instance, transform, result);

            go.SetActive(instance.Visible);
            _visiting.Remove(key);
            return transform;
        }

        private void BuildInstanceContent(SceneInstance instance, Transform instanceRoot, SceneBuildResult result)
        {
            // A camera rig marks where a room camera lives. Drawing a volume there puts geometry
            // inside the camera's own near plane; the real camera is created by RoomCameraRig.
            string rigName = instance.Node ?? instance.Id ?? string.Empty;
            if (rigName.IndexOf("CameraRig", StringComparison.OrdinalIgnoreCase) >= 0 ||
                string.Equals(instance.Id, "cam_rig", StringComparison.OrdinalIgnoreCase))
                return;

            bool cloned = false;
            if (!string.IsNullOrEmpty(instance.Asset))
            {
                AssetTemplate template;
                if (_templates.TryGetValue(instance.Asset, out template) && template.Loaded)
                {
                    Transform node = FindNode(template.Root, instance.Node);
                    if (node != null)
                    {
                        GameObject clone = UnityEngine.Object.Instantiate(node.gameObject, instanceRoot, false);
                        clone.name = node.name;
                        clone.SetActive(true);
                        cloned = HasRenderer(clone.transform);
                        if (!cloned)
                        {
                            // A node tree without meshes is legal data; add a readable volume.
                            UnityEngine.Object.Destroy(clone);
                            CreateProxy(instance, instanceRoot, result);
                        }
                    }
                }
            }

            if (!cloned && instanceRoot.childCount == 0)
                CreateProxy(instance, instanceRoot, result);

            ApplyMaterialOverrides(instance, instanceRoot);
        }

        private void ApplyMaterialOverrides(SceneInstance instance, Transform root)
        {
            if (instance.MaterialOverrides == null || instance.MaterialOverrides.Count == 0) return;
            foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                // Use shared materials as the source. renderer.materials clones every slot on access;
                // destroying those clones left the renderer pointing at dead materials (URP magenta).
                Material[] materials = renderer.sharedMaterials;
                bool changed = false;
                for (int slot = 0; slot < materials.Length; slot++)
                {
                    Material material = materials[slot];
                    if (material == null) continue;
                    foreach (var over in instance.MaterialOverrides)
                    {
                        if (over == null || string.IsNullOrEmpty(over.Node)) continue;
                        if (!Matches(over.Node, renderer.gameObject.name) &&
                            !Matches(over.Node, material.name) &&
                            !Matches(over.Node, instance.Id) &&
                            !Matches(over.Node, instance.Node)) continue;
                        material = new Material(material);
                        ApplyOverride(material, over);
                        materials[slot] = material;
                        changed = true;
                    }
                }
                if (changed) renderer.sharedMaterials = materials;
            }
        }

        private static bool Matches(string expected, string actual)
        {
            return string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase);
        }

        private static void ApplyOverride(Material material, MaterialOverrideDef over)
        {
            if (!string.IsNullOrEmpty(over.BaseColor) && material.HasProperty("_BaseColor"))
            {
                // Authored colours are sRGB like every other colour in the scene document; the
                // material holds linear values (the glTF factors it was built from are linear).
                // Skipping this conversion made authored colours render roughly a gamma too bright.
                Color baseColor;
                if (ColorUtil.TryParse(over.BaseColor, out baseColor))
                    material.SetColor("_BaseColor", ColorUtil.ToLinear(baseColor));
            }
            if (!string.IsNullOrEmpty(over.EmissiveColor))
            {
                Color emissive = ColorUtil.Parse(over.EmissiveColor, Color.black);
                float intensity = over.EmissiveIntensity.HasValue ? over.EmissiveIntensity.Value : 1f;
                if (material.HasProperty("_EmissionColor"))
                {
                    material.EnableKeyword("_EMISSION");
                    Color linear = ColorUtil.ToLinear(emissive);
                    // The toon shader keeps colour and strength in separate properties;
                    // URP Lit expects the strength folded into the HDR colour.
                    if (material.HasProperty("_EmissionIntensity"))
                    {
                        material.SetColor("_EmissionColor", linear);
                        material.SetFloat("_EmissionIntensity",
                            over.EmissiveIntensity.HasValue ? over.EmissiveIntensity.Value : 1f);
                    }
                    else
                    {
                        material.SetColor("_EmissionColor", linear * intensity);
                    }
                }
            }
            if (over.Roughness.HasValue && material.HasProperty("_Smoothness"))
                material.SetFloat("_Smoothness", Mathf.Clamp01(1f - over.Roughness.Value));
            if (over.Metallic.HasValue && material.HasProperty("_Metallic"))
                material.SetFloat("_Metallic", Mathf.Clamp01(over.Metallic.Value));
        }

        // ---- proxies --------------------------------------------------------

        private sealed class ProxySpec
        {
            public Vector3 Size;
            public Color Color;
            public bool CenterAnchored;
        }

        private static ProxySpec Spec(float width, float height, float depth, Color color, bool centerAnchored = false)
        {
            return new ProxySpec { Size = new Vector3(width, height, depth), Color = color, CenterAnchored = centerAnchored };
        }

        private static ProxySpec ProxyFor(SceneInstance instance)
        {
            string node = ((instance.Node ?? instance.Id) ?? string.Empty).ToLowerInvariant();
            if (node.Contains("room") && node.Contains("shell")) return Spec(5.8f, 0.08f, 4.6f, Rgb(45, 39, 34), true);
            if (node.Contains("deskchair") || node.Contains("chair")) return Spec(0.62f, 0.95f, 0.62f, Rgb(78, 92, 110));
            if (node.Contains("deskpc") || node.Contains("computer")) return Spec(0.72f, 0.46f, 0.08f, Rgb(48, 62, 80));
            if (node.Contains("pckeyboard")) return Spec(0.45f, 0.035f, 0.16f, Rgb(60, 68, 80));
            if (node.Contains("mouse")) return Spec(0.08f, 0.035f, 0.12f, Rgb(72, 80, 92));
            if (node.Contains("pencup") || node.Contains("cup")) return Spec(0.12f, 0.16f, 0.12f, Rgb(190, 124, 96));
            if (node.Contains("headphone")) return Spec(0.2f, 0.18f, 0.12f, Rgb(64, 72, 84));
            if (node.Contains("floorlamp")) return Spec(0.3f, 1.7f, 0.3f, Rgb(181, 140, 90));
            if (node.Contains("desklamp") || node.Contains("lamp")) return Spec(0.28f, 0.6f, 0.28f, Rgb(189, 141, 88));
            if (node.Contains("tray")) return Spec(0.4f, 0.03f, 0.26f, Rgb(84, 74, 62));
            if (node.Contains("bookshelf")) return Spec(1.5f, 2.0f, 0.4f, Rgb(110, 76, 52));
            if (node.Contains("book")) return Spec(0.08f, 0.22f, 0.16f, Rgb(127, 84, 76));
            if (node.Contains("plantsmall")) return Spec(0.45f, 0.8f, 0.45f, Rgb(81, 125, 88));
            if (node.Contains("plantlarge") || node.Contains("plant")) return Spec(0.7f, 1.5f, 0.7f, Rgb(66, 107, 74));
            if (node.Contains("sofa")) return Spec(2.4f, 0.8f, 0.95f, Rgb(126, 92, 77));
            if (node.Contains("cushion")) return Spec(0.45f, 0.4f, 0.2f, Rgb(164, 114, 102));
            if (node.Contains("window")) return Spec(1.8f, 1.3f, 0.08f, Rgb(82, 130, 172), true);
            if (node.Contains("curtain")) return Spec(0.7f, 2.4f, 0.08f, Rgb(90, 99, 115), true);
            if (node.Contains("rug")) return Spec(3.0f, 0.02f, 2.4f, Rgb(93, 76, 108));
            if (node.Contains("keyboardinstrument") || node.Contains("piano")) return Spec(1.4f, 0.75f, 0.45f, Rgb(74, 84, 99));
            if (node.Contains("bench")) return Spec(1.4f, 0.45f, 0.45f, Rgb(110, 92, 70));
            if (node.Contains("sheetmusic")) return Spec(0.4f, 0.02f, 0.3f, Rgb(208, 205, 194));
            if (node.Contains("pictureframe") || node.Contains("picture")) return Spec(0.6f, 0.8f, 0.06f, Rgb(121, 100, 78), true);
            if (node.Contains("camerarig")) return Spec(0.3f, 0.3f, 0.3f, Rgb(86, 194, 232), true);
            if (node.Contains("desk") || node.Contains("table")) return Spec(1.8f, 0.74f, 0.9f, Rgb(125, 86, 58));
            return Spec(0.5f, 0.5f, 0.5f, Rgb(88, 98, 111));
        }

        private void CreateProxy(SceneInstance instance, Transform parent, SceneBuildResult result)
        {
            ProxySpec spec = ProxyFor(instance);
            Color color = spec.Color;
            float roughness = 0.55f;
            float metallic = 0f;
            if (instance.MaterialOverrides != null)
            {
                foreach (var over in instance.MaterialOverrides)
                {
                    if (over == null) continue;
                    if (!string.IsNullOrEmpty(over.BaseColor)) color = ColorUtil.Parse(over.BaseColor, color);
                    if (over.Roughness.HasValue) roughness = over.Roughness.Value;
                    if (over.Metallic.HasValue) metallic = over.Metallic.Value;
                }
            }

            GameObject cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.name = "Proxy";
            Collider collider = cube.GetComponent<Collider>();
            if (collider != null) UnityEngine.Object.Destroy(collider);
            cube.transform.SetParent(parent, false);
            cube.transform.localScale = spec.Size;
            cube.transform.localPosition = new Vector3(0f, spec.CenterAnchored ? 0f : spec.Size.y * 0.5f, 0f);

            Material material = MaterialLibrary.CreateLit("AIRoomProxy", color, 1f - roughness, metallic);
            if (material != null) cube.GetComponent<Renderer>().sharedMaterial = material;
            result.Proxies++;
        }

        // ---- lights and environment ----------------------------------------

        private void BuildLights(SceneBuildResult result)
        {
            SceneDefinition scene = _package.Scene;
            if (scene == null) return;
            if (scene.Environment != null)
            {
                Color ambient = ColorUtil.Parse(scene.Environment.AmbientColor, Rgb(32, 36, 46));
                float intensity = scene.Environment.AmbientIntensity.HasValue ? scene.Environment.AmbientIntensity.Value : 0.35f;
                RenderSettings.ambientMode = AmbientMode.Flat;
                RenderSettings.ambientLight = ColorUtil.ToLinear(ambient) * Mathf.Max(0f, intensity);
                if (!string.IsNullOrEmpty(scene.Environment.Sky))
                    result.Warnings.Add(PlayerText.F("player.warn.sky", ("sky", scene.Environment.Sky)));
            }

            if (scene.Lights == null) return;
            var lightsRoot = new GameObject("Lights");
            lightsRoot.transform.SetParent(result.Root, false);
            int created = 0;
            foreach (var definition in scene.Lights)
            {
                if (definition == null || string.Equals(definition.Type, SceneLightTypes.Ambient, StringComparison.Ordinal))
                    continue;
                var go = new GameObject(string.IsNullOrEmpty(definition.Id) ? "Light" : definition.Id);
                go.transform.SetParent(lightsRoot.transform, false);
                var light = go.AddComponent<Light>();
                light.type = ToLightType(definition.Type);
                light.color = ColorUtil.ToLinear(ColorUtil.Parse(definition.ColorSrgb, Rgb(255, 224, 168)));
                light.intensity = definition.Intensity.HasValue ? definition.Intensity.Value : 1f;
                light.shadows = definition.Shadows ? LightShadows.Soft : LightShadows.None;
                if (definition.Shadows) result.ShadowCastingLights.Add(light);
                go.transform.localPosition = ToVector(definition.Pos, 0f);
                if (definition.RotEulerDeg != null)
                    go.transform.localRotation = RotationFromEuler(definition.RotEulerDeg);
                if (definition.LookAt != null)
                    go.transform.LookAt(ToVector(definition.LookAt, 0f), Vector3.up);
                if (definition.RangeM.HasValue) light.range = definition.RangeM.Value;
                if (definition.SpotAngleDeg.HasValue) light.spotAngle = definition.SpotAngleDeg.Value;
                created++;
            }

            if (created > 8)
                result.Warnings.Add(PlayerText.F("player.warn.lightBudget", ("count", created)));
        }

        private static LightType ToLightType(string type)
        {
            if (string.Equals(type, SceneLightTypes.Directional, StringComparison.Ordinal)) return LightType.Directional;
            if (string.Equals(type, SceneLightTypes.Point, StringComparison.Ordinal)) return LightType.Point;
            if (string.Equals(type, SceneLightTypes.Spot, StringComparison.Ordinal)) return LightType.Spot;
            return LightType.Point;
        }

        private void BuildEnvironment(SceneBuildResult result)
        {
            if (_package.Scene == null || _package.Scene.Environment == null) return;
            var environment = _package.Scene.Environment;
            if (environment.Fog == null) return;
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.Exponential;
            RenderSettings.fogDensity = environment.Fog.Density.HasValue ? environment.Fog.Density.Value : 0.02f;
            RenderSettings.fogColor = ColorUtil.ToLinear(ColorUtil.Parse(environment.Fog.Color, Rgb(11, 13, 18)));
        }

        // ---- helpers --------------------------------------------------------

        private SceneInstance FindInstance(string id)
        {
            if (_package.Scene == null || _package.Scene.Instances == null) return null;
            foreach (var instance in _package.Scene.Instances)
                if (instance != null && string.Equals(instance.Id, id, StringComparison.Ordinal)) return instance;
            return null;
        }

        private static Transform FindNode(Transform templateRoot, string path)
        {
            if (string.IsNullOrEmpty(path)) return templateRoot;
            string[] parts = path.Split('/');
            Transform current = FindDescendant(templateRoot, parts[0]);
            for (int i = 1; current != null && i < parts.Length; i++)
            {
                Transform next = null;
                for (int child = 0; child < current.childCount; child++)
                {
                    if (string.Equals(current.GetChild(child).name, parts[i], StringComparison.Ordinal))
                    {
                        next = current.GetChild(child);
                        break;
                    }
                }
                current = next;
            }
            return current;
        }

        private static Transform FindDescendant(Transform root, string name)
        {
            if (string.Equals(root.name, name, StringComparison.Ordinal)) return root;
            for (int i = 0; i < root.childCount; i++)
            {
                Transform found = FindDescendant(root.GetChild(i), name);
                if (found != null) return found;
            }
            return null;
        }

        private static bool HasRenderer(Transform root)
        {
            return root.GetComponentInChildren<Renderer>(true) != null;
        }

        internal static Quaternion RotationFromEuler(float[] euler)
        {
            if (euler == null || euler.Length < 3) return Quaternion.identity;
            // scene-composition.md: apply Y, then X, then Z.
            return Quaternion.AngleAxis(euler[2], Vector3.forward)
                   * Quaternion.AngleAxis(euler[0], Vector3.right)
                   * Quaternion.AngleAxis(euler[1], Vector3.up);
        }

        private static Vector3 ToVector(float[] values, float fallback)
        {
            if (values == null || values.Length < 3) return new Vector3(fallback, fallback, fallback);
            return new Vector3(values[0], values[1], values[2]);
        }

        private static Vector3 ToVector(float[] values, Vector3 fallback)
        {
            if (values == null || values.Length < 3) return fallback;
            return new Vector3(values[0], values[1], values[2]);
        }

        private static Color Rgb(int r, int g, int b)
        {
            return new Color(r / 255f, g / 255f, b / 255f, 1f);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var import in _imports)
            {
                try { import.Dispose(); }
                catch (Exception) { }
            }
            _imports.Clear();
        }

        private sealed class AssetTemplate
        {
            public string Asset;
            public Transform Root;
            public bool Loaded;
        }
    }

    internal static class ColorUtil
    {
        public static Color Parse(string text, Color fallback)
        {
            Color color;
            return TryParse(text, out color) ? color : fallback;
        }

        public static bool TryParse(string text, out Color color)
        {
            color = default(Color);
            if (string.IsNullOrEmpty(text)) return false;
            string value = text[0] == '#' ? text.Substring(1) : text;
            if (value.Length != 6 && value.Length != 8) return false;
            int r, g, b;
            if (!int.TryParse(value.Substring(0, 2), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out r) ||
                !int.TryParse(value.Substring(2, 2), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out g) ||
                !int.TryParse(value.Substring(4, 2), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out b))
                return false;
            float alpha = 1f;
            if (value.Length == 8)
            {
                int a;
                if (int.TryParse(value.Substring(6, 2), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out a))
                    alpha = a / 255f;
            }
            color = new Color(r / 255f, g / 255f, b / 255f, alpha);
            return true;
        }

        public static Color ToLinear(Color color)
        {
            return QualitySettings.activeColorSpace == ColorSpace.Linear ? color.linear : color;
        }
    }
}
