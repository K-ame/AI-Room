using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using AIRoom.Core;
using AIRoom.Host;

namespace AIRoom.Tests
{
    // Executable specification of ADR-0009: multiple cameras, the primary camera and the facing union.

    public sealed class CameraSelectionTests
    {
        [Spec("W-CAM-06", "the primary camera drives Observe and approach; without one the first camera is used (ADR-0009)")]
        public void PrimarySelection()
        {
            var (world, clock) = Fx.NewWorld();
            world.SetObserverPresent(true);
            Assert.Equal("cam_main", world.Observe().Camera.Id);

            Fx.Accept(world, S.Approach(4));
            clock.Advance(TimeSpan.FromSeconds(Fx.Walk(Fx.DeskSeat, Fx.CameraPoint) + 1));
            var o = world.Observe();
            Assert.Equal("approach_camera", o.Self.Activity.Verb);
            Assert.Equal("cam_main", o.Self.Activity.Object);

            // List order does not matter when one camera is marked primary.
            var reorderedRoom = Fx.Room();
            var main = reorderedRoom.Cameras.Single(c => c.Id == "cam_main");
            var desk = reorderedRoom.Cameras.Single(c => c.Id == "cam_desk");
            reorderedRoom.Cameras = new List<CameraDef> { desk, main };
            var (reordered, reorderedClock) = Fx.NewWorld(room: reorderedRoom);
            reordered.SetObserverPresent(true);
            Assert.Equal("cam_main", reordered.Observe().Camera.Id);
            Fx.Accept(reordered, S.Approach(4));
            reorderedClock.Advance(TimeSpan.FromSeconds(Fx.Walk(Fx.DeskSeat, Fx.CameraPoint) + 1));
            Assert.Equal("cam_main", reordered.Observe().Self.Activity.Object);

            // Without a primary flag the first camera is "the camera". cam_desk has no approach point.
            var noPrimaryRoom = Fx.Room();
            foreach (var camera in noPrimaryRoom.Cameras) camera.Primary = null;
            var deskFirst = noPrimaryRoom.Cameras.Single(c => c.Id == "cam_desk");
            var mainSecond = noPrimaryRoom.Cameras.Single(c => c.Id == "cam_main");
            noPrimaryRoom.Cameras = new List<CameraDef> { deskFirst, mainSecond };
            var (fallback, _) = Fx.NewWorld(room: noPrimaryRoom);
            fallback.SetObserverPresent(true);
            Assert.Equal("cam_desk", fallback.Observe().Camera.Id);
            Assert.Equal(Reasons.NoCamera, fallback.Plan(S.Req(false, S.Approach())).Rejected[0].Reason);
            Assert.Equal(Reasons.NoCamera, fallback.Plan(S.Req(false, S.GoTo("camera"))).Rejected[0].Reason);
            Assert.Equal(Reasons.UnknownTarget, fallback.Plan(S.Req(false, S.GoTo("cam_main"))).Rejected[0].Reason);
            Assert.True(fallback.Plan(S.Req(false, S.Look("camera", 3))).Accepted);

            // A primary without an approach point blocks camera targets even if another camera has one.
            noPrimaryRoom.Cameras[0].Primary = true;
            var (primaryWithoutAnchor, _) = Fx.NewWorld(room: noPrimaryRoom);
            primaryWithoutAnchor.SetObserverPresent(true);
            Assert.Equal("cam_desk", primaryWithoutAnchor.Observe().Camera.Id);
            Assert.Equal(Reasons.NoCamera, primaryWithoutAnchor.Plan(S.Req(false, S.Approach())).Rejected[0].Reason);
            Assert.Equal(Reasons.NoCamera, primaryWithoutAnchor.Plan(S.Req(false, S.GoTo("camera"))).Rejected[0].Reason);

            // At most one primary.
            var twoPrimaries = Fx.Room();
            foreach (var camera in twoPrimaries.Cameras) camera.Primary = true;
            Assert.Contains(string.Join("\n", RoomValidator.Validate(twoPrimaries)), "只能有一台 primary");
        }
    }

