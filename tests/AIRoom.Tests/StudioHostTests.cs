using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using AIRoom.Core;
using AIRoom.Host;

namespace AIRoom.Tests
{
    public sealed class StudioHostTests
    {
        internal const string ObservePath = "/studio/v1/observe";
        internal const string DecidePath = "/studio/v1/decide";

        internal static void Configure(HostOptions options)
        {
            options.RoomPath = StudioTests.FilePath("room");
            options.StudioScene = StudioTests.FilePath("scene");
            options.StatePath = null;
        }

        internal static async Task<StudioObservation> Observe(HostHarness h)
        {
            var r = await h.Post(ObservePath);
            Assert.Equal(200, r.Status, r.Body);
            return JsonSerializer.Deserialize<StudioObservation>(r.Body, AirJson.Compact);
        }

        internal static async Task<string> Request(HostHarness h, string verb)
        {
            var o = await Observe(h);
            var option = o.Options.First(x => x.Verb == verb);
            return JsonSerializer.Serialize(new StudioRequest
            {
                SessionId = o.SessionId, RequestId = o.NextRequestId, IfRevision = o.Revision,
                GoalId = o.Goal?.Id, Choice = option
            }, AirJson.Compact);
        }

        internal static async Task<string> Submit(HostHarness h, string request)
        {
            var r = await h.Post(DecidePath, request);
            Assert.Equal(200, r.Status, r.Body);
            Assert.Contains(r.Body, "\"accepted\":true");
            return r.Body;
        }

        [Spec("STUDIO-H01", "old and studio routes are mutually exclusive and studio reuses host transport rules")]
        public async Task Routes()
        {
            using (var ordinary = HostHarness.Start())
                Assert.Equal(404, (await ordinary.Post(ObservePath)).Status);
            using var h = HostHarness.Start(Configure);
            Assert.Equal(401, (await h.Send(HttpMethod.Post, ObservePath, "{}", token: null)).Status);
            Assert.Equal(405, (await h.Send(HttpMethod.Get, DecidePath)).Status);
            Assert.Equal(415, (await h.Send(HttpMethod.Post, DecidePath, "{}", contentType:"text/plain")).Status);
            Assert.Equal(404, (await h.Post("/plan")).Status);
            Assert.Equal(404, (await h.Post("/observe")).Status);
            Assert.Equal(404, (await h.Send(HttpMethod.Get, "/state")).Status);
            var valid = await Request(h, "work");
            Assert.Equal(400, (await h.Post(DecidePath, valid.Replace("\"choice\":{", "\"choice\":{\"effect_id\":1,"))).Status);
            Assert.Equal(400, (await h.Post(DecidePath, valid.Replace("\"request_id\":1", "\"request_id\":2,\"request_id\":1"))).Status);
            Assert.Equal(200, (await h.Send(HttpMethod.Get, "/health")).Status);
            await Submit(h, valid);
            var look = await Request(h, "look");
            var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Submit(h, look)));
            Assert.Equal(1, responses.Distinct().Count());
            var now = await Observe(h);
            Assert.Equal(3L, now.NextRequestId);
            Assert.Equal("window_01", now.Gaze);
        }

        private static void Persistent(HostOptions o)
        {
            Configure(o);
            o.Persist = true;
        }

        [Spec("STUDIO-H02", "restart on either side of the sip keeps the receipt and never replays downtime")]
        public async Task Restart()
        {
            foreach (int ms in new[] { 1000, 1800, 2100, 3500, 4100 })
            {
                using var owner = HostHarness.Start(Persistent);
                string dir = owner.Dir;
                string state = Path.Combine(dir, "studio", "checkpoint.json");
                string legacy = Path.Combine(dir, "state.json");
                File.WriteAllText(legacy, "untouched");
                await Submit(owner, await Request(owner, "work"));
                owner.Clock.Advance(TimeSpan.FromSeconds(9));
                var request = await Request(owner, "drink");
                var initial = await Submit(owner, request);
                owner.Clock.Advance(TimeSpan.FromMilliseconds(ms));
                var before = await Observe(owner);
                string raw = File.ReadAllText(state);
                Assert.NotContains(raw, owner.Host.Token);
                owner.Host.Stop();
                using var next = HostHarness.Start(o =>
                {
                    Persistent(o);
                    ((ManualClock)o.Clock).AdvanceMinutes(600);
                }, dir);
                Assert.Equal(initial, await Submit(next, request));
                var after = await Observe(next);
                Assert.Equal(before.SessionId, after.SessionId);
                Assert.True(after.Revision > before.Revision);
                Assert.Equal(before.Goal.ProgressMs, after.Goal.ProgressMs);
                Assert.Equal(before.Goal.Id, after.Goal.Id);
                Assert.Equal(ms >= 1800 ? "empty" : "half", after.Fill);
                Assert.Equal(ms >= 1800 ? "a2/sip" : null, after.LastAction.EffectId);
                Assert.Equal(ms < 4000 ? "recovered" : "completed", after.LastAction.Outcome);
                Assert.Null(after.Action);
                Assert.Equal("desk", after.Holder);
                Assert.Equal("untouched", File.ReadAllText(legacy));
                next.Clock.Advance(TimeSpan.FromSeconds(1));
                Assert.Equal(before.Goal.ProgressMs + 1000, (await Observe(next)).Goal.ProgressMs);
            }
        }

        [Spec("STUDIO-H03", "a failed write cannot leak a successful decision or change the durable state")]
        public async Task BlockedWrite()
        {
            using var h = HostHarness.Start(Persistent);
            var request = await Request(h, "work");
            string state = Path.Combine(h.Dir, "studio", "checkpoint.json");
            string before = File.ReadAllText(state);
            Directory.CreateDirectory(state + ".tmp");
            Assert.Equal(503, (await h.Post(DecidePath, request)).Status);
            Assert.Equal(503, (await h.Post(ObservePath)).Status);
            Assert.Equal(before, File.ReadAllText(state));
        }

        [Spec("STUDIO-H04", "unreadable and wrong-scene checkpoints never silently start fresh")]
        public async Task RefuseCorrupt()
        {
            using var h = HostHarness.Start(Persistent);
            await Submit(h, await Request(h, "work"));
            h.Host.Stop();
            var opts = new HostOptions { DataDirectory = h.Dir, Port = 0, BackgroundTick = false };
            Persistent(opts);
            var state = Path.Combine(h.Dir, "studio", "checkpoint.json");
            string raw = File.ReadAllText(state);
            var changed = StudioTests.Scene();
            changed.Instances.Single(x => x.Id == "cup_01").Pos[2] -= .4f;
            opts.StudioScene = Path.Combine(h.Dir, "changed.json");
            File.WriteAllText(opts.StudioScene, JsonSerializer.Serialize(changed, AirJson.Compact));
            using (var wrong = new AirRoomHost(opts)) Assert.Throws<ArgumentException>(() => wrong.Start());
            Assert.Equal(raw, File.ReadAllText(state));
            opts.StudioScene = StudioTests.FilePath("scene");
            File.WriteAllText(state, raw.Substring(0, raw.Length / 2));
            using (var broken = new AirRoomHost(opts)) Assert.Throws<ArgumentException>(() => broken.Start());
            Assert.Equal(raw.Substring(0, raw.Length / 2), File.ReadAllText(state));
        }
    }
}
