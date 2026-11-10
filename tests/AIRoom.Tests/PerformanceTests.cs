using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using AIRoom.Core;
using AIRoom.Editing;
using AIRoom.Editing.Commands;
using AIRoom.Host;
using AIRoom.Presentation;

namespace AIRoom.Tests
{
    /// <summary>
    /// Executable form of docs/spec/performance-layer.md (PF-02/06/08 and E-PF-01~07).
    /// Director behavior is covered by PresentationTests.
    /// </summary>
    public sealed class PerformanceTests
    {
        private static readonly string[] SampleClips =
        {
            "anim/desk_work_loop",
            "anim/chair_idle_spin",
            "anim/micro_lean_back",
            "anim/micro_shift_weight",
            "anim/micro_stretch"
        };

        /// <summary>The sample room plus one closeup camera, one desk performance and one gaze cue.</summary>
        private static RoomDefinition Room()
        {
            var room = Fx.Room();
            room.Cameras.Add(new CameraDef
            {
                Id = "cam_face",
                Label = "面部特写",
                Role = CameraRoles.Closeup,
                Pos = new[] { 0.3f, 1.25f, -0.9f },
                LookAt = new[] { 0.55f, 1.15f, 0.85f },
                FovDeg = 35
            });
            room.Performances = new List<PerformanceDef>
            {
                new PerformanceDef
                {
                    Id = "desk_work_loop",
                    Match = new PerformanceMatchDef { Verb = "use", Object = "desk_pc" },
                    Body = new PerformanceBodyDef { Clip = "anim/desk_work_loop", Loop = true },
                    Props = new List<PropClipDef>
                    {
                        new PropClipDef { Object = "desk_chair", Clip = "anim/chair_idle_spin", Start = 0.0, End = 0.4 }
                    },
                    Micro = new List<MicroActionDef>
                    {
                        new MicroActionDef { Clip = "anim/micro_lean_back", At = MicroActionPhases.Early },
                        new MicroActionDef { Clip = "anim/micro_shift_weight", At = MicroActionPhases.Mid },
                        new MicroActionDef { Clip = "anim/micro_stretch", At = MicroActionPhases.Late }
                    }
                }
            };
            room.Cues = new List<CueDef>
            {
                new CueDef
                {
                    Id = "cut_face_on_look_pc",
                    On = CueEvents.GazeChanged,
                    Gaze = "desk_pc",
                    Camera = "cam_face",
                    Priority = 10,
                    HoldS = 3
                }
            };
            return room;
        }

        private static string Joined(List<string> problems)
        {
            return string.Join("\n", problems);
        }

        private static void AssertRejected(RoomDocument doc, IEditCommand command)
        {
            var before = doc.Snapshot();
            Assert.Throws<EditException>(() => doc.Execute(command));
            Assert.True(RoomCanonicalizer.AreEqual(before, doc.Room), command.Name + " changed the room while failing");
            Assert.False(doc.CanUndo, command.Name + " entered the undo stack");
        }

        // ---------------------------------------------------------------- PF-02

        [Spec("PF-02", "prop clips pair with the body clip; missing clips error; overlapping ranges are legal")]
        public void PropClipsPairWithBodyClip()
        {
            var room = Room();
            var errors = RoomValidator.Validate(room, SampleClips);
            Assert.Equal(0, errors.Count, Joined(errors));

            var performance = room.Performances[0];
            performance.Body.Clip = "anim/missing_body";
            errors = RoomValidator.Validate(room, SampleClips);
            Assert.Contains(Joined(errors), "body.clip 不在包内");

            performance.Body.Clip = "anim/desk_work_loop";
            performance.Props[0].Clip = "anim/missing_spin";
            errors = RoomValidator.Validate(room, SampleClips);
            Assert.Contains(Joined(errors), "props[0].clip 不在包内");

            performance.Props[0].Clip = "anim/chair_idle_spin";
            performance.Props.Add(new PropClipDef
            {
                Object = "desk_chair",
                Clip = "anim/chair_idle_spin",
                Start = 0.2,
                End = 0.6
            });
            errors = RoomValidator.Validate(room, SampleClips);
            Assert.Equal(0, errors.Count, "overlapping prop ranges must be legal: " + Joined(errors));

            performance.Props[1].Start = 0.8;
            performance.Props[1].End = 0.2;
            errors = RoomValidator.Validate(room, SampleClips);
            Assert.Contains(Joined(errors), "start 必须小于 end");

            // R-PF-10: the typed model carries only the listed, declarative fields; unknown keys are dropped.
            const string json = "{\"schema\":\"airoom.room/0.2\",\"id\":\"r\",\"zones\":[],\"objects\":[]," +
                "\"performances\":[{\"id\":\"p\",\"match\":{\"verb\":\"use\"},\"body\":{\"clip\":\"anim/x\"}," +
                "\"script\":\"run()\"}]}";
            var parsed = JsonSerializer.Deserialize<RoomDefinition>(json, AirJson.Compact);
            var roundTrip = JsonSerializer.Serialize(parsed, AirJson.Compact);
            Assert.NotContains(roundTrip, "script", "unknown performance fields must not survive a round trip");
        }

