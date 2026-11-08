using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using AIRoom.Core;
using AIRoom.Host;

namespace AIRoom.Tests
{
    // Executable specification of docs/spec/world-core.md sections 5, 6, 9, 12.
    // They fail with TODO until work package WP-01 is done.

    public sealed class WorldInitTests
    {
        [Spec("W-INIT-01", "an invalid room is rejected and every problem is listed (spec 12)")]
        public void RejectsInvalidRoom()
        {
            var room = Fx.Room();
            room.Objects.Add(new ObjectDef { Id = "desk_chair", Zone = "desk_area" });
            room.Objects.Add(new ObjectDef { Id = "ghost", Zone = "nowhere" });
            var ex = Assert.Throws<ArgumentException>(() => new World(room, new WorldConfig(), new ManualClock(Fx.T0)));
            Assert.Contains(ex.Message, "重复");
            Assert.Contains(ex.Message, "zone 不存在");
        }

        [Spec("W-INIT-02", "initial state comes from the room's start anchor (spec 12, 9)")]
        public void InitialObserve()
        {
            var (world, _) = Fx.NewWorld();
            var o = world.Observe();
            Assert.Equal("2026-11-03T22:40", o.Time.Local);
            Assert.Equal("night", o.Time.Daypart);
            Assert.Equal("desk_chair", o.Self.At);
            Assert.Equal("desk_area", o.Self.Zone);
            Assert.Equal("sitting", o.Self.Posture);
            Assert.Null(o.Self.Activity);
            Assert.Equal(0, Fx.Count(o.Self.Queued));
            Assert.Null(o.Self.BusyUntil);
            Assert.Equal(10, o.NextWakeHintMin);
            Assert.False(o.Observer.Present);
            Assert.Null(o.Observer.SinceMin);
            Assert.Equal("cam_main", o.Camera.Id);
            Assert.False(o.Camera.Approachable);
            Assert.Equal(0, Fx.Count(o.Recent));
        }
    }

    public sealed class WorldObserveTests
    {
        [Spec("W-OBS-01", "zones and nearby objects: current zone first, definition order inside (spec 9.3)")]
        public void ZonesAndNearby()
        {
            var (world, _) = Fx.NewWorld();
            var o = world.Observe();
            Assert.Equal(4, o.Zones.Count);
            Assert.Equal("desk_area", o.Zones[0].Id);
            Assert.Equal("工作台", o.Zones[0].Label);

            Assert.Equal(7, o.Nearby.Count);
            Assert.SequenceEqual(new[] { "desk_chair", "desk_pc", "cup_01" }, o.Nearby.Take(3).Select(n => n.Id));
            Assert.SequenceEqual(new[] { "sofa_01", "bookshelf_01", "window_01", "keyboard_01" }, o.Nearby.Skip(3).Select(n => n.Id));

            var cup = o.Nearby.First(n => n.Id == "cup_01");
            Assert.Equal("half", cup.State["fill"]);
            Assert.SequenceEqual(new[] { "drink" }, cup.Can);
            var sofa = o.Nearby.First(n => n.Id == "sofa_01");
            Assert.SequenceEqual(new[] { "sit", "lie" }, sofa.Can);
            Assert.Equal("沙发", sofa.Label);
            Assert.Equal("sofa_area", sofa.Zone);
            Assert.Null(o.Nearby.First(n => n.Id == "desk_chair").State);
        }

        [Spec("W-OBS-02", "observe stays within the token budget (spec 9, design 7.4)")]
        public void TokenBudget()
        {
            var (world, _) = Fx.NewWorld();
            Fx.Accept(world, S.Use("bookshelf_01", "read", 25), S.Idle("sit", "sofa_01", 15), S.Emote("content"));
            var json = JsonSerializer.Serialize(world.Observe(), AirJson.Compact);
            Assert.True(Fx.EstimateTokens(json) <= 600, "estimated tokens: " + Fx.EstimateTokens(json) + " json: " + json);
        }

        [Spec("W-OBS-03", "bystander mode hides observer and camera (spec 9.4, 10)")]
        public void BystanderMode()
        {
            var (world, _) = Fx.NewWorld(new WorldConfig { BystanderMode = true });
            world.SetObserverPresent(true);
            var o = world.Observe();
            Assert.Null(o.Observer);
            Assert.Null(o.Camera);
            Assert.Equal(0, Fx.Count(world.DrainEvents()));
        }

        [Spec("W-OBS-04", "a room without a camera reports no camera (spec 9.4)")]
        public void NoCamera()
        {
            var room = Fx.Room();
            room.Cameras = null;
            var (world, _) = Fx.NewWorld(room: room);
            var o = world.Observe();
            Assert.Null(o.Camera);
            Assert.NotNull(o.Observer);
        }
    }

