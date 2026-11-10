using System;
using System.Collections.Generic;

namespace AIRoom.Core
{
    /// <summary>
    /// Checks a room description for mistakes a creator (or the inference tool) could make.
    /// Performance rules R-PF-1~10 live here too; the model only exposes declarative fields, so performance
    /// data can never carry executable content (R-PF-10).
    /// </summary>
    public static class RoomValidator
    {
        public const int MaxCameras = 64;
        public const double MinFovDeg = 10;
        public const double MaxFovDeg = 120;
        public const double MinDwellS = 0.5;
        public const int MaxAmbientAudio = 8;
        public const int MaxEffectAudio = 128;
        public const int MaxAudioFadeMs = 10000;
        private const string AudioFolder = "assets/audio/";

        private const string ObserverToken = "observer";
        private const string CameraToken = "camera";
        private const string AwayToken = "away";

        private static readonly HashSet<string> Poses = new HashSet<string> { "sit", "lie", "stand", "touch", "lean" };
        private static readonly HashSet<string> Roles = new HashSet<string>(CameraRoles.All, StringComparer.Ordinal);
        private static readonly HashSet<string> CueEventNames = new HashSet<string>(CueEvents.All, StringComparer.Ordinal);
        private static readonly HashSet<string> MicroPhases = new HashSet<string>(MicroActionPhases.All, StringComparer.Ordinal);