        // ---------------------------------------------------------------- PF-06

        [Spec("PF-06", "only look/approach_camera performances may reference observer or camera")]
        public void ObserverReferencesNeedLookVerb()
        {
            var room = Room();
            room.Performances[0].Match.Verb = "sit";
            room.Performances[0].Props[0].Object = "observer";
            var errors = RoomValidator.Validate(room);
            Assert.Contains(Joined(errors), "只有 look/approach_camera 表演可以");

            room.Performances[0].Match.Verb = "look";
            errors = RoomValidator.Validate(room);
            Assert.Equal(0, errors.Count, Joined(errors));

            room.Performances[0].Match.Verb = "approach_camera";
            room.Performances[0].Props[0].Object = "camera";
            errors = RoomValidator.Validate(room);
            Assert.Equal(0, errors.Count, Joined(errors));

            room.Performances[0].Match.Verb = "use";
            errors = RoomValidator.Validate(room);
            Assert.Contains(Joined(errors), "只有 look/approach_camera 表演可以");
        }

        // ---------------------------------------------------------------- PF-08

        [Spec("PF-08", "no sounds means silence; missing audio clips error")]
        public void SoundsAreOptionalAndChecked()
        {
            var room = Room();
            foreach (var performance in room.Performances)
                Assert.True(performance.Sounds == null || performance.Sounds.Count == 0, "the sample room must be silent");
            Assert.Equal(0, RoomValidator.Validate(room, SampleClips).Count);

            var sound = new SoundCueDef { On = "start", Clip = "sfx/chair_creak.ogg", Volume = 0.6 };
            room.Performances[0].Sounds = new List<SoundCueDef> { sound };
            var errors = RoomValidator.Validate(room, SampleClips);
            Assert.Contains(Joined(errors), "sounds[0].clip 不在包内");

            var assets = SampleClips.Concat(new[] { "sfx/chair_creak.ogg" }).ToArray();
            errors = RoomValidator.Validate(room, assets);
            Assert.Equal(0, errors.Count, Joined(errors));

            sound.Volume = 1.5;
            errors = RoomValidator.Validate(room, assets);
            Assert.Contains(Joined(errors), "volume 必须在 [0, 1]");

            sound.Volume = 1.0;
            sound.On = "micro:anim/micro_lean_back";
            Assert.Equal(0, RoomValidator.Validate(room, assets).Count, Joined(RoomValidator.Validate(room, assets)));

            sound.On = "micro:anim/nope";
            Assert.Contains(Joined(RoomValidator.Validate(room, assets)), "引用的微动作不存在");

            sound.On = "state:cup_01";
            Assert.Equal(0, RoomValidator.Validate(room, assets).Count, Joined(RoomValidator.Validate(room, assets)));

            sound.On = "whenever";
            Assert.Contains(Joined(RoomValidator.Validate(room, assets)), "必须是 start/end/gaze");
        }

        // ---------------------------------------------------------------- E-PF-01

