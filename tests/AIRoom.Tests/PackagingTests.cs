using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using AIRoom.Core;
using AIRoom.Host;
using AIRoom.Packaging;

namespace AIRoom.Tests
{
    // Executable specification for docs/spec/package-format.md section 6 (WP-09).
    // Pure in-memory: no zip, no disk. The real-zip, library and export tests live in PackagingZipTests.cs.

    public sealed class PackagingTests
    {
        private const string ManifestPath = "manifest.airoom.json";

        [Spec("P-01", "a valid package passes validation with both distribution flags (R-PKG-1..14)")]
        public void ValidPackagePasses()
        {
            var pkg = Pkg.Valid();
            Assert.Equal(0, Issues.Validate(pkg.Source).Count, Issues.Describe(Issues.Validate(pkg.Source)));
            Assert.Equal(0, Issues.Validate(pkg.Source, true).Count, Issues.Describe(Issues.Validate(pkg.Source, true)));
        }

        [Spec("P-02", "manifest missing, malformed and oversized (R-PKG-1)")]
        public void ManifestProblems()
        {
            var missing = Pkg.Valid();
            missing.Source.Remove(ManifestPath);
            Issues.Has(Issues.Validate(missing.Source), PackageIssueCodes.ManifestMissing);

            var malformed = new[]
            {
                "",
                "not json",
                "[]",
                "{ \"schema\": "
            };
            foreach (var text in malformed)
            {
                var pkg = Pkg.Valid();
                pkg.Source.SetContent(ManifestPath, Encoding.UTF8.GetBytes(text));
                Issues.Has(Issues.Validate(pkg.Source), PackageIssueCodes.ManifestInvalid);
            }

            var binary = Pkg.Valid();
            binary.Source.SetContent(ManifestPath, new byte[] { 0, 1, 2, 255, 254, 0 });
            Issues.Has(Issues.Validate(binary.Source), PackageIssueCodes.ManifestInvalid);

            var oversized = Pkg.Valid();
            Issues.Has(Issues.Validate(oversized.Source, false, new PackageLimits { MaxJsonBytes = 10 }),
                PackageIssueCodes.TooLarge, ManifestPath);
        }

        [Spec("P-03", "unsafe paths are reported and never read (R-PKG-2)")]
        public void UnsafePaths()
        {
            var paths = new[]
            {
                "../evil.json",
                "/abs.json",
                "a\\b.json",
                "C:/x.json",
                "a//b.json",
                "bad\u0001.json",
                new string('a', 201) + ".json",
                "assets/../../x.json"
            };

            var pkg = Pkg.Valid();
            foreach (var path in paths) pkg.Source.Add(path, Encoding.UTF8.GetBytes("x"));
            pkg.Source.AddDirectory("../d/");

            var issues = Issues.Validate(pkg.Source);
            foreach (var path in paths) Issues.Has(issues, PackageIssueCodes.UnsafePath, path);
            Issues.Has(issues, PackageIssueCodes.UnsafePath, "../d/");

            foreach (var path in paths.Concat(new[] { "../d/" }))
            {
                Assert.False(pkg.Source.ReadPaths.Contains(path), "ReadAllBytes must not be called for unsafe path " + path);
                Assert.False(pkg.Source.HashPaths.Contains(path), "ComputeSha256 must not be called for unsafe path " + path);
            }
        }

        [Spec("P-04", "file type whitelist, forbidden types and nested archives (R-PKG-5)")]
        public void FileTypes()
        {
            var forbidden = new[]
            {
                "exe", "dll", "so", "dylib", "bat", "cmd", "sh", "ps1", "py", "js", "ts", "lua", "cs", "jar",
                "msi", "com", "scr", "unity3d", "assetbundle", "unitypackage", "asset", "prefab", "unity"
            };
            var nested = new[] { "zip", "7z", "rar", "tar", "gz", "airoom" };

            var pkg = Pkg.Valid();
            foreach (var ext in forbidden) pkg.Source.Add("files/x." + ext, Encoding.UTF8.GetBytes("x"));
            foreach (var ext in nested) pkg.Source.Add("files/x." + ext, Encoding.UTF8.GetBytes("x"));
            pkg.Source.Add("files/x.qqq", Encoding.UTF8.GetBytes("x"));
            pkg.Source.Add("README", Encoding.UTF8.GetBytes("x"));
            pkg.Source.Add("P.PNG", Encoding.UTF8.GetBytes("x"));
            pkg.Source.Add("evil.png.exe", Encoding.UTF8.GetBytes("x"));

            var issues = Issues.Validate(pkg.Source);
            foreach (var ext in forbidden) Issues.Has(issues, PackageIssueCodes.ForbiddenType, "files/x." + ext);
            foreach (var ext in nested) Issues.Has(issues, PackageIssueCodes.NestedArchive, "files/x." + ext);
            Issues.Has(issues, PackageIssueCodes.UnknownType, "files/x.qqq");
            Issues.Has(issues, PackageIssueCodes.UnknownType, "README");
            Issues.Has(issues, PackageIssueCodes.ForbiddenType, "evil.png.exe");
            Assert.False(issues.Any(i => i.Path == "P.PNG" &&
                (i.Code == PackageIssueCodes.ForbiddenType || i.Code == PackageIssueCodes.UnknownType || i.Code == PackageIssueCodes.NestedArchive)),
                "allowed extensions are case-insensitive: " + Issues.Describe(issues));
        }

