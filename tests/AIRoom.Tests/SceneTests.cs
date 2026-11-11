using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using AIRoom.Core;
using AIRoom.Editing;
using AIRoom.Editing.Commands;
using AIRoom.Host;

namespace AIRoom.Tests
{
    /// <summary>Executable form of docs/spec/scene-composition.md (SC-* and E-SC-*).</summary>
    public sealed class SceneTests
    {
        // ---------------------------------------------------------------- fixtures

        private static SceneDefinition Scene()
        {
            return new SceneDefinition
            {
                Schema = SceneSchemas.Scene,
                Environment = new SceneEnvironment
                {
                    AmbientColor = "#20242e",
                    AmbientIntensity = 0.35f,
                    Fog = new SceneFog { Color = "#0b0d12", Density = 0.02f },
                    Exposure = 1.0f
                },
                Instances = new List<SceneInstance>
                {
                    Instance("chair_main", "assets/chair.glb"),
                    Instance("desk_main", "assets/desk.glb"),
                    Instance("cup_01", "assets/cup.glb", "desk_main")
                },
                Lights = new List<SceneLight>
                {
                    Spot("desk_lamp"),
                    Ambient("ambient_fill")
                }
            };
        }

        private static SceneInstance Instance(string id, string asset, string parent = null)
        {
            return new SceneInstance
            {
                Id = id,
                Asset = asset,
                Parent = parent,
                Pos = new[] { 0f, 0f, 0f },
                RotEulerDeg = new[] { 0f, 0f, 0f },
                Scale = new[] { 1f, 1f, 1f }
            };
        }

        private static SceneLight Spot(string id)
        {
            return new SceneLight
            {
                Id = id,
                Type = SceneLightTypes.Spot,
                Pos = new[] { 0.8f, 1.4f, -0.2f },
                RotEulerDeg = new[] { 60f, -20f, 0f },
                ColorSrgb = "#ffb46b",
                Intensity = 2.2f,
                RangeM = 4f,
                SpotAngleDeg = 55f,
                Shadows = true
            };
        }

        private static SceneLight Ambient(string id)
        {
            return new SceneLight
            {
                Id = id,
                Type = SceneLightTypes.Ambient,
                ColorSrgb = "#ffffff",
                Intensity = 0.4f
            };
        }

        private static SceneLight Point(string id)
        {
            return new SceneLight
            {
                Id = id,
                Type = SceneLightTypes.Point,
                Pos = new[] { 0f, 1f, 0f },
                ColorSrgb = "#ffffff",
                Intensity = 1f,
                RangeM = 2f
            };
        }

        private static RoomDefinition CrossRoom()
        {
            return new RoomDefinition
            {
                Schema = SceneSchemas.RoomV2,
                Id = "cross",
                Objects = new List<ObjectDef>
                {
                    new ObjectDef { Id = "chair", Node = "chair_main" },
                    new ObjectDef { Id = "desk", Node = "desk_main" }
                },
                Cameras = new List<CameraDef> { new CameraDef { Id = "cam_main", Node = "chair_main" } }
            };
        }

        private static List<SceneIssue> Validate(SceneDefinition scene, RoomDefinition room = null,
            IReadOnlyCollection<string> assets = null)
        {
            return SceneValidator.Validate(scene, room, assets);
        }

        private static bool Has(List<SceneIssue> issues, string code, string path = null)
        {
            foreach (var issue in issues)
                if (issue != null && issue.Code == code && (path == null || issue.Path == path)) return true;
            return false;
        }

        private static void AssertHas(List<SceneIssue> issues, string code, string path = null)
        {
            Assert.True(Has(issues, code, path), "expected " + code + (path == null ? "" : " at " + path) + "; got " + Dump(issues));
        }

        private static void AssertHasNot(List<SceneIssue> issues, string code, string path = null)
        {
            Assert.False(Has(issues, code, path), "did not expect " + code + (path == null ? "" : " at " + path) + "; got " + Dump(issues));
        }

        private static bool HasWarning(List<SceneIssue> issues, string code, string path = null)
        {
            foreach (var issue in issues)
                if (issue != null && issue.Code == code && issue.Severity == SceneIssueSeverity.Warning
                    && (path == null || issue.Path == path)) return true;
            return false;
        }

        private static int ErrorCount(List<SceneIssue> issues)
        {
            return issues.Count(i => i != null && i.Severity == SceneIssueSeverity.Error);
        }

        private static string Dump(List<SceneIssue> issues)
        {
            if (issues == null || issues.Count == 0) return "(none)";
            return string.Join("; ", issues.Select(i => i == null ? "null" : i.ToString()));
        }

        private static SceneInstance Find(SceneDefinition scene, string id)
        {
            return scene.Instances.First(i => i.Id == id);
        }

        private static string N(SceneDefinition scene)
        {
            return JsonSerializer.Serialize(scene, AirJson.Indented);
        }

        private static void AssertRejected(SceneDocument doc, ISceneCommand command)
        {
            var before = doc.Snapshot();
            Assert.Throws<EditException>(() => doc.Execute(command));
            Assert.True(SceneCanonicalizer.AreEqual(before, doc.Scene), command.Name + " changed the scene while failing");
            Assert.False(doc.CanUndo, command.Name + " entered the undo stack");
            Assert.False(doc.IsDirty, command.Name + " dirtied the document");
        }

