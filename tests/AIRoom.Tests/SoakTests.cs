using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using AIRoom.Core;
using AIRoom.Host;

namespace AIRoom.Tests
{
    /// <summary>
    /// Long-run and load checks.
    /// These use the Host's demo agent, which only calls World.Observe and World.Plan.
    /// </summary>
    public sealed class SoakTests
    {
        private sealed class Run : IDisposable
        {
            public readonly AirRoomHost Host;
            private readonly string _directory;

            public Run(int seed, DateTime start, WorldConfig config = null)
            {
                _directory = Path.Combine(Path.GetTempPath(), "airoom-soak-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(_directory);
                var clock = new ManualClock(start);
                Host = new AirRoomHost(new HostOptions
                {
                    RoomPath = Fx.RoomPath,
                    Port = 0,
                    DataDirectory = _directory,
                    TokenFile = Path.Combine(_directory, "token"),
                    StatePath = Path.Combine(_directory, "state.json"),
                    Persist = false,
                    WorldConfig = config,
                    MockAgent = true,
                    MockSeed = seed,
                    Clock = clock,
                    BackgroundTick = false,
                    Output = TextWriter.Null,
                });
                Host.Start();
                Clock = clock;
            }

            public ManualClock Clock { get; }

            public void AdvanceMinutes(double minutes)
            {
                Clock.AdvanceMinutes(minutes);
                Host.TickOnce();
            }

            public WorldSnapshot Snapshot()
            {
                return Host.World.ExportSnapshot();
            }

            public void Dispose()
            {
                try { Host.Dispose(); } catch (Exception) { }
                try { Directory.Delete(_directory, true); } catch (Exception) { }
            }
        }

        [Spec("S-LIFE-01", "8 simulated hours with the demo agent stay inside queue and log bounds")]
        public void EightHoursStayBounded()
        {
            using (var run = new Run(42, Fx.T0))
            {
                DateTime lastLogAt = DateTime.MinValue;
                for (int minute = 0; minute < 8 * 60; minute++)
                {
                    run.AdvanceMinutes(1);

                    var snapshot = run.Snapshot();
                    Assert.True(snapshot.Queue.Count <= run.Host.World.Config.MaxQueue,
                        "queue must stay <= MaxQueue at minute " + minute + ": " + snapshot.Queue.Count);
                    Assert.True(snapshot.Log.Count <= run.Host.World.Config.LogCapacity,
                        "log must stay <= LogCapacity at minute " + minute + ": " + snapshot.Log.Count);

                    for (int i = 1; i < snapshot.Log.Count; i++)
                    {
                        Assert.True(snapshot.Log[i].At >= snapshot.Log[i - 1].At,
                            "log timestamps must not go backwards inside a snapshot at minute " + minute);
                    }
                    if (snapshot.Log.Count > 0)
                    {
                        DateTime newest = snapshot.Log[snapshot.Log.Count - 1].At;
                        Assert.True(newest >= lastLogAt,
                            "the newest log entry must not go backwards: " + newest + " after " + lastLogAt);
                        lastLogAt = newest;
                    }
                }

                var end = run.Snapshot();
                Console.WriteLine("S-LIFE-01 queue=" + end.Queue.Count + " log=" + end.Log.Count
                    + " newest=" + (end.Log.Count == 0 ? "(none)" : end.Log[end.Log.Count - 1].At.ToString("s")));
                Assert.True(end.Log.Count > 0, "the demo agent should have left a life log");
            }
        }

        [Spec("S-DET-01", "the same seed gives byte-identical final snapshots")]
        public void SameSeedIsDeterministic()
        {
            string first = SerializedRun(7);
            string second = SerializedRun(7);
            Assert.Equal(first, second);
        }

