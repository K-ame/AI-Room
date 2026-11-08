using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using AIRoom.Core;
using AIRoom.Host;

namespace AIRoom.Tests
{
    // Executable specification of docs/spec/world-core.md sections 4, 7, 8, 9.5, 10 and R-CAM.
    // They fail with TODO until work package WP-01 is done.

    public sealed class WorldTimeTests
    {
        [Spec("W-TIME-01", "a huge time jump gives the same result as stepping minute by minute (R-TIME-1)")]
        public void LargeJump()
        {
            var steps = new[] { S.Use("bookshelf_01", "read", 25), S.Idle("sit", "sofa_01", 15), S.Emote("content") };

            var (jumped, clockA) = Fx.NewWorld();
            Fx.Accept(jumped, steps);
            clockA.AdvanceMinutes(8 * 60);
            jumped.Tick();

            var (stepped, clockB) = Fx.NewWorld();
            Fx.Accept(stepped, steps);
            for (int i = 0; i < 8 * 60; i++)
            {
                clockB.AdvanceMinutes(1);
                stepped.Tick();
            }

            var a = jumped.ExportSnapshot();
            var b = stepped.ExportSnapshot();
            Assert.Equal(3, a.Log.Count(e => e.Kind == "auto"));
            Assert.SequenceEqual(a.Log.Select(e => e.Text), b.Log.Select(e => e.Text));
            Assert.SequenceEqual(a.Log.Select(e => e.At.Ticks), b.Log.Select(e => e.At.Ticks));
            Assert.Equal(JsonSerializer.Serialize(a.Self, AirJson.Compact), JsonSerializer.Serialize(b.Self, AirJson.Compact));

            var finished = jumped.DrainEvents().Single(e => e.Event == "activity_finished");
            var expectedEnd = Fx.T0.AddSeconds(Fx.Walk(Fx.DeskSeat, Fx.ShelfFront)).AddMinutes(25)
                                   .AddSeconds(Fx.Walk(Fx.ShelfFront, Fx.SofaSeat)).AddMinutes(15);
            Assert.Near(0, (finished.At - expectedEnd).TotalSeconds, 1.0);
        }

        [Spec("W-TIME-02", "a clock that goes backwards is ignored (R-TIME)")]
        public void ClockBackwards()
        {
            var (world, clock) = Fx.NewWorld();
            Fx.Accept(world, S.Idle("stand", null, 10));
            clock.AdvanceMinutes(5);
            world.Tick();
            clock.Now = clock.Now.AddMinutes(-3);
            var o = world.Observe();                               // must not throw
            Assert.Equal("idle", o.Self.Activity.Verb);
            clock.Now = clock.Now.AddMinutes(30);
            Assert.Null(world.Observe().Self.Activity);
        }

        [Spec("W-TIME-03", "the same inputs give byte-identical output (R-CORE-1)")]
        public void Deterministic()
        {
            string Run()
            {
                var (world, clock) = Fx.NewWorld();
                world.SetObserverPresent(true);
                Fx.Accept(world, S.Use("bookshelf_01", "read", 25), S.Idle("lie", "sofa_01", 15), S.Emote("content"), S.Look("window_01", 4));
                clock.AdvanceMinutes(30);
                world.Log("note");
                clock.AdvanceMinutes(20);
                return Fx.ObserveJson(world) + JsonSerializer.Serialize(world.ExportSnapshot(), AirJson.Compact);
            }

            Assert.Equal(Run(), Run());
        }

        [Spec("W-TIME-04", "a restarted world abandons the missed plan and resumes at the local clock (R-TIME-4)")]
        public void ResumeAfterDowntime()
        {
            var (source, _) = Fx.NewWorld();
            Fx.Accept(source, S.Use("bookshelf_01", "read", 25), S.Idle("sit", "sofa_01", 15), S.Emote("content"));
            var snapshot = source.ExportSnapshot();

            var (restored, clock) = Fx.NewWorld();
            clock.Now = Fx.T0.AddHours(8);
            restored.ImportSnapshot(snapshot);
            restored.AbandonPlan();

            var o = restored.Observe();
            Assert.Null(o.Self.Activity);
            Assert.Equal("standing", o.Self.Posture);

            var resumed = restored.ExportSnapshot();
            Assert.Equal(clock.Now, resumed.Cursor);
            Assert.Null(resumed.Current);
            Assert.Equal(0, resumed.Queue.Count);
            Assert.Equal(0, resumed.Pending.Count);
            Assert.False(restored.DrainEvents().Any(e => e.Event == "activity_finished"),
                "the abandoned plan must not finish");
        }

        [Spec("W-DAYPART-01", "daypart boundaries (spec 9.1)")]
        public void DaypartBoundaries()
        {
            var cases = new[]
            {
                ("04:59", "night"), ("05:00", "morning"), ("10:59", "morning"), ("11:00", "afternoon"),
                ("16:59", "afternoon"), ("17:00", "evening"), ("20:59", "evening"), ("21:00", "night")
            };
            foreach (var (time, expected) in cases)
            {
                var parts = time.Split(':');
                var start = new DateTime(2026, 11, 3, int.Parse(parts[0]), int.Parse(parts[1]), 0);
                var (world, _) = Fx.NewWorld(start: start);
                Assert.Equal(expected, world.Observe().Time.Daypart, time);
            }
        }