        // ---------------------------------------------------------------- SC

        [Spec("SC-01", "canonical scene serialization is stable and order independent")]
        public void CanonicalSerialization()
        {
            var a = Scene();
            var b = Scene();
            b.Instances = new List<SceneInstance> { b.Instances[1], b.Instances[2], b.Instances[0] };
            b.Lights = new List<SceneLight> { b.Lights[1], b.Lights[0] };

            Assert.True(SceneCanonicalizer.AreEqual(a, b), "same content in a different declaration order must be equal");
            Assert.Equal(N(SceneCanonicalizer.Normalize(a)), N(SceneCanonicalizer.Normalize(b)));
            Assert.Equal(N(SceneCanonicalizer.Normalize(a)), N(SceneCanonicalizer.Normalize(a)));

            a.Instances[0].Pos[0] = 0.123456789f;
            var normalized = SceneCanonicalizer.Normalize(a);
            Assert.Near(0.123457, normalized.Instances.First(i => i.Id == "chair_main").Pos[0], 0.000005,
                "export floats round to six decimal places");
        }

        [Spec("SC-02", "parent chains must exist and must not form a cycle")]
        public void ParentRules()
        {
            var cycle = Scene();
            cycle.Instances[0].Parent = "cup_01";
            cycle.Instances[2].Parent = "chair_main";
            AssertHas(Validate(cycle), SceneIssueCodes.ParentCycle);

            var self = Scene();
            self.Instances[0].Parent = "chair_main";
            AssertHas(Validate(self), SceneIssueCodes.ParentCycle);

            var missing = Scene();
            missing.Instances[0].Parent = "nowhere";
            AssertHas(Validate(missing), SceneIssueCodes.ParentMissing);

            var valid = Scene();
            AssertHasNot(Validate(valid), SceneIssueCodes.ParentCycle);
            AssertHasNot(Validate(valid), SceneIssueCodes.ParentMissing);
        }

        [Spec("SC-03", "asset paths are package-relative and safe")]
        public void AssetPaths()
        {
            foreach (var asset in new[]
            {
                "",
                "/assets/chair.glb",
                "assets/../chair.glb",
                "assets\\chair.glb",
                @"C:\assets\chair.glb",
                @"\\server\share\chair.glb",
                "https://example.com/chair.glb",
                "assets//chair.glb",
                "assets/chair.png"
            })
            {
                var scene = Scene();
                scene.Instances[0].Asset = asset;
                AssertHas(Validate(scene), SceneIssueCodes.AssetInvalid);
            }

            var safe = Scene();
            AssertHasNot(Validate(safe), SceneIssueCodes.AssetInvalid);

            var missing = Scene();
            AssertHas(Validate(missing, null, new[] { "assets/desk.glb", "assets/cup.glb" }),
                SceneIssueCodes.AssetMissing, "chair_main");
            Assert.Equal(0, ErrorCount(Validate(missing, null, new[]
            {
                "assets/chair.glb", "assets/desk.glb", "assets/cup.glb"
            })));

            var sky = Scene();
            sky.Environment.Sky = "https://example.com/sky.png";
            AssertHas(Validate(sky), SceneIssueCodes.EnvironmentInvalid);

            var missingSky = Scene();
            missingSky.Environment.Sky = "assets/sky.png";
            AssertHas(Validate(missingSky, null, new[] { "assets/chair.glb", "assets/desk.glb", "assets/cup.glb" }),
                SceneIssueCodes.AssetMissing, "environment.sky");
            AssertHasNot(Validate(missingSky, null, new[]
            {
                "assets/chair.glb", "assets/desk.glb", "assets/cup.glb", "assets/sky.png"
            }), SceneIssueCodes.AssetMissing, "environment.sky");
        }

        [Spec("SC-04", "at most 32 non-ambient lights and one ambient light")]
        public void LightBudget()
        {
            var scene = Scene();
            scene.Lights = new List<SceneLight>();
            for (int i = 0; i < 32; i++) scene.Lights.Add(Point("p" + i));
            AssertHasNot(Validate(scene), SceneIssueCodes.TooManyLights);

            scene.Lights.Add(Point("p32"));
            AssertHas(Validate(scene), SceneIssueCodes.TooManyLights);

            var withAmbient = Scene();
            withAmbient.Lights = new List<SceneLight> { Ambient("a") };
            for (int i = 0; i < 32; i++) withAmbient.Lights.Add(Point("p" + i));
            AssertHasNot(Validate(withAmbient), SceneIssueCodes.TooManyLights);

            withAmbient.Lights.Add(Ambient("a2"));
            AssertHas(Validate(withAmbient), SceneIssueCodes.AmbientDuplicate);
        }

