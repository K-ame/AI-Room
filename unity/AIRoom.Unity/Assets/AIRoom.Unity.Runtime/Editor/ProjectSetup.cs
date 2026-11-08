using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace AIRoom.Unity.Editor
{
    /// <summary>
    /// Creates the URP assets and a self-contained toon showcase room.
    /// Run from the menu (AIRoom > Setup Toon Showcase) or in batch mode:
    /// Unity.exe -projectPath ... -executeMethod AIRoom.Unity.Editor.ProjectSetup.Setup -quit
    /// </summary>
    public static class ProjectSetup
    {
        private const string RuntimeRoot = "Assets/AIRoom.Unity.Runtime";
        private const string SettingsRoot = RuntimeRoot + "/Settings";
        private const string MaterialsRoot = RuntimeRoot + "/Materials";
        private const string ScenesRoot = RuntimeRoot + "/Scenes";
        private const string ShaderPath = RuntimeRoot + "/Shaders/AIRoomToon.shader";
        private const string ScenePath = ScenesRoot + "/ToonShowcase.unity";

        [MenuItem("AIRoom/Setup Toon Showcase")]
        public static void Setup()
        {
            EnsureFolder(RuntimeRoot);
            EnsureFolder(SettingsRoot);
            EnsureFolder(MaterialsRoot);
            EnsureFolder(ScenesRoot);
            EnsureFolder(RuntimeRoot + "/Resources");
            EnsureFolder(RuntimeRoot + "/Resources/Looks");

            PlayerSettings.colorSpace = ColorSpace.Linear;
            PlayerSettings.productName = "AIRoom";
            PlayerSettings.companyName = "AIRoom";

            // The toon shader owns ambient fill. Keep Unity's probe from adding
            // a second, uncontrolled ambient term on top of the look profile.
            RenderSettings.ambientMode = AmbientMode.Flat;
            RenderSettings.ambientLight = Color.black;
            RenderSettings.fog = false;

            Shader shader = AssetDatabase.LoadAssetAtPath<Shader>(ShaderPath);
            if (shader == null)
            {
                Debug.LogError("AIRoom toon shader not found at " + ShaderPath);
                return;
            }

            SetupPipeline();
            BuildShowcase(shader);

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            Debug.Log("AIRoom toon showcase is ready: " + ScenePath);
        }

        private static void SetupPipeline()
        {
            string rendererPath = SettingsRoot + "/AIRoomRenderer.asset";
            string pipelinePath = SettingsRoot + "/AIRoomURP.asset";
            if (AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(pipelinePath) != null)
            {
                return;
            }

            var renderer = ScriptableObject.CreateInstance<UniversalRendererData>();
            renderer.postProcessData = AssetDatabase.LoadAssetAtPath<PostProcessData>(
                "Packages/com.unity.render-pipelines.universal/Runtime/Data/PostProcessData.asset");
            AssetDatabase.CreateAsset(renderer, rendererPath);

            UniversalRenderPipelineAsset pipeline = UniversalRenderPipelineAsset.Create(renderer);
            pipeline.shadowDistance = 30f;
            pipeline.msaaSampleCount = 4;
            AssetDatabase.CreateAsset(pipeline, pipelinePath);

            GraphicsSettings.defaultRenderPipeline = pipeline;
            QualitySettings.renderPipeline = pipeline;
        }

        private static void BuildShowcase(Shader shader)
        {
            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var root = new GameObject("ToonShowcase");

            var materials = new List<Material>();
            Material floor = Material(shader, materials, "M_Floor", "#C9B69E");
            Material wall = Material(shader, materials, "M_Wall", "#E8DED2");
            Material sideWall = Material(shader, materials, "M_SideWall", "#DCCFC0");
            Material ceiling = Material(shader, materials, "M_Ceiling", "#F0E8DE");
            Material wood = Material(shader, materials, "M_Wood", "#8B5E3C");
            Material chair = Material(shader, materials, "M_Chair", "#5A4B86");
            Material rug = Material(shader, materials, "M_Rug", "#7B5F92");
            Material frame = Material(shader, materials, "M_Frame", "#3A2E3F");
            Material art = Material(shader, materials, "M_Art", "#D98C7A");
            Material window = Material(shader, materials, "M_Window", "#1A2C48", "#27466F", 0.8f);
            Material lampShade = Material(shader, materials, "M_LampShade", "#F2C14E", "#FFB347");
            Material lampGlow = Material(shader, materials, "M_LampGlow", "#FFE2B8", "#FFD08A");
            Material bookRed = Material(shader, materials, "M_BookRed", "#B5485D");
            Material bookBlue = Material(shader, materials, "M_BookBlue", "#4B6FA8");
            Material bookGreen = Material(shader, materials, "M_BookGreen", "#5A8A6A");
            Material bookCream = Material(shader, materials, "M_BookCream", "#E8D5A8");

            BuildRoom(root.transform, floor, wall, sideWall, ceiling, frame, art, window);

            BuildDesk(root.transform, wood, lampShade, lampGlow, bookRed, bookBlue, bookGreen, bookCream);
            BuildChair(root.transform, chair);
            Box(root.transform, "Rug", new Vector3(0.4f, 0.02f, 1.3f), new Vector3(3.6f, 0.02f, 2.6f), rug);
            BuildPlant(root.transform, frame, bookGreen);

            var cameraObject = new GameObject("ShowcaseCamera");
            cameraObject.transform.SetParent(root.transform, false);
            cameraObject.tag = "MainCamera";
            var camera = cameraObject.AddComponent<Camera>();
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Hex("#17141F");
            camera.fieldOfView = 42f;
            camera.nearClipPlane = 0.1f;
            camera.farClipPlane = 60f;
            cameraObject.AddComponent<UniversalAdditionalCameraData>().renderPostProcessing = true;
            var orbit = cameraObject.AddComponent<OrbitCamera>();
            // Save the scene with the intended pose so the Game view is framed
            // correctly before Play as well as at runtime.
            orbit.SnapToPose();

            var sunObject = new GameObject("Warm Sun");
            sunObject.transform.SetParent(root.transform, false);
            sunObject.transform.rotation = Quaternion.Euler(48f, -32f, 0f);
            var sun = sunObject.AddComponent<Light>();
            sun.type = LightType.Directional;
            sun.color = Hex("#FFF3E2");
            sun.intensity = 1.05f;
            sun.shadows = LightShadows.Soft;

            var lampObject = new GameObject("Desk Lamp Light");
            lampObject.transform.SetParent(root.transform, false);
            lampObject.transform.position = new Vector3(1.85f, 1.55f, 2.4f);
            var lamp = lampObject.AddComponent<Light>();
            lamp.type = LightType.Point;
            lamp.color = Hex("#FFD9AE");
            lamp.intensity = 2.0f;
            lamp.range = 4.5f;
            lamp.shadows = LightShadows.Soft;

            var volumeObject = new GameObject("Post FX");
            volumeObject.transform.SetParent(root.transform, false);
            var volume = volumeObject.AddComponent<Volume>();
            volume.isGlobal = true;
            volume.sharedProfile = CreatePostProfile();

            var applier = root.AddComponent<ToonLookApplier>();
            applier.materials = materials.ToArray();
            TextAsset warm = AssetDatabase.LoadAssetAtPath<TextAsset>(RuntimeRoot + "/Resources/Looks/warm_studio.json");
            if (warm != null)
            {
                applier.look = LookProfile.FromJson(warm.text);
            }
            applier.Apply();

            var switcher = root.AddComponent<ToonLookSwitcher>();
            switcher.applier = applier;

            EditorSceneManager.SaveScene(scene, ScenePath);
            EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(ScenePath, true) };
        }

        private static void BuildRoom(
            Transform parent, Material floor, Material wall, Material sideWall,
            Material ceiling, Material frame, Material art, Material window)
        {
            Box(parent, "Floor", new Vector3(0f, -0.1f, 0f), new Vector3(8f, 0.2f, 8f), floor);
            Box(parent, "Back Wall", new Vector3(0f, 2f, 4f), new Vector3(8f, 4f, 0.2f), wall);
            Box(parent, "Left Wall", new Vector3(-4f, 2f, 0f), new Vector3(0.2f, 4f, 8f), sideWall);
            Box(parent, "Right Wall", new Vector3(4f, 2f, 0f), new Vector3(0.2f, 4f, 8f), sideWall);
            GameObject ceilingObject = Box(parent, "Ceiling", new Vector3(0f, 4f, 0f), new Vector3(8f, 0.2f, 8f), ceiling);
            ceilingObject.GetComponent<Renderer>().shadowCastingMode = ShadowCastingMode.Off;

            Box(parent, "Window", new Vector3(0.8f, 2.3f, 3.86f), new Vector3(2.6f, 1.7f, 0.04f), window);
            Box(parent, "Window Top", new Vector3(0.8f, 3.2f, 3.82f), new Vector3(2.9f, 0.12f, 0.12f), frame);
            Box(parent, "Window Bottom", new Vector3(0.8f, 1.4f, 3.82f), new Vector3(2.9f, 0.12f, 0.12f), frame);
            Box(parent, "Window Left", new Vector3(-0.62f, 2.3f, 3.82f), new Vector3(0.12f, 1.9f, 0.12f), frame);
            Box(parent, "Window Right", new Vector3(2.22f, 2.3f, 3.82f), new Vector3(0.12f, 1.9f, 0.12f), frame);
            Box(parent, "Window Mullion", new Vector3(0.8f, 2.3f, 3.82f), new Vector3(0.08f, 1.7f, 0.1f), frame);

            Box(parent, "Art Frame", new Vector3(-2.3f, 2.45f, 3.84f), new Vector3(1.05f, 1.25f, 0.08f), frame);
            Box(parent, "Art Canvas", new Vector3(-2.3f, 2.45f, 3.79f), new Vector3(0.86f, 1.05f, 0.03f), art);
        }

        private static void BuildDesk(
            Transform parent, Material wood, Material lampShade, Material lampGlow,
            Material bookRed, Material bookBlue, Material bookGreen, Material bookCream)
        {
            Box(parent, "Desk Top", new Vector3(1f, 0.85f, 2.6f), new Vector3(2.6f, 0.12f, 1.2f), wood);
            Box(parent, "Desk Leg A", new Vector3(-0.15f, 0.4f, 2.1f), new Vector3(0.12f, 0.8f, 0.12f), wood);
            Box(parent, "Desk Leg B", new Vector3(2.15f, 0.4f, 2.1f), new Vector3(0.12f, 0.8f, 0.12f), wood);
            Box(parent, "Desk Leg C", new Vector3(-0.15f, 0.4f, 3.1f), new Vector3(0.12f, 0.8f, 0.12f), wood);
            Box(parent, "Desk Leg D", new Vector3(2.15f, 0.4f, 3.1f), new Vector3(0.12f, 0.8f, 0.12f), wood);

            Cylinder(parent, "Lamp Base", new Vector3(1.9f, 0.94f, 2.45f), new Vector3(0.28f, 0.03f, 0.28f), lampShade);
            Cylinder(parent, "Lamp Stem", new Vector3(1.9f, 1.22f, 2.45f), new Vector3(0.05f, 0.3f, 0.05f), lampShade);
            Cylinder(parent, "Lamp Shade", new Vector3(1.85f, 1.58f, 2.4f), new Vector3(0.35f, 0.18f, 0.35f), lampShade);
            Sphere(parent, "Lamp Bulb", new Vector3(1.85f, 1.53f, 2.4f), new Vector3(0.14f, 0.14f, 0.14f), lampGlow);

            Box(parent, "Book Red", new Vector3(0.1f, 0.96f, 2.55f), new Vector3(0.42f, 0.08f, 0.55f), bookRed);
            Box(parent, "Book Blue", new Vector3(0.12f, 1.05f, 2.55f), new Vector3(0.38f, 0.09f, 0.5f), bookBlue);
            Box(parent, "Book Green", new Vector3(0.65f, 0.96f, 2.7f), new Vector3(0.35f, 0.1f, 0.45f), bookGreen);
            Box(parent, "Book Cream", new Vector3(0.67f, 1.07f, 2.68f), new Vector3(0.32f, 0.07f, 0.4f), bookCream);
        }

        private static void BuildChair(Transform parent, Material chair)
        {
            var chairRoot = new GameObject("Chair");
            chairRoot.transform.SetParent(parent, false);
            chairRoot.transform.localPosition = new Vector3(0.2f, 0f, 1.65f);
            chairRoot.transform.localRotation = Quaternion.Euler(0f, -18f, 0f);

            Box(chairRoot.transform, "Seat", new Vector3(0f, 0.5f, 0f), new Vector3(0.7f, 0.12f, 0.7f), chair);
            Box(chairRoot.transform, "Back", new Vector3(0f, 0.95f, -0.32f), new Vector3(0.7f, 0.9f, 0.12f), chair);
            Box(chairRoot.transform, "Leg A", new Vector3(-0.27f, 0.22f, -0.27f), new Vector3(0.08f, 0.44f, 0.08f), chair);
            Box(chairRoot.transform, "Leg B", new Vector3(0.27f, 0.22f, -0.27f), new Vector3(0.08f, 0.44f, 0.08f), chair);
            Box(chairRoot.transform, "Leg C", new Vector3(-0.27f, 0.22f, 0.27f), new Vector3(0.08f, 0.44f, 0.08f), chair);
            Box(chairRoot.transform, "Leg D", new Vector3(0.27f, 0.22f, 0.27f), new Vector3(0.08f, 0.44f, 0.08f), chair);
        }

        private static void BuildPlant(Transform parent, Material pot, Material leaves)
        {
            Cylinder(parent, "Plant Pot", new Vector3(-3.1f, 0.3f, 3.1f), new Vector3(0.34f, 0.3f, 0.34f), pot);
            Sphere(parent, "Plant Leaves", new Vector3(-3.1f, 0.95f, 3.1f), new Vector3(0.8f, 0.9f, 0.8f), leaves);
        }

        private static VolumeProfile CreatePostProfile()
        {
            string path = SettingsRoot + "/AIRoomPostFX.asset";
            var existing = AssetDatabase.LoadAssetAtPath<VolumeProfile>(path);
            if (existing != null) return existing;

            var profile = ScriptableObject.CreateInstance<VolumeProfile>();
            AssetDatabase.CreateAsset(profile, path);

            Bloom bloom = profile.Add<Bloom>(true);
            bloom.intensity.Override(0.08f);
            bloom.threshold.Override(1.3f);
            bloom.scatter.Override(0.5f);

            ColorAdjustments color = profile.Add<ColorAdjustments>(true);
            color.postExposure.Override(0.15f);
            color.saturation.Override(8f);
            color.contrast.Override(8f);

            Tonemapping tonemapping = profile.Add<Tonemapping>(true);
            tonemapping.mode.Override(TonemappingMode.Neutral);

            AssetDatabase.SaveAssets();
            return profile;
        }

        private static Material Material(Shader shader, List<Material> list, string name, string baseColor, string emission = null, float emissionIntensity = 1.1f)
        {
            string path = MaterialsRoot + "/" + name + ".mat";
            var material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (material == null)
            {
                material = new Material(shader);
                material.name = name;
                AssetDatabase.CreateAsset(material, path);
            }

            // Re-apply on every setup so color-space fixes propagate to assets
            // created by an earlier run.
            material.SetColor("_BaseColor", Hex(baseColor));
            material.SetColor("_EmissionColor", string.IsNullOrEmpty(emission) ? Color.black : Hex(emission));
            material.SetFloat("_EmissionIntensity", string.IsNullOrEmpty(emission) ? 0f : emissionIntensity);

            list.Add(material);
            return material;
        }

        private static GameObject Box(Transform parent, string name, Vector3 position, Vector3 scale, Material material)
        {
            return Primitive(parent, PrimitiveType.Cube, name, position, scale, material);
        }

        private static GameObject Cylinder(Transform parent, string name, Vector3 position, Vector3 scale, Material material)
        {
            return Primitive(parent, PrimitiveType.Cylinder, name, position, scale, material);
        }

        private static GameObject Sphere(Transform parent, string name, Vector3 position, Vector3 scale, Material material)
        {
            return Primitive(parent, PrimitiveType.Sphere, name, position, scale, material);
        }

        private static GameObject Primitive(
            Transform parent, PrimitiveType type, string name, Vector3 position, Vector3 scale, Material material)
        {
            GameObject gameObject = GameObject.CreatePrimitive(type);
            gameObject.name = name;
            gameObject.transform.SetParent(parent, false);
            gameObject.transform.localPosition = position;
            gameObject.transform.localScale = scale;

            Collider collider = gameObject.GetComponent<Collider>();
            if (collider != null)
            {
                Object.DestroyImmediate(collider);
            }

            gameObject.GetComponent<Renderer>().sharedMaterial = material;
            return gameObject;
        }

        private static Color Hex(string html)
        {
            // Authored colors are sRGB. Shaders in a linear-color-space project
            // expect linear values; passing sRGB directly washes everything out.
            return ColorUtility.TryParseHtmlString(html, out Color color) ? color.linear : Color.magenta;
        }

        private static void EnsureFolder(string path)
        {
            if (string.IsNullOrEmpty(path) || path == "Assets" || AssetDatabase.IsValidFolder(path))
            {
                return;
            }

            string parent = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(parent))
            {
                EnsureFolder(parent.Replace('\\', '/'));
            }

            AssetDatabase.CreateFolder(parent.Replace('\\', '/'), Path.GetFileName(path));
        }
    }
}
