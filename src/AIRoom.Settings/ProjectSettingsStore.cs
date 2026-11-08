using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Nodes;

namespace AIRoom.Settings
{
    public sealed class ProjectSettingsLoadResult
    {
        /// <summary>Null when the file is missing; an empty overlay means "nothing overridden".</summary>
        public EditorSettingsOverride Overlay { get; set; }
        public List<SettingsIssue> Issues { get; set; } = new List<SettingsIssue>();
        public bool FileMissing { get; set; }
    }

    /// <summary>
    /// The project-level editor overlay (.airoom-editor/settings.json, settings.md section 3.2). Only the
    /// editor layer is allowed here; cross-layer keys are ignored with a diagnostic.
    /// </summary>
    public static class ProjectSettingsStore
    {
        public const string SchemaId = "airoom.project-settings/0.1";
        public const string RelativePath = ".airoom-editor/settings.json";

        private static readonly string[] KnownRoot = { "schema", "editor" };
        private static readonly string[] KnownEditor =
        {
            "grid_visible", "grid_snap", "grid_size", "angle_snap_deg", "scale_snap",
            "autosave_minutes", "undo_limit", "viewport_camera_speed", "show_stats",
            "show_gizmos", "import_scale", "validate_on_save"
        };

        public static string PathFor(string projectRoot)
        {
            return Path.Combine(projectRoot, ".airoom-editor", "settings.json");
        }

        public static ProjectSettingsLoadResult Load(string projectRoot)
        {
            var result = new ProjectSettingsLoadResult { Overlay = new EditorSettingsOverride() };
            if (string.IsNullOrEmpty(projectRoot)) return result;

            string path = PathFor(projectRoot);
            if (!File.Exists(path))
            {
                result.FileMissing = true;
                result.Overlay = null;
                return result;
            }

            JsonObject root;
            try
            {
                root = SettingsJson.Parse(File.ReadAllText(path)) as JsonObject;
                if (root == null) throw new FormatException("the project settings root must be an object.");
            }
            catch (Exception ex)
            {
                SetAside(path);
                result.Overlay = null;
                result.Issues.Add(Warning(SettingsIssueCodes.Invalid, string.Empty,
                    "project settings are unreadable and were set aside: " + ex.Message));
                return result;
            }

            string schema = SettingsJson.StringOrNull(root["schema"]);
            if (!string.Equals(schema, SchemaId, StringComparison.Ordinal))
                result.Issues.Add(Warning(SettingsIssueCodes.Invalid, "schema",
                    "unsupported project settings schema; the overlay is ignored."));

            foreach (var pair in root)
                if (!Contains(KnownRoot, pair.Key))
                    result.Issues.Add(Warning(SettingsIssueCodes.Invalid, pair.Key,
                        "unknown project settings section ignored: " + pair.Key));

            var editor = root["editor"] as JsonObject;
            if (editor == null)
            {
                if (root.ContainsKey("editor"))
                    result.Issues.Add(Warning(SettingsIssueCodes.Invalid, "editor", "editor must be an object."));
                return result;
            }

            foreach (var pair in editor)
                if (!Contains(KnownEditor, pair.Key))
                    result.Issues.Add(Warning(SettingsIssueCodes.Invalid, "editor." + pair.Key,
                        "only editor settings may be overridden by a project: " + pair.Key));

            var overlay = new EditorSettingsOverride
            {
                GridVisible = ReadBool(editor, "grid_visible", result.Issues),
                GridSnap = ReadBool(editor, "grid_snap", result.Issues),
                GridSize = ReadDouble(editor, "grid_size", result.Issues),
                AngleSnapDeg = ReadDouble(editor, "angle_snap_deg", result.Issues),
                ScaleSnap = ReadDouble(editor, "scale_snap", result.Issues),
                AutosaveMinutes = ReadDouble(editor, "autosave_minutes", result.Issues),
                UndoLimit = ReadInt(editor, "undo_limit", result.Issues),
                ViewportCameraSpeed = ReadDouble(editor, "viewport_camera_speed", result.Issues),
                ShowStats = ReadBool(editor, "show_stats", result.Issues),
                ShowGizmos = ReadBool(editor, "show_gizmos", result.Issues),
                ImportScale = ReadDouble(editor, "import_scale", result.Issues),
                ValidateOnSave = ReadBool(editor, "validate_on_save", result.Issues)
            };
            overlay.Normalize();
            result.Overlay = overlay;
            return result;
        }

