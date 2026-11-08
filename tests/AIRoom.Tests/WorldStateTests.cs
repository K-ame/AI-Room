using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using AIRoom.Core;
using AIRoom.Host;

namespace AIRoom.Tests
{
    // Executable specification of docs/spec/world-core.md sections 11, 13 and R-CORE-2/3.
    // They fail with TODO until work package WP-01 is done.

    public sealed class WorldSnapshotTests
    {
        private static void Busy(World world, ManualClock clock)
        {
            world.SetObserverPresent(true);
            Fx.Accept(world, S.Use("bookshelf_01", "read", 25), S.Idle("sit", "sofa_01", 15), S.Emote("content"), S.Look("window_01", 4));
            world.Log("a note");
            clock.AdvanceMinutes(10);
            world.Tick();
        }

        [Spec("W-SNAP-01", "export then import gives an identical world that keeps behaving identically (spec 11)")]
        public void RoundTrip()
        {
            var (original, clockA) = Fx.NewWorld();
            Busy(original, clockA);
            var snapshot = original.ExportSnapshot();

            var (copy, clockB) = Fx.NewWorld();
            clockB.Now = clockA.Now;
            copy.ImportSnapshot(snapshot);
            Assert.Equal(Fx.ObserveJson(original), Fx.ObserveJson(copy));

            clockA.AdvanceMinutes(60);
            clockB.AdvanceMinutes(60);
            Assert.Equal(Fx.ObserveJson(original), Fx.ObserveJson(copy));
            Assert.Equal(JsonSerializer.Serialize(original.ExportSnapshot(), AirJson.Compact), JsonSerializer.Serialize(copy.ExportSnapshot(), AirJson.Compact));
        }

        [Spec("W-SNAP-02", "a snapshot survives JSON and a restart (spec 11, host-api 5)")]
        public void ThroughJson()
        {
            var (original, clockA) = Fx.NewWorld();
            Busy(original, clockA);
            var json = JsonSerializer.Serialize(original.ExportSnapshot(), AirJson.Indented);

            var (restored, clockB) = Fx.NewWorld();
            clockB.Now = clockA.Now;
            restored.ImportSnapshot(JsonSerializer.Deserialize<WorldSnapshot>(json, AirJson.Indented));
            Assert.Equal(Fx.ObserveJson(original), Fx.ObserveJson(restored));
        }

        [Spec("W-SNAP-03", "the export is a deep copy, and a snapshot of another room is refused (spec 11)")]
        public void DeepCopyAndRoomId()
        {
            var (world, clock) = Fx.NewWorld();
            Busy(world, clock);
            var snapshot = world.ExportSnapshot();
            var before = JsonSerializer.Serialize(snapshot, AirJson.Compact);
            clock.AdvanceMinutes(120);
            world.Tick();
            world.Log("later");
            Assert.Equal(before, JsonSerializer.Serialize(snapshot, AirJson.Compact));     // later changes do not leak into it

            var foreign = Fx.Clone(snapshot);
            foreign.RoomId = "some_other_room";
            Assert.Throws<ArgumentException>(() => world.ImportSnapshot(foreign));
        }
    }

    public sealed class WorldListenerTests
    {
        [Spec("W-LIST-01", "callbacks arrive in the fixed order of spec section 13")]
        public void CallbackOrder()
        {
            var (world, clock) = Fx.NewWorld();
            var listener = new RecordingListener();
            world.AddListener(listener);
            Fx.Accept(world, S.Use("cup_01", "drink"), S.Look("window_01", 3));
            clock.AdvanceMinutes(2);
            world.Tick();

            Assert.SequenceEqual(new[]
            {
                "start:drink",
                "state:cup_01.fill=empty",
                "finish:drink:False",
                "start:look",
                "gaze:window_01",
                "gaze:null",
                "finish:look:False"
            }, listener.Events);
        }

        [Spec("W-LIST-02", "an interrupted segment reports interrupted and changes no state")]
        public void Interrupted()
        {
            var (world, clock) = Fx.NewWorld();
            var listener = new RecordingListener();
            world.AddListener(listener);
            Fx.Accept(world, S.Use("cup_01", "drink", 5));
            clock.AdvanceMinutes(1);
            Fx.Accept(world, true, S.Emote("calm"));
            Assert.SequenceEqual(new[] { "start:drink", "finish:drink:True" }, listener.Events.Take(2));
            Assert.False(listener.Events.Any(e => e.StartsWith("state:")));
            Assert.Equal("half", Fx.Cup(world.Observe())["fill"]);
        }

        [Spec("W-LIST-03", "observer changes are reported, and removed listeners hear nothing")]
        public void ObserverAndRemoval()
        {
            var (world, _) = Fx.NewWorld();
            var kept = new RecordingListener();
            var removed = new RecordingListener();
            world.AddListener(kept);
            world.AddListener(removed);
            world.RemoveListener(removed);
            world.SetObserverPresent(true);
            world.SetObserverPresent(false);
            Assert.SequenceEqual(new[] { "observer:True", "observer:False" }, kept.Events);
            Assert.Equal(0, removed.Events.Count);
        }

        [Spec("W-LIST-04", "a listener may call back into the world without deadlock (R-CORE-3)")]
        public void Reentrancy()
        {
            var (world, clock) = Fx.NewWorld();
            var calls = 0;
            var listener = new RecordingListener();
            listener.OnEvent = e => { calls++; world.Observe(); world.Log("from listener"); };
            world.AddListener(listener);

            var work = Task.Run(() =>
            {
                Fx.Accept(world, S.Idle("stand", null, 1), S.Emote("calm"));
                clock.AdvanceMinutes(2);
                world.Tick();
            });
            Assert.True(work.Wait(TimeSpan.FromSeconds(10)), "deadlock: callbacks must run outside the lock");
            Assert.True(calls >= 2, "the listener should have been called");
        }

        [Spec("W-CONC-01", "concurrent use from several threads does not break anything (R-CORE-2)")]
        public void Concurrency()
        {
            var (world, clock) = Fx.NewWorld();
            world.AddListener(new RecordingListener());
            var errors = new ConcurrentQueue<Exception>();
            var tasks = Enumerable.Range(0, 4).Select(worker => Task.Run(() =>
            {
                try
                {
                    for (int n = 0; n < 300; n++)
                    {
                        world.Observe();
                        world.Plan(S.Req(n % 3 == 0, S.Idle("stand", null, 1), S.Emote("x")));
                        world.Tick();
                        world.DrainEvents();
                        world.SetObserverPresent(n % 2 == 0);
                        world.Log("n" + n);
                        world.ExportSnapshot();
                        if (worker == 0) clock.AdvanceMinutes(0.5);
                    }
                }
                catch (Exception ex)
                {
                    errors.Enqueue(ex);
                }
            })).ToArray();

            Assert.True(Task.WaitAll(tasks, TimeSpan.FromSeconds(30)), "timeout (deadlock?)");
            var first = errors.FirstOrDefault(e => e is NotImplementedException);
            if (first != null) throw first;
            Assert.Equal(0, errors.Count, errors.Count > 0 ? errors.First().ToString() : null);
        }
    }
}