    public sealed class CameraInertnessTests
    {
        [Spec("W-CAM-07", "non-primary cameras do not change state, events, plans or wake hints (ADR-0009)")]
        public void NonPrimaryCamerasAreInert()
        {
            string Run(RoomDefinition room, out string plans)
            {
                var (world, clock) = Fx.NewWorld(room: room);
                world.SetObserverPresent(true);
                var results = new List<PlanResult>
                {
                    world.Plan(S.Req(false, S.Use("bookshelf_01", "read", 25))),
                    world.Plan(S.Req(false, S.Approach(4))),
                    world.Plan(S.Req(false, S.Look("camera", 3)))
                };
                plans = JsonSerializer.Serialize(results, AirJson.Compact);
                clock.AdvanceMinutes(30);
                var events = world.DrainEvents();
                return Fx.ObserveJson(world)
                    + "\n" + JsonSerializer.Serialize(world.ExportSnapshot(), AirJson.Compact)
                    + "\n" + JsonSerializer.Serialize(events, AirJson.Compact);
            }

            var baselineRoom = Fx.Room();
            baselineRoom.Cameras.RemoveAll(c => c.Id == "cam_desk");

            var extraRoom = Fx.Room();
            extraRoom.Cameras.Add(new CameraDef
            {
                Id = "cam_extra",
                Label = "侧视角",
                Pos = new float[] { -1, 1.6f, 2 },
                LookAt = new float[] { 1, 1, 1 },
                FovDeg = 70
            });

            var fullRoom = Fx.Room();
            for (int i = 0; i < 62; i++)
                fullRoom.Cameras.Add(new CameraDef { Id = "cam_extra_" + i, Node = "Cams/Extra" });
            Assert.Equal(64, fullRoom.Cameras.Count);
            Assert.Equal(0, RoomValidator.Validate(fullRoom).Count, string.Join("; ", RoomValidator.Validate(fullRoom)));

            string plansBaseline, plansExtra, plansFull;
            var baseline = Run(baselineRoom, out plansBaseline);
            var extra = Run(extraRoom, out plansExtra);
            var full = Run(fullRoom, out plansFull);

            Assert.Equal(baseline, extra, "adding a non-primary camera must not change the world");
            Assert.Equal(baseline, full, "camera count must not change the world");
            Assert.Equal(plansBaseline, plansExtra);
            Assert.Equal(plansBaseline, plansFull);
        }
    }

    public sealed class CameraSchemaContractTests
    {
        [Spec("C-10", "room.schema.json cameras/facing/approach_anchor/audio keys match the DTOs (C-02 extension, WP-13)")]
        public void SchemaMatchesDtos()
        {
            using (var doc = JsonDocument.Parse(Fx.ReadRepoFile("schemas", "room.schema.json")))
            {
                var root = doc.RootElement;
                AssertKeys(root.GetProperty("properties"), typeof(RoomDefinition));
                var defs = root.GetProperty("$defs");
                AssertKeys(defs.GetProperty("camera").GetProperty("properties"), typeof(CameraDef));
                AssertKeys(defs.GetProperty("facing").GetProperty("properties"), typeof(FacingDef));
                AssertKeys(defs.GetProperty("approach_anchor").GetProperty("properties"), typeof(ApproachAnchorDef));
                AssertKeys(defs.GetProperty("anchor").GetProperty("properties"), typeof(AnchorDef));
                AssertKeys(defs.GetProperty("audio").GetProperty("properties"), typeof(AudioDef));
                AssertKeys(defs.GetProperty("ambient_audio").GetProperty("properties"), typeof(AmbientAudioDef));
                AssertKeys(defs.GetProperty("effect_audio").GetProperty("properties"), typeof(EffectAudioDef));
                AssertKeys(defs.GetProperty("audio_on").GetProperty("properties"), typeof(AudioOnDef));

                Assert.Equal("#/$defs/camera", root.GetProperty("properties").GetProperty("cameras")
                    .GetProperty("items").GetProperty("$ref").GetString());
                Assert.Equal(64, root.GetProperty("properties").GetProperty("cameras").GetProperty("maxItems").GetInt32());
                Assert.Equal("#/$defs/approach_anchor", defs.GetProperty("camera")
                    .GetProperty("properties").GetProperty("approach_anchor").GetProperty("$ref").GetString());
                Assert.Equal("#/$defs/facing", defs.GetProperty("approach_anchor")
                    .GetProperty("properties").GetProperty("facing").GetProperty("$ref").GetString());
                Assert.Equal("#/$defs/facing", defs.GetProperty("anchor")
                    .GetProperty("properties").GetProperty("facing").GetProperty("$ref").GetString());
                Assert.Equal("#/$defs/audio", root.GetProperty("properties").GetProperty("audio")
                    .GetProperty("$ref").GetString());
                Assert.Equal("#/$defs/ambient_audio", defs.GetProperty("audio")
                    .GetProperty("properties").GetProperty("ambient").GetProperty("items").GetProperty("$ref").GetString());
                Assert.Equal(8, defs.GetProperty("audio").GetProperty("properties").GetProperty("ambient")
                    .GetProperty("maxItems").GetInt32());
                Assert.Equal(128, defs.GetProperty("audio").GetProperty("properties").GetProperty("effects")
                    .GetProperty("maxItems").GetInt32());
                Assert.Equal("#/$defs/audio_on", defs.GetProperty("effect_audio")
                    .GetProperty("properties").GetProperty("on").GetProperty("$ref").GetString());
            }
        }

        private static void AssertKeys(JsonElement properties, Type type)
        {
            var expected = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Select(p => JsonNamingPolicy.SnakeCaseLower.ConvertName(p.Name))
                .OrderBy(name => name, StringComparer.Ordinal);
            var actual = properties.EnumerateObject().Select(p => p.Name)
                .OrderBy(name => name, StringComparer.Ordinal);
            Assert.SequenceEqual(expected, actual, "schema keys for " + type.Name);
        }
    }
}