        [Spec("SC-05", "semantic nodes reference existing instances; decorative instances are allowed")]
        public void CrossDocumentReferences()
        {
            var room = CrossRoom();
            room.Objects.Add(new ObjectDef { Id = "ghost_obj", Node = "ghost" });
            room.PrimaryCamera().Node = "ghost_cam";
            AssertHas(Validate(Scene(), room), SceneIssueCodes.MissingSceneInstance, "ghost_obj");
            AssertHas(Validate(Scene(), room), SceneIssueCodes.MissingSceneInstance, "cam_main");

            var decorative = Scene();
            decorative.Instances.Add(Instance("prop_01", "assets/prop.glb"));
            Assert.Equal(0, ErrorCount(Validate(decorative, CrossRoom())));

            var hidden = Scene();
            Find(hidden, "desk_main").Visible = false;
            var issues = Validate(hidden, CrossRoom());
            Assert.True(HasWarning(issues, SceneIssueCodes.HiddenInstanceReferenced, "desk"),
                "a hidden instance referenced by an object must produce a warning; got " + Dump(issues));
        }

        [Spec("SC-06", "removing a referenced instance is rejected")]
        public void RemoveReferencedInstance()
        {
            var doc = new SceneDocument(Scene(), CrossRoom());
            AssertRejected(doc, new RemoveInstance("chair_main"));
            AssertRejected(doc, new RemoveInstance("desk_main"));

            var child = new SceneDocument(Scene());
            AssertRejected(child, new RemoveInstance("desk_main"));

            var free = new SceneDocument(Scene());
            free.Execute(new RemoveInstance("cup_01"));
            Assert.SequenceEqual(new[] { "chair_main", "desk_main" }, free.Scene.Instances.Select(i => i.Id));
            free.Undo();
            Assert.SequenceEqual(new[] { "chair_main", "desk_main", "cup_01" }, free.Scene.Instances.Select(i => i.Id));
        }

        [Spec("SC-07", "material, light and environment fields are range checked")]
        public void FieldRanges()
        {
            foreach (var material in new[]
            {
                new MaterialOverrideDef { Node = "Fabric", BaseColor = "red" },
                new MaterialOverrideDef { Node = "Fabric", BaseColor = "#12345" },
                new MaterialOverrideDef { Node = "Fabric", Roughness = 1.5f },
                new MaterialOverrideDef { Node = "Fabric", Metallic = -0.1f },
                new MaterialOverrideDef { Node = "Fabric", EmissiveIntensity = -1f },
                new MaterialOverrideDef { Node = "" }
            })
            {
                var scene = Scene();
                scene.Instances[0].MaterialOverrides = new List<MaterialOverrideDef> { material };
                AssertHas(Validate(scene), SceneIssueCodes.MaterialInvalid);
            }

            var badLights = new List<SceneLight>
            {
                new SceneLight { Id = "bad1", Type = "laser", ColorSrgb = "#ffffff", Intensity = 1f },
                new SceneLight { Id = "bad2", Type = "point", Pos = new[] { 0f, 0f, 0f }, ColorSrgb = "#ffffff", Intensity = 1f, RangeM = 0f },
                new SceneLight { Id = "bad3", Type = "point", Pos = new[] { 0f, 0f, 0f }, ColorSrgb = "white", Intensity = 1f, RangeM = 1f },
                new SceneLight { Id = "bad4", Type = "spot", Pos = new[] { 0f, 0f, 0f }, RotEulerDeg = new[] { 0f, 0f, 0f }, ColorSrgb = "#ffffff", Intensity = 1f, RangeM = 1f, SpotAngleDeg = 180f },
                new SceneLight { Id = "bad5", Type = "directional", ColorSrgb = "#ffffff", Intensity = 1f },
                new SceneLight { Id = "bad6", Type = "point", Pos = new[] { 0f, 0f, 0f }, ColorSrgb = "#ffffff", Intensity = -1f, RangeM = 1f }
            };
            foreach (var light in badLights)
            {
                var scene = Scene();
                scene.Lights = new List<SceneLight> { light };
                AssertHas(Validate(scene), SceneIssueCodes.LightInvalid, light.Id);
            }

            var directional = Scene();
            directional.Lights = new List<SceneLight>
            {
                new SceneLight
                {
                    Id = "sun", Type = "directional", Pos = new[] { 0f, 3f, 0f },
                    LookAt = new[] { 0f, 0f, 0f }, ColorSrgb = "#ffffff", Intensity = 1f
                }
            };
            AssertHasNot(Validate(directional), SceneIssueCodes.LightInvalid);

            var fog = Scene();
            fog.Environment.Fog.Density = 1.5f;
            AssertHas(Validate(fog), SceneIssueCodes.EnvironmentInvalid);

            var exposure = Scene();
            exposure.Environment.Exposure = 0.05f;
            AssertHas(Validate(exposure), SceneIssueCodes.EnvironmentInvalid);

            var ambient = Scene();
            ambient.Environment.AmbientColor = "navy";
            AssertHas(Validate(ambient), SceneIssueCodes.EnvironmentInvalid);
        }

