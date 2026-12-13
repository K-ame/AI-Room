using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using AIRoom.Core;
using AIRoom.Edit;
using AIRoom.Editing;
using AIRoom.Editing.Authoring;
using AIRoom.Host;

namespace AIRoom.Tests
{
    /// <summary>Executable form of docs/spec/authoring.md (E-AI-*).</summary>
    public sealed class AuthoringTests
    {
        // ---------------------------------------------------------------- helpers

        private static RoomDefinition EmptyRoom()
        {
            return new RoomDefinition
            {
                Schema = SceneSchemas.RoomV2,
                Id = "room",
                Zones = new List<ZoneDef>(),
                Objects = new List<ObjectDef>(),
                Cameras = new List<CameraDef>()
            };
        }

        private static SceneDefinition EmptyScene()
        {
            return new SceneDefinition
            {
                Schema = SceneSchemas.Scene,
                Environment = new SceneEnvironment
                {
                    AmbientColor = "#20242e",
                    AmbientIntensity = 0.35f,
                    Exposure = 1f
                },
                Instances = new List<SceneInstance>(),
                Lights = new List<SceneLight>()
            };
        }

        private static AuthoringPlan Plan(params AuthoringOperation[] operations)
        {
            return new AuthoringPlan
            {
                Schema = AuthoringPlan.SchemaId,
                Operations = new List<AuthoringOperation>(operations)
            };
        }

        private static AuthoringResult Run(AuthoringPlan plan, bool requireValid = true)
        {
            return AuthoringExecutor.Execute(EmptyRoom(), EmptyScene(), new List<string>(), plan,
                new AuthoringOptions { RequireValidResult = requireValid });
        }

        private static AuthoringOperation Op(string op)
        {
            return new AuthoringOperation { Op = op };
        }

        private static string Failure(AuthoringResult result)
        {
            return "plan should succeed but returned " + result.Error + ": " + result.Message;
        }

        private static string FailureTrace(AuthoringResult result)
        {
            var lines = new List<string> { result.Error + ": " + result.Message };
            foreach (var operation in result.Operations ?? new List<AuthoringOperationResult>())
                lines.Add("#" + operation.Index + " " + operation.Op + " ok=" + operation.Ok +
                          " reason=" + operation.Reason + " " + operation.Message);
            return string.Join("\n", lines);
        }

        private static string FailureTrace(AuthoringApplyResult result)
        {
            var lines = new List<string> { result.Error + ": " + result.Message };
            foreach (var operation in result.Operations ?? new List<AuthoringOperationResult>())
                lines.Add("#" + operation.Index + " " + operation.Op + " ok=" + operation.Ok +
                          " reason=" + operation.Reason + " " + operation.Message);
            return string.Join("\n", lines);
        }

        // ---------------------------------------------------------------- specs

        [Spec("E-AI-01", "Authoring: a multi-op plan runs in order on a deep copy")]
        public void AppliesInOrderOnACopy()
        {
            RoomDefinition room = EmptyRoom();
            SceneDefinition scene = EmptyScene();
            var plan = Plan(
                new AuthoringOperation { Op = "add_zone", Zone = new ZoneDef { Id = "living", Label = "客厅" } },
                new AuthoringOperation
                {
                    Op = "add_object",
                    Object = new ObjectDef { Id = "lamp", Type = "lamp", Zone = "living" }
                },
                new AuthoringOperation
                {
                    Op = "add_instance",
                    Instance = new SceneInstance { Id = "lamp_node", Asset = "assets/lamp.glb" }
                });

            var result = AuthoringExecutor.Execute(room, scene, new List<string> { "assets/lamp.glb" }, plan);

            Assert.True(result.Ok, FailureTrace(result));
            Assert.Equal(3, result.Applied);
            Assert.Equal(3, result.Operations.Count);
            Assert.True(result.Operations.All(x => x.Ok));
            Assert.Equal("living", result.Room.Zones[0].Id);
            Assert.Equal("living", result.Room.Objects[0].Zone);
            Assert.Equal("lamp_node", result.Scene.Instances[0].Id);

            // The caller's documents are untouched; the result is an independent deep copy.
            Assert.Equal(0, room.Zones.Count);
            Assert.Equal(0, room.Objects.Count);
            Assert.Equal(0, scene.Instances.Count);
            Assert.False(ReferenceEquals(room, result.Room));
            Assert.False(ReferenceEquals(scene, result.Scene));
        }

