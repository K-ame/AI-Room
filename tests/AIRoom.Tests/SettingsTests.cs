using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json.Nodes;
using AIRoom.Packaging;
using AIRoom.Settings;

namespace AIRoom.Tests
{
    /// <summary>
    /// Executable form of docs/spec/settings.md (ST-01..ST-10). The
    /// settings engine is pure logic: no WPF, no Host, no file watcher.
    /// </summary>
    public sealed class SettingsTests
    {
        private const string Sample = @"{
  ""schema"": ""airoom.settings/0.1"",
  ""features"": [
    { ""id"": ""ambient_audio"", ""label"": ""环境音"", ""description"": ""播放环境音。"",
      ""default"": false, ""binding"": ""audio.ambient.enabled"", ""group"": ""声音"", ""order"": 10 },
    { ""id"": ""hints"", ""label"": ""界面提示"", ""default"": true,
      ""binding"": ""ui.hints"", ""group"": ""界面"", ""order"": 30 }
  ],
  ""settings"": [
    { ""id"": ""ambient_volume"", ""label"": ""环境音音量"", ""description"": ""在作者音量上再乘一个倍率。"",
      ""type"": ""number"", ""default"": 0.8, ""min"": 0, ""max"": 1, ""step"": 0.05, ""unit"": ""×"",
      ""binding"": ""audio.ambient.volume"", ""requires"": [""ambient_audio""], ""group"": ""声音"", ""order"": 10 },
    { ""id"": ""hint_style"", ""label"": ""提示样式"", ""type"": ""choice"", ""default"": ""minimal"",
      ""choices"": [ { ""id"": ""minimal"", ""label"": ""简洁"" }, { ""id"": ""detailed"", ""label"": ""详细"" } ],
      ""binding"": ""ui.hint_style"", ""requires"": [""hints""], ""group"": ""界面"", ""order"": 20 },
    { ""id"": ""manual_switch"", ""label"": ""手动切镜"", ""type"": ""toggle"", ""default"": true,
      ""binding"": ""camera.user_switch"", ""group"": ""镜头"", ""order"": 5 }
  ]
}";

        // ---------------------------------------------------------------- helpers

        private static AuthorSettingsDocument Document(string json)
        {
            var validation = AuthorSettingsValidator.Validate(json);
            Assert.False(validation.HasErrors,
                "unexpected errors: " + string.Join("; ", validation.Issues.Select(i => i.ToString())));
            return validation.Document;
        }

        private static AuthorSettingsResolver Resolve(AuthorSettingsDocument document,
            Dictionary<string, JsonNode> overrides = null)
        {
            return new AuthorSettingsResolver(document, overrides);
        }

        private static Dictionary<string, JsonNode> Overrides(params string[] idValuePairs)
        {
            var result = new Dictionary<string, JsonNode>(StringComparer.Ordinal);
            for (int i = 0; i + 1 < idValuePairs.Length; i += 2)
                result[idValuePairs[i]] = JsonNode.Parse(idValuePairs[i + 1]);
            return result;
        }

        private static bool HasIssue(AuthorSettingsValidation validation, string code, bool warning)
        {
            foreach (var issue in validation.Issues)
                if (issue.Code == code && issue.IsWarning == warning) return true;
            return false;
        }

        private static bool HasIssue(AuthorSettingsResolver resolver, string code)
        {
            foreach (var issue in resolver.Issues)
                if (issue.Code == code) return true;
            return false;
        }

        // ---------------------------------------------------------------- ST-01 layers

        [Spec("ST-01", "common/editor/runtime layering and project overlay precedence")]
        public void LayersAndProjectOverlay()
        {
            string dir = Temp.Dir();
            try
            {
                string path = Path.Combine(dir, "settings.json");
                File.WriteAllText(path, @"{
  ""schema"": ""airoom.app-settings/0.1"",
  ""common"": { ""language"": ""zh-CN"", ""ui_scale"": 1.25 },
  ""editor"": { ""grid_size"": 0.25, ""grid_snap"": false },
  ""runtime"": { ""quality"": ""medium"", ""fps_cap"": 30, ""camera_navigation"": true }
}");
                var loaded = AppSettingsStore.Load(path);
                Assert.False(loaded.FileMissing);
                Assert.Equal("zh-CN", loaded.Settings.Common.Language);
                Assert.Near(1.25, loaded.Settings.Common.UiScale, 1e-9);
                Assert.False(loaded.Settings.Editor.GridSnap);
                Assert.Equal("medium", loaded.Settings.Runtime.Quality);
                Assert.Equal(30, loaded.Settings.Runtime.FpsCap);
                Assert.True(loaded.Settings.Runtime.CameraNavigation);

                string project = Path.Combine(dir, "project");
                Directory.CreateDirectory(Path.Combine(project, ".airoom-editor"));
                File.WriteAllText(Path.Combine(project, ".airoom-editor", "settings.json"), @"{
  ""schema"": ""airoom.project-settings/0.1"",
  ""editor"": { ""grid_size"": 1.0, ""show_gizmos"": false }
}");
                var overlay = ProjectSettingsStore.Load(project);
                Assert.False(overlay.FileMissing);
                Assert.NotNull(overlay.Overlay);

                var resolved = EditorSettings.Resolve(loaded.Settings.Editor, overlay.Overlay);
                Assert.Near(1.0, resolved.GridSize, 1e-9, "the project overlay wins");
                Assert.False(resolved.GridSnap, "fields the project does not override come from the app");
                Assert.False(resolved.ShowGizmos);

                var missing = ProjectSettingsStore.Load(Path.Combine(dir, "no-project"));
                Assert.True(missing.FileMissing);
                Assert.Null(missing.Overlay);

                // Cross-layer keys are not allowed in a project overlay.
                File.WriteAllText(Path.Combine(project, ".airoom-editor", "settings.json"), @"{
  ""schema"": ""airoom.project-settings/0.1"",
  ""common"": { ""ui_scale"": 2.0 }
}");
                var crossLayer = ProjectSettingsStore.Load(project);
                Assert.True(crossLayer.Issues.Count > 0, "a cross-layer override is diagnosed");
                Assert.True(crossLayer.Overlay.IsEmpty, "the cross-layer value is not applied");
            }
            finally
            {
                Temp.Delete(dir);
            }
        }

