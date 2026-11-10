using System;
using System.Collections.Generic;
using System.Linq;
using AIRoom.Core;
using AIRoom.Presentation;

namespace AIRoom.Tests
{
    /// <summary>
    /// Executable form of the director half of docs/spec/performance-layer.md (PF-01/03/04/05/07).
    /// The presenter never touches Core state; these tests drive it with
    /// plain segments, gaze strings and an explicit clock.
    /// </summary>
    public sealed class PresentationTests
    {
        private static readonly DateTime T0 = Fx.T0;

        // ---------------------------------------------------------------- fixtures

        /// <summary>The sample room plus three extra cameras: one closeup, one insert, one secondary wide.</summary>
        private static RoomDefinition Room()
        {
            var room = Fx.Room();
            room.Cameras.Add(Camera("cam_face", CameraRoles.Closeup, 35));
            room.Cameras.Add(Camera("cam_insert", CameraRoles.Insert, 45));
            room.Cameras.Add(Camera("cam_wide2", CameraRoles.Wide, 70));
            room.Cues = new List<CueDef>();
            return room;
        }

        private static CameraDef Camera(string id, string role, double fov)
        {
            return new CameraDef
            {
                Id = id,
                Label = id,
                Role = role,
                Pos = new[] { 0.5f, 1.25f, -0.9f },
                LookAt = new[] { 0.5f, 1.0f, 0.9f },
                FovDeg = fov
            };
        }

        private static CueDef GazeCue(string id, string gaze, string camera, int priority,
            double? holdS = 5, double? minDwellS = null)
        {
            return new CueDef
            {
                Id = id,
                On = CueEvents.GazeChanged,
                Gaze = gaze,
                Camera = camera,
                Priority = priority,
                HoldS = holdS,
                MinDwellS = minDwellS
            };
        }

        private static Segment UseSegment(string verb = "draw")
        {
            return new Segment
            {
                Kind = SegKinds.Use,
                StepType = StepTypes.Use,
                Verb = verb,
                ObjectId = "desk_pc",
                Label = "电脑",
                Seconds = 600,
                Interruptible = true,
                HasPose = true,
                ToAnchorKey = "desk_chair/seat"
            };
        }

        private static Segment IdleSegment(string at = "desk_chair")
        {
            return new Segment
            {
                Kind = SegKinds.Idle,
                StepType = StepTypes.Idle,
                Verb = "idle",
                ObjectId = at,
                Label = at,
                Seconds = 600,
                Interruptible = true,
                HasPose = true,
                ToAnchorKey = at + "/seat",
                ToPosture = "sitting"
            };
        }

        private static Segment EmoteSegment(string emotion)
        {
            return new Segment
            {
                Kind = SegKinds.Emote,
                StepType = StepTypes.Emote,
                Verb = "emote",
                Emotion = emotion,
                Seconds = 0,
                Interruptible = true
            };
        }

        private static Segment TravelSegment(string stepType, string objectId)
        {
            return new Segment
            {
                Kind = SegKinds.Travel,
                StepType = stepType,
                Verb = StepTypes.GoTo,
                ObjectId = objectId,
                Label = objectId,
                Seconds = 3,
                Silent = true
            };
        }

        // ---------------------------------------------------------------- PF-01