        [Spec("SC-09", "optional scene look is range checked and never blocks playback")]
        public void LookRanges()
        {
            var none = Scene();
            AssertHasNot(Validate(none), SceneIssueCodes.LookInvalid);

            var valid = Scene();
            valid.Look = new SceneLook
            {
                ShadowColor = "#98a2cc",
                ShadowThreshold = 0.38f,
                ShadowSoftness = 0.12f,
                RimIntensity = 0f,
                SpecIntensity = 0f,
                OutlineWidth = 0f,
                AmbientColor = "#7c8499",
                AmbientIntensity = 0.75f
            };
            AssertHasNot(Validate(valid), SceneIssueCodes.LookInvalid);

            var cases = new List<SceneLook>
            {
                new SceneLook { ShadowColor = "blue" },
                new SceneLook { ShadowThreshold = 1.5f },
                new SceneLook { ShadowSoftness = 0.6f },
                new SceneLook { RimPower = 0f },
                new SceneLook { SpecSoftness = 0.5f },
                new SceneLook { SpecPower = 0f },
                new SceneLook { OutlineWidth = 1f },
                new SceneLook { AmbientIntensity = -1f }
            };
            for (int i = 0; i < cases.Count; i++)
            {
                var scene = Scene();
                scene.Look = cases[i];
                var issues = Validate(scene);
                Assert.True(Has(issues, SceneIssueCodes.LookInvalid),
                    "case " + i + " was accepted; got " + Dump(issues));
            }
        }

        [Spec("SC-01", "look and grade survive canonicalization")]
        public void LookAndGradeRoundTrip()
        {
            var scene = Scene();
            scene.Look = new SceneLook
            {
                ShadowColor = "#98a2cc",
                ShadowThreshold = 0.38f,
                AmbientColor = "#7c8499",
                AmbientIntensity = 0.75f
            };
            scene.Grade = new SceneGrade
            {
                Post = new ScenePostGrade
                {
                    BloomIntensity = 0.85f,
                    BlackLift = 0.0045f,
                    SplitShadowColor = "#7c899b",
                    SplitBalance = -8f,
                    LensDistortion = 0.16f,
                    DofAperture = 5.6f
                },
                Character = new SceneCharacterGrade
                {
                    ShadeClothColor = "#c5c0df",
                    ShadeToony = 0.85f,
                    ReceiveShadows = false,
                    RimColor = "#95b8d7",
                    OutlineBodyScale = 0.004f
                }
            };

            var normalized = SceneCanonicalizer.Normalize(scene);
            Assert.NotNull(normalized.Look, "canonicalization dropped the look block");
            Assert.NotNull(normalized.Grade, "canonicalization dropped the grade block");
            Assert.Equal("#98a2cc", normalized.Look.ShadowColor);
            Assert.Equal("#c5c0df", normalized.Grade.Character.ShadeClothColor);
            Assert.Equal(false, normalized.Grade.Character.ReceiveShadows);
            Assert.True(SceneCanonicalizer.AreEqual(scene, normalized), "normalization must preserve look and grade");

            var copy = Scene();
            copy.Look = new SceneLook
            {
                ShadowColor = "#98a2cc",
                ShadowThreshold = 0.38f,
                AmbientColor = "#7c8499",
                AmbientIntensity = 0.75f
            };
            copy.Grade = new SceneGrade
            {
                Post = new ScenePostGrade
                {
                    BloomIntensity = 0.85f,
                    BlackLift = 0.0045f,
                    SplitShadowColor = "#7c899b",
                    SplitBalance = -8f,
                    LensDistortion = 0.16f,
                    DofAperture = 5.6f
                },
                Character = new SceneCharacterGrade
                {
                    ShadeClothColor = "#c5c0df",
                    ShadeToony = 0.85f,
                    ReceiveShadows = false,
                    RimColor = "#95b8d7",
                    OutlineBodyScale = 0.004f
                }
            };
            Assert.True(SceneCanonicalizer.AreEqual(scene, copy), "identical look and grade must compare equal");
            copy.Grade.Post.BloomIntensity = 0.5f;
            Assert.False(SceneCanonicalizer.AreEqual(scene, copy), "a grade difference must compare unequal");
            copy.Grade.Post.BloomIntensity = 0.85f;
            copy.Grade.Character.ReceiveShadows = true;
            Assert.False(SceneCanonicalizer.AreEqual(scene, copy), "a receive_shadows difference must compare unequal");
        }

