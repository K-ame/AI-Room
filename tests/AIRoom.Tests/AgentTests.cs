using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using AIRoom.Agent;

namespace AIRoom.Tests
{
    /// <summary>
    /// The reference wake client (src/AIRoom.Agent). These run without a network:
    /// the room and the model are fakes, and sleep is a no-op that records its input.
    /// </summary>
    internal sealed class AgentTests
    {
        [Spec("W-AGENT-01", "tools.json converts to the OpenAI function-calling shape")]
        public void ToolsConvert()
        {
            var tools = LoadTools();
            Assert.Equal(3, tools.Count);

            var names = new List<string>();
            foreach (var node in tools)
            {
                var tool = node as JsonObject;
                Assert.NotNull(tool);
                Assert.Equal("function", AgentJson.String(tool["type"]));
                var function = tool["function"] as JsonObject;
                Assert.NotNull(function);
                names.Add(AgentJson.String(function["name"]));
                Assert.NotNull(function["parameters"] as JsonObject);
            }
            Assert.SequenceEqual(new[] { "room_observe", "room_plan", "room_log" }, names);

            var plan = tools
                .OfType<JsonObject>()
                .First(t => AgentJson.String((t["function"] as JsonObject)["name"]) == "room_plan");
            var parameters = (plan["function"] as JsonObject)["parameters"] as JsonObject;
            Assert.NotNull(parameters["properties"] as JsonObject);
            Assert.NotNull((parameters["properties"] as JsonObject)["steps"]);
        }

        [Spec("W-AGENT-02", "next_wake_hint_min is authoritative and clamped")]
        public void HintIsAuthoritative()
        {
            Assert.Equal(12, WakePolicy.SleepMinutes(12, 5, 60, 10, false, true, 0, 0));
            Assert.Equal(5, WakePolicy.SleepMinutes(1, 5, 60, 10, false, true, 0, 0));
            Assert.Equal(60, WakePolicy.SleepMinutes(999, 5, 60, 10, false, true, 0, 0));
            Assert.Equal(10, WakePolicy.SleepMinutes(0, 5, 60, 10, false, true, 0, 0));
        }

        [Spec("W-AGENT-03", "idle and failure backoff never exceed the cap")]
        public void BackoffIsBounded()
        {
            Assert.Equal(10, WakePolicy.SleepMinutes(10, 5, 60, 10, true, false, 1, 0));
            Assert.Equal(10, WakePolicy.SleepMinutes(10, 5, 60, 10, true, false, 3, 0));
            Assert.Equal(20, WakePolicy.SleepMinutes(0, 5, 60, 10, true, false, 1, 0));
            Assert.Equal(60, WakePolicy.SleepMinutes(0, 5, 60, 10, true, false, 3, 0));
            Assert.Equal(5, WakePolicy.SleepMinutes(5, 5, 60, 10, false, false, 0, 1));
            Assert.Equal(10, WakePolicy.SleepMinutes(10, 5, 60, 10, false, false, 0, 2));
            Assert.Equal(20, WakePolicy.SleepMinutes(5, 5, 60, 10, false, false, 0, 3));
            Assert.Equal(40, WakePolicy.SleepMinutes(0, 5, 60, 10, false, false, 0, 5));
            Assert.Equal(40, WakePolicy.SleepMinutes(0, 5, 60, 10, false, false, 0, 20));

            Assert.True(WakePolicy.IsIdle(ObserveJson(7, 10)));
            var busy = ObserveJson(7, 10);
            (busy["self"] as JsonObject)["activity"] = new JsonObject { ["verb"] = "read" };
            Assert.False(WakePolicy.IsIdle(busy));
        }