        public static SettingsSaveResult Save(string projectRoot, EditorSettingsOverride overlay)
        {
            if (string.IsNullOrEmpty(projectRoot))
                return new SettingsSaveResult { Error = "project path is empty" };
            try
            {
                string path = PathFor(projectRoot);
                string directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

                var root = new JsonObject { ["schema"] = SchemaId };
                var editor = new JsonObject();
                if (overlay != null)
                {
                    if (overlay.GridVisible.HasValue) editor["grid_visible"] = overlay.GridVisible.Value;
                    if (overlay.GridSnap.HasValue) editor["grid_snap"] = overlay.GridSnap.Value;
                    if (overlay.GridSize.HasValue) editor["grid_size"] = overlay.GridSize.Value;
                    if (overlay.AngleSnapDeg.HasValue) editor["angle_snap_deg"] = overlay.AngleSnapDeg.Value;
                    if (overlay.ScaleSnap.HasValue) editor["scale_snap"] = overlay.ScaleSnap.Value;
                    if (overlay.AutosaveMinutes.HasValue) editor["autosave_minutes"] = overlay.AutosaveMinutes.Value;
                    if (overlay.UndoLimit.HasValue) editor["undo_limit"] = overlay.UndoLimit.Value;
                    if (overlay.ViewportCameraSpeed.HasValue)
                        editor["viewport_camera_speed"] = overlay.ViewportCameraSpeed.Value;
                    if (overlay.ShowStats.HasValue) editor["show_stats"] = overlay.ShowStats.Value;
                    if (overlay.ShowGizmos.HasValue) editor["show_gizmos"] = overlay.ShowGizmos.Value;
                    if (overlay.ImportScale.HasValue) editor["import_scale"] = overlay.ImportScale.Value;
                    if (overlay.ValidateOnSave.HasValue) editor["validate_on_save"] = overlay.ValidateOnSave.Value;
                }
                root["editor"] = editor;

                string temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
                File.WriteAllText(temporary, SettingsJson.Write(root));
                File.Move(temporary, path, true);
                return new SettingsSaveResult { Success = true };
            }
            catch (Exception ex)
            {
                return new SettingsSaveResult { Error = ex.Message };
            }
        }

        private static void SetAside(string path)
        {
            try
            {
                string stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss");
                File.Copy(path, path + ".invalid-" + stamp, true);
            }
            catch (Exception)
            {
                // Best effort: a read-only file must not prevent startup.
            }
        }

        private static bool Contains(string[] names, string name)
        {
            foreach (string candidate in names)
                if (string.Equals(candidate, name, StringComparison.Ordinal)) return true;
            return false;
        }

        private static bool? ReadBool(JsonObject editor, string name, List<SettingsIssue> issues)
        {
            if (!editor.TryGetPropertyValue(name, out JsonNode node) || node == null) return null;
            if (SettingsJson.TryGetBool(node, out bool value)) return value;
            issues.Add(Warning(SettingsIssueCodes.ValueInvalid, "editor." + name, name + " must be a boolean; ignored."));
            return null;
        }

        private static double? ReadDouble(JsonObject editor, string name, List<SettingsIssue> issues)
        {
            if (!editor.TryGetPropertyValue(name, out JsonNode node) || node == null) return null;
            if (SettingsJson.TryGetDouble(node, out double value)) return value;
            issues.Add(Warning(SettingsIssueCodes.ValueInvalid, "editor." + name, name + " must be a number; ignored."));
            return null;
        }

        private static int? ReadInt(JsonObject editor, string name, List<SettingsIssue> issues)
        {
            double? value = ReadDouble(editor, name, issues);
            return value.HasValue ? (int?)Math.Round(value.Value) : null;
        }

        private static SettingsIssue Warning(string code, string path, string message)
        {
            return new SettingsIssue { Code = code, Path = path, Message = message, IsWarning = true };
        }
    }
}
