using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using AIRoom.Core;
using AIRoom.Editing;
using AIRoom.Host;
using AIRoom.Packaging;

namespace AIRoom.Tests
{
    // Executable specification for docs/spec/package-format.md sections 3, 7, 8 and 9 (WP-09).
    // These tests use real zip files and the file system; P-* tests are pure in memory.

    public sealed class PackagingZipTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 11, 7, 10, 0, 0, DateTimeKind.Utc);

        [Spec("PZ-RT-01", "project -> package -> room round-trips exactly (R-RT-1)")]
        public void RoomRoundTrip()
        {
            var project = ProjectFx.Create();
            try
            {
                var zip = Path.Combine(project.Dir, "out.airoom");
                new PackageBuilder(ZipPkg.Json).Build(project.Dir, zip);
                var projectRoom = ZipPkg.Json.Deserialize<RoomDefinition>(File.ReadAllText(project.PathOf("room.airoom.json")));

                using (var source = PackageReader.Open(zip))
                {
                    var manifest = PackageReader.ReadManifest(source, ZipPkg.Json);
                    var packagedRoom = PackageReader.ReadRoom(source, manifest, ZipPkg.Json);
                    Assert.True(RoomCanonicalizer.AreEqual(projectRoom, packagedRoom),
                        "exported room differs from the project room");
                }
            }
            finally
            {
                project.Delete();
            }
        }

        [Spec("PZ-RT-02", "two exports of the same project are byte-identical (R-RT-2)")]
        public void DeterministicExport()
        {
            var project = ProjectFx.Create();
            var work = Temp.Dir();
            try
            {
                // The outputs live outside the project: an export must not become part of the next export.
                var first = Path.Combine(work, "first.airoom");
                var second = Path.Combine(work, "second.airoom");
                new PackageBuilder(ZipPkg.Json).Build(project.Dir, first);
                new PackageBuilder(ZipPkg.Json).Build(project.Dir, second);
                Assert.SequenceEqual(File.ReadAllBytes(first), File.ReadAllBytes(second));
            }
            finally
            {
                project.Delete();
                Temp.Delete(work);
            }
        }

        [Spec("PZ-RT-03", "package -> project -> package keeps the file hashes (R-RT-3)")]
        public void ImportExportHashes()
        {
            var project = ProjectFx.Create();
            try
            {
                var first = Path.Combine(project.Dir, "first.airoom");
                new PackageBuilder(ZipPkg.Json).Build(project.Dir, first);

                var imported = Path.Combine(project.Dir, "imported");
                PackageReader.Import(first, imported, ZipPkg.Json);

                var second = Path.Combine(project.Dir, "second.airoom");
                new PackageBuilder(ZipPkg.Json).Build(imported, second);

                var firstManifest = ReadManifest(first);
                var secondManifest = ReadManifest(second);
                Assert.SequenceEqual(
                    firstManifest.Files.OrderBy(f => f.Path, StringComparer.Ordinal).Select(f => f.Path + "|" + f.Sha256 + "|" + f.Size),
                    secondManifest.Files.OrderBy(f => f.Path, StringComparer.Ordinal).Select(f => f.Path + "|" + f.Sha256 + "|" + f.Size));
            }
            finally
            {
                project.Delete();
            }
        }

        [Spec("PZ-ZIP-01", "malicious zip paths and symlinks are rejected and never land outside the target (R-PKG-2, 3, 9)")]
        public void MaliciousZip()
        {
            var sandbox = Temp.Dir();
            try
            {
                var zip = Path.Combine(sandbox, "evil.airoom");
                var extra = new[]
                {
                    new TestZipItem { Path = "../evil.json", Bytes = Bytes("x") },
                    new TestZipItem { Path = "/abs.json", Bytes = Bytes("x") },
                    new TestZipItem { Path = "a\\b.json", Bytes = Bytes("x") },
                    new TestZipItem { Path = "assets/link.txt", Bytes = Bytes("x"), Configure = e => e.ExternalAttributes = unchecked((int)(0xA1FFu << 16)) }
                };
                ZipPkg.Write(zip, ZipPkg.Manifest(), ZipPkg.Files(), extra);

                using (var source = PackageReader.Open(zip))
                {
                    var issues = new PackageValidator(ZipPkg.Json).Validate(source);
                    Issues.Has(issues, PackageIssueCodes.UnsafePath, "../evil.json");
                    Issues.Has(issues, PackageIssueCodes.UnsafePath, "/abs.json");
                    Issues.Has(issues, PackageIssueCodes.UnsafePath, "a\\b.json");
                    Issues.Has(issues, PackageIssueCodes.Symlink, "assets/link.txt");
                }

                var before = new HashSet<string>(Directory.GetFileSystemEntries(sandbox), StringComparer.Ordinal);
                var libraryRoot = Path.Combine(sandbox, "lib");
                var library = new PackageLibrary(libraryRoot, ZipPkg.Json, new ManualClock(T0));
                Assert.Throws<PackageException>(() => library.Install(zip));

                var added = Directory.GetFileSystemEntries(sandbox).Where(p => !before.Contains(p)).ToList();
                foreach (var path in added) Assert.Equal(libraryRoot, path);
                AssertNoFilesNamed(sandbox, "evil.json", "abs.json", "b.json", "link.txt");
            }
            finally
            {
                Temp.Delete(sandbox);
            }
        }

        [Spec("PZ-ZIP-02", "a real high-ratio zip is reported without expanding it (R-PKG-7)")]
        public void RealZipBomb()
        {
            var dir = Temp.Dir();
            try
            {
                var zip = Path.Combine(dir, "bomb.airoom");
                using (var stream = File.Create(zip))
                using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
                {
                    var entry = archive.CreateEntry("assets/zeros.bin", CompressionLevel.Optimal);
                    using (var target = entry.Open())
                    {
                        var chunk = new byte[1024 * 1024];
                        for (int i = 0; i < 200; i++) target.Write(chunk, 0, chunk.Length);
                    }
                }

                using (var source = PackageReader.Open(zip))
                {
                    var validator = new PackageValidator(ZipPkg.Json);
                    long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
                    var watch = Stopwatch.StartNew();
                    var issues = validator.Validate(source);
                    watch.Stop();
                    long allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;

                    Issues.Has(issues, PackageIssueCodes.ZipBomb, "assets/zeros.bin");
                    Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), "validation took " + watch.Elapsed);
                    Assert.True(allocated < 50L * 1024 * 1024, "validation allocated " + allocated + " bytes");
                }
            }
            finally
            {
                Temp.Delete(dir);
            }
        }

        [Spec("PZ-ZIP-03", "corrupt archives become package_unreadable, never an exception (R-PKG-0)")]
        public void CorruptZips()
        {
            var dir = Temp.Dir();
            try
            {
                var good = Path.Combine(dir, "good.airoom");
                ZipPkg.Write(good, ZipPkg.Manifest(), ZipPkg.Files(), null, CompressionLevel.NoCompression);
                var bytes = File.ReadAllBytes(good);

                var variants = new Dictionary<string, byte[]>
                {
                    { "empty", new byte[0] },
                    { "notzip", Bytes("hello, this is not a zip") },
                    { "truncated", bytes.Take(bytes.Length / 2).ToArray() }
                };

                foreach (var variant in variants)
                {
                    var path = Path.Combine(dir, variant.Key + ".airoom");
                    File.WriteAllBytes(path, variant.Value);
                    Issues.Has(PackageReader.ValidateArchive(path, ZipPkg.Json), PackageIssueCodes.PackageUnreadable);
                }

                // .NET's zip reader does not verify CRC on its own, so a flipped content byte surfaces as a
                // hash mismatch rather than a decompression error. Both are a rejection and neither may throw.
                var crc = (byte[])bytes.Clone();
                int offset = IndexOf(crc, Bytes("# notes\n"));
                Assert.True(offset > 0, "test fixture: notes content not found");
                crc[offset] ^= 0xFF;
                var crcPath = Path.Combine(dir, "crc.airoom");
                File.WriteAllBytes(crcPath, crc);
                var crcIssues = PackageReader.ValidateArchive(crcPath, ZipPkg.Json);
                Assert.True(crcIssues.Any(i => i.Code == PackageIssueCodes.PackageUnreadable || i.Code == PackageIssueCodes.HashMismatch),
                    "a corrupted entry must be rejected: " + Issues.Describe(crcIssues));

                var forged = (byte[])bytes.Clone();
                PatchCompressedSize(forged, "assets/notes.md", 16);
                var forgedPath = Path.Combine(dir, "forged-size.airoom");
                File.WriteAllBytes(forgedPath, forged);
                Issues.Has(PackageReader.ValidateArchive(forgedPath, ZipPkg.Json), PackageIssueCodes.PackageUnreadable);
                using var source = new MemoryStream(forged);
                var error = Assert.Throws<PackageException>(() => new ZipPackageSource(source).Dispose());
                Assert.Equal(PackageIssueCodes.PackageUnreadable, error.Code);
                Assert.True(source.CanRead);
            }
            finally
            {
                Temp.Delete(dir);
            }
        }

        [Spec("PZ-ZIP-04", "a deflated entry larger than its payload is valid, including with a ZIP comment")]
        public void LargerDeflate()
        {
            var dir = Temp.Dir();
            try
            {
                var zip = Path.Combine(dir, "compressed.airoom");
                ZipPkg.Write(zip, ZipPkg.Manifest(), ZipPkg.Files());
                using (var archive = ZipFile.Open(zip, ZipArchiveMode.Update))
                {
                    var notes = archive.GetEntry("assets/notes.md");
                    Assert.True(notes.CompressedLength > notes.Length);
                    archive.Comment = "A short comment";
                }
                Assert.Equal(0, PackageReader.ValidateArchive(zip, ZipPkg.Json).Count);
            }
            finally { Temp.Delete(dir); }
        }

        [Spec("PZ-LIB-01", "a failed install leaves no package directory or index entry (section 9)")]
        public void FailedInstall()
        {
            var dir = Temp.Dir();
            try
            {
                var zip = Path.Combine(dir, "conflict.airoom");
                var files = ZipPkg.Files();
                files["assets.txt"] = Bytes("a file that blocks the directory of the next entry");
                files["assets.txt/x.json"] = Bytes("{}");
                ZipPkg.Write(zip, ZipPkg.Manifest(), files);

                var libraryRoot = Path.Combine(dir, "library");
                var library = new PackageLibrary(libraryRoot, ZipPkg.Json, new ManualClock(T0));
                Assert.Throws<PackageException>(() => library.Install(zip));

                Assert.Equal(0, library.List().Count);
                Assert.False(Directory.Exists(Path.Combine(libraryRoot, "studio-01")), "no package directory may remain");
                if (Directory.Exists(libraryRoot))
                    Assert.Equal(0, Directory.GetDirectories(libraryRoot, "*", SearchOption.AllDirectories)
                        .Count(p => Path.GetFileName(p).StartsWith(".tmp", StringComparison.Ordinal)), "no staging directory may remain");
            }
            finally
            {
                Temp.Delete(dir);
            }
        }

        [Spec("PZ-LIB-02", "install/list/open/uninstall with multiple versions (section 9)")]
        public void LibraryLifecycle()
        {
            var dir = Temp.Dir();
            try
            {
                var project = ProjectFx.Create();
                var v1 = Path.Combine(dir, "v1.airoom");
                new PackageBuilder(ZipPkg.Json).Build(project.Dir, v1);
                project.Manifest.Version = "1.2.0";
                project.SaveManifest();
                var v2 = Path.Combine(dir, "v2.airoom");
                new PackageBuilder(ZipPkg.Json).Build(project.Dir, v2);

                var libraryRoot = Path.Combine(dir, "library");
                var library = new PackageLibrary(libraryRoot, ZipPkg.Json, new ManualClock(T0));
                var first = library.Install(v1);
                var second = library.Install(v2);

                Assert.Equal("1.0.0", first.Version);
                Assert.Equal("1.2.0", second.Version);
                Assert.Equal(2, library.List().Count);
                Assert.Equal("1.2.0", library.Open("studio-01").Version);
                Assert.True(library.OpenPath("studio-01").EndsWith(Path.Combine("studio-01", "1.2.0"), StringComparison.Ordinal),
                    "the highest version is opened by default: " + library.OpenPath("studio-01"));

                var index = ZipPkg.Json.Deserialize<LibraryIndex>(File.ReadAllText(Path.Combine(libraryRoot, "index.json")));
                Assert.Equal(LibraryIndex.CurrentSchema, index.Schema);
                Assert.Equal(2, index.Packages.Count);
                var newest = index.Packages.First(p => p.Version == "1.2.0");
                Assert.Equal("studio-01", newest.Id);
                Assert.Equal("小工作室", newest.Title);
                Assert.Equal(T0.ToString("o", CultureInfo.InvariantCulture), newest.InstalledAt);
                Assert.Equal(v2, newest.Source);

                library.Uninstall("studio-01", "1.0.0");
                Assert.Equal(1, library.List().Count);
                Assert.False(Directory.Exists(Path.Combine(libraryRoot, "studio-01", "1.0.0")));
                Assert.Equal("1.2.0", library.Open("studio-01").Version);

                library.Uninstall("studio-01", "1.2.0");
                Assert.Equal(0, library.List().Count);
                Assert.False(Directory.Exists(Path.Combine(libraryRoot, "studio-01")), "the empty id directory is removed");
                var empty = ZipPkg.Json.Deserialize<LibraryIndex>(File.ReadAllText(Path.Combine(libraryRoot, "index.json")));
                Assert.Equal(0, empty.Packages.Count);
            }
            finally
            {
                Temp.Delete(dir);
            }
        }

        [Spec("PZ-LIB-03", "executables are rejected and json is never executed (section 9, ADR-0005)")]
        public void LibraryNeverExecutes()
        {
            var dir = Temp.Dir();
            try
            {
                var libraryRoot = Path.Combine(dir, "library");
                var library = new PackageLibrary(libraryRoot, ZipPkg.Json, new ManualClock(T0));

                var scriptZip = Path.Combine(dir, "script.airoom");
                var scriptFiles = ZipPkg.Files();
                scriptFiles["run.sh"] = Bytes("echo pwned");
                ZipPkg.Write(scriptZip, ZipPkg.Manifest(), scriptFiles);
                var rejected = Assert.Throws<PackageException>(() => library.Install(scriptZip));
                Assert.True(rejected.Issues.Any(i => i.Code == PackageIssueCodes.ForbiddenType), Issues.Describe(new List<PackageIssue>(rejected.Issues)));
                Assert.Equal(0, library.List().Count);

                var jsonZip = Path.Combine(dir, "commands.airoom");
                var jsonFiles = ZipPkg.Files();
                jsonFiles["assets/commands.json"] = Bytes("{ \"cmd\": \"echo pwned > pwned.txt\" }");
                ZipPkg.Write(jsonZip, ZipPkg.Manifest(), jsonFiles);
                library.Install(jsonZip);

                var installed = library.OpenPath("studio-01");
                Assert.Equal("{ \"cmd\": \"echo pwned > pwned.txt\" }",
                    File.ReadAllText(Path.Combine(installed, "assets", "commands.json")));
                Assert.False(File.Exists(Path.Combine(libraryRoot, "pwned.txt")), "commands in package data must never run");
                Assert.False(Directory.EnumerateFiles(libraryRoot, "pwned.txt", SearchOption.AllDirectories).Any());
            }
            finally
            {
                Temp.Delete(dir);
            }
        }

        [Spec("PZ-BLD-01", "export enforces model redistribution and credits (section 7)")]
        public void BuildLicenseGates()
        {
            var project = ProjectFx.Create();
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
                var output = Path.Combine(project.Dir, "out.airoom");

                var noRedistribution = Assert.Throws<PackageBuildException>(() => new PackageBuilder(ZipPkg.Json).Build(project.Dir, output));
                Assert.True(noRedistribution.Issues.Any(i => i.Code == PackageIssueCodes.RedistributionForbidden));
                Assert.False(File.Exists(output));

                project.Manifest.Models[0].AllowRedistribution = true;
                project.SaveManifest();
                var noCredits = Assert.Throws<PackageBuildException>(() => new PackageBuilder(ZipPkg.Json).Build(project.Dir, output));
                Assert.Contains(noCredits.Message, "CREDITS");
                Assert.False(File.Exists(output));

                project.Write("CREDITS.md", Bytes("Avatar by Miku (Crypton)\n"));
                new PackageBuilder(ZipPkg.Json).Build(project.Dir, output);
                Assert.True(File.Exists(output));
            }
            finally
            {
                project.Delete();
            }
        }

        [Spec("PZ-BLD-02", "export re-validates with ForDistribution = true (editor-model section 6)")]
        public void BuildValidates()
        {
            var project = ProjectFx.Create();
            try
            {
                project.Manifest.Rating = "mature";
                project.SaveManifest();
                var output = Path.Combine(project.Dir, "out.airoom");
                var failure = Assert.Throws<PackageBuildException>(() => new PackageBuilder(ZipPkg.Json).Build(project.Dir, output));
                Assert.True(failure.Issues.Any(i => i.Code == PackageIssueCodes.RatingNotAllowed), Issues.Describe(new List<PackageIssue>(failure.Issues)));
                Assert.False(File.Exists(output));
            }
            finally
            {
                project.Delete();
            }
        }

        [Spec("PZ-BLD-03", "editor data is never exported (R-PKG-13)")]
        public void BuildSkipsEditorData()
        {
            var project = ProjectFx.Create();
            try
            {
                project.Write(".airoom-editor/history.json", Bytes("{\"undo\": []}"));
                project.Write(".airoom-editor/cache/thumb.png", new byte[] { 1, 2, 3 });
                var output = Path.Combine(project.Dir, "out.airoom");
                new PackageBuilder(ZipPkg.Json).Build(project.Dir, output);

                using (var source = PackageReader.Open(output))
                {
                    Assert.False(source.Entries.Any(e => e.Path.StartsWith(".airoom-editor/", StringComparison.OrdinalIgnoreCase)),
                        "editor data must not be exported");
                }
            }
            finally
            {
                project.Delete();
            }
        }

        [Spec("PZ-BLD-04", "a failure during export leaves no partial file (editor-model section 6)")]
        public void BuildFailureLeavesNoFile()
        {
            var project = ProjectFx.Create();
            try
            {
                var output = Path.Combine(project.Dir, "out.airoom");
                var builder = new PackageBuilder(ZipPkg.Json);
                int written = 0;
                builder.FileWriting += path =>
                {
                    written++;
                    if (written == 2) throw new IOException("injected export failure");
                };

                Assert.Throws<IOException>(() => builder.Build(project.Dir, output));
                Assert.False(File.Exists(output), "no output file may be left behind");
                Assert.False(Directory.GetFiles(project.Dir, "*.tmp*", SearchOption.AllDirectories).Any(), "no temporary file may be left behind");
            }
            finally
            {
                project.Delete();
            }
        }

        // ---- helpers --------------------------------------------------------

        private static PackageManifest ReadManifest(string zipPath)
        {
            using (var source = PackageReader.Open(zipPath))
            {
                return PackageReader.ReadManifest(source, ZipPkg.Json);
            }
        }

        private static void AssertNoFilesNamed(string directory, params string[] names)
        {
            foreach (var path in Directory.GetFileSystemEntries(directory, "*", SearchOption.AllDirectories))
                Assert.False(names.Contains(Path.GetFileName(path), StringComparer.Ordinal), "unexpected extracted file: " + path);
        }

        private static int IndexOf(byte[] haystack, byte[] needle)
        {
            for (int i = 0; i + needle.Length <= haystack.Length; i++)
            {
                bool match = true;
                for (int j = 0; j < needle.Length; j++)
                {
                    if (haystack[i + j] != needle[j]) { match = false; break; }
                }
                if (match) return i;
            }
            return -1;
        }

        /// <summary>Inflate the compressed-size fields of a stored entry in both the local and central headers.</summary>
        private static void PatchCompressedSize(byte[] zip, string name, int delta)
        {
            var nameBytes = Encoding.UTF8.GetBytes(name);
            for (int i = 0; i + 46 < zip.Length; i++)
            {
                if (zip[i] == 0x50 && zip[i + 1] == 0x4B && zip[i + 2] == 0x03 && zip[i + 3] == 0x04)
                {
                    int nameLength = zip[i + 26] | (zip[i + 27] << 8);
                    if (nameLength == nameBytes.Length && Matches(zip, i + 30, nameBytes))
                        PatchInt32(zip, i + 18, delta);
                }
                else if (zip[i] == 0x50 && zip[i + 1] == 0x4B && zip[i + 2] == 0x01 && zip[i + 3] == 0x02)
                {
                    int nameLength = zip[i + 28] | (zip[i + 29] << 8);
                    if (nameLength == nameBytes.Length && Matches(zip, i + 46, nameBytes))
                        PatchInt32(zip, i + 20, delta);
                }
            }
        }

        private static bool Matches(byte[] data, int offset, byte[] expected)
        {
            for (int i = 0; i < expected.Length; i++)
                if (data[offset + i] != expected[i]) return false;
            return true;
        }

        private static void PatchInt32(byte[] data, int offset, int delta)
        {
            int value = data[offset] | (data[offset + 1] << 8) | (data[offset + 2] << 16) | (data[offset + 3] << 24);
            value += delta;
            data[offset] = (byte)value;
            data[offset + 1] = (byte)(value >> 8);
            data[offset + 2] = (byte)(value >> 16);
            data[offset + 3] = (byte)(value >> 24);
        }

        private static byte[] Bytes(string text)
        {
            return Encoding.UTF8.GetBytes(text);
        }

        [Spec("PZ-LIB-04", "a duplicate id+version is never overwritten silently; replace swaps the copy (editor-ui 3.12)")]
        public void LibraryReplaceDuplicate()
        {
            var dir = Temp.Dir();
            try
            {
                var project = ProjectFx.Create();
                var first = Path.Combine(dir, "first.airoom");
                new PackageBuilder(ZipPkg.Json).Build(project.Dir, first);

                var libraryRoot = Path.Combine(dir, "library");
                var library = new PackageLibrary(libraryRoot, ZipPkg.Json, new ManualClock(T0));
                library.Install(first);

                var duplicate = Assert.Throws<PackageException>(() => library.Install(first));
                Assert.Equal("already_installed", duplicate.Code);
                Assert.Equal(1, library.List().Count);

                project.Manifest.Title = "小工作室 改";
                project.SaveManifest();
                var second = Path.Combine(dir, "second.airoom");
                new PackageBuilder(ZipPkg.Json).Build(project.Dir, second);
                var replaced = library.Install(second, true);

                Assert.Equal("小工作室 改", replaced.Title);
                Assert.Equal(1, library.List().Count);
                string installed = File.ReadAllText(Path.Combine(libraryRoot, "studio-01", "1.0.0",
                    ProjectFx.ManifestPath));
                Assert.True(installed.Contains("小工作室 改"), "the replaced copy must come from the new package");
                Assert.Equal(0, Directory.GetDirectories(libraryRoot, "*", SearchOption.TopDirectoryOnly)
                    .Count(path => Path.GetFileName(path).StartsWith(".tmp", StringComparison.Ordinal) ||
                                   Path.GetFileName(path).StartsWith(".old", StringComparison.Ordinal)),
                    "replace must not leave staging or backup directories");
            }
            finally
            {
                Temp.Delete(dir);
            }
        }
    }

    internal sealed class TestZipItem
    {
        public string Path;
        public byte[] Bytes;
        public Action<ZipArchiveEntry> Configure;
        public CompressionLevel Level = CompressionLevel.Optimal;
    }

    internal static class ZipFx
    {
        public static void Write(string zipPath, IEnumerable<TestZipItem> items)
        {
            using (var stream = File.Create(zipPath))
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                foreach (var item in items)
                {
                    var entry = archive.CreateEntry(item.Path, item.Level);
                    if (item.Configure != null) item.Configure(entry);
                    using (var target = entry.Open())
                    {
                        if (item.Bytes != null) target.Write(item.Bytes, 0, item.Bytes.Length);
                    }
                }
            }
        }
    }

    internal static class ZipPkg
    {
        public const string ManifestPath = "manifest.airoom.json";
        public static readonly IJsonCodec Json = new SystemTextJsonCodec(AirJson.Indented);

        public static PackageManifest Manifest(string kind = PackageKinds.Room)
        {
            return new PackageManifest
            {
                Schema = "airoom.package/0.1",
                Id = "studio-01",
                Version = "1.0.0",
                Kind = kind,
                Title = "小工作室",
                Description = "",
                Author = new AuthorInfo { Name = "someone", Url = "" },
                License = new LicenseInfo { Id = "CC0-1.0", Url = "" },
                Rating = "everyone",
                Tags = new List<string> { "cozy" },
                Requires = new RequiresInfo { Airoom = ">=0.1.0", Schemas = new List<string> { "airoom.room/0.1" } },
                Entry = new EntryInfo { Room = "room.airoom.json" }
            };
        }

        public static Dictionary<string, byte[]> Files()
        {
            var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            files["room.airoom.json"] = Encoding.UTF8.GetBytes(Fx.ReadRepoFile("samples", "rooms", "studio_01.room.airoom.json"));
            files["assets/notes.md"] = Encoding.UTF8.GetBytes("# notes\n");
            files["preview.png"] = new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 };
            return files;
        }

        public static void Write(string zipPath, PackageManifest manifest, IDictionary<string, byte[]> files,
            IEnumerable<TestZipItem> extra = null, CompressionLevel level = CompressionLevel.Optimal)
        {
            manifest.Files = files
                .OrderBy(f => f.Key, StringComparer.Ordinal)
                .Select(f => new PackageFile { Path = f.Key, Sha256 = Hash(f.Value), Size = f.Value.Length })
                .ToList();
            var items = files
                .OrderBy(f => f.Key, StringComparer.Ordinal)
                .Select(f => new TestZipItem { Path = f.Key, Bytes = f.Value, Level = level })
                .ToList();
            items.Add(new TestZipItem
            {
                Path = ManifestPath,
                Bytes = Encoding.UTF8.GetBytes(Json.Serialize(manifest)),
                Level = level
            });
            if (extra != null) items.AddRange(extra);
            ZipFx.Write(zipPath, items);
        }

        public static string Hash(byte[] bytes)
        {
            using (var sha = SHA256.Create())
            {
                var hash = sha.ComputeHash(bytes);
                var text = new StringBuilder(hash.Length * 2);
                foreach (var b in hash) text.Append(b.ToString("x2", CultureInfo.InvariantCulture));
                return text.ToString();
            }
        }
    }

    // DirectoryPackageSource backs the Unity player, which reads installed packages from disk.
    public sealed class DirectoryPackageTests
    {
        [Spec("PZ-DIR-01", "an extracted package validates and reads room + scene through DirectoryPackageSource")]
        public void ExtractedPackageReads()
        {
            string work = Temp.Dir();
            try
            {
                string zip = Path.Combine(work, "studio.airoom");
                string project = Path.Combine(Fx.RepoRoot, "samples", "projects", "studio_01");
                new PackageBuilder(ZipPkg.Json).Build(project, zip);

                string installed = Path.Combine(work, "installed");
                PackageReader.Import(zip, installed, ZipPkg.Json);

                var source = new DirectoryPackageSource(installed);
                var issues = new PackageValidator(ZipPkg.Json).Validate(source, new PackageValidationOptions { ForDistribution = true });
                Assert.Equal(0, issues.Count, Issues.Describe(issues));

                var manifest = PackageReader.ReadManifest(source, ZipPkg.Json);
                var room = PackageReader.ReadRoom(source, manifest, ZipPkg.Json);
                var scene = PackageReader.ReadScene(source, ZipPkg.Json);
                var expected = ZipPkg.Json.Deserialize<SceneDefinition>(
                    File.ReadAllText(Path.Combine(project, "scene.airoom.json")));

                Assert.True(room != null && room.Id == "studio_01", "room should round-trip through the directory source");
                Assert.True(scene != null, "scene.airoom.json should be readable");
                Assert.Equal(expected.Instances.Count, scene.Instances.Count, "every scene instance should survive extraction");
                Assert.Equal(expected.Lights.Count, scene.Lights.Count, "every scene light should survive extraction");

                var paths = new HashSet<string>(source.Entries.Select(entry => entry.Path), StringComparer.Ordinal);
                Assert.True(paths.Contains("manifest.airoom.json"), "manifest should be enumerated");
                Assert.True(paths.Contains("assets/studio_kit.gltf"), "nested assets should use forward slashes");
            }
            finally
            {
                Temp.Delete(work);
            }
        }

        [Spec("PZ-DIR-02", "directory reads reject traversal, rooted paths, backslashes and missing entries")]
        public void DirectoryReadsAreConfined()
        {
            string root = Temp.Dir();
            try
            {
                File.WriteAllText(Path.Combine(root, "safe.txt"), "ok");
                File.WriteAllText(Path.Combine(Path.GetDirectoryName(root), "outside.txt"), "secret");
                var source = new DirectoryPackageSource(root);

                Assert.Equal("ok", Encoding.UTF8.GetString(source.ReadAllBytes("safe.txt")));
                Assert.Throws<PackageException>(() => source.ReadAllBytes("../outside.txt"));
                Assert.Throws<PackageException>(() => source.ReadAllBytes("/outside.txt"));
                Assert.Throws<PackageException>(() => source.ReadAllBytes("assets\\..\\safe.txt"));
                Assert.Throws<PackageException>(() => source.ReadAllBytes("missing.txt"));
                Assert.Throws<PackageException>(() => source.ComputeSha256("../outside.txt"));
            }
            finally
            {
                Temp.Delete(root);
                try { File.Delete(Path.Combine(Path.GetDirectoryName(root), "outside.txt")); } catch { }
            }
        }

        [Spec("PZ-DIR-03", "a missing scene document is optional, malformed scene JSON is a package error")]
        public void SceneOptionalAndMalformed()
        {
            string root = Temp.Dir();
            try
            {
                var source = new DirectoryPackageSource(root);
                Assert.True(PackageReader.ReadScene(source, ZipPkg.Json) == null, "no scene file should read as null");

                File.WriteAllText(Path.Combine(root, "scene.airoom.json"), "{ \"schema\": ");
                var malformed = new DirectoryPackageSource(root);
                Assert.Throws<PackageException>(() => PackageReader.ReadScene(malformed, ZipPkg.Json));
            }
            finally
            {
                Temp.Delete(root);
            }
        }
    }

    internal sealed class ProjectFx
    {
        public const string ManifestPath = "manifest.airoom.json";

        public string Dir { get; }
        public PackageManifest Manifest { get; }

        private ProjectFx(string dir)
        {
            Dir = dir;
            Manifest = ZipPkg.Manifest();
            Manifest.Created = "2026-11-04T10:00:00Z";
            Manifest.Generator = "airoom-tests/0.1.0";
        }

        public static ProjectFx Create()
        {
            var project = new ProjectFx(Temp.Dir());
            project.Write("room.airoom.json", Encoding.UTF8.GetBytes(Fx.ReadRepoFile("samples", "rooms", "studio_01.room.airoom.json")));
            project.Write("assets/notes.md", Encoding.UTF8.GetBytes("# notes\n"));
            project.Write("preview.png", new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
            project.SaveManifest();
            return project;
        }

        public void SaveManifest()
        {
            Write(ManifestPath, Encoding.UTF8.GetBytes(ZipPkg.Json.Serialize(Manifest)));
        }

        public void Write(string relativePath, byte[] bytes)
        {
            var path = PathOf(relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllBytes(path, bytes);
        }

        public string PathOf(string relativePath)
        {
            return Path.Combine(Dir, relativePath.Replace('/', Path.DirectorySeparatorChar));
        }

        public void Delete()
        {
            Temp.Delete(Dir);
        }
    }

    internal static class Temp
    {
        public static string Dir()
        {
            var dir = Path.Combine(Path.GetTempPath(), "airoom-wp09-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        public static void Delete(string dir)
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
