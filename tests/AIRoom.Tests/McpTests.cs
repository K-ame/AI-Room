using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using AIRoom.Mcp;

namespace AIRoom.Tests
{
    // Executable specification of docs/spec/mcp-shim.md (MCP 2026-07-28). They fail with TODO until work package WP-03 is done.

    internal sealed class FakeRoomClient : IRoomApiClient
    {
        public readonly List<(string Path, string Body)> Calls = new List<(string, string)>();
        public Func<string, string, RoomApiResponse> Handler = (path, body) => new RoomApiResponse { Status = 200, Body = "{\"ok\":true}" };

        public Task<RoomApiResponse> SendAsync(string path, string jsonBody, CancellationToken cancellationToken)
        {
            Calls.Add((path, jsonBody));
            return Task.FromResult(Handler(path, jsonBody));
        }
    }

    internal static class Rpc
    {
        public const string ProtocolVersion = "2026-07-28";

        public static string Req(object id, string method, string paramsJson = null)
        {
            string idText = id is string s ? "\"" + s + "\"" : Convert.ToString(id, System.Globalization.CultureInfo.InvariantCulture);
            return "{\"jsonrpc\":\"2.0\",\"id\":" + idText + ",\"method\":\"" + method + "\"" + (paramsJson != null ? ",\"params\":" + paramsJson : "") + "}";
        }

        public static string Meta(string version = ProtocolVersion, bool includeCapabilities = true, bool includeClientInfo = true)
        {
            return "{\"io.modelcontextprotocol/protocolVersion\":\"" + version + "\""
                + (includeClientInfo ? ",\"io.modelcontextprotocol/clientInfo\":{\"name\":\"t\",\"version\":\"1\"}" : "")
                + (includeCapabilities ? ",\"io.modelcontextprotocol/clientCapabilities\":{}" : "")
                + "}";
        }

        public static string Modern(object id, string method, string paramsJson = null)
        {
            var parameters = paramsJson == null ? new JsonObject() : JsonNode.Parse(paramsJson).AsObject();
            parameters["_meta"] = JsonNode.Parse(Meta());
            return Req(id, method, parameters.ToJsonString());
        }

        public static string Notify(string method)
        {
            return "{\"jsonrpc\":\"2.0\",\"method\":\"" + method + "\"}";
        }

        public static McpServer Server(IRoomApiClient client)
        {
            return new McpServer(client, Fx.ReadRepoFile("schemas", "tools.json"));
        }

        public static async Task<JsonNode> Call(McpServer server, string line)
        {
            var response = await server.HandleLineAsync(line, CancellationToken.None);
            Assert.NotNull(response, "a response line was expected");
            return JsonNode.Parse(response);
        }
    }

    public sealed class McpProtocolTests
    {
        // A pre-2026-07-28 client. Modern-only servers must fail it deterministically (ADR-0015).
        private const string LegacyInit = "{\"protocolVersion\":\"2025-11-25\",\"capabilities\":{},\"clientInfo\":{\"name\":\"t\",\"version\":\"1\"}}";

        [Spec("M-01", "server/discover advertises 2026-07-28 and legacy initialize is rejected with a diagnostic (mcp-shim 2, ADR-0015)")]
        public async Task DiscoverAndLegacyRejection()
        {
            var server = Rpc.Server(new FakeRoomClient());
            var r = await Rpc.Call(server, Rpc.Modern(1, "server/discover"));

            Assert.Equal("complete", (string)r["result"]["resultType"]);
            Assert.SequenceEqual(new[] { Rpc.ProtocolVersion }, r["result"]["supportedVersions"].AsArray().Select(x => (string)x));
            Assert.NotNull(r["result"]["capabilities"]["tools"]);
            Assert.Equal("airoom", (string)r["result"]["_meta"]["io.modelcontextprotocol/serverInfo"]["name"]);
            Assert.Equal("0.1.0", (string)r["result"]["_meta"]["io.modelcontextprotocol/serverInfo"]["version"]);
            Assert.True((int)r["result"]["ttlMs"] >= 0, "discover must be cacheable");
            Assert.Equal("public", (string)r["result"]["cacheScope"]);

            var legacy = await Rpc.Call(server, Rpc.Req(2, "initialize", LegacyInit));
            Assert.Equal(-32601, (int)legacy["error"]["code"]);
            Assert.Contains((string)legacy["error"]["message"], Rpc.ProtocolVersion);
            Assert.SequenceEqual(new[] { Rpc.ProtocolVersion }, legacy["error"]["data"]["supported"].AsArray().Select(x => (string)x));
        }