    public sealed class WorldPlanTests
    {
        [Spec("W-PLAN-01", "a valid plan starts at once and reports its expected end (spec 5, 6, 9)")]
        public void ValidPlan()
        {
            var (world, _) = Fx.NewWorld();
            var r = world.Plan(S.Req(false, S.Use("bookshelf_01", "read", 25), S.Idle("sit", "sofa_01", 15), S.Emote("content")));
            Assert.True(r.Accepted, Fx.Reasons(r));
            Assert.Equal(0, Fx.Count(r.Rejected));
            Assert.Equal("23:20", r.ExpectedEnd);

            var o = world.Observe();
            Assert.Equal("go_to", o.Self.Activity.Verb);               // implicit walk to the shelf comes first
            Assert.Equal("bookshelf_01", o.Self.Activity.Object);
            Assert.False(o.Self.Activity.Interruptible);
            Assert.Equal(3, o.Self.Queued.Count);                      // the use segment, the idle step, the emote step
            Assert.Contains(o.Self.Queued[0], "bookshelf_01");
            Assert.Contains(o.Self.Queued[0], "read");
            Assert.Equal("2026-11-03T23:20", o.Self.BusyUntil);
            Assert.Equal(41, o.NextWakeHintMin);
        }

        [Spec("W-PLAN-02", "steps run in order and leave the right state and log (spec 4, 6, 7)")]
        public void ExecutionOrderAndEffects()
        {
            var (world, clock) = Fx.NewWorld();
            Fx.Accept(world, S.Use("bookshelf_01", "read", 25), S.Idle("sit", "sofa_01", 15), S.Emote("content"));
            clock.AdvanceMinutes(41);

            var o = world.Observe();
            Assert.Null(o.Self.Activity);
            Assert.Equal("sofa_01", o.Self.At);
            Assert.Equal("sofa_area", o.Self.Zone);
            Assert.Equal("sitting", o.Self.Posture);
            Assert.Equal("content", o.Self.LastEmotion);
            Assert.Equal(0, Fx.Count(o.Self.Queued));
            Assert.Null(o.Self.BusyUntil);

            var recent = string.Join("\n", o.Recent);
            Assert.Contains(recent, "read");
            Assert.Contains(recent, "书架");
            Assert.Contains(recent, "沙发");
            Assert.Contains(recent, "content");

            // log timestamps are the simulated end times, not the time they were processed (spec 7, R-TIME-1)
            var auto = world.ExportSnapshot().Log.Where(e => e.Kind == "auto").ToList();
            Assert.Equal(3, auto.Count);
            var readEnd = Fx.T0.AddSeconds(Fx.Walk(Fx.DeskSeat, Fx.ShelfFront)).AddMinutes(25);
            var idleEnd = readEnd.AddSeconds(Fx.Walk(Fx.ShelfFront, Fx.SofaSeat)).AddMinutes(15);
            Assert.Near(0, (auto[0].At - readEnd).TotalSeconds, 1.0);
            Assert.Near(0, (auto[1].At - idleEnd).TotalSeconds, 1.0);
            Assert.Near(0, (auto[2].At - idleEnd).TotalSeconds, 1.0);
        }

        [Spec("W-PLAN-03", "a finished use applies the affordance's state changes (spec 6.3)")]
        public void UseAppliesSets()
        {
            var (world, clock) = Fx.NewWorld();
            Fx.Accept(world, S.Use("cup_01", "drink"));                // default 1 minute, already seated at the right anchor: no walk
            var o = world.Observe();
            Assert.Equal("drink", o.Self.Activity.Verb);
            Assert.Equal("cup_01", o.Self.Activity.Object);
            Assert.True(o.Self.Activity.Interruptible);
            Assert.Equal("half", Fx.Cup(o)["fill"]);

            clock.Advance(TimeSpan.FromSeconds(59));
            Assert.Equal("half", Fx.Cup(world.Observe())["fill"]);
            clock.Advance(TimeSpan.FromSeconds(2));
            o = world.Observe();
            Assert.Null(o.Self.Activity);
            Assert.Equal("empty", Fx.Cup(o)["fill"]);
        }

        [Spec("W-PLAN-04", "using something elsewhere first walks there (spec 6.2)")]
        public void ImplicitTravel()
        {
            var (world, clock) = Fx.NewWorld();
            Fx.Accept(world, S.Use("bookshelf_01", "read"));           // default 25 minutes from the affordance
            var o = world.Observe();
            Assert.Equal("go_to", o.Self.Activity.Verb);
            Assert.Equal("bookshelf_01", o.Self.Activity.Object);

            clock.Advance(TimeSpan.FromSeconds(Fx.Walk(Fx.DeskSeat, Fx.ShelfFront) + 1));
            o = world.Observe();
            Assert.Equal("read", o.Self.Activity.Verb);
            Assert.Equal("bookshelf_01", o.Self.At);
            Assert.Equal("standing", o.Self.Posture);
            Assert.Near(25, o.Self.Activity.RemainingMin, 0.2);
        }