        [Spec("PF-01", "micro-action selection is deterministic for the same segment start and performance id")]
        public void MicroSelectionIsDeterministic()
        {
            var room = PerformanceRoom();
            var selector = new PerformanceSelector(room);
            var performance = selector.Select("use", "desk_pc", "desk_chair/seat");
            Assert.NotNull(performance);
            Assert.Equal("p_object_anchor", performance.Id);

            // Specificity and declaration order are part of the same selector.
            Assert.Equal("p_object", selector.Select("use", "desk_pc", null).Id,
                "verb+object beats verb+anchor and verb");
            Assert.Equal("p_anchor", selector.Select("use", null, "desk_chair/seat").Id,
                "verb+anchor beats verb");
            Assert.Equal("p_verb", selector.Select("use", "sofa_01", "sofa_01/seat").Id,
                "equal matches keep declaration order");
            Assert.Null(selector.Select("look", "desk_pc", null));

            var first = selector.SelectMicro(performance, MicroActionPhases.Early, T0);
            Assert.NotNull(first);
            Assert.Equal(MicroActionPhases.Early, first.At);

            // A second selector is what a restart looks like: no state survives, the result must not change.
            var restarted = new PerformanceSelector(room);
            var again = restarted.SelectMicro(performance, MicroActionPhases.Early, T0);
            Assert.Equal(first.Clip, again.Clip, "a restart must pick the same micro-action");

            for (int i = 0; i < 200; i++)
                Assert.Equal(first.Clip,
                    selector.SelectMicro(performance, MicroActionPhases.Early, T0).Clip,
                    "repeating the same inputs must repeat the choice");

            // The phase restricts the candidate set; the hash only orders the candidates within it.
            Assert.Equal("anim/micro_late", selector.SelectMicro(performance, 0.9, T0).Clip);
            Assert.Null(selector.SelectMicro(performance, MicroActionPhases.Mid, T0));

            var seen = new HashSet<string>();
            for (int i = 0; i < 200; i++)
                seen.Add(selector.SelectMicro(performance, MicroActionPhases.Early,
                    T0.AddTicks(i * TimeSpan.TicksPerSecond)).Clip);
            Assert.True(seen.Count >= 2, "different segment starts must vary the choice across phases");

            Assert.Equal(MicroActionPhases.Early, PerformanceSelector.PhaseAt(0));
            Assert.Equal(MicroActionPhases.Early, PerformanceSelector.PhaseAt(0.339));
            Assert.Equal(MicroActionPhases.Mid, PerformanceSelector.PhaseAt(0.34));
            Assert.Equal(MicroActionPhases.Mid, PerformanceSelector.PhaseAt(0.669));
            Assert.Equal(MicroActionPhases.Late, PerformanceSelector.PhaseAt(0.67));
            Assert.Equal(MicroActionPhases.Late, PerformanceSelector.PhaseAt(1));
        }

        /// <summary>Performances for the specificity order: verb+object+anchor &gt; verb+object &gt; verb+anchor &gt; verb.</summary>
        private static RoomDefinition PerformanceRoom()
        {
            var room = Fx.Room();
            room.Performances = new List<PerformanceDef>
            {
                Performance("p_verb", "use"),
                Performance("p_object", "use", "desk_pc"),
                Performance("p_anchor", "use", null, "desk_chair/seat"),
                Performance("p_object_anchor", "use", "desk_pc", "desk_chair/seat"),
                Performance("p_later_verb", "use")
            };
            var winner = room.Performances[3];
            winner.Body = new PerformanceBodyDef { Clip = "anim/desk_work_loop", Loop = true };
            winner.Micro = new List<MicroActionDef>
            {
                new MicroActionDef { Clip = "anim/micro_lean_back", At = MicroActionPhases.Early },
                new MicroActionDef { Clip = "anim/micro_shift_weight", At = MicroActionPhases.Early },
                new MicroActionDef { Clip = "anim/micro_stretch", At = MicroActionPhases.Early },
                new MicroActionDef { Clip = "anim/micro_late", At = MicroActionPhases.Late }
            };
            return room;
        }

        private static PerformanceDef Performance(string id, string verb, string objectId = null, string anchor = null)
        {
            return new PerformanceDef
            {
                Id = id,
                Match = new PerformanceMatchDef { Verb = verb, Object = objectId, Anchor = anchor },
                Body = new PerformanceBodyDef { Clip = "anim/" + id }
            };
        }

        // ---------------------------------------------------------------- PF-03