        [Spec("M-02", "every request carries _meta; missing fields and unsupported versions are rejected per 2026-07-28 (mcp-shim 2)")]
        public async Task PerRequestMetadata()
        {
            var server = Rpc.Server(new FakeRoomClient());

            var missingMeta = await Rpc.Call(server, Rpc.Req(1, "tools/list", "{}"));
            Assert.Equal(-32602, (int)missingMeta["error"]["code"]);

            var missingCapabilities = await Rpc.Call(server, Rpc.Req(2, "tools/list", "{\"_meta\":" + Rpc.Meta(includeCapabilities: false) + "}"));
            Assert.Equal(-32602, (int)missingCapabilities["error"]["code"]);

            var wrongVersion = await Rpc.Call(server, Rpc.Req(3, "tools/list", "{\"_meta\":" + Rpc.Meta("1999-01-01") + "}"));
            Assert.Equal(-32022, (int)wrongVersion["error"]["code"]);
            Assert.Equal("1999-01-01", (string)wrongVersion["error"]["data"]["requested"]);
            Assert.SequenceEqual(new[] { Rpc.ProtocolVersion }, wrongVersion["error"]["data"]["supported"].AsArray().Select(x => (string)x));

            Assert.Null(await server.HandleLineAsync(Rpc.Notify("notifications/initialized"), CancellationToken.None));
            Assert.Null(await server.HandleLineAsync(Rpc.Notify("something/unknown"), CancellationToken.None));
        }

        [Spec("M-03", "tools/list equals schemas/tools.json, is embedded, deterministic and cacheable (mcp-shim 3)")]
        public async Task ToolsList()
        {
            var fileTools = JsonNode.Parse(Fx.ReadRepoFile("schemas", "tools.json"))["tools"];
            var server = Rpc.Server(new FakeRoomClient());
            var result = (await Rpc.Call(server, Rpc.Modern(1, "tools/list")))["result"];
            var listed = result["tools"];

            Assert.True(JsonNode.DeepEquals(fileTools, listed), "tools/list must equal schemas/tools.json in content and order");
            Assert.True(JsonNode.DeepEquals(fileTools, JsonNode.Parse(McpServer.LoadEmbeddedToolsJson())["tools"]), "the embedded resource must equal schemas/tools.json");
            Assert.Equal("complete", (string)result["resultType"]);
            Assert.Equal("public", (string)result["cacheScope"]);
            Assert.True((int)result["ttlMs"] >= 0, "tools/list must carry ttlMs");
            Assert.Null(result["nextCursor"]);
        }

        [Spec("M-04", "protocol errors use the standard JSON-RPC codes; removed and unknown methods are -32601 (mcp-shim 3)")]
        public async Task ProtocolErrors()
        {
            var server = Rpc.Server(new FakeRoomClient());

            var unknownMethod = await Rpc.Call(server, Rpc.Modern(1, "no/such/method"));
            Assert.Equal(-32601, (int)unknownMethod["error"]["code"]);

            var removedPing = await Rpc.Call(server, Rpc.Modern(2, "ping"));
            Assert.Equal(-32601, (int)removedPing["error"]["code"]);

            var garbage = await Rpc.Call(server, "this is not json");
            Assert.Equal(-32700, (int)garbage["error"]["code"]);
            Assert.Null(garbage["id"]);

            var invalid = await Rpc.Call(server, "{\"jsonrpc\":\"2.0\",\"id\":5}");
            Assert.Equal(-32600, (int)invalid["error"]["code"]);

            var unknownTool = await Rpc.Call(server, Rpc.Modern(6, "tools/call", "{\"name\":\"room_fly\",\"arguments\":{}}"));
            Assert.Equal(-32602, (int)unknownTool["error"]["code"]);

            var noParams = await Rpc.Call(server, Rpc.Req(8, "tools/call"));
            Assert.Equal(-32602, (int)noParams["error"]["code"]);

            var cursor = await Rpc.Call(server, Rpc.Modern(9, "tools/list", "{\"cursor\":\"x\"}"));
            Assert.Equal(-32602, (int)cursor["error"]["code"]);
        }
    }