        [Spec("W-HINT-01", "next_wake_hint_min follows what is queued, clamped to the configured range (spec 9.5)")]
        public void WakeHint()
        {
            int Hint(double? idleMinutes)
            {
                var (world, _) = Fx.NewWorld();
                if (idleMinutes.HasValue) Fx.Accept(world, S.Idle("stand", null, idleMinutes));
                return world.Observe().NextWakeHintMin;
            }

            Assert.Equal(10, Hint(null));        // idle: the default
            Assert.Equal(12, Hint(12));
            Assert.Equal(5, Hint(3));            // clamped up
            Assert.Equal(60, Hint(120));         // clamped down
        }
    }

    public sealed class WorldEventLogTests
    {
        [Spec("W-EVT-01", "activity_finished fires once when the plan is done, and events are throttled (spec 8)")]
        public void ActivityFinished()
        {
            var (world, clock) = Fx.NewWorld();
            Fx.Accept(world, S.Idle("stand", null, 5));
            clock.AdvanceMinutes(6);
            var events = world.DrainEvents();
            var finished = events.Where(e => e.Event == "activity_finished").ToList();
            Assert.Equal(1, finished.Count);
            Assert.Near(0, (finished[0].At - Fx.T0.AddMinutes(5)).TotalSeconds, 1.0);
            Assert.Contains(JsonSerializer.Serialize(finished[0], AirJson.Compact), "\"activity\":\"idle\"");
            Assert.Equal(0, world.DrainEvents().Count);                // draining empties the outbox

            Fx.Accept(world, S.Idle("stand", null, 0.5));              // finishes less than 5 minutes after the previous event
            clock.AdvanceMinutes(1);
            Assert.Equal(0, world.DrainEvents().Count(e => e.Event == "activity_finished"));
        }

        [Spec("W-EVT-02", "daypart_changed fires once per jump (spec 8)")]
        public void DaypartChanged()
        {
            var (world, clock) = Fx.NewWorld();
            clock.AdvanceMinutes(380);                                 // 22:40 + 6h20 = 05:00 next day
            var events = world.DrainEvents();
            var changed = events.Single(e => e.Event == "daypart_changed");
            Assert.Contains(JsonSerializer.Serialize(changed.Digest, AirJson.Compact), "\"daypart\":\"morning\"");
            Assert.Equal("morning", world.Observe().Time.Daypart);
        }

        [Spec("W-EVT-03", "pending events are capped (spec 8)")]
        public void PendingEventsAreCapped()
        {
            var config = new WorldConfig { EventMinIntervalMin = 0, EventMaxPerHour = 100000 };
            var (world, clock) = Fx.NewWorld(config);
            for (int i = 0; i < 500; i++)
            {
                world.SetObserverPresent(true);
                clock.AdvanceMinutes(1);
                world.SetObserverPresent(false);
                clock.AdvanceMinutes(1);
            }
            Assert.True(world.DrainEvents().Count <= 200, "at most 200 pending events are kept");
        }

        [Spec("W-LOG-01", "agent notes are trimmed, truncated and kept apart from automatic entries (spec 7)")]
        public void AgentNotes()
        {
            var (world, _) = Fx.NewWorld();
            world.Log("   ");
            world.Log("  hello  ");
            world.Log(new string('x', 500));
            var notes = world.ExportSnapshot().Log.Where(e => e.Kind == "agent").ToList();
            Assert.Equal(2, notes.Count);
            Assert.Equal("hello", notes[0].Text);
            Assert.Equal(200, notes[1].Text.Length);
            Assert.Contains(string.Join("\n", world.Observe().Recent), "hello");
        }

        [Spec("W-OBSV-01", "the observer arriving and leaving (spec 10)")]
        public void ObserverToggle()
        {
            var (world, clock) = Fx.NewWorld();
            world.SetObserverPresent(true);
            world.SetObserverPresent(true);                            // no change: no second event or log line
            clock.AdvanceMinutes(5);
            var o = world.Observe();
            Assert.True(o.Observer.Present);
            Assert.Equal(5, o.Observer.SinceMin.Value);
            Assert.Contains(string.Join("\n", o.Recent), "观察者来了");

            world.SetObserverPresent(false);
            o = world.Observe();
            Assert.False(o.Observer.Present);
            Assert.Null(o.Observer.SinceMin);
            Assert.Contains(string.Join("\n", o.Recent), "观察者离开了");

            var events = world.DrainEvents().Where(e => e.Event.StartsWith("observer_")).Select(e => e.Event).ToList();
            Assert.SequenceEqual(new[] { "observer_arrived", "observer_left" }, events);
        }
    }