        [Spec("PF-03", "gaze entering a cued target cuts to it; leaving cuts back to the primary")]
        public void GazeCutsBothWays()
        {
            var room = Room();
            room.Cues.Add(GazeCue("cut_face", "desk_pc", "cam_face", 10, holdS: 3));
            var director = new CameraDirector(room);
            var changes = new List<string>();
            director.CameraChanged += id => changes.Add(id);

            Assert.Equal("cam_main", director.CurrentCameraId);
            Assert.True(director.IsOnPrimary, "playback starts on the primary camera");

            director.OnGazeChanged("desk_pc", T0);
            Assert.Equal("cam_face", director.CurrentCameraId);
            Assert.Equal("cut_face", director.CurrentCueId);

            director.OnGazeChanged("away", T0.AddSeconds(1));
            Assert.Equal("cam_main", director.CurrentCameraId);
            Assert.Null(director.CurrentCueId);
            Assert.SequenceEqual(new[] { "cam_face", "cam_main" }, changes, "every cut raises one change");

            // Leaving before the global 0.5 s floor waits for the floor, then returns immediately.
            director.OnGazeChanged("desk_pc", T0.AddSeconds(2));
            director.OnGazeChanged("away", T0.AddSeconds(2.2));
            Assert.Equal("cam_face", director.CurrentCameraId);
            director.Update(T0.AddSeconds(2.49));
            Assert.Equal("cam_face", director.CurrentCameraId, "a shot never lasts less than 0.5 s");
            director.Update(T0.AddSeconds(2.5));
            Assert.Equal("cam_main", director.CurrentCameraId);
        }

        // ---------------------------------------------------------------- PF-04