        [Spec("W-AGENT-04", "the client owns plan_id and if_revision")]
        public async Task ClientOwnsPlanIdentity()
        {
            string dir = NewDir();
            try
            {
                var room = new FakeRoom();
                room.QueueObserve(ObserveJson(7, 15));
                room.QueuePlan(AcceptedPlanJson(8, 20));

                var llm = new FakeLlm
                {
                    Responder = (round, messages) => round == 1
                        ? ToolCallResponse(("room_plan",
                            "{\"plan_id\":\"model-choice\",\"if_revision\":999,"
                            + "\"steps\":[{\"type\":\"idle\",\"duration_min\":5}]}"))
                        : TextResponse("好。")
                };

                var runner = await RunOneWake(room, llm, dir);
                Assert.Equal(1, room.PlanCalls);
                Assert.Equal("test-run-w1-p1", AgentJson.String(room.PlanRequests[0]["plan_id"]));
                Assert.Equal(7L, AgentJson.Long(room.PlanRequests[0]["if_revision"]).Value);

                Assert.Equal(1, runner.LastWake.Plans.Count);
                Assert.True(runner.LastWake.Plans[0].Accepted);
                Assert.Equal(1, runner.AcceptedPlans);
                Assert.Equal(0, runner.RejectedPlans);
            }
            finally
            {
                Cleanup(dir);
            }
        }

        [Spec("W-AGENT-05", "stale_observe re-observes and retries with the same plan id")]
        public async Task StaleRetry()
        {
            string dir = NewDir();
            try
            {
                var room = new FakeRoom();
                room.QueueObserve(ObserveJson(7, 15));
                room.QueueObserve(ObserveJson(9, 5));
                room.QueuePlan(StalePlanJson(9));
                room.QueuePlan(AcceptedPlanJson(10, 20));

                var llm = new FakeLlm
                {
                    Responder = (round, messages) => round == 1
                        ? ToolCallResponse(("room_plan", "{\"steps\":[{\"type\":\"idle\"}]}"))
                        : TextResponse("好。")
                };

                var runner = await RunOneWake(room, llm, dir);
                Assert.Equal(2, room.ObserveCalls);
                Assert.Equal(2, room.PlanCalls);
                Assert.Equal("test-run-w1-p1", AgentJson.String(room.PlanRequests[0]["plan_id"]));
                Assert.Equal("test-run-w1-p1", AgentJson.String(room.PlanRequests[1]["plan_id"]));
                Assert.Equal(7L, AgentJson.Long(room.PlanRequests[0]["if_revision"]).Value);
                Assert.Equal(9L, AgentJson.Long(room.PlanRequests[1]["if_revision"]).Value);
                Assert.True(runner.LastWake.Plans[0].Accepted);
            }
            finally
            {
                Cleanup(dir);
            }
        }

        [Spec("W-AGENT-06", "a log without a revision forces a re-observe before the next plan")]
        public async Task LogThenPlanReobserves()
        {
            string dir = NewDir();
            try
            {
                var room = new FakeRoom();
                room.QueueObserve(ObserveJson(7, 15));
                room.QueueObserve(ObserveJson(11, 5));
                room.QueuePlan(AcceptedPlanJson(12, 20));

                var llm = new FakeLlm
                {
                    Responder = (round, messages) => round == 1
                        ? ToolCallResponse(
                            ("room_log", "{\"text\":\"我有点困\"}"),
                            ("room_plan", "{\"steps\":[{\"type\":\"idle\"}]}"))
                        : TextResponse("好。")
                };

                var runner = await RunOneWake(room, llm, dir);
                Assert.Equal(2, room.ObserveCalls);
                Assert.Equal(1, room.PlanCalls);
                Assert.SequenceEqual(new[] { "我有点困" }, room.Logs);
                Assert.Equal(11L, AgentJson.Long(room.PlanRequests[0]["if_revision"]).Value);
                Assert.True(runner.LastWake.Plans[0].Accepted);
            }
            finally
            {
                Cleanup(dir);
            }
        }

        [Spec("W-AGENT-07", "sleep follows the hint and the wake record is written")]
        public async Task SleepFollowsHint()
        {
            string dir = NewDir();
            try
            {
                var room = new FakeRoom();
                room.QueueObserve(ObserveJson(7, 17));
                room.QueueObserve(ObserveJson(7, 17));
                var llm = new FakeLlm { Responder = (round, messages) => TextResponse("什么都没做。") };

                var sleeps = new List<int>();
                var runner = await RunOneWake(room, llm, dir, options => options.MaxWakes = 2,
                    minutes =>
                    {
                        sleeps.Add(minutes);
                        return Task.CompletedTask;
                    });

                Assert.Equal(2, runner.WakeCount);
                Assert.Equal(17, sleeps[0]);
                Assert.Equal(17, runner.LastWake.SleepMin);

                string[] lines = File.ReadAllLines(Path.Combine(dir, "wakes.jsonl"));
                Assert.Equal(2, lines.Length);
                var first = AgentJson.ParseObject(lines[0], "wake record");
                Assert.Equal(1, AgentJson.Int(first["wake"]).Value);
                Assert.Equal(17, AgentJson.Int(first["sleep_min"]).Value);
                Assert.Equal(0, (first["plans"] as JsonArray).Count);
            }
            finally
            {
                Cleanup(dir);
            }
        }