    public sealed class WorldCameraTests
    {
        [Spec("W-CAM-01", "approach_camera is refused when it makes no sense (spec 5.1)")]
        public void Refusals()
        {
            var (absent, _) = Fx.NewWorld();
            var r = absent.Plan(S.Req(false, S.Approach()));
            Assert.Equal(Reasons.ObserverAbsent, r.Rejected[0].Reason);

            var (hidden, _) = Fx.NewWorld(new WorldConfig { BystanderMode = true });
            hidden.SetObserverPresent(true);
            Assert.Equal(Reasons.ObserverHidden, hidden.Plan(S.Req(false, S.Approach())).Rejected[0].Reason);

            var room = Fx.Room();
            room.Cameras = null;
            var (noCamera, _) = Fx.NewWorld(room: room);
            noCamera.SetObserverPresent(true);
            Assert.Equal(Reasons.NoCamera, noCamera.Plan(S.Req(false, S.Approach())).Rejected[0].Reason);

            var (world, _) = Fx.NewWorld();
            world.SetObserverPresent(true);
            Assert.Equal(Reasons.InvalidParam, world.Plan(S.Req(false, S.Approach(30))).Rejected[0].Reason);
        }

        [Spec("W-CAM-02", "the whole approach: walk, hold, cool down (spec 5.1 R-CAM-1, 6.2, 9.4)")]
        public void FullApproach()
        {
            var (world, clock) = Fx.NewWorld();
            world.SetObserverPresent(true);
            var o = world.Observe();
            Assert.True(o.Observer.Present);
            Assert.Equal(0, o.Observer.SinceMin.Value);
            Assert.True(o.Camera.Approachable);

            double walk = Fx.Walk(Fx.DeskSeat, Fx.CameraPoint);
            Fx.Accept(world, S.Approach(4));
            clock.Advance(TimeSpan.FromSeconds(walk / 2));
            Assert.Equal("go_to", world.Observe().Self.Activity.Verb);

            clock.Advance(TimeSpan.FromSeconds(walk / 2 + 1));         // the hold has started
            o = world.Observe();
            Assert.Equal("approach_camera", o.Self.Activity.Verb);
            Assert.Equal("cam_main", o.Self.Activity.Object);
            Assert.False(o.Self.Activity.Interruptible);
            Assert.Equal("cam_main", o.Self.At);
            Assert.Near(0, (world.ExportSnapshot().LastCameraApproach.Value - Fx.T0.AddSeconds(walk)).TotalSeconds, 0.5);

            clock.Advance(TimeSpan.FromSeconds(10));
            o = world.Observe();
            Assert.Null(o.Self.Activity);
            Assert.False(o.Camera.Approachable);                       // cooling down
            var again = world.Plan(S.Req(false, S.Approach(4)));
            Assert.False(again.Accepted);
            Assert.Equal(Reasons.Cooldown, again.Rejected[0].Reason);

            clock.AdvanceMinutes(91);
            Assert.True(world.Observe().Camera.Approachable);
            Assert.True(world.Plan(S.Req(false, S.Approach(4))).Accepted);
        }

        [Spec("W-CAM-03", "only one approach per plan or queue (spec R-CAM-1)")]
        public void OnePerPlan()
        {
            var (world, _) = Fx.NewWorld();
            world.SetObserverPresent(true);
            var r = world.Plan(S.Req(false, S.Approach(4), S.Idle("stand", null, 5), S.Approach(4)));
            Assert.False(r.Accepted);
            Assert.Equal(2, r.Rejected[0].Index);
            Assert.Equal(Reasons.Cooldown, r.Rejected[0].Reason);

            var (world2, _) = Fx.NewWorld();
            world2.SetObserverPresent(true);
            Fx.Accept(world2, S.Idle("stand", null, 10), S.Approach(4));
            var second = world2.Plan(S.Req(false, S.Approach(4)));      // one is already queued
            Assert.Equal(Reasons.Cooldown, second.Rejected[0].Reason);
        }

        [Spec("W-CAM-04", "a queued approach is dropped when the observer has left (spec 6.5)")]
        public void SkippedWhenObserverLeft()
        {
            var (world, clock) = Fx.NewWorld();
            world.SetObserverPresent(true);
            Fx.Accept(world, S.Idle("stand", null, 10), S.Approach(4));
            clock.AdvanceMinutes(1);
            world.SetObserverPresent(false);
            clock.AdvanceMinutes(11);

            var o = world.Observe();
            Assert.Null(o.Self.Activity);
            Assert.Equal(0, Fx.Count(o.Self.Queued));
            Assert.Contains(string.Join("\n", o.Recent), "取消了走近镜头");
            Assert.Null(world.ExportSnapshot().LastCameraApproach);
        }

        [Spec("W-CAM-05", "the cooldown can be switched off, but one per plan still holds (spec R-CAM-1)")]
        public void CooldownDisabled()
        {
            var (world, clock) = Fx.NewWorld(new WorldConfig { CameraCooldownMin = 0 });
            world.SetObserverPresent(true);
            Fx.Accept(world, S.Approach(2));
            clock.AdvanceMinutes(1);
            Assert.Null(world.Observe().Self.Activity);
            Assert.True(world.Observe().Camera.Approachable);
            Fx.Accept(world, S.Approach(2));                            // accepted straight away

            var twice = world.Plan(S.Req(true, S.Approach(2), S.Approach(2)));
            Assert.False(twice.Accepted);
        }
    }
}
