using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AIRoom.Core;
using AIRoom.Host;

namespace AIRoom.Tests
{
    // Executable specification of docs/spec/agent-wake.md (WP-16).

    internal sealed class WakeCall
    {
        public DateTime At;
        public string Payload;
    }

    internal sealed class FakeWakeRunner
    {
        private readonly ManualClock _clock;
        private readonly ConcurrentQueue<WakeCall> _calls = new ConcurrentQueue<WakeCall>();
        private int _count;

        public FakeWakeRunner(ManualClock clock)
        {
            _clock = clock;
        }

        public Func<string, CommandResult> Respond = payload => new CommandResult
        {
            Started = true,
            ExitCode = 0,
            StandardOutput = "",
            StandardError = ""
        };

        public int Count
        {
            get { return Volatile.Read(ref _count); }
        }

        public CommandResult Run(string command, string payload, TimeSpan timeout, CancellationToken cancellationToken)
        {
            var result = Respond(payload);
            Interlocked.Increment(ref _count);
            _calls.Enqueue(new WakeCall { At = _clock.Now, Payload = payload });
            return result;
        }

        public WakeCall Next(int timeoutMs = 10000)
        {
            WakeCall call;
            if (_calls.TryDequeue(out call)) return call;

            var watch = Stopwatch.StartNew();
            while (watch.ElapsedMilliseconds < timeoutMs && _calls.IsEmpty)
                Thread.Sleep(10);
            return _calls.TryDequeue(out call) ? call : null;
        }

        public bool WaitCount(int expected, int timeoutMs = 10000)
        {
            var watch = Stopwatch.StartNew();
            while (watch.ElapsedMilliseconds < timeoutMs)
            {
                if (Count >= expected) return true;
                Thread.Sleep(10);
            }
            return Count >= expected;
        }
    }

    public sealed class HostWakeTests
    {
        private static void WaitIdle(HostHarness h)
        {
            Assert.True(h.Host.WakeScheduler.WaitForIdle(10000), "the wake run should finish");
        }

        private static JsonDocument Parse(WakeCall call)
        {
            Assert.True(call != null, "a wake command should have run");
            return JsonDocument.Parse(call.Payload);
        }

        private static List<string> EventNamesOf(JsonDocument doc)
        {
            var names = new List<string>();
            foreach (var element in doc.RootElement.GetProperty("events").EnumerateArray())
                names.Add(element.GetProperty("event").GetString());
            return names;
        }

        [Spec("H-WAKE-01", "several triggers inside the five second window start one command (R-WAKE-1)")]
        public async Task CoalescesEvents()
        {
            var clock = new ManualClock(Fx.T0);
            var runner = new FakeWakeRunner(clock);
            using (var h = HostHarness.Start(o =>
            {
                o.WakeCommand = "fake-wake";
                o.WakeRunner = runner.Run;
                o.WakeIntervalMin = 60;
                o.WakeMinGapS = 0;
                o.Clock = clock;
            }))
            {
                await h.Post("/observer", "{\"present\":true}");
                await h.Post("/observer", "{\"present\":false}");
                h.Host.TickOnce();
                clock.Advance(TimeSpan.FromSeconds(4));
                h.Host.TickOnce();
                Assert.Equal(0, runner.Count);                       // still inside the window

                clock.Advance(TimeSpan.FromSeconds(1));
                h.Host.TickOnce();
                Assert.True(runner.WaitCount(1), "the coalesced window should start one command");
                WaitIdle(h);

                var call = runner.Next();
                using (var doc = Parse(call))
                {
                    Assert.Equal("events", doc.RootElement.GetProperty("wake").GetString());
                    Assert.Equal(2, EventNamesOf(doc).Count);
                }
                Assert.Equal(1, runner.Count);
                Assert.False(runner.Next(300) != null, "one window must not start a second command");

                var events = await h.Send(System.Net.Http.HttpMethod.Get, "/events");
                Assert.NotContains(events.Body, "observer_arrived");   // the wake scheduler consumes the stream
            }
        }