        [Spec("W-PLAN-05", "durations outside the allowed range are rejected, the bounds are accepted (spec 5.1)")]
        public void DurationBounds()
        {
            foreach (var minutes in new[] { 0.1, 300 })
            {
                var (world, _) = Fx.NewWorld();
                var r = world.Plan(S.Req(false, S.Use("bookshelf_01", "read", minutes)));
                Assert.False(r.Accepted);
                Assert.Equal(Reasons.InvalidParam, r.Rejected[0].Reason);
                Assert.Equal(0, r.Rejected[0].Index);
            }
            foreach (var minutes in new[] { 0.5, 240 })
            {
                var (world, _) = Fx.NewWorld();
                Assert.True(world.Plan(S.Req(false, S.Use("bookshelf_01", "read", minutes))).Accepted);
            }
        }

        [Spec("W-PLAN-06", "plans are atomic and every rejection is reported at once (spec R-PLAN-1)")]
        public void AtomicAndComplete()
        {
            var (world, _) = Fx.NewWorld();
            var r = world.Plan(S.Req(false,
                S.Use("bookshelf_01", "read", 10),            // fine
                S.Use("bookshelf_01", "fly", 5),              // verb not offered by the object
                S.GoTo("nowhere"),                            // unknown target
                new PlanStep { Type = "dance" },              // unknown type
                S.Use("ghost", "read", 5)));                  // unknown object
            Assert.False(r.Accepted);
            Assert.Equal(4, r.Rejected.Count);
            Assert.SequenceEqual(new[] { 1, 2, 3, 4 }, r.Rejected.Select(x => x.Index));
            Assert.SequenceEqual(new[] { Reasons.VerbNotSupported, Reasons.UnknownTarget, Reasons.InvalidParam, Reasons.UnknownTarget }, r.Rejected.Select(x => x.Reason));
            Assert.False(string.IsNullOrEmpty(r.Rejected[0].Detail));

            var o = world.Observe();                          // the valid first step must not have been queued
            Assert.Null(o.Self.Activity);
            Assert.Equal(0, Fx.Count(o.Self.Queued));
        }

        [Spec("W-PLAN-07", "plan and queue size limits (spec 5)")]
        public void SizeLimits()
        {
            var (world, _) = Fx.NewWorld();
            var six = Enumerable.Range(0, 6).Select(i => S.Idle("stand", null, 5)).ToArray();
            var r = world.Plan(S.Req(false, six));
            Assert.False(r.Accepted);
            Assert.Equal(Reasons.TooManySteps, r.Rejected[0].Reason);
            Assert.Equal(-1, r.Rejected[0].Index);

            var five = Enumerable.Range(0, 5).Select(i => S.Idle("stand", null, 10)).ToArray();
            Assert.True(world.Plan(S.Req(false, five)).Accepted);      // one starts at once, four stay queued
            var overflow = world.Plan(S.Req(false, five));             // 4 + 5 > 8
            Assert.False(overflow.Accepted);
            Assert.Equal(Reasons.TooManySteps, overflow.Rejected[0].Reason);
            Assert.True(world.Plan(S.Req(true, five)).Accepted);       // replace ignores what is queued

            var empty = world.Plan(S.Req(false));
            Assert.False(empty.Accepted);
            Assert.Equal(Reasons.InvalidParam, empty.Rejected[0].Reason);
        }

        [Spec("W-PLAN-08", "replace interrupts what can be interrupted and never what cannot (spec 5, 6.4)")]
        public void ReplaceSemantics()
        {
            var (world, clock) = Fx.NewWorld();
            Fx.Accept(world, S.Use("bookshelf_01", "read", 25));
            clock.AdvanceMinutes(1);
            Assert.Equal("read", world.Observe().Self.Activity.Verb);
            Fx.Accept(world, true, S.Idle("stand", null, 5));
            var o = world.Observe();
            Assert.Equal("idle", o.Self.Activity.Verb);
            Assert.Contains(string.Join("\n", o.Recent), "中断了read");

            var (world2, clock2) = Fx.NewWorld();
            Fx.Accept(world2, S.GoTo("window_01"));
            Assert.Equal("go_to", world2.Observe().Self.Activity.Verb);
            Fx.Accept(world2, true, S.Idle("sit", "sofa_01", 10));
            Assert.Equal("go_to", world2.Observe().Self.Activity.Verb);    // walking cannot be interrupted
            clock2.AdvanceMinutes(1);
            o = world2.Observe();
            Assert.Equal("idle", o.Self.Activity.Verb);
            Assert.Equal("sofa_01", o.Self.At);
        }

