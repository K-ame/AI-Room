using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AIRoom.Core;
using AIRoom.Edit;
using AIRoom.Editing;
using AIRoom.Packaging;
using AIRoom.Settings;

namespace AIRoom.Tests
{
    /// <summary>Executable form of the export / install / play half of docs/spec/authoring.md.</summary>
    public sealed class CliPipelineTests
    {
        // ---------------------------------------------------------------- helpers

        /// <summary>
        /// A valid project: the sample scene, settings and asset plus a room without performances, so
        /// export needs no clip library. Copied because export writes into the folder.
        /// </summary>
        private static string NewProject(string root, string id, string title)
        {
            string project = Path.Combine(root, "project-" + id);
            Copy(Path.Combine(Fx.RepoRoot, "samples", "projects", "studio_01"), project);

            // The sample room's performances reference clips that only exist in an author's editor
            // folder; dropping them keeps the fixture exportable without inventing a clip library.
            string roomPath = Path.Combine(project, "room.airoom.json");
            RoomDefinition room = JsonSerializer.Deserialize<RoomDefinition>(
                File.ReadAllText(roomPath), TestJson());
            room.Performances = null;
            File.WriteAllText(roomPath,
                JsonSerializer.Serialize(RoomCanonicalizer.Normalize(room), TestJson()));

            var manifest = new PackageManifest
            {
                Schema = "airoom.package/0.1",
                Id = id,
                Version = "1.2.3",
                Kind = PackageKinds.Room,
                Title = title,
                License = new LicenseInfo { Id = "CC-BY-4.0" },
                Rating = "everyone",
                Entry = new EntryInfo { Room = "room.airoom.json" },
                Models = new List<ModelLicense>()
            };
            File.WriteAllText(Path.Combine(project, "manifest.airoom.json"),
                JsonSerializer.Serialize(manifest, TestJson()));
            return project;
        }

        private static JsonSerializerOptions TestJson()
        {
            return new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
                DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
                WriteIndented = true
            };
        }

