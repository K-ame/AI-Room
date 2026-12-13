using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using AIRoom.Edit;
using AIRoom.Packaging;
using AIRoom.Workbench;

namespace AIRoom.Tests;

public sealed class ProjectAvatarTests
{
    private sealed class Fixture : IDisposable
    {
        public readonly string Root = Directory.CreateTempSubdirectory("airoom-vrm-").FullName;
        public readonly string Folder;
        public readonly ProjectAvatars Library;
        public string Manifest => Path.Combine(Folder, "manifest.airoom.json");
        public string Credits => Path.Combine(Folder, "CREDITS.md");

        public Fixture()
        {
            Folder = ProjectFactory.Create(Path.Combine(Root, "project"), "avatars", "Avatars");
            Library = new ProjectAvatars(Folder);
        }

        public string Model(string name, bool allow = true)
        {
            string file = Path.Combine(Root, name + ".vrm");
            byte[] data = VrmLicenseTests.Glb("""
                {"nodes":[{},{}],"extensions":{"VRMC_vrm":{"meta":{"name":"NAME","authors":["Artist"],
                "allowRedistribution":ALLOW,"creditNotation":"required"},
                "humanoid":{"humanBones":{"hips":{"node":0},"head":{"node":1}}}}}}
                """.Replace("NAME", name).Replace("ALLOW", allow ? "true" : "false"));
            File.WriteAllBytes(file, data);
            return file;
        }

        public void Dispose() => Directory.Delete(Root, true);
    }

    [Spec("E-AVATAR-01", "Import, choose and reopen preserve project and model fields, credit history and player order")]
    public void SelectAndCredit()
    {
        using var f = new Fixture();
        var lib = f.Library;
        var json = JsonNode.Parse(File.ReadAllText(f.Manifest));
        json["custom"] = 17;
        File.WriteAllText(f.Manifest, json.ToJsonString());
        lib.Import(f.Model("Aster"), "assets/a.vrm", false);
        lib.Import(f.Model("Beryl"), "assets/b.vrm", false);
        var status = lib.Inspect();
        Assert.Equal("assets/a.vrm", status.Active);
        Assert.Equal(2, status.Models.Count);
        Assert.True(status.Models.All(m => m.Issues.Single().Code == PackageIssueCodes.CreditsMissing));
        Assert.Equal(2, status.Models.First().Header.Bones.Count);
        json = JsonNode.Parse(File.ReadAllText(f.Manifest));
        json["models"][0]["custom_field"] = "original";
        File.WriteAllText(f.Manifest, json.ToJsonString());
        Assert.True(lib.Select("assets/b.vrm"));
        Assert.False(lib.Select("assets/b.vrm"));
        Assert.Equal("assets/b.vrm", new ProjectAvatars(f.Folder).Inspect().Active);
        json = JsonNode.Parse(File.ReadAllText(f.Manifest));
        Assert.Equal(17, (int)json["custom"]);
        Assert.Equal("assets/b.vrm", (string)json["models"][0]["path"]);
        Assert.Equal("original", (string)json["models"][1]["custom_field"]);
        Assert.False(ProjectExporter.Export(f.Folder, Path.Combine(f.Root, "before.airoom")).Ok);
        File.WriteAllText(f.Credits, "# Credits\n\nExisting work");
        Assert.True(lib.Credit("assets/b.vrm"));
        string text = File.ReadAllText(f.Credits);
        Assert.True(text.StartsWith("# Credits\n\nExisting work", StringComparison.Ordinal));
        Assert.True(text.Contains("Artist") && text.Contains("Beryl"));
        Assert.False(lib.Credit("assets/b.vrm"));
        Assert.Equal(text, File.ReadAllText(f.Credits));
        Assert.False(lib.Inspect().HasIssues);
        Assert.True(ProjectExporter.Export(f.Folder, Path.Combine(f.Root, "after.airoom")).Ok);
    }