    public sealed class McpToolTests
    {
        [Spec("M-05", "room_observe is forwarded to POST /observe and the body returned as a complete text result (mcp-shim 4)")]
        public async Task Observe()
        {
            var client = new FakeRoomClient { Handler = (p, b) => new RoomApiResponse { Status = 200, Body = "{\"self\":{\"at\":\"desk_chair\"}}" } };
            var server = Rpc.Server(client);

            var r = await Rpc.Call(server, Rpc.Modern(3, "tools/call", "{\"name\":\"room_observe\",\"arguments\":{}}"));
            Assert.Equal("/observe", client.Calls[0].Path);
            Assert.Equal("{}", (client.Calls[0].Body ?? "{}").Trim());
            Assert.Equal("complete", (string)r["result"]["resultType"]);
            Assert.False((bool)r["result"]["isError"]);
            Assert.Equal("airoom", (string)r["result"]["_meta"]["io.modelcontextprotocol/serverInfo"]["name"]);
            Assert.Equal("text", (string)r["result"]["content"][0]["type"]);
            Assert.Equal("{\"self\":{\"at\":\"desk_chair\"}}", (string)r["result"]["content"][0]["text"]);

            var withoutArguments = await Rpc.Call(server, Rpc.Modern(4, "tools/call", "{\"name\":\"room_observe\"}"));
            Assert.False((bool)withoutArguments["result"]["isError"]);
        }

        [Spec("M-06", "room_plan and room_log forward their arguments unchanged; a refused plan is not an error (mcp-shim 4)")]
        public async Task PlanAndLog()
        {
            var client = new FakeRoomClient { Handler = (p, b) => new RoomApiResponse { Status = 200, Body = "{\"accepted\":false,\"rejected\":[{\"index\":0,\"reason\":\"unknown_target\"}]}" } };
            var server = Rpc.Server(client);

            const string arguments = "{\"steps\":[{\"type\":\"idle\",\"posture\":\"stand\",\"duration_min\":5}],\"replace\":true}";
            var r = await Rpc.Call(server, Rpc.Modern(1, "tools/call", "{\"name\":\"room_plan\",\"arguments\":" + arguments + "}"));
            Assert.Equal("/plan", client.Calls[0].Path);
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(arguments), JsonNode.Parse(client.Calls[0].Body)), "arguments must be forwarded unchanged");
            Assert.Equal("complete", (string)r["result"]["resultType"]);
            Assert.False((bool)r["result"]["isError"]);
            Assert.Contains((string)r["result"]["content"][0]["text"], "unknown_target");

            await Rpc.Call(server, Rpc.Modern(2, "tools/call", "{\"name\":\"room_log\",\"arguments\":{\"text\":\"hello\"}}"));
            Assert.Equal("/log", client.Calls[1].Path);
            Assert.Contains(client.Calls[1].Body, "hello");
        }

        [Spec("M-07", "host errors and an unreachable room become isError results without leaking details (mcp-shim 4)")]
        public async Task Failures()
        {
            var client = new FakeRoomClient { Handler = (p, b) => new RoomApiResponse { Status = 401, Body = "{\"error\":{\"code\":\"unauthorized\",\"message\":\"x\"}}" } };
            var server = Rpc.Server(client);
            var r = await Rpc.Call(server, Rpc.Modern(1, "tools/call", "{\"name\":\"room_observe\",\"arguments\":{}}"));
            Assert.Equal("complete", (string)r["result"]["resultType"]);
            Assert.True((bool)r["result"]["isError"]);
            Assert.Equal("{\"error\":{\"code\":\"unauthorized\",\"message\":\"x\"}}", (string)r["result"]["content"][0]["text"]);

            client.Handler = (p, b) => throw new RoomApiUnavailableException("connect failed with SECRET-TOKEN at C:\\secret\\path");
            r = await Rpc.Call(server, Rpc.Modern(2, "tools/call", "{\"name\":\"room_observe\",\"arguments\":{}}"));
            Assert.True((bool)r["result"]["isError"]);
            var text = (string)r["result"]["content"][0]["text"];
            Assert.False(string.IsNullOrWhiteSpace(text));
            Assert.NotContains(text, "SECRET-TOKEN");
            Assert.NotContains(text, "C:\\secret");
        }

        [Spec("M-08", "standard output carries only JSON-RPC lines, one per request (mcp-shim 1)")]
        public async Task OutputIsClean()
        {
            var server = Rpc.Server(new FakeRoomClient());
            var lines = new[]
            {
                Rpc.Modern(1, "server/discover"),
                Rpc.Notify("notifications/initialized"),
                Rpc.Modern(2, "tools/list"),
                "this is not json",
                Rpc.Modern(3, "ping")
            };
            var output = new StringWriter();
            await server.RunAsync(new StringReader(string.Join("\n", lines) + "\n"), output, CancellationToken.None);

            var written = output.ToString().Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal(4, written.Length);                        // the notification gets no line
            foreach (var line in written) Assert.NotNull(JsonNode.Parse(line), "every output line must be JSON");
        }
    }
}
