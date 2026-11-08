using UnityEngine;

namespace AIRoom.Unity
{
    /// <summary>
    /// Creates runtime materials from a Resources template so the URP Lit shader survives
    /// player builds (shaders that no asset references are stripped).
    /// </summary>
    internal static class MaterialLibrary
    {
        private static Material _template;

        public static Material CreateLit(string name, Color color, float smoothness, float metallic)
        {
            Material template = Template();
            Material material;
            if (template != null)
            {
                material = new Material(template);
            }
            else
            {
                Shader shader = FallbackShader();
                if (shader == null) return null;
                material = new Material(shader);
            }
            material.name = name;
            if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", ColorUtil.ToLinear(color));
            else material.color = ColorUtil.ToLinear(color);
            if (material.HasProperty("_Smoothness")) material.SetFloat("_Smoothness", Mathf.Clamp01(smoothness));
            if (material.HasProperty("_Metallic")) material.SetFloat("_Metallic", Mathf.Clamp01(metallic));
            return material;
        }

        private static Material Template()
        {
            if (_template != null) return _template;
            _template = Resources.Load<Material>("AIRoomProxy");
            if (_template == null)
                Debug.LogWarning("[AIRoom] Resources/AIRoomProxy.mat is missing; falling back to Shader.Find.");
            return _template;
        }

        private static Shader FallbackShader()
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null) shader = Shader.Find("Standard");
            if (shader == null) shader = Shader.Find("Sprites/Default");
            if (shader == null)
            {
                Debug.LogError("[AIRoom] No usable shader was included in the player build.");
                return Shader.Find("Unlit/Color");
            }
            return shader;
        }
    }
}
