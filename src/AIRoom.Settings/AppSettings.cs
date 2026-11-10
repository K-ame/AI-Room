using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;

namespace AIRoom.Settings
{
    public sealed class AppSettings
    {
        public const string SchemaId = "airoom.app-settings/0.1";

        public string Schema { get; set; } = SchemaId;
        public CommonSettings Common { get; set; } = new CommonSettings();
        public EditorSettings Editor { get; set; } = new EditorSettings();
        public RuntimeSettings Runtime { get; set; } = new RuntimeSettings();
        public Dictionary<string, Dictionary<string, JsonNode>> Rooms { get; set; } =
            new Dictionary<string, Dictionary<string, JsonNode>>(StringComparer.Ordinal);

        /// <summary>Unknown top-level sections, preserved across writes (R-SET-2).</summary>
        public JsonObject UnknownTop { get; set; } = new JsonObject();

        internal JsonObject UnknownCommon { get; set; } = new JsonObject();
        internal JsonObject UnknownEditor { get; set; } = new JsonObject();
        internal JsonObject UnknownRuntime { get; set; } = new JsonObject();
        internal JsonObject UnknownAdvanced { get; set; } = new JsonObject();

        public void Normalize()
        {
            Common = Common ?? new CommonSettings();
            Editor = Editor ?? new EditorSettings();
            Runtime = Runtime ?? new RuntimeSettings();
            Rooms = Rooms ?? new Dictionary<string, Dictionary<string, JsonNode>>(StringComparer.Ordinal);

            if (Common.Language != null && Common.Language != "en" && Common.Language != "zh-CN"
                && Common.Language != "ja" && Common.Language != "zh-TW" && Common.Language != "ko")
                Common.Language = null;
            if (Common.Theme != "dark" && Common.Theme != "light" && Common.Theme != "system")
                Common.Theme = "dark";
            if (Common.StartPage != "home" && Common.StartPage != "last_project" && Common.StartPage != "last_room")
                Common.StartPage = "home";
            Common.UiScale = SettingsRanges.Clamp(Common.UiScale, 0.75, 2.0);
            Common.Advanced = Common.Advanced ?? new AdvancedSettings();
            if (Common.Advanced.LogLevel != "info" && Common.Advanced.LogLevel != "debug")
                Common.Advanced.LogLevel = "info";

            Editor.Normalize();
            Runtime.Normalize();
        }
    }

    public sealed class CommonSettings
    {
        /// <summary>Null means "system language"; resolved by the UI layer.</summary>
        public string Language { get; set; }
        public string Theme { get; set; } = "dark";
        public double UiScale { get; set; } = 1.0;
        public bool ReduceMotion { get; set; }
        public string StartPage { get; set; } = "home";
        public AdvancedSettings Advanced { get; set; } = new AdvancedSettings();
    }

    public sealed class AdvancedSettings
    {
        public string LogLevel { get; set; } = "info";
    }

    public sealed class EditorSettings
    {
        public bool GridVisible { get; set; } = true;
        public bool GridSnap { get; set; } = true;
        public double GridSize { get; set; } = 0.25;
        public double AngleSnapDeg { get; set; } = 15;
        public double ScaleSnap { get; set; } = 0.1;
        public double AutosaveMinutes { get; set; } = 5;
        public int UndoLimit { get; set; } = 100;
        public double ViewportCameraSpeed { get; set; } = 1.0;
        public bool ShowStats { get; set; }
        public bool ShowGizmos { get; set; } = true;
        public double ImportScale { get; set; } = 1.0;
        public bool ValidateOnSave { get; set; } = true;

        /// <summary>Project overlay (.airoom-editor/settings.json): null means "not overridden".</summary>
        public static EditorSettings Resolve(EditorSettings application, EditorSettingsOverride project)
        {
            var result = application == null ? new EditorSettings() : Clone(application);
            if (project == null) return result;

            if (project.GridVisible.HasValue) result.GridVisible = project.GridVisible.Value;
            if (project.GridSnap.HasValue) result.GridSnap = project.GridSnap.Value;
            if (project.GridSize.HasValue) result.GridSize = project.GridSize.Value;
            if (project.AngleSnapDeg.HasValue) result.AngleSnapDeg = project.AngleSnapDeg.Value;
            if (project.ScaleSnap.HasValue) result.ScaleSnap = project.ScaleSnap.Value;
            if (project.AutosaveMinutes.HasValue) result.AutosaveMinutes = project.AutosaveMinutes.Value;
            if (project.UndoLimit.HasValue) result.UndoLimit = project.UndoLimit.Value;
            if (project.ViewportCameraSpeed.HasValue) result.ViewportCameraSpeed = project.ViewportCameraSpeed.Value;
            if (project.ShowStats.HasValue) result.ShowStats = project.ShowStats.Value;
            if (project.ShowGizmos.HasValue) result.ShowGizmos = project.ShowGizmos.Value;
            if (project.ImportScale.HasValue) result.ImportScale = project.ImportScale.Value;
            if (project.ValidateOnSave.HasValue) result.ValidateOnSave = project.ValidateOnSave.Value;

            result.Normalize();
            return result;
        }

        public static EditorSettings Clone(EditorSettings source)
        {
            return new EditorSettings
            {
                GridVisible = source.GridVisible,
                GridSnap = source.GridSnap,
                GridSize = source.GridSize,
                AngleSnapDeg = source.AngleSnapDeg,
                ScaleSnap = source.ScaleSnap,
                AutosaveMinutes = source.AutosaveMinutes,
                UndoLimit = source.UndoLimit,
                ViewportCameraSpeed = source.ViewportCameraSpeed,
                ShowStats = source.ShowStats,
                ShowGizmos = source.ShowGizmos,
                ImportScale = source.ImportScale,
                ValidateOnSave = source.ValidateOnSave
            };
        }

