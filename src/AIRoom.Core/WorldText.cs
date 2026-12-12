using System;
using System.Collections.Generic;
using System.Globalization;

namespace AIRoom.Core
{
    /// <summary>
    /// Agent-facing text produced by the World: life-log entries and plan rejection details.
    /// The room's own labels and the Agent's own notes are passed through unchanged.
    /// Kept in Core (not Host) so every engine produces the same words.
    /// </summary>
    public sealed class WorldText
    {
        public const string DefaultLocale = "zh";

        private static readonly Dictionary<string, string> Zh = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "log.observer_arrived", "观察者来了" },
            { "log.observer_left", "观察者离开了" },
            { "log.use_done", "完成 {0} · {1}（约{2}分钟）" },
            { "log.sip", "喝完了杯里的水" },
            { "log.idle_done", "在{0}{1}了约{2}分钟" },
            { "log.walked_to", "走到了{0}" },
            { "log.looked_observer", "看向了观察者" },
            { "log.mood", "心情：{0}" },
            { "log.said", "说：{0}" },
            { "log.approach", "走近镜头，注视了{0}秒" },
            { "log.interrupted", "中断了{0}" },
            { "log.approach_cancelled", "观察者不在，取消了走近镜头" },
            { "posture.sitting", "坐" },
            { "posture.lying", "躺" },
            { "posture.leaning", "靠" },
            { "posture.standing", "站" },
            { "plan.steps_empty", "steps 不能为空" },
            { "plan.too_many_steps", "一份计划最多 {0} 步" },
            { "plan.queue_full", "队列最多 {0} 步，现在已有 {1}" },
            { "plan.step_null", "步骤不能为空" },
            { "plan.type_required", "type 不能为空" },
            { "plan.unknown_type", "未知的 type: {0}" },
            { "plan.go_to_target", "go_to 需要 target" },
            { "plan.no_approach_point", "主镜头没有走近点" },
            { "plan.no_camera", "房间没有镜头" },
            { "plan.target_not_found", "找不到目标: {0}" },
            { "plan.use_object", "use 需要 object" },
            { "plan.use_verb", "use 需要 verb" },
            { "plan.object_not_found", "找不到物件: {0}" },
            { "plan.verb_not_supported", "{0} 不支持 {1}" },
            { "plan.duration_range", "duration_min 必须在 [{0}, {1}] 内" },
            { "plan.posture_invalid", "posture 必须是 sit/lie/lean/stand 之一" },
            { "plan.at_required", "{0} 需要 at" },
            { "plan.look_target", "look 需要 target" },
            { "plan.observer_hidden", "纯旁观模式下看不到观察者" },
            { "plan.camera_hidden", "纯旁观模式下看不到镜头" },
            { "plan.observer_absent", "观察者不在场" },
            { "plan.hold_range", "hold_s 必须在 [{0}, {1}] 内" },
            { "plan.emote_emotion", "emote 需要 emotion" },
            { "plan.emotion_too_long", "emotion 最多 {0} 个字符" },
            { "plan.intensity_range", "intensity 必须在 [0, 1] 内" },
            { "plan.say_text", "say 需要 text" },
            { "plan.text_too_long", "text 最多 {0} 个字符" },
            { "plan.approach_hidden", "纯旁观模式下不能走近镜头" },
            { "plan.approach_cooldown", "走近镜头还在冷却中" },
            { "plan.approach_pending", "已经有一个走近镜头的计划" },
            { "plan.approach_duplicate", "同一份计划里只能有一个走近镜头" },
            { "plan.stale_revision", "房间已经变化（当前 revision {0}），请重新 observe" },
            { "plan.plan_id_invalid", "plan_id 最多 64 个字符，且不能包含换行或控制字符" },
        };

        private static readonly Dictionary<string, string> En = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "log.observer_arrived", "Someone came to watch" },
            { "log.observer_left", "The observer left" },
            { "log.use_done", "Finished {0} · {1} (about {2} min)" },
            { "log.sip", "Drank the remaining water" },
            { "log.idle_done", "Stayed {1} at {0} for about {2} min" },
            { "log.walked_to", "Walked to {0}" },
            { "log.looked_observer", "Looked at the observer" },
            { "log.mood", "Mood: {0}" },
            { "log.said", "Said: {0}" },
            { "log.approach", "Walked up to the camera and looked for {0} s" },
            { "log.interrupted", "Interrupted {0}" },
            { "log.approach_cancelled", "The observer was gone, so the walk to the camera was cancelled" },
            { "posture.sitting", "sitting" },
            { "posture.lying", "lying" },
            { "posture.leaning", "leaning" },
            { "posture.standing", "standing" },
            { "plan.steps_empty", "steps must not be empty" },
            { "plan.too_many_steps", "a plan may contain at most {0} steps" },
            { "plan.queue_full", "the queue holds at most {0} steps and already has {1}" },
            { "plan.step_null", "a step must not be empty" },
            { "plan.type_required", "type is required" },
            { "plan.unknown_type", "unknown type: {0}" },
            { "plan.go_to_target", "go_to needs target" },
            { "plan.no_approach_point", "the main camera has no approach point" },
            { "plan.no_camera", "the room has no camera" },
            { "plan.target_not_found", "target not found: {0}" },
            { "plan.use_object", "use needs object" },
            { "plan.use_verb", "use needs verb" },
            { "plan.object_not_found", "object not found: {0}" },
            { "plan.verb_not_supported", "{0} does not support {1}" },
            { "plan.duration_range", "duration_min must be in [{0}, {1}]" },
            { "plan.posture_invalid", "posture must be one of sit/lie/lean/stand" },
            { "plan.at_required", "{0} needs at" },
            { "plan.look_target", "look needs target" },
            { "plan.observer_hidden", "the observer is not visible in bystander mode" },
            { "plan.camera_hidden", "the camera is not visible in bystander mode" },
            { "plan.observer_absent", "the observer is not present" },
            { "plan.hold_range", "hold_s must be in [{0}, {1}]" },
            { "plan.emote_emotion", "emote needs emotion" },
            { "plan.emotion_too_long", "emotion is at most {0} characters" },
            { "plan.intensity_range", "intensity must be in [0, 1]" },
            { "plan.say_text", "say needs text" },
            { "plan.text_too_long", "text is at most {0} characters" },
            { "plan.approach_hidden", "approach_camera is not available in bystander mode" },
            { "plan.approach_cooldown", "approach_camera is cooling down" },
            { "plan.approach_pending", "an approach_camera plan already exists" },
            { "plan.approach_duplicate", "a plan may contain only one approach_camera step" },
            { "plan.stale_revision", "the room changed (current revision {0}); observe again" },
            { "plan.plan_id_invalid", "plan_id is at most 64 characters and must not contain newlines or control characters" },
        };

        private static readonly Dictionary<string, string> Ja = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "log.observer_arrived", "観察者が来た" },
            { "log.observer_left", "観察者が離れた" },
            { "log.use_done", "{0}・{1}（約{2}分）を終えた" },
            { "log.sip", "カップの水を飲み干した" },
            { "log.idle_done", "{0}で{1}まま約{2}分過ごした" },
            { "log.walked_to", "{0}へ歩いた" },
            { "log.looked_observer", "観察者の方を見た" },
            { "log.mood", "気分：{0}" },
            { "log.said", "言った：{0}" },
            { "log.approach", "カメラに近づき、{0}秒見つめた" },
            { "log.interrupted", "{0}を中断した" },
            { "log.approach_cancelled", "観察者がいないため、カメラへの接近を取り消した" },
            { "posture.sitting", "座った" },
            { "posture.lying", "横になった" },
            { "posture.leaning", "もたれた" },
            { "posture.standing", "立った" },
            { "plan.steps_empty", "steps を空にすることはできません" },
            { "plan.too_many_steps", "1つの計画は最大{0}ステップです" },
            { "plan.queue_full", "キューは最大{0}ステップです（現在{1}）" },
            { "plan.step_null", "ステップを空にすることはできません" },
            { "plan.type_required", "type は必須です" },
            { "plan.unknown_type", "不明な type：{0}" },
            { "plan.go_to_target", "go_to には target が必要です" },
            { "plan.no_approach_point", "メインカメラには接近ポイントがありません" },
            { "plan.no_camera", "部屋にはカメラがありません" },
            { "plan.target_not_found", "対象が見つかりません：{0}" },
            { "plan.use_object", "use には object が必要です" },
            { "plan.use_verb", "use には verb が必要です" },
            { "plan.object_not_found", "オブジェクトが見つかりません：{0}" },
            { "plan.verb_not_supported", "{0} は {1} に対応していません" },
            { "plan.duration_range", "duration_min は [{0}, {1}] の範囲で指定してください" },
            { "plan.posture_invalid", "posture は sit/lie/lean/stand のいずれかです" },
            { "plan.at_required", "{0} には at が必要です" },
            { "plan.look_target", "look には target が必要です" },
            { "plan.observer_hidden", "バイスタンダーモードでは観察者を見ることができません" },
            { "plan.camera_hidden", "バイスタンダーモードではカメラを見ることができません" },
            { "plan.observer_absent", "観察者がいません" },
            { "plan.hold_range", "hold_s は [{0}, {1}] の範囲で指定してください" },
            { "plan.emote_emotion", "emote には emotion が必要です" },
            { "plan.emotion_too_long", "emotion は最大{0}文字です" },
            { "plan.intensity_range", "intensity は [0, 1] の範囲で指定してください" },
            { "plan.say_text", "say には text が必要です" },
            { "plan.text_too_long", "text は最大{0}文字です" },
            { "plan.approach_hidden", "バイスタンダーモードではカメラに近づけません" },
            { "plan.approach_cooldown", "カメラへの接近はクールダウン中です" },
            { "plan.approach_pending", "カメラへの接近計画がすでにあります" },
            { "plan.approach_duplicate", "1つの計画に approach_camera は1つだけです" },
            { "plan.stale_revision", "部屋が変化しました（現在の revision は {0}）。もう一度 observe してください" },
            { "plan.plan_id_invalid", "plan_id は最大64文字で、改行や制御文字を含めることはできません" },
        };

        private readonly Dictionary<string, string> _strings;

        private WorldText(Dictionary<string, string> strings)
        {
            _strings = strings;
        }

        public string Locale { get; private set; }

        public static string NormalizeLocale(string locale)
        {
            if (string.IsNullOrWhiteSpace(locale)) return DefaultLocale;
            string value = locale.Trim().ToLowerInvariant().Replace('_', '-');
            if (value == "zh" || value.StartsWith("zh-", StringComparison.Ordinal)) return "zh";
            if (value == "en" || value.StartsWith("en-", StringComparison.Ordinal)) return "en";
            if (value == "ja" || value.StartsWith("ja-", StringComparison.Ordinal)) return "ja";
            return DefaultLocale;
        }

        public static WorldText Create(string locale)
        {
            string normalized = NormalizeLocale(locale);
            Dictionary<string, string> table;
            switch (normalized)
            {
                case "en": table = En; break;
                case "ja": table = Ja; break;
                default: table = Zh; break;
            }
            return new WorldText(table) { Locale = normalized };
        }

        private string Get(string key)
        {
            string value;
            if (_strings.TryGetValue(key, out value)) return value;
            if (Zh.TryGetValue(key, out value)) return value;
            return key;
        }

        private string Format(string key, params object[] args)
        {
            return string.Format(CultureInfo.InvariantCulture, Get(key), args);
        }

        public string ObserverArrived { get { return Get("log.observer_arrived"); } }
        public string ObserverLeft { get { return Get("log.observer_left"); } }
        public string LookedAtObserver { get { return Get("log.looked_observer"); } }
        public string ApproachCancelled { get { return Get("log.approach_cancelled"); } }

        public string UseCompleted(string verb, string label, string minutes) { return Format("log.use_done", verb, label, minutes); }
        public string DrankWater { get { return Get("log.sip"); } }
        public string IdleCompleted(string label, string posture, string minutes) { return Format("log.idle_done", label, posture, minutes); }
        public string WalkedTo(string label) { return Format("log.walked_to", label); }
        public string Mood(string emotion) { return Format("log.mood", emotion); }
        public string Said(string text) { return Format("log.said", text); }
        public string Approached(string seconds) { return Format("log.approach", seconds); }
        public string Interrupted(string verb) { return Format("log.interrupted", verb); }
        public string PostureWord(string posture)
        {
            switch (posture)
            {
                case "sitting": return Get("posture.sitting");
                case "lying": return Get("posture.lying");
                case "leaning": return Get("posture.leaning");
                default: return Get("posture.standing");
            }
        }

        public string StepsEmpty { get { return Get("plan.steps_empty"); } }
        public string StepNull { get { return Get("plan.step_null"); } }
        public string TypeRequired { get { return Get("plan.type_required"); } }
        public string GoToTarget { get { return Get("plan.go_to_target"); } }
        public string NoApproachPoint { get { return Get("plan.no_approach_point"); } }
        public string NoCamera { get { return Get("plan.no_camera"); } }
        public string UseObject { get { return Get("plan.use_object"); } }
        public string UseVerb { get { return Get("plan.use_verb"); } }
        public string PostureInvalid { get { return Get("plan.posture_invalid"); } }
        public string LookTarget { get { return Get("plan.look_target"); } }
        public string ObserverHidden { get { return Get("plan.observer_hidden"); } }
        public string CameraHidden { get { return Get("plan.camera_hidden"); } }
        public string ObserverAbsent { get { return Get("plan.observer_absent"); } }
        public string EmoteEmotion { get { return Get("plan.emote_emotion"); } }
        public string IntensityRange { get { return Get("plan.intensity_range"); } }
        public string SayText { get { return Get("plan.say_text"); } }
        public string ApproachHidden { get { return Get("plan.approach_hidden"); } }
        public string ApproachCooldown { get { return Get("plan.approach_cooldown"); } }
        public string ApproachPending { get { return Get("plan.approach_pending"); } }
        public string ApproachDuplicate { get { return Get("plan.approach_duplicate"); } }
        public string PlanIdInvalid { get { return Get("plan.plan_id_invalid"); } }

        public string TooManySteps(int max) { return Format("plan.too_many_steps", max); }
        public string QueueFull(int max, int current) { return Format("plan.queue_full", max, current); }
        public string UnknownType(string type) { return Format("plan.unknown_type", type); }
        public string TargetNotFound(string target) { return Format("plan.target_not_found", target); }
        public string ObjectNotFound(string id) { return Format("plan.object_not_found", id); }
        public string VerbNotSupported(string id, string verb) { return Format("plan.verb_not_supported", id, verb); }
        public string DurationRange(string min, string max) { return Format("plan.duration_range", min, max); }
        public string AtRequired(string posture) { return Format("plan.at_required", posture); }
        public string HoldRange(string min, string max) { return Format("plan.hold_range", min, max); }
        public string EmotionTooLong(int max) { return Format("plan.emotion_too_long", max); }
        public string TextTooLong(int max) { return Format("plan.text_too_long", max); }
        public string StaleRevision(long revision) { return Format("plan.stale_revision", revision); }
    }
}