        [Spec("E-AI-02", "Authoring: a failing operation aborts the whole plan")]
        public void FailingOperationAborts()
        {
            RoomDefinition room = EmptyRoom();
            var result = AuthoringExecutor.Execute(room, EmptyScene(), new List<string>(), Plan(
                new AuthoringOperation { Op = "add_zone", Zone = new ZoneDef { Id = "living" } },
                new AuthoringOperation { Op = "add_zone", Zone = new ZoneDef { Id = "living" } },
                new AuthoringOperation { Op = "add_zone", Zone = new ZoneDef { Id = "never_reached" } }));

            Assert.False(result.Ok);
            Assert.Equal("op_failed", result.Error);
            Assert.Equal(2, result.Operations.Count);
            Assert.True(result.Operations[0].Ok);
            Assert.Equal(1, result.Operations[1].Index);
            Assert.False(result.Operations[1].Ok);
            Assert.Equal("duplicate_id", result.Operations[1].Reason);
            Assert.Null(result.Room);
            Assert.Null(result.Scene);
            Assert.Equal(0, room.Zones.Count);
        }

        [Spec("E-AI-03", "Authoring: new validation errors reject the plan unless allowed")]
        public void ValidationGateRejectsNewErrors()
        {
            // A zone with an anchored object that has no zone is an error (RoomValidator). It only appears
            // after both operations succeed, so the gate is what rejects the plan.
            var plan = Plan(
                new AuthoringOperation { Op = "add_zone", Zone = new ZoneDef { Id = "living" } },
                new AuthoringOperation
                {
                    Op = "add_object",
                    Object = new ObjectDef
                    {
                        Id = "shelf",
                        Anchors = new List<AnchorDef> { new AnchorDef { Id = "front", Pose = "stand" } }
                    }
                });

            var rejected = Run(plan);
            Assert.False(rejected.Ok);
            Assert.Equal("invalid_result", rejected.Error);
            Assert.NotNull(rejected.Validation);
            Assert.True(rejected.Validation.HasErrors);
            Assert.Contains(string.Join("\n", rejected.Validation.RoomProblems), "必须指定 zone");
            Assert.Null(rejected.Room);

            var allowed = Run(plan, requireValid: false);
            Assert.True(allowed.Ok, FailureTrace(allowed));
            Assert.True(allowed.Validation.HasErrors);
            Assert.Equal(1, allowed.Room.Objects.Count);
        }

        [Spec("E-AI-04", "Authoring: plan shape errors carry stable codes")]
        public void PlanShapeErrors()
        {
            var unknown = Run(Plan(Op("teleport")));
            Assert.Equal("unknown_op", unknown.Error);
            Assert.Equal("unknown_op", unknown.Operations[0].Reason);

            var missing = Run(Plan(Op("add_zone")));
            Assert.Equal("missing_field", missing.Error);
            Assert.Contains(missing.Message, "zone");

            var badSchema = new AuthoringPlan
            {
                Schema = "airoom.edit-plan/9.9",
                Operations = new List<AuthoringOperation> { Op("add_zone") }
            };
            Assert.Equal("unsupported_schema", Run(badSchema).Error);

            var empty = new AuthoringPlan { Schema = AuthoringPlan.SchemaId };
            Assert.Equal("empty_plan", Run(empty).Error);

            var noSchema = new AuthoringPlan
            {
                Operations = new List<AuthoringOperation> { Op("add_zone") }
            };
            Assert.Equal("invalid_plan", Run(noSchema).Error);

            var nullOperation = Plan(new AuthoringOperation[] { null });
            Assert.Equal("invalid_plan", Run(nullOperation).Error);
        }