        [Spec("PF-04", "cue priority, minimum dwell, wide 2 s, closeup 6 s, insert 2 s, hold_s wins")]
        public void PriorityAndDwell()
        {
            // Highest priority wins even when declared last; equal priority keeps declaration order.
            var priority = Room();
            priority.Cues.Add(GazeCue("low", "desk_pc", "cam_face", 10));
            priority.Cues.Add(GazeCue("high", "desk_pc", "cam_insert", 20));
            var priorityDirector = new CameraDirector(priority);
            priorityDirector.OnGazeChanged("desk_pc", T0);
            Assert.Equal("cam_insert", priorityDirector.CurrentCameraId);
            Assert.Equal("high", priorityDirector.CurrentCueId);

            var ties = Room();
            ties.Cues.Add(GazeCue("first", "window_01", "cam_face", 10));
            ties.Cues.Add(GazeCue("second", "window_01", "cam_insert", 10));
            var tieDirector = new CameraDirector(ties);
            tieDirector.OnGazeChanged("window_01", T0);
            Assert.Equal("cam_face", tieDirector.CurrentCameraId);
            Assert.Equal("first", tieDirector.CurrentCueId);

            // A higher-priority cue waits for the current shot's minimum dwell, then takes over.
            var dwell = Room();
            dwell.Cues.Add(new CueDef
            {
                Id = "start_face",
                On = CueEvents.SegmentStarted,
                Segment = "use:draw",
                Camera = "cam_face",
                Priority = 10,
                HoldS = 5,
                MinDwellS = 1
            });
            dwell.Cues.Add(new CueDef
            {
                Id = "state_wide",
                On = CueEvents.StateChanged,
                State = "cup_01:fill=empty",
                Camera = "cam_wide2",
                Priority = 40,
                HoldS = 5
            });
            dwell.Cues.Add(new CueDef
            {
                Id = "state_face",
                On = CueEvents.StateChanged,
                State = "cup_01:fill=full",
                Camera = "cam_face",
                Priority = 50,
                HoldS = 5,
                MinDwellS = 0.5
            });
            var dwellDirector = new CameraDirector(dwell);
            dwellDirector.OnSegmentStarted(UseSegment(), T0);
            Assert.Equal("cam_face", dwellDirector.CurrentCameraId);

            dwellDirector.OnObjectStateChanged("cup_01", "fill", "empty", T0.AddSeconds(0.5));
            Assert.Equal("cam_face", dwellDirector.CurrentCameraId, "the closeup keeps its 1 s minimum");
            dwellDirector.Update(T0.AddSeconds(0.99));
            Assert.Equal("cam_face", dwellDirector.CurrentCameraId);
            dwellDirector.Update(T0.AddSeconds(1.0));
            Assert.Equal("cam_wide2", dwellDirector.CurrentCameraId);

            // A secondary wide shot keeps its 2 s minimum even against a higher-priority cue.
            dwellDirector.OnObjectStateChanged("cup_01", "fill", "full", T0.AddSeconds(1.5));
            dwellDirector.Update(T0.AddSeconds(2.9));
            Assert.Equal("cam_wide2", dwellDirector.CurrentCameraId, "wide shots last at least 2 s");
            dwellDirector.Update(T0.AddSeconds(3.0));
            Assert.Equal("cam_face", dwellDirector.CurrentCameraId);
            Assert.Equal("state_face", dwellDirector.CurrentCueId);

            // A lower-priority cue never interrupts the current shot.
            var lower = Room();
            lower.Cues.Add(new CueDef
            {
                Id = "start_face",
                On = CueEvents.SegmentStarted,
                Segment = "use:draw",
                Camera = "cam_face",
                Priority = 20,
                HoldS = 5
            });
            lower.Cues.Add(new CueDef
            {
                Id = "low_state",
                On = CueEvents.StateChanged,
                State = "cup_01:fill=empty",
                Camera = "cam_insert",
                Priority = 5,
                HoldS = 5
            });
            var lowerDirector = new CameraDirector(lower);
            lowerDirector.OnSegmentStarted(UseSegment(), T0);
            lowerDirector.OnObjectStateChanged("cup_01", "fill", "empty", T0.AddSeconds(1));
            Assert.Equal("cam_face", lowerDirector.CurrentCameraId);
            Assert.Equal("start_face", lowerDirector.CurrentCueId);

            // Role defaults: closeup 6 s, insert 2 s; hold_s overrides both.
            var closeup = Room();
            closeup.Cues.Add(GazeCue("face", "desk_pc", "cam_face", 10, holdS: null));
            var closeupDirector = new CameraDirector(closeup);
            closeupDirector.OnGazeChanged("desk_pc", T0);
            closeupDirector.Update(T0.AddSeconds(5.9));
            Assert.Equal("cam_face", closeupDirector.CurrentCameraId);
            closeupDirector.Update(T0.AddSeconds(6));
            Assert.Equal("cam_main", closeupDirector.CurrentCameraId, "a closeup ends after 6 s");

            var insert = Room();
            insert.Cues.Add(GazeCue("insert", "window_01", "cam_insert", 10, holdS: null));
            var insertDirector = new CameraDirector(insert);
            insertDirector.OnGazeChanged("window_01", T0);
            insertDirector.Update(T0.AddSeconds(1.9));
            Assert.Equal("cam_insert", insertDirector.CurrentCameraId);
            insertDirector.Update(T0.AddSeconds(2));
            Assert.Equal("cam_main", insertDirector.CurrentCameraId, "an insert ends after 2 s");

            var hold = Room();
            hold.Cues.Add(GazeCue("short", "desk_pc", "cam_face", 10, holdS: 1));
            var holdDirector = new CameraDirector(hold);
            holdDirector.OnGazeChanged("desk_pc", T0);
            holdDirector.Update(T0.AddSeconds(0.99));
            Assert.Equal("cam_face", holdDirector.CurrentCameraId);
            holdDirector.Update(T0.AddSeconds(1));
            Assert.Equal("cam_main", holdDirector.CurrentCameraId, "hold_s overrides the role maximum");

            // Segment keys: emote:laugh matches the emotion, not the generic verb.
            var emote = Room();
            emote.Cues.Add(new CueDef
            {
                Id = "laugh",
                On = CueEvents.SegmentStarted,
                Segment = "emote:laugh",
                Camera = "cam_face",
                Priority = 10,
                HoldS = 5
            });
            var emoteDirector = new CameraDirector(emote);
            emoteDirector.OnSegmentStarted(EmoteSegment("laugh"), T0);
            Assert.Equal("cam_face", emoteDirector.CurrentCameraId);
            Assert.Equal("laugh", emoteDirector.CurrentCueId);
        }

        // ---------------------------------------------------------------- PF-05