        [Spec("E-PF-01", "SetPerformance / RemovePerformance apply and revert exactly, including order")]
        public void PerformanceCommandsRoundTrip()
        {
            var doc = new RoomDocument(Room());
            var before = doc.Snapshot();

            var replacement = new PerformanceDef
            {
                Id = "desk_work_loop",
                Match = new PerformanceMatchDef { Verb = "use", Object = "desk_pc" },
                Body = new PerformanceBodyDef { Clip = "anim/replacement" },
                Expression = new PerformanceExpressionDef { Name = FacialExpressions.Sad, Weight = 0.4 },
                Props = new List<PropClipDef>
                {
                    new PropClipDef { Object = "desk_chair", Clip = "anim/chair_idle_spin", Start = 0.1, End = 0.5 }
                },
                Micro = new List<MicroActionDef>
                {
                    new MicroActionDef { Clip = "anim/micro_lean_back", At = MicroActionPhases.Early }
                },
                Sounds = new List<SoundCueDef>
                {
                    new SoundCueDef { On = "start", Clip = "audio/click.ogg", Volume = 0.5 }
                }
            };
            doc.Execute(new SetPerformance(replacement));
            Assert.Equal("anim/replacement", doc.Room.Performances[0].Body.Clip);
            Assert.Equal(1, doc.Room.Performances.Count);
            // The inspector edits these lists through SetPerformance; the command must keep its own copy.
            Assert.Equal(1, doc.Room.Performances[0].Props.Count);
            Assert.Equal(1, doc.Room.Performances[0].Micro.Count);
            Assert.Equal(1, doc.Room.Performances[0].Sounds.Count);
            Assert.Equal(FacialExpressions.Sad, doc.Room.Performances[0].Expression.Name);
            Assert.Near(0.4, doc.Room.Performances[0].Expression.Weight ?? 0, 0.0001);
            Assert.False(ReferenceEquals(replacement.Props, doc.Room.Performances[0].Props),
                "SetPerformance must deep-copy prop entries");
            Assert.False(ReferenceEquals(replacement.Expression, doc.Room.Performances[0].Expression),
                "SetPerformance must deep-copy the expression");
            doc.Undo();
            Assert.True(RoomCanonicalizer.AreEqual(before, doc.Room), "undo must restore the replaced performance");
            doc.Redo();
            Assert.Equal("anim/replacement", doc.Room.Performances[0].Body.Clip);
            doc.Undo();

            var added = new PerformanceDef
            {
                Id = "window_idle",
                Match = new PerformanceMatchDef { Verb = "look_out", Object = "window_01" },
                Body = new PerformanceBodyDef { Clip = "anim/window_idle" }
            };
            doc.Execute(new SetPerformance(added));
            Assert.Equal(2, doc.Room.Performances.Count);
            doc.Undo();
            Assert.True(RoomCanonicalizer.AreEqual(before, doc.Room), "undo must drop the appended performance");

            doc.Execute(new RemovePerformance("desk_work_loop"));
            Assert.Equal(0, doc.Room.Performances.Count);
            doc.Undo();
            Assert.True(RoomCanonicalizer.AreEqual(before, doc.Room), "undo must restore the performance at its position");

            AssertRejected(doc, new SetPerformance(new PerformanceDef
            {
                Id = "bad_match",
                Match = new PerformanceMatchDef { Verb = "use", Object = "nowhere" },
                Body = new PerformanceBodyDef { Clip = "anim/x" }
            }));
            AssertRejected(doc, new RemovePerformance("not_there"));

            // Renaming an object rewrites performance bindings and cue triggers; undo restores them.
            var stateRoom = Room();
            stateRoom.Cues.Add(new CueDef
            {
                Id = "cut_cup_empty",
                On = CueEvents.StateChanged,
                State = "cup_01:fill=empty",
                Camera = "cam_main"
            });
            var renamed = new RoomDocument(stateRoom);
            var beforeRename = renamed.Snapshot();
            renamed.Execute(new RenameId(IdKind.Object, "desk_pc", "desk_pc_renamed"));
            Assert.Equal("desk_pc_renamed", renamed.Room.Performances[0].Match.Object);
            Assert.Equal("desk_pc_renamed", renamed.Room.Cues[0].Gaze);

            renamed.Execute(new RenameId(IdKind.Object, "cup_01", "cup_renamed"));
            Assert.Equal("cup_renamed:fill=empty", renamed.Room.Cues[1].State);

            renamed.Execute(new RenameId(IdKind.Object, "desk_chair", "desk_chair_renamed"));
            Assert.Equal("desk_chair_renamed", renamed.Room.Performances[0].Props[0].Object);
            renamed.Undo();
            renamed.Undo();
            renamed.Undo();
            Assert.True(RoomCanonicalizer.AreEqual(beforeRename, renamed.Room),
                "undo must restore performance and cue references");
        }

        // ---------------------------------------------------------------- E-PF-02

        [Spec("E-PF-02", "SetCameraRole applies and reverts; illegal roles are rejected atomically")]
        public void CameraRoleCommandRoundTrip()
        {
            var doc = new RoomDocument(Room());
            var before = doc.Snapshot();

            doc.Execute(new SetCameraRole("cam_desk", CameraRoles.Closeup));
            Assert.Equal(CameraRoles.Closeup, CameraById(doc.Room, "cam_desk").Role);
            doc.Undo();
            Assert.True(RoomCanonicalizer.AreEqual(before, doc.Room), "undo must clear the role");

            doc.Execute(new SetCameraRole("cam_main", CameraRoles.Medium));
            Assert.Equal(CameraRoles.Medium, CameraById(doc.Room, "cam_main").Role);
            doc.Undo();
            Assert.True(RoomCanonicalizer.AreEqual(before, doc.Room));

            AssertRejected(doc, new SetCameraRole("cam_missing", CameraRoles.Wide));
            AssertRejected(doc, new SetCameraRole("cam_desk", "extreme"));
        }

