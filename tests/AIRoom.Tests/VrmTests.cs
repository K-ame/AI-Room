using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text;
using AIRoom.Packaging;

namespace AIRoom.Tests
{
    /// <summary>Executable specification of the VRM metadata reading rule (package-format.md section 7).</summary>
    public sealed class VrmLicenseTests
    {
        internal static byte[] Glb(string json)
        {
            byte[] payload = Encoding.UTF8.GetBytes(json);
            int padded = (payload.Length + 3) & ~3;
            int length = 20 + padded;
            var bytes = new byte[length];
            WriteUInt32(bytes, 0, 0x46546C67);
            WriteUInt32(bytes, 4, 2);
            WriteUInt32(bytes, 8, (uint)length);
            WriteUInt32(bytes, 12, (uint)padded);
            WriteUInt32(bytes, 16, 0x4E4F534A);
            Array.Copy(payload, 0, bytes, 20, payload.Length);
            for (int i = 20 + payload.Length; i < bytes.Length; i++) bytes[i] = 0x20;
            return bytes;
        }

        private static void WriteUInt32(byte[] bytes, int offset, uint value)
        {
            bytes[offset] = (byte)value;
            bytes[offset + 1] = (byte)(value >> 8);
            bytes[offset + 2] = (byte)(value >> 16);
            bytes[offset + 3] = (byte)(value >> 24);
        }

        private static string Authors(ModelLicense license)
        {
            return license.Authors == null ? null : string.Join(",", license.Authors);
        }

        [Spec("P-17", "VRM 1.0 meta maps to model license fields; only the glTF JSON chunk is read (package-format.md 7)")]
        public void Vrm1Metadata()
        {
            var license = VrmLicenseReader.TryRead(Glb(
                "{ \"asset\": { \"version\": \"2.0\" }, \"extensions\": { \"VRMC_vrm\": { \"specVersion\": \"1.0\", \"meta\": {" +
                " \"name\": \"Aki\", \"authors\": [\"Studio A\", \"Rin\"], \"licenseUrl\": \"https://example.com/license\"," +
                " \"avatarPermission\": \"everyone\", \"commercialUsage\": \"personalNonProfit\"," +
                " \"allowRedistribution\": true, \"allowExcessivelyViolentUsage\": false," +
                " \"allowExcessivelySexualUsage\": false, \"creditNotation\": \"required\" } } } }"));

            Assert.NotNull(license);
            Assert.Equal("Aki", license.Name);
            Assert.Equal("Studio A,Rin", Authors(license));
            Assert.Equal("https://example.com/license", license.License);
            Assert.Equal("everyone", license.AvatarPermission);
            Assert.Equal("personalNonProfit", license.CommercialUsage);
            Assert.Equal(true, license.AllowRedistribution);
            Assert.Equal(false, license.AllowExcessivelyViolentUsage);
            Assert.Equal(false, license.AllowExcessivelySexualUsage);
            Assert.Equal("required", license.CreditNotation);
        }

        [Spec("P-17", "VRM 0.x enums map to the 1.0 vocabulary and 0.x has no redistribution flag (package-format.md 7)")]
        public void Vrm0Metadata()
        {
            var license = VrmLicenseReader.TryRead(Glb(
                "{ \"asset\": { \"version\": \"2.0\" }, \"extensions\": { \"VRM\": { \"specVersion\": \"0.0\", \"meta\": {" +
                " \"title\": \"Mio\", \"author\": \"Studio B\", \"licenseName\": \"CC_BY_4.0\"," +
                " \"allowedUserName\": \"OnlyAuthor\", \"commercialUssageName\": \"Disallow\"," +
                " \"violentUssageName\": \"Allow\", \"sexualUssageName\": \"Disallow\" } } } }"));

            Assert.NotNull(license);
            Assert.Equal("Mio", license.Name);
            Assert.Equal("Studio B", Authors(license));
            Assert.Equal("CC_BY_4.0", license.License);
            Assert.Equal("onlyAuthor", license.AvatarPermission);
            Assert.Equal("personalNonProfit", license.CommercialUsage);
            Assert.Equal(true, license.AllowExcessivelyViolentUsage);
            Assert.Equal(false, license.AllowExcessivelySexualUsage);
            Assert.Null(license.AllowRedistribution);
            Assert.Null(license.CreditNotation);
        }