        public static List<string> Validate(RoomDefinition room, IReadOnlyCollection<string> availableAssets = null)
        {
            var problems = new List<string>();
            if (room == null)
            {
                problems.Add("room 为空");
                return problems;
            }

            if (string.IsNullOrWhiteSpace(room.Schema) || !room.Schema.StartsWith("airoom.room/"))
                problems.Add("schema 必须以 airoom.room/ 开头");

            CheckText(problems, "room.name", room.Name, UntrustedText.MaxNameLength);

            var zoneIds = new HashSet<string>();
            foreach (var z in room.Zones ?? new List<ZoneDef>())
            {
                if (string.IsNullOrWhiteSpace(z.Id)) { problems.Add("存在没有 id 的 zone"); continue; }
                if (!zoneIds.Add(z.Id)) problems.Add("zone id 重复: " + z.Id);
                CheckText(problems, "zone " + z.Id + ".id", z.Id, UntrustedText.MaxIdLength);
                CheckText(problems, "zone " + z.Id + ".label", z.Label, UntrustedText.MaxLabelLength);
                CheckTextList(problems, "zone " + z.Id + ".purposes", z.Purposes);
            }

            var objects = new Dictionary<string, ObjectDef>();
            var anchorKeys = new HashSet<string>();
            foreach (var o in room.Objects ?? new List<ObjectDef>())
            {
                if (string.IsNullOrWhiteSpace(o.Id)) { problems.Add("存在没有 id 的 object"); continue; }
                if (objects.ContainsKey(o.Id)) { problems.Add("object id 重复: " + o.Id); continue; }
                objects[o.Id] = o;
                CheckText(problems, "object " + o.Id + ".id", o.Id, UntrustedText.MaxIdLength);
                CheckText(problems, "object " + o.Id + ".type", o.Type, UntrustedText.MaxLabelLength);
                CheckText(problems, "object " + o.Id + ".label", o.Label, UntrustedText.MaxLabelLength);
                CheckStates(problems, "object " + o.Id, o.States, o.State);

                var localAnchors = new HashSet<string>();
                foreach (var a in o.Anchors ?? new List<AnchorDef>())
                {
                    if (string.IsNullOrWhiteSpace(a.Id)) { problems.Add(o.Id + ": 存在没有 id 的 anchor"); continue; }
                    if (!localAnchors.Add(a.Id)) problems.Add(o.Id + ": anchor id 重复: " + a.Id);
                    CheckText(problems, o.Id + "/" + a.Id + ".id", a.Id, UntrustedText.MaxIdLength);
                    if (string.IsNullOrWhiteSpace(a.Pose) || !Poses.Contains(a.Pose))
                        problems.Add(o.Id + "/" + a.Id + ": pose 必须是 sit/lie/stand/touch/lean 之一");
                    if (a.Pos != null && a.Pos.Length != 3)
                        problems.Add(o.Id + "/" + a.Id + ": pos 必须是 [x, y, z]");
                    ValidateFacing(a.Facing, o.Id + "/" + a.Id + ".facing", problems);
                    anchorKeys.Add(o.Id + "/" + a.Id);
                }
            }

            foreach (var o in objects.Values)
            {
                if (!string.IsNullOrEmpty(o.Zone) && !zoneIds.Contains(o.Zone))
                    problems.Add(o.Id + ": zone 不存在: " + o.Zone);
                if (string.IsNullOrEmpty(o.Zone) && zoneIds.Count > 0 && o.Anchors != null && o.Anchors.Count > 0)
                    problems.Add(o.Id + ": 有锚点的物件必须指定 zone");

                // states
                if (o.State != null)
                {
                    foreach (var kv in o.State)
                    {
                        if (o.States == null || !o.States.ContainsKey(kv.Key))
                        {
                            problems.Add(o.Id + ": state 的键没有在 states 里声明: " + kv.Key);
                            continue;
                        }
                        if (!o.States[kv.Key].Contains(kv.Value))
                            problems.Add(o.Id + ": state." + kv.Key + " 的值不在允许范围内: " + kv.Value);
                    }
                }

                // affordances
                foreach (var a in o.Affordances ?? new List<AffordanceDef>())
                {
                    if (string.IsNullOrWhiteSpace(a.Verb)) { problems.Add(o.Id + ": 存在没有 verb 的 affordance"); continue; }
                    CheckText(problems, "object " + o.Id + ".affordance.verb", a.Verb, UntrustedText.MaxLabelLength);

                    string key;
                    if (string.IsNullOrEmpty(a.Anchor))
                    {
                        if (o.Anchors == null || o.Anchors.Count == 0)
                        {
                            problems.Add(o.Id + "." + a.Verb + ": 没有指定 anchor，且物件自身没有锚点");
                            continue;
                        }
                        key = o.Id + "/" + o.Anchors[0].Id;
                    }
                    else key = a.Anchor.Contains("/") ? a.Anchor : o.Id + "/" + a.Anchor;

                    if (!anchorKeys.Contains(key))
                        problems.Add(o.Id + "." + a.Verb + ": anchor 不存在: " + key);

                    if (a.Sets != null)
                    {
                        foreach (var kv in a.Sets)
                        {
                            if (o.States == null || !o.States.ContainsKey(kv.Key))
                                problems.Add(o.Id + "." + a.Verb + ": sets 的键没有在 states 里声明: " + kv.Key);
                            else if (!o.States[kv.Key].Contains(kv.Value))
                                problems.Add(o.Id + "." + a.Verb + ": sets." + kv.Key + " 的值不在允许范围内: " + kv.Value);
                        }
                    }
                }
            }

            var cameraIds = new HashSet<string>();
            int primaries = 0;
            var cameras = room.Cameras ?? new List<CameraDef>();
            if (cameras.Count > MaxCameras)
                problems.Add("cameras 最多 " + MaxCameras + " 台");
            foreach (var camera in cameras)
            {
                if (camera == null) { problems.Add("cameras 中存在空机位"); continue; }
                if (string.IsNullOrWhiteSpace(camera.Id)) { problems.Add("camera 缺少 id"); continue; }
                if (!cameraIds.Add(camera.Id)) problems.Add("camera id 重复: " + camera.Id);
                CheckText(problems, "camera " + camera.Id + ".id", camera.Id, UntrustedText.MaxIdLength);
                CheckText(problems, "camera " + camera.Id + ".label", camera.Label, UntrustedText.MaxLabelLength);
                if (camera.Primary == true) primaries++;
                foreach (var problem in ValidateCamera(camera)) problems.Add(problem);
            }
            if (primaries > 1) problems.Add("只能有一台 primary 机位");

            var primaryCamera = room.PrimaryCamera();
            if (primaryCamera != null && IsCloseupOrInsert(primaryCamera))
                problems.Add("camera " + primaryCamera.Id + ": primary 的 role 只能是 wide 或 medium");

            foreach (var cameraId in cameraIds)
            {
                if (zoneIds.Contains(cameraId)) problems.Add("camera id 与 zone id 冲突: " + cameraId);
                if (objects.ContainsKey(cameraId)) problems.Add("camera id 与 object id 冲突: " + cameraId);
            }

            CheckPerformances(problems, room, objects, anchorKeys, availableAssets);
            CheckCues(problems, room, objects, cameraIds);
            CheckAudio(problems, room, objects, availableAssets);

            if (room.Start != null && !string.IsNullOrEmpty(room.Start.Anchor) && !anchorKeys.Contains(room.Start.Anchor))
                problems.Add("start.anchor 不存在: " + room.Start.Anchor);
            if (room.Start != null && !string.IsNullOrEmpty(room.Start.Zone) && !zoneIds.Contains(room.Start.Zone))
                problems.Add("start.zone 不存在: " + room.Start.Zone);

            return problems;
        }

