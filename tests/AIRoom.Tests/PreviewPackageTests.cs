using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using AIRoom.Core;
using AIRoom.Packaging;

namespace AIRoom.Tests
{
    // Executable specification for the unpacked preview package the editor playtest runs from (WP-22).
    // It applies the same file collection as export, but serializes room/scene from editor memory and
    // skips the distribution-only licence rules.

    public sealed class PreviewPackageTests
    {
        [Spec("PZ-PREV-01", "a preview directory is packaged from the project with overridden file contents and matching hashes")]
        public void PreviewPackageValidates()
        {
            var project = ProjectFx.Create();
            var work = Temp.Dir();
            try
            {
                var output = Path.Combine(work, "package");
                var room = ZipPkg.Json.Deserialize<RoomDefinition>(File.ReadAllText(project.PathOf("room.airoom.json")));
                room.Name = "Preview Studio";
                var overrideBytes = Encoding.UTF8.GetBytes(ZipPkg.Json.Serialize(room));

                new PackageBuilder(ZipPkg.Json).BuildDirectory(project.Dir, output,
                    new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["room.airoom.json"] = overrideBytes });

                var source = new DirectoryPackageSource(output);
                var issues = new PackageValidator(ZipPkg.Json).Validate(source,
                    new PackageValidationOptions { ForDistribution = true });
                Assert.Equal(0, issues.Count, Issues.Describe(issues));

                var manifest = PackageReader.ReadManifest(source, ZipPkg.Json);
                var packaged = PackageReader.ReadRoom(source, manifest, ZipPkg.Json);
                Assert.Equal("Preview Studio", packaged.Name, "the overridden room should be the packaged room");

                var file = manifest.Files.First(f => f.Path == "room.airoom.json");
                Assert.Equal(Hash(overrideBytes), file.Sha256, "the manifest hash should describe the overridden bytes");
                Assert.Equal(overrideBytes.Length, file.Size, "the manifest size should describe the overridden bytes");

                Assert.Contains(File.ReadAllText(project.PathOf("room.airoom.json")), "小工作室",
                    "the project file must not be modified by a preview build");
                Assert.True(File.Exists(Path.Combine(output, "assets", "notes.md")), "other project files should be copied");
            }
            finally
            {
                project.Delete();
                Temp.Delete(work);
            }
        }

        [Spec("PZ-PREV-02", "preview builds skip the distribution-only licence gates that export enforces")]
        public void PreviewSkipsDistributionChecks()
        {
            var project = ProjectFx.Create();
            var work = Temp.Dir();
            try
            {
                project.Write("assets/avatar.vrm", new byte[] { 1, 2, 3 });
                project.Manifest.Models.Add(new ModelLicense
                {
                    Path = "assets/avatar.vrm",
                    Name = "Miku",
                    Authors = new List<string> { "Crypton" },
                    License = "VRM1.0",
                    AllowRedistribution = false,
                    CreditNotation = "required"
                });
                project.SaveManifest();

                var export = Path.Combine(work, "export.airoom");
                var failure = Assert.Throws<PackageBuildException>(() => new PackageBuilder(ZipPkg.Json).Build(project.Dir, export));
                Assert.True(failure.Issues.Any(i => i.Code == PackageIssueCodes.RedistributionForbidden),
                    "export must keep rejecting a non-redistributable model");

                var preview = Path.Combine(work, "preview");
                new PackageBuilder(ZipPkg.Json).BuildDirectory(project.Dir, preview);
                Assert.True(File.Exists(Path.Combine(preview, "assets", "avatar.vrm")),
                    "a local preview may still carry the model file");

                var issues = new PackageValidator(ZipPkg.Json).Validate(new DirectoryPackageSource(preview));
                Assert.Equal(0, issues.Count, Issues.Describe(issues));
            }
            finally
            {
                project.Delete();
                Temp.Delete(work);
            }
        }

        [Spec("PZ-PREV-03", "preview output must stay outside the project and override paths must be safe package paths")]
        public void PreviewGuards()
        {
            var project = ProjectFx.Create();
            var work = Temp.Dir();
            try
            {
                var builder = new PackageBuilder(ZipPkg.Json);
                var nested = Path.Combine(project.Dir, "preview");
                Assert.Throws<PackageBuildException>(() => builder.BuildDirectory(project.Dir, nested));
                Assert.False(Directory.Exists(nested), "a rejected output must not be created");
                Assert.Throws<PackageBuildException>(() => builder.BuildDirectory(project.Dir, project.Dir));

                var output = Path.Combine(work, "package");
                foreach (string unsafePath in new[] { "../evil.json", "/rooted.json", "a\\b.json", "assets/../../evil.json", "" })
                {
                    var overrides = new Dictionary<string, byte[]>(StringComparer.Ordinal) { [unsafePath] = new byte[] { 1 } };
                    Assert.Throws<PackageBuildException>(() => builder.BuildDirectory(project.Dir, output, overrides));
                }

                var manifestOverride = new Dictionary<string, byte[]>(StringComparer.Ordinal)
                {
                    [ProjectFx.ManifestPath] = Encoding.UTF8.GetBytes("{}")
                };
                Assert.Throws<PackageBuildException>(() => builder.BuildDirectory(project.Dir, output, manifestOverride));
                Assert.False(Directory.Exists(output), "rejected overrides must not leave an output directory");
            }
            finally
            {
                project.Delete();
                Temp.Delete(work);
            }
        }

        [Spec("PZ-PREV-04", "rebuilding the preview directory removes files left by an earlier build")]
        public void PreviewRebuildIsClean()
        {
            var project = ProjectFx.Create();
            var work = Temp.Dir();
            try
            {
                project.Write(".airoom-editor/history.json", Encoding.UTF8.GetBytes("{}"));
                var output = Path.Combine(work, "package");
                Directory.CreateDirectory(Path.Combine(output, "old"));
                File.WriteAllText(Path.Combine(output, "old", "stale.txt"), "stale");
                File.WriteAllText(Path.Combine(output, ProjectFx.ManifestPath), "{}");

                new PackageBuilder(ZipPkg.Json).BuildDirectory(project.Dir, output);

                Assert.False(File.Exists(Path.Combine(output, "old", "stale.txt")), "stale files must not survive a rebuild");
                Assert.False(Directory.Exists(Path.Combine(output, ".airoom-editor")), "editor data must not be previewed");
                Assert.True(File.Exists(Path.Combine(output, ProjectFx.ManifestPath)), "the rebuilt manifest should exist");
            }
            finally
            {
                project.Delete();
                Temp.Delete(work);
            }
        }

        private static string Hash(byte[] bytes)
        {
            using (var sha = SHA256.Create())
            {
                var hash = sha.ComputeHash(bytes);
                var text = new StringBuilder(hash.Length * 2);
                foreach (byte b in hash) text.Append(b.ToString("x2", CultureInfo.InvariantCulture));
                return text.ToString();
            }
        }
    }
}