        private static void Copy(string source, string target)
        {
            Directory.CreateDirectory(target);
            foreach (string directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(source, directory);
                Directory.CreateDirectory(Path.Combine(target, relative));
            }
            foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(source, file);
                string destination = Path.Combine(target, relative);
                string parent = Path.GetDirectoryName(destination);
                if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                File.Copy(file, destination, true);
            }
        }

        private static string TempDir()
        {
            string dir = Path.Combine(Path.GetTempPath(), "airoom-cli-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static void TryDelete(string dir)
        {
            try { Directory.Delete(dir, true); }
            catch (Exception) { }
        }

        private static List<string> Entries(string packagePath)
        {
            var names = new List<string>();
            using (var archive = ZipFile.OpenRead(packagePath))
                foreach (ZipArchiveEntry entry in archive.Entries)
                    names.Add(entry.FullName);
            return names;
        }

        private static string Sha256(string path)
        {
            using (var sha = SHA256.Create())
            using (var stream = File.OpenRead(path))
                return Convert.ToHexString(sha.ComputeHash(stream));
        }

        private static string WriteRoom(string project, Action<RoomDefinition> change)
        {
            RoomDefinition room = JsonSerializer.Deserialize<RoomDefinition>(
                File.ReadAllText(Path.Combine(project, "room.airoom.json")), TestJson());
            change(room);
            string path = Path.Combine(project, "room.airoom.json");
            File.WriteAllText(path, JsonSerializer.Serialize(RoomCanonicalizer.Normalize(room), TestJson()));
            return path;
        }

        // ------------------------------------------------------------------ specs

        [Spec("E-CLI-01", "export writes a deterministic package and never packs editor data, .git or a previous export")]
        public void ExportPackage()
        {
            string dir = TempDir();
            try
            {
                string project = NewProject(dir, "export-test", "导出测试");
                Directory.CreateDirectory(Path.Combine(project, ".git"));
                File.WriteAllText(Path.Combine(project, ".git", "config"), "ignored");

                string first = Path.Combine(dir, "first.airoom");
                string second = Path.Combine(dir, "second.airoom");
                ProjectExportResult one = ProjectExporter.Export(project, first);
                Assert.True(one.Ok, one.Error + ": " + one.Message);
                Assert.Equal("export-test", one.Id);
                Assert.Equal("1.2.3", one.Version);
                Assert.Equal("导出测试", one.Title);
                Assert.True(one.Bytes > 0, "package is empty");

                ProjectExportResult two = ProjectExporter.Export(project, second);
                Assert.True(two.Ok, two.Error + ": " + two.Message);
                Assert.Equal(Sha256(first), Sha256(second));

                var names = Entries(first);
                Assert.True(names.Contains("manifest.airoom.json"), "manifest missing");
                Assert.True(names.Contains("room.airoom.json"), "room missing");
                Assert.True(names.Contains("scene.airoom.json"), "scene missing");
                Assert.True(names.Contains(ClipManifest.FileName), "the runtime clip map must always be generated");
                Assert.False(names.Exists(name => name.StartsWith(".git/", StringComparison.Ordinal)), ".git was packed");
                Assert.False(names.Exists(name => name.StartsWith(".airoom-editor/", StringComparison.Ordinal)),
                    "editor data was packed");

                // Exporting into the project folder must not fold the previous package into the next one.
                string inside = Path.Combine(project, "inside.airoom");
                ProjectExportResult three = ProjectExporter.Export(project, inside);
                Assert.True(three.Ok, three.Error + ": " + three.Message);
                ProjectExportResult four = ProjectExporter.Export(project, inside);
                Assert.True(four.Ok, four.Error + ": " + four.Message);
                Assert.False(Entries(inside).Exists(name => name.EndsWith(".airoom", StringComparison.Ordinal)),
                    "a previous export was packed");
            }
            finally
            {
                TryDelete(dir);
            }
        }

        [Spec("E-CLI-02", "export refuses missing files, invalid settings, invalid rooms and unresolved clips before writing")]
        public void ExportPreflight()
        {
            string dir = TempDir();
            try
            {
                string project = NewProject(dir, "preflight-test", "预检");
                string output = Path.Combine(dir, "out.airoom");
                string originalRoom = File.ReadAllText(Path.Combine(project, "room.airoom.json"));

                File.Delete(Path.Combine(project, "manifest.airoom.json"));
                ProjectExportResult noManifest = ProjectExporter.Export(project, output);
                Assert.Equal("manifest_missing", noManifest.Error);
                Assert.False(File.Exists(output), "a rejected export must not leave a package");

                string manifest = JsonSerializer.Serialize(new PackageManifest
                {
                    Schema = "airoom.package/0.1",
                    Id = "preflight-test",
                    Version = "1.0.0",
                    Kind = PackageKinds.Room,
                    Title = "预检",
                    License = new LicenseInfo { Id = "CC-BY-4.0" },
                    Entry = new EntryInfo { Room = "room.airoom.json" }
                }, TestJson());
                File.WriteAllText(Path.Combine(project, "manifest.airoom.json"), manifest);

                File.WriteAllText(Path.Combine(project, AuthorSettingsValidator.FileName),
                    "{\"schema\":\"airoom.settings/0.1\",\"features\":[{\"id\":\"Bad Id\",\"label\":\"x\"}]}");
                ProjectExportResult badSettings = ProjectExporter.Export(project, output);
                Assert.Equal("settings_invalid", badSettings.Error);
                Assert.True(badSettings.Issues.Count > 0, "settings errors should be reported");
                File.Delete(Path.Combine(project, AuthorSettingsValidator.FileName));

                WriteRoom(project, room => room.Zones[1].Id = room.Zones[0].Id);
                ProjectExportResult badRoom = ProjectExporter.Export(project, output);
                Assert.Equal("room_invalid", badRoom.Error);
                File.WriteAllText(Path.Combine(project, "room.airoom.json"), originalRoom);

                // A duplicated clip id passes the room validator (the id exists) but not the preflight.
                WriteRoom(project, room =>
                {
                    room.Performances = new List<PerformanceDef>
                    {
                        new PerformanceDef
                        {
                            Id = "idle",
                            Match = new PerformanceMatchDef { Verb = "idle" },
                            Body = new PerformanceBodyDef { Clip = "anim/dup" }
                        }
                    };
                });
                Directory.CreateDirectory(Path.Combine(project, ".airoom-editor"));
                File.WriteAllText(Path.Combine(project, ".airoom-editor", "clips.json"),
                    "{\"schema\":\"" + AIRoom.Editing.EditorClipLibrary.SchemaId + "\",\"clips\":[" +
                    "{\"id\":\"anim/dup\",\"asset\":\"assets/studio_kit.gltf\",\"animation\":\"Take 001\"}," +
                    "{\"id\":\"anim/dup\",\"asset\":\"assets/studio_kit.gltf\",\"animation\":\"Take 002\"}]}");
                ProjectExportResult badClip = ProjectExporter.Export(project, output);
                Assert.Equal("clip_preflight_failed", badClip.Error);
                Assert.False(File.Exists(output), "a rejected export must not leave a package");
            }
            finally
            {
                TryDelete(dir);
            }
        }

        [Spec("E-CLI-03", "install puts a package into the library and reports duplicate and unreadable packages")]
        public void InstallPackage()
        {
            string dir = TempDir();
            try
            {
                string project = NewProject(dir, "install-test", "安装测试");
                string package = Path.Combine(dir, "install-test.airoom");
                ProjectExportResult exported = ProjectExporter.Export(project, package);
                Assert.True(exported.Ok, exported.Error + ": " + exported.Message);

                string library = Path.Combine(dir, "library");
                ProjectInstallResult installed = ProjectInstaller.Install(package, library);
                Assert.True(installed.Ok, installed.Error + ": " + installed.Message);
                Assert.Equal("install-test", installed.Id);
                Assert.Equal("1.2.3", installed.Version);
                Assert.True(Directory.Exists(installed.Path), "installed directory is missing");
                Assert.True(File.Exists(Path.Combine(installed.Path, "room.airoom.json")));
                Assert.True(File.Exists(Path.Combine(library, "index.json")));

                ProjectInstallResult again = ProjectInstaller.Install(package, library);
                Assert.False(again.Ok);
                Assert.Equal("already_installed", again.Error);

                ProjectInstallResult missing = ProjectInstaller.Install(Path.Combine(dir, "nope.airoom"), library);
                Assert.Equal("package_missing", missing.Error);

                string junk = Path.Combine(dir, "junk.airoom");
                File.WriteAllText(junk, "not a zip");
                ProjectInstallResult unreadable = ProjectInstaller.Install(junk, library);
                Assert.False(unreadable.Ok);
                Assert.Equal("package_unreadable", unreadable.Error);
            }
            finally
            {
                TryDelete(dir);
            }
        }

        [Spec("E-CLI-04", "play resolves an installed package and builds the same host/player arguments as the shell")]
        public void PlaybackPlanAndArguments()
        {
            string dir = TempDir();
            try
            {
                string project = NewProject(dir, "play-test", "播放测试");
                string package = Path.Combine(dir, "play-test.airoom");
                Assert.True(ProjectExporter.Export(project, package).Ok, "export failed");

                string library = Path.Combine(dir, "library");
                ProjectInstallResult installed = ProjectInstaller.Install(package, library);
                Assert.True(installed.Ok, installed.Error + ": " + installed.Message);

                ResolvedPackage resolved = PlaybackCommand.ResolvePackage(new PlayOptions
                {
                    Id = "play-test",
                    LibraryRoot = library
                });
                Assert.Equal("play-test", resolved.Id);
                Assert.Equal("1.2.3", resolved.Version);
                Assert.Equal("播放测试", resolved.Title);
                Assert.Equal(installed.Path, resolved.Directory);
                Assert.True(File.Exists(resolved.RoomPath), "room path should exist");

                var plan = new PlaybackPlan
                {
                    Id = "play-test",
                    Version = "1.2.3",
                    Title = "播放测试",
                    PackageDirectory = resolved.Directory,
                    RoomPath = resolved.RoomPath,
                    Surface = "window",
                    TokenPath = Path.Combine(dir, "token"),
                    StatePath = Path.Combine(dir, "state.json"),
                    PlayerLogPath = Path.Combine(dir, "player.log")
                };

                List<string> host = PlaybackCommand.HostArguments(plan);
                Assert.SequenceEqual(new[]
                {
                    "--room", plan.RoomPath,
                    "--port", "0",
                    "--token-file", plan.TokenPath,
                    "--state", plan.StatePath
                }, host);

                List<string> player = PlaybackCommand.PlayerArguments(plan, "http://127.0.0.1:1234", "zh-CN");
                Assert.SequenceEqual(new[]
                {
                    "--package", plan.PackageDirectory,
                    "--host", "http://127.0.0.1:1234",
                    "--token-file", plan.TokenPath,
                    "--supervised",
                    "--surface", "window",
                    "--title", plan.Title,
                    "-logFile", plan.PlayerLogPath,
                    "--language", "zh-CN"
                }, player);

                List<string> noLanguage = PlaybackCommand.PlayerArguments(plan, "http://127.0.0.1:1", null);
                Assert.False(noLanguage.Contains("--language"), "an unset language must follow the OS");

                // An unpacked package directory works without the library.
                string unpacked = Path.Combine(dir, "unpacked");
                ZipFile.ExtractToDirectory(package, unpacked);
                ResolvedPackage byDirectory = PlaybackCommand.ResolvePackage(new PlayOptions
                {
                    PackageDirectory = unpacked
                });
                Assert.Equal("play-test", byDirectory.Id);
                Assert.True(File.Exists(byDirectory.RoomPath));

                PlaybackPlanException unknown = Assert.Throws<PlaybackPlanException>(() =>
                    PlaybackCommand.ResolvePackage(new PlayOptions { Id = "missing", LibraryRoot = library }));
                Assert.Equal("not_installed", unknown.Code);

                PlaybackPlanException both = Assert.Throws<PlaybackPlanException>(() =>
                    PlaybackCommand.ResolvePackage(new PlayOptions
                    {
                        Id = "play-test",
                        PackageDirectory = unpacked,
                        LibraryRoot = library
                    }));
                Assert.Equal("usage", both.Code);

                PlaybackPlanException surface = Assert.Throws<PlaybackPlanException>(() =>
                    PlaybackCommand.CreatePlan(new PlayOptions
                    {
                        PackageDirectory = unpacked,
                        Surface = "hologram"
                    }));
                Assert.Equal("usage", surface.Code);
            }
            finally
            {
                TryDelete(dir);
            }
        }
    }
}