    [Spec("E-AVATAR-02", "Invalid replacements and unsafe targets leave the old model and its license untouched")]
    public void InvalidReplacement()
    {
        using var f = new Fixture();
        var lib = f.Library;
        string original = f.Model("Original");
        lib.Import(original, "assets/original.vrm", false);
        string before = File.ReadAllText(f.Manifest);
        string bad = Path.Combine(f.Root, "broken.vrm");
        File.WriteAllText(bad, "not a GLB");
        Assert.Throws<InvalidDataException>(() => lib.Import(bad, "assets/original.vrm", true));
        Assert.Throws<IOException>(() => lib.Import(f.Model("New"), "assets/original.vrm", false));
        Assert.Throws<ArgumentException>(() => lib.Import(original, "assets/../escaped.vrm", false));
        Assert.Throws<ArgumentException>(() => lib.Select("../Original.vrm"));
        Assert.Throws<ArgumentException>(() => lib.Credit("assets/no.vrm"));
        Assert.Equal(before, File.ReadAllText(f.Manifest));
        string dest = Path.Combine(f.Folder, "assets", "original.vrm");
        Assert.True(File.ReadAllBytes(original).SequenceEqual(File.ReadAllBytes(dest)));
        if (OperatingSystem.IsWindows())
        {
            using var held = new FileStream(f.Manifest, FileMode.Open, FileAccess.Read, FileShare.Read);
            var error = Assert.Throws<Exception>(() => lib.Import(f.Model("Locked"), "assets/original.vrm", true));
            Assert.True(error is IOException or UnauthorizedAccessException);
            Assert.True(File.ReadAllBytes(original).SequenceEqual(File.ReadAllBytes(dest)));
            Assert.Equal(before, File.ReadAllText(f.Manifest));
            Assert.Equal(1, Directory.GetFiles(Path.GetDirectoryName(dest)).Length);
        }
        lib.Import(f.Model("New"), "assets/original.vrm", true);
        Assert.Equal("New", lib.Inspect().Models.Single().License.Name);
    }

    [Spec("E-AVATAR-04", "A legacy avatar is discoverable and can be registered without rewriting its binary")]
    public void LegacyFallback()
    {
        using var f = new Fixture();
        string file = Path.Combine(f.Folder, "assets", "avatar.vrm");
        File.Copy(f.Model("Legacy"), file);
        var stamp = File.GetLastWriteTimeUtc(file);
        Assert.Equal("assets/avatar.vrm", f.Library.Inspect().Active);
        Assert.True(f.Library.Inspect().Models.Single().Issues.Any(i => i.Code == PackageIssueCodes.ModelNotListed));
        Assert.True(f.Library.Select("assets/avatar.vrm"));
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(file));
        Assert.Equal("Legacy", f.Library.Inspect().Models.Single().License.Name);
        Assert.Equal(PackageIssueCodes.CreditsMissing, f.Library.Inspect().Models.Single().Issues.Single().Code);
    }

    [Spec("E-AVATAR-03", "Inactive files are still checked and a missing choice falls through like playback")]
    public void MissingAndRestricted()
    {
        using var f = new Fixture();
        f.Library.Import(f.Model("One"), "assets/one.vrm", false);
        f.Library.Import(f.Model("Two", false), "assets/two.vrm", false);
        f.Library.Credit("assets/two.vrm");
        var state = f.Library.Inspect();
        Assert.True(state.HasIssues);
        Assert.Equal(PackageIssueCodes.RedistributionForbidden, state.Models[1].Issues.Single().Code);
        File.Delete(Path.Combine(f.Folder, "assets", "one.vrm"));
        state = f.Library.Inspect();
        Assert.Equal("assets/two.vrm", state.Active);
        Assert.True(state.Models[0].Issues.Any(i => i.Code == PackageIssueCodes.ModelNotListed));
        Assert.Throws<InvalidDataException>(() => f.Library.Select("assets/one.vrm"));
        Assert.False(ProjectExporter.Export(f.Folder, Path.Combine(f.Root, "no.airoom")).Ok);
    }
}
