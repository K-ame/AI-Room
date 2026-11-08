using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using AIRoom.Core;
using AIRoom.Editing;
using AIRoom.Packaging;

namespace AIRoom.Tests
{
    // The architecture rules, checked mechanically. These pass today and must keep passing.

    public sealed class ArchitectureTests
    {
        private static readonly string[] BannedInLibraries =
        {
            "DateTime.Now", "DateTime.UtcNow", "DateTimeOffset.Now", "DateTimeOffset.UtcNow",
            "new Random(", "Random.Shared", "UnityEngine", "UnityEditor", "System.Text.Json", "Newtonsoft"
        };

        [Spec("ARCH-01", "library assemblies reference only what the architecture allows (ADR-0002, 0008)")]
        public void AssemblyReferences()
        {
            void Check(Type marker, params string[] allowed)
            {
                var extra = marker.Assembly.GetReferencedAssemblies().Select(a => a.Name).Where(n => !allowed.Contains(n)).ToList();
                Assert.Equal(0, extra.Count, marker.Assembly.GetName().Name + " references: " + string.Join(", ", extra));
            }

            Check(typeof(World), "netstandard");
            Check(typeof(RoomDocument), "netstandard", "AIRoom.Core");
            Check(typeof(PackageValidator), "netstandard", "AIRoom.Core", "System.IO.Compression");
        }

        [Spec("ARCH-02", "no clock, randomness, engine or serializer in the libraries (R-CORE-4)")]
        public void BannedTokens()
        {
            Scan("src/AIRoom.Core", BannedInLibraries, "Clock.cs");
            Scan("src/AIRoom.Editing", BannedInLibraries.Concat(new[] { "System.IO" }), null);
            Scan("src/AIRoom.Packaging", BannedInLibraries, null);
        }

        [Spec("ARCH-03", "no NuGet packages anywhere in the solution")]
        public void NoPackageReferences()
        {
            foreach (var project in new[]
            {
                "src/AIRoom.Core/AIRoom.Core.csproj", "src/AIRoom.Editing/AIRoom.Editing.csproj", "src/AIRoom.Packaging/AIRoom.Packaging.csproj",
                "src/AIRoom.Host/AIRoom.Host.csproj", "src/AIRoom.Mcp/AIRoom.Mcp.csproj", "tests/AIRoom.Tests/AIRoom.Tests.csproj"
            })
                Assert.NotContains(Fx.ReadRepoFile(project.Split('/')), "<PackageReference", project);
        }

        [Spec("ARCH-04", "libraries hold no mutable static state")]
        public void NoMutableStatics()
        {
            var flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            var offenders = new List<string>();
            foreach (var assembly in new[] { typeof(World).Assembly, typeof(RoomDocument).Assembly, typeof(PackageValidator).Assembly })
                foreach (var type in assembly.GetTypes())
                    foreach (var field in type.GetFields(flags))
                        if (!field.IsInitOnly && !field.IsLiteral && !field.Name.Contains("<"))
                            offenders.Add(type.FullName + "." + field.Name);
            Assert.Equal(0, offenders.Count, string.Join(", ", offenders));
        }

        [Spec("ARCH-05", "license and notices are in place (ADR-0001)")]
        public void LicenseFiles()
        {
            var license = Fx.ReadRepoFile("LICENSE");
            Assert.Contains(license, "Apache License");
            Assert.Contains(license, "Version 2.0");
            Assert.Contains(Fx.ReadRepoFile("NOTICE"), "AI Room");
            Assert.Contains(Fx.ReadRepoFile("THIRD_PARTY_NOTICES.md"), "Never use");
        }

        private static void Scan(string relativeDir, IEnumerable<string> banned, string exceptFile)
        {
            var root = Path.Combine(Fx.RepoRoot, relativeDir.Replace('/', Path.DirectorySeparatorChar));
            var hits = new List<string>();
            foreach (var file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
            {
                if (file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) || file.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar)) continue;
                if (exceptFile != null && Path.GetFileName(file) == exceptFile) continue;
                int lineNumber = 0;
                foreach (var raw in File.ReadLines(file))
                {
                    lineNumber++;
                    int comment = raw.IndexOf("//", StringComparison.Ordinal);
                    var line = comment >= 0 ? raw.Substring(0, comment) : raw;
                    foreach (var token in banned)
                        if (line.Contains(token)) hits.Add(Path.GetFileName(file) + ":" + lineNumber + " uses " + token);
                    if (relativeDir.EndsWith("Editing") && (Regex.IsMatch(line, @"\bFile\.") || Regex.IsMatch(line, @"\bDirectory\.")))
                        hits.Add(Path.GetFileName(file) + ":" + lineNumber + " does IO");
                }
            }
            Assert.Equal(0, hits.Count, string.Join("; ", hits));
        }
    }
}
