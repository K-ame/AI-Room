using System;
using System.IO;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using AIRoom.Editing;
using AIRoom.Workbench;

namespace AIRoom.Tests
{
    public sealed class EditorPipeTests
    {
        [Spec("E-LIVE-09", "two clients use the same editor and exactly one conflicting writer succeeds")]
        public void SharedEditor() => Run().GetAwaiter().GetResult();

        private static async Task Run()
        {
            string root = Path.Combine(Path.GetTempPath(), "airoom-test-" + Guid.NewGuid().ToString("N"));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var host = new LiveEditor(new ProjectDocument(StudioTests.Room(), StudioTests.Scene()));
            await using var server = new EditorPipe(root, (request, _) => Task.FromResult(host.Execute(request)));
            var input = new JsonObject { ["action"] = "inspect" };
            var info = await EditorPipe.SendAsync(root + Path.DirectorySeparatorChar, input, timeout.Token);
            Assert.True((bool)info["ok"]);
            Assert.Equal(host.Revision, (string)info["revision"]);
            var revision = (string)info["revision"];
            Task<JsonObject> Change() => EditorPipe.SendAsync(root, new JsonObject
            {
                ["action"] = "apply", ["revision"] = revision,
                ["plan"] = JsonNode.Parse("""
                    {"schema":"airoom.edit-plan/0.1","operations":[{"op":"set_visible","id":"desk_main","visible":false}]}
                    """)
            }, timeout.Token);
            var replies = await Task.WhenAll(Change(), Change());
            Assert.True((bool)replies[0]["ok"] != (bool)replies[1]["ok"]);
            Assert.Equal("stale_revision", (string)(replies[0]["error"] ?? replies[1]["error"]));
            Assert.True((bool)(await EditorPipe.SendAsync(root, input, timeout.Token))["dirty"]);
        }

        [Spec("E-LIVE-10", "client disconnects and invalid requests never stop later editor requests")]
        public void Recovery() => Recover().GetAwaiter().GetResult();

        private static async Task Recover()
        {
            string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            int calls = 0;
            await using var server = new EditorPipe(root, (request, _) =>
            {
                if (++calls == 1) throw new InvalidOperationException("bad command");
                return Task.FromResult(new JsonObject { ["ok"] = true, ["label"] = "画板" });
            });
            var bad = await EditorPipe.SendAsync(root, new JsonObject(), timeout.Token);
            Assert.False((bool)bad["ok"]);
            var next = await EditorPipe.SendAsync(root, new JsonObject(), timeout.Token);
            Assert.Equal("画板", (string)next["label"]);
        }
    }
}
