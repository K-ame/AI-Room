using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using AIRoom.Core;
using AIRoom.Host;

namespace AIRoom.Tests
{
    // Executable specification of docs/spec/host-api.md. They fail with TODO until work package WP-02 is done.

    internal sealed class HostHarness : IDisposable
    {
        public const string ValidToken = "<valid>";

        public AirRoomHost Host;
        public ManualClock Clock;
        public string Dir;
        public StringWriter Output = new StringWriter();
        public HttpClient Http = new HttpClient(new HttpClientHandler { UseProxy = false });
        private bool _ownsDir;

        public static HostHarness Start(Action<HostOptions> configure = null, string dir = null)
        {
            var h = new HostHarness { Clock = new ManualClock(Fx.T0) };
            h._ownsDir = dir == null;
            h.Dir = dir ?? Path.Combine(Path.GetTempPath(), "airoom-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(h.Dir);
            var options = new HostOptions
            {
                RoomPath = Fx.RoomPath,
                Port = 0,
                // Keep logs, the lock and the token inside the throwaway test directory; the
                // real %LOCALAPPDATA%\AIRoom must never be touched by tests.
                DataDirectory = h.Dir,
                TokenFile = Path.Combine(h.Dir, "token"),
                StatePath = Path.Combine(h.Dir, "state.json"),
                Persist = false,
                Clock = h.Clock,
                BackgroundTick = false,
                Output = h.Output
            };
            if (configure != null) configure(options);
            h.Host = new AirRoomHost(options);
            h.Host.Start();
            return h;
        }

        public async Task<(int Status, string Body, HttpResponseMessage Response)> Send(HttpMethod method, string path, string body = null,
            string token = ValidToken, string contentType = "application/json", string hostHeader = null, string baseUrl = null)
        {
            var request = new HttpRequestMessage(method, (baseUrl ?? Host.BaseUrl) + path);
            if (body != null) request.Content = new StringContent(body, Encoding.UTF8, contentType);
            if (token == ValidToken) token = Host.Token;
            if (token != null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (hostHeader != null) request.Headers.Host = hostHeader;
            var response = await Http.SendAsync(request);
            return ((int)response.StatusCode, await response.Content.ReadAsStringAsync(), response);
        }

        public Task<(int Status, string Body, HttpResponseMessage Response)> Post(string path, string body = "{}")
        {
            return Send(HttpMethod.Post, path, body);
        }

        public void Dispose()
        {
            if (Host != null) Host.Dispose();
            Http.Dispose();
            if (_ownsDir) try { Directory.Delete(Dir, true); } catch { }
        }
    }

    public sealed class HostSecurityTests
    {
        [Spec("H-BIND-01", "the host listens on loopback only (R-SEC-1)")]
        public void LoopbackOnly()
        {
            using (var h = HostHarness.Start())
            {
                Assert.True(h.Host.Port > 0);
                Assert.Equal("http://127.0.0.1:" + h.Host.Port, h.Host.BaseUrl);
            }
        }

        [Spec("H-AUTH-01", "everything except /health needs the token (R-SEC-2)")]
        public async Task Authentication()
        {
            using (var h = HostHarness.Start())
            {
                var health = await h.Send(HttpMethod.Get, "/health", token: null);
                Assert.Equal(200, health.Status);
                Assert.Contains(health.Body, "\"ok\":true");

                var none = await h.Send(HttpMethod.Post, "/observe", "{}", token: null);
                Assert.Equal(401, none.Status);
                Assert.Contains(none.Body, "\"code\":\"unauthorized\"");

                var wrong = await h.Send(HttpMethod.Post, "/observe", "{}", token: "not-the-token");
                Assert.Equal(401, wrong.Status);

                var ok = await h.Send(HttpMethod.Post, "/observe", "{}");
                Assert.Equal(200, ok.Status);
                using (var doc = JsonDocument.Parse(ok.Body))
                    Assert.Equal("desk_chair", doc.RootElement.GetProperty("self").GetProperty("at").GetString());
            }
        }

        [Spec("H-HOST-01", "the Host header is checked before authentication (R-SEC-3)")]
        public async Task HostHeader()
        {
            using (var h = HostHarness.Start())
            {
                var evil = await h.Send(HttpMethod.Post, "/observe", "{}", hostHeader: "evil.example");
                Assert.True(evil.Status == 403 || evil.Status == 404, "an invalid Host must be rejected before the endpoint runs (403, or 404 when HttpListener filters it first)");
                if (evil.Status == 403) Assert.Contains(evil.Body, "forbidden_host");

                var evilNoToken = await h.Send(HttpMethod.Post, "/observe", "{}", token: null, hostHeader: "evil.example");
                Assert.Equal(evil.Status, evilNoToken.Status);      // rejected before authentication on every platform

                // Connect through localhost itself: Unix HttpListener binds each Host prefix to its own
                // endpoint, so sending Host: localhost to 127.0.0.1 is not the same request a real client makes.
                var localhost = await h.Send(HttpMethod.Post, "/observe", "{}", baseUrl: "http://localhost:" + h.Host.Port);
                Assert.Equal(200, localhost.Status);
            }
        }

        [Spec("H-SIZE-01", "content type and body size limits (R-SEC-4)")]
        public async Task Limits()
        {
            using (var h = HostHarness.Start())
            {
                var big = await h.Send(HttpMethod.Post, "/log", "{\"text\":\"" + new string('a', 70 * 1024) + "\"}");
                Assert.Equal(413, big.Status);
                Assert.Contains(big.Body, "payload_too_large");

                var text = await h.Send(HttpMethod.Post, "/observe", "{}", contentType: "text/plain");
                Assert.Equal(415, text.Status);
                Assert.Contains(text.Body, "unsupported_media_type");
            }
        }

        [Spec("H-SEC-01", "no CORS headers, and the token never appears in output or error bodies (R-SEC-5, 6)")]
        public async Task NoLeaks()
        {
            using (var h = HostHarness.Start())
            {
                var ok = await h.Post("/observe");
                Assert.False(ok.Response.Headers.Contains("Access-Control-Allow-Origin"));

                var bad = await h.Send(HttpMethod.Post, "/plan", "{ not json", token: HostHarness.ValidToken);
                var wrong = await h.Send(HttpMethod.Post, "/observe", "{}", token: "guess-123456");
                Assert.NotContains(bad.Body, h.Host.Token);
                Assert.NotContains(wrong.Body, h.Host.Token);
                var output = h.Output.ToString();
                Assert.NotContains(output, h.Host.Token);
                Assert.NotContains(output, "guess-123456");
            }
        }

        [Spec("H-SEC-02", "event content is delivered on stdin and never becomes part of a command line (R-SEC-7)")]
        public void CommandOutletUsesStdinOnly()
        {
            string dir = Path.Combine(Path.GetTempPath(), "airoom-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var payload = Path.Combine(dir, "payload.json");
                var marker = Path.Combine(dir, "pwned");
                var evil = "alpha; touch " + marker + " & echo pwned>" + marker + " | `id` $(id)";

                using (var outlet = new EventOutlet(null, CopyStdinCommand(payload), new StringWriter()))
                {
                    outlet.DeliverNow(new WorldEvent
                    {
                        Event = EventNames.UserMessage,
                        At = Fx.T0,
                        Digest = new Dictionary<string, object> { { "text", evil } }
                    });
                }

                Assert.True(File.Exists(payload), "the command should receive the event on stdin");
                var received = File.ReadAllText(payload);
                Assert.Contains(received, "user_message");
                Assert.Contains(received, "$(id)");
                Assert.False(File.Exists(marker), "event text must never be executed by a shell");
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        private static string CopyStdinCommand(string outputPath)
        {
            if (!OperatingSystem.IsWindows())
                return "cat > '" + outputPath + "'";

            // -EncodedCommand keeps the command line free of quotes and shell metacharacters.
            var script = "[Console]::In.ReadToEnd() | Set-Content -LiteralPath '" + outputPath + "' -NoNewline -Encoding UTF8";
            var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            return "powershell -NoProfile -NonInteractive -EncodedCommand " + encoded;
        }

        [Spec("H-TOKEN-01", "the token file is created once, random, private, and reused (host-api 1)")]
        public void TokenFile()
        {
            string dir = Path.Combine(Path.GetTempPath(), "airoom-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                string first;
                using (var h = HostHarness.Start(dir: dir))
                {
                    first = h.Host.Token;
                    Assert.Equal(64, first.Length);
                    Assert.True(first.All(Uri.IsHexDigit), "token should be hexadecimal");
                    Assert.Equal(first, File.ReadAllText(Path.Combine(dir, "token")).Trim());
                    if (!OperatingSystem.IsWindows())
                        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(dir, "token")));
                }
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, "token"), first);
                using (var h2 = HostHarness.Start(dir: dir))
                    Assert.Equal(first, h2.Host.Token);
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        [Spec("H-ROOM-01", "an invalid room stops the host with every problem listed (host-api 1)")]
        public void InvalidRoom()
        {
            string dir = Path.Combine(Path.GetTempPath(), "airoom-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var room = Fx.Room();
                room.Objects.Add(new ObjectDef { Id = "desk_chair", Zone = "desk_area" });
                room.Objects.Add(new ObjectDef { Id = "ghost", Zone = "nowhere" });
                var path = Path.Combine(dir, "bad.room.airoom.json");
                File.WriteAllText(path, JsonSerializer.Serialize(room, AirJson.Indented));

                var host = new AirRoomHost(new HostOptions
                {
                    RoomPath = path, Port = 0, DataDirectory = dir, TokenFile = Path.Combine(dir, "token"),
                    Persist = false, Clock = new ManualClock(Fx.T0), BackgroundTick = false, Output = new StringWriter()
                });
                var ex = Assert.Throws<ArgumentException>(() => host.Start());
                Assert.Contains(ex.Message, "重复");
                Assert.Contains(ex.Message, "zone 不存在");
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }
    }

    public sealed class HostApiTests
    {
        [Spec("H-API-01", "observe, plan, log and observer work end to end (host-api 3)")]
        public async Task HappyPath()
        {
            using (var h = HostHarness.Start())
            {
                var plan = await h.Post("/plan", "{\"steps\":[{\"type\":\"use\",\"object\":\"bookshelf_01\",\"verb\":\"read\",\"duration_min\":25}],\"replace\":false}");
                Assert.Equal(200, plan.Status);
                Assert.Contains(plan.Body, "\"accepted\":true");

                var observe = await h.Post("/observe");
                using (var doc = JsonDocument.Parse(observe.Body))
                    Assert.Equal("go_to", doc.RootElement.GetProperty("self").GetProperty("activity").GetProperty("verb").GetString());

                Assert.Equal(200, (await h.Post("/log", "{\"text\":\"note-1\"}")).Status);
                Assert.Equal(200, (await h.Post("/observer", "{\"present\":true}")).Status);

                observe = await h.Post("/observe");
                Assert.Contains(observe.Body, "note-1");
                Assert.Contains(observe.Body, "\"present\":true");
            }
        }

        [Spec("H-API-02", "a rejected plan is still a 200 (host-api 3)")]
        public async Task RejectedPlanIs200()
        {
            using (var h = HostHarness.Start())
            {
                var plan = await h.Post("/plan", "{\"steps\":[{\"type\":\"go_to\",\"target\":\"nowhere\"}]}");
                Assert.Equal(200, plan.Status);
                Assert.Contains(plan.Body, "\"accepted\":false");
                Assert.Contains(plan.Body, "unknown_target");
            }
        }

        [Spec("H-API-03", "errors: malformed JSON, unknown path, wrong method (host-api 3, 4)")]
        public async Task Errors()
        {
            using (var h = HostHarness.Start())
            {
                var bad = await h.Post("/plan", "{ nope");
                Assert.Equal(400, bad.Status);
                Assert.Contains(bad.Body, "\"code\":\"bad_request\"");

                var unknown = await h.Post("/nothing");
                Assert.Equal(404, unknown.Status);
                Assert.Contains(unknown.Body, "not_found");

                var method = await h.Send(HttpMethod.Get, "/observe");
                Assert.Equal(405, method.Status);
                Assert.True(method.Response.Content.Headers.Allow.Contains("POST") || method.Response.Headers.Contains("Allow"), "Allow header expected");
            }
        }

        [Spec("H-API-04", "the state endpoint returns a snapshot without the token (host-api 3)")]
        public async Task StateEndpoint()
        {
            using (var h = HostHarness.Start())
            {
                var state = await h.Send(HttpMethod.Get, "/state");
                Assert.Equal(200, state.Status);
                Assert.Contains(state.Body, "studio_01");
                Assert.NotContains(state.Body, h.Host.Token);
            }
        }

        [Spec("H-API-05", "POST /shutdown asks the process to stop gracefully (host-api 3)")]
        public async Task ShutdownEndpoint()
        {
            using (var h = HostHarness.Start())
            {
                bool asked = false;
                using (var signal = new System.Threading.ManualResetEventSlim(false))
                {
                    h.Host.ShutdownRequested += () => { asked = true; signal.Set(); };

                    var anonymous = await h.Send(HttpMethod.Post, "/shutdown", "{}", token: null);
                    Assert.Equal(401, anonymous.Status);
                    Assert.False(signal.Wait(200), "an unauthenticated call never reaches the handler");

                    var get = await h.Send(HttpMethod.Get, "/shutdown");
                    Assert.Equal(405, get.Status);
                    Assert.Contains(get.Body, "\"code\":\"method_not_allowed\"");

                    var post = await h.Post("/shutdown");
                    Assert.Equal(200, post.Status);
                    Assert.Contains(post.Body, "\"ok\":true");
                    Assert.True(signal.Wait(2000), "the handler runs on the HTTP worker");
                    Assert.True(asked);
                }
            }
        }

        [Spec("H-BYST-01", "bystander mode hides the observer and camera (host-api 1)")]
        public async Task Bystander()
        {
            using (var h = HostHarness.Start(o => o.Bystander = true))
            {
                Assert.Equal(200, (await h.Post("/observer", "{\"present\":true}")).Status);
                var observe = await h.Post("/observe");
                Assert.NotContains(observe.Body, "\"observer\"");
                Assert.NotContains(observe.Body, "\"camera\"");
            }
        }
    }

    public sealed class HostPersistenceTests
    {
        [Spec("H-PERSIST-01", "state survives a restart, never contains the token, and a corrupt file is set aside (host-api 5)")]
        public async Task Persistence()
        {
            string dir = Path.Combine(Path.GetTempPath(), "airoom-test-" + Guid.NewGuid().ToString("N"));
            string token;
            string observed;
            try
            {
                using (var h = HostHarness.Start(o => o.Persist = true, dir))
                {
                    token = h.Host.Token;
                    var plan = await h.Post("/plan", "{\"steps\":[{\"type\":\"idle\",\"posture\":\"stand\",\"duration_min\":30}]}");
                    Assert.Contains(plan.Body, "\"accepted\":true");
                    Assert.True(File.Exists(Path.Combine(dir, "state.json")), "a snapshot is written after an accepted plan");
                    Assert.NotContains(File.ReadAllText(Path.Combine(dir, "state.json")), token);
                    observed = (await h.Post("/observe")).Body;
                }

                using (var h2 = HostHarness.Start(o => o.Persist = true, dir))
                {
                    var after = (await h2.Post("/observe")).Body;
                    // The plan from before the restart is abandoned (R-TIME-4); the character state survives.
                    Assert.False(string.Equals(observed, after, StringComparison.Ordinal),
                        "the pre-restart plan must not be replayed");
                    Assert.Contains(after, "\"posture\":\"standing\"");
                }
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }

            string dir2 = Path.Combine(Path.GetTempPath(), "airoom-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir2);
            try
            {
                File.WriteAllText(Path.Combine(dir2, "state.json"), "{{{ definitely not json");
                using (var h3 = HostHarness.Start(o => o.Persist = true, dir2))
                {
                    Assert.Equal(200, (await h3.Post("/observe")).Status);
                    Assert.True(File.Exists(Path.Combine(dir2, "state.json.bak")), "the corrupt file is renamed to .bak");
                }
            }
            finally
            {
                try { Directory.Delete(dir2, true); } catch { }
            }
        }
    }

    public sealed class HostEventTests
    {
        private static int FreePort()
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            int port = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            return port;
        }

        [Spec("H-EVT-01", "without an outlet, events wait for GET /events (host-api 6)")]
        public async Task PollEvents()
        {
            using (var h = HostHarness.Start())
            {
                await h.Post("/observer", "{\"present\":true}");
                h.Host.TickOnce();                                       // no outlet configured: the tick must not take the events
                var events = await h.Send(HttpMethod.Get, "/events");
                Assert.Equal(200, events.Status);
                Assert.Contains(events.Body, "observer_arrived");

                var again = await h.Send(HttpMethod.Get, "/events");
                Assert.NotContains(again.Body, "observer_arrived");
            }
        }

        [Spec("H-EVT-02", "a webhook receives events and never blocks the tick (host-api 6)")]
        public async Task Webhook()
        {
            int port = FreePort();
            var received = new BlockingCollection<string>();
            var listener = new HttpListener();
            listener.Prefixes.Add("http://127.0.0.1:" + port + "/hook/");
            listener.Start();
            var loop = Task.Run(async () =>
            {
                while (listener.IsListening)
                {
                    HttpListenerContext ctx;
                    try { ctx = await listener.GetContextAsync(); } catch { break; }
                    using (var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8))
                        received.Add(await reader.ReadToEndAsync());
                    ctx.Response.StatusCode = 200;
                    ctx.Response.Close();
                }
            });

            try
            {
                using (var h = HostHarness.Start(o => o.WebhookUrl = "http://127.0.0.1:" + port + "/hook/"))
                {
                    await h.Post("/plan", "{\"steps\":[{\"type\":\"idle\",\"posture\":\"stand\",\"duration_min\":1}]}");
                    h.Clock.AdvanceMinutes(2);
                    h.Host.TickOnce();
                    string body;
                    Assert.True(received.TryTake(out body, 5000), "the webhook should receive the event");
                    Assert.Contains(body, "activity_finished");

                    var events = await h.Send(HttpMethod.Get, "/events");      // with an outlet the poll list stays empty
                    Assert.NotContains(events.Body, "activity_finished");
                }

                using (var h = HostHarness.Start(o => o.WebhookUrl = "http://127.0.0.1:" + FreePort() + "/nothing-listens-here"))
                {
                    await h.Post("/plan", "{\"steps\":[{\"type\":\"idle\",\"posture\":\"stand\",\"duration_min\":1}]}");
                    h.Clock.AdvanceMinutes(2);
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    h.Host.TickOnce();
                    Assert.True(watch.ElapsedMilliseconds < 1500, "a dead webhook must not block the tick (took " + watch.ElapsedMilliseconds + " ms)");
                }
            }
            finally
            {
                listener.Stop();
                listener.Close();
            }
        }
    }

    public sealed class HostMockAgentTests
    {
        private static string Run(int seed)
        {
            using (var h = HostHarness.Start(o => { o.MockAgent = true; o.MockSeed = seed; }))
            {
                h.Host.World.SetObserverPresent(true);
                for (int i = 0; i < 8 * 60; i++)
                {
                    h.Clock.AdvanceMinutes(1);
                    h.Host.TickOnce();
                }
                var snapshot = h.Host.World.ExportSnapshot();
                Assert.True(snapshot.Log.Count >= 3, "the mock agent should have lived a little (" + snapshot.Log.Count + " log entries)");
                return JsonSerializer.Serialize(snapshot, AirJson.Compact);
            }
        }

        [Spec("H-MOCK-01", "the demo agent is reproducible and uses only the public interface (host-api 9)")]
        public void Reproducible()
        {
            Assert.Equal(Run(42), Run(42));
            Assert.True(Run(42) != Run(43), "different seeds should live different days");
        }
    }
}