        /// <summary>Shape checks for one camera, without list-level rules (unique ids, one primary).</summary>
        public static List<string> ValidateCamera(CameraDef camera)
        {
            var problems = new List<string>();
            if (camera == null) { problems.Add("camera 为空"); return problems; }
            var prefix = "camera " + (camera.Id ?? "?") + ": ";

            bool hasPos = camera.Pos != null;
            bool hasLookAt = camera.LookAt != null;
            if (hasPos != hasLookAt)
                problems.Add(prefix + "pos 与 look_at 必须同时给出");
            else if (hasPos && (camera.Pos.Length != 3 || camera.LookAt.Length != 3))
                problems.Add(prefix + "pos 与 look_at 必须是 [x, y, z]");
            if (!hasPos && string.IsNullOrWhiteSpace(camera.Node))
                problems.Add(prefix + "必须有 pos/look_at 或 node");

            if (camera.FovDeg.HasValue)
            {
                double fov = camera.FovDeg.Value;
                if (double.IsNaN(fov) || double.IsInfinity(fov) || fov < MinFovDeg || fov > MaxFovDeg)
                    problems.Add(prefix + "fov_deg 必须在 [" + MinFovDeg + ", " + MaxFovDeg + "] 内");
            }

            if (!string.IsNullOrEmpty(camera.Role) && !Roles.Contains(camera.Role))
                problems.Add(prefix + "role 必须是 wide/medium/closeup/insert 之一");

            if (camera.ApproachAnchor != null)
            {
                if (camera.ApproachAnchor.Pos == null || camera.ApproachAnchor.Pos.Length != 3)
                    problems.Add(prefix + "approach_anchor.pos 必须是 [x, y, z]");
                ValidateFacing(camera.ApproachAnchor.Facing, prefix + "approach_anchor.facing", problems);
            }

            return problems;
        }

        /// <summary>
        /// Warnings that never block saving (R-PF-8). Errors use <see cref="Validate"/>; the editor shows these
        /// separately and asks the author to confirm before export.
        /// </summary>
        public static List<string> ValidateWarnings(RoomDefinition room)
        {
            var warnings = new List<string>();
            if (room == null || room.Cameras == null) return warnings;

            var targeted = new HashSet<string>(StringComparer.Ordinal);
            foreach (var cue in room.Cues ?? new List<CueDef>())
                if (cue != null && !string.IsNullOrEmpty(cue.Camera)) targeted.Add(cue.Camera);

            foreach (var camera in room.Cameras)
            {
                if (camera == null || string.IsNullOrEmpty(camera.Id) || !IsCloseupOrInsert(camera)) continue;
                if (!targeted.Contains(camera.Id))
                    warnings.Add("camera " + camera.Id + ": role " + camera.Role + " 没有任何 cue 触达");
            }

            return warnings;
        }

        // ---- performances and cues (R-PF-1~9) -------------------------------