        // ---------------------------------------------------------------- E-PF-03

        [Spec("E-PF-03", "AddCue / RemoveCue apply and revert exactly, including order")]
        public void CueCommandsRoundTrip()
        {
            var doc = new RoomDocument(Room());
            var before = doc.Snapshot();

            var cue = new CueDef
            {
                Id = "cut_desk_on_work",
                On = CueEvents.SegmentStarted,
                Segment = "use:play",
                Camera = "cam_desk",
                Priority = 10,
                HoldS = 3
            };
            doc.Execute(new AddCue(cue));
            Assert.Equal(2, doc.Room.Cues.Count);
            Assert.Equal("cut_desk_on_work", doc.Room.Cues[1].Id);
            doc.Undo();
            Assert.True(RoomCanonicalizer.AreEqual(before, doc.Room), "undo must drop the appended cue");

            doc.Execute(new RemoveCue("cut_face_on_look_pc"));
            Assert.Equal(0, doc.Room.Cues.Count);
            doc.Undo();
            Assert.True(RoomCanonicalizer.AreEqual(before, doc.Room), "undo must restore the cue at its position");

            AssertRejected(doc, new AddCue(new CueDef { Id = "bad_camera", On = CueEvents.GazeChanged, Gaze = "desk_pc", Camera = "nowhere" }));
            AssertRejected(doc, new AddCue(new CueDef { Id = "bad_event", On = "sometimes", Camera = "cam_main" }));
            AssertRejected(doc, new AddCue(new CueDef { Id = "cut_face_on_look_pc", On = CueEvents.GazeChanged, Gaze = "desk_pc", Camera = "cam_face" }));
        }

        // ---------------------------------------------------------------- E-PF-05

        [Spec("E-PF-05", "SetCue replaces a cue in place, keeps declaration order and reverts exactly")]
        public void SetCueRoundTrip()
        {
            var doc = new RoomDocument(Room());
            doc.Execute(new AddCue(new CueDef
            {
                Id = "cut_desk_on_work",
                On = CueEvents.SegmentStarted,
                Segment = "use:play",
                Camera = "cam_desk"
            }));
            var before = doc.Snapshot();

            doc.Execute(new SetCue(new CueDef
            {
                Id = "cut_face_on_look_pc",
                On = CueEvents.GazeChanged,
                Gaze = "window_01",
                Camera = "cam_desk",
                Priority = 20,
                HoldS = 4.5
            }));
            Assert.Equal(2, doc.Room.Cues.Count);
            Assert.Equal("cut_face_on_look_pc", doc.Room.Cues[0].Id);
            Assert.Equal("cut_desk_on_work", doc.Room.Cues[1].Id);
            Assert.Equal("cam_desk", doc.Room.Cues[0].Camera);
            Assert.Equal(20, doc.Room.Cues[0].Priority ?? 0);
            Assert.Near(4.5, doc.Room.Cues[0].HoldS ?? 0, 0.0001);
            Assert.Null(doc.Room.Cues[0].MinDwellS);
            doc.Undo();
            Assert.True(RoomCanonicalizer.AreEqual(before, doc.Room), "undo must restore the cue in place");

            var rejectDoc = new RoomDocument(Room());
            AssertRejected(rejectDoc, new SetCue(new CueDef
            {
                Id = "not_there",
                On = CueEvents.GazeChanged,
                Gaze = "observer",
                Camera = "cam_face"
            }));
            AssertRejected(rejectDoc, new SetCue(new CueDef
            {
                Id = "cut_face_on_look_pc",
                On = CueEvents.GazeChanged,
                Gaze = "desk_pc",
                Camera = "nowhere"
            }));
            AssertRejected(rejectDoc, new SetCue(new CueDef
            {
                Id = "cut_face_on_look_pc",
                On = "sometimes",
                Camera = "cam_face"
            }));
            AssertRejected(rejectDoc, new SetCue(new CueDef
            {
                Id = "cut_face_on_look_pc",
                On = CueEvents.GazeChanged,
                Gaze = "desk_pc",
                Camera = " "
            }));
        }

        // ---------------------------------------------------------------- E-PF-04