        [Spec("C-09", "package-format.md allows exactly these extensions, including .ogg/.wav audio (WP-13)")]
        public void AllowedExtensionsMatchSpec()
        {
            var allowed = new[]
            {
                "json", "png", "jpg", "jpeg", "webp", "gltf", "glb", "bin", "vrm", "txt", "md", "ogg", "wav"
            };

            var pkg = Pkg.Valid();
            foreach (var ext in allowed) pkg.Source.Add("files/x." + ext, Encoding.UTF8.GetBytes("x"));
            var issues = Issues.Validate(pkg.Source);
            foreach (var ext in allowed)
                Assert.False(issues.Any(i => i.Path == "files/x." + ext && i.Code == PackageIssueCodes.UnknownType),
                    "package-format.md lists ." + ext + " as allowed: " + Issues.Describe(issues));

            // Audio stays limited to .ogg/.wav: other common formats are unknown types.
            foreach (var ext in new[] { "mp3", "flac", "aac", "m4a", "opus", "webm" })
            {
                var audio = Pkg.Valid();
                audio.Source.Add("files/x." + ext, Encoding.UTF8.GetBytes("x"));
                Issues.Has(Issues.Validate(audio.Source), PackageIssueCodes.UnknownType, "files/x." + ext);
            }
        }

        [Spec("P-05", "size, count and path length limits including long overflow (R-PKG-6)")]
        public void Limits()
        {
            var many = Pkg.Valid();
            Issues.Has(Issues.Validate(many.Source, false, new PackageLimits { MaxFiles = 2 }),
                PackageIssueCodes.TooManyFiles);

            var bigFile = Pkg.Valid();
            bigFile.Source.Add("assets/big.png", new byte[10000]);
            bigFile.Sync();
            Issues.Has(Issues.Validate(bigFile.Source, false, new PackageLimits { MaxFileBytes = 5000 }),
                PackageIssueCodes.TooLarge, "assets/big.png");

            var total = Pkg.Valid();
            Issues.Has(Issues.Validate(total.Source, false, new PackageLimits { MaxTotalUncompressedBytes = 100 }),
                PackageIssueCodes.TooLarge);

            var overflow = Pkg.Valid();
            overflow.Source.Add("assets/huge.png", new byte[0], e =>
            {
                e.Size = long.MaxValue;
                e.CompressedSize = long.MaxValue;
            });
            var overflowIssues = Issues.Validate(overflow.Source);
            Issues.Has(overflowIssues, PackageIssueCodes.TooLarge);
            Assert.True(overflowIssues.Any(i => i.Code == PackageIssueCodes.TooLarge), Issues.Describe(overflowIssues));

            var longPath = Pkg.Valid();
            longPath.Source.Add("abcdefghijk.json", Encoding.UTF8.GetBytes("x"));
            Issues.Has(Issues.Validate(longPath.Source, false, new PackageLimits { MaxPathLength = 10 }),
                PackageIssueCodes.TooLarge, "abcdefghijk.json");

            var preview = Pkg.Valid();
            Issues.Has(Issues.Validate(preview.Source, false, new PackageLimits { MaxPreviewBytes = 4 }),
                PackageIssueCodes.TooLarge, "preview.png");

            var package = Pkg.Valid();
            Issues.Has(Issues.Validate(package.Source, false, new PackageLimits { MaxPackageBytes = 10 }),
                PackageIssueCodes.TooLarge);
        }