        // ---------------------------------------------------------------- ST-02 author resolution

        [Spec("ST-02", "user override > author default > binding fallback")]
        public void AuthorResolutionOrder()
        {
            var document = Document(Sample);
            var resolver = Resolve(document);

            Assert.False(resolver.IsFeatureOn("ambient_audio"), "the author default is off");
            Assert.True(resolver.IsFeatureOn("hints"));
            Assert.False(resolver.IsAvailable("ambient_volume"), "requires ambient_audio");

            Assert.Equal(false, resolver.GetBindingValue("audio.ambient.enabled").GetValue<bool>());
            Assert.Equal("minimal", resolver.GetBindingValue("ui.hint_style").GetValue<string>());

            // An undeclared binding uses the whitelist fallback.
            Assert.Near(1.0, resolver.GetBindingValue("audio.effects.volume").GetValue<double>(), 1e-9);
            Assert.Equal(true, resolver.GetBindingValue("camera.auto_director").GetValue<bool>());

            // Overrides are keyed by binding id (settings.md section 7.7 / R-SET-5), not by item id.
            var overrides = Overrides("audio.ambient.enabled", "true", "audio.ambient.volume", "0.5");
            var withUser = Resolve(document, overrides);
            Assert.True(withUser.IsFeatureOn("ambient_audio"), "the user override turns the feature on");
            Assert.True(withUser.IsAvailable("ambient_volume"));
            Assert.Near(0.5, withUser.GetNumber("ambient_volume"), 1e-9);
            Assert.Equal(true, withUser.GetBindingValue("audio.ambient.enabled").GetValue<bool>());
            Assert.Near(0.5, withUser.GetBindingValue("audio.ambient.volume").GetValue<double>(), 1e-9);
            Assert.True(withUser.IsModified("ambient_volume"));
            Assert.False(withUser.IsModified("hint_style"));

            // A room that declares nothing falls back for every binding.
            var empty = Resolve(new AuthorSettingsDocument());
            Assert.Near(1.0, empty.GetBindingValue("audio.ambient.volume").GetValue<double>(), 1e-9);
            Assert.Equal(true, empty.GetBindingValue("observer.visible").GetValue<bool>());
        }

        // ---------------------------------------------------------------- ST-03 values and ranges