        [Spec("SC-10", "optional scene grade is range checked and never blocks playback")]
        public void GradeRanges()
        {
            var none = Scene();
            AssertHasNot(Validate(none), SceneIssueCodes.GradeInvalid);

            var valid = Scene();
            valid.Grade = new SceneGrade
            {
                Post = new ScenePostGrade
                {
                    BloomIntensity = 0.85f,
                    BloomThreshold = 0.7f,
                    BloomScatter = 0.85f,
                    BlackLift = 0.0045f,
                    SplitShadowColor = "#7c899b",
                    SplitHighlightColor = "#fffaf3",
                    SplitBalance = -8f,
                    WhiteTemperature = -6f,
                    WhiteTint = 1f,
                    Contrast = 2f,
                    Saturation = 3f,
                    ColorFilter = "#fcfeff",
                    VignetteIntensity = 0.16f,
                    VignetteSmoothness = 0.72f,
                    VignetteColor = "#1d2335",
                    GrainIntensity = 0.12f,
                    GrainResponse = 0.75f,
                    ChromaticAberration = 0.06f,
                    LensDistortion = 0.16f,
                    DofAperture = 5.6f,
                    DofFocalLength = 50f
                },
                Character = new SceneCharacterGrade
                {
                    ShadeClothColor = "#c5c0df",
                    ShadeHairColor = "#d1cbef",
                    ShadeFaceColor = "#faefea",
                    FaceTint = "#fff6ef",
                    ShadeToony = 0.85f,
                    ShadeShift = 0.32f,
                    FaceToony = 0.95f,
                    FaceShift = 0.44f,
                    RimColor = "#95b8d7",
                    RimPower = 5.5f,
                    RimLift = 0.06f,
                    OutlineColor = "#271f2f",
                    OutlineBodyScale = 0.004f,
                    OutlineHairScale = 0.006f
                }
            };
            AssertHasNot(Validate(valid), SceneIssueCodes.GradeInvalid);

            var cases = new List<SceneGrade>
            {
                new SceneGrade { Post = new ScenePostGrade { BloomIntensity = -1f } },
                new SceneGrade { Post = new ScenePostGrade { BlackLift = 0.5f } },
                new SceneGrade { Post = new ScenePostGrade { SplitShadowColor = "blue" } },
                new SceneGrade { Post = new ScenePostGrade { VignetteIntensity = 2f } },
                new SceneGrade { Post = new ScenePostGrade { LensDistortion = 2f } },
                new SceneGrade { Post = new ScenePostGrade { DofAperture = 0f } },
                new SceneGrade { Character = new SceneCharacterGrade { ShadeHairColor = "pink" } },
                new SceneGrade { Character = new SceneCharacterGrade { ShadeShift = 2f } },
                new SceneGrade { Character = new SceneCharacterGrade { RimPower = 0f } },
                new SceneGrade { Character = new SceneCharacterGrade { OutlineBodyScale = 1f } }
            };
            for (int i = 0; i < cases.Count; i++)
            {
                var scene = Scene();
                scene.Grade = cases[i];
                var issues = Validate(scene);
                Assert.True(Has(issues, SceneIssueCodes.GradeInvalid),
                    "case " + i + " was accepted; got " + Dump(issues));
            }
        }

        [Spec("SC-08", "the reference project sample validates against its assets")]
        public void ReferenceSample()
        {
            string dir = Path.Combine(Fx.RepoRoot, "samples", "projects", "studio_01");
            var room = JsonSerializer.Deserialize<RoomDefinition>(
                File.ReadAllText(Path.Combine(dir, "room.airoom.json")), AirJson.Compact);
            var scene = JsonSerializer.Deserialize<SceneDefinition>(
                File.ReadAllText(Path.Combine(dir, "scene.airoom.json")), AirJson.Compact);
            Assert.NotNull(room);
            Assert.NotNull(scene);
            Assert.Equal(SceneSchemas.RoomV2, room.Schema);
            Assert.Equal(SceneSchemas.Scene, scene.Schema);

            var roomProblems = RoomValidator.Validate(room);
            Assert.Equal(0, roomProblems.Count, string.Join("; ", roomProblems));

            var assets = Directory.GetFiles(Path.Combine(dir, "assets"), "*", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(dir, path).Replace('\\', '/'))
                .ToList();
            var issues = SceneValidator.Validate(scene, room, assets);
            Assert.Equal(0, ErrorCount(issues), Dump(issues));
            Assert.True(scene.Instances.Count >= 30, "the sample must show dense small-object placement");
            Assert.True(scene.Lights.Count(l => l.Type != SceneLightTypes.Ambient) >= 4,
                "the sample must show a lit room");
        }

        // ---------------------------------------------------------------- E-SC

        [Spec("E-SC-01", "AddInstance / RemoveInstance revert exactly, including order")]
        public void InstanceCommands()
        {
            var doc = new SceneDocument(Scene());
            doc.Execute(new AddInstance(Instance("lamp_01", "assets/lamp.glb")));
            Assert.SequenceEqual(new[] { "chair_main", "desk_main", "cup_01", "lamp_01" },
                doc.Scene.Instances.Select(i => i.Id));

            doc.Undo();
            Assert.SequenceEqual(new[] { "chair_main", "desk_main", "cup_01" }, doc.Scene.Instances.Select(i => i.Id));
            doc.Redo();
            Assert.SequenceEqual(new[] { "chair_main", "desk_main", "cup_01", "lamp_01" },
                doc.Scene.Instances.Select(i => i.Id));

            doc.Execute(new RemoveInstance("chair_main"));
            Assert.SequenceEqual(new[] { "desk_main", "cup_01", "lamp_01" }, doc.Scene.Instances.Select(i => i.Id));
            doc.Undo();
            Assert.SequenceEqual(new[] { "chair_main", "desk_main", "cup_01", "lamp_01" },
                doc.Scene.Instances.Select(i => i.Id));

            var duplicate = new SceneDocument(Scene());
            AssertRejected(duplicate, new AddInstance(Instance("chair_main", "assets/chair.glb")));

            var nullList = Scene();
            nullList.Instances = null;
            var nullDoc = new SceneDocument(nullList);
            nullDoc.Execute(new AddInstance(Instance("only", "assets/only.glb")));
            Assert.Equal(1, nullDoc.Scene.Instances.Count);
            nullDoc.Undo();
            Assert.Null(nullDoc.Scene.Instances);

            var assets = new SceneDocument(Scene(), null, new[] { "assets/chair.glb" });
            assets.Execute(new AddInstance(Instance("second", "assets/chair.glb")));
            Assert.Equal(4, assets.Scene.Instances.Count);
            Assert.Throws<EditException>(() => assets.Execute(new AddInstance(Instance("missing", "assets/missing.glb"))));
            Assert.Equal(4, assets.Scene.Instances.Count);
        }