        [Spec("P-06", "compression ratio limits (R-PKG-7)")]
        public void ZipBombs()
        {
            var over = Pkg.Valid();
            over.Source.SetContent("assets/notes.md", new byte[1000]);
            over.Sync();
            over.Source.Find("assets/notes.md").CompressedSize = 9;
            Issues.Has(Issues.Validate(over.Source), PackageIssueCodes.ZipBomb, "assets/notes.md");

            var exactly = Pkg.Valid();
            exactly.Source.SetContent("assets/notes.md", new byte[1000]);
            exactly.Sync();
            exactly.Source.Find("assets/notes.md").CompressedSize = 10;
            Assert.Equal(0, Issues.Validate(exactly.Source).Count,
                Issues.Describe(Issues.Validate(exactly.Source)));

            var zero = Pkg.Valid();
            zero.Source.SetContent("assets/notes.md", new byte[1000]);
            zero.Sync();
            zero.Source.Find("assets/notes.md").CompressedSize = 0;
            Issues.Has(Issues.Validate(zero.Source), PackageIssueCodes.ZipBomb, "assets/notes.md");
        }

        [Spec("P-07", "manifest files correspond to package files (R-PKG-8)")]
        public void Integrity()
        {
            var tampered = Pkg.Valid();
            tampered.Source.SetContent("assets/notes.md", Encoding.UTF8.GetBytes("tampered"));
            var hashIssues = Issues.Validate(tampered.Source);
            Issues.Has(hashIssues, PackageIssueCodes.HashMismatch, "assets/notes.md");
            Issues.HasNot(hashIssues, PackageIssueCodes.SizeMismatch, "assets/notes.md");

            var resized = Pkg.Valid();
            resized.Manifest.Files.First(f => f.Path == "assets/notes.md").Size += 1;
            resized.Write();
            var sizeIssues = Issues.Validate(resized.Source);
            Issues.Has(sizeIssues, PackageIssueCodes.SizeMismatch, "assets/notes.md");
            Issues.HasNot(sizeIssues, PackageIssueCodes.HashMismatch, "assets/notes.md");

            var missing = Pkg.Valid();
            missing.Source.Remove("assets/notes.md");
            Issues.Has(Issues.Validate(missing.Source), PackageIssueCodes.FileMissing, "assets/notes.md");

            var extra = Pkg.Valid();
            extra.Source.Add("assets/extra.txt", Encoding.UTF8.GetBytes("x"));
            Issues.Has(Issues.Validate(extra.Source), PackageIssueCodes.FileNotListed, "assets/extra.txt");

            var manifest = Pkg.Valid();
            Assert.False(manifest.Manifest.Files.Any(f => f.Path == ManifestPath), "the manifest must not list itself");
            Issues.HasNot(Issues.Validate(manifest.Source), PackageIssueCodes.FileNotListed, ManifestPath);
        }

        [Spec("P-08", "manifest metadata rules (R-PKG-9, 10)")]
        public void Metadata()
        {
            var schema = Pkg.Valid();
            schema.Manifest.Schema = "airoom.package/0.2";
            schema.Write();
            Issues.Has(Issues.Validate(schema.Source), PackageIssueCodes.UnsupportedSchema);

            var requires = Pkg.Valid();
            requires.Manifest.Requires.Schemas.Add("airoom.room/9.9");
            requires.Write();
            Issues.Has(Issues.Validate(requires.Source), PackageIssueCodes.UnsupportedSchema);

            foreach (var id in new[] { new string('a', 65), "Studio-01", "-studio", "studio-", ".dot" })
            {
                var pkg = Pkg.Valid();
                pkg.Manifest.Id = id;
                pkg.Write();
                Issues.Has(Issues.Validate(pkg.Source), PackageIssueCodes.IdInvalid);
            }
            var id64 = Pkg.Valid();
            id64.Manifest.Id = new string('a', 64);
            id64.Write();
            Issues.HasNot(Issues.Validate(id64.Source), PackageIssueCodes.IdInvalid);

            foreach (var version in new[] { "1.0", "1", "1.0.0.0", "v1.0.0", "1.0.x" })
            {
                var pkg = Pkg.Valid();
                pkg.Manifest.Version = version;
                pkg.Write();
                Issues.Has(Issues.Validate(pkg.Source), PackageIssueCodes.VersionInvalid);
            }
            foreach (var version in new[] { "1.0.0", "1.0.0-beta.1" })
            {
                var pkg = Pkg.Valid();
                pkg.Manifest.Version = version;
                pkg.Write();
                Issues.HasNot(Issues.Validate(pkg.Source), PackageIssueCodes.VersionInvalid);
            }

            var kind = Pkg.Valid();
            kind.Manifest.Kind = "game";
            kind.Write();
            Issues.Has(Issues.Validate(kind.Source), PackageIssueCodes.KindInvalid);

            foreach (var title in new[] { "", new string('t', 81) })
            {
                var pkg = Pkg.Valid();
                pkg.Manifest.Title = title;
                pkg.Write();
                Issues.Has(Issues.Validate(pkg.Source), PackageIssueCodes.TitleInvalid);
            }

            var noLicense = Pkg.Valid();
            noLicense.Manifest.License = null;
            noLicense.Write();
            Issues.Has(Issues.Validate(noLicense.Source), PackageIssueCodes.LicenseMissing);

            var custom = Pkg.Valid();
            custom.Manifest.License = new LicenseInfo { Id = "custom" };
            custom.Write();
            Issues.Has(Issues.Validate(custom.Source), PackageIssueCodes.LicenseMissing);

            foreach (var rating in new[] { "mature", null })
            {
                var pkg = Pkg.Valid();
                pkg.Manifest.Rating = rating;
                pkg.Write();
                Issues.Has(Issues.Validate(pkg.Source), PackageIssueCodes.RatingNotAllowed);
            }
        }

