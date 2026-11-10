using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace AIRoom.Unity.Editor
{
    /// <summary>
    /// Builds the standalone playback player. Batch entry:
    ///   Unity.exe -batchmode -projectPath unity/AIRoom.Unity -executeMethod AIRoom.Unity.Editor.BuildPlayer.BuildWindows -quit
    /// </summary>
    public static class BuildPlayer
    {
        private const string ScenePath = "Assets/AIRoom.Unity.Runtime/Scenes/Playback.unity";
        private const string OutputPath = "Builds/Windows/AIRoomPlayer.exe";
        private const string ProxyMaterialDirectory = "Assets/AIRoom.Unity.Runtime/Resources";
        private const string ProxyMaterialPath = ProxyMaterialDirectory + "/AIRoomProxy.mat";
        private const string EmissiveProbePath = ProxyMaterialDirectory + "/AIRoomEmissive.mat";

        [MenuItem("AIRoom/Build Playback Player")]
        public static void BuildWindows()
        {
            EnsurePlaybackScene();
            EnsureProxyMaterial();
            EnsureEmissiveMaterial();
            EnsureGltfShaders();
            EnsureWindowsGraphicsApi();
            PlayerSettings.runInBackground = true;
            PlayerSettings.resizableWindow = true;
            PlayerSettings.defaultScreenWidth = 1280;
            PlayerSettings.defaultScreenHeight = 720;
            PlayerSettings.companyName = "AIRoom";
            PlayerSettings.productName = "AIRoom Player";
            // --stats reports CPU/GPU frame time through FrameTimingManager; without this the
            // player build has no timing data (ProjectSettings value is also committed).
            PlayerSettings.enableFrameTimingStats = true;
            // Unity 6 lets Personal builds drop the splash; the player opens straight into the room.
            PlayerSettings.SplashScreen.show = false;

            string output = Path.GetFullPath(OutputPath);
            Directory.CreateDirectory(Path.GetDirectoryName(output));
            var options = new BuildPlayerOptions
            {
                scenes = new[] { ScenePath },
                locationPathName = output,
                target = BuildTarget.StandaloneWindows64,
                options = BuildOptions.None
            };

            UnityEditor.Build.Reporting.BuildReport report = BuildPipeline.BuildPlayer(options);
            var summary = report.summary;
            if (summary.result != UnityEditor.Build.Reporting.BuildResult.Succeeded)
            {
                Debug.LogError("AIRoom Player build failed: " + summary.result + " errors=" + summary.totalErrors);
                if (Application.isBatchMode) EditorApplication.Exit(1);
                return;
            }

            Debug.Log("AIRoom Player built: " + output + " size=" + summary.totalSize + " bytes");
            if (Application.isBatchMode) EditorApplication.Exit(0);
        }

        /// <summary>
        /// Pins Windows players to D3D11. Unity 6000.3.28f1's D3D12 backend crashes in
        /// D3D12Core.dll (0xc0000005) while tearing down the device on quit: the capture is
        /// written, the window closes, then Windows reports an application error. D3D11 quits
        /// cleanly, and nothing in the player needs a D3D12-only feature.
        /// </summary>
        private static void EnsureWindowsGraphicsApi()
        {
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64,
                new[] { GraphicsDeviceType.Direct3D11 });
        }

        private static void EnsurePlaybackScene()
        {
            if (File.Exists(ScenePath)) return;
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            Directory.CreateDirectory(Path.GetDirectoryName(ScenePath));
            EditorSceneManager.SaveScene(scene, ScenePath);
            AssetDatabase.Refresh();
        }

        /// <summary>
        /// A Resources material keeps URP/Lit in the player build. Runtime-created materials cannot
        /// reference a stripped shader, and the sample scene has no authored materials of its own.
        /// </summary>
        private static void EnsureProxyMaterial()
        {
            if (AssetDatabase.LoadAssetAtPath<Material>(ProxyMaterialPath) != null) return;
            Shader shader = Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null)
            {
                Debug.LogError("URP/Lit shader is missing; cannot create the proxy material.");
                if (Application.isBatchMode) EditorApplication.Exit(1);
                return;
            }

            Directory.CreateDirectory(ProxyMaterialDirectory);
            var material = new Material(shader) { name = "AIRoomProxy" };
            AssetDatabase.CreateAsset(material, ProxyMaterialPath);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
        }

        /// <summary>
        /// A Resources material that uses the glTF shader with emission enabled. Without a
        /// material like this in the build, the shader variant for the _EMISSIVE keyword is
        /// stripped, so screens, LEDs and window glow import as flat, unlit surfaces.
        /// </summary>
        private static void EnsureEmissiveMaterial()
        {
            if (AssetDatabase.LoadAssetAtPath<Material>(EmissiveProbePath) != null) return;
            Shader shader = Shader.Find("Shader Graphs/glTF-pbrMetallicRoughness");
            if (shader == null)
            {
                Debug.LogError("glTF pbr shader is missing; cannot create the emissive probe material.");
                if (Application.isBatchMode) EditorApplication.Exit(1);
                return;
            }

            var material = new Material(shader) { name = "AIRoomEmissive" };
            if (material.HasProperty("emissiveFactor")) material.SetColor("emissiveFactor", Color.white);
            material.EnableKeyword("_EMISSIVE");
            AssetDatabase.CreateAsset(material, EmissiveProbePath);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
        }

        /// <summary>
        /// glTFast and UniVRM resolve their shaders by name at runtime, so the player build strips
        /// them as unreferenced and imported meshes turn magenta. Add them to the always included
        /// list through the serialized API so the references are always valid.
        /// </summary>
        private static void EnsureGltfShaders()
        {
            string[] required =
            {
                "Shader Graphs/glTF-pbrMetallicRoughness",
                "Shader Graphs/glTF-unlit",
                "Universal Render Pipeline/Lit",
                "Universal Render Pipeline/Unlit",
                "AIRoom/Toon",
                "AIRoom/MToonURP"
            };
            string[] optional =
            {
                // UniVRM's URP importer uses this for glTF unlit materials (hair, eyes).
                "UniGLTF/UniUnlit"
            };

            var settings = GraphicsSettings.GetGraphicsSettings();
            var serialized = new SerializedObject(settings);
            SerializedProperty list = serialized.FindProperty("m_AlwaysIncludedShaders");
            if (list == null)
            {
                Debug.LogError("GraphicsSettings has no m_AlwaysIncludedShaders list.");
                if (Application.isBatchMode) EditorApplication.Exit(1);
                return;
            }

            var present = new HashSet<Object>();
            for (int i = 0; i < list.arraySize; i++)
            {
                Object item = list.GetArrayElementAtIndex(i).objectReferenceValue;
                if (item != null) present.Add(item);
            }

            bool changed = false;
            foreach (string name in required)
            {
                Shader shader = Shader.Find(name);
                if (shader == null)
                {
                    Debug.LogError("Runtime shader is missing in the editor: " + name);
                    if (Application.isBatchMode) EditorApplication.Exit(1);
                    return;
                }
                if (!present.Add(shader)) continue;
                list.InsertArrayElementAtIndex(list.arraySize);
                list.GetArrayElementAtIndex(list.arraySize - 1).objectReferenceValue = shader;
                changed = true;
            }

            foreach (string name in optional)
            {
                Shader shader = Shader.Find(name);
                if (shader == null)
                {
                    Debug.LogWarning("AIRoom: optional runtime shader is missing: " + name);
                    continue;
                }
                if (!present.Add(shader)) continue;
                list.InsertArrayElementAtIndex(list.arraySize);
                list.GetArrayElementAtIndex(list.arraySize - 1).objectReferenceValue = shader;
                changed = true;
            }

            if (!changed) return;
            serialized.ApplyModifiedProperties();
            AssetDatabase.SaveAssets();
            Debug.Log("AIRoom: added runtime shaders to Always Included Shaders.");
        }
    }
}