        [Spec("E-PF-04", "an unreachable closeup is only a warning, never an error")]
        public void UnreachableCloseupIsOnlyAWarning()
        {
            var room = Room();
            Assert.Equal(0, RoomValidator.Validate(room).Count, Joined(RoomValidator.Validate(room)));
            Assert.Equal(0, RoomValidator.ValidateWarnings(room).Count, Joined(RoomValidator.ValidateWarnings(room)));

            room.Cues.Clear();
            var warnings = RoomValidator.ValidateWarnings(room);
            Assert.Equal(1, warnings.Count, Joined(warnings));
            Assert.Contains(Joined(warnings), "cam_face");
            Assert.Equal(0, RoomValidator.Validate(room).Count, "an unreachable closeup must not block saving or export");
            Assert.True(new RoomDocument(room).Validate().Count == 0, "document validation must not treat the warning as an error");
        }

        // ---------------------------------------------------------------- E-PF-07

        [Spec("E-PF-07", "the performance timeline exposes body, prop defaults and micro phase bands")]
        public void PerformanceTimelineTracks()
        {
            var performance = Room().Performances[0];
            performance.Props.Add(new PropClipDef { Object = "desk_chair", Clip = "anim/second" });

            var timeline = PerformanceTimeline.Build(performance);
            Assert.Equal("anim/desk_work_loop", timeline.BodyClip);
            Assert.True(timeline.BodyLoop, "body loop");

            Assert.Equal(2, timeline.Props.Count);
            Assert.Equal(0, timeline.Props[0].Index);
            Assert.Near(0.0, timeline.Props[0].Start, 0.0001);
            Assert.Near(0.4, timeline.Props[0].End, 0.0001);
            Assert.Equal(1, timeline.Props[1].Index);
            Assert.Near(0.0, timeline.Props[1].Start, 0.0001, "default start");
            Assert.Near(1.0, timeline.Props[1].End, 0.0001, "default end");

            Assert.Equal(3, timeline.Micro.Count);
            Assert.Equal(0, timeline.Micro[0].Index);
            Assert.Near(0.17, timeline.Micro[0].Center, 0.0001, "early centre");
            Assert.Near(0.0, timeline.Micro[0].BandStart, 0.0001);
            Assert.Near(MicroActionPhases.EarlyEnd, timeline.Micro[0].BandEnd, 0.0001);
            Assert.Near(0.505, timeline.Micro[1].Center, 0.0001, "mid centre");
            Assert.Near(0.835, timeline.Micro[2].Center, 0.0001, "late centre");
            Assert.Near(1.0, timeline.Micro[2].BandEnd, 0.0001);
            Assert.True(timeline.Micro[0].KnownPhase, "authored phases are known");

            // A hand-edited phase stays visible instead of being dropped or folded into a real phase.
            performance.Micro.Insert(1, null);
            performance.Micro.Add(new MicroActionDef { Clip = "anim/odd", At = "somewhere" });
            timeline = PerformanceTimeline.Build(performance);
            Assert.Equal(4, timeline.Micro.Count);
            Assert.Equal(0, timeline.Micro[0].Index);
            Assert.Equal(2, timeline.Micro[1].Index, "null entries keep the declaration index");
            var unknown = timeline.Micro[3];
            Assert.False(unknown.KnownPhase);
            Assert.Near(0.5, unknown.Center, 0.0001);
            Assert.Near(0.0, unknown.BandStart, 0.0001);
            Assert.Near(1.0, unknown.BandEnd, 0.0001);

            // The model reports authored values with defaults applied; the timeline clamps for drawing and
            // range errors stay the validator's job.
            performance.Props[0].Start = 1.2;
            performance.Props[0].End = -0.2;
            timeline = PerformanceTimeline.Build(performance);
            Assert.Near(1.2, timeline.Props[0].Start, 0.0001);
            Assert.Near(-0.2, timeline.Props[0].End, 0.0001);

            // PhaseAt and the timeline share the same boundaries.
            Assert.Equal(MicroActionPhases.Early, PerformanceSelector.PhaseAt(0.339));
            Assert.Equal(MicroActionPhases.Mid, PerformanceSelector.PhaseAt(MicroActionPhases.EarlyEnd));
            Assert.Equal(MicroActionPhases.Mid, PerformanceSelector.PhaseAt(0.669));
            Assert.Equal(MicroActionPhases.Late, PerformanceSelector.PhaseAt(MicroActionPhases.MidEnd));
            Assert.Equal(MicroActionPhases.Early, PerformanceSelector.PhaseAt(-1));
            Assert.Equal(MicroActionPhases.Late, PerformanceSelector.PhaseAt(2));
        }