        [Spec("W-AGENT-08", "an unknown tool becomes a tool error, not a crash")]
        public async Task UnknownToolIsReported()
        {
            string dir = NewDir();
            try
            {
                var room = new FakeRoom();
                room.QueueObserve(ObserveJson(7, 15));
                var llm = new FakeLlm
                {
                    Responder = (round, messages) => round == 1
                        ? ToolCallResponse(("room_sleep", "{}"))
                        : TextResponse("好。")
                };

                var runner = await RunOneWake(room, llm, dir);
                Assert.Equal(2, llm.Calls.Count);
                var toolMessage = llm.Calls[1].OfType<JsonObject>()
                    .FirstOrDefault(m => AgentJson.String(m["role"]) == "tool");
                Assert.NotNull(toolMessage);
                Assert.Contains(AgentJson.String(toolMessage["content"]), "unknown tool");
                Assert.Null(runner.LastWake.Error);
            }
            finally
            {
                Cleanup(dir);
            }
        }

        [Spec("W-AGENT-09", "an accepted plan's hint overrides the observe hint")]
        public async Task PlanHintWins()
        {
            string dir = NewDir();
            try
            {
                var room = new FakeRoom();
                room.QueueObserve(ObserveJson(7, 10));
                room.QueuePlan(AcceptedPlanJson(8, 30));
                var llm = new FakeLlm
                {
                    Responder = (round, messages) => round == 1
                        ? ToolCallResponse(("room_plan", "{\"steps\":[{\"type\":\"idle\"}]}"))
                        : TextResponse("好。")
                };

                var sleeps = new List<int>();
                var runner = await RunOneWake(room, llm, dir, options => options.MaxWakes = 2,
                    minutes =>
                    {
                        sleeps.Add(minutes);
                        return Task.CompletedTask;
                    });
                Assert.Equal(30, sleeps[0]);
            }
            finally
            {
                Cleanup(dir);
            }
        }

        [Spec("W-AGENT-10", "the runner plans against a real Host over HTTP")]
        public async Task RealHostPlan()
        {
            string dir = NewDir();
            try
            {
                using (var h = HostHarness.Start())
                using (var room = new RoomClient(new Uri(h.Host.BaseUrl + "/"), () => h.Host.Token))
                {
                    var llm = new FakeLlm
                    {
                        Responder = (round, messages) => round == 1
                            ? ToolCallResponse(("room_plan",
                                "{\"steps\":[{\"type\":\"say\",\"text\":\"早上好。\"}]}"))
                            : TextResponse("好。")
                    };

                    var runner = await RunOneWake(room, llm, dir);
                    Assert.Equal(1, runner.LastWake.Plans.Count);
                    Assert.True(runner.LastWake.Plans[0].Accepted, "the real Host should accept a say step");
                    Assert.Equal("test-run-w1-p1",
                        AgentJson.String(runner.LastWake.Plans[0].Request["plan_id"]));
                }
            }
            finally
            {
                Cleanup(dir);
            }
        }

        [Spec("W-AGENT-11", "log then plan against a real Host re-observes and is accepted")]
        public async Task RealHostLogThenPlan()
        {
            string dir = NewDir();
            try
            {
                using (var h = HostHarness.Start())
                using (var room = new RoomClient(new Uri(h.Host.BaseUrl + "/"), () => h.Host.Token))
                {
                    var llm = new FakeLlm
                    {
                        Responder = (round, messages) => round == 1
                            ? ToolCallResponse(
                                ("room_log", "{\"text\":\"记一笔。\"}"),
                                ("room_plan", "{\"steps\":[{\"type\":\"say\",\"text\":\"嗯。\"}]}"))
                            : TextResponse("好。")
                    };

                    var runner = await RunOneWake(room, llm, dir);
                    Assert.Equal(1, runner.LastWake.Plans.Count);
                    Assert.True(runner.LastWake.Plans[0].Accepted,
                        "a plan after a log must not be stale: the client re-observes first");
                }
            }
            finally
            {
                Cleanup(dir);
            }
        }

