using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
            public Desk()
            {
                World = World.CreateStudio(Room(), Scene(), "test-session", Clock);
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
    }
}