        [Spec("PF-05", "cues below priority 20 never fire during a travel segment")]
        public void TravelIgnoresLowPriorityCues()
        {
            var room = Room();
            room.Cues.Add(new CueDef
            {
                Id = "travel_segment",
                On = CueEvents.SegmentStarted,
                Segment = "use:desk_pc",
                Camera = "cam_face",
                Priority = 10,
                HoldS = 5
            });
            room.Cues.Add(GazeCue("gaze_face", "desk_pc", "cam_face", 10));
            room.Cues.Add(new CueDef
            {
                Id = "state_insert",
                On = CueEvents.StateChanged,
                State = "cup_01:fill=empty",
                Camera = "cam_insert",
                Priority = 30,
                HoldS = 5
            });
            var director = new CameraDirector(room);
            var travel = TravelSegment(StepTypes.Use, "desk_pc");

            director.OnSegmentStarted(travel, T0);
            Assert.Equal("cam_main", director.CurrentCameraId, "segment cues below 20 are ignored in travel");

            director.OnGazeChanged("desk_pc", T0.AddSeconds(0.2));
            Assert.Equal("cam_main", director.CurrentCameraId, "gaze cues below 20 are ignored in travel");

            director.OnObjectStateChanged("cup_01", "fill", "empty", T0.AddSeconds(0.3));
            Assert.Equal("cam_insert", director.CurrentCameraId, "priority 30 fires during travel");

            director.OnSegmentFinished(travel, T0.AddSeconds(1));
            Assert.Equal("cam_main", director.CurrentCameraId);

            director.OnSegmentStarted(UseSegment(), T0.AddSeconds(1));
            director.OnGazeChanged("desk_pc", T0.AddSeconds(1.2));
            Assert.Equal("cam_face", director.CurrentCameraId, "the same cue works outside travel");

            // Priority 20 itself is allowed in travel: only values below it are ignored.
            var exact = Room();
            exact.Cues.Add(new CueDef
            {
                Id = "travel_20",
                On = CueEvents.SegmentStarted,
                Segment = "use:desk_pc",
                Camera = "cam_insert",
                Priority = 20,
                HoldS = 5
            });
            var exactDirector = new CameraDirector(exact);
            exactDirector.OnSegmentStarted(travel, T0);
            Assert.Equal("cam_insert", exactDirector.CurrentCameraId);
        }

        // ---------------------------------------------------------------- PF-07

        [Spec("PF-07", "coming back into view resets to primary and recomputes, never replays, the performance")]
        public void VisibilityRestoreIsSteadyState()
        {
            var room = Room();
            room.Cues.Add(GazeCue("cut_face", "desk_pc", "cam_face", 10, holdS: 3));
            var director = new CameraDirector(room);
            director.OnSegmentStarted(UseSegment(), T0);
            director.OnGazeChanged("desk_pc", T0.AddSeconds(0.2));
            Assert.Equal("cam_face", director.CurrentCameraId);

            director.OnVisibilityRestored(null, T0.AddSeconds(30));
            Assert.Equal("cam_main", director.CurrentCameraId, "restore resets the director to the primary");
            Assert.True(director.IsOnPrimary);

            director.OnVisibilityRestored("desk_pc", T0.AddSeconds(31));
            Assert.Equal("cam_face", director.CurrentCameraId, "an immediate gaze cue still applies");

            // Micro-actions are a function of the logical segment start, not of time spent watching.
            var selector = new PerformanceSelector(PerformanceRoom());
            var performance = selector.Select("use", "desk_pc", "desk_chair/seat");
            var beforeGap = selector.SelectMicro(performance, 0.9, T0);
            var afterGap = new PerformanceSelector(PerformanceRoom()).SelectMicro(performance, 0.9, T0);
            Assert.NotNull(beforeGap);
            Assert.Equal(MicroActionPhases.Late, beforeGap.At);
            Assert.Equal(beforeGap.Clip, afterGap.Clip, "restore uses the steady state, not stored playback progress");
            Assert.True(performance.Body.Loop == true, "a looping body clip resumes its loop instead of replaying");
        }

        // ---------------------------------------------------------------- R-PF-11