        [Spec("P-09", "entry points and room validation (R-PKG-11)")]
        public void Entries()
        {
            var missing = Pkg.Valid();
            missing.Manifest.Entry.Room = "missing.airoom.json";
            missing.Write();
            Issues.Has(Issues.Validate(missing.Source), PackageIssueCodes.EntryMissing);

            var noRoom = Pkg.Valid();
            noRoom.Manifest.Entry.Room = null;
            noRoom.Write();
            Issues.Has(Issues.Validate(noRoom.Source), PackageIssueCodes.EntryMissing);

            var bodyWithoutBody = Pkg.Valid();
            bodyWithoutBody.Manifest.Kind = PackageKinds.Body;
            bodyWithoutBody.Manifest.Entry = new EntryInfo();
            bodyWithoutBody.Write();
            Issues.Has(Issues.Validate(bodyWithoutBody.Source), PackageIssueCodes.EntryMissing);

            var bundle = Pkg.Valid();
            bundle.Manifest.Kind = PackageKinds.Bundle;
            bundle.Manifest.Entry = new EntryInfo { Room = "room.airoom.json" };
            bundle.Write();
            Issues.Has(Issues.Validate(bundle.Source), PackageIssueCodes.EntryMissing);

            var unparsable = Pkg.Valid();
            unparsable.Source.SetContent("room.airoom.json", Encoding.UTF8.GetBytes("not json"));
            unparsable.Sync();
            var parseIssues = Issues.Validate(unparsable.Source);
            Issues.Has(parseIssues, PackageIssueCodes.RoomInvalid, "room.airoom.json");
            Issues.HasNot(parseIssues, PackageIssueCodes.HashMismatch, "room.airoom.json");

            var invalid = Pkg.Valid();
            var room = Fx.Room();
            room.Zones.Add(room.Zones[0]);
            room.Objects.Add(room.Objects[0]);
            invalid.Source.SetContent("room.airoom.json", Encoding.UTF8.GetBytes(invalid.Json.Serialize(room)));
            invalid.Sync();
            var roomIssues = Issues.Validate(invalid.Source).Where(i => i.Code == PackageIssueCodes.RoomInvalid).ToList();
            Assert.True(roomIssues.Count >= 2, "expected one room_invalid per RoomValidator problem: " + Issues.Describe(Issues.Validate(invalid.Source)));
            Assert.True(roomIssues.All(i => i.Path == "room.airoom.json"), "room_invalid path must be the room entry");
            Assert.True(roomIssues.Any(i => i.Message.Contains("重复")), "room_invalid must carry the RoomValidator text");
        }

        [Spec("P-10", "model redistribution rules apply only to distribution builds (R-PKG-12)")]
        public void Distribution()
        {
            foreach (var allow in new bool?[] { false, null })
            {
                var pkg = ModelPackage(allow, "assets/avatar.vrm");
                Issues.Has(Issues.Validate(pkg.Source, true), PackageIssueCodes.RedistributionForbidden);
                Assert.Equal(0, Issues.Validate(pkg.Source, false).Count, Issues.Describe(Issues.Validate(pkg.Source, false)));
            }

            var allowed = ModelPackage(true, "assets/avatar.vrm");
            Assert.Equal(0, Issues.Validate(allowed.Source, true).Count, Issues.Describe(Issues.Validate(allowed.Source, true)));

            var notListed = Pkg.Valid();
            notListed.Manifest.Models = new List<ModelLicense>
            {
                new ModelLicense { Path = "assets/ghost.vrm", Name = "Ghost", AllowRedistribution = true }
            };
            notListed.Write();
            Issues.Has(Issues.Validate(notListed.Source, true), PackageIssueCodes.ModelNotListed, "assets/ghost.vrm");
            Assert.Equal(0, Issues.Validate(notListed.Source, false).Count, Issues.Describe(Issues.Validate(notListed.Source, false)));
        }