        private static void CheckPerformances(List<string> problems, RoomDefinition room,
            Dictionary<string, ObjectDef> objects, HashSet<string> anchorKeys,
            IReadOnlyCollection<string> availableAssets)
        {
            if (room.Performances == null) return;

            var ids = new HashSet<string>(StringComparer.Ordinal);
            for (int index = 0; index < room.Performances.Count; index++)
            {
                var performance = room.Performances[index];
                if (performance == null)
                {
                    problems.Add("performances[" + index + "] 为空");
                    continue;
                }

                string prefix = "performance " + (performance.Id ?? "?") + ": ";
                if (string.IsNullOrWhiteSpace(performance.Id))
                    problems.Add(prefix + "id 不能为空");
                else
                {
                    if (!ids.Add(performance.Id)) problems.Add("performance id 重复: " + performance.Id);
                    CheckText(problems, prefix + "id", performance.Id, UntrustedText.MaxIdLength);
                }

                string verb = CheckMatch(problems, prefix, performance.Match, objects, anchorKeys);
                bool lookPerformance = IsLookVerb(verb);

                if (performance.Body == null)
                    problems.Add(prefix + "body 不能为空");
                else
                    CheckClip(problems, prefix + "body.clip", performance.Body.Clip, availableAssets);

                CheckExpression(problems, prefix, performance.Expression);
                CheckProps(problems, prefix, performance.Props, objects, lookPerformance, availableAssets);
                CheckMicro(problems, prefix, performance);
                CheckSounds(problems, prefix, performance, objects, availableAssets);
            }
        }

        private static string CheckMatch(List<string> problems, string prefix, PerformanceMatchDef match,
            Dictionary<string, ObjectDef> objects, HashSet<string> anchorKeys)
        {
            if (match == null || string.IsNullOrWhiteSpace(match.Verb))
            {
                problems.Add(prefix + "match.verb 不能为空");
                return null;
            }

            CheckText(problems, prefix + "match.verb", match.Verb, UntrustedText.MaxLabelLength);
            if (!string.IsNullOrEmpty(match.Object) && !objects.ContainsKey(match.Object))
                problems.Add(prefix + "match.object 不存在: " + match.Object);

            if (!string.IsNullOrEmpty(match.Anchor))
            {
                string key = match.Anchor.IndexOf('/') >= 0
                    ? match.Anchor
                    : (string.IsNullOrEmpty(match.Object) ? null : match.Object + "/" + match.Anchor);
                if (key == null)
                    problems.Add(prefix + "match.anchor 必须写成 objectId/anchorId，或与 match.object 同时给出");
                else if (!anchorKeys.Contains(key))
                    problems.Add(prefix + "match.anchor 不存在: " + key);
            }

            return match.Verb;
        }

        private static void CheckProps(List<string> problems, string prefix, List<PropClipDef> props,
            Dictionary<string, ObjectDef> objects, bool lookPerformance, IReadOnlyCollection<string> availableAssets)
        {
            if (props == null) return;
            for (int index = 0; index < props.Count; index++)
            {
                var prop = props[index];
                string path = prefix + "props[" + index + "]";
                if (prop == null) { problems.Add(path + " 为空"); continue; }

                if (string.IsNullOrEmpty(prop.Object))
                    problems.Add(path + ".object 不能为空");
                else if (IsReservedSubject(prop.Object))
                {
                    // R-PF-9: only look / approach_camera performances may reference the observer or the camera.
                    if (!lookPerformance)
                        problems.Add(path + ".object 引用了 " + prop.Object + "，只有 look/approach_camera 表演可以");
                }
                else if (!objects.ContainsKey(prop.Object))
                    problems.Add(path + ".object 不存在: " + prop.Object);

                CheckClip(problems, path + ".clip", prop.Clip, availableAssets);

                double start = prop.Start ?? 0.0;
                double end = prop.End ?? 1.0;
                if (!IsUnit(start)) problems.Add(path + ".start 必须在 [0, 1]");
                if (!IsUnit(end)) problems.Add(path + ".end 必须在 [0, 1]");
                if (IsUnit(start) && IsUnit(end) && start >= end)
                    problems.Add(path + " 的 start 必须小于 end");
            }
        }