        [Spec("E-SC-02", "SetTransform / Reparent revert exactly and reject bad transforms")]
        public void TransformCommands()
        {
            var scene = Scene();
            var doc = new SceneDocument(scene);
            var chair = Find(scene, "chair_main");
            var oldPos = chair.Pos;
            var oldRot = chair.RotEulerDeg;
            var oldScale = chair.Scale;

            doc.Execute(new SetTransform("chair_main", new[] { 1f, 0f, 2f }, new[] { 0f, 15f, 0f }, new[] { 2f, 2f, 2f }));
            Assert.Equal(1f, chair.Pos[0]);
            Assert.Equal(15f, chair.RotEulerDeg[1]);
            Assert.Equal(2f, chair.Scale[0]);
            doc.Undo();
            Assert.SequenceEqual(oldPos, chair.Pos);
            Assert.SequenceEqual(oldRot, chair.RotEulerDeg);
            Assert.SequenceEqual(oldScale, chair.Scale);

            AssertRejected(doc, new SetTransform("chair_main", new[] { 0f, 0f, 0f }, new[] { 0f, 0f, 0f }, new[] { 1f, 0f, 1f }));
            AssertRejected(doc, new SetTransform("chair_main", null, new[] { 0f, 0f, 0f }, new[] { 1f, 1f, 1f }));
            AssertRejected(doc, new SetTransform("nowhere", new[] { 0f, 0f, 0f }, new[] { 0f, 0f, 0f }, new[] { 1f, 1f, 1f }));

            doc.Execute(new Reparent("cup_01", "chair_main"));
            Assert.Equal("chair_main", Find(scene, "cup_01").Parent);
            doc.Undo();
            Assert.Equal("desk_main", Find(scene, "cup_01").Parent);

            AssertRejected(doc, new Reparent("desk_main", "cup_01"));
            AssertRejected(doc, new Reparent("cup_01", "nowhere"));
        }

        [Spec("E-SC-03", "material and light commands revert exactly, including order")]
        public void LightCommands()
        {
            var scene = Scene();
            var doc = new SceneDocument(scene);
            var chair = Find(scene, "chair_main");
            Assert.Null(chair.MaterialOverrides);

            var overrides = new List<MaterialOverrideDef>
            {
                new MaterialOverrideDef { Node = "Fabric", BaseColor = "#2b2f3a", Roughness = 0.85f }
            };
            doc.Execute(new SetMaterialOverride("chair_main", overrides));
            Assert.Equal("#2b2f3a", chair.MaterialOverrides[0].BaseColor);
            doc.Undo();
            Assert.Null(chair.MaterialOverrides);
            doc.Redo();
            Assert.Equal(1, chair.MaterialOverrides.Count);

            doc.Execute(new AddLight(Point("new_point")));
            Assert.Equal(3, scene.Lights.Count);
            Assert.Equal("new_point", scene.Lights[2].Id);
            doc.Undo();
            Assert.Equal(2, scene.Lights.Count);
            doc.Redo();
            Assert.Equal("new_point", scene.Lights[2].Id);

            var lamp = scene.Lights[0];
            lamp.Intensity = 9f;
            doc.Execute(new SetLight(new SceneLight
            {
                Id = "desk_lamp", Type = SceneLightTypes.Spot, Pos = new[] { 1f, 2f, 3f },
                RotEulerDeg = new[] { 0f, 0f, 0f }, ColorSrgb = "#ffffff", Intensity = 1f,
                RangeM = 2f, SpotAngleDeg = 30f
            }));
            Assert.Equal(1f, scene.Lights[0].Intensity);
            Assert.Equal("desk_lamp", scene.Lights[0].Id);
            doc.Undo();
            Assert.Equal(9f, scene.Lights[0].Intensity);

            doc.Execute(new RemoveLight("desk_lamp"));
            Assert.Equal(2, scene.Lights.Count);
            doc.Undo();
            Assert.Equal("desk_lamp", scene.Lights[0].Id);

            var full = Scene();
            full.Lights = new List<SceneLight>();
            for (int i = 0; i < 32; i++) full.Lights.Add(Point("p" + i));
            var fullDoc = new SceneDocument(full);
            AssertRejected(fullDoc, new AddLight(Point("p32")));

            var ambient = new SceneDocument(Scene());
            AssertRejected(ambient, new AddLight(Ambient("ambient_second")));
        }

