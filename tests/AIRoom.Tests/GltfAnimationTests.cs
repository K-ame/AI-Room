using System;
using System.Linq;
using System.Text;
using AIRoom.Packaging;

namespace AIRoom.Tests
{
    /// <summary>
    /// Executable specification of the glTF animation scanner (performance-layer.md section 8.1):
    /// durations come from sampler input accessors, bone ranges name the target nodes, and a broken
    /// animation reports the exact channel/node instead of disappearing.
    /// </summary>
    public sealed class GltfAnimationTests
    {
        private const string TwoAnimations =
            "{ \"asset\": { \"version\": \"2.0\" }," +
            " \"nodes\": [{ \"name\": \"Hips\" }, { \"name\": \"Spine\" }, { \"name\": \"Body\" }]," +
            " \"accessors\": [{ \"max\": [2.5] }, { \"max\": [1.2] }]," +
            " \"animations\": [" +
            "  { \"name\": \"Walk\", \"samplers\": [{ \"input\": 0 }, { \"input\": 1 }]," +
            "    \"channels\": [" +
            "      { \"sampler\": 0, \"target\": { \"node\": 0, \"path\": \"rotation\" } }," +
            "      { \"sampler\": 1, \"target\": { \"node\": 1, \"path\": \"translation\" } }," +
            "      { \"sampler\": 1, \"target\": { \"node\": 2, \"path\": \"weights\" } } ] }," +
            "  { \"samplers\": [{ \"input\": 1 }]," +
            "    \"channels\": [{ \"sampler\": 0, \"target\": { \"node\": 0, \"path\": \"rotation\" } }] }" +
            " ] }";

        [Spec("G-01", "animation duration is the largest input accessor max; bone range lists TRS nodes only")]
        public void ReadsDurationAndBones()
        {
            var scan = GltfAnimationReader.TryReadJson(TwoAnimations);
            Assert.Null(scan.Error);
            Assert.Equal(2, scan.Animations.Count);

            var walk = scan.Animations[0];
            Assert.Equal("Walk", walk.Name);
            Assert.Equal(2.5, walk.DurationS);
            Assert.Null(walk.Error);
            Assert.Equal("Hips,Spine", string.Join(",", walk.Nodes));

            var unnamed = scan.Animations[1];
            Assert.Equal("animation_1", unnamed.Name);
            Assert.Equal(1.2, unnamed.DurationS);
            Assert.Null(unnamed.Error);
        }

        [Spec("G-02", "plain .gltf (with BOM) and a GLB JSON chunk produce the same scan")]
        public void ReadsGltfAndGlb()
        {
            var plain = GltfAnimationReader.TryRead(Encoding.UTF8.GetBytes(TwoAnimations));
            var bom = GltfAnimationReader.TryRead(Encoding.UTF8.GetBytes("﻿" + TwoAnimations));
            var glb = GltfAnimationReader.TryRead(Glb(TwoAnimations));

            foreach (var scan in new[] { plain, bom, glb })
            {
                Assert.Null(scan.Error);
                Assert.Equal(2, scan.Animations.Count);
                Assert.Equal(2.5, scan.Animations[0].DurationS);
            }
        }

        [Spec("G-03", "a broken animation names its channel, node, sampler or accessor; other animations survive")]
        public void ReportsSpecificTrackErrors()
        {
            var scan = GltfAnimationReader.TryReadJson(
                "{ \"asset\": { \"version\": \"2.0\" }," +
                " \"nodes\": [{ \"name\": \"Hips\" }]," +
                " \"accessors\": [{ \"max\": [1.0] }, { \"min\": [0.0] }]," +
                " \"samplers\": [{ \"input\": 0 }]," +
                " \"animations\": [" +
                "  { \"name\": \"MissingNode\", \"samplers\": [{ \"input\": 0 }]," +
                "    \"channels\": [{ \"sampler\": 0, \"target\": { \"node\": 5, \"path\": \"rotation\" } }] }," +
                "  { \"name\": \"MissingSampler\", \"samplers\": [{ \"input\": 0 }]," +
                "    \"channels\": [{ \"sampler\": 9, \"target\": { \"node\": 0, \"path\": \"rotation\" } }] }," +
                "  { \"name\": \"NoMax\", \"samplers\": [{ \"input\": 1 }]," +
                "    \"channels\": [{ \"sampler\": 0, \"target\": { \"node\": 0, \"path\": \"rotation\" } }] }," +
                "  { \"name\": \"Fine\", \"samplers\": [{ \"input\": 0 }]," +
                "    \"channels\": [{ \"sampler\": 0, \"target\": { \"node\": 0, \"path\": \"rotation\" } }] }" +
                " ] }");

            Assert.Null(scan.Error);
            Assert.Equal(4, scan.Animations.Count);
            Assert.Contains(scan.Animations[0].Error, "节点 5");
            Assert.Contains(scan.Animations[1].Error, "\"Hips\"");
            Assert.Contains(scan.Animations[1].Error, "sampler 9");
            Assert.Contains(scan.Animations[2].Error, "没有 max");
            Assert.Null(scan.Animations[3].Error);
            Assert.Equal(1.0, scan.Animations[3].DurationS);
        }

        [Spec("G-04", "non-glTF bytes and missing channel lists degrade to errors, never throw")]
        public void DegradesSafely()
        {
            Assert.NotNull(GltfAnimationReader.TryRead(Encoding.UTF8.GetBytes("not a gltf file")).Error);
            Assert.NotNull(GltfAnimationReader.TryRead(new byte[] { 0x67, 0x6C, 0x54, 0x46 }).Error);
            Assert.NotNull(GltfAnimationReader.TryReadJson(string.Empty).Error);

            var empty = GltfAnimationReader.TryReadJson("{ \"asset\": { \"version\": \"2.0\" } }");
            Assert.Null(empty.Error);
            Assert.Equal(0, empty.Animations.Count);

            var noChannels = GltfAnimationReader.TryReadJson(
                "{ \"animations\": [{ \"name\": \"Empty\" }] }");
            Assert.Equal(1, noChannels.Animations.Count);
            Assert.NotNull(noChannels.Animations[0].Error);
        }

        private static byte[] Glb(string json)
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
    }
}