        [Spec("W-AGENT-12", "a second plan in the same wake needs replace=true")]
        public async Task OnePlanPerWake()
        {
            string dir = NewDir();
            try
            {
                var room = new FakeRoom();
                room.QueueObserve(ObserveJson(7, 15));
                room.QueuePlan(AcceptedPlanJson(8, 20));
                var llm = new FakeLlm
                {
                    Responder = (round, messages) => round == 1
                        ? ToolCallResponse(("room_plan", "{\"steps\":[{\"type\":\"idle\"}]}"))
                        : round == 2
                            ? ToolCallResponse(("room_plan", "{\"steps\":[{\"type\":\"idle\"}]}"))
                            : TextResponse("好。")
                };

                var runner = await RunOneWake(room, llm, dir);
                Assert.Equal(1, room.PlanCalls);
                Assert.True(runner.LastWake.Plans[0].Accepted);
                bool refused = llm.Calls[2].OfType<JsonObject>().Any(m =>
                    AgentJson.String(m["role"]) == "tool"
                    && (AgentJson.String(m["content"]) ?? "").Contains("already accepted"));
                Assert.True(refused, "the second plan should become a tool error");
            }
            finally
            {
                Cleanup(dir);
            }
        }

        [Spec("W-AGENT-13", "the model client sends the OpenAI shape and parses tool calls")]
        public async Task LlmClientSpeaksOpenAi()
        {
            int port = FreePort();
            using (var listener = new System.Net.HttpListener())
            {
                listener.Prefixes.Add("http://127.0.0.1:" + port + "/");
                listener.Start();

                var serve = Task.Run(async () =>
                {
                    var context = await listener.GetContextAsync();
                    string body;
                    using (var reader = new StreamReader(context.Request.InputStream, Encoding.UTF8))
                    {
                        body = await reader.ReadToEndAsync();
                    }
                    var request = AgentJson.ParseObject(body, "model request");
                    Assert.Equal("mock-model", AgentJson.String(request["model"]));
                    Assert.Equal("auto", AgentJson.String(request["tool_choice"]));
                    Assert.Equal(3, (request["tools"] as JsonArray).Count);
                    Assert.Equal("Bearer test-key", context.Request.Headers["Authorization"]);

                    const string response =
                        "{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":null,"
                        + "\"tool_calls\":[{\"id\":\"c1\",\"type\":\"function\",\"function\":"
                        + "{\"name\":\"room_observe\",\"arguments\":\"{}\"}}]},"
                        + "\"finish_reason\":\"tool_calls\"}],"
                        + "\"usage\":{\"prompt_tokens\":10,\"completion_tokens\":2,\"total_tokens\":12}}";
                    byte[] bytes = Encoding.UTF8.GetBytes(response);
                    context.Response.ContentType = "application/json";
                    context.Response.ContentLength64 = bytes.Length;
                    await context.Response.OutputStream.WriteAsync(bytes, 0, bytes.Length);
                    context.Response.Close();
                });

                using (var llm = new LlmClient("http://127.0.0.1:" + port + "/v1",
                    "test-key", "mock-model", 0.7))
                {
                    var result = await llm.ChatAsync(
                        new JsonArray { new JsonObject { ["role"] = "user", ["content"] = "hi" } },
                        LoadTools(), CancellationToken.None);
                    Assert.Equal("room_observe",
                        AgentJson.String(((result.ToolCalls[0] as JsonObject)["function"] as JsonObject)["name"]));
                    Assert.Equal(10L, result.PromptTokens);
                    Assert.Equal(2L, result.CompletionTokens);
                    Assert.Equal(12L, result.TotalTokens);
                }
                await serve;
            }
        }