        [Spec("E-SC-06", "SetVisible reverts exactly and rejects unknown instances")]
        public void VisibilityCommand()
        {
            var scene = Scene();
            var doc = new SceneDocument(scene);
            var chair = Find(scene, "chair_main");
            Assert.True(chair.Visible);

            doc.Execute(new SetVisible("chair_main", false));
            Assert.False(chair.Visible);
            doc.Undo();
            Assert.True(chair.Visible);
            doc.Redo();
            Assert.False(chair.Visible);

            AssertRejected(new SceneDocument(Scene()), new SetVisible("nowhere", true));
        }

        [Spec("E-SC-06a", "SetInstanceRole reverts exactly, clears with an empty role and rejects unknown roles")]
        public void InstanceRoleCommand()
        {
            var scene = Scene();
            var doc = new SceneDocument(scene);
            var chair = Find(scene, "chair_main");
            Assert.Null(chair.Role);

            doc.Execute(new SetInstanceRole("chair_main", SceneInstanceRoles.Floor));
            Assert.Equal(SceneInstanceRoles.Floor, chair.Role);
            doc.Undo();
            Assert.Null(chair.Role);
            doc.Redo();
            Assert.Equal(SceneInstanceRoles.Floor, chair.Role);

            doc.Execute(new SetInstanceRole("chair_main", string.Empty));
            Assert.Null(chair.Role);
            doc.Undo();
            Assert.Equal(SceneInstanceRoles.Floor, chair.Role);

            AssertRejected(new SceneDocument(Scene()), new SetInstanceRole("nowhere", SceneInstanceRoles.Floor));
            AssertRejected(new SceneDocument(Scene()), new SetInstanceRole("chair_main", "ceiling"));
        }

        [Spec("SC-06a", "SceneValidator accepts known or empty roles and reports unknown ones")]
        public void RoleValidation()
        {
            var scene = Scene();
            var assets = new[] { "assets/chair.glb", "assets/desk.glb", "assets/cup.glb" };
            Find(scene, "chair_main").Role = SceneInstanceRoles.RoomShell;
            Find(scene, "desk_main").Role = SceneInstanceRoles.Floor;
            Assert.Equal(0, ErrorCount(SceneValidator.Validate(scene, null, assets)));

            Find(scene, "chair_main").Role = "ceiling";
            var issues = SceneValidator.Validate(scene, null, assets);
            Assert.True(issues.Any(i => i.Code == SceneIssueCodes.RoleInvalid && i.Path == "chair_main"));

            var left = Scene();
            var right = Scene();
            Find(left, "chair_main").Role = SceneInstanceRoles.Floor;
            Assert.False(SceneCanonicalizer.AreEqual(left, right));

            string json = JsonSerializer.Serialize(left, AirJson.Indented);
            var roundTrip = JsonSerializer.Deserialize<SceneDefinition>(json, AirJson.Compact);
            Assert.Equal(SceneInstanceRoles.Floor, Find(roundTrip, "chair_main").Role);
        }

        [Spec("E-SC-07", "SetObjectNode binds and unbinds objects and rejects unknown targets atomically")]
        public void ObjectBindingCommand()
        {
            var room = CrossRoom();
            var scene = Scene();
            var doc = new ProjectDocument(room, scene, new[] { "assets/chair.glb", "assets/desk.glb", "assets/cup.glb" });

            var chair = room.Objects.First(o => o.Id == "chair");
            Assert.Equal("chair_main", chair.Node);

            doc.Execute(new SetObjectNode("chair", "desk_main"));
            Assert.Equal("desk_main", chair.Node);
            doc.Undo();
            Assert.Equal("chair_main", chair.Node);
            doc.Redo();
            Assert.Equal("desk_main", chair.Node);

            var desk = room.Objects.First(o => o.Id == "desk");
            doc.Execute(new SetObjectNode("desk", string.Empty));
            Assert.Null(desk.Node);
            doc.Undo();
            Assert.Equal("desk_main", desk.Node);

            var before = doc.Snapshot();
            Assert.Throws<EditException>(() => doc.Execute(new SetObjectNode("nobody", "chair_main")));
            Assert.Throws<EditException>(() => doc.Execute(new SetObjectNode("chair", "nowhere")));
            Assert.True(SceneCanonicalizer.AreEqual(before.Scene, doc.Scene), "rejected bindings must not change the scene");
            Assert.True(RoomCanonicalizer.AreEqual(before.Room, room), "rejected bindings must not change the room");

            Assert.Throws<EditException>(() => new SceneDocument(Scene()).Execute(new SetObjectNode("chair", "chair_main")));
        }

