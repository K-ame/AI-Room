using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace AIRoom.Unity.Editor
{
    /// <summary>
    /// One-off renderer setup for the night-room look. SSAO is what makes the boxes, clutter and
    /// furniture sit on the floor instead of floating: without contact darkening the palette reads
    /// flat no matter how good the textures are.
    ///
    /// Batch entry:
    ///   Unity.exe -batchmode -projectPath unity/AIRoom.Unity
    ///     -executeMethod AIRoom.Unity.Editor.RendererSetup.EnsureSsao -quit
    /// </summary>
    public static class RendererSetup
    {
        private const string RendererPath =
            "Assets/AIRoom.Unity.Runtime/Settings/AIRoomRenderer.asset";

        [MenuItem("AIRoom/Ensure SSAO Renderer Feature")]
        public static void EnsureSsao()
        {
            var data = AssetDatabase.LoadAssetAtPath<UniversalRendererData>(RendererPath);
            if (data == null)
            {
                Debug.LogError("[AIRoom] renderer asset not found: " + RendererPath);
                return;
            }

            ScreenSpaceAmbientOcclusion feature = null;
            foreach (ScriptableRendererFeature existing in data.rendererFeatures)
            {
                if (existing is ScreenSpaceAmbientOcclusion)
                {
                    feature = (ScreenSpaceAmbientOcclusion)existing;
                    break;
                }
            }

            if (feature == null)
            {
                feature = ScriptableObject.CreateInstance<ScreenSpaceAmbientOcclusion>();
                feature.name = "Screen Space Ambient Occlusion";
                AssetDatabase.AddObjectToAsset(feature, data);
                data.rendererFeatures.Add(feature);
            }

            // Room scale is metres, so the URP default radius of 3.5 cm does nothing. These
            // values ground furniture in the room. The intensity stays moderate: heavy AO
            // paints hard black creases and fights the soft, photographic reference.
            var so = new SerializedObject(feature);
            SetFloat(so, "m_Settings.Intensity", 1.4f);
            SetFloat(so, "m_Settings.DirectLightingStrength", 0.1f);
            SetFloat(so, "m_Settings.Radius", 0.55f);
            SetFloat(so, "m_Settings.Falloff", 100f);
            SetInt(so, "m_Settings.AOMethod", 0);        // BlueNoise
            SetInt(so, "m_Settings.Source", 1);          // DepthNormals
            SetInt(so, "m_Settings.NormalSamples", 1);   // Medium
            SetInt(so, "m_Settings.Samples", 1);         // Medium
            SetInt(so, "m_Settings.BlurQuality", 0);     // High (bilateral)
            so.ApplyModifiedPropertiesWithoutUndo();

            EditorUtility.SetDirty(feature);
            EditorUtility.SetDirty(data);
            AssetDatabase.SaveAssets();
            Debug.Log("[AIRoom] SSAO renderer feature ready on " + RendererPath);
        }

        private static void SetFloat(SerializedObject so, string name, float value)
        {
            SerializedProperty property = so.FindProperty(name);
            if (property != null) property.floatValue = value;
            else Debug.LogWarning("[AIRoom] SSAO property missing: " + name);
        }

        private static void SetInt(SerializedObject so, string name, int value)
        {
            SerializedProperty property = so.FindProperty(name);
            if (property != null) property.intValue = value;
            else Debug.LogWarning("[AIRoom] SSAO property missing: " + name);
        }
    }
}