        // ---------------------------------------------------------------- E-PF-06

        [Spec("E-PF-06", "the cue timeline keeps declaration order and marks dwell, overrides and travel gating")]
        public void CueTimelineReportsDwellAndOverrides()
        {
            var room = Room();
            room.Cues.Add(new CueDef
            {
                Id = "cut_use_weak",
                On = CueEvents.SegmentStarted,
                Segment = "use:draw",
                Camera = "cam_face",
                Priority = 5
            });
            room.Cues.Add(new CueDef
            {
                Id = "cut_use_strong",
                On = CueEvents.SegmentStarted,
                Segment = "use:draw",
                Camera = "cam_face",
                Priority = 20,
                MinDwellS = 1.2,
                HoldS = 4
            });
            room.Cues.Add(new CueDef
            {
                Id = "cut_travel_low",
                On = CueEvents.SegmentStarted,
                Segment = "go_to:sofa_01",
                Camera = "cam_desk",
                Priority = 5
            });
            room.Cues.Add(new CueDef
            {
                Id = "cut_travel_ok",
                On = CueEvents.SegmentStarted,
                Segment = "go_to:sofa_01",
                Camera = "cam_desk",
                Priority = CameraDirector.TravelMinPriority
            });
            room.Cues.Add(new CueDef
            {
                Id = "cut_state",
                On = CueEvents.StateChanged,
                State = "cup_01:filled=true",
                Camera = "cam_main"
            });
            room.Cues.Add(new CueDef
            {
                Id = "cut_broken",
                On = CueEvents.SegmentStarted,
                Segment = string.Empty,
                Camera = "cam_main"
            });
            room.Cues.Add(new CueDef
            {
                Id = "cut_missing_camera",
                On = CueEvents.GazeChanged,
                Gaze = "away",
                Camera = "cam_missing"
            });

            var entries = CueTimeline.Build(room);

            // Declaration order is the timeline order; equal priorities keep the first declaration.
            Assert.SequenceEqual(
                new[]
                {
                    "cut_face_on_look_pc", "cut_use_weak", "cut_use_strong", "cut_travel_low",
                    "cut_travel_ok", "cut_state", "cut_broken", "cut_missing_camera"
                },
                entries.Select(entry => entry.Cue.Id), "timeline order");

            var gaze = entries[0];
            Assert.True(gaze.Playable, "the unique gaze cue must be playable");
            Assert.Near(0.5, gaze.MinDwellS, 0.0001, "closeup default minimum dwell");
            Assert.Near(3.0, gaze.MaxDwellS, 0.0001, "explicit hold_s");

            var weak = entries[1];
            Assert.False(weak.Playable, "a lower-priority cue on the same trigger can never fire");
            Assert.Equal("cut_use_strong", weak.OverriddenBy == null ? null : weak.OverriddenBy.Id, "overridden by");
            Assert.Near(6.0, weak.MaxDwellS, 0.0001, "closeup default maximum dwell");

            var strong = entries[2];
            Assert.True(strong.Playable, "the winner of a shared trigger is playable");
            Assert.Null(strong.OverriddenBy, "the winner is not overridden");
            Assert.Near(1.2, strong.MinDwellS, 0.0001, "explicit minimum dwell");
            Assert.Near(4.0, strong.MaxDwellS, 0.0001, "explicit hold_s");

            var travelLow = entries[3];
            Assert.True(travelLow.TravelGated, "a travel cue below priority 20 must be marked");
            Assert.False(travelLow.Playable, "a travel-gated cue never fires");
            var travelOk = entries[4];
            Assert.False(travelOk.TravelGated, "priority 20 may fire during travel");
            Assert.True(travelOk.Playable, "the travel cue at the floor is playable");

            var state = entries[5];
            Assert.True(state.Playable, "the state cue is playable");
            Assert.Near(2.0, state.MinDwellS, 0.0001, "wide default minimum dwell");
            Assert.True(double.IsPositiveInfinity(state.MaxDwellS), "wide shots have no default upper bound");

            Assert.False(entries[6].TriggerValid, "an empty segment trigger must be marked invalid");
            Assert.False(entries[6].Playable, "an invalid trigger is not playable");
            Assert.Null(entries[7].Camera, "an unknown camera id must resolve to null");
            Assert.False(entries[7].Playable, "a cue with an unknown camera is not playable");
        }

        // ---------------------------------------------------------------- R-PF-11