        [Spec("E-AI-05", "Authoring: catalog matches the documented vocabulary")]
        public void CatalogMatchesSpec()
        {
            var expected = new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["add_zone"] = new[] { "zone" },
                ["remove_zone"] = new[] { "id" },
                ["add_object"] = new[] { "object" },
                ["remove_object"] = new[] { "id" },
                ["add_object_with_instance"] = new[] { "object", "instance" },
                ["rename_id"] = new[] { "kind", "id", "new_id" },
                ["set_object_zone"] = new[] { "object_id" },
                ["add_anchor"] = new[] { "object_id", "anchor" },
                ["set_anchor"] = new[] { "object_id", "anchor" },
                ["remove_anchor"] = new[] { "object_id", "anchor_id" },
                ["move_anchor"] = new[] { "object_id", "anchor_id", "pos" },
                ["set_affordance"] = new[] { "object_id", "affordance" },
                ["remove_affordance"] = new[] { "object_id", "verb" },
                ["set_state_definition"] = new[] { "object_id", "key", "values" },
                ["set_initial_state"] = new[] { "object_id", "key", "value" },
                ["set_camera"] = new[] { "camera" },
                ["remove_camera"] = new string[0],
                ["set_start"] = new[] { "start" },
                ["set_camera_role"] = new[] { "camera_id", "role" },
                ["add_instance"] = new[] { "instance" },
                ["remove_instance"] = new[] { "id" },
                ["set_transform"] = new[] { "id", "pos", "rot_euler_deg", "scale" },
                ["set_visible"] = new[] { "id", "visible" },
                ["set_object_node"] = new[] { "object_id" },
                ["reparent"] = new[] { "id" },
                ["set_material_override"] = new[] { "id", "material_overrides" },
                ["set_instance_role"] = new[] { "id", "role" },
                ["add_light"] = new[] { "light" },
                ["set_light"] = new[] { "light" },
                ["remove_light"] = new[] { "id" },
                ["set_environment"] = new[] { "environment" },
                ["add_audio"] = new string[0],
                ["update_audio"] = new[] { "id" },
                ["remove_audio"] = new[] { "id" },
                ["set_performance"] = new[] { "performance" },
                ["remove_performance"] = new[] { "id" },
                ["rename_clip"] = new[] { "id", "new_id" },
                ["add_cue"] = new[] { "cue" },
                ["set_cue"] = new[] { "cue" },
                ["remove_cue"] = new[] { "id" }
            };

            var actual = AuthoringCatalog.Describe();
            Assert.Equal(40, actual.Count);
            Assert.Equal(expected.Count, actual.Count);

            foreach (var info in actual)
            {
                Assert.True(!string.IsNullOrWhiteSpace(info.Description), info.Op + " needs a description");
                string[] fields;
                Assert.True(expected.TryGetValue(info.Op, out fields), "unexpected op in catalog: " + info.Op);
                Assert.SequenceEqual(fields, info.Required, info.Op + " required fields");
            }
        }

        [Spec("E-AI-06", "Authoring: session locks, dry-run writes nothing, save uses LF")]
        public void SessionLockAndSave()
        {
            string dir = TempDir();
            try
            {
                string roomPath = Path.Combine(dir, "room.airoom.json");
                File.WriteAllText(roomPath, JsonSerializer.Serialize(EmptyRoom(), AirJson.Compact));
                string before = File.ReadAllText(roomPath);
                var plan = Plan(new AuthoringOperation { Op = "add_zone", Zone = new ZoneDef { Id = "living" } });

                using (var session = AuthoringSession.Open(dir))
                {
                    Assert.True(File.Exists(session.LockPath), "session.lock should exist while the session is open");
                    var locked = Assert.Throws<AuthoringSessionException>(() => AuthoringSession.Open(dir));
                    Assert.Equal("project_locked", locked.Reason);

                    var dry = session.Apply(plan, dryRun: true);
                    Assert.True(dry.Ok, FailureTrace(dry));
                    Assert.True(dry.DryRun);
                    Assert.Equal(0, dry.Wrote.Count);
                    Assert.Equal(before, File.ReadAllText(roomPath));

                    var applied = session.Apply(plan);
                    Assert.True(applied.Ok, FailureTrace(applied));
                    Assert.False(applied.DryRun);
                    Assert.True(applied.Wrote.Contains("room.airoom.json"), "wrote: " + string.Join(",", applied.Wrote));
                    Assert.True(applied.Wrote.Contains("scene.airoom.json"), "wrote: " + string.Join(",", applied.Wrote));

                    string after = File.ReadAllText(session.RoomPath);
                    Assert.Contains(after, "\"living\"");
                    Assert.NotContains(after, "\r");
                    Assert.True(File.Exists(session.ScenePath), "a missing scene file should be created with defaults");
                }

                // The lock file stays behind, but the handle is what blocks: a new session opens fine.
                Assert.True(File.Exists(Path.Combine(dir, ".airoom-editor", "session.lock")));
                using (var again = AuthoringSession.Open(dir))
                {
                    Assert.Equal(1, again.Room.Zones.Count);
                }

                var missing = Assert.Throws<AuthoringSessionException>(
                    () => AuthoringSession.Open(Path.Combine(dir, "does-not-exist")));
                Assert.Equal("project_missing", missing.Reason);
            }
            finally
            {
                TryDelete(dir);
            }
        }