        [Spec("W-PLAN-09", "without replace a plan is appended behind the running one")]
        public void Append()
        {
            var (world, clock) = Fx.NewWorld();
            Fx.Accept(world, S.Idle("stand", null, 10));
            Fx.Accept(world, S.Emote("calm"));
            var o = world.Observe();
            Assert.Equal("idle", o.Self.Activity.Verb);
            Assert.Equal(1, o.Self.Queued.Count);
            clock.AdvanceMinutes(11);
            Assert.Equal("calm", world.Observe().Self.LastEmotion);
        }

        [Spec("W-PLAN-10", "idle needs a posture the place supports (spec 5.1)")]
        public void IdleRules()
        {
            void Rejected(PlanStep step, string reason)
            {
                var (world, _) = Fx.NewWorld();
                var r = world.Plan(S.Req(false, step));
                Assert.False(r.Accepted, "should be rejected: " + step.Posture + " at " + step.At);
                Assert.Equal(reason, r.Rejected[0].Reason);
            }
            void Accepted(PlanStep step)
            {
                var (world, _) = Fx.NewWorld();
                var r = world.Plan(S.Req(false, step));
                Assert.True(r.Accepted, Fx.Reasons(r));
            }

            Rejected(S.Idle("sit", null, 5), Reasons.InvalidParam);                    // sit needs an object
            Rejected(S.Idle("sit", "window_01", 5), Reasons.VerbNotSupported);         // a window cannot be sat on
            Rejected(S.Idle("lean", "sofa_01", 5), Reasons.VerbNotSupported);
            Rejected(S.Idle("sit", "nowhere", 5), Reasons.UnknownTarget);
            Rejected(S.Idle("stand", "nowhere", 5), Reasons.UnknownTarget);
            Rejected(S.Idle("dance", null, 5), Reasons.InvalidParam);

            Accepted(S.Idle("lie", "sofa_01", 5));
            Accepted(S.Idle("sitting", "sofa_01", 5));                                  // -ing forms are accepted
            Accepted(S.Idle("STAND", "window_area", 5));
            Accepted(S.Idle("stand", "window_01", 5));
            Accepted(S.Idle("stand", null, 5));
        }

        [Spec("W-PLAN-11", "look targets and holds are validated (spec 5.1)")]
        public void LookRules()
        {
            void Rejected(WorldConfig config, RoomDefinition room, PlanStep step, string reason)
            {
                var (world, _) = Fx.NewWorld(config, room);
                var r = world.Plan(S.Req(false, step));
                Assert.False(r.Accepted, "should be rejected: look " + step.Target);
                Assert.Equal(reason, r.Rejected[0].Reason);
            }

            Rejected(null, null, S.Look("nowhere"), Reasons.UnknownTarget);
            Rejected(null, null, S.Look("window_01", 20), Reasons.InvalidParam);
            Rejected(null, null, S.Look(null), Reasons.InvalidParam);
            Rejected(new WorldConfig { BystanderMode = true }, null, S.Look("observer"), Reasons.ObserverHidden);
            Rejected(new WorldConfig { BystanderMode = true }, null, S.Look("camera"), Reasons.ObserverHidden);
            var noCamera = Fx.Room();
            noCamera.Cameras = null;
            Rejected(null, noCamera, S.Look("camera"), Reasons.NoCamera);

            foreach (var target in new[] { "away", "observer", "camera", "window_01" })
            {
                var (world, _) = Fx.NewWorld();
                Assert.True(world.Plan(S.Req(false, S.Look(target, 3))).Accepted, "look " + target);
            }
        }

        [Spec("W-PLAN-12", "emote and say are validated (spec 5.1)")]
        public void EmoteAndSayRules()
        {
            void Rejected(PlanStep step)
            {
                var (world, _) = Fx.NewWorld();
                var r = world.Plan(S.Req(false, step));
                Assert.False(r.Accepted, "should be rejected: " + step.Type);
                Assert.Equal(Reasons.InvalidParam, r.Rejected[0].Reason);
            }

            Rejected(S.Emote(""));
            Rejected(S.Emote("   "));
            Rejected(S.Emote(new string('x', 25)));
            Rejected(S.Emote("calm", 1.5));
            Rejected(S.Say(""));
            Rejected(S.Say(new string('y', 201)));

            var (world2, _) = Fx.NewWorld();
            Assert.True(world2.Plan(S.Req(false, S.Emote(new string('x', 24), 1), S.Say(new string('y', 200)))).Accepted);
        }
    }
}