        [Spec("ST-03", "toggle/choice/number defaults, ranges and choices")]
        public void TypedValues()
        {
            var document = Document(Sample);
            Assert.Equal(3, document.Settings.Count);
            Assert.Equal("number", document.Settings[0].Type);
            Assert.Near(0.8, document.Settings[0].DefaultNumber, 1e-9);
            Assert.Near(0.05, document.Settings[0].Step.Value, 1e-9);

            var overrides = Overrides(
                "audio.ambient.enabled", "true",
                "audio.ambient.volume", "2.5",
                "ui.hint_style", "\"detailed\"",
                "camera.user_switch", "false");
            var resolver = Resolve(document, overrides);
            Assert.Near(1.0, resolver.GetNumber("ambient_volume"), 1e-9, "an out-of-range override is clamped");
            Assert.True(HasIssue(resolver, SettingsIssueCodes.OverrideInvalid));
            Assert.Equal("detailed", resolver.GetChoice("hint_style"));
            Assert.False(resolver.GetToggle("manual_switch"));

            var invalidChoice = Resolve(document, Overrides("ui.hint_style", "\"fancy\""));
            Assert.Equal("minimal", invalidChoice.GetChoice("hint_style"));
            Assert.True(HasIssue(invalidChoice, SettingsIssueCodes.OverrideInvalid));

            var invalidType = Resolve(document, Overrides("camera.user_switch", "\"off\""));
            Assert.True(invalidType.GetToggle("manual_switch"), "a wrongly typed override falls back to the default");
            Assert.True(HasIssue(invalidType, SettingsIssueCodes.OverrideInvalid));

            // An override stored under the item id is not a binding id: it is ignored and logged.
            var byItemId = Resolve(document, Overrides("ambient_volume", "0.5"));
            Assert.Near(0.8, byItemId.GetNumber("ambient_volume"), 1e-9,
                "overrides are keyed by binding id, not item id");
            Assert.True(HasIssue(byItemId, SettingsIssueCodes.OverrideInvalid));

            var badDefault = AuthorSettingsValidator.Validate(@"{
  ""schema"": ""airoom.settings/0.1"",
  ""settings"": [ { ""id"": ""volume"", ""label"": ""音量"", ""type"": ""number"",
    ""default"": 2, ""min"": 0, ""max"": 1, ""step"": 0.1, ""binding"": ""audio.ambient.volume"" } ]
}");
            Assert.True(HasIssue(badDefault, SettingsIssueCodes.DefaultInvalid, false));

            var badChoiceDefault = AuthorSettingsValidator.Validate(@"{
  ""schema"": ""airoom.settings/0.1"",
  ""settings"": [ { ""id"": ""style"", ""label"": ""样式"", ""type"": ""choice"", ""default"": ""fancy"",
    ""choices"": [ { ""id"": ""minimal"", ""label"": ""简洁"" }, { ""id"": ""detailed"", ""label"": ""详细"" } ],
    ""binding"": ""ui.hint_style"" } ]
}");
            Assert.True(HasIssue(badChoiceDefault, SettingsIssueCodes.DefaultInvalid, false));

            var badRange = AuthorSettingsValidator.Validate(@"{
  ""schema"": ""airoom.settings/0.1"",
  ""settings"": [ { ""id"": ""volume"", ""label"": ""音量"", ""type"": ""number"",
    ""default"": 0.5, ""min"": 0, ""max"": 2, ""step"": 0.1, ""binding"": ""audio.ambient.volume"" } ]
}");
            Assert.True(HasIssue(badRange, SettingsIssueCodes.RangeInvalid, false), "the range leaves the binding range");
        }

        // ---------------------------------------------------------------- ST-04 requirements

        [Spec("ST-04", "requires: unknown feature, circular dependency, disabled dependency")]
        public void Requirements()
        {
            var unknown = AuthorSettingsValidator.Validate(@"{
  ""schema"": ""airoom.settings/0.1"",
  ""features"": [ { ""id"": ""voice"", ""label"": ""语音"", ""default"": true,
    ""binding"": ""audio.effects.enabled"", ""requires"": [""ghost""] } ]
}");
            Assert.True(HasIssue(unknown, SettingsIssueCodes.RequirementUnknown, false));
            Assert.Equal(0, unknown.Document.Features.Count, "an item with a broken requirement is hidden");

            var settingRequiresSetting = AuthorSettingsValidator.Validate(@"{
  ""schema"": ""airoom.settings/0.1"",
  ""settings"": [
    { ""id"": ""volume"", ""label"": ""音量"", ""type"": ""number"", ""default"": 0.5,
      ""min"": 0, ""max"": 1, ""step"": 0.1, ""binding"": ""audio.ambient.volume"" },
    { ""id"": ""enabled"", ""label"": ""开关"", ""type"": ""toggle"", ""default"": true,
      ""binding"": ""audio.ambient.enabled"", ""requires"": [""volume""] } ]
}");
            Assert.True(HasIssue(settingRequiresSetting, SettingsIssueCodes.RequirementUnknown, false),
                "requires may only reference features");

            var cycle = AuthorSettingsValidator.Validate(@"{
  ""schema"": ""airoom.settings/0.1"",
  ""features"": [
    { ""id"": ""a"", ""label"": ""甲"", ""default"": true, ""binding"": ""ui.hints"", ""requires"": [""b""] },
    { ""id"": ""b"", ""label"": ""乙"", ""default"": true, ""binding"": ""observer.visible"", ""requires"": [""a""] } ]
}");
            Assert.True(HasIssue(cycle, SettingsIssueCodes.RequirementCycle, false));

            var document = Document(Sample);
            var resolver = Resolve(document);
            Assert.False(resolver.IsAvailable("ambient_volume"));
            Assert.Near(0.8, resolver.GetNumber("ambient_volume"), 1e-9,
                "an unavailable setting ignores the stored override");
            Assert.Contains(resolver.GetUnavailableReason("ambient_volume"), "环境音");
            Assert.Equal(string.Empty, resolver.GetUnavailableReason("hint_style"));

            var enabled = Resolve(document, Overrides("audio.ambient.enabled", "true", "audio.ambient.volume", "0.2"));
            Assert.True(enabled.IsAvailable("ambient_volume"));
            Assert.Near(0.2, enabled.GetNumber("ambient_volume"), 1e-9);
        }