        [Spec("R-PF-11", "expression names bind VRM presets or custom shapes; procedural channels and out-of-range weights are refused")]
        public void ExpressionBindingIsValidated()
        {
            var room = Room();
            room.Performances[0].Expression = new PerformanceExpressionDef { Name = FacialExpressions.Happy };
            Assert.Equal(0, RoomValidator.Validate(room, SampleClips).Count, Joined(RoomValidator.Validate(room, SampleClips)));

            room.Performances[0].Expression.Weight = 0.55;
            Assert.Equal(0, RoomValidator.Validate(room, SampleClips).Count, Joined(RoomValidator.Validate(room, SampleClips)));

            room.Performances[0].Expression.Name = "smile_soft";             // a custom shape authored on the avatar
            Assert.Equal(0, RoomValidator.Validate(room, SampleClips).Count, Joined(RoomValidator.Validate(room, SampleClips)));

            room.Performances[0].Expression.Name = "Blink";                  // reserved, case-insensitive
            Assert.Contains(Joined(RoomValidator.Validate(room, SampleClips)), "不能绑定播放器程序化通道");

            room.Performances[0].Expression.Name = "aa";
            Assert.Contains(Joined(RoomValidator.Validate(room, SampleClips)), "不能绑定播放器程序化通道");

            room.Performances[0].Expression.Name = "Blink_L";               // VRM 0.x spelling
            Assert.Contains(Joined(RoomValidator.Validate(room, SampleClips)), "不能绑定播放器程序化通道");

            room.Performances[0].Expression.Name = "Look_Up";               // separators are ignored
            Assert.Contains(Joined(RoomValidator.Validate(room, SampleClips)), "不能绑定播放器程序化通道");

            room.Performances[0].Expression.Name = " ";
            Assert.Contains(Joined(RoomValidator.Validate(room, SampleClips)), "expression.name 不能为空");

            room.Performances[0].Expression.Name = new string('x', 65);
            Assert.Contains(Joined(RoomValidator.Validate(room, SampleClips)), "最多 64 个字符");

            room.Performances[0].Expression.Name = FacialExpressions.Happy;
            room.Performances[0].Expression.Weight = 1.2;
            Assert.Contains(Joined(RoomValidator.Validate(room, SampleClips)), "expression.weight 必须在 [0, 1]");

            room.Performances[0].Expression.Weight = -0.1;
            Assert.Contains(Joined(RoomValidator.Validate(room, SampleClips)), "expression.weight 必须在 [0, 1]");

            // The field survives a JSON round trip; absent fields stay absent.
            room.Performances[0].Expression.Weight = 0.75;
            var json = JsonSerializer.Serialize(room, AirJson.Compact);
            var parsed = JsonSerializer.Deserialize<RoomDefinition>(json, AirJson.Compact);
            Assert.Equal(FacialExpressions.Happy, parsed.Performances[0].Expression.Name);
            Assert.Near(0.75, parsed.Performances[0].Expression.Weight ?? 0, 0.0001);
            Assert.Contains(json, "\"expression\":");

            parsed.Performances[0].Expression = new PerformanceExpressionDef { Name = FacialExpressions.Neutral };
            Assert.NotContains(JsonSerializer.Serialize(parsed, AirJson.Compact), "\"weight\":",
                "an absent weight must not be written");
        }

        private static CameraDef CameraById(RoomDefinition room, string id)
        {
            return room.Cameras.First(camera => camera != null && camera.Id == id);
        }
    }

    /// <summary>
    /// R-PF-11: emote and say are zero-second segments, so playback cannot rely on Current.Segment.
    /// The snapshot carries the outcome as timestamps instead.
    /// </summary>
    public sealed class FacialSnapshotTests
    {
        [Spec("R-PF-11", "an emote publishes its emotion, strength and finish time")]
        public void EmotePublishesOutcome()
        {
            var (world, _) = Fx.NewWorld();
            Assert.Null(world.ExportSnapshot().Self.LastEmotionAt);

            Fx.Accept(world, S.Emote("happy", 0.7));
            var self = world.ExportSnapshot().Self;
            Assert.Equal("happy", self.LastEmotion);
            Assert.Near(0.7, self.LastEmotionIntensity ?? 0, 0.0001);
            Assert.NotNull(self.LastEmotionAt);
            Assert.Near(0, (self.LastEmotionAt.Value - Fx.T0).TotalSeconds, 1.0);

            // A later emote without intensity must clear the previous strength.
            Fx.Accept(world, S.Emote("sad"));
            self = world.ExportSnapshot().Self;
            Assert.Equal("sad", self.LastEmotion);
            Assert.Null(self.LastEmotionIntensity);
        }