        public void Normalize()
        {
            GridSize = SettingsRanges.Clamp(GridSize, 0.05, 5.0);
            AngleSnapDeg = SettingsRanges.Clamp(AngleSnapDeg, 0, 90);
            ScaleSnap = SettingsRanges.Clamp(ScaleSnap, 0, 1);
            AutosaveMinutes = SettingsRanges.Clamp(AutosaveMinutes, 0, 60);
            UndoLimit = SettingsRanges.Clamp(UndoLimit, 10, 500);
            ViewportCameraSpeed = SettingsRanges.Clamp(ViewportCameraSpeed, 0.1, 10);
            ImportScale = SettingsRanges.Clamp(ImportScale, 0.01, 100);
        }
    }

    public sealed class EditorSettingsOverride
    {
        public bool? GridVisible { get; set; }
        public bool? GridSnap { get; set; }
        public double? GridSize { get; set; }
        public double? AngleSnapDeg { get; set; }
        public double? ScaleSnap { get; set; }
        public double? AutosaveMinutes { get; set; }
        public int? UndoLimit { get; set; }
        public double? ViewportCameraSpeed { get; set; }
        public bool? ShowStats { get; set; }
        public bool? ShowGizmos { get; set; }
        public double? ImportScale { get; set; }
        public bool? ValidateOnSave { get; set; }

        public bool IsEmpty
        {
            get
            {
                return !GridVisible.HasValue && !GridSnap.HasValue && !GridSize.HasValue
                    && !AngleSnapDeg.HasValue && !ScaleSnap.HasValue && !AutosaveMinutes.HasValue
                    && !UndoLimit.HasValue && !ViewportCameraSpeed.HasValue && !ShowStats.HasValue
                    && !ShowGizmos.HasValue && !ImportScale.HasValue && !ValidateOnSave.HasValue;
            }
        }

        public void Normalize()
        {
            if (GridSize.HasValue) GridSize = SettingsRanges.Clamp(GridSize.Value, 0.05, 5.0);
            if (AngleSnapDeg.HasValue) AngleSnapDeg = SettingsRanges.Clamp(AngleSnapDeg.Value, 0, 90);
            if (ScaleSnap.HasValue) ScaleSnap = SettingsRanges.Clamp(ScaleSnap.Value, 0, 1);
            if (AutosaveMinutes.HasValue) AutosaveMinutes = SettingsRanges.Clamp(AutosaveMinutes.Value, 0, 60);
            if (UndoLimit.HasValue) UndoLimit = SettingsRanges.Clamp(UndoLimit.Value, 10, 500);
            if (ViewportCameraSpeed.HasValue) ViewportCameraSpeed = SettingsRanges.Clamp(ViewportCameraSpeed.Value, 0.1, 10);
            if (ImportScale.HasValue) ImportScale = SettingsRanges.Clamp(ImportScale.Value, 0.01, 100);
        }
    }

    public sealed class RuntimeSettings
    {
        public string DisplayMode { get; set; } = "windowed";
        /// <summary>Preset name, or "custom" once an advanced graphics value is changed.</summary>
        public string Quality { get; set; } = "high";
        public bool VSync { get; set; } = true;
        public int FpsCap { get; set; } = 60;
        public bool PauseOnFocusLoss { get; set; } = true;
        /// <summary>
        /// Lets the viewer steer the window-surface camera with the mouse and WASD/QE. Off keeps
        /// the authored shot and the auto-director as the only camera authority.
        /// </summary>
        public bool CameraNavigation { get; set; }
        public double MasterVolume { get; set; } = 0.8;
        public bool Muted { get; set; }
        public bool ShowFps { get; set; }

        /// <summary>Percentage of the display's native render resolution.</summary>
        public int RenderScale { get; set; } = 100;
        /// <summary>0 disables MSAA; otherwise 2, 4 or 8 samples.</summary>
        public int Msaa { get; set; } = 4;
        /// <summary>Camera-space anti-aliasing: off, fxaa or smaa.</summary>
        public string PostAa { get; set; } = "smaa";
        /// <summary>full, half or quarter texture mipmap limit.</summary>
        public string TextureQuality { get; set; } = "full";
        /// <summary>1 disables anisotropic filtering; otherwise 2, 4, 8 or 16.</summary>
        public int AnisotropicFiltering { get; set; } = 4;
        /// <summary>Off, low, medium or high real-time shadows.</summary>
        public string Shadows { get; set; } = "medium";

        public void Normalize()
        {
            if (DisplayMode != "windowed" && DisplayMode != "borderless" && DisplayMode != "fullscreen")
                DisplayMode = "windowed";
            if (Quality != "low" && Quality != "medium" && Quality != "high"
                && Quality != "ultra" && Quality != GraphicsPresets.Custom)
                Quality = "high";
            if (FpsCap != 0 && FpsCap != 30 && FpsCap != 60 && FpsCap != 90 && FpsCap != 120 && FpsCap != 144)
                FpsCap = 60;
            MasterVolume = SettingsRanges.Clamp(MasterVolume, 0, 1);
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
            // A hand-edited file can name a preset while carrying different advanced values; the
            // stored quality must describe what is actually rendered.
            if (Quality != GraphicsPresets.Custom && GraphicsPresets.IsPreset(Quality)
                && !GraphicsPresets.Matches(this, Quality))
                Quality = GraphicsPresets.Custom;
        }
    }

    internal static class SettingsRanges
    {
        public static double Clamp(double value, double min, double max)
        {
            if (double.IsNaN(value)) return min;
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }

        public static int Clamp(int value, int min, int max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }
    }
}
