using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using AIRoom.Core;
using AIRoom.Host;

namespace AIRoom.Tests
{
    public sealed class StudioTests
    {
        internal static string FilePath(string name)
        {
            return Path.Combine(Fx.RepoRoot, "samples", "projects", "studio_01", name + ".airoom.json");
        }

        internal static RoomDefinition Room()
        {
            return JsonSerializer.Deserialize<RoomDefinition>(File.ReadAllText(FilePath("room")), AirJson.Compact);
        }

        internal static SceneDefinition Scene()
        {
            return JsonSerializer.Deserialize<SceneDefinition>(File.ReadAllText(FilePath("scene")), AirJson.Compact);
        }

        [Spec("STUDIO-00", "ordinary World keeps its original queue and replacement contract")]
        public void OrdinaryWorld()
        {
            var (world, clock) = Fx.NewWorld(room: Room());
            Fx.Accept(world, S.Use("desk_pc", "use", 1));
            clock.Advance(TimeSpan.FromSeconds(5));
            Fx.Accept(world, S.Look("window_01", 3));
            Assert.Null(world.ExportSnapshot().Self.Gaze);
            Assert.Equal(1, world.ExportSnapshot().Queue.Count);
            Fx.Accept(world, true, S.Look("window_01", 3));
            clock.Advance(TimeSpan.FromSeconds(3));
            Assert.Null(world.Observe().Self.Activity);
        }

        private sealed class Desk
        {
            public readonly ManualClock Clock = new ManualClock(Fx.T0);
            public readonly World World;
            public Desk(RoomDefinition room = null, SceneDefinition scene = null, StudioRig rig = null)
            {
                World = World.CreateStudio(room ?? Room(), scene ?? Scene(), "test-session", Clock, rig: rig);
            }

            public StudioObservation At(int ms)
            {
                Clock.Now = Fx.T0.AddMilliseconds(ms);
                return World.ObserveStudio();
            }

            public StudioRequest Request(string kind, string verb = null, string target = null, string action = null)
            {
                var o = World.ObserveStudio();
                return new StudioRequest
                {
                    SessionId = o.SessionId, RequestId = o.NextRequestId, IfRevision = o.Revision,
                    GoalId = o.Goal?.Id,
                    Choice = new StudioChoice { Kind = kind, Verb = verb, Target = target, ActionId = action }
                };
            }

            public StudioReceipt Apply(string kind, string verb = null, string target = null, string action = null)
            {
                var receipt = World.DecideStudio(Request(kind, verb, target, action));
                Assert.True(receipt.Accepted, receipt.Reason ?? kind);
                return receipt;
            }

            public string Start()
            {
                return Apply("start", "work", "desk_pc").GoalId;
            }
        }

