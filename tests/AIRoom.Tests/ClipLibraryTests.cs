using System;
using System.Collections.Generic;
using AIRoom.Core;
using AIRoom.Editing;
using AIRoom.Editing.Commands;

namespace AIRoom.Tests
{
    /// <summary>
    /// Executable specification of the editor clip library (performance-layer.md section 8.1,
    /// ADR-0025): generated ids are package-relative, scanning is idempotent, renames rewrite every
    /// performance reference and undo restores them.
    /// </summary>
    public sealed class ClipLibraryTests
    {
        [Spec("E-CLIP-01", "clip ids are anim/<slug>, unique, and obey the clip reference rules")]
        public void SuggestedIds()
        {
            var library = new EditorClipLibrary();
            Assert.Equal("anim/desk_work_loop",
                EditorClipLibrary.SuggestId(library, "assets/avatar.glb", "Desk Work Loop"));

            library.Add("assets/avatar.glb", "Desk Work Loop", true, 2.5, new[] { "Hips" });
            Assert.Equal("anim/desk_work_loop_2",
                EditorClipLibrary.SuggestId(library, "assets/other.glb", "Desk Work Loop"));

            // Non-ASCII animation names fall back to the asset file name; digits and case normalize.
            Assert.Equal("anim/chair", EditorClipLibrary.SuggestId(library, "assets/Chair.glb", "待机"));
            Assert.Equal("anim/idle_2", EditorClipLibrary.SuggestId(library, "a.glb", "Idle 2"));

            Assert.True(ClipIds.IsValid("anim/desk_work_loop"));
            Assert.True(ClipIds.IsValid("anim/take_01.glb"));
            Assert.False(ClipIds.IsValid("/abs/path"));
            Assert.False(ClipIds.IsValid("../escape"));
            Assert.False(ClipIds.IsValid("a//b"));
            Assert.False(ClipIds.IsValid(string.Empty));
        }

        [Spec("E-CLIP-02", "scanning is idempotent; rename rejects unsafe or duplicate ids and keeps the author's loop flag")]
        public void AddRenameRemove()
        {
            var library = new EditorClipLibrary();
            var first = library.Add("assets/avatar.glb", "Walk", true, 1.2, new[] { "Hips", "Spine" });
            var again = library.Add("assets/avatar.glb", "Walk", false, 9.9, null);

            Assert.Equal(1, library.Clips.Count);
            Assert.True(ReferenceEquals(first, again));
            Assert.True(again.Loop, "a rescan must not overwrite the author's loop choice");
            Assert.Equal(1.2, again.DurationS);

            string oldId = first.Id;
            string error;
            Assert.True(library.Rename(oldId, "anim/walk_cycle", out error));
            Assert.Null(error);
            Assert.NotNull(library.Find("anim/walk_cycle"));
            Assert.Null(library.Find(oldId));

            var other = library.Add("assets/avatar.glb", "Run", true, 0.9, null);
            Assert.False(library.Rename(other.Id, "anim/walk_cycle", out error));
            Assert.Contains(error, "已存在");
            Assert.False(library.Rename(other.Id, "../bad", out error));
            Assert.NotNull(error);

            Assert.True(library.Remove("anim/walk_cycle"));
            Assert.False(library.Remove("anim/walk_cycle"));
            Assert.Equal(1, library.Clips.Count);
        }

        [Spec("E-CLIP-03", "the usage index maps body, prop and micro clips to their performance object and verb")]
        public void UsageIndex()
        {
            var room = new RoomDefinition
            {
                Performances = new List<PerformanceDef>
                {
                    new PerformanceDef
                    {
                        Id = "desk",
                        Match = new PerformanceMatchDef { Verb = "use", Object = "desk_pc" },
                        Body = new PerformanceBodyDef { Clip = "anim/desk_work_loop" }
                    },
                    new PerformanceDef
                    {
                        Id = "chair",
                        Match = new PerformanceMatchDef { Verb = "sit", Object = "chair" },
                        Props = new List<PropClipDef>
                        {
                            new PropClipDef { Object = "chair", Clip = "anim/chair_idle_spin", Start = 0, End = 0.5 }
                        }
                    },
                    new PerformanceDef
                    {
                        Id = "idle",
                        Match = new PerformanceMatchDef { Verb = "idle" },
                        Micro = new List<MicroActionDef>
                        {
                            new MicroActionDef { Clip = "anim/desk_work_loop", At = MicroActionPhases.Early }
                        }
                    }
                }
            };

            var usage = ClipUsageIndex.Build(room);
            Assert.Equal(2, usage.Count);

            var desk = usage["anim/desk_work_loop"];
            Assert.Equal("desk_pc", string.Join(",", desk.Objects));
            Assert.Equal("use,idle", string.Join(",", desk.Verbs));

            var chair = usage["anim/chair_idle_spin"];
            Assert.Equal("chair", string.Join(",", chair.Objects));
            Assert.Equal("sit", string.Join(",", chair.Verbs));
        }

        [Spec("E-CLIP-03", "a room whose performances list is null (JSON omits it) exports without clips")]
        public void UsageIndexWithoutPerformances()
        {
            Assert.Equal(0, ClipUsageIndex.Build(new RoomDefinition()).Count);
            Assert.Equal(0, ClipUsageIndex.Build(null).Count);
            Assert.Equal(0, ClipPreflight.Check(new RoomDefinition(), new EditorClipLibrary(), null).Count);
        }

        [Spec("E-CLIP-04", "RenameClip rewrites body, prop and micro references and undo restores every string")]
        public void RenameClipCommand()
        {
            var room = new RoomDefinition
            {
                Performances = new List<PerformanceDef>
                {
                    new PerformanceDef
                    {
                        Id = "desk",
                        Match = new PerformanceMatchDef { Verb = "use", Object = "desk_pc" },
                        Body = new PerformanceBodyDef { Clip = "anim/old" },
                        Props = new List<PropClipDef>
                        {
                            new PropClipDef { Object = "desk_chair", Clip = "anim/old", Start = 0, End = 1 }
                        },
                        Micro = new List<MicroActionDef>
                        {
                            new MicroActionDef { Clip = "anim/old", At = MicroActionPhases.Mid }
                        },
                        Sounds = new List<SoundCueDef>
                        {
                            // Sound cues hold audio paths; a clip rename must not touch them.
                            new SoundCueDef { On = "start", Clip = "anim/old.ogg" }
                        }
                    }
                }
            };

            var command = new RenameClip("anim/old", "anim/new");
            command.Apply(room);
            var performance = room.Performances[0];
            Assert.Equal("anim/new", performance.Body.Clip);
            Assert.Equal("anim/new", performance.Props[0].Clip);
            Assert.Equal("anim/new", performance.Micro[0].Clip);
            Assert.Equal("anim/old.ogg", performance.Sounds[0].Clip);

            command.Revert(room);
            Assert.Equal("anim/old", performance.Body.Clip);
            Assert.Equal("anim/old", performance.Props[0].Clip);
            Assert.Equal("anim/old", performance.Micro[0].Clip);
            Assert.Equal("anim/old.ogg", performance.Sounds[0].Clip);
        }
    }
}
