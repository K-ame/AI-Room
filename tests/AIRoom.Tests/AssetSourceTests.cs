using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using AIRoom.Editing;
using AIRoom.Mcp;
using AIRoom.Workbench;

namespace AIRoom.Tests;

public sealed class AssetSourceTests
{
    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("airoom-source-");
        public string Library => Path.Combine(_root.FullName, "library");
        public string Inbox => Path.Combine(Project, ".airoom-editor", "inbox");
        public string Project { get; }
        public string FileName => Path.Combine(Library, "头像", "Actor 01.vrm");
        public AssetSources Sources { get; }

        public Fixture()
        {
            Project = ProjectFactory.Create(Path.Combine(_root.FullName, "project"), "assets", "Import");
            Directory.CreateDirectory(Path.GetDirectoryName(FileName));
            File.WriteAllBytes(FileName, VrmLicenseTests.Glb("""
                {"extensions":{"VRMC_vrm":{"meta":{"name":"Aoi","allowRedistribution":false}}}}
                """));
            File.WriteAllText(Path.Combine(Library, "ignore.txt"), "do not list");
            File.WriteAllText(Path.Combine(_root.FullName, "outside.vrm"), "private");
            Sources = new AssetSources(Library);
        }
        public void Dispose() => _root.Delete(true);
    }

    [Spec("E-SOURCE-01", "A read-only root reveals only supported files and can inspect VRM terms before import")]
    public void Browse()
    {
        using var f = new Fixture();
        var files = f.Sources.Browse();
        Assert.Equal("头像", files.Entries.Single().Source);
        Assert.Equal("folder", files.Entries.Single().Kind);
        var next = f.Sources.Browse("头像");
        Assert.Equal("头像/Actor 01.vrm", next.Entries.Single().Source);
        Assert.Equal("vrm", next.Entries.Single().Kind);
        Assert.False(Directory.Exists(f.Inbox));
        foreach (string bad in new[] { "../outside.vrm", "/outside.vrm", "C:/outside.vrm", "头像/../outside.vrm",
            "头像\\Actor 01.vrm", "ignore.txt", "头像/Actor 01.vrm:more.vrm", "头像//Actor 01.vrm" })
            Assert.Throws<ArgumentException>(() => f.Sources.Describe(bad));
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(Path.Combine(f.Library, "link"), Path.GetDirectoryName(f.Library));
            Assert.Throws<ArgumentException>(() => f.Sources.Describe("link/outside.vrm"));
            Assert.Equal(1, f.Sources.Browse().Entries.Count);
        }
        Assert.False(Directory.Exists(f.Inbox));
    }

    [Spec("E-SOURCE-02", "MCP stages one unique file per request and cleans up after success or rejection")]
    public async Task Stage()
    {
        using var f = new Fixture();
        var server = new McpServer(new EditorTools(f.Project, assetRoot: f.Library));
        async Task<JsonNode> Call(string tool, string args, bool fail = false)
        {
            var answer = await Rpc.Call(server, Rpc.Modern(2, "tools/call",
                "{\"name\":\"editor_" + tool + "\",\"arguments\":" + args + "}"));
            Assert.Equal(fail, (bool)answer["result"]["isError"]);
            return JsonNode.Parse((string)answer["result"]["content"][0]["text"]);
        }
        var info = await Call("sources", """{"source":"头像/Actor 01.vrm"}""");
        Assert.Equal("Aoi", (string)info["result"]["header"]["license"]["name"]);
        Assert.False((bool)info["result"]["header"]["license"]["allow_redistribution"]);
        var listing = await Call("sources", """{"folder":"头像"}""");
        Assert.Equal("头像/Actor 01.vrm", (string)listing["result"]["entries"][0]["source"]);
        await Call("sources", """{"source":"../outside.vrm"}""", true);

        Directory.CreateDirectory(f.Inbox);
        string userFile = Path.Combine(f.Inbox, "Actor 01.vrm");
        File.WriteAllText(userFile, "stay");
        var doc = new ProjectDocument(StudioTests.Room(), StudioTests.Scene());
        string received = null;
        var live = new LiveEditor(doc, surface: command =>
        {
            received = command.Asset;
            var staged = Path.Combine(f.Inbox, command.Inbox);
            Assert.True(File.ReadAllBytes(f.FileName).SequenceEqual(File.ReadAllBytes(staged)));
            return new { Asset = received };
        });
        await using var pipe = new EditorPipe(f.Project, (request, _) => Task.FromResult(live.Execute(request)));
        var body = new JsonObject { ["source"] = "头像/Actor 01.vrm", ["revision"] = "old" };
        await Call("import", body.ToJsonString(), true);
        Assert.Null(received);
        Assert.Equal(1, Directory.GetFiles(f.Inbox).Length);
        body["revision"] = live.Revision;
        await Call("import", body.ToJsonString());
        Assert.Equal("Actor 01.vrm", received);
        body["asset"] = "alternate.vrm";
        await Call("import", body.ToJsonString());
        Assert.Equal("alternate.vrm", received);
        body["asset"] = "mismatch.glb";
        await Call("import", body.ToJsonString(), true);
        Assert.Equal(1, Directory.GetFiles(f.Inbox).Length);
        Assert.Equal("stay", File.ReadAllText(userFile));
        Assert.True(File.Exists(f.FileName));
    }
}
