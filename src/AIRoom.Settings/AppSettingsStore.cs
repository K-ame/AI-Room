using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AIRoom.Settings
{
    public sealed class AppSettingsLoadResult
    {
        public AppSettings Settings { get; set; }
        public List<SettingsIssue> Issues { get; set; } = new List<SettingsIssue>();
        public bool RecoveredFromBackup { get; set; }
        public bool FileMissing { get; set; }
    }

    public sealed class SettingsSaveResult
    {
        public bool Success { get; set; }
        public string Error { get; set; }
    }

    /// <summary>
    /// Reads and writes {data}/settings.json (settings.md section 3.1). Reading never throws: a corrupt file
    /// falls back to the last usable backup, then to defaults, and records a diagnostic.
    /// </summary>
    public static class AppSettingsStore
    {
        public const string FileName = "settings.json";
        public const string BackupSuffix = ".bak";

        private static readonly string[] KnownTop =
            { "schema", "common", "editor", "runtime", "rooms" };
        private static readonly string[] KnownCommon =
            { "language", "theme", "ui_scale", "reduce_motion", "start_page", "advanced" };
        private static readonly string[] KnownAdvanced = { "log_level" };
        private static readonly string[] KnownEditor =
        {
            "grid_visible", "grid_snap", "grid_size", "angle_snap_deg", "scale_snap",
            "autosave_minutes", "undo_limit", "viewport_camera_speed", "show_stats",
            "show_gizmos", "import_scale", "validate_on_save"
        };
        private static readonly string[] KnownRuntime =
        {
            "display_mode", "quality", "vsync", "fps_cap", "pause_on_focus_loss",
            "camera_navigation", "master_volume", "muted", "show_fps",
            "render_scale", "msaa", "post_aa", "texture_quality",
            "anisotropic_filtering", "shadows"
        };

        public static string BackupPath(string path)
        {
            return path + BackupSuffix;
        }

        public static AppSettingsLoadResult Load(string path)
        {
            var result = new AppSettingsLoadResult();
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                result.FileMissing = true;
                result.Settings = new AppSettings();
                result.Settings.Normalize();
                return result;
            }

            if (TryReadFile(path, result.Issues, out AppSettings settings))
            {
                result.Settings = settings;
                return result;
            }

            string backup = BackupPath(path);
            if (File.Exists(backup))
            {
                var backupIssues = new List<SettingsIssue>();
                if (TryReadFile(backup, backupIssues, out AppSettings recovered))
                {
                    result.Settings = recovered;
                    result.RecoveredFromBackup = true;
                    result.Issues.Add(Issue(SettingsIssueCodes.Invalid, string.Empty,
                        "settings.json is unreadable; loaded the last usable backup."));
                    return result;
                }
            }

            result.Settings = new AppSettings();
            result.Settings.Normalize();
            return result;
        }

        public static SettingsSaveResult Save(string path, AppSettings settings)
        {
            if (string.IsNullOrEmpty(path))
                return new SettingsSaveResult { Error = "settings path is empty" };

            try
            {
                string directory = Path.GetDirectoryName(Path.GetFullPath(path));
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

                AppSettings value = settings ?? new AppSettings();
                value.Normalize();
                JsonObject root = BuildRoot(value);
                string temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
                File.WriteAllText(temporary, SettingsJson.Write(root));

                // Keep the previous file as a backup only when it is still readable; a corrupt file must
                // never displace the last good backup.
                if (File.Exists(path) && IsReadable(path))
                    File.Copy(path, BackupPath(path), true);

                File.Move(temporary, path, true);
                return new SettingsSaveResult { Success = true };
            }
            catch (Exception ex)
            {
                return new SettingsSaveResult { Error = ex.Message };
            }
        }

        private static bool IsReadable(string path)
        {
            try
            {
                SettingsJson.Parse(File.ReadAllText(path));
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool TryReadFile(string path, List<SettingsIssue> issues, out AppSettings settings)
        {
            settings = null;
            string text;
            try { text = File.ReadAllText(path); }
            catch (Exception ex)
            {
                issues.Add(Issue(SettingsIssueCodes.Invalid, string.Empty, "settings.json could not be read: " + ex.Message));
                return false;
            }

            JsonNode node;
            try { node = SettingsJson.Parse(text); }
            catch (Exception ex)
            {
                issues.Add(Issue(SettingsIssueCodes.Invalid, string.Empty, "settings.json is not valid JSON: " + ex.Message));
                return false;
            }

            var root = node as JsonObject;
            if (root == null)
            {
                issues.Add(Issue(SettingsIssueCodes.Invalid, string.Empty, "the settings root must be an object."));
                return false;
            }

            settings = Read(root, issues);
            settings.Normalize();
            return true;
        }

        private static AppSettings Read(JsonObject root, List<SettingsIssue> issues)
        {
            var settings = new AppSettings();
            settings.Schema = ReadString(root, "schema", AppSettings.SchemaId, "schema", issues);
            if (!string.Equals(settings.Schema, AppSettings.SchemaId, StringComparison.Ordinal))
                issues.Add(Issue(SettingsIssueCodes.Invalid, "schema",
                    "unsupported settings schema; defaults are used for unknown values."));

            settings.UnknownTop = Unknown(root, KnownTop);
            settings.Common = ReadCommon(root["common"] as JsonObject, issues);
            settings.Editor = ReadEditor(root["editor"] as JsonObject, issues);
            settings.Runtime = ReadRuntime(root["runtime"] as JsonObject, issues);
            settings.Rooms = ReadRooms(root["rooms"] as JsonObject, issues);

            settings.UnknownCommon = Unknown(root["common"] as JsonObject, KnownCommon);
            settings.UnknownEditor = Unknown(root["editor"] as JsonObject, KnownEditor);
            settings.UnknownRuntime = Unknown(root["runtime"] as JsonObject, KnownRuntime);
            var advanced = (root["common"] as JsonObject)?["advanced"] as JsonObject;
            settings.UnknownAdvanced = Unknown(advanced, KnownAdvanced);
            return settings;
        }

        private static CommonSettings ReadCommon(JsonObject section, List<SettingsIssue> issues)
        {
            var common = new CommonSettings();
            if (section == null) return common;

            common.Language = ReadEnum(section, "language",
                new[] { "en", "zh-CN", "ja", "zh-TW", "ko" }, null, "common.language", issues);
            common.Theme = ReadEnum(section, "theme", new[] { "dark", "light", "system" },
                "dark", "common.theme", issues) ?? "dark";
            common.UiScale = ReadNumber(section, "ui_scale", 1.0, 0.75, 2.0, "common.ui_scale", issues);
            common.ReduceMotion = ReadBool(section, "reduce_motion", false, "common.reduce_motion", issues);
            common.StartPage = ReadEnum(section, "start_page",
                new[] { "home", "last_project", "last_room" }, "home", "common.start_page", issues) ?? "home";

            var advanced = section["advanced"] as JsonObject;
            if (advanced != null)
            {
                common.Advanced = new AdvancedSettings
                {
                    LogLevel = ReadEnum(advanced, "log_level", new[] { "info", "debug" },
                        "info", "common.advanced.log_level", issues) ?? "info"
                };
            }

            return common;
        }

        private static EditorSettings ReadEditor(JsonObject section, List<SettingsIssue> issues)
        {
            var editor = new EditorSettings();
            if (section == null) return editor;
            editor.GridVisible = ReadBool(section, "grid_visible", true, "editor.grid_visible", issues);
            editor.GridSnap = ReadBool(section, "grid_snap", true, "editor.grid_snap", issues);
            editor.GridSize = ReadNumber(section, "grid_size", 0.25, 0.05, 5.0, "editor.grid_size", issues);
            editor.AngleSnapDeg = ReadNumber(section, "angle_snap_deg", 15, 0, 90, "editor.angle_snap_deg", issues);
            editor.ScaleSnap = ReadNumber(section, "scale_snap", 0.1, 0, 1, "editor.scale_snap", issues);
            editor.AutosaveMinutes = ReadNumber(section, "autosave_minutes", 5, 0, 60, "editor.autosave_minutes", issues);
            editor.UndoLimit = (int)ReadNumber(section, "undo_limit", 100, 10, 500, "editor.undo_limit", issues);
            editor.ViewportCameraSpeed = ReadNumber(section, "viewport_camera_speed", 1.0, 0.1, 10,
                "editor.viewport_camera_speed", issues);
            editor.ShowStats = ReadBool(section, "show_stats", false, "editor.show_stats", issues);
            editor.ShowGizmos = ReadBool(section, "show_gizmos", true, "editor.show_gizmos", issues);
            editor.ImportScale = ReadNumber(section, "import_scale", 1.0, 0.01, 100, "editor.import_scale", issues);
            editor.ValidateOnSave = ReadBool(section, "validate_on_save", true, "editor.validate_on_save", issues);
            return editor;
        }

        private static RuntimeSettings ReadRuntime(JsonObject section, List<SettingsIssue> issues)
        {
            var runtime = new RuntimeSettings();
            if (section == null) return runtime;
            runtime.DisplayMode = ReadEnum(section, "display_mode",
                new[] { "windowed", "borderless", "fullscreen" }, "windowed", "runtime.display_mode", issues)
                ?? "windowed";
            runtime.Quality = ReadEnum(section, "quality",
                new[] { "low", "medium", "high", "ultra", GraphicsPresets.Custom },
                "high", "runtime.quality", issues) ?? "high";
            runtime.VSync = ReadBool(section, "vsync", true, "runtime.vsync", issues);
            runtime.FpsCap = (int)ReadNumber(section, "fps_cap", 60, 0, 144, "runtime.fps_cap", issues);
            if (runtime.FpsCap != 0 && runtime.FpsCap != 30 && runtime.FpsCap != 60 && runtime.FpsCap != 90
                && runtime.FpsCap != 120 && runtime.FpsCap != 144)
            {
                issues.Add(Issue(SettingsIssueCodes.ValueInvalid, "runtime.fps_cap",
                    "fps_cap must be 0, 30, 60, 90, 120 or 144; using 60."));
                runtime.FpsCap = 60;
            }
            runtime.PauseOnFocusLoss = ReadBool(section, "pause_on_focus_loss", true,
                "runtime.pause_on_focus_loss", issues);
            runtime.CameraNavigation = ReadBool(section, "camera_navigation", false,
                "runtime.camera_navigation", issues);
            runtime.MasterVolume = ReadNumber(section, "master_volume", 0.8, 0, 1, "runtime.master_volume", issues);
            runtime.Muted = ReadBool(section, "muted", false, "runtime.muted", issues);
            runtime.ShowFps = ReadBool(section, "show_fps", false, "runtime.show_fps", issues);
            runtime.RenderScale = ReadIntChoice(section, "render_scale",
                new[] { 50, 75, 100, 125, 150, 200 }, 100, "runtime.render_scale", issues);
            runtime.Msaa = ReadIntChoice(section, "msaa",
                new[] { 0, 2, 4, 8 }, 4, "runtime.msaa", issues);
            runtime.PostAa = ReadEnum(section, "post_aa",
                new[] { "off", "fxaa", "smaa" }, "smaa", "runtime.post_aa", issues) ?? "smaa";
            runtime.TextureQuality = ReadEnum(section, "texture_quality",
                new[] { "full", "half", "quarter" }, "full", "runtime.texture_quality", issues) ?? "full";
            runtime.AnisotropicFiltering = ReadIntChoice(section, "anisotropic_filtering",
                new[] { 1, 2, 4, 8, 16 }, 4, "runtime.anisotropic_filtering", issues);
            runtime.Shadows = ReadEnum(section, "shadows",
                new[] { "off", "low", "medium", "high" }, "medium", "runtime.shadows", issues) ?? "medium";

            // Files written before the advanced graphics keys existed only carry a preset name.
            // Expand that preset once; a file with any advanced key is authoritative.
            bool anyAdvanced = section.ContainsKey("render_scale") || section.ContainsKey("msaa")
                || section.ContainsKey("post_aa") || section.ContainsKey("texture_quality")
                || section.ContainsKey("anisotropic_filtering") || section.ContainsKey("shadows");
            if (!anyAdvanced && GraphicsPresets.IsPreset(runtime.Quality))
                GraphicsPresets.Apply(runtime, runtime.Quality);
            return runtime;
        }

        private static Dictionary<string, Dictionary<string, JsonNode>> ReadRooms(
            JsonObject section, List<SettingsIssue> issues)
        {
            var rooms = new Dictionary<string, Dictionary<string, JsonNode>>(StringComparer.Ordinal);
            if (section == null) return rooms;
            foreach (var pair in section)
            {
                var room = pair.Value as JsonObject;
                if (room == null)
                {
                    issues.Add(Issue(SettingsIssueCodes.Invalid, "rooms." + pair.Key,
                        "room overrides must be an object; the entry was ignored."));
                    continue;
                }

                var values = new Dictionary<string, JsonNode>(StringComparer.Ordinal);
                foreach (var value in room)
                    if (value.Value != null) values[value.Key] = value.Value.DeepClone();
                rooms[pair.Key] = values;
            }
            return rooms;
        }

        private static JsonObject BuildRoot(AppSettings settings)
        {
            var root = CloneObject(settings.UnknownTop);
            root["schema"] = AppSettings.SchemaId;

            var common = CloneObject(settings.UnknownCommon);
            if (settings.Common.Language != null) common["language"] = settings.Common.Language;
            common["theme"] = settings.Common.Theme;
            common["ui_scale"] = settings.Common.UiScale;
            common["reduce_motion"] = settings.Common.ReduceMotion;
            common["start_page"] = settings.Common.StartPage;
            var advancedObject = CloneObject(settings.UnknownAdvanced);
            advancedObject["log_level"] = settings.Common.Advanced.LogLevel;
            common["advanced"] = advancedObject;
            root["common"] = common;

            var editor = CloneObject(settings.UnknownEditor);
            editor["grid_visible"] = settings.Editor.GridVisible;
            editor["grid_snap"] = settings.Editor.GridSnap;
            editor["grid_size"] = settings.Editor.GridSize;
            editor["angle_snap_deg"] = settings.Editor.AngleSnapDeg;
            editor["scale_snap"] = settings.Editor.ScaleSnap;
            editor["autosave_minutes"] = settings.Editor.AutosaveMinutes;
            editor["undo_limit"] = settings.Editor.UndoLimit;
            editor["viewport_camera_speed"] = settings.Editor.ViewportCameraSpeed;
            editor["show_stats"] = settings.Editor.ShowStats;
            editor["show_gizmos"] = settings.Editor.ShowGizmos;
            editor["import_scale"] = settings.Editor.ImportScale;
            editor["validate_on_save"] = settings.Editor.ValidateOnSave;
            root["editor"] = editor;

            var runtime = CloneObject(settings.UnknownRuntime);
            runtime["display_mode"] = settings.Runtime.DisplayMode;
            runtime["quality"] = settings.Runtime.Quality;
            runtime["vsync"] = settings.Runtime.VSync;
            runtime["fps_cap"] = settings.Runtime.FpsCap;
            runtime["pause_on_focus_loss"] = settings.Runtime.PauseOnFocusLoss;
            runtime["camera_navigation"] = settings.Runtime.CameraNavigation;
            runtime["master_volume"] = settings.Runtime.MasterVolume;
            runtime["muted"] = settings.Runtime.Muted;
            runtime["show_fps"] = settings.Runtime.ShowFps;
            runtime["render_scale"] = settings.Runtime.RenderScale;
            runtime["msaa"] = settings.Runtime.Msaa;
            runtime["post_aa"] = settings.Runtime.PostAa;
            runtime["texture_quality"] = settings.Runtime.TextureQuality;
            runtime["anisotropic_filtering"] = settings.Runtime.AnisotropicFiltering;
            runtime["shadows"] = settings.Runtime.Shadows;
            root["runtime"] = runtime;

            var rooms = new JsonObject();
            foreach (var pair in settings.Rooms)
            {
                var room = new JsonObject();
                if (pair.Value != null)
                    foreach (var value in pair.Value)
                        if (value.Value != null) room[value.Key] = value.Value.DeepClone();
                rooms[pair.Key] = room;
            }
            root["rooms"] = rooms;
            return root;
        }

        private static JsonObject CloneObject(JsonObject source)
        {
            return source == null ? new JsonObject() : (JsonObject)source.DeepClone();
        }

        private static JsonObject Unknown(JsonObject source, string[] known)
        {
            var unknown = new JsonObject();
            if (source == null) return unknown;
            foreach (var pair in source)
            {
                bool isKnown = false;
                foreach (string name in known)
                    if (string.Equals(name, pair.Key, StringComparison.Ordinal)) { isKnown = true; break; }
                if (!isKnown && pair.Value != null) unknown[pair.Key] = pair.Value.DeepClone();
            }
            return unknown;
        }

        private static string ReadString(JsonObject section, string name, string fallback, string path,
            List<SettingsIssue> issues)
        {
            if (section == null || !section.TryGetPropertyValue(name, out JsonNode node) || node == null)
                return fallback;
            string value = SettingsJson.StringOrNull(node);
            if (value == null)
            {
                issues.Add(Issue(SettingsIssueCodes.ValueInvalid, path, name + " must be a string; using the default."));
                return fallback;
            }
            return value;
        }

        private static string ReadEnum(JsonObject section, string name, string[] allowed, string fallback,
            string path, List<SettingsIssue> issues)
        {
            if (section == null || !section.TryGetPropertyValue(name, out JsonNode node) || node == null)
                return fallback;
            if (SettingsJson.TryGetChoice(node, allowed, out string value)) return value;
            issues.Add(Issue(SettingsIssueCodes.ValueInvalid, path,
                name + " is not one of the supported values; using " + (fallback ?? "the system default") + "."));
            return fallback;
        }

        private static int ReadIntChoice(JsonObject section, string name, int[] allowed, int fallback,
            string path, List<SettingsIssue> issues)
        {
            if (section == null || !section.TryGetPropertyValue(name, out JsonNode node) || node == null)
                return fallback;
            if (!SettingsJson.TryGetDouble(node, out double raw) || raw != Math.Floor(raw))
            {
                issues.Add(Issue(SettingsIssueCodes.ValueInvalid, path,
                    name + " must be a whole number; using " + fallback + "."));
                return fallback;
            }
            int value = (int)raw;
            if (Array.IndexOf(allowed, value) >= 0) return value;
            issues.Add(Issue(SettingsIssueCodes.ValueInvalid, path,
                name + " is not one of the supported values; using " + fallback + "."));
            return fallback;
        }

        private static bool ReadBool(JsonObject section, string name, bool fallback, string path,
            List<SettingsIssue> issues)
        {
            if (section == null || !section.TryGetPropertyValue(name, out JsonNode node) || node == null)
                return fallback;
            if (SettingsJson.TryGetBool(node, out bool value)) return value;
            issues.Add(Issue(SettingsIssueCodes.ValueInvalid, path, name + " must be a boolean; using the default."));
            return fallback;
        }

        private static double ReadNumber(JsonObject section, string name, double fallback, double min, double max,
            string path, List<SettingsIssue> issues)
        {
            if (section == null || !section.TryGetPropertyValue(name, out JsonNode node) || node == null)
                return fallback;
            if (!SettingsJson.TryGetDouble(node, out double value))
            {
                issues.Add(Issue(SettingsIssueCodes.ValueInvalid, path, name + " must be a number; using the default."));
                return fallback;
            }
            if (double.IsNaN(value) || value < min || value > max)
            {
                double clamped = SettingsRanges.Clamp(value, min, max);
                issues.Add(Issue(SettingsIssueCodes.ValueInvalid, path,
                    name + " is outside " + min + ".." + max + "; clamped to " + clamped + "."));
                return clamped;
            }
            return value;
        }

        private static SettingsIssue Issue(string code, string path, string message)
        {
            return new SettingsIssue { Code = code, Path = path, Message = message, IsWarning = true };
        }
    }
}