        [Spec("P-11", "duplicate paths, symlinks and editor data (R-PKG-3, 4, 13)")]
        public void PathClasses()
        {
            var ordinal = Pkg.Valid();
            ordinal.Source.Add("assets/notes.md", Encoding.UTF8.GetBytes("# notes\n"));
            Issues.Has(Issues.Validate(ordinal.Source), PackageIssueCodes.DuplicatePath, "assets/notes.md");

            var casing = Pkg.Valid();
            casing.Source.Add("ASSETS/NOTES.MD", Encoding.UTF8.GetBytes("# notes\n"));
            Issues.Has(Issues.Validate(casing.Source), PackageIssueCodes.DuplicatePath);

            var symlink = Pkg.Valid();
            symlink.Source.Add("assets/link.txt", Encoding.UTF8.GetBytes("x"), e => e.IsSymlink = true);
            Issues.Has(Issues.Validate(symlink.Source), PackageIssueCodes.Symlink, "assets/link.txt");

            var editor = Pkg.Valid();
            editor.Source.Add(".AIROOM-EDITOR/cache.json", Encoding.UTF8.GetBytes("{}"));
            Issues.Has(Issues.Validate(editor.Source), PackageIssueCodes.EditorDataInPackage);
        }

        [Spec("P-12", "all issues are returned at once, independent of entry order (section 6)")]
        public void AllIssuesAtOnce()
        {
            var pkg = Pkg.Valid();
            pkg.Manifest.Title = "";
            pkg.Manifest.Rating = "mature";
            pkg.Manifest.Entry.Room = "missing.airoom.json";
            pkg.Source.Add("x.exe", Encoding.UTF8.GetBytes("x"));
            pkg.Source.Add("../evil.json", Encoding.UTF8.GetBytes("x"));
            pkg.Source.Add("assets/extra.txt", Encoding.UTF8.GetBytes("x"));
            pkg.Write();

            var issues = Issues.Validate(pkg.Source);
            foreach (var code in new[]
            {
                PackageIssueCodes.TitleInvalid,
                PackageIssueCodes.RatingNotAllowed,
                PackageIssueCodes.EntryMissing,
                PackageIssueCodes.ForbiddenType,
                PackageIssueCodes.UnsafePath,
                PackageIssueCodes.FileNotListed
            })
                Assert.True(issues.Any(i => i.Code == code), "missing " + code + ": " + Issues.Describe(issues));

            var reversed = Issues.Validate(pkg.Source.Copy(true));
            Assert.SequenceEqual(Issues.Signature(issues), Issues.Signature(reversed));
        }

        [Spec("P-13", "fuzzing never throws, is deterministic and never reads unsafe paths")]
        public void Fuzz()
        {
            var paths = new[]
            {
                ManifestPath, "room.airoom.json", "assets/a.png", "../evil.json", "/abs.json", "a\\b.json",
                "C:/x.json", "a//b.json", "bad\u0001.txt", new string('a', 201) + ".json", "x.zip", "x.exe",
                "assets/notes.md", "preview.png", ".airoom-editor/x.json", "", "assets/../../x", "P.PNG",
                "a.b.json", null
            };

            var random = new Random(20261107);
            for (int i = 0; i < 1000; i++)
            {
                var source = RandomSource(random, paths);
                List<PackageIssue> first, second;
                try
                {
                    first = Issues.Validate(source);
                    second = Issues.Validate(source);
                }
                catch (NotImplementedException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    throw new AssertionException("fuzz package #" + i + " made Validate throw " + ex.GetType().Name + ": " + ex.Message);
                }

                Assert.SequenceEqual(Issues.Signature(first), Issues.Signature(second), "fuzz package #" + i + " is not deterministic");
                foreach (var path in source.ReadPaths.Concat(source.HashPaths))
                    Assert.False(UnsafeForTest(path), "fuzz package #" + i + " read unsafe path <" + path + ">");
            }
        }

        [Spec("P-14", "only the manifest, room and body are read; other files are hashed (section 6)")]
        public void ReadsAreMinimal()
        {
            var pkg = Pkg.Valid();
            var issues = Issues.Validate(pkg.Source);
            Assert.Equal(0, issues.Count, Issues.Describe(issues));
            Assert.True(pkg.Source.ReadPaths.Contains(ManifestPath), "the manifest is read");
            Assert.True(pkg.Source.ReadPaths.Contains("room.airoom.json"), "the room entry is read");
            foreach (var path in new[] { "assets/notes.md", "preview.png" })
            {
                Assert.False(pkg.Source.ReadPaths.Contains(path), "ReadAllBytes must not be used for " + path);
                Assert.True(pkg.Source.HashPaths.Contains(path), "ComputeSha256 must be used for " + path);
            }
        }