        // ---------------------------------------------------------------- ST-05 bindings

        [Spec("ST-05", "unknown binding warns and hides; type mismatch and duplicates are errors")]
        public void Bindings()
        {
            var unknown = AuthorSettingsValidator.Validate(@"{
  ""schema"": ""airoom.settings/0.1"",
  ""features"": [
    { ""id"": ""known"", ""label"": ""已知"", ""default"": true, ""binding"": ""ui.hints"" },
    { ""id"": ""future"", ""label"": ""未来"", ""default"": true, ""binding"": ""camera.dolly_zoom"" } ]
}");
            Assert.False(unknown.HasErrors);
            Assert.True(HasIssue(unknown, SettingsIssueCodes.BindingUnknown, true));
            Assert.Equal(1, unknown.Document.Features.Count, "only the unknown item is hidden");
            Assert.Equal("known", unknown.Document.Features[0].Id);
            Assert.True(unknown.HasWarnings);

            var mismatch = AuthorSettingsValidator.Validate(@"{
  ""schema"": ""airoom.settings/0.1"",
  ""features"": [ { ""id"": ""volume"", ""label"": ""音量"", ""default"": true,
    ""binding"": ""audio.ambient.volume"" } ]
}");
            Assert.True(HasIssue(mismatch, SettingsIssueCodes.BindingTypeMismatch, false));

            var duplicate = AuthorSettingsValidator.Validate(@"{
  ""schema"": ""airoom.settings/0.1"",
  ""features"": [
    { ""id"": ""one"", ""label"": ""一"", ""default"": true, ""binding"": ""ui.hints"" },
    { ""id"": ""two"", ""label"": ""二"", ""default"": true, ""binding"": ""ui.hints"" } ]
}");
            Assert.True(HasIssue(duplicate, SettingsIssueCodes.BindingDuplicate, false));
            Assert.Equal(1, duplicate.Document.Features.Count);

            var unknownSetting = AuthorSettingsValidator.Validate(@"{
  ""schema"": ""airoom.settings/0.1"",
  ""settings"": [ { ""id"": ""style"", ""label"": ""样式"", ""type"": ""choice"", ""default"": ""a"",
    ""choices"": [ { ""id"": ""a"", ""label"": ""甲"" }, { ""id"": ""b"", ""label"": ""乙"" } ],
    ""binding"": ""ui.nope"" } ]
}");
            Assert.False(unknownSetting.HasErrors);
            Assert.True(HasIssue(unknownSetting, SettingsIssueCodes.BindingUnknown, true));
            Assert.Equal(0, unknownSetting.Document.Settings.Count);

            // binding is required by the schema (settings.md section 7.2/7.3); a missing one is structural.
            var missingFeature = AuthorSettingsValidator.Validate(@"{
  ""schema"": ""airoom.settings/0.1"",
  ""features"": [ { ""id"": ""hints"", ""label"": ""提示"", ""default"": true } ]
}");
            Assert.True(HasIssue(missingFeature, SettingsIssueCodes.Invalid, false));
            Assert.Equal(0, missingFeature.Document.Features.Count);

            var missingSetting = AuthorSettingsValidator.Validate(@"{
  ""schema"": ""airoom.settings/0.1"",
  ""settings"": [ { ""id"": ""volume"", ""label"": ""音量"", ""type"": ""number"",
    ""default"": 0.5, ""min"": 0, ""max"": 1, ""step"": 0.1 } ]
}");
            Assert.True(HasIssue(missingSetting, SettingsIssueCodes.Invalid, false));
            Assert.Equal(0, missingSetting.Document.Settings.Count);
        }

        // ---------------------------------------------------------------- ST-06 package contents

