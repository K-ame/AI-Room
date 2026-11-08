using System;
using System.Collections.Generic;
using AIRoom.Core;
using AIRoom.Presentation;

namespace AIRoom.Tests
{
    /// <summary>
    /// The playback-side seam of performance-layer.md section 4: a polling player has no IWorldListener, so
    /// snapshots are diffed into events and the same CameraDirector is driven from them. E-PF-08 covers the
    /// diff, E-PF-09 the wiring; the director rules themselves stay covered by PF-03/04/05/07.
    /// </summary>
    public sealed class RuntimeCameraTests
    {
        private static readonly DateTime T0 = Fx.T0;

        private static RoomDefinition Room()
        {
            var room = Fx.Room();
            room.Cameras = new List<CameraDef>
            {
                Camera("cam_main", CameraRoles.Wide, true),
                Camera("cam_desk", CameraRoles.Wide, false),
                Camera("cam_face", CameraRoles.Closeup, false)
            };
            room.Cues = new List<CueDef>();
            return room;
        }

        private static CameraDef Camera(string id, string role, bool primary)
        {
            return new CameraDef
            {
                Id = id,
                Label = id,
                Role = role,
                Pos = new[] { 0.5f, 1.25f, -0.9f },
                LookAt = new[] { 0.5f, 1.0f, 0.9f },
                FovDeg = 45,
                Primary = primary
            };
        }

        private static Segment UseSegment(string verb = "draw", double seconds = 600)
        {
            return new Segment
            {
                Kind = SegKinds.Use,
                StepType = StepTypes.Use,
                Verb = verb,
                ObjectId = "desk_pc",
                Label = "desk_pc",
                Seconds = seconds,
                Interruptible = true
            };
        }

        private static WorldSnapshot Snapshot(DateTime cursor, Segment segment, string gaze,
            params string[] statePairs)
        {
            return SnapshotAt(cursor, cursor, segment, gaze, statePairs);
        }

        private static WorldSnapshot SnapshotAt(DateTime cursor, DateTime segmentStart, Segment segment,
            string gaze, params string[] statePairs)
        {
            var states = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
            for (int i = 0; i + 2 < statePairs.Length; i += 3)
            {
                Dictionary<string, string> values;
                if (!states.TryGetValue(statePairs[i], out values))
                {
                    values = new Dictionary<string, string>(StringComparer.Ordinal);
                    states[statePairs[i]] = values;
                }
                values[statePairs[i + 1]] = statePairs[i + 2];
            }

            return new WorldSnapshot
            {
                Schema = SnapshotSchemas.Current,
                Cursor = cursor,
                Self = new SelfState { Gaze = gaze },
                ObjectStates = states,
                Current = segment == null
                    ? null
                    : new ActiveSegment
                    {
                        Segment = segment,
                        Start = segmentStart,
                        End = segmentStart.AddSeconds(60)
                    }
            };
        }

        // ---------------------------------------------------------------- E-PF-08

        [Spec("E-PF-08", "snapshot diff emits segment, gaze and state events once and primes silently")]
        public void SnapshotDiff()
        {
            var feed = new SnapshotEventFeed();
            Segment first = UseSegment();
            Assert.Equal(0, feed.Update(Snapshot(T0, first, "desk_pc", "cup_01", "fill", "half")).Count,
                "the first snapshot is a baseline, not a replay");
            Assert.Equal(0, feed.Update(SnapshotAt(T0.AddSeconds(1), T0, first, "desk_pc",
                    "cup_01", "fill", "half")).Count,
                "an unchanged poll emits nothing");

            // A new segment finishes the old one and starts the new one.
            Segment second = UseSegment("read");
            var events = feed.Update(Snapshot(T0.AddSeconds(2), second, "desk_pc", "cup_01", "fill", "half"));
            Assert.Equal(2, events.Count);
            Assert.Equal(SnapshotEventKind.SegmentFinished, events[0].Kind);
            Assert.Equal("draw", events[0].Segment.Verb);
            Assert.Equal(SnapshotEventKind.SegmentStarted, events[1].Kind);
            Assert.Equal("read", events[1].Segment.Verb);

            // Same start ticks but a different segment shape is still a new segment.
            var reshaped = new ActiveSegment
            {
                Segment = UseSegment("draw"),
                Start = T0.AddSeconds(2),
                End = T0.AddSeconds(62)
            };
            var reshapedSnapshot = Snapshot(T0.AddSeconds(3), null, "desk_pc", "cup_01", "fill", "half");
            reshapedSnapshot.Current = reshaped;
            events = feed.Update(reshapedSnapshot);
            Assert.Equal(2, events.Count, "a changed shape with the same start is a segment boundary");
            Assert.Equal("read", events[0].Segment.Verb);
            Assert.Equal("draw", events[1].Segment.Verb);
        }