        [Spec("STUDIO-12", "renaming every studio binding preserves work, gaze, drinking and recovery")]
        public void AuthorBindings()
        {
            T Rename<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, AirJson.Compact)
                .Replace("desk_chair", "stool").Replace("desk_pc", "terminal").Replace("window_01", "sky")
                .Replace("cup_01", "tea").Replace("seat", "perch"), AirJson.Compact);
            var room = Rename(Room());
            var scene = Rename(Scene());
            room.Objects.Single(o => o.Id == "terminal").Affordances.Single().Verb = "work";
            var d = new Desk(room, scene);
            var goal = d.Apply("start", "work", "terminal");
            d.Apply("act", "look", "sky");
            Assert.Equal("sky", d.At(1500).Gaze);
            Assert.Equal("terminal", d.At(3000).Gaze);
            d.Apply("act", "drink", "tea");
            Assert.Equal("empty", d.At(4800).Fill);
            var restored = World.RestoreStudio(room, scene, d.World.ExportStudioCheckpoint(), d.Clock);
            var o = restored.ObserveStudio();
            Assert.Equal("empty", o.Fill);
            Assert.Equal("terminal", o.Gaze);
            Assert.Equal(goal.GoalId, o.Goal.Id);
            Assert.Equal("work", restored.ExportSnapshot().Current.Segment.Verb);
            Assert.Equal("tea", o.LastAction.Target);
            d.At(7000);
            d.Apply("abandon");
            d.Apply("start", "rest", "stool");
        }

        [Spec("STUDIO-13", "a seat alone supports rest and unbound objects cannot be used by guessing an id")]
        public void PartialRoom()
        {
            var room = Room();
            foreach (var item in room.Objects.Where(o => o.Id != "desk_chair")) item.Affordances.Clear();
            var d = new Desk(room);
            Assert.False(d.At(0).Options.Any(x => x.Verb == "work"));
            d.Apply("start", "rest", "desk_chair");
            Assert.False(d.At(0).Options.Any(x => x.Kind == "act"));
            Assert.False(d.World.DecideStudio(d.Request("act", "drink", "cup_01")).Accepted);
            Assert.Null(d.At(0).Fill);
            Assert.Equal(30000L, d.At(10).Goal.DurationMs);
        }

        [Spec("STUDIO-14", "effects and checkpoint recovery address the chosen prop and activity in a multi-object room")]
        public void MultipleTargets()
        {
            var room = Room();
            var scene = Scene();
            var second = Room().Objects.Single(o => o.Id == "cup_01");
            second.Id = second.Node = "mug";
            room.Objects.Add(second);
            var prop = Scene().Instances.Single(o => o.Id == "cup_01");
            prop.Id = "mug";
            prop.Pos[0] += .04f;
            scene.Instances.Add(prop);
            var tablet = Room().Objects.Single(o => o.Id == "desk_pc");
            tablet.Id = "tablet";
            tablet.Node = "mouse_01";
            room.Objects.Add(tablet);
            var d = new Desk(room, scene);
            d.Apply("start", "work", "tablet");
            Assert.Equal(2, d.At(0).Options.Count(x => x.Verb == "drink"));
            d.Apply("act", "drink", "mug");
            d.At(4000);
            var restored = World.RestoreStudio(room, scene, d.World.ExportStudioCheckpoint(), d.Clock);
            var o = restored.ObserveStudio();
            Assert.Equal("tablet", o.Gaze);
            Assert.Equal("cup_01", o.Options.Single(x => x.Verb == "drink").Target);
            Assert.Equal("mug", o.LastAction.Target);
        }

        [Spec("STUDIO-01", "a brief look borrows gaze while the primary World segment and its clock keep running")]
        public void LookOverWork()
        {
            var d = new Desk();
            string goal = d.Start();
            Assert.NotNull(goal);
            d.At(5000);
            var action = d.Apply("act", "look", "window_01");
            var at6 = d.At(6000);
            Assert.Equal(goal, at6.Goal.Id);
            Assert.Equal(6000L, at6.Goal.ProgressMs);
            Assert.Equal(action.ActionId, at6.Action.Id);
            Assert.Equal("window_01", at6.Gaze);
            var snapshot = d.World.ExportSnapshot();
            Assert.Equal("use", snapshot.Current.Segment.Verb);
            Assert.Equal("window_01", snapshot.Self.Gaze);
            Assert.Equal(0, snapshot.Queue.Count);
            var at8 = d.At(8000);
            Assert.Equal("desk_pc", at8.Gaze);
            Assert.Null(at8.Action);
            Assert.Equal("completed", at8.LastAction.Outcome);
            Assert.Equal(goal, at8.Goal.Id);
            Assert.Equal(8000L, at8.Goal.ProgressMs);
            Assert.Null(d.At(60000).Goal);
            Assert.Null(d.World.ExportSnapshot().Current);
            Assert.Equal(1, d.World.ExportSnapshot().Log.Count);
            d.At(80000);
            Assert.Equal(1, d.World.ExportSnapshot().Log.Count);
        }

        [Spec("STUDIO-02", "ignoring, cancellation, abandoning and resting preserve independent timelines")]
        public void IndependentTracks()
        {
            var d = new Desk();
            d.Start();
            d.At(5000);
            d.Apply("continue");
            Assert.Equal(8000L, d.At(8000).Goal.ProgressMs);
            var glance = d.Apply("act", "look", "window_01");
            Assert.Equal("busy", d.World.DecideStudio(d.Request("act", "look", "window_01")).Reason);
            Assert.False(d.World.DecideStudio(d.Request("cancel", action: "unrelated")).Accepted);
            d.Apply("cancel", action: glance.ActionId);
            Assert.Equal("cancelled", d.At(8100).LastAction.Outcome);
            d.Apply("abandon");
            Assert.Null(d.At(9000).Goal);
            d.Apply("start", "rest", "desk_chair");
            Assert.Equal("idle", d.World.ExportSnapshot().Current.Segment.Kind);
            d.At(38000);
            d.Apply("act", "look", "window_01");
            var end = d.At(39000);
            Assert.Null(end.Goal);
            Assert.Null(end.Action);
            Assert.Null(end.Gaze);
        }

        [Spec("STUDIO-03", "new decisions require the right room, goal, sequence and revision, and cannot use legacy plan")]
        public void Envelope()
        {
            var d = new Desk();
            var start = d.Request("start", "work", "desk_pc");
            var receipt = d.World.DecideStudio(start);
            Assert.True(receipt.Accepted);
            string original = receipt.GoalId;
            receipt.GoalId = "changed";
            Assert.Equal(original, d.World.DecideStudio(start).GoalId);
            start.Choice.Target = "unrelated";
            Assert.Equal("id_conflict", d.World.DecideStudio(start).Reason);
            var request = d.Request("continue");
            request.SessionId = "other";
            Assert.Equal("wrong_session", d.World.DecideStudio(request).Reason);
            request = d.Request("continue");
            request.GoalId = "stale";
            Assert.Equal("wrong_goal", d.World.DecideStudio(request).Reason);
            request = d.Request("continue");
            request.RequestId++;
            Assert.Equal("out_of_order", d.World.DecideStudio(request).Reason);
            request = d.Request("continue");
            d.World.SetObserverPresent(true);
            Assert.Equal("stale_observe", d.World.DecideStudio(request).Reason);
            Assert.False(d.World.Plan(S.Req(true, S.Look("window_01"))).Accepted);
            Assert.Equal(original, d.World.ObserveStudio().Goal.Id);
            Assert.False(d.World.DecideStudio(d.Request("continue", target:"override")).Accepted);
            Assert.False(d.World.DecideStudio(null).Accepted);
        }

        [Spec("STUDIO-04", "time cannot rewind, observations are copies and old requests cannot become fresh")]
        public void BoundedHistory()
        {
            var d = new Desk();
            var first = d.Request("start", "work", "desk_pc");
            Assert.True(d.World.DecideStudio(first).Accepted);
            for (int n = 0; n < 70; n++) d.Apply("continue");
            Assert.Equal("expired", d.World.DecideStudio(first).Reason);
            d.Apply("act", "look", "window_01");
            var o = d.At(2000);
            o.Action.Target = "changed";
            o.Goal.Id = "changed";
            var next = d.At(10);
            Assert.Equal("window_01", next.Action.Target);
            Assert.Equal(2000L, next.Goal.ProgressMs);
            Assert.Equal("g1", next.Goal.Id);
            Assert.Equal(3, d.At(3000).LastAction.NextAt.Second);
        }

        [Spec("STUDIO-05", "grip, sip, return and resume are distinct checkpoints in the actual World")]
        public void Sip()
        {
            var d = new Desk();
            string goal = d.Start();
            Assert.Equal("available", d.At(5000).DrinkStatus);
            var action = d.Apply("act", "drink", "cup_01");
            Assert.Equal("desk", d.At(5599).Holder);
            var lift = d.At(5600);
            Assert.Equal("hand", lift.Holder);
            Assert.True(lift.Goal.Paused);
            Assert.Equal("cup_01", lift.Gaze);
            Assert.Equal("busy", d.World.DecideStudio(d.Request("act", "look", "window_01")).Reason);
            Assert.Equal("half", d.At(6799).Fill);
            var sip = d.At(6800);
            Assert.Equal("hand", sip.Holder);
            Assert.Equal("empty", sip.Fill);
            Assert.Equal(action.ActionId + "/sip", sip.Action.EffectId);
            Assert.Equal("empty", Fx.Cup(d.World.Observe())["fill"]);
            Assert.Equal("hand", d.At(8199).Holder);
            Assert.Equal("desk", d.At(8200).Holder);
            Assert.True(d.At(8999).Goal.Paused);
            var resumed = d.At(9000);
            Assert.Equal("completed", resumed.LastAction.Outcome);
            Assert.Null(resumed.Action);
            Assert.Equal(goal, resumed.Goal.Id);
            Assert.Equal(5000L, resumed.Goal.ProgressMs);
            Assert.False(resumed.Goal.Paused);
            Assert.Equal("empty", resumed.DrinkStatus);
            Assert.False(resumed.Options.Any(x => x.Verb == "drink"));
            Assert.Equal("empty", d.World.DecideStudio(d.Request("act", "drink", "cup_01")).Reason);
            Assert.Equal(59999L, d.At(63999).Goal.ProgressMs);
            Assert.Null(d.At(64000).Goal);
            Assert.Equal(2, d.World.ExportSnapshot().Log.Count);
        }

        [Spec("STUDIO-06", "empty and distant cups are neither advertised nor consumed")]
        public void Feasibility()
        {
            var room = Room();
            room.Objects.Single(o => o.Id == "cup_01").State["fill"] = "empty";
            var empty = new Desk(room);
            empty.Start();
            Assert.Equal("empty", empty.At(0).DrinkStatus);
            Assert.False(empty.World.DecideStudio(empty.Request("act", "drink", "cup_01")).Accepted);
            var scene = Scene();
            scene.Instances.Single(x => x.Id == "desk_main").Pos[2] -= .4f;
            var far = new Desk(scene: scene);
            far.Start();
            Assert.Equal("unreachable", far.At(0).DrinkStatus);
            Assert.False(far.At(0).Options.Any(x => x.Verb == "drink"));
            Assert.Equal("unreachable", far.World.DecideStudio(far.Request("act", "drink", "cup_01")).Reason);
            Assert.Equal(8700L, far.At(8700).Goal.ProgressMs);
            Assert.Equal("half", far.At(8700).Fill);
            Assert.Equal(0, far.World.ExportSnapshot().Log.Count);
        }

        [Spec("STUDIO-07", "every integer millisecond cancellation from 0 to 4000 preserves causal effects")]
        public void CancelSweep()
        {
            var room = Room();
            var scene = Scene();
            for (int ms = 0; ms <= 4000; ms++)
            {
                var d = new Desk(room, scene);
                d.Start();
                var request = d.Request("act", "drink", "cup_01");
                var sip = d.World.DecideStudio(request);
                Assert.True(sip.Accepted);
                d.At(ms);
                var cancel = d.Request("cancel", action: sip.ActionId);
                var result = d.World.DecideStudio(cancel);
                Assert.Equal(ms < 4000, result.Accepted, ms.ToString());
                if (ms >= 600 && ms < 3200)
                {
                    Assert.Equal("recover", d.At(ms).Action.Phase);
                    Assert.Equal("hand", d.At(ms + 799).Holder);
                    Assert.True(d.World.DecideStudio(cancel).Accepted);
                    Assert.Equal("desk", d.At(ms + 800).Holder);
                }
                var end = d.At(5000);
                Assert.Equal("desk", end.Holder);
                Assert.Equal(ms < 1800 ? "half" : "empty", end.Fill);
                Assert.Equal(ms < 1800 ? null : sip.ActionId + "/sip", end.LastAction.EffectId);
                Assert.Equal(ms < 4000 ? "cancelled" : "completed", end.LastAction.Outcome);
                Assert.Equal(ms < 1800 ? 0 : 1, d.World.ExportSnapshot().Log.Count);
                Assert.True(d.World.DecideStudio(request).Accepted);
                Assert.Null(d.At(5000).Action);
                Assert.Equal(5000L - ms - (ms >= 600 && ms < 3200 ? 800 : 0), end.Goal.ProgressMs);
            }
        }

        [Spec("STUDIO-08", "coarse and fine clocks, repeated exports and a hidden window agree")]
        public void Jump()
        {
            var a = new Desk();
            var b = new Desk();
            foreach (var d in new[] { a, b })
            {
                d.Start();
                d.At(59999);
                d.Apply("act", "drink", "cup_01");
            }
            for (int n = 60000; n <= 65000; n++)
            {
                a.Clock.Now = Fx.T0.AddMilliseconds(n);
                a.World.Tick();
                if (n % 250 == 0) a.World.ExportSnapshot();
            }
            var fast = b.At(65000);
            Assert.Equal("empty", fast.Fill);
            Assert.Null(fast.Goal);
            Assert.Equal(JsonSerializer.Serialize(a.At(65000)), JsonSerializer.Serialize(fast));
            Assert.Equal(JsonSerializer.Serialize(a.World.ExportSnapshot()), JsonSerializer.Serialize(b.World.ExportSnapshot()));
            Assert.Equal(Fx.T0.AddMilliseconds(64000), b.World.ExportSnapshot().Log.Last().At);
        }

        [Spec("STUDIO-09", "invalid desk bindings and single-track snapshot writes fail closed")]
        public void Isolation()
        {
            Assert.Throws<ArgumentException>(() => World.CreateStudio(Room(), Scene(), null));
            var bad = Room();
            bad.Objects.Single(x => x.Id == "desk_chair").Affordances.Clear();
            Assert.Throws<ArgumentException>(() => new Desk(bad));
            var d = new Desk();
            d.Start();
            Assert.Throws<InvalidOperationException>(() => d.World.ImportSnapshot(d.World.ExportSnapshot()));
            Assert.Throws<InvalidOperationException>(() => d.World.AbandonPlan());
            d.At(3500);
            d.At(3499);
            Assert.Equal(Fx.T0.AddMilliseconds(3500), d.World.ExportSnapshot().Cursor);
        }

        [Spec("STUDIO-10", "contact failure cannot consume water even after the expected sip time")]
        public void MissedContact()
        {
            foreach (bool missGrip in new[] { true, false })
            {
                var rig = missGrip ? new StudioRig { GripErrorM = .025f } : new StudioRig { RimErrorM = .05f };
                var d = new Desk(rig: rig);
                d.Start();
                d.Apply("act", "drink", "cup_01");
                var atSip = d.At(1800);
                Assert.Equal(missGrip ? "desk" : "hand", atSip.Holder);
                var end = d.At(5000);
                Assert.Equal("half", end.Fill);
                Assert.Null(end.LastAction.EffectId);
                Assert.Equal(missGrip ? "miss_grip" : "miss_lip", end.LastAction.Outcome);
                Assert.Equal("desk", end.Holder);
                Assert.Equal(missGrip ? 4400L : 2400L, end.Goal.ProgressMs);
                Assert.Equal(0, d.World.ExportSnapshot().Log.Count);
            }
        }

        [Spec("STUDIO-11", "three rig lengths and five cup positions select different reachable subsets")]
        public void RigMatrix()
        {
            // Keep the original -Z fixture and also test the sample's authored facing towards the PC.
            CheckMatrix(true, new[] { 1, 2, 3 });
            CheckMatrix(false, new[] { 2, 3, 4 });
        }

        private static void CheckMatrix(bool fixedYaw, int[] expected)
        {
            for (int size = 0; size < 3; size++)
            {
                var rig = new StudioRig { UpperArmM = .25f + size * .05f, ForearmM = .23f + size * .05f };
                int reached = 0;
                foreach (float z in new[] { .05f, 0, -.10f, -.20f, -.40f })
                {
                    var scene = Scene();
                    scene.Instances.Single(x => x.Id == "cup_01").Pos[2] += z;
                    var room = Room();
                    if (fixedYaw) room.Objects.Single(x => x.Id == "desk_chair").Anchors.Single().Facing =
                        new FacingDef { Yaw = 180 };
                    var d = new Desk(room, scene, rig);
                    d.Start();
                    bool can = d.At(0).DrinkStatus == "available";
                    var result = d.World.DecideStudio(d.Request("act", "drink", "cup_01"));
                    Assert.Equal(can, result.Accepted);
                    Assert.Equal(can ? "empty" : "half", d.At(4000).Fill);
                    if (can) reached++;
                }
                Assert.Equal(expected[size], reached);
            }
        }
        [Spec("STUDIO-19", "the sampled arm preserves link lengths, holds the prop through contact and releases all channels")]
        public void BodyTrajectory()
        {
            var d = new Desk();
            d.Start();
            d.Apply("act", "drink", "cup_01");
            Vector3 prior = default;
            var grip = new Vector3(d.At(0).Targets.Single(x => x.Verb == "drink").Reach.Grip);
            for (int ms = 0; ms < 4000; ms += 10)
            {
                var view = d.At(ms);
                Assert.True(view.Reservations.SequenceEqual(new[] { "gaze", "right_hand", "support" }));
                var arm = view.Arm;
                var elbow = new Vector3(arm.Elbow);
                var wrist = new Vector3(arm.Wrist);
                Assert.True(Math.Abs(Vector3.Distance(new Vector3(arm.Shoulder), elbow) - .30f) < 1e-5);
                Assert.True(Math.Abs(Vector3.Distance(elbow, wrist) - .28f) < 1e-5);
                if (ms != 0) Assert.True(Vector3.Distance(prior, wrist) < .025);
                Assert.True(Vector3.Distance(new Vector3(arm.PropGrip), view.Holder == "hand" ? wrist : grip) < 1e-5);
                Assert.Equal(ms >= 1800 ? "empty" : "half", view.Fill);
                prior = wrist;
                arm.Wrist[0] += 10;
            }
            Assert.Null(d.At(4000).Arm);
            Assert.Equal(0, d.At(4000).Reservations.Length);
            d.Apply("act", "look", "window_01");
            Assert.Equal("gaze", d.At(4000).Reservations.Single());
            Assert.Null(d.At(4000).Arm);
            Assert.False(d.At(4000).Goal.Paused);
        }

        [Spec("STUDIO-20", "recovery begins at the current wrist pose, returns the prop and never reapplies contact")]
        public void RecoverTrajectory()
        {
            foreach (int cancelAt in new[] { 610, 1050, 1750, 1800, 2690, 3179 })
            {
                var d = new Desk();
                d.Start();
                d.Apply("act", "drink", "cup_01");
                var earlier = d.At(cancelAt);
                var grip = new Vector3(earlier.Targets.Single(x => x.Verb == "drink").Reach.Grip);
                var first = new Vector3(earlier.Arm.Wrist);
                d.Apply("cancel", action: earlier.Action.Id);
                Assert.True(Vector3.Distance(first, new Vector3(d.At(cancelAt).Arm.Wrist)) < 1e-5);
                Assert.True(Vector3.Distance(grip, new Vector3(d.At(cancelAt + 799).Arm.PropGrip)) < .001);
                var done = d.At(cancelAt + 800);
                Assert.Equal("desk", done.Holder);
                Assert.Equal(earlier.Fill, done.Fill);
                Assert.Null(done.Arm);
            }
        }
    }
}