        [Spec("P-16", "scene.airoom.json is validated against the room and package assets (R-PKG-15)")]
        public void ScenePackages()
        {
            var valid = ScenePackage();
            Assert.Equal(0, Issues.Validate(valid.Source).Count, Issues.Describe(Issues.Validate(valid.Source)));

            var missing = ScenePackage();
            missing.Source.Remove("scene.airoom.json");
            Issues.Has(Issues.Validate(missing.Source), PackageIssueCodes.SceneMissing, "scene.airoom.json");

            var missingAsset = ScenePackage();
            missingAsset.Source.Remove("assets/chair.glb");
            missingAsset.Sync();
            Issues.Has(Issues.Validate(missingAsset.Source), PackageIssueCodes.AssetMissing, "scene.airoom.json");

            var malformedText = new[]
            {
                "not json",
                "null",
                "{}"
            };
            foreach (var text in malformedText)
            {
                var pkg = ScenePackage();
                pkg.Source.SetContent("scene.airoom.json", Encoding.UTF8.GetBytes(text));
                pkg.Sync();
                Issues.Has(Issues.Validate(pkg.Source), PackageIssueCodes.SceneInvalid, "scene.airoom.json");
            }

            var invalid = ScenePackage();
            var scene = ScenePkgScene();
            scene.Instances.Add(scene.Instances[0]);
            invalid.Source.SetContent("scene.airoom.json", Encoding.UTF8.GetBytes(invalid.Json.Serialize(scene)));
            invalid.Sync();
            var sceneIssues = Issues.Validate(invalid.Source).Where(i => i.Code == PackageIssueCodes.SceneInvalid).ToList();
            Assert.True(sceneIssues.Count >= 1, "expected scene_invalid: " + Issues.Describe(Issues.Validate(invalid.Source)));

            var oversized = ScenePackage();
            Issues.Has(Issues.Validate(oversized.Source, false, new PackageLimits { MaxJsonBytes = 10 }),
                PackageIssueCodes.TooLarge, "scene.airoom.json");
        }

        // ---- fixtures -------------------------------------------------------

        private static Pkg ScenePackage()
        {
            var pkg = Pkg.Valid();
            var room = new RoomDefinition { Schema = SceneSchemas.RoomV2, Id = "studio_01" };
            pkg.Source.SetContent("room.airoom.json", Encoding.UTF8.GetBytes(pkg.Json.Serialize(room)));
            pkg.Source.Add("assets/chair.glb", new byte[] { 1, 2, 3 });
            pkg.Source.Add("scene.airoom.json", Encoding.UTF8.GetBytes(pkg.Json.Serialize(ScenePkgScene())));
            pkg.Manifest.Requires.Schemas = new List<string> { SceneSchemas.RoomV2, SceneSchemas.Scene };
            pkg.Sync();
            return pkg;
        }

        private static SceneDefinition ScenePkgScene()
        {
            return new SceneDefinition
            {
                Schema = SceneSchemas.Scene,
                Environment = new SceneEnvironment
                {
                    AmbientColor = "#20242e",
                    AmbientIntensity = 0.35f,
                    Exposure = 1.0f
                },
                Instances = new List<SceneInstance>
                {
                    new SceneInstance
                    {
                        Id = "chair_main",
                        Asset = "assets/chair.glb",
                        Pos = new[] { 0f, 0f, 0f },
                        RotEulerDeg = new[] { 0f, 0f, 0f },
                        Scale = new[] { 1f, 1f, 1f }
                    }
                },
                Lights = new List<SceneLight>
                {
                    new SceneLight
                    {
                        Id = "ambient_fill",
                        Type = SceneLightTypes.Ambient,
                        ColorSrgb = "#ffffff",
                        Intensity = 0.4f
                    }
                }
            };
        }

        private static Pkg ModelPackage(bool? allowRedistribution, string path)
        {
            var pkg = Pkg.Valid();
            pkg.Source.Add(path, new byte[] { 1, 2, 3 });
            pkg.Manifest.Models = new List<ModelLicense>
            {
                new ModelLicense { Path = path, Name = "Avatar", AllowRedistribution = allowRedistribution }
            };
            pkg.Sync();
            return pkg;
        }

