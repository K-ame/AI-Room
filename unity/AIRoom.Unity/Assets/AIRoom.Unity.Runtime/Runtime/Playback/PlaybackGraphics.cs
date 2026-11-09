using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace AIRoom.Unity
{
    /// <summary>
    /// Advanced runtime graphics values (settings.md section 6). The player holds one instance;
    /// quality presets fill every field, and changing one field marks the set as "custom".
    /// </summary>
    public sealed class PlaybackGraphics
    {
        public const string Custom = "custom";

        private static readonly string[] Presets = { "low", "medium", "high", "ultra" };

        public string Quality = "high";
        public int RenderScale = 100;
        public int Msaa = 4;
        public string PostAa = "smaa";
        public string TextureQuality = "full";
        public int AnisotropicFiltering = 4;
        public string Shadows = "medium";

        private readonly List<Light> _shadowLights = new List<Light>();
        private RoomCameraRig _rig;
        private bool _pipelineWarned;

        /// <summary>Builds the set from the command line, filling omitted fields from the preset.</summary>
        public static PlaybackGraphics FromOptions(PlaybackOptions options)
        {
            var graphics = new PlaybackGraphics();
            string requested = NormalizeQuality(options != null ? options.Quality : null);
            graphics.Quality = requested;
            if (IsPreset(requested)) ApplyPreset(graphics, requested);

            if (options != null)
            {
                if (options.RenderScale >= 0) graphics.RenderScale = options.RenderScale;
                if (options.Msaa >= 0) graphics.Msaa = options.Msaa;
                if (!string.IsNullOrEmpty(options.PostAa)) graphics.PostAa = options.PostAa;
                if (!string.IsNullOrEmpty(options.TextureQuality)) graphics.TextureQuality = options.TextureQuality;
                if (options.AnisotropicFiltering >= 0)
                    graphics.AnisotropicFiltering = options.AnisotropicFiltering;
                if (!string.IsNullOrEmpty(options.Shadows)) graphics.Shadows = options.Shadows;
            }
            graphics.Normalize();
            return graphics;
        }

        public static bool IsPreset(string quality)
        {
            return quality != null && Array.IndexOf(Presets, quality) >= 0;
        }

        /// <summary>Writes the preset values without touching <see cref="Quality"/>.</summary>
        public static void ApplyPreset(PlaybackGraphics graphics, string preset)
        {
            if (graphics == null || !IsPreset(preset)) return;
            switch (preset)
            {
                case "low":
                    graphics.RenderScale = 75;
                    graphics.Msaa = 0;
                    graphics.PostAa = "off";
                    graphics.TextureQuality = "quarter";
                    graphics.AnisotropicFiltering = 1;
                    graphics.Shadows = "off";
                    break;
                case "medium":
                    graphics.RenderScale = 100;
                    graphics.Msaa = 2;
                    graphics.PostAa = "fxaa";
                    graphics.TextureQuality = "half";
                    graphics.AnisotropicFiltering = 2;
                    graphics.Shadows = "low";
                    break;
                case "ultra":
                    graphics.RenderScale = 100;
                    graphics.Msaa = 8;
                    graphics.PostAa = "smaa";
                    graphics.TextureQuality = "full";
                    graphics.AnisotropicFiltering = 16;
                    graphics.Shadows = "high";
                    break;
                default:
                    graphics.RenderScale = 100;
                    graphics.Msaa = 4;
                    graphics.PostAa = "smaa";
                    graphics.TextureQuality = "full";
                    graphics.AnisotropicFiltering = 4;
                    graphics.Shadows = "medium";
                    break;
            }
        }

        public bool SetPreset(string preset)
        {
            string normalized = NormalizeQuality(preset);
            if (normalized == Quality && IsPreset(normalized)) return false;
            Quality = normalized;
            if (IsPreset(normalized)) ApplyPreset(this, normalized);
            ApplyAll();
            return true;
        }

        public bool SetRenderScale(int value)
        {
            int next = value == 50 || value == 75 || value == 100 || value == 125
                || value == 150 || value == 200 ? value : 100;
            if (next == RenderScale) return false;
            RenderScale = next;
            MarkCustom();
            return true;
        }

        public bool SetMsaa(int value)
        {
            int next = value == 0 || value == 2 || value == 4 || value == 8 ? value : 4;
            if (next == Msaa) return false;
            Msaa = next;
            MarkCustom();
            return true;
        }

        public bool SetPostAa(string value)
        {
            string next = value == "off" || value == "fxaa" || value == "smaa" ? value : "smaa";
            if (next == PostAa) return false;
            PostAa = next;
            MarkCustom();
            return true;
        }

        public bool SetTextureQuality(string value)
        {
            string next = value == "full" || value == "half" || value == "quarter" ? value : "full";
            if (next == TextureQuality) return false;
            TextureQuality = next;
            MarkCustom();
            return true;
        }

        public bool SetAnisotropicFiltering(int value)
        {
            int next = value == 1 || value == 2 || value == 4 || value == 8 || value == 16 ? value : 4;
            if (next == AnisotropicFiltering) return false;
            AnisotropicFiltering = next;
            MarkCustom();
            return true;
        }

        public bool SetShadows(string value)
        {
            string next = value == "off" || value == "low" || value == "medium" || value == "high"
                ? value : "medium";
            if (next == Shadows) return false;
            Shadows = next;
            MarkCustom();
            return true;
        }

        /// <summary>Marks the set custom after one option changes, then applies everything.</summary>
        public void MarkCustom()
        {
            Quality = Custom;
            ApplyAll();
        }

        public string NormalizeQualityForStorage(string quality)
        {
            return NormalizeQuality(quality);
        }

        public void Normalize()
        {
            Quality = NormalizeQuality(Quality);
            if (RenderScale != 50 && RenderScale != 75 && RenderScale != 100
                && RenderScale != 125 && RenderScale != 150 && RenderScale != 200)
                RenderScale = 100;
            if (Msaa != 0 && Msaa != 2 && Msaa != 4 && Msaa != 8) Msaa = 4;
            if (PostAa != "off" && PostAa != "fxaa" && PostAa != "smaa") PostAa = "smaa";
            if (TextureQuality != "full" && TextureQuality != "half" && TextureQuality != "quarter")
                TextureQuality = "full";
            if (AnisotropicFiltering != 1 && AnisotropicFiltering != 2 && AnisotropicFiltering != 4
                && AnisotropicFiltering != 8 && AnisotropicFiltering != 16)
                AnisotropicFiltering = 4;
            if (Shadows != "off" && Shadows != "low" && Shadows != "medium" && Shadows != "high")
                Shadows = "medium";
        }

        /// <summary>Attaches the scene lights and cameras created by the room build.</summary>
        public void Bind(RoomCameraRig rig, SceneBuildResult scene)
        {
            _rig = rig;
            _shadowLights.Clear();
            if (scene != null && scene.ShadowCastingLights != null)
                _shadowLights.AddRange(scene.ShadowCastingLights);
        }

        /// <summary>Applies the whole set. Safe before the scene exists; cameras and lights are skipped.</summary>
        public void ApplyAll()
        {
            Normalize();
            ApplyQualityLevel();
            UniversalRenderPipelineAsset pipeline = FindPipeline();
            ApplyPipeline(pipeline);
            ApplyTextures();
            ApplyShadowsToLights();
            ApplyAntialiasing();
            Debug.Log("[AIRoom] graphics quality=" + Quality + " level=" + EngineLevel(Quality) +
                      " renderScale=" + RenderScale + " msaa=" + Msaa + " postAa=" + PostAa +
                      " textures=" + TextureQuality + " aniso=" + AnisotropicFiltering +
                      " shadows=" + Shadows +
                      " pipeline=" + (pipeline != null ? pipeline.name : "missing"));
        }

        private UniversalRenderPipelineAsset FindPipeline()
        {
            var pipeline = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            if (pipeline == null && !_pipelineWarned)
            {
                _pipelineWarned = true;
                Debug.LogWarning("[AIRoom] graphics: no URP asset is active; advanced options are limited to Unity quality settings.");
            }
            return pipeline;
        }

        private static string EngineLevel(string quality)
        {
            if (quality == "low") return "Low";
            if (quality == "medium") return "Medium";
            if (quality == "ultra") return "Ultra";
            return "High"; // "high" and "custom"
        }

        private static string NormalizeQuality(string quality)
        {
            if (string.Equals(quality, "low", StringComparison.OrdinalIgnoreCase)) return "low";
            if (string.Equals(quality, "medium", StringComparison.OrdinalIgnoreCase)) return "medium";
            if (string.Equals(quality, "ultra", StringComparison.OrdinalIgnoreCase)) return "ultra";
            if (string.Equals(quality, Custom, StringComparison.OrdinalIgnoreCase)) return Custom;
            return "high";
        }

        /// <summary>Maps the preset onto Unity's project quality levels; Custom runs the High level.</summary>
        private void ApplyQualityLevel()
        {
            string[] names = QualitySettings.names;
            if (names == null || names.Length == 0) return;
            string wanted = EngineLevel(Quality);
            for (int i = 0; i < names.Length; i++)
            {
                if (!string.Equals(names[i], wanted, StringComparison.OrdinalIgnoreCase)) continue;
                QualitySettings.SetQualityLevel(i, true);
                return;
            }
            if (Quality == "ultra")
            {
                for (int i = 0; i < names.Length; i++)
                {
                    if (!string.Equals(names[i], "Very High", StringComparison.OrdinalIgnoreCase)) continue;
                    QualitySettings.SetQualityLevel(i, true);
                    return;
                }
            }
            QualitySettings.SetQualityLevel(names.Length - 1, true);
        }

        private void ApplyPipeline(UniversalRenderPipelineAsset pipeline)
        {
            if (pipeline == null) return;
            pipeline.renderScale = Mathf.Clamp(RenderScale, 50, 200) / 100f;
            pipeline.msaaSampleCount = Msaa;
            switch (Shadows)
            {
                case "off":
                    pipeline.shadowDistance = 10f;
                    pipeline.mainLightShadowmapResolution = 256;
                    pipeline.shadowCascadeCount = 1;
                    break;
                case "low":
                    pipeline.shadowDistance = 15f;
                    pipeline.mainLightShadowmapResolution = 1024;
                    pipeline.shadowCascadeCount = 1;
                    break;
                case "high":
                    pipeline.shadowDistance = 50f;
                    pipeline.mainLightShadowmapResolution = 4096;
                    pipeline.shadowCascadeCount = 2;
                    break;
                default: // medium
                    pipeline.shadowDistance = 30f;
                    pipeline.mainLightShadowmapResolution = 2048;
                    pipeline.shadowCascadeCount = 1;
                    break;
            }
        }

        private void ApplyTextures()
        {
            QualitySettings.globalTextureMipmapLimit = TextureQuality == "quarter" ? 2
                : TextureQuality == "half" ? 1 : 0;
        }

        private void ApplyShadowsToLights()
        {
            bool off = Shadows == "off";
            // The URP asset does not expose its soft-shadow support at runtime; keeping the
            // authored Soft request gives URP the same result it had before this setting existed.
            LightShadows mode = off ? LightShadows.None : LightShadows.Soft;
            for (int i = 0; i < _shadowLights.Count; i++)
            {
                Light light = _shadowLights[i];
                if (light != null) light.shadows = mode;
            }
        }

        private void ApplyAntialiasing()
        {
            if (_rig == null) return;
            AntialiasingMode mode = PostAa == "fxaa" ? AntialiasingMode.FastApproximateAntialiasing
                : PostAa == "smaa" ? AntialiasingMode.SubpixelMorphologicalAntiAliasing
                : AntialiasingMode.None;
            _rig.SetAntialiasing(mode);
        }
    }
}