        private static void CheckExpression(List<string> problems, string prefix, PerformanceExpressionDef expression)
        {
            if (expression == null) return;
            string path = prefix + "expression";
            if (string.IsNullOrWhiteSpace(expression.Name))
                problems.Add(path + ".name 不能为空");
            else
            {
                if (expression.Name.Length > 64)
                    problems.Add(path + ".name 最多 64 个字符");
                if (FacialExpressions.IsReservedChannel(expression.Name))
                    problems.Add(path + ".name 不能绑定播放器程序化通道: " + expression.Name);
            }
            if (expression.Weight.HasValue && !IsUnit(expression.Weight.Value))
                problems.Add(path + ".weight 必须在 [0, 1]");
        }

        private static void CheckMicro(List<string> problems, string prefix, PerformanceDef performance)
        {
            var micro = performance.Micro;
            if (micro == null) return;
            for (int index = 0; index < micro.Count; index++)
            {
                var action = micro[index];
                string path = prefix + "micro[" + index + "]";
                if (action == null) { problems.Add(path + " 为空"); continue; }
                if (string.IsNullOrWhiteSpace(action.Clip))
                    problems.Add(path + ".clip 不能为空");
                else if (!IsSafeClip(action.Clip))
                    problems.Add(path + ".clip 必须是包内相对路径: " + action.Clip);
                if (string.IsNullOrEmpty(action.At) || !MicroPhases.Contains(action.At))
                    problems.Add(path + ".at 只能是 early/mid/late");
            }
        }

        private static void CheckSounds(List<string> problems, string prefix, PerformanceDef performance,
            Dictionary<string, ObjectDef> objects, IReadOnlyCollection<string> availableAssets)
        {
            var sounds = performance.Sounds;
            if (sounds == null) return;
            for (int index = 0; index < sounds.Count; index++)
            {
                var sound = sounds[index];
                string path = prefix + "sounds[" + index + "]";
                if (sound == null) { problems.Add(path + " 为空"); continue; }

                if (string.IsNullOrEmpty(sound.On))
                    problems.Add(path + ".on 不能为空");
                else
                    CheckSoundTrigger(problems, path, sound.On, performance, objects);

                if (string.IsNullOrWhiteSpace(sound.Clip))
                    problems.Add(path + ".clip 不能为空");
                else if (!ScenePaths.IsSafeAudio(sound.Clip))
                    problems.Add(path + ".clip 必须是包内 .ogg/.wav: " + sound.Clip);
                else if (availableAssets != null && !ContainsAsset(availableAssets, sound.Clip))
                    problems.Add(path + ".clip 不在包内: " + sound.Clip);

                if (sound.Volume.HasValue && !IsUnit(sound.Volume.Value))
                    problems.Add(path + ".volume 必须在 [0, 1]");
            }
        }

        private static void CheckSoundTrigger(List<string> problems, string path, string on,
            PerformanceDef performance, Dictionary<string, ObjectDef> objects)
        {
            if (on == "start" || on == "end" || on == "gaze") return;

            if (on.StartsWith("micro:", StringComparison.Ordinal))
            {
                string clip = on.Substring("micro:".Length);
                bool found = false;
                foreach (var action in performance.Micro ?? new List<MicroActionDef>())
                    if (action != null && string.Equals(action.Clip, clip, StringComparison.Ordinal)) { found = true; break; }
                if (!found) problems.Add(path + ".on 引用的微动作不存在: " + clip);
                return;
            }

            if (on.StartsWith("state:", StringComparison.Ordinal))
            {
                string objectId = on.Substring("state:".Length);
                if (!objects.ContainsKey(objectId))
                    problems.Add(path + ".on 引用的物件不存在: " + objectId);
                return;
            }

            problems.Add(path + ".on 必须是 start/end/gaze/micro:<id>/state:<objectId>");
        }