        [Spec("W-AGENT-14", "a room that rejects the token stops the run")]
        public void RoomAuthIsFatal()
        {
            string dir = NewDir();
            try
            {
                var room = new NotifyingRoom(new RoomHttpException(401, "{\"error\":\"unauthorized\"}"));
                var llm = new FakeLlm { Responder = (round, messages) => TextResponse("不会走到这里。") };
                var options = new AgentOptions
                {
                    MaxWakes = 1,
                    RunId = "test-run",
                    OutputDir = dir,
                    MaxRounds = 4
                };
                using (var recorder = new RunRecorder(dir, new JsonObject { ["test"] = "agent" }, "prompt"))
                {
                    var runner = new WakeRunner(options, room, llm, LoadTools(), "prompt", recorder,
                        (minutes, token) => Task.CompletedTask, () => new DateTime(2026, 11, 7, 9, 0, 0));
                    var ex = Assert.Throws<AgentException>(
                        () => runner.RunAsync(CancellationToken.None).GetAwaiter().GetResult());
                    Assert.Contains(ex.Message, "401");
                    Assert.Equal(0, llm.Calls.Count);
                }
            }
            finally
            {
                Cleanup(dir);
            }
        }

        [Spec("W-AGENT-15", "replace=true gets a new plan id instead of replaying the first")]
        public async Task ReplaceGetsNewId()
        {
            string dir = NewDir();
            try
            {
                var room = new FakeRoom();
                room.QueueObserve(ObserveJson(7, 15));
                room.QueuePlan(AcceptedPlanJson(8, 20));
                room.QueuePlan(AcceptedPlanJson(9, 10));
                var llm = new FakeLlm
                {
                    Responder = (round, messages) => round == 1
                        ? ToolCallResponse(("room_plan", "{\"steps\":[{\"type\":\"idle\"}]}"))
                        : round == 2
                            ? ToolCallResponse(("room_plan",
                                "{\"replace\":true,\"steps\":[{\"type\":\"idle\"}]}"))
                            : TextResponse("好。")
                };

                var runner = await RunOneWake(room, llm, dir);
                Assert.Equal(2, room.PlanCalls);
                Assert.Equal(2, runner.LastWake.Plans.Count);
                Assert.Equal("test-run-w1-p1", AgentJson.String(room.PlanRequests[0]["plan_id"]));
                Assert.Equal("test-run-w1-p2", AgentJson.String(room.PlanRequests[1]["plan_id"]));
                Assert.True(runner.LastWake.Plans[0].Accepted);
                Assert.True(runner.LastWake.Plans[1].Accepted);
            }
            finally
            {
                Cleanup(dir);
            }
        }

        // ---- fakes and fixtures -------------------------------------------------

        private static JsonArray LoadTools()
        {
            return AgentTools.BuildOpenAiTools(AgentTools.LoadEmbeddedJson("tools.json"));
        }

        private static async Task<WakeRunner> RunOneWake(IRoomApi room, FakeLlm llm, string dir,
            Action<AgentOptions> configure = null,
            Func<int, Task> sleep = null)
        {
            var options = new AgentOptions
            {
                MaxWakes = 1,
                RunId = "test-run",
                OutputDir = dir,
                MaxRounds = 4
            };
            if (configure != null) configure(options);

            Func<int, CancellationToken, Task> sleepDelegate = (minutes, token) =>
                sleep == null ? Task.CompletedTask : sleep(minutes);

            using (var recorder = new RunRecorder(dir, new JsonObject { ["test"] = "agent" }, "prompt"))
            {
                var runner = new WakeRunner(
                    options, room, llm, LoadTools(), "prompt", recorder,
                    sleepDelegate, () => new DateTime(2026, 11, 7, 9, 0, 0));
                await runner.RunAsync(CancellationToken.None);
                return runner;
            }
        }

        private static JsonObject ObserveJson(long revision, int hint)
        {
            return new JsonObject
            {
                ["revision"] = revision,
                ["time"] = new JsonObject
                {
                    ["local"] = "2026-11-07T09:00:00",
                    ["daypart"] = "morning"
                },
                ["self"] = new JsonObject
                {
                    ["activity"] = null,
                    ["queued"] = new JsonArray()
                },
                ["next_wake_hint_min"] = hint
            };
        }

        private static JsonObject AcceptedPlanJson(long revision, int hint)
        {
            return new JsonObject
            {
                ["accepted"] = true,
                ["rejected"] = new JsonArray(),
                ["expected_end"] = "2026-11-07T09:20:00",
                ["next_wake_hint_min"] = hint,
                ["revision"] = revision
            };
        }