        private static MemorySource RandomSource(Random random, string[] paths)
        {
            var source = new MemorySource();
            int count = random.Next(0, 10);
            for (int i = 0; i < count; i++)
            {
                string path = paths[random.Next(paths.Length)];
                bool directory = random.Next(6) == 0;
                var bytes = new byte[random.Next(0, 40)];
                random.NextBytes(bytes);
                if (directory)
                {
                    source.AddDirectory(path, e => Tweaks(random, e));
                }
                else
                {
                    source.Add(path, bytes, e => Tweaks(random, e));
                }
            }

            foreach (var entry in source.Entries)
                if (entry.Path != null && random.Next(8) == 0)
                    source.ThrowOnRead.Add(entry.Path);
            return source;
        }

        private static void Tweaks(Random random, PackageEntry entry)
        {
            if (random.Next(4) == 0) entry.Size = Pick(random, 0, 1, -1, long.MaxValue, 1000, 20);
            if (random.Next(4) == 0) entry.CompressedSize = Pick(random, 0, 1, -5, long.MaxValue, 1000, 10);
            if (random.Next(8) == 0) entry.IsSymlink = true;
        }

        private static long Pick(Random random, params long[] values)
        {
            return values[random.Next(values.Length)];
        }

        private static bool UnsafeForTest(string path)
        {
            if (string.IsNullOrEmpty(path)) return true;
            if (path.Length > 200) return true;
            if (path.IndexOf('\\') >= 0) return true;
            if (path[0] == '/') return true;
            if (path.Length >= 2 && char.IsLetter(path[0]) && path[1] == ':') return true;
            foreach (var c in path)
                if (c < 0x20 || c == 0x7F) return true;
            var segments = path.Split('/');
            for (int i = 0; i < segments.Length; i++)
            {
                if (segments[i] == "..") return true;
                if (segments[i].Length == 0 && i != segments.Length - 1) return true;
            }
            return false;
        }
    }

    /// <summary>In-memory IPackageSource used by the P-* tests. Records every content read and hash.</summary>
    internal sealed class MemorySource : IPackageSource
    {
        private readonly List<PackageEntry> _entries = new List<PackageEntry>();
        private readonly Dictionary<string, byte[]> _content = new Dictionary<string, byte[]>(StringComparer.Ordinal);

        public List<string> ReadPaths { get; } = new List<string>();
        public List<string> HashPaths { get; } = new List<string>();
        public HashSet<string> ThrowOnRead { get; } = new HashSet<string>(StringComparer.Ordinal);

        public IReadOnlyList<PackageEntry> Entries => _entries;

        public MemorySource Add(string path, byte[] content, Action<PackageEntry> tweak = null)
        {
            var size = content == null ? 0 : content.Length;
            var entry = new PackageEntry { Path = path, Size = size, CompressedSize = size };
            if (path != null && content != null) _content[path] = content;
            if (tweak != null) tweak(entry);
            _entries.Add(entry);
            return this;
        }

        public MemorySource AddDirectory(string path, Action<PackageEntry> tweak = null)
        {
            var entry = new PackageEntry { Path = path, Size = 0, CompressedSize = 0, IsDirectory = true };
            if (tweak != null) tweak(entry);
            _entries.Add(entry);
            return this;
        }

        public MemorySource Remove(string path)
        {
            _entries.RemoveAll(e => string.Equals(e.Path, path, StringComparison.Ordinal));
            _content.Remove(path);
            return this;
        }

        public MemorySource SetContent(string path, byte[] content)
        {
            _content[path] = content;
            var entry = _entries.FirstOrDefault(e => string.Equals(e.Path, path, StringComparison.Ordinal) && !e.IsDirectory);
            if (entry == null) return Add(path, content);
            entry.Size = content.Length;
            entry.CompressedSize = content.Length;
            return this;
        }

        public PackageEntry Find(string path)
        {
            return _entries.First(e => string.Equals(e.Path, path, StringComparison.Ordinal) && !e.IsDirectory);
        }

        public byte[] ReadAllBytes(string path)
        {
            ReadPaths.Add(path);
            if (ThrowOnRead.Contains(path)) throw new IOException("injected read failure for " + path);
            byte[] bytes;
            if (path == null || !_content.TryGetValue(path, out bytes)) throw new IOException("no content for " + path);
            return bytes;
        }

        public string ComputeSha256(string path)
        {
            HashPaths.Add(path);
            byte[] bytes;
            if (path == null || !_content.TryGetValue(path, out bytes)) throw new IOException("no content for " + path);
            using (var sha = SHA256.Create())
            {
                var hash = sha.ComputeHash(bytes);
                var text = new StringBuilder(hash.Length * 2);
                foreach (var b in hash) text.Append(b.ToString("x2", System.Globalization.CultureInfo.InvariantCulture));
                return text.ToString();
            }
        }