        [Spec("E-PF-08", "snapshot diff emits segment, gaze and state events once and primes silently")]
        public void GazeAndStateDiff()
        {
            var feed = new SnapshotEventFeed();
            Segment segment = UseSegment();
            feed.Update(Snapshot(T0, segment, "desk_pc", "cup_01", "fill", "half", "desk_pc", "on", "true"));

            // Gaze changes are emitted even when the new target is null: the director must release a gaze shot.
            var events = feed.Update(SnapshotAt(T0.AddSeconds(1), T0, segment, "window_01", "cup_01", "fill", "half", "desk_pc", "on", "true"));
            Assert.Equal(1, events.Count);
            Assert.Equal(SnapshotEventKind.GazeChanged, events[0].Kind);
            Assert.Equal("window_01", events[0].Gaze);

            events = feed.Update(SnapshotAt(T0.AddSeconds(2), T0, segment, null, "cup_01", "fill", "half", "desk_pc", "on", "true"));
            Assert.Equal(1, events.Count);
            Assert.Equal(SnapshotEventKind.GazeChanged, events[0].Kind);
            Assert.Null(events[0].Gaze);

            // Two state changes arrive in a stable object/key order; an unchanged key is silent.
            events = feed.Update(SnapshotAt(T0.AddSeconds(3), T0, segment, null,
                "cup_01", "fill", "empty", "desk_pc", "on", "false"));
            Assert.Equal(2, events.Count);
            Assert.Equal("cup_01", events[0].ObjectId);
            Assert.Equal("fill", events[0].Key);
            Assert.Equal("empty", events[0].Value);
            Assert.Equal("desk_pc", events[1].ObjectId);
            Assert.Equal("on", events[1].Key);
            Assert.Equal("false", events[1].Value);

            // A removed state key has no cue form in the spec; it must not crash or emit a fake event.
            events = feed.Update(SnapshotAt(T0.AddSeconds(4), T0, segment, null));
            Assert.Equal(0, events.Count);
        }

        // ---------------------------------------------------------------- E-PF-09

        [Spec("E-PF-09", "runtime director applies cue cuts from snapshots and releases manual override")]
        public void RuntimeDirectorFollowsCues()
        {
            var room = Room();
            room.Cues.Add(new CueDef
            {
                Id = "draw_face",
                On = CueEvents.SegmentStarted,
                Segment = "use:draw",
                Camera = "cam_face",
                Priority = 10,
                HoldS = 3
            });
            var activated = new List<string>();
            var director = new RuntimeCameraDirector(room, activated.Add);

            Segment draw = UseSegment();
            director.Observe(Snapshot(T0, draw, null), T0);
            Assert.Equal("cam_main", director.CurrentCameraId, "the first snapshot only primes");
            Assert.Equal(0, activated.Count, "no cut before the player has seen a change");

            director.Observe(Snapshot(T0.AddSeconds(1), UseSegment("read"), null), T0.AddSeconds(1));
            Assert.Equal(0, activated.Count, "a different verb has no cue");

            director.Observe(Snapshot(T0.AddSeconds(2), UseSegment(), null), T0.AddSeconds(2));
            Assert.Equal("cam_face", director.CurrentCameraId);
            Assert.Equal("draw_face", director.CurrentCueId);
            Assert.SequenceEqual(new[] { "cam_face" }, activated);

            // hold_s is enforced from the clock, not from another snapshot.
            director.Tick(T0.AddSeconds(4.9));
            Assert.Equal("cam_face", director.CurrentCameraId, "closeup keeps its 3 s hold");
            director.Tick(T0.AddSeconds(5.1));
            Assert.Equal("cam_main", director.CurrentCameraId);
            Assert.SequenceEqual(new[] { "cam_face", "cam_main" }, activated);
        }

        [Spec("E-PF-09", "runtime director applies cue cuts from snapshots and releases manual override")]
        public void RuntimeDirectorGazeAndManual()
        {
            var room = Room();
            room.Cues.Add(new CueDef
            {
                Id = "look_face",
                On = CueEvents.GazeChanged,
                Gaze = "desk_pc",
                Camera = "cam_face",
                Priority = 10,
                HoldS = 5
            });
            var activated = new List<string>();
            var director = new RuntimeCameraDirector(room, activated.Add);
            Segment segment = UseSegment();
            director.Observe(Snapshot(T0, segment, null), T0);

            director.Observe(SnapshotAt(T0.AddSeconds(1), T0, segment, "desk_pc"), T0.AddSeconds(1));
            Assert.Equal("cam_face", director.CurrentCameraId);

            // A manual switch wins until the next world event, even while the closeup timer is pending.
            director.ActivateManually("cam_desk");
            Assert.True(director.ManualActive, "manual mode is on");
            Assert.Equal("cam_desk", activated[activated.Count - 1]);

            director.Tick(T0.AddSeconds(2));
            Assert.Equal("cam_desk", activated[activated.Count - 1], "manual mode suppresses automatic cuts");

            // The next event releases manual mode and returns to the director's current shot.
            director.Observe(SnapshotAt(T0.AddSeconds(3), T0, segment, "window_01"), T0.AddSeconds(3));
            Assert.False(director.ManualActive, "a world event resumes automatic direction");
            Assert.Equal("cam_main", director.CurrentCameraId, "leaving the cued gaze returns to the primary");
            Assert.Equal("cam_main", activated[activated.Count - 1]);
        }
    }
}