        [Spec("P-17", "non-GLB, truncated, malformed and meta-less inputs return null instead of throwing")]
        public void BadInput()
        {
            Assert.Null(VrmLicenseReader.TryRead((byte[])null));
            Assert.Null(VrmLicenseReader.TryRead(new byte[0]));
            Assert.Null(VrmLicenseReader.TryRead(Encoding.UTF8.GetBytes("not a glb file at all")));

            byte[] valid = Glb("{ \"extensions\": { \"VRMC_vrm\": { \"meta\": { \"name\": \"Aki\" } } } }");
            var truncated = new byte[valid.Length - 4];
            Array.Copy(valid, truncated, truncated.Length);
            Assert.Null(VrmLicenseReader.TryRead(truncated));

            var wrongVersion = (byte[])valid.Clone();
            WriteUInt32(wrongVersion, 4, 1);
            Assert.Null(VrmLicenseReader.TryRead(wrongVersion));

            // A GLB without a VRM extension, and a VRM extension without meta, are not VRM licenses.
            Assert.Null(VrmLicenseReader.TryRead(Glb("{ \"asset\": { \"version\": \"2.0\" } }")));
            Assert.Null(VrmLicenseReader.TryRead(Glb("{ \"extensions\": { \"VRMC_vrm\": { \"specVersion\": \"1.0\" } } }")));

            // Malformed JSON and a hostile depth must degrade to null, not crash.
            Assert.Null(VrmLicenseReader.TryRead(Glb("{ \"extensions\": ")));
            string deep = "{ \"extensions\": " + new string('[', 300) + new string(']', 300) + " }";
            Assert.Null(VrmLicenseReader.TryRead(Glb(deep)));
        }

        [Spec("P-VRM-1", "Inspecting a VRM reads only the JSON and accepts in-range unique body bindings")]
        public void ReadsOnlyMetadata()
        {
            byte[] bytes = Glb("""
                { "nodes":[{},{},{},{}],"extensions":{"VRMC_vrm":{"specVersion":"1.0",
                  "meta":{"name":"Body","authors":["A"]},"humanoid":{"humanBones":{
                  "hips":{"node":0},"head":{"node":1},"leftHand":{"node":3},
                  "rightHand":{"node":3},"leftFoot":{"node":5},"leftEye":{"node":0.5},
                  "notABone":{"node":2}}}}}}
                """);
            int end = bytes.Length;
            Array.Resize(ref bytes, end + 1024 * 1024);
            WriteUInt32(bytes, 8, (uint)bytes.Length);
            using var stream = new MemoryStream(bytes);
            var info = VrmLicenseReader.Inspect(stream);
            Assert.NotNull(info);
            Assert.Equal("1.0", info.Format);
            Assert.Equal("Body", info.License.Name);
            Assert.Equal(3, info.Bones.Count);
            Assert.Equal(3, info.Bones["leftHand"]);
            Assert.True(info.MissingBodyBones.Contains("leftFoot"));
            Assert.True(info.MissingBodyBones.Contains("rightHand"));
            Assert.Equal((long)end, stream.Position);
            stream.Position = 0;
            Assert.Equal("Body", VrmLicenseReader.TryRead(stream).Name);
            Assert.Equal((long)end, stream.Position);
        }