        /// <summary>
        /// Room audio declarations (audio.md section 2, R-AUD-1/2): ids are unique across ambient and
        /// effects, files live under assets/audio/ and are .ogg or .wav, volumes stay in [0, 1], and
        /// every effect binds to an existing object verb. Files are only checked when the caller
        /// supplies the package asset list.
        /// </summary>
        private static void CheckAudio(List<string> problems, RoomDefinition room,
            Dictionary<string, ObjectDef> objects, IReadOnlyCollection<string> availableAssets)
        {
            var audio = room.Audio;
            if (audio == null) return;

            var ids = new HashSet<string>(StringComparer.Ordinal);
            var ambient = audio.Ambient ?? new List<AmbientAudioDef>();
            if (ambient.Count > MaxAmbientAudio)
                problems.Add("audio.ambient 最多 " + MaxAmbientAudio + " 条");

            for (int index = 0; index < ambient.Count; index++)
            {
                var track = ambient[index];
                string path = "audio.ambient[" + index + "]";
                if (track == null) { problems.Add(path + " 为空"); continue; }

                CheckAudioId(problems, ids, path, track.Id);
                CheckAudioFile(problems, path + ".file", track.File, availableAssets);
                if (track.Volume.HasValue && !IsUnit(track.Volume.Value))
                    problems.Add(path + ".volume 必须在 [0, 1]");
                if (track.FadeMs.HasValue && (track.FadeMs.Value < 0 || track.FadeMs.Value > MaxAudioFadeMs))
                    problems.Add(path + ".fade_ms 必须在 [0, " + MaxAudioFadeMs + "]");
            }

            var effects = audio.Effects ?? new List<EffectAudioDef>();
            if (effects.Count > MaxEffectAudio)
                problems.Add("audio.effects 最多 " + MaxEffectAudio + " 条");

            var bindings = new HashSet<string>(StringComparer.Ordinal);
            for (int index = 0; index < effects.Count; index++)
            {
                var effect = effects[index];
                string path = "audio.effects[" + index + "]";
                if (effect == null) { problems.Add(path + " 为空"); continue; }

                CheckAudioId(problems, ids, path, effect.Id);
                CheckAudioFile(problems, path + ".file", effect.File, availableAssets);
                if (effect.Volume.HasValue && !IsUnit(effect.Volume.Value))
                    problems.Add(path + ".volume 必须在 [0, 1]");

                string when = string.IsNullOrEmpty(effect.When) ? AudioWhen.Start : effect.When;
                if (Array.IndexOf(AudioWhen.All, when) < 0)
                    problems.Add(path + ".when 只能是 start/finish");

                if (effect.On == null || string.IsNullOrWhiteSpace(effect.On.Object)
                    || string.IsNullOrWhiteSpace(effect.On.Verb))
                {
                    problems.Add(path + ".on 必须同时给出 object 和 verb");
                    continue;
                }

                ObjectDef target;
                if (!objects.TryGetValue(effect.On.Object, out target))
                {
                    problems.Add(path + ".on.object 不存在: " + effect.On.Object);
                    continue;
                }
                if (!HasAffordance(target, effect.On.Verb))
                    problems.Add(path + ".on.verb 在物件上不存在: " + effect.On.Object + "." + effect.On.Verb);

                string binding = effect.On.Object + "\n" + effect.On.Verb + "\n" + when;
                if (!bindings.Add(binding))
                    problems.Add(path + ": 同一 object/verb/when 只能有一条音效: "
                        + effect.On.Object + "." + effect.On.Verb + " " + when);
            }
        }