        [Spec("R-PF-11", "a say publishes its text and finish time")]
        public void SayPublishesText()
        {
            var (world, _) = Fx.NewWorld();
            Assert.Null(world.ExportSnapshot().Self.LastSayAt);

            Fx.Accept(world, S.Say("今天的晚霞真好看。"));
            var self = world.ExportSnapshot().Self;
            Assert.Equal("今天的晚霞真好看。", self.LastSayText);
            Assert.NotNull(self.LastSayAt);
            Assert.Near(0, (self.LastSayAt.Value - Fx.T0).TotalSeconds, 1.0);
        }

        [Spec("R-PF-11", "face state survives the state-store JSON round trip and snapshot import")]
        public void FaceStateRoundTrips()
        {
            var (world, _) = Fx.NewWorld();
            Fx.Accept(world, S.Emote("surprised", 0.5), S.Say("你好"));
            var exported = world.ExportSnapshot();
            Assert.Equal("surprised", exported.Self.LastEmotion);
            Assert.Equal("你好", exported.Self.LastSayText);

            var clone = Fx.Clone(exported);                  // the same JSON the Host persists
            Assert.Equal(exported.Self.LastEmotionAt, clone.Self.LastEmotionAt);
            Assert.Equal(exported.Self.LastSayAt, clone.Self.LastSayAt);
            Assert.Near(0.5, clone.Self.LastEmotionIntensity ?? 0, 0.0001);

            var (restored, _) = Fx.NewWorld();
            restored.ImportSnapshot(clone);
            var again = restored.ExportSnapshot();
            Assert.Equal("surprised", again.Self.LastEmotion);
            Assert.Equal("你好", again.Self.LastSayText);
            Assert.Equal(clone.Self.LastEmotionAt, again.Self.LastEmotionAt);
            Assert.Equal(clone.Self.LastSayAt, again.Self.LastSayAt);
            Assert.Near(0.5, again.Self.LastEmotionIntensity ?? 0, 0.0001);
        }
    }

    public sealed class PerformanceSchemaContractTests
    {
        [Spec("C-11", "room.schema.json performances/cues/camera role keys match the DTOs")]
        public void SchemaMatchesPerformanceDtos()
        {
            using (var doc = JsonDocument.Parse(Fx.ReadRepoFile("schemas", "room.schema.json")))
            {
                var root = doc.RootElement;
                AssertKeys(root.GetProperty("properties"), typeof(RoomDefinition));

                var defs = root.GetProperty("$defs");
                AssertKeys(defs.GetProperty("camera").GetProperty("properties"), typeof(CameraDef));
                AssertKeys(defs.GetProperty("performance").GetProperty("properties"), typeof(PerformanceDef));
                AssertKeys(defs.GetProperty("performance_match").GetProperty("properties"), typeof(PerformanceMatchDef));
                AssertKeys(defs.GetProperty("performance_body").GetProperty("properties"), typeof(PerformanceBodyDef));
                AssertKeys(defs.GetProperty("performance_expression").GetProperty("properties"), typeof(PerformanceExpressionDef));
                AssertKeys(defs.GetProperty("prop_clip").GetProperty("properties"), typeof(PropClipDef));
                AssertKeys(defs.GetProperty("micro_action").GetProperty("properties"), typeof(MicroActionDef));
                AssertKeys(defs.GetProperty("sound_cue").GetProperty("properties"), typeof(SoundCueDef));
                AssertKeys(defs.GetProperty("cue").GetProperty("properties"), typeof(CueDef));

                Assert.Equal("#/$defs/performance", root.GetProperty("properties").GetProperty("performances")
                    .GetProperty("items").GetProperty("$ref").GetString());
                Assert.Equal("#/$defs/cue", root.GetProperty("properties").GetProperty("cues")
                    .GetProperty("items").GetProperty("$ref").GetString());

                var roles = defs.GetProperty("camera").GetProperty("properties").GetProperty("role")
                    .GetProperty("enum").EnumerateArray().Select(item => item.GetString());
                Assert.SequenceEqual(CameraRoles.All, roles, "camera role enum");
            }
        }

        private static void AssertKeys(JsonElement properties, Type type)
        {
            var expected = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Select(property => JsonNamingPolicy.SnakeCaseLower.ConvertName(property.Name))
                .OrderBy(name => name, StringComparer.Ordinal);
            var actual = properties.EnumerateObject().Select(property => property.Name)
                .OrderBy(name => name, StringComparer.Ordinal);
            Assert.SequenceEqual(expected, actual, "schema keys for " + type.Name);
        }
    }
}