        [Spec("R-PF-11", "emotions map to canonical VRM presets; unknown words keep the current face")]
        public void EmotionMapping()
        {
            Assert.Equal(FacialExpressions.Happy, FacialExpressionMapper.FromEmotion("happy"));
            Assert.Equal(FacialExpressions.Happy, FacialExpressionMapper.FromEmotion(" Joy "));
            Assert.Equal(FacialExpressions.Happy, FacialExpressionMapper.FromEmotion("开心"));
            Assert.Equal(FacialExpressions.Angry, FacialExpressionMapper.FromEmotion("生气"));
            Assert.Equal(FacialExpressions.Sad, FacialExpressionMapper.FromEmotion("sorrow"));
            Assert.Equal(FacialExpressions.Relaxed, FacialExpressionMapper.FromEmotion("calm"));
            Assert.Equal(FacialExpressions.Surprised, FacialExpressionMapper.FromEmotion("惊喜"));
            Assert.Equal(FacialExpressions.Neutral, FacialExpressionMapper.FromEmotion("neutral"));
            Assert.Null(FacialExpressionMapper.FromEmotion("thoughtful"));
            Assert.Null(FacialExpressionMapper.FromEmotion(""));
            Assert.Null(FacialExpressionMapper.FromEmotion(null));

            Assert.Equal(FacialExpressions.Happy, FacialExpressionMapper.Canonical(" HAPPY "));
            Assert.Equal("smile_soft", FacialExpressionMapper.Canonical(" smile_soft "), "custom names keep spelling");
            Assert.Null(FacialExpressionMapper.Canonical("  "));
        }

        [Spec("R-PF-11", "the speaking mouth is timed by text length with an envelope at both ends")]
        public void SpeakingMouthTiming()
        {
            Assert.Near(FacialExpressionMapper.SpeakMinSeconds, FacialExpressionMapper.SpeakSeconds("好"), 0.0001);
            Assert.Near(FacialExpressionMapper.SpeakMaxSeconds, FacialExpressionMapper.SpeakSeconds(new string('字', 100)), 0.0001);
            Assert.Near(20 * FacialExpressionMapper.SpeakSecondsPerChar,
                FacialExpressionMapper.SpeakSeconds(new string('字', 20)), 0.0001);
            Assert.Near(FacialExpressionMapper.SpeakMinSeconds, FacialExpressionMapper.SpeakSeconds(""), 0.0001);

            double duration = FacialExpressionMapper.SpeakSeconds(new string('字', 20));
            Assert.Near(0.0, FacialExpressionMapper.MouthWeight(0.0, duration), 0.0001, "the jaw starts closed");
            Assert.Near(0.0, FacialExpressionMapper.MouthWeight(duration, duration), 0.0001, "the jaw ends closed");
            Assert.Near(0.0, FacialExpressionMapper.MouthWeight(-0.5, duration), 0.0001);
            Assert.Near(0.0, FacialExpressionMapper.MouthWeight(1.0, 0.0), 0.0001, "no say, no mouth");

            double max = 0.0;
            for (double t = 0.0; t < duration; t += 0.01)
                max = Math.Max(max, FacialExpressionMapper.MouthWeight(t, duration));
            Assert.True(max > 0.5, "the jaw must visibly open during a say");
            Assert.True(max <= 1.0, "mouth weight stays in range");
        }

        [Spec("R-PF-11", "blinks are deterministic, bounded and separated by a natural pause")]
        public void BlinkTiming()
        {
            Assert.Near(0.0, FacialExpressionMapper.BlinkWeight(-0.1), 0.0001);
            Assert.Near(0.0, FacialExpressionMapper.BlinkWeight(0.0), 0.0001);
            Assert.Near(1.0, FacialExpressionMapper.BlinkWeight(
                FacialExpressionMapper.BlinkCloseSeconds + FacialExpressionMapper.BlinkHoldSeconds * 0.5), 0.0001, "closed");
            Assert.Near(0.0, FacialExpressionMapper.BlinkWeight(FacialExpressionMapper.BlinkTotalSeconds), 0.0001, "open again");

            double previous = double.NaN;
            for (int i = 0; i < 32; i++)
            {
                double interval = FacialExpressionMapper.BlinkInterval(i);
                Assert.True(interval >= 2.2 && interval <= 4.8, "blink pause out of range: " + interval);
                Assert.Near(interval, FacialExpressionMapper.BlinkInterval(i), 0.0, "deterministic");
                Assert.True(double.IsNaN(previous) || Math.Abs(interval - previous) > 0.0001, "pauses must vary");
                previous = interval;
            }
        }
    }
}