        [Spec("E-SC-04", "environment commands and document bookkeeping")]
        public void EnvironmentAndBookkeeping()
        {
            var scene = Scene();
            scene.Environment = null;
            var doc = new SceneDocument(scene);
            int changed = 0;
            doc.Changed += () => changed++;

            doc.Execute(new SetEnvironment(new SceneEnvironment
            {
                AmbientColor = "#101820", AmbientIntensity = 0.2f, Exposure = 2f
            }));
            Assert.NotNull(scene.Environment);
            Assert.Equal(2f, scene.Environment.Exposure);
            Assert.True(doc.IsDirty);
            doc.MarkSaved();
            Assert.False(doc.IsDirty);

            doc.Undo();
            Assert.Null(scene.Environment);
            Assert.True(doc.IsDirty);
            doc.Redo();
            Assert.Equal(2f, scene.Environment.Exposure);
            Assert.False(doc.IsDirty);
            Assert.Equal(3, changed, "Changed fires once per execute/undo/redo");

            var beforeEnvironment = doc.Snapshot();
            Assert.Throws<EditException>(() => doc.Execute(new SetEnvironment(new SceneEnvironment
            {
                Fog = new SceneFog { Color = "#000000", Density = 2f }
            })));
            Assert.True(SceneCanonicalizer.AreEqual(beforeEnvironment, doc.Scene));
            Assert.False(doc.CanRedo);
            Assert.False(doc.IsDirty);
            AssertRejected(new SceneDocument(Scene()), new SetEnvironment(null));

            var bad = new SceneDocument(Scene());
            bad.Changed += () => changed++;
            int before = changed;
            AssertRejected(bad, new SetTransform("chair_main", new[] { 0f, 0f, 0f }, new[] { 0f, 0f, 0f }, new[] { -1f, 1f, 1f }));
            AssertRejected(bad, new SetMaterialOverride("chair_main", new List<MaterialOverrideDef>
            {
                new MaterialOverrideDef { Node = "Fabric", Metallic = 2f }
            }));
            AssertRejected(bad, new RemoveLight("nowhere"));
            Assert.Equal(before, changed);
        }

        [Spec("E-SC-05", "cross-document commands are atomic and share one undo stack")]
        public void ProjectCommands()
        {
            var room = new RoomDefinition { Schema = SceneSchemas.RoomV2, Id = "project" };
            var scene = Scene();
            var doc = new ProjectDocument(room, scene, new[] { "assets/lamp.glb" });

            var obj = new ObjectDef { Id = "lamp_obj", Type = "lamp", Node = "lamp_inst" };
            var instance = Instance("lamp_inst", "assets/lamp.glb");
            doc.Execute(new AddObjectWithInstance(obj, instance));
            Assert.Equal(1, room.Objects.Count);
            Assert.Equal(4, scene.Instances.Count);
            Assert.Equal("lamp_inst", room.Objects[0].Node);

            doc.Undo();
            Assert.Equal(0, room.Objects.Count);
            Assert.Equal(3, scene.Instances.Count);
            doc.Redo();
            Assert.Equal(1, room.Objects.Count);
            Assert.Equal(4, scene.Instances.Count);

            var duplicateInstance = new ProjectDocument(new RoomDefinition { Schema = SceneSchemas.RoomV2, Id = "p" }, Scene());
            var before = duplicateInstance.Snapshot();
            int changed = 0;
            duplicateInstance.Changed += () => changed++;
            Assert.Throws<EditException>(() => duplicateInstance.Execute(new AddObjectWithInstance(
                new ObjectDef { Id = "new_obj", Node = "chair_main" },
                Instance("chair_main", "assets/chair.glb"))));
            Assert.True(RoomCanonicalizer.AreEqual(before.Room, duplicateInstance.Room));
            Assert.True(SceneCanonicalizer.AreEqual(before.Scene, duplicateInstance.Scene));
            Assert.False(duplicateInstance.CanUndo);
            Assert.Equal(0, changed);

            var duplicateObject = new ProjectDocument(new RoomDefinition { Schema = SceneSchemas.RoomV2, Id = "p" }, Scene());
            duplicateObject.Execute(new AddObjectWithInstance(
                new ObjectDef { Id = "same", Node = "first" },
                Instance("first", "assets/chair.glb")));
            var afterFirst = duplicateObject.Snapshot();
            Assert.Throws<EditException>(() => duplicateObject.Execute(new AddObjectWithInstance(
                new ObjectDef { Id = "same", Node = "second" },
                Instance("second", "assets/desk.glb"))));
            Assert.True(RoomCanonicalizer.AreEqual(afterFirst.Room, duplicateObject.Room));
            Assert.True(SceneCanonicalizer.AreEqual(afterFirst.Scene, duplicateObject.Scene));
            Assert.Equal(1, duplicateObject.Snapshot().Room.Objects.Count);

            var mixed = new ProjectDocument(new RoomDefinition { Schema = SceneSchemas.RoomV2, Id = "p" }, Scene());
            mixed.Execute(new AddZone(new ZoneDef { Id = "z1" }));
            mixed.Execute(new AddInstance(Instance("extra", "assets/extra.glb")));
            Assert.Equal(1, mixed.Room.Zones.Count);
            Assert.Equal(4, mixed.Scene.Instances.Count);
            mixed.Undo();
            Assert.Equal(1, mixed.Room.Zones.Count);
            Assert.Equal(3, mixed.Scene.Instances.Count);
            mixed.Undo();
            Assert.Equal(0, mixed.Room.Zones.Count);

            var validation = new ProjectDocument(
                new RoomDefinition
                {
                    Schema = SceneSchemas.RoomV2,
                    Id = "p",
                    Objects = new List<ObjectDef> { new ObjectDef { Id = "ghost", Node = "missing" } }
                },
                Scene());
            Assert.True(validation.Validate().HasErrors, "a dangling object.node must block export");
            AssertHas(validation.Validate().SceneIssues, SceneIssueCodes.MissingSceneInstance, "ghost");
        }
    }
}
