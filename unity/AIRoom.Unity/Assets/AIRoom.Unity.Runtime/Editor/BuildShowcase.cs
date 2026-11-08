using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace AIRoom.Unity.Editor
{
    /// <summary>
    /// Builds and captures the toon showcase so the render path can be checked
    /// without opening the editor UI. Both entries work in batch mode:
    ///   -executeMethod AIRoom.Unity.Editor.BuildShowcase.BuildWindows
    ///   -executeMethod AIRoom.Unity.Editor.BuildShowcase.Capture
    /// </summary>
    public static class BuildShowcase
    {
        private const string ScenePath = "Assets/AIRoom.Unity.Runtime/Scenes/ToonShowcase.unity";
        private const string BuildDirectory = "Builds/Windows";
        private const string ExecutableName = "AIRoomShowcase.exe";
        private const int CaptureWidth = 1600;
        private const int CaptureHeight = 900;

        [MenuItem("AIRoom/Build Windows Showcase")]
        public static void BuildWindows()
        {
            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            string buildRoot = Path.Combine(projectRoot, BuildDirectory);
            Directory.CreateDirectory(buildRoot);

            if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.StandaloneWindows64)
            {
                EditorUserBuildSettings.SwitchActiveBuildTarget(
                    BuildTargetGroup.Standalone, BuildTarget.StandaloneWindows64);
            }

            var options = new BuildPlayerOptions
            {
                scenes = new[] { ScenePath },
                locationPathName = Path.Combine(buildRoot, ExecutableName),
                target = BuildTarget.StandaloneWindows64,
                targetGroup = BuildTargetGroup.Standalone,
                options = BuildOptions.None,
            };

            BuildReport report = BuildPipeline.BuildPlayer(options);
            if (report.summary.result != BuildResult.Succeeded)
            {
                Debug.LogError("AIRoom showcase build failed: " + report.summary.result);
                if (Application.isBatchMode)
                {
                    EditorApplication.Exit(1);
                }
                return;
            }

            Debug.Log("AIRoom showcase built: " + options.locationPathName
                + " (" + report.summary.totalSize + " bytes)");
        }

        [MenuItem("AIRoom/Capture Showcase Frame")]
        public static void Capture()
        {
            EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);

            Camera camera = Object.FindFirstObjectByType<Camera>();
            if (camera == null)
            {
                Debug.LogError("No camera in " + ScenePath);
                if (Application.isBatchMode) EditorApplication.Exit(1);
                return;
            }

            // Start() does not run in edit mode, so pose the orbit camera here.
            var orbit = camera.GetComponent<OrbitCamera>();
            if (orbit != null)
            {
                orbit.SnapToPose();
            }

            // The project renders in linear space; an sRGB target keeps the PNG
            // from being written with linear values and looking washed out.
            var target = new RenderTexture(
                CaptureWidth, CaptureHeight, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
            {
                antiAliasing = 4,
                name = "AIRoomShowcaseCapture",
            };
            target.Create();

            RenderTexture previous = RenderTexture.active;
            camera.targetTexture = target;
            camera.Render();

            RenderTexture.active = target;
            var image = new Texture2D(CaptureWidth, CaptureHeight, TextureFormat.RGB24, false);
            image.ReadPixels(new Rect(0, 0, CaptureWidth, CaptureHeight), 0, 0);
            image.Apply();

            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            string capturePath = Path.Combine(projectRoot, "Logs", "airroom-showcase.png");
            Directory.CreateDirectory(Path.GetDirectoryName(capturePath));
            File.WriteAllBytes(capturePath, image.EncodeToPNG());

            camera.targetTexture = null;
            RenderTexture.active = previous;
            Object.DestroyImmediate(image);
            target.Release();
            Object.DestroyImmediate(target);

            Debug.Log("AIRoom showcase captured: " + capturePath);
        }
    }
}