        [Spec("H-WAKE-02", "the payload preserves event order and never contains the token (R-WAKE-2, R-SEC-7)")]
        public async Task PayloadOrderAndNoToken()
        {
            var dir = Path.Combine(Path.GetTempPath(), "airoom-wake-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var payloadPath = Path.Combine(dir, "payload.json");
            try
            {
                using (var h = HostHarness.Start(o =>
                {
                    o.WakeCommand = CopyStdinCommand(payloadPath);
                    o.WakeIntervalMin = 60;
                    o.WakeMinGapS = 0;
                    o.WakeTimeoutS = 15;
                }))
                {
                    await h.Post("/observer", "{\"present\":true}");
                    await h.Post("/observer", "{\"present\":false}");
                    h.Host.TickOnce();
                    h.Clock.Advance(TimeSpan.FromSeconds(6));
                    h.Host.TickOnce();

                    Assert.True(WaitForFile(payloadPath, 15000), "the wake command should receive the payload on stdin");
                    var json = File.ReadAllText(payloadPath);
                    using (var doc = JsonDocument.Parse(json))
                    {
                        Assert.Equal("events", doc.RootElement.GetProperty("wake").GetString());
                        Assert.False(doc.RootElement.GetProperty("truncated").GetBoolean());
                        var names = EventNamesOf(doc);
                        Assert.Equal(2, names.Count);
                        Assert.Equal(EventNames.ObserverArrived, names[0]);
                        Assert.Equal(EventNames.ObserverLeft, names[1]);
                        Assert.False(json.Contains(h.Host.Token), "the payload must never contain the bearer token");
                    }
                }
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        [Spec("H-WAKE-07", "a wake command path containing spaces is not split by cmd /s /c (R-WAKE-1)")]
        public void CommandPathWithSpaces()
        {
            if (!OperatingSystem.IsWindows()) return;

            var dir = Path.Combine(Path.GetTempPath(), "airoom wake " + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var script = Path.Combine(dir, "wake.cmd");
            var payload = "{\"path_with_spaces\":true}";
            File.WriteAllText(script, "@echo off\r\nfindstr .\r\n", Encoding.ASCII);
            try
            {
                CommandResult result = CommandProcess.Run(script, payload, TimeSpan.FromSeconds(15));
                Assert.True(result.Started, "the command should start");
                Assert.Equal(0, result.ExitCode);
                Assert.Contains(result.StandardOutput, "path_with_spaces");
                Assert.False(result.StandardError.Contains("is not recognized"), result.StandardError);
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        [Spec("H-WAKE-03", "failure backoff keeps events and the world keeps advancing (R-WAKE-6)")]
        public async Task FailureBackoff()
        {
            var clock = new ManualClock(Fx.T0);
            var runner = new FakeWakeRunner(clock);
            var calls = 0;
            runner.Respond = payload =>
            {
                calls++;
                if (calls == 1) return new CommandResult { Started = true, TimedOut = true, ExitCode = -1 };
                return new CommandResult { Started = true, ExitCode = 0 };
            };

            using (var h = HostHarness.Start(o =>
            {
                o.WakeCommand = "fake-wake";
                o.WakeRunner = runner.Run;
                o.WakeIntervalMin = 60;
                o.WakeMinGapS = 10;
                o.Clock = clock;
            }))
            {
                await h.Post("/observer", "{\"present\":true}");
                h.Host.TickOnce();
                clock.Advance(TimeSpan.FromSeconds(6));
                h.Host.TickOnce();
                Assert.True(runner.WaitCount(1), "the first wake should run");
                WaitIdle(h);
                var failed = runner.Next();
                Assert.True(failed != null);

                clock.Advance(TimeSpan.FromSeconds(8));             // 2 s short of the 10 s backoff
                h.Host.TickOnce();
                Assert.Equal(1, runner.Count);
                Assert.False(runner.Next(300) != null, "the retry must respect the failure backoff");

                await h.Post("/plan", "{\"steps\":[{\"type\":\"idle\",\"posture\":\"stand\",\"duration_min\":1}]}");
                clock.AdvanceMinutes(2);
                h.Host.TickOnce();                                  // the world finishes the plan while the wake retries
                Assert.True(runner.WaitCount(2), "the backoff should expire and retry");
                WaitIdle(h);

                var retry = runner.Next();
                Assert.Contains(retry.Payload, EventNames.ActivityFinished);
                Assert.Contains(retry.Payload, EventNames.ObserverArrived);
            }

            // A non-zero exit is the other failure shape from the same specification.
            var clock2 = new ManualClock(Fx.T0);
            var exitRunner = new FakeWakeRunner(clock2);
            exitRunner.Respond = payload => new CommandResult { Started = true, ExitCode = 1 };
            using (var h = HostHarness.Start(o =>
            {
                o.WakeCommand = "fake-wake";
                o.WakeRunner = exitRunner.Run;
                o.WakeIntervalMin = 60;
                o.WakeMinGapS = 10;
                o.Clock = clock2;
            }))
            {
                await h.Post("/observer", "{\"present\":true}");
                h.Host.TickOnce();
                clock2.Advance(TimeSpan.FromSeconds(6));
                h.Host.TickOnce();
                Assert.True(exitRunner.WaitCount(1));
                WaitIdle(h);

                clock2.Advance(TimeSpan.FromSeconds(9));
                h.Host.TickOnce();
                Assert.Equal(1, exitRunner.Count);

                clock2.Advance(TimeSpan.FromSeconds(1));
                h.Host.TickOnce();
                Assert.True(exitRunner.WaitCount(2), "a non-zero exit should back off and retry");
            }

            Assert.Equal(TimeSpan.FromSeconds(10), AgentWakeScheduler.FailureDelay(1));
            Assert.Equal(TimeSpan.FromSeconds(30), AgentWakeScheduler.FailureDelay(2));
            Assert.Equal(TimeSpan.FromMinutes(2), AgentWakeScheduler.FailureDelay(3));
            Assert.Equal(TimeSpan.FromMinutes(5), AgentWakeScheduler.FailureDelay(4));
            Assert.Equal(TimeSpan.FromMinutes(15), AgentWakeScheduler.FailureDelay(5));
            Assert.Equal(TimeSpan.FromMinutes(30), AgentWakeScheduler.FailureDelay(6));
        }

        [Spec("H-WAKE-04", "the minimum gap delays even an event wake (R-WAKE-4)")]
        public async Task MinimumGap()
        {
            var clock = new ManualClock(Fx.T0);
            var runner = new FakeWakeRunner(clock);
            using (var h = HostHarness.Start(o =>
            {
                o.WakeCommand = "fake-wake";
                o.WakeRunner = runner.Run;
                o.WakeIntervalMin = 60;
                o.WakeMinGapS = 60;
                o.Clock = clock;
            }))
            {
                await h.Post("/observer", "{\"present\":true}");
                h.Host.TickOnce();
                clock.Advance(TimeSpan.FromSeconds(6));
                h.Host.TickOnce();
                Assert.True(runner.WaitCount(1));
                WaitIdle(h);
                var first = runner.Next();

                await h.Post("/observer", "{\"present\":false}");
                h.Host.TickOnce();
                clock.Advance(TimeSpan.FromSeconds(6));             // 12 s after the first dispatch
                h.Host.TickOnce();
                Assert.Equal(1, runner.Count);
                Assert.False(runner.Next(300) != null, "the minimum gap must delay the next wake");

                clock.Advance(TimeSpan.FromSeconds(54));            // exactly 60 s after the first dispatch
                h.Host.TickOnce();
                Assert.True(runner.WaitCount(2));
                WaitIdle(h);
                var second = runner.Next();
                Assert.True((second.At - first.At) >= TimeSpan.FromSeconds(60));
            }
        }

        [Spec("H-WAKE-04", "the hourly cap drops idle heartbeats but keeps event triggers (R-WAKE-4)")]
        public async Task HourlyCap()
        {
            var clock = new ManualClock(Fx.T0);
            var runner = new FakeWakeRunner(clock);
            using (var h = HostHarness.Start(o =>
            {
                o.WakeCommand = "fake-wake";
                o.WakeRunner = runner.Run;
                o.WakeIntervalMin = 12;
                o.WakeMinGapS = 0;
                o.WakeMaxPerHour = 1;
                o.Clock = clock;
            }))
            {
                await h.Post("/observer", "{\"present\":true}");
                h.Host.TickOnce();
                clock.Advance(TimeSpan.FromSeconds(6));
                h.Host.TickOnce();
                Assert.True(runner.WaitCount(1));
                WaitIdle(h);
                var first = runner.Next();

                // An idle heartbeat inside the hour is skipped, not queued.
                clock.Advance(TimeSpan.FromMinutes(12));
                h.Host.TickOnce();
                clock.Advance(TimeSpan.FromSeconds(6));
                h.Host.TickOnce();
                Assert.Equal(1, runner.Count);

                // An observer change is kept for the next hour window.
                await h.Post("/observer", "{\"present\":false}");
                h.Host.TickOnce();
                clock.Advance(TimeSpan.FromSeconds(6));
                h.Host.TickOnce();
                Assert.Equal(1, runner.Count);

                var wait = first.At + TimeSpan.FromHours(1) - clock.Now + TimeSpan.FromSeconds(1);
                clock.Advance(wait);
                h.Host.TickOnce();
                Assert.True(runner.WaitCount(2), "the retained event trigger should wake once the hour frees");
                WaitIdle(h);
                Assert.True((runner.Next().At - first.At) >= TimeSpan.FromHours(1));
            }
        }

        [Spec("H-WAKE-05", "three empty heartbeats double the interval; events restore it (R-WAKE-5)")]
        public async Task IdleBackoff()
        {
            var clock = new ManualClock(Fx.T0);
            var runner = new FakeWakeRunner(clock);
            using (var h = HostHarness.Start(o =>
            {
                o.WakeCommand = "fake-wake";
                o.WakeRunner = runner.Run;
                o.WakeIntervalMin = 1;
                o.WakeMinGapS = 0;
                o.WakeMaxPerHour = 0;
                o.Clock = clock;
            }))
            {
                var beats = new List<DateTime>();
                for (int i = 0; i < 3; i++)
                {
                    clock.AdvanceMinutes(1);
                    h.Host.TickOnce();
                    clock.Advance(TimeSpan.FromSeconds(5));
                    h.Host.TickOnce();
                    Assert.True(runner.WaitCount(i + 1), "heartbeat " + (i + 1) + " should wake");
                    WaitIdle(h);
                    var call = runner.Next();
                    using (var doc = Parse(call))
                        Assert.Equal("heartbeat", doc.RootElement.GetProperty("wake").GetString());
                    beats.Add(call.At);
                }
                Assert.True((beats[1] - beats[0]) >= TimeSpan.FromMinutes(1));
                Assert.True((beats[2] - beats[1]) >= TimeSpan.FromMinutes(1));

                // After the third empty beat the interval is 2 minutes: 1 minute is too early.
                clock.AdvanceMinutes(1);
                h.Host.TickOnce();
                clock.Advance(TimeSpan.FromSeconds(5));
                h.Host.TickOnce();
                Assert.Equal(3, runner.Count);

                clock.AdvanceMinutes(1);
                h.Host.TickOnce();
                clock.Advance(TimeSpan.FromSeconds(5));
                h.Host.TickOnce();
                Assert.True(runner.WaitCount(4), "the doubled interval should fire after two minutes");
                WaitIdle(h);
                var slow = runner.Next();
                Assert.True((slow.At - beats[2]) >= TimeSpan.FromMinutes(2));

                // An event resets the interval to the configured minute.
                await h.Post("/observer", "{\"present\":true}");
                h.Host.TickOnce();
                clock.Advance(TimeSpan.FromSeconds(5));
                h.Host.TickOnce();
                Assert.True(runner.WaitCount(5), "the observer event should wake");
                WaitIdle(h);
                var eventWake = runner.Next();

                clock.AdvanceMinutes(1);
                h.Host.TickOnce();
                clock.Advance(TimeSpan.FromSeconds(5));
                h.Host.TickOnce();
                Assert.True(runner.WaitCount(6), "events restore the default heartbeat interval");
                WaitIdle(h);
                Assert.True((runner.Next().At - eventWake.At) < TimeSpan.FromMinutes(2));
            }
        }

        [Spec("H-WAKE-06", "buffer overflow drops the oldest event and sets truncated (R-WAKE-7)")]
        public async Task BufferOverflow()
        {
            var clock = new ManualClock(Fx.T0);
            var runner = new FakeWakeRunner(clock);
            using (var h = HostHarness.Start(o =>
            {
                o.WakeCommand = "fake-wake";
                o.WakeRunner = runner.Run;
                o.WakeIntervalMin = 60;
                o.WakeMinGapS = 0;
                o.Clock = clock;
            }))
            {
                var events = new List<WorldEvent>();
                for (int i = 0; i < AgentWakeScheduler.BufferCapacity + 50; i++)
                {
                    events.Add(new WorldEvent
                    {
                        Event = "test_event_" + i,
                        At = Fx.T0,
                        Digest = new Dictionary<string, object>()
                    });
                }
                h.Host.WakeScheduler.OnEvents(events);
                clock.Advance(TimeSpan.FromSeconds(5));
                h.Host.TickOnce();
                Assert.True(runner.WaitCount(1));
                WaitIdle(h);

                using (var doc = Parse(runner.Next()))
                {
                    Assert.True(doc.RootElement.GetProperty("truncated").GetBoolean(), "overflow must set truncated");
                    var array = doc.RootElement.GetProperty("events");
                    Assert.Equal(AgentWakeScheduler.BufferCapacity, array.GetArrayLength());
                    Assert.Equal("test_event_50", array[0].GetProperty("event").GetString());
                    Assert.Equal("test_event_249", array[array.GetArrayLength() - 1].GetProperty("event").GetString());
                }
            }
        }

        private static bool WaitForFile(string path, int timeoutMs)
        {
            var watch = Stopwatch.StartNew();
            while (watch.ElapsedMilliseconds < timeoutMs)
            {
                try
                {
                    if (File.Exists(path) && new FileInfo(path).Length > 0) return true;
                }
                catch (IOException) { }
                Thread.Sleep(25);
            }
            return false;
        }

        private static string CopyStdinCommand(string outputPath)
        {
            if (!OperatingSystem.IsWindows())
                return "cat > '" + outputPath + "'";

            var script = "[Console]::In.ReadToEnd() | Set-Content -LiteralPath '" + outputPath + "' -NoNewline -Encoding UTF8";
            var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            return "powershell -NoProfile -NonInteractive -EncodedCommand " + encoded;
        }
    }
}
