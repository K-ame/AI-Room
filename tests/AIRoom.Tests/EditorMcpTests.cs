using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using AIRoom.Editing;
using AIRoom.Mcp;
using AIRoom.Workbench;

namespace AIRoom.Tests
{
    public sealed class EditorMcpTests
    {
        [Spec("E-MCP-01", "editor mode advertises only authoring tools and keeps runtime tools out")]
        public async Task Discover()
        {
            var server = new McpServer(new EditorTools(Path.GetTempPath()));
            var discovery = await Rpc.Call(server, Rpc.Modern(1, "server/discover"));
            Assert.Contains((string)discovery["result"]["instructions"], "editor_inspect");
            var tools = await Rpc.Call(server, Rpc.Modern(2, "tools/list"));
            var names = tools["result"]["tools"].AsArray().Select(t => (string)t["name"]).ToList();
            Assert.True(names.Contains("editor_create") && names.Contains("editor_capture") &&
                names.Contains("editor_apply") && names.Contains("editor_export") && names.Contains("editor_asset") &&
                names.Contains("editor_model") && names.Contains("editor_avatar") && names.Contains("editor_credits"));
            Assert.True(names.All(name => name.StartsWith("editor_", StringComparison.Ordinal)));
            var unknown = await Rpc.Call(server, Rpc.Modern(3, "tools/call", """{"name":"room_plan"}"""));
            Assert.Equal(-32602, (int)unknown["error"]["code"]);
        }

        [Spec("E-MCP-02", "stdio clients can initialize and operate the live editor without a host or API key")]
        public async Task Session()
        {
            using var folder = new TemporaryProject();
            var server = new McpServer(new EditorTools(folder.Project));
            var handshake = await Rpc.Call(server, Rpc.Req(1, "initialize",
                """{"protocolVersion":"2025-11-25","clientInfo":{"name":"test","version":"1"},"capabilities":{}}"""));
            Assert.Equal("2025-11-25", (string)handshake["result"]["protocolVersion"]);
            var listed = await Rpc.Call(server, Rpc.Req(2, "tools/list", "{}"));
            Assert.True(listed["result"]["tools"].AsArray().Count >= 14);
            async Task<JsonNode> Call(string tool, string args, bool fail = false)
            {
                var answer = await Rpc.Call(server, Rpc.Req(3, "tools/call",
                    "{\"name\":\"editor_" + tool + "\",\"arguments\":" + args + "}"));
                Assert.Equal(fail, (bool)answer["result"]["isError"]);
                return JsonNode.Parse((string)answer["result"]["content"][0]["text"]);
            }

            var created = await Call("create", """{"id":"example","title":"Editable"}""");
            Assert.True((bool)created["ok"]);
            await Call("create", """{"id":"example","title":"Overwrite"}""", true);
            var doc = new ProjectDocument(StudioTests.Room(), StudioTests.Scene());
            var live = new LiveEditor(doc);
            await using var pipe = new EditorPipe(folder.Project, (request, _) => Task.FromResult(live.Execute(request)));
            var info = await Call("inspect", "{}");
            Assert.Equal(live.Revision, (string)info["revision"]);
            string args = "{\"revision\":\"" + live.Revision +
                "\",\"plan\":{\"schema\":\"airoom.edit-plan/0.1\",\"operations\":[{\"op\":\"set_visible\",\"id\":\"desk_main\",\"visible\":false}]}}";
            var applied = await Call("apply", args);
            Assert.True((bool)applied["dirty"]);
            Assert.True(doc.IsDirty);
            var stale = await Call("apply", args, true);
            Assert.Equal("stale_revision", (string)stale["error"]);
            await Call("inspect", """{"action":"save"}""", true);
            Assert.True(doc.IsDirty);
        }

        [Spec("E-MCP-03", "a real stdio client can send unescaped UTF-8 project titles on Windows and Linux")]
        public async Task Utf8Stdio()
        {
            using var folder = new TemporaryProject();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var start = new ProcessStartInfo("dotnet")
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = new UTF8Encoding(false)
            };
            start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "airoom-mcp.dll"));
            start.ArgumentList.Add("--editor");
            start.ArgumentList.Add(folder.Project);
            using var server = Process.Start(start);
            try
            {
                await server.StandardInput.WriteLineAsync(Rpc.Req(1, "initialize", """{"protocolVersion":"2025-11-25"}"""));
                await server.StandardInput.WriteLineAsync(Rpc.Req(2, "tools/call",
                    """{"name":"editor_create","arguments":{"id":"blank","title":"接口测试・夜 🎧"}}"""));
                server.StandardInput.Close();
                await server.StandardOutput.ReadLineAsync(timeout.Token);
                var reply = JsonNode.Parse(await server.StandardOutput.ReadLineAsync(timeout.Token));
                await server.WaitForExitAsync(timeout.Token);
                Assert.Equal(2, (int)reply["id"]);
                Assert.False((bool)reply["result"]["isError"]);
                var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(folder.Project, "manifest.airoom.json")));
                Assert.Equal("接口测试・夜 🎧", (string)manifest["title"]);
            }
            finally
            {
                if (!server.HasExited) { server.Kill(); await server.WaitForExitAsync(); }
            }
        }

        private sealed class TemporaryProject : IDisposable
        {
            private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("editor-mcp-");
            public string Project => Path.Combine(_root.FullName, "new");
            public void Dispose() => _root.Delete(true);
        }
    }
}