        private static JsonObject StalePlanJson(long revision)
        {
            return new JsonObject
            {
                ["accepted"] = false,
                ["rejected"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["reason"] = "stale_observe",
                        ["detail"] = "if_revision is behind"
                    }
                },
                ["revision"] = revision
            };
        }

        private static LlmResponse TextResponse(string text)
        {
            return new LlmResponse
            {
                Message = new JsonObject { ["role"] = "assistant", ["content"] = text },
                Content = text,
                RawBody = "{}"
            };
        }

        private static LlmResponse ToolCallResponse(params (string Name, string Arguments)[] calls)
        {
            var array = new JsonArray();
            for (int i = 0; i < calls.Length; i++)
            {
                array.Add(new JsonObject
                {
                    ["id"] = "call_" + (i + 1),
                    ["type"] = "function",
                    ["function"] = new JsonObject
                    {
                        ["name"] = calls[i].Name,
                        ["arguments"] = calls[i].Arguments
                    }
                });
            }
            return new LlmResponse
            {
                Message = new JsonObject
                {
                    ["role"] = "assistant",
                    ["content"] = null,
                    ["tool_calls"] = array
                },
                ToolCalls = array,
                RawBody = "{}"
            };
        }

        private sealed class NotifyingRoom : IRoomApi
        {
            private readonly Exception _error;

            public NotifyingRoom(Exception error)
            {
                _error = error;
            }

            public Task<JsonObject> ObserveAsync(CancellationToken cancellationToken)
            {
                return Task.FromException<JsonObject>(_error);
            }

            public Task<JsonObject> PlanAsync(JsonObject request, CancellationToken cancellationToken)
            {
                return Task.FromException<JsonObject>(_error);
            }

            public Task<JsonObject> LogAsync(string text, CancellationToken cancellationToken)
            {
                return Task.FromException<JsonObject>(_error);
            }
        }

        private sealed class FakeRoom : IRoomApi
        {
            private readonly Queue<JsonObject> _observes = new Queue<JsonObject>();
            private readonly Queue<JsonObject> _plans = new Queue<JsonObject>();

            public readonly List<JsonObject> PlanRequests = new List<JsonObject>();
            public readonly List<string> Logs = new List<string>();
            public JsonObject LogResult = new JsonObject { ["ok"] = true };
            public int ObserveCalls;
            public int PlanCalls;

            public void QueueObserve(JsonObject observe)
            {
                _observes.Enqueue(observe);
            }

            public void QueuePlan(JsonObject plan)
            {
                _plans.Enqueue(plan);
            }

            public Task<JsonObject> ObserveAsync(CancellationToken cancellationToken)
            {
                ObserveCalls++;
                var result = _observes.Count > 0 ? _observes.Dequeue() : ObserveJson(7, 10);
                return Task.FromResult(result);
            }

            public Task<JsonObject> PlanAsync(JsonObject request, CancellationToken cancellationToken)
            {
                PlanCalls++;
                PlanRequests.Add((JsonObject)request.DeepClone());
                var result = _plans.Count > 0 ? _plans.Dequeue() : AcceptedPlanJson(8, 10);
                return Task.FromResult(result);
            }

            public Task<JsonObject> LogAsync(string text, CancellationToken cancellationToken)
            {
                Logs.Add(text);
                return Task.FromResult((JsonObject)LogResult.DeepClone());
            }
        }

        private sealed class FakeLlm : ILlmApi
        {
            public readonly List<JsonArray> Calls = new List<JsonArray>();
            public Func<int, JsonArray, LlmResponse> Responder;

            public Task<LlmResponse> ChatAsync(JsonArray messages, JsonArray tools,
                CancellationToken cancellationToken)
            {
                var copy = (JsonArray)messages.DeepClone();
                Calls.Add(copy);
                return Task.FromResult(Responder(Calls.Count, copy));
            }
        }

        private static int FreePort()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                return ((IPEndPoint)listener.LocalEndpoint).Port;
            }
            finally
            {
                listener.Stop();
            }
        }

        private static string NewDir()
        {
            return Path.Combine(Path.GetTempPath(), "airoom-agent-tests", Guid.NewGuid().ToString("N"));
        }

        private static void Cleanup(string dir)
        {
            try
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