        private static void CheckAudioId(List<string> problems, HashSet<string> ids, string path, string id)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                problems.Add(path + ".id 不能为空");
                return;
            }
            if (!ids.Add(id)) problems.Add("audio id 重复: " + id);
            CheckText(problems, path + ".id", id, UntrustedText.MaxIdLength);
        }

        private static void CheckAudioFile(List<string> problems, string field, string file,
            IReadOnlyCollection<string> availableAssets)
        {
            if (string.IsNullOrWhiteSpace(file))
            {
                problems.Add(field + " 不能为空");
                return;
            }
            if (!file.StartsWith(AudioFolder, StringComparison.Ordinal) || !ScenePaths.IsSafeAudio(file))
            {
                problems.Add(field + " 必须是 " + AudioFolder + " 下的 .ogg 或 .wav: " + file);
                return;
            }
            CheckText(problems, field, file, ScenePaths.MaxLength);
            if (availableAssets != null && !ContainsAsset(availableAssets, file))
                problems.Add(field + " 不在包内: " + file);
        }

        private static bool HasAffordance(ObjectDef obj, string verb)
        {
            if (obj.Affordances == null) return false;
            foreach (var affordance in obj.Affordances)
                if (affordance != null && string.Equals(affordance.Verb, verb, StringComparison.Ordinal)) return true;
            return false;
        }

        private static void CheckCues(List<string> problems, RoomDefinition room,
            Dictionary<string, ObjectDef> objects, HashSet<string> cameraIds)
        {
            if (room.Cues == null) return;

            var ids = new HashSet<string>(StringComparer.Ordinal);
            for (int index = 0; index < room.Cues.Count; index++)
            {
                var cue = room.Cues[index];
                if (cue == null) { problems.Add("cues[" + index + "] 为空"); continue; }

                string prefix = "cue " + (cue.Id ?? "?") + ": ";
                if (string.IsNullOrWhiteSpace(cue.Id))
                    problems.Add(prefix + "id 不能为空");
                else
                {
                    if (!ids.Add(cue.Id)) problems.Add("cue id 重复: " + cue.Id);
                    CheckText(problems, prefix + "id", cue.Id, UntrustedText.MaxIdLength);
                }

                if (string.IsNullOrEmpty(cue.On) || !CueEventNames.Contains(cue.On))
                    problems.Add(prefix + "on 必须是 segment_started/segment_finished/gaze_changed/state_changed");
                else if (!HasTrigger(problems, prefix, cue, objects))
                    problems.Add(prefix + "缺少 " + cue.On + " 所需的触发字段");

                if (string.IsNullOrWhiteSpace(cue.Camera))
                    problems.Add(prefix + "camera 不能为空");
                else if (!cameraIds.Contains(cue.Camera))
                    problems.Add(prefix + "camera 不存在: " + cue.Camera);

                if (cue.HoldS.HasValue && (!IsFinite(cue.HoldS.Value) || cue.HoldS.Value <= 0))
                    problems.Add(prefix + "hold_s 必须是大于 0 的有限数");
                if (cue.MinDwellS.HasValue
                    && (!IsFinite(cue.MinDwellS.Value) || cue.MinDwellS.Value < MinDwellS))
                    problems.Add(prefix + "min_dwell_s 不能小于 " + MinDwellS + " 秒");
            }
        }

        /// <summary>Checks that the field required by the cue event is present and resolvable.</summary>
        private static bool HasTrigger(List<string> problems, string prefix, CueDef cue,
            Dictionary<string, ObjectDef> objects)
        {
            switch (cue.On)
            {
                case CueEvents.SegmentStarted:
                case CueEvents.SegmentFinished:
                    if (string.IsNullOrWhiteSpace(cue.Segment)) return false;
                    if (cue.Segment.IndexOf(':') <= 0 || cue.Segment.IndexOf(':') == cue.Segment.Length - 1)
                        problems.Add(prefix + "segment 必须写成 type:detail，例如 use:draw");
                    return true;

                case CueEvents.GazeChanged:
                    if (string.IsNullOrWhiteSpace(cue.Gaze)) return false;
                    if (cue.Gaze == ObserverToken || cue.Gaze == CameraToken || cue.Gaze == AwayToken) return true;
                    if (!objects.ContainsKey(cue.Gaze))
                        problems.Add(prefix + "gaze 引用的物件不存在: " + cue.Gaze);
                    return true;

                case CueEvents.StateChanged:
                    if (string.IsNullOrWhiteSpace(cue.State)) return false;
                    CheckStateTrigger(problems, prefix, cue.State, objects);
                    return true;
            }
            return false;
        }

        private static void CheckStateTrigger(List<string> problems, string prefix, string state,
            Dictionary<string, ObjectDef> objects)
        {
            int colon = state.IndexOf(':');
            int equals = colon < 0 ? -1 : state.IndexOf('=', colon + 1);
            if (colon <= 0 || equals <= colon + 1 || equals == state.Length - 1)
            {
                problems.Add(prefix + "state 必须写成 objectId:key=value");
                return;
            }

            string objectId = state.Substring(0, colon);
            string key = state.Substring(colon + 1, equals - colon - 1);
            string value = state.Substring(equals + 1);

            ObjectDef obj;
            if (!objects.TryGetValue(objectId, out obj))
            {
                problems.Add(prefix + "state 引用的物件不存在: " + objectId);
                return;
            }
            if (obj.States == null || !obj.States.ContainsKey(key))
            {
                problems.Add(prefix + "state 引用的状态键未声明: " + key);
                return;
            }
            if (!obj.States[key].Contains(value))
                problems.Add(prefix + "state 的值不在允许范围内: " + value);
        }

        private static void CheckClip(List<string> problems, string field, string clip,
            IReadOnlyCollection<string> availableAssets)
        {
            if (string.IsNullOrWhiteSpace(clip))
                problems.Add(field + " 不能为空");
            else if (!IsSafeClip(clip))
                problems.Add(field + " 必须是包内相对路径: " + clip);
            else if (availableAssets != null && !ContainsAsset(availableAssets, clip))
                problems.Add(field + " 不在包内: " + clip);
        }

        private static bool IsSafeClip(string clip)
        {
            return ScenePaths.IsSafeClip(clip) && UntrustedText.Problem("clip", clip, ScenePaths.MaxLength) == null;
        }

        private static bool IsReservedSubject(string value)
        {
            return value == ObserverToken || value == CameraToken;
        }

        private static bool IsLookVerb(string verb)
        {
            return verb == "look" || verb == "approach_camera";
        }

        private static bool IsCloseupOrInsert(CameraDef camera)
        {
            return camera.Role == CameraRoles.Closeup || camera.Role == CameraRoles.Insert;
        }

        private static bool ContainsAsset(IReadOnlyCollection<string> assets, string path)
        {
            foreach (var asset in assets)
                if (string.Equals(asset, path, StringComparison.Ordinal)) return true;
            return false;
        }

        private static bool IsFinite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }

        private static bool IsUnit(double value)
        {
            return IsFinite(value) && value >= 0 && value <= 1;
        }

        private static void CheckText(List<string> problems, string field, string value, int maxLength)
        {
            string problem = UntrustedText.Problem(field, value, maxLength);
            if (problem != null) problems.Add(problem);
        }

        private static void CheckTextList(List<string> problems, string field, List<string> values)
        {
            if (values == null) return;
            for (int i = 0; i < values.Count; i++)
                CheckText(problems, field + "[" + i + "]", values[i], UntrustedText.MaxLabelLength);
        }

        private static void CheckStates(List<string> problems, string field,
            Dictionary<string, List<string>> declared, Dictionary<string, string> initial)
        {
            if (declared != null)
            {
                foreach (var kv in declared)
                {
                    CheckText(problems, field + ".states key", kv.Key, UntrustedText.MaxLabelLength);
                    CheckTextList(problems, field + ".states." + kv.Key, kv.Value);
                }
            }
            if (initial != null)
            {
                foreach (var kv in initial)
                {
                    CheckText(problems, field + ".state key", kv.Key, UntrustedText.MaxLabelLength);
                    CheckText(problems, field + ".state." + kv.Key, kv.Value, UntrustedText.MaxLabelLength);
                }
            }
        }

        private static void ValidateFacing(FacingDef facing, string path, List<string> problems)
        {
            if (facing == null) return;
            bool hasObject = !string.IsNullOrWhiteSpace(facing.Object);
            bool hasYaw = facing.Yaw.HasValue;
            if (hasObject == hasYaw)
            {
                problems.Add(path + " 必须且只能给出 object 或 yaw");
                return;
            }
            if (hasYaw)
            {
                double yaw = facing.Yaw.Value;
                if (double.IsNaN(yaw) || double.IsInfinity(yaw) || yaw < 0 || yaw >= 360)
                    problems.Add(path + ".yaw 必须在 [0, 360) 内");
            }
        }
    }
}
