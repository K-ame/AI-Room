using System;
using UnityEngine;

namespace AIRoom.Unity
{
    /// <summary>
    /// Engine-independent toon look parameters. The JSON presets under
    /// Assets/AIRoom.Unity.Runtime/Resources/Looks use the same field names.
    /// </summary>
    [Serializable]
    public sealed class LookProfile
    {
        public string name = "Warm Studio";

        [Header("Shadow ramp")]
        public string shadowColor = "#6B5A78";
        [Range(0f, 1f)] public float shadowThreshold = 0.42f;
        [Range(0.001f, 0.5f)] public float shadowSoftness = 0.06f;

        [Header("Rim light")]
        public string rimColor = "#FFE0B8";
        [Range(0.5f, 16f)] public float rimPower = 5f;
        [Range(0f, 4f)] public float rimIntensity = 0.55f;

        [Header("Specular")]
        public string specColor = "#FFFFFF";
        [Range(0f, 4f)] public float specIntensity = 0.2f;
        [Range(0f, 1f)] public float specThreshold = 0.55f;
        [Range(0.001f, 0.2f)] public float specSoftness = 0.05f;
        [Range(1f, 256f)] public float specPower = 24f;

        [Header("Outline")]
        public string outlineColor = "#221A2B";
        [Range(0f, 0.05f)] public float outlineWidth = 0.01f;

        [Header("Ambient")]
        public string ambientColor = "#FFFFFF";
        [Range(0f, 4f)] public float ambientIntensity = 0.35f;

        public static LookProfile FromJson(string json)
        {
            if (string.IsNullOrEmpty(json)) return null;
            try
            {
                return JsonUtility.FromJson<LookProfile>(json)?.Sanitize();
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>Clamps authored values so a hand-edited preset cannot break the shader.</summary>
        public LookProfile Sanitize()
        {
            name = string.IsNullOrEmpty(name) ? "Unnamed Look" : name;

            shadowColor = ValidColor(shadowColor, "#6B5A78");
            shadowThreshold = Mathf.Clamp01(shadowThreshold);
            shadowSoftness = Mathf.Clamp(shadowSoftness, 0.001f, 0.5f);

            rimColor = ValidColor(rimColor, "#FFE0B8");
            rimPower = Mathf.Clamp(rimPower, 0.5f, 16f);
            rimIntensity = Mathf.Clamp(rimIntensity, 0f, 4f);

            specColor = ValidColor(specColor, "#FFFFFF");
            specIntensity = Mathf.Clamp(specIntensity, 0f, 4f);
            specThreshold = Mathf.Clamp01(specThreshold);
            specSoftness = Mathf.Clamp(specSoftness, 0.001f, 0.2f);
            specPower = Mathf.Clamp(specPower, 1f, 256f);

            outlineColor = ValidColor(outlineColor, "#221A2B");
            outlineWidth = Mathf.Clamp(outlineWidth, 0f, 0.05f);

            ambientColor = ValidColor(ambientColor, "#FFFFFF");
            ambientIntensity = Mathf.Clamp(ambientIntensity, 0f, 4f);
            return this;
        }

        private static string ValidColor(string value, string fallback)
        {
            return ColorUtility.TryParseHtmlString(value, out _) ? value : fallback;
        }
    }
}