        [Spec("ST-06", "export excludes .airoom-editor and keeps preview plus author settings")]
        public void ExportExcludesEditorSettings()
        {
            var project = ProjectFx.Create();
            string work = Temp.Dir();
            try
            {
                project.Write("settings.airoom.json", System.Text.Encoding.UTF8.GetBytes(Sample));
                project.Write(".airoom-editor/settings.json",
                    System.Text.Encoding.UTF8.GetBytes(@"{ ""schema"": ""airoom.project-settings/0.1"",
  ""editor"": { ""grid_size"": 2.0 } }"));
                project.Write(".airoom-editor/autosave/state.json",
                    System.Text.Encoding.UTF8.GetBytes(@"{ ""dirty"": true }"));

                string zip = Path.Combine(work, "out.airoom");
                new PackageBuilder(ZipPkg.Json).Build(project.Dir, zip);

                using (var archive = ZipFile.OpenRead(zip))
                {
                    var names = archive.Entries.Select(e => e.FullName).ToList();
                    Assert.True(names.Contains("settings.airoom.json"), "the author declaration is exported");
                    Assert.True(names.Contains("preview.png"), "the cover is exported");
                    Assert.False(names.Any(n => n.StartsWith(".airoom-editor/", StringComparison.Ordinal)),
                        "project/editor state is never exported");
                }

                // The shipped sample must keep passing strict authoring validation.
                var sample = AuthorSettingsValidator.ReadFile(Path.Combine(
                    Fx.RepoRoot, "samples", "projects", "studio_01", AuthorSettingsValidator.FileName));
                Assert.False(sample.HasErrors,
                    "the sample settings.airoom.json is invalid: "
                    + string.Join("; ", sample.Issues.Select(i => i.ToString())));
            }
            finally
            {
                project.Delete();
                Temp.Delete(work);
            }
        }

        // ---------------------------------------------------------------- ST-07 app settings recovery

        [Spec("ST-07", "corrupt settings recover from backup, unknown fields survive, values clamp")]
        public void AppSettingsRecovery()
        {
            string dir = Temp.Dir();
            try
            {
                string path = Path.Combine(dir, AppSettingsStore.FileName);
                File.WriteAllText(path, @"{
  ""schema"": ""airoom.app-settings/0.1"",
  ""future_section"": { ""keep"": true },
  ""common"": { ""beta"": 1, ""ui_scale"": 9, ""language"": ""zh-CN"" },
  ""editor"": { ""grid_size"": 0.5 },
  ""runtime"": { ""fps_cap"": 77 },
  ""rooms"": { ""studio-01"": { ""ambient_audio"": true } }
}");
                var loaded = AppSettingsStore.Load(path);
                Assert.False(loaded.FileMissing);
                Assert.Near(2.0, loaded.Settings.Common.UiScale, 1e-9, "ui_scale is clamped to its range");
                Assert.Equal(60, loaded.Settings.Runtime.FpsCap, "an unsupported fps cap falls back to 60");
                Assert.True(loaded.Issues.Any(i => i.Code == SettingsIssueCodes.ValueInvalid));
                Assert.True(loaded.Settings.Rooms.ContainsKey("studio-01"));
                Assert.True(loaded.Settings.Rooms["studio-01"]["ambient_audio"].GetValue<bool>());

                // Saving keeps unknown fields and the room overrides (R-SET-2 forward compatibility).
                loaded.Settings.Editor.GridSize = 0.75;
                Assert.True(AppSettingsStore.Save(path, loaded.Settings).Success);
                string saved = File.ReadAllText(path);
                Assert.Contains(saved, "future_section");
                Assert.Contains(saved, "\"beta\"");
                Assert.Contains(saved, "studio-01");

                // Make the backup meaningful: save 0.5 first, then 0.75.
                var first = new AppSettings();
                first.Editor.GridSize = 0.5;
                Assert.True(AppSettingsStore.Save(path, first).Success);
                var second = new AppSettings();
                second.Editor.GridSize = 0.75;
                Assert.True(AppSettingsStore.Save(path, second).Success);
                Assert.True(File.Exists(AppSettingsStore.BackupPath(path)));

                File.WriteAllText(path, "{");
                var recovered = AppSettingsStore.Load(path);
                Assert.True(recovered.RecoveredFromBackup);
                Assert.Near(0.5, recovered.Settings.Editor.GridSize, 1e-9);

                // A corrupt file must not displace the last usable backup when saving over it.
                string backupText = File.ReadAllText(AppSettingsStore.BackupPath(path));
                File.WriteAllText(path, "{");
                var third = new AppSettings();
                third.Editor.GridSize = 0.9;
                Assert.True(AppSettingsStore.Save(path, third).Success);
                Assert.Equal(backupText, File.ReadAllText(AppSettingsStore.BackupPath(path)));

                var missing = AppSettingsStore.Load(Path.Combine(dir, "missing", "settings.json"));
                Assert.True(missing.FileMissing);
                Assert.Near(0.25, missing.Settings.Editor.GridSize, 1e-9);
            }
            finally
            {
                Temp.Delete(dir);
            }
        }

        // ---------------------------------------------------------------- ST-08 plain text only

        [Spec("ST-08", "author declarations are plain text: no scripts, paths or URLs")]
        public void NoExecutableFields()
        {
            var script = AuthorSettingsValidator.Validate(@"{
  ""schema"": ""airoom.settings/0.1"",
  ""features"": [ { ""id"": ""x"", ""label"": ""X"", ""default"": true,
    ""binding"": ""ui.hints"", ""script"": ""alert(1)"" } ]
}");
            Assert.True(HasIssue(script, SettingsIssueCodes.Invalid, false));
            Assert.Equal(0, script.Document.Features.Count);

            var urlChoice = AuthorSettingsValidator.Validate(@"{
  ""schema"": ""airoom.settings/0.1"",
  ""settings"": [ { ""id"": ""style"", ""label"": ""样式"", ""type"": ""choice"", ""default"": ""a"",
    ""choices"": [ { ""id"": ""a"", ""label"": ""甲"", ""url"": ""https://example.com"" },
                   { ""id"": ""b"", ""label"": ""乙"" } ],
    ""binding"": ""ui.hint_style"" } ]
}");
            Assert.True(HasIssue(urlChoice, SettingsIssueCodes.Invalid, false));

            var traversal = AuthorSettingsValidator.Validate(@"{
  ""schema"": ""airoom.settings/0.1"",
  ""features"": [ { ""id"": ""../evil"", ""label"": ""X"", ""default"": true, ""binding"": ""ui.hints"" } ]
}");
            Assert.True(HasIssue(traversal, SettingsIssueCodes.IdInvalid, false));

            var rootExtra = AuthorSettingsValidator.Validate(@"{
  ""schema"": ""airoom.settings/0.1"", ""execute"": ""rm -rf /"" }");
            Assert.True(HasIssue(rootExtra, SettingsIssueCodes.Invalid, false));

            // Markup in a label is inert data and is displayed verbatim, never interpreted.
            var text = AuthorSettingsValidator.Validate(@"{
  ""schema"": ""airoom.settings/0.1"",
  ""features"": [ { ""id"": ""hints"", ""label"": ""<b>提示</b>"", ""default"": true,
    ""binding"": ""ui.hints"" } ]
}");
            Assert.False(text.HasErrors,
                "unexpected: " + string.Join("; ", text.Issues.Select(i => i.ToString())));
            Assert.Equal("<b>提示</b>", text.Document.Features[0].Label);
            var resolver = Resolve(text.Document);
            Assert.Equal("<b>提示</b>", text.Document.Features[0].Label);
            Assert.True(resolver.IsFeatureOn("hints"));

            // Runtime reads are lenient (settings.md section 7.5): fields a newer author tool adds are
            // ignored, never executed, so forward compatibility does not cost the whole declaration.
            var future = AuthorSettingsValidator.Validate(@"{
  ""schema"": ""airoom.settings/0.1"",
  ""future_root"": { ""anything"": true },
  ""features"": [ { ""id"": ""hints"", ""label"": ""提示"", ""default"": true,
    ""binding"": ""ui.hints"", ""future_field"": 1 } ],
  ""settings"": [ { ""id"": ""style"", ""label"": ""样式"", ""type"": ""choice"", ""default"": ""minimal"",
    ""future_field"": true,
    ""choices"": [ { ""id"": ""minimal"", ""label"": ""简洁"", ""future_field"": ""x"" },
                   { ""id"": ""detailed"", ""label"": ""详细"" } ],
    ""binding"": ""ui.hint_style"" } ]
}", false);
            Assert.False(future.HasErrors,
                "lenient reads must ignore unknown fields: " + string.Join("; ", future.Issues.Select(i => i.ToString())));
            Assert.Equal(1, future.Document.Features.Count);
            Assert.Equal(1, future.Document.Settings.Count);
            Assert.True(Resolve(future.Document).IsFeatureOn("hints"));

            // The same file is still rejected when authoring, so typos are caught at export/install.
            var strictFuture = AuthorSettingsValidator.Validate(@"{
  ""schema"": ""airoom.settings/0.1"",
  ""features"": [ { ""id"": ""hints"", ""label"": ""提示"", ""default"": true,
    ""binding"": ""ui.hints"", ""future_field"": 1 } ]
}");
            Assert.True(HasIssue(strictFuture, SettingsIssueCodes.Invalid, false));
        }

        // ---------------------------------------------------------------- ST-09 player change set

        [Spec("ST-09", "the out-of-process player change set merges through app normalization")]
        public void PendingSettingsExchange()
        {
            string dir = Temp.Dir();
            try
            {
                string settingsPath = Path.Combine(dir, "settings.json");
                string pendingPath = PendingSettingsStore.PathFor(settingsPath);
                Assert.Equal(Path.Combine(dir, "state", "runtime-pending.json"), pendingPath);
                Assert.Null(PendingSettingsStore.Load(pendingPath), "a missing change set is not an error");

                Directory.CreateDirectory(Path.Combine(dir, "state"));
                File.WriteAllText(pendingPath, @"{
  ""schema"": ""airoom.pending-settings/0.1"",
  ""room_id"": ""studio-01"",
  ""common"": { ""language"": ""ja"", ""reduce_motion"": true },
  ""runtime"": { ""display_mode"": ""borderless"", ""quality"": ""ultra"", ""vsync"": false,
                 ""fps_cap"": 144, ""pause_on_focus_loss"": false, ""camera_navigation"": true,
                 ""master_volume"": 0.35, ""muted"": true },
  ""room"": { ""audio.ambient.enabled"": true, ""audio.ambient.volume"": 0.4 }
}");
                var pending = PendingSettingsStore.Load(pendingPath);
                Assert.NotNull(pending);
                Assert.Equal("studio-01", pending.RoomId);

                var settings = new AppSettings();
                Assert.True(PendingSettingsStore.Apply(settings, pending));
                Assert.Equal("ja", settings.Common.Language);
                Assert.True(settings.Common.ReduceMotion);
                Assert.Equal("borderless", settings.Runtime.DisplayMode);
                Assert.Equal("ultra", settings.Runtime.Quality);
                Assert.False(settings.Runtime.VSync);
                Assert.Equal(144, settings.Runtime.FpsCap);
                Assert.False(settings.Runtime.PauseOnFocusLoss);
                Assert.True(settings.Runtime.CameraNavigation);
                Assert.Near(0.35, settings.Runtime.MasterVolume, 1e-9);
                Assert.True(settings.Runtime.Muted);
                Assert.True(settings.Rooms["studio-01"]["audio.ambient.enabled"].GetValue<bool>());
                Assert.Near(0.4, settings.Rooms["studio-01"]["audio.ambient.volume"].GetValue<double>(), 1e-9);

                // "system" means follow the OS again (null); an empty room map removes the overrides.
                File.WriteAllText(pendingPath, @"{
  ""schema"": ""airoom.pending-settings/0.1"",
  ""room_id"": ""studio-01"",
  ""common"": { ""language"": ""system"" },
  ""room"": {}
}");
                var clear = PendingSettingsStore.Load(pendingPath);
                Assert.True(PendingSettingsStore.Apply(settings, clear));
                Assert.Null(settings.Common.Language);
                Assert.False(settings.Rooms.ContainsKey("studio-01"));

                // Out-of-range values fall back to the built-in defaults (R-SET-3), never into the file.
                File.WriteAllText(pendingPath, @"{
  ""schema"": ""airoom.pending-settings/0.1"",
  ""common"": { ""language"": ""fr"" },
  ""runtime"": { ""display_mode"": ""cinema"", ""quality"": ""insane"", ""fps_cap"": 77,
                 ""master_volume"": 9, ""muted"": false }
}");
                var invalid = PendingSettingsStore.Load(pendingPath);
                // Apply against fresh settings so the preset expansion from the earlier change set
                // does not decide the advanced values here.
                var invalidSettings = new AppSettings();
                Assert.True(PendingSettingsStore.Apply(invalidSettings, invalid));
                Assert.Null(invalidSettings.Common.Language, "an unsupported language is ignored");
                Assert.Equal("windowed", invalidSettings.Runtime.DisplayMode);
                Assert.Equal("high", invalidSettings.Runtime.Quality);
                Assert.Equal(60, invalidSettings.Runtime.FpsCap);
                Assert.Near(1.0, invalidSettings.Runtime.MasterVolume, 1e-9);
                Assert.False(invalidSettings.Runtime.Muted);
                Assert.False(invalidSettings.Runtime.CameraNavigation, "free camera is off by default");

                // A file from a future or foreign schema is ignored as a whole.
                File.WriteAllText(pendingPath, @"{
  ""schema"": ""airoom.pending-settings/9.9"",
  ""common"": { ""language"": ""ja"" }
}");
                Assert.Null(PendingSettingsStore.Load(pendingPath));

                PendingSettingsStore.Delete(pendingPath);
                Assert.False(File.Exists(pendingPath));
                PendingSettingsStore.Delete(pendingPath);
            }
            finally
            {
                Temp.Delete(dir);
            }
        }

        // ---------------------------------------------------------------- ST-10 advanced graphics

        [Spec("ST-10", "graphics presets fill advanced values, normalize and round-trip through the change set")]
        public void GraphicsPresetsAndValues()
        {
            var runtime = new RuntimeSettings();
            Assert.Equal("high", runtime.Quality);
            Assert.Equal(100, runtime.RenderScale);
            Assert.Equal(4, runtime.Msaa);
            Assert.Equal("smaa", runtime.PostAa);
            Assert.Equal("full", runtime.TextureQuality);
            Assert.Equal(4, runtime.AnisotropicFiltering);
            Assert.Equal("medium", runtime.Shadows);

            GraphicsPresets.Apply(runtime, "low");
            Assert.Equal(75, runtime.RenderScale);
            Assert.Equal(0, runtime.Msaa);
            Assert.Equal("off", runtime.PostAa);
            Assert.Equal("quarter", runtime.TextureQuality);
            Assert.Equal(1, runtime.AnisotropicFiltering);
            Assert.Equal("off", runtime.Shadows);

            GraphicsPresets.Apply(runtime, "medium");
            Assert.Equal(100, runtime.RenderScale);
            Assert.Equal(2, runtime.Msaa);
            Assert.Equal("fxaa", runtime.PostAa);
            Assert.Equal("half", runtime.TextureQuality);
            Assert.Equal(2, runtime.AnisotropicFiltering);
            Assert.Equal("low", runtime.Shadows);

            GraphicsPresets.Apply(runtime, "ultra");
            Assert.Equal(8, runtime.Msaa);
            Assert.Equal(16, runtime.AnisotropicFiltering);
            Assert.Equal("high", runtime.Shadows);

            // Custom is not a preset: applying it never rewrites the values the user chose.
            GraphicsPresets.Apply(runtime, "custom");
            Assert.Equal(8, runtime.Msaa);
            Assert.True(GraphicsPresets.IsPreset("high"));
            Assert.False(GraphicsPresets.IsPreset("custom"));

            runtime.Quality = "custom";
            runtime.Normalize();
            Assert.Equal("custom", runtime.Quality);
            runtime.RenderScale = 60;
            runtime.Msaa = 3;
            runtime.PostAa = "taa";
            runtime.TextureQuality = "eighth";
            runtime.AnisotropicFiltering = 32;
            runtime.Shadows = "cinema";
            runtime.Normalize();
            Assert.Equal(100, runtime.RenderScale);
            Assert.Equal(4, runtime.Msaa);
            Assert.Equal("smaa", runtime.PostAa);
            Assert.Equal("full", runtime.TextureQuality);
            Assert.Equal(4, runtime.AnisotropicFiltering);
            Assert.Equal("medium", runtime.Shadows);

            // A preset label with mismatched advanced values normalizes to Custom, so the stored
            // quality always describes what actually renders.
            var mismatched = new RuntimeSettings { Quality = "low" };
            mismatched.Normalize();
            Assert.Equal("custom", mismatched.Quality);
            var matching = new RuntimeSettings();
            matching.Normalize();
            Assert.Equal("high", matching.Quality);

            string dir = Temp.Dir();
            try
            {
                string path = Path.Combine(dir, "settings.json");
                var settings = new AppSettings();
                GraphicsPresets.Apply(settings.Runtime, "ultra");
                settings.Runtime.Quality = "custom";
                Assert.True(AppSettingsStore.Save(path, settings).Success);

                var loaded = AppSettingsStore.Load(path);
                Assert.Equal("custom", loaded.Settings.Runtime.Quality);
                Assert.Equal(100, loaded.Settings.Runtime.RenderScale);
                Assert.Equal(8, loaded.Settings.Runtime.Msaa);
                Assert.Equal("smaa", loaded.Settings.Runtime.PostAa);
                Assert.Equal("full", loaded.Settings.Runtime.TextureQuality);
                Assert.Equal(16, loaded.Settings.Runtime.AnisotropicFiltering);
                Assert.Equal("high", loaded.Settings.Runtime.Shadows);

                string pendingPath = PendingSettingsStore.PathFor(path);
                Directory.CreateDirectory(Path.Combine(dir, "state"));
                File.WriteAllText(pendingPath, @"{
  ""schema"": ""airoom.pending-settings/0.1"",
  ""runtime"": { ""quality"": ""custom"", ""render_scale"": 50, ""msaa"": 2, ""post_aa"": ""fxaa"",
                 ""texture_quality"": ""quarter"", ""anisotropic_filtering"": 8,
                 ""shadows"": ""low"" }
}");
                var pending = PendingSettingsStore.Load(pendingPath);
                Assert.True(PendingSettingsStore.Apply(loaded.Settings, pending));
                Assert.Equal("custom", loaded.Settings.Runtime.Quality);
                Assert.Equal(50, loaded.Settings.Runtime.RenderScale);
                Assert.Equal(2, loaded.Settings.Runtime.Msaa);
                Assert.Equal("fxaa", loaded.Settings.Runtime.PostAa);
                Assert.Equal("quarter", loaded.Settings.Runtime.TextureQuality);
                Assert.Equal(8, loaded.Settings.Runtime.AnisotropicFiltering);
                Assert.Equal("low", loaded.Settings.Runtime.Shadows);

                // Unsupported values fall back to the built-in defaults (R-SET-3).
                File.WriteAllText(pendingPath, @"{
  ""schema"": ""airoom.pending-settings/0.1"",
  ""runtime"": { ""quality"": ""insane"", ""render_scale"": 60, ""msaa"": 3, ""post_aa"": ""taa"",
                 ""texture_quality"": ""eighth"", ""anisotropic_filtering"": 32,
                 ""shadows"": ""cinema"" }
}");
                var invalid = PendingSettingsStore.Load(pendingPath);
                Assert.True(PendingSettingsStore.Apply(loaded.Settings, invalid));
                Assert.Equal("high", loaded.Settings.Runtime.Quality);
                Assert.Equal(100, loaded.Settings.Runtime.RenderScale);
                Assert.Equal(4, loaded.Settings.Runtime.Msaa);
                Assert.Equal("smaa", loaded.Settings.Runtime.PostAa);
                Assert.Equal("full", loaded.Settings.Runtime.TextureQuality);
                Assert.Equal(4, loaded.Settings.Runtime.AnisotropicFiltering);
                Assert.Equal("medium", loaded.Settings.Runtime.Shadows);

                PendingSettingsStore.Delete(pendingPath);
            }
            finally
            {
                Temp.Delete(dir);
            }
        }
    }
}