        public MemorySource Copy(bool reverse)
        {
            var copy = new MemorySource();
            copy.ThrowOnRead.UnionWith(ThrowOnRead);
            var entries = reverse ? Enumerable.Reverse(_entries).ToList() : _entries;
            foreach (var entry in entries)
            {
                copy._entries.Add(new PackageEntry
                {
                    Path = entry.Path,
                    Size = entry.Size,
                    CompressedSize = entry.CompressedSize,
                    IsDirectory = entry.IsDirectory,
                    IsSymlink = entry.IsSymlink
                });
                byte[] bytes;
                if (entry.Path != null && _content.TryGetValue(entry.Path, out bytes)) copy._content[entry.Path] = bytes;
            }
            return copy;
        }
    }

    /// <summary>The minimal valid package: sample room, one markdown note and a tiny preview.</summary>
    internal sealed class Pkg
    {
        public const string ManifestPath = "manifest.airoom.json";

        public readonly MemorySource Source = new MemorySource();
        public readonly IJsonCodec Json = new SystemTextJsonCodec(AirJson.Indented);
        public PackageManifest Manifest;

        public static Pkg Valid()
        {
            var pkg = new Pkg();
            pkg.Manifest = new PackageManifest
            {
                Schema = "airoom.package/0.1",
                Id = "studio-01",
                Version = "1.0.0",
                Kind = PackageKinds.Room,
                Title = "小工作室",
                Description = "",
                Author = new AuthorInfo { Name = "someone", Url = "" },
                License = new LicenseInfo { Id = "CC0-1.0", Url = "" },
                Rating = "everyone",
                Tags = new List<string> { "cozy" },
                Requires = new RequiresInfo { Airoom = ">=0.1.0", Schemas = new List<string> { "airoom.room/0.1" } },
                Entry = new EntryInfo { Room = "room.airoom.json" }
            };
            pkg.Source.Add("room.airoom.json", Encoding.UTF8.GetBytes(Fx.ReadRepoFile("samples", "rooms", "studio_01.room.airoom.json")));
            pkg.Source.Add("assets/notes.md", Encoding.UTF8.GetBytes("# notes\n"));
            pkg.Source.Add("preview.png", new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
            pkg.Sync();
            return pkg;
        }

        /// <summary>Rebuild manifest.files from the actual entries, then serialize the manifest into the source.</summary>
        public void Sync()
        {
            var files = new List<PackageFile>();
            foreach (var entry in Source.Entries.ToList())
            {
                if (entry.IsDirectory || string.Equals(entry.Path, ManifestPath, StringComparison.Ordinal)) continue;
                files.Add(new PackageFile
                {
                    Path = entry.Path,
                    Sha256 = Source.ComputeSha256(entry.Path),
                    Size = entry.Size
                });
            }
            Manifest.Files = files;
            Write();
        }

        /// <summary>Serialize the current manifest without touching manifest.files (for integrity tests).</summary>
        public void Write()
        {
            var bytes = Encoding.UTF8.GetBytes(Json.Serialize(Manifest));
            if (Source.Entries.Any(e => string.Equals(e.Path, ManifestPath, StringComparison.Ordinal) && !e.IsDirectory))
                Source.SetContent(ManifestPath, bytes);
            else
                Source.Add(ManifestPath, bytes);
        }
    }

    internal static class Issues
    {
        public static List<PackageIssue> Validate(IPackageSource source, bool distribution = false, PackageLimits limits = null)
        {
            var validator = new PackageValidator(new SystemTextJsonCodec(AirJson.Indented), limits);
            return validator.Validate(source, new PackageValidationOptions { ForDistribution = distribution });
        }

        public static void Has(List<PackageIssue> issues, string code, string path = null)
        {
            Assert.True(issues.Any(i => i.Code == code && (path == null || string.Equals(i.Path, path, StringComparison.Ordinal))),
                "expected " + code + (path == null ? "" : " [" + path + "]") + "; got: " + Describe(issues));
        }

        public static void HasNot(List<PackageIssue> issues, string code, string path = null)
        {
            Assert.False(issues.Any(i => i.Code == code && (path == null || string.Equals(i.Path, path, StringComparison.Ordinal))),
                "did not expect " + code + (path == null ? "" : " [" + path + "]") + "; got: " + Describe(issues));
        }

        public static string Describe(List<PackageIssue> issues)
        {
            if (issues == null || issues.Count == 0) return "(no issues)";
            return string.Join("; ", issues.Select(i => i.ToString()));
        }

        public static List<string> Signature(List<PackageIssue> issues)
        {
            return issues.Select(i => i.ToString()).OrderBy(s => s, StringComparer.Ordinal).ToList();
        }
    }
}
