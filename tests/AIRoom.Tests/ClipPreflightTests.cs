using System.Collections.Generic;
using AIRoom.Core;
using AIRoom.Editing;

namespace AIRoom.Tests
{
    /// <summary>
    /// Executable specification of the export-side clip preflight (performance-layer.md section 8.6,
    /// ADR-0024): every referenced id must resolve in the library, keep its asset, and name an
    /// animation that the asset still contains.
    /// </summary>
    public sealed class ClipPreflightTests
    {
        [Spec("E-CLIP-05", "referenced clip ids must resolve to one valid library entry whose asset exists")]
        public void ReferencesAndAssets()
        {
            var room = RoomWithBody("anim/wave");
            var library = new EditorClipLibrary();
            library.Add("assets/avatar.vrm", "wave", true, 1.0, null);
            var assets = new[] { "assets/avatar.vrm" };

            Assert.Equal(0, ClipPreflight.Check(room, library, assets).Count);

            var missing = ClipPreflight.Check(room, new EditorClipLibrary(), assets);
            Assert.Equal(1, missing.Count);
            Assert.Equal(ClipPreflight.CodeMissing, missing[0].Code);
            Assert.Equal(ClipPreflightSeverity.Error, missing[0].Severity);
            Assert.Equal("anim/wave", missing[0].Clip);

            var noAsset = ClipPreflight.Check(room, library, new string[0]);
            Assert.Equal(1, noAsset.Count);
            Assert.Equal(ClipPreflight.CodeAssetMissing, noAsset[0].Code);
            Assert.Equal("assets/avatar.vrm", noAsset[0].Asset);

            var invalid = new EditorClipLibrary();
            invalid.Clips.Add(new EditorClipDef { Id = "anim/wave" });
            var invalidIssues = ClipPreflight.Check(room, invalid, assets);
            Assert.Equal(1, invalidIssues.Count);
            Assert.Equal(ClipPreflight.CodeDefinitionInvalid, invalidIssues[0].Code);

            var duplicated = new EditorClipLibrary();
            duplicated.Clips.Add(new EditorClipDef
            {
                Id = "anim/wave", Asset = "assets/avatar.vrm", Animation = "wave"
            });
            duplicated.Clips.Add(new EditorClipDef
            {
                Id = "anim/wave", Asset = "assets/avatar.vrm", Animation = "wave_alt"
            });
            var duplicatedIssues = ClipPreflight.Check(room, duplicated, assets);
            Assert.Equal(1, duplicatedIssues.Count);
            Assert.Equal(ClipPreflight.CodeDuplicateId, duplicatedIssues[0].Code);

            // Entries no performance references never block the export.
            library.Clips.Add(new EditorClipDef { Id = "anim/unused" });
            Assert.Equal(0, ClipPreflight.Check(room, library, assets).Count);
        }

        [Spec("E-CLIP-06", "prop and micro references are checked; animation names are verified once per asset")]
        public void AnimationNamesAndProps()
        {
            var room = new RoomDefinition
            {
                Performances = new List<PerformanceDef>
                {
                    new PerformanceDef
                    {
                        Id = "desk",
                        Match = new PerformanceMatchDef { Verb = "use", Object = "desk_pc" },
                        Body = new PerformanceBodyDef { Clip = "anim/wave" },
                        Props = new List<PropClipDef>
                        {
                            new PropClipDef { Object = "desk_pc", Clip = "anim/prop", Start = 0, End = 1 }
                        },
                        Micro = new List<MicroActionDef>
                        {
                            new MicroActionDef { Clip = "anim/micro", At = MicroActionPhases.Mid }
                        }
                    }
                }
            };

            var library = new EditorClipLibrary();
            library.Add("assets/avatar.vrm", "wave", true, 1.0, null);
            library.Add("assets/avatar.vrm", "prop", true, 1.0, null);
            library.Add("assets/avatar.vrm", "micro", true, 1.0, null);

            var scan = new ClipAssetScan();
            scan.Animations.Add("idle");
            int calls = 0;
            var issues = ClipPreflight.Check(room, library, new[] { "assets/avatar.vrm" }, asset =>
            {
                calls++;
                return scan;
            });

            Assert.Equal(1, calls, "one asset is scanned once even with three referenced clips");
            Assert.Equal(3, issues.Count);
            foreach (var issue in issues)
            {
                Assert.Equal(ClipPreflight.CodeAnimationMissing, issue.Code);
                Assert.Equal(ClipPreflightSeverity.Error, issue.Severity);
            }

            scan.Animations.Add("wave");
            scan.Animations.Add("prop");
            scan.Animations.Add("micro");
            Assert.Equal(0, ClipPreflight.Check(room, library, new[] { "assets/avatar.vrm" },
                asset => scan).Count);

            var unreadable = new ClipAssetScan { Readable = false, Error = "GLB 结构无效" };
            issues = ClipPreflight.Check(room, library, new[] { "assets/avatar.vrm" }, asset => unreadable);
            Assert.Equal(3, issues.Count);
            foreach (var issue in issues)
            {
                Assert.Equal(ClipPreflight.CodeAssetUnreadable, issue.Code);
                Assert.Equal(ClipPreflightSeverity.Warning, issue.Severity);
                Assert.Equal("GLB 结构无效", issue.Detail);
            }
        }

        private static RoomDefinition RoomWithBody(string clip)
        {
            return new RoomDefinition
            {
                Performances = new List<PerformanceDef>
                {
                    new PerformanceDef
                    {
                        Id = "idle",
                        Match = new PerformanceMatchDef { Verb = "idle" },
                        Body = new PerformanceBodyDef { Clip = clip }
                    }
                }
            };
        }
    }
}