        [Spec("S-MEM-01", "7 simulated days keep events, log and heap bounded (R-PERF-15)")]
        public void SevenDaysStayBounded()
        {
            using (var run = new Run(123, Fx.T0))
            {
                // Warm up JIT and fixed buffers before taking the memory baseline.
                for (int i = 0; i < 60; i++) run.AdvanceMinutes(1);

                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                long before = GC.GetTotalMemory(true);

                for (int minute = 0; minute < 7 * 24 * 60; minute++) run.AdvanceMinutes(1);

                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                long after = GC.GetTotalMemory(true);

                var events = run.Host.World.DrainEvents();
                var snapshot = run.Snapshot();

                Assert.True(events.Count <= 200, "pending events must be capped at 200: " + events.Count);
                Assert.True(snapshot.Log.Count <= run.Host.World.Config.LogCapacity,
                    "life log must stay capped: " + snapshot.Log.Count);

                long growth = after - before;
                Console.WriteLine("S-MEM-01 heap_growth=" + growth + " bytes events=" + events.Count
                    + " log=" + snapshot.Log.Count);
                Assert.True(growth < 20L * 1024 * 1024,
                    "heap growth over 7 days must stay under 20 MiB: " + growth + " bytes");
            }
        }

        [Spec("S-PERF-01", "measure Tick, Observe and Plan cost (R-PERF-14, 17)")]
        public void MeasureCost()
        {
            var (world, clock) = Fx.NewWorld();

            for (int i = 0; i < 100; i++)
            {
                clock.AdvanceMinutes(1);
                world.Tick();
                world.Observe();
            }

            const int samples = 500;
            var tick = new List<double>(samples);
            var observe = new List<double>(samples);
            var plan = new List<double>(samples);
            long tickAlloc = 0, observeAlloc = 0, planAlloc = 0;

            var step = new PlanStep { Type = StepTypes.Emote, Emotion = "calm" };
            var request = new PlanRequest
            {
                Steps = new List<PlanStep> { step },
                Replace = true,
            };

            var watch = new Stopwatch();
            for (int i = 0; i < samples; i++)
            {
                clock.AdvanceMinutes(1);
                long a0 = GC.GetAllocatedBytesForCurrentThread();
                watch.Restart();
                world.Tick();
                watch.Stop();
                tick.Add(watch.Elapsed.TotalMilliseconds);
                tickAlloc += GC.GetAllocatedBytesForCurrentThread() - a0;

                a0 = GC.GetAllocatedBytesForCurrentThread();
                watch.Restart();
                world.Observe();
                watch.Stop();
                observe.Add(watch.Elapsed.TotalMilliseconds);
                observeAlloc += GC.GetAllocatedBytesForCurrentThread() - a0;

                a0 = GC.GetAllocatedBytesForCurrentThread();
                watch.Restart();
                world.Plan(request);
                watch.Stop();
                plan.Add(watch.Elapsed.TotalMilliseconds);
                planAlloc += GC.GetAllocatedBytesForCurrentThread() - a0;
            }

            string observeJson = Fx.ObserveJson(world);
            double tokens = Fx.EstimateTokens(observeJson);

            Console.WriteLine("S-PERF-01 tick    mean=" + Micros(Mean(tick)) + " p99=" + Micros(P99(tick))
                + " alloc=" + (tickAlloc / samples) + " B/call");
            Console.WriteLine("S-PERF-01 observe mean=" + Micros(Mean(observe)) + " p99=" + Micros(P99(observe))
                + " alloc=" + (observeAlloc / samples) + " B/call");
            Console.WriteLine("S-PERF-01 plan    mean=" + Micros(Mean(plan)) + " p99=" + Micros(P99(plan))
                + " alloc=" + (planAlloc / samples) + " B/call");
            Console.WriteLine("S-PERF-01 observe tokens ~= " + tokens.ToString("F0") + " (budget 600), json=" + observeJson.Length + " chars");
        }

        private static string SerializedRun(int seed)
        {
            using (var run = new Run(seed, Fx.T0))
            {
                for (int minute = 0; minute < 8 * 60; minute++) run.AdvanceMinutes(1);
                return JsonSerializer.Serialize(run.Snapshot(), AirJson.Compact);
            }
        }

        private static string Micros(double milliseconds)
        {
            return (milliseconds * 1000).ToString("F2") + " us";
        }

        private static double Mean(List<double> values)
        {
            return values.Count == 0 ? 0 : values.Sum() / values.Count;
        }

        private static double P99(List<double> values)
        {
            if (values.Count == 0) return 0;
            var sorted = values.OrderBy(x => x).ToList();
            int index = (int)Math.Ceiling(0.99 * sorted.Count) - 1;
            return sorted[Math.Max(0, Math.Min(sorted.Count - 1, index))];
        }
    }
}