        [Spec("E-AI-07", "Authoring: a representative plan covers every command family")]
        public void RepresentativeChain()
        {
            var assets = new List<string>
            {
                "assets/lamp.glb", "assets/desk.glb", "assets/clips/use.glb",
                "assets/clips/use2.glb", "assets/audio/rain.ogg", "assets/audio/rain2.ogg"
            };
            var plan = Plan(
                // Room structure and interactions.
                new AuthoringOperation { Op = "add_zone", Zone = new ZoneDef { Id = "living", Label = "客厅" } },
                new AuthoringOperation
                {
                    Op = "add_object_with_instance",
                    Object = new ObjectDef
                    {
                        Id = "lamp", Type = "lamp", Zone = "living",
                        Anchors = new List<AnchorDef>
                        {
                            new AnchorDef { Id = "seat", Pose = "stand", Pos = new[] { 0f, 0f, 0f } }
                        },
                        Affordances = new List<AffordanceDef>
                        {
                            new AffordanceDef { Verb = "toggle", Anchor = "seat" }
                        },
                        States = new Dictionary<string, List<string>>
                        {
                            ["on"] = new List<string> { "off", "on" }
                        },
                        State = new Dictionary<string, string> { ["on"] = "off" }
                    },
                    Instance = new SceneInstance { Id = "lamp_node", Asset = "assets/lamp.glb" }
                },
                new AuthoringOperation
                {
                    Op = "add_anchor",
                    ObjectId = "lamp",
                    Anchor = new AnchorDef { Id = "top", Pose = "touch", Pos = new[] { 0f, 1f, 0f } }
                },
                new AuthoringOperation
                {
                    Op = "set_anchor",
                    ObjectId = "lamp",
                    Anchor = new AnchorDef { Id = "top", Pose = "touch", Pos = new[] { 0f, 1.05f, 0f } }
                },
                new AuthoringOperation
                {
                    Op = "move_anchor", ObjectId = "lamp", AnchorId = "top",
                    Pos = new[] { 0f, 1.1f, 0f }
                },
                new AuthoringOperation
                {
                    Op = "set_state_definition", ObjectId = "lamp", Key = "on",
                    Values = new List<string> { "off", "on", "dim" }
                },
                new AuthoringOperation
                {
                    Op = "set_initial_state", ObjectId = "lamp", Key = "on", Value = "dim"
                },
                new AuthoringOperation
                {
                    Op = "set_affordance", ObjectId = "lamp",
                    Affordance = new AffordanceDef
                    {
                        Verb = "toggle", Anchor = "seat",
                        Sets = new Dictionary<string, string> { ["on"] = "on" }
                    }
                },
                new AuthoringOperation { Op = "remove_affordance", ObjectId = "lamp", Verb = "toggle" },

                // Scene instances.
                new AuthoringOperation
                {
                    Op = "add_instance",
                    Instance = new SceneInstance { Id = "desk_node", Asset = "assets/desk.glb" }
                },
                new AuthoringOperation
                {
                    Op = "set_transform", Id = "desk_node",
                    Pos = new[] { 1f, 0f, 2f }, RotEulerDeg = new[] { 0f, 90f, 0f }, Scale = new[] { 1f, 1f, 1f }
                },
                new AuthoringOperation { Op = "set_visible", Id = "desk_node", Visible = false },
                new AuthoringOperation { Op = "reparent", Id = "desk_node", ParentId = "lamp_node" },
                new AuthoringOperation { Op = "reparent", Id = "desk_node", ParentId = "" },
                new AuthoringOperation
                {
                    Op = "set_material_override", Id = "desk_node",
                    MaterialOverrides = new List<MaterialOverrideDef>
                    {
                        new MaterialOverrideDef { Node = "Body", BaseColor = "#334455" }
                    }
                },
                new AuthoringOperation { Op = "add_object", Object = new ObjectDef { Id = "desk" } },
                new AuthoringOperation { Op = "set_object_node", ObjectId = "desk", NodeId = "desk_node" },
                new AuthoringOperation { Op = "set_object_zone", ObjectId = "desk", ZoneId = "living" },

                // Cameras and start.
                new AuthoringOperation
                {
                    Op = "set_camera",
                    Camera = new CameraDef
                    {
                        Id = "cam_main", Pos = new[] { 0f, 1.6f, 3f }, LookAt = new[] { 0f, 1f, 0f }, FovDeg = 50
                    }
                },
                new AuthoringOperation { Op = "set_camera_role", CameraId = "cam_main", Role = "wide" },
                new AuthoringOperation
                {
                    Op = "set_start", Start = new StartDef { Zone = "living", Anchor = "lamp/seat" }
                },

                // Lights and environment.
                new AuthoringOperation
                {
                    Op = "add_light",
                    Light = new SceneLight
                    {
                        Id = "env", Type = "ambient", ColorSrgb = "#ffffff", Intensity = 0.4f
                    }
                },
                new AuthoringOperation
                {
                    Op = "set_light",
                    Light = new SceneLight
                    {
                        Id = "env", Type = "ambient", ColorSrgb = "#ffffff", Intensity = 0.5f
                    }
                },
                new AuthoringOperation
                {
                    Op = "add_light",
                    Light = new SceneLight
                    {
                        Id = "key", Type = "point", Pos = new[] { 1f, 2f, 1f }, RangeM = 5f,
                        ColorSrgb = "#ffddaa", Intensity = 1.2f
                    }
                },
                new AuthoringOperation { Op = "remove_light", Id = "key" },
                new AuthoringOperation
                {
                    Op = "set_environment",
                    Environment = new SceneEnvironment
                    {
                        AmbientColor = "#30343f", AmbientIntensity = 0.4f, Exposure = 1.1f
                    }
                },

                // Audio.
                new AuthoringOperation
                {
                    Op = "add_audio",
                    Ambient = new AmbientAudioDef { Id = "rain", File = "assets/audio/rain.ogg", Volume = 0.4 }
                },
                new AuthoringOperation
                {
                    Op = "update_audio", Id = "rain",
                    Ambient = new AmbientAudioDef { Id = "rain", File = "assets/audio/rain2.ogg", Volume = 0.6 }
                },
                new AuthoringOperation { Op = "remove_audio", Id = "rain" },

                // Cues and performances.
                new AuthoringOperation
                {
                    Op = "add_cue",
                    Cue = new CueDef
                    {
                        Id = "cut1", On = CueEvents.SegmentStarted, Segment = "use:draw", Camera = "cam_main"
                    }
                },
                new AuthoringOperation
                {
                    Op = "set_cue",
                    Cue = new CueDef
                    {
                        Id = "cut1", On = CueEvents.SegmentStarted, Segment = "use:draw",
                        Camera = "cam_main", Priority = 30
                    }
                },
                new AuthoringOperation { Op = "remove_cue", Id = "cut1" },
                new AuthoringOperation
                {
                    Op = "set_performance",
                    Performance = new PerformanceDef
                    {
                        Id = "p1",
                        Match = new PerformanceMatchDef { Verb = "use", Object = "lamp" },
                        Body = new PerformanceBodyDef { Clip = "assets/clips/use.glb" }
                    }
                },
                new AuthoringOperation
                {
                    Op = "rename_clip", Id = "assets/clips/use.glb", NewId = "assets/clips/use2.glb"
                },
                new AuthoringOperation { Op = "remove_performance", Id = "p1" },
                new AuthoringOperation { Op = "rename_id", Kind = "object", Id = "lamp", NewId = "floor_lamp" },
                new AuthoringOperation { Op = "remove_anchor", ObjectId = "floor_lamp", AnchorId = "top" },

                // Removals on throwaway entities (the command family, end to end).
                new AuthoringOperation
                {
                    Op = "add_instance",
                    Instance = new SceneInstance { Id = "temp_node", Asset = "assets/lamp.glb" }
                },
                new AuthoringOperation { Op = "remove_instance", Id = "temp_node" },
                new AuthoringOperation { Op = "add_zone", Zone = new ZoneDef { Id = "temp_zone" } },
                new AuthoringOperation { Op = "remove_zone", Id = "temp_zone" },
                new AuthoringOperation { Op = "add_object", Object = new ObjectDef { Id = "temp_obj" } },
                new AuthoringOperation { Op = "remove_object", Id = "temp_obj" },
                new AuthoringOperation
                {
                    Op = "set_camera",
                    Camera = new CameraDef
                    {
                        Id = "cam_temp", Pos = new[] { 2f, 1.5f, 2f }, LookAt = new[] { 0f, 1f, 0f }
                    }
                },
                new AuthoringOperation { Op = "remove_camera", CameraId = "cam_temp" },
                new AuthoringOperation
                {
                    Op = "add_light",
                    Light = new SceneLight
                    {
                        Id = "temp_light", Type = "point", Pos = new[] { 2f, 2f, 2f }, RangeM = 3f,
                        ColorSrgb = "#ffffff", Intensity = 0.2f
                    }
                },
                new AuthoringOperation { Op = "remove_light", Id = "temp_light" },
                new AuthoringOperation
                {
                    Op = "add_audio",
                    Ambient = new AmbientAudioDef { Id = "temp_audio", File = "assets/audio/rain.ogg" }
                },
                new AuthoringOperation { Op = "remove_audio", Id = "temp_audio" },
                new AuthoringOperation
                {
                    Op = "set_performance",
                    Performance = new PerformanceDef
                    {
                        Id = "p2",
                        Match = new PerformanceMatchDef { Verb = "use" },
                        Body = new PerformanceBodyDef { Clip = "assets/clips/use.glb" }
                    }
                },
                new AuthoringOperation { Op = "remove_performance", Id = "p2" },
                new AuthoringOperation
                {
                    Op = "add_cue",
                    Cue = new CueDef
                    {
                        Id = "cut2", On = CueEvents.SegmentFinished, Segment = "use:draw", Camera = "cam_main"
                    }
                },
                new AuthoringOperation { Op = "remove_cue", Id = "cut2" });

            var result = AuthoringExecutor.Execute(EmptyRoom(), EmptyScene(), assets, plan);

            Assert.True(result.Ok, FailureTrace(result));
            Assert.Equal(plan.Operations.Count, result.Applied);

            RoomDefinition room = result.Room;
            SceneDefinition scene = result.Scene;
            Assert.Equal(1, room.Zones.Count);
            Assert.Equal("living", room.Zones[0].Id);
            Assert.Equal(2, room.Objects.Count);
            Assert.Equal("floor_lamp", room.Objects[0].Id);
            Assert.Equal("living", room.Objects[0].Zone);
            Assert.Equal("lamp_node", room.Objects[0].Node);
            Assert.Equal("seat", room.Objects[0].Anchors.Single().Id);
            Assert.Equal("dim", room.Objects[0].State["on"]);
            Assert.Equal(0, room.Objects[0].Affordances.Count);
            Assert.Equal("desk_node", room.Objects[1].Node);
            Assert.Equal(1, room.Cameras.Count);
            Assert.Equal("wide", room.Cameras[0].Role);
            Assert.Equal("living", room.Start.Zone);
            Assert.Equal("floor_lamp/seat", room.Start.Anchor);
            Assert.Equal(0, room.Performances.Count);
            Assert.Equal(0, room.Cues.Count);

            Assert.Equal(2, scene.Instances.Count);
            Assert.Equal("lamp_node", scene.Instances[0].Id);
            SceneInstance desk = scene.Instances[1];
            Assert.Equal("desk_node", desk.Id);
            Assert.Null(desk.Parent);
            Assert.False(desk.Visible);
            Assert.Equal("#334455", desk.MaterialOverrides[0].BaseColor);
            Assert.Equal(1, scene.Lights.Count);
            Assert.Equal("env", scene.Lights[0].Id);
            Assert.Equal(0.5f, scene.Lights[0].Intensity.Value);
            Assert.Equal("#30343f", scene.Environment.AmbientColor);
        }

        // ---------------------------------------------------------------- temp files

        private static string TempDir()
        {
            string dir = Path.Combine(Path.GetTempPath(), "airoom-authoring-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static void TryDelete(string dir)
        {
            try { Directory.Delete(dir, true); }
            catch (Exception) { }
        }
    }
}