        [Spec("P-VRM-2", "Legacy humanoids use the array form and truncated or over-budget JSON is refused")]
        public void LegacyAndBadHeaders()
        {
            byte[] bytes = Glb("""
                {"nodes":[{},{}],"extensions":{"VRM":{"meta":{"title":"Old","author":"Painter"},
                "humanoid":{"humanBones":[{"bone":"hips","node":0},{"bone":"head","node":1},
                {"bone":"neck","node":-1},null]}}}}
                """);
            using var stream = new MemoryStream(bytes);
            stream.Position = 1;
            Assert.Null(VrmLicenseReader.Inspect(stream));
            stream.Position = 0;
            var info = VrmLicenseReader.Inspect(stream);
            Assert.Equal("0.x", info.Format);
            Assert.Equal("Painter", info.License.Authors.Single());
            Assert.Equal(2, info.Bones.Count);
            Assert.Null(info.License.AllowRedistribution);
            WriteUInt32(bytes, 8, 1);
            stream.Position = 0;
            Assert.Null(VrmLicenseReader.Inspect(stream));
            WriteUInt32(bytes, 8, (uint)bytes.Length + 1);
            stream.Position = 0;
            Assert.Null(VrmLicenseReader.Inspect(stream));
            WriteUInt32(bytes, 8, uint.MaxValue);
            WriteUInt32(bytes, 12, 0x7FFFFFF0);
            stream.Position = 0;
            Assert.Null(VrmLicenseReader.Inspect(stream));
        }

        [Spec("P-VRM-3", "Every included character is checked against the same rules as the package builder")]
        public void CreditsAndDistribution()
        {
            var one = new ModelLicense { Name = "One", Path = "assets/one.vrm", AllowRedistribution = true };
            var two = new ModelLicense { Name = "Two", Path = "assets/two.vrm", CreditNotation = "required", Authors = new() { "Artist" } };
            var models = new[] { one, two };
            var issues = PackageBuilder.ModelIssues(models, null);
            Assert.True(issues.Any(i => i.Code == PackageIssueCodes.RedistributionForbidden && i.Path == two.Path));
            Assert.True(issues.Any(i => i.Code == PackageIssueCodes.CreditsMissing));
            Assert.Equal(1, PackageBuilder.ModelIssues(models, "Artist").Count);
            two.AllowRedistribution = true;
            Assert.Equal(0, PackageBuilder.ModelIssues(models, "Two").Count);
        }

        [Spec("P-VRM-4", "Only bounded embedded thumbnails are read for current and legacy meta formats")]
        public void Thumbnail()
        {
            foreach (var ext in new[]
            {
                "\"VRMC_vrm\":{\"meta\":{\"thumbnailImage\":0}}",
                "\"VRM\":{\"meta\":{\"texture\":0}}"
            })
            {
                var bytes = Glb("{\"extensions\":{" + ext + "},\"textures\":[{\"source\":0}]," +
                    "\"images\":[{\"mimeType\":\"image/png\",\"bufferView\":0}]," +
                    "\"bufferViews\":[{\"buffer\":0,\"byteOffset\":4,\"byteLength\":8}]}");
                int end = bytes.Length;
                Array.Resize(ref bytes, end + 20);
                WriteUInt32(bytes, 8, (uint)bytes.Length);
                WriteUInt32(bytes, end, 12);
                WriteUInt32(bytes, end + 4, 0x004e4942);
                var marker = new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 };
                marker.CopyTo(bytes, end + 12);
                using var stream = new MemoryStream(bytes);
                var header = VrmLicenseReader.Inspect(stream);
                Assert.True(header.HasThumbnail);
                Assert.True(header.ReadThumbnail(stream).SequenceEqual(marker));
                WriteUInt32(bytes, end, 8);
                Assert.Null(header.ReadThumbnail(stream));
                WriteUInt32(bytes, end, 12);
                WriteUInt32(bytes, end + 4, 0);
                Assert.Null(header.ReadThumbnail(stream));
            }
            using var external = new MemoryStream(Glb("""
                {"extensions":{"VRMC_vrm":{"meta":{"thumbnailImage":0}}},"images":[{"uri":"icon.png"}]}
                """));
            var without = VrmLicenseReader.Inspect(external);
            Assert.False(without.HasThumbnail);
            Assert.Null(without.ReadThumbnail(external));
        }

        [Spec("P-17", "the JSON chunk is read from a stream and padding is tolerated")]
        public void StreamAndPadding()
        {
            byte[] bytes = Glb("{ \"extensions\": { \"VRMC_vrm\": { \"meta\": { \"name\": \"Streamed\" } } } }");
            using (var stream = new System.IO.MemoryStream(bytes))
            {
                var license = VrmLicenseReader.TryRead(stream);
                Assert.NotNull(license);
                Assert.Equal("Streamed", license.Name);
            }
        }
    }
}
