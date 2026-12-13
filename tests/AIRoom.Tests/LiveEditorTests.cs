using System;
using System.Linq;
using System.Collections.Generic;
using AIRoom.Packaging;
using System.Text.Json.Nodes;
using AIRoom.Editing;
using AIRoom.Editing.Commands;
using AIRoom.Workbench;

namespace AIRoom.Tests
{
    public sealed class LiveEditorTests
    {
        private static ProjectDocument Open() => new ProjectDocument(StudioTests.Room(), StudioTests.Scene());

        private static JsonObject Apply(string revision, bool dry = false) => new JsonObject
        {
            ["action"] = "apply",
            ["revision"] = revision,
            ["dry_run"] = dry,
            ["plan"] = JsonNode.Parse("""
                {"schema":"airoom.edit-plan/0.1","operations":[
                    {"op":"set_visible","id":"cup_01","visible":false},
                    {"op":"set_initial_state","object_id":"cup_01","key":"fill","value":"empty"}
                ]}
                """)
        };

        [Spec("E-LIVE-06", "an external editor reads unsaved changes and applies a batch directly to live history")]
        public void Autonomous()
        {
            var doc = Open();
            doc.Execute(new SetVisible("desk_main", false));
            var editor = new LiveEditor(doc, () => "inst:desk_main");
            var info = editor.Execute(new JsonObject { ["action"] = "inspect" });
            Assert.True((bool)info["ok"]);
            Assert.True((bool)info["dirty"]);
            Assert.Equal("inst:desk_main", (string)info["selection"]);
            Assert.False((bool)info["result"]["scene"]["instances"].AsArray().Single(
                x => (string)x["id"] == "desk_main")["visible"]);
            string revision = (string)info["revision"];
            var preview = editor.Execute(Apply(revision, true));
            Assert.True((bool)preview["ok"]);
            Assert.Equal(revision, (string)preview["revision"]);
            Assert.True(doc.Scene.Instances.Single(x => x.Id == "cup_01").Visible);
            var applied = editor.Execute(Apply(revision));
            Assert.True((bool)applied["ok"]);
            Assert.False(doc.Scene.Instances.Single(x => x.Id == "cup_01").Visible);
            Assert.Equal("empty", doc.Room.Objects.Single(x => x.Id == "cup_01").State["fill"]);
            Assert.Equal("stale_revision", (string)editor.Execute(Apply(revision))["error"]);
            var undo = editor.Execute(new JsonObject { ["action"] = "undo", ["revision"] = (string)applied["revision"] });
            Assert.True((bool)undo["ok"]);
            Assert.True(doc.Scene.Instances.Single(x => x.Id == "cup_01").Visible);
            Assert.Equal("half", doc.Room.Objects.Single(x => x.Id == "cup_01").State["fill"]);
            Assert.False(doc.Scene.Instances.Single(x => x.Id == "desk_main").Visible);
            var redo = editor.Execute(new JsonObject { ["action"] = "redo", ["revision"] = (string)undo["revision"] });
            Assert.True((bool)redo["ok"]);
            Assert.Equal("empty", doc.Room.Objects.Single(x => x.Id == "cup_01").State["fill"]);
        }

        [Spec("E-LIVE-07", "malformed plans, stale revisions, unknown actions and other windows cannot mutate a project")]
        public void Fences()
        {
            var doc = Open();
            int calls = 0;
            var live = new LiveEditor(doc, null, request => { calls++; return new { }; });
            string revision = live.Revision;
            Assert.False((bool)live.Execute(Apply(null))["ok"]);
            Assert.False((bool)live.Execute(Apply(new LiveEditor(doc).Revision))["ok"]);
            var extra = Apply(revision);
            extra["plan"]["operations"][0]["ignore_validation"] = true;
            Assert.False((bool)live.Execute(extra)["ok"]);
            var invalid = Apply(revision);
            invalid["plan"]["operations"][1]["object_id"] = "missing";
            var result = live.Execute(invalid);
            Assert.False((bool)result["ok"]);
            Assert.Equal("op_failed", (string)result["error"]);
            Assert.False(doc.CanUndo);
            Assert.False((bool)live.Execute(new JsonObject { ["action"] = "run", ["revision"] = revision })["ok"]);
            doc.Execute(new SetVisible("mouse_01", false));
            Assert.False((bool)live.Execute(new JsonObject { ["action"] = "save", ["revision"] = revision })["ok"]);
            Assert.Equal(0, calls);
        }

        [Spec("E-CAPTURE-01", "High-resolution images stay within a 4K buffer and keep the default aspect")]
        public void FrameBounds()
        {
            var live = new LiveEditor(Open(), surface: cmd => new { cmd.Width, cmd.Height });
            var defaults = live.Execute(new JsonObject { ["action"] = "capture" });
            Assert.Equal(960, (int)defaults["result"]["width"]);
            Assert.Equal(540, (int)defaults["result"]["height"]);
            var large = live.Execute(new JsonObject { ["action"] = "capture", ["width"] = 3840 });
            Assert.Equal(2160, (int)large["result"]["height"]);
            var portrait = live.Execute(new JsonObject { ["action"] = "capture", ["width"] = 1080, ["height"] = 1920 });
            Assert.Equal(1920, (int)portrait["result"]["height"]);
            Assert.False((bool)live.Execute(new JsonObject { ["action"] = "capture", ["width"] = 5000 })["ok"]);
            Assert.False((bool)live.Execute(new JsonObject { ["action"] = "capture", ["height"] = -2 })["ok"]);
            Assert.False((bool)live.Execute(new JsonObject { ["action"] = "inspect", ["height"] = 320 })["ok"]);
        }

        [Spec("E-AVATAR-05", "Avatar reads are safe without a revision and writes cannot race the human editor")]
        public void Avatars()
        {
            var doc = Open();
            int writes = 0;
            var avatars = new AvatarInventory("assets/a.vrm", new List<AvatarEntry>());
            var live = new LiveEditor(doc, surface: cmd =>
            {
                if (cmd.Action == "export")
                    throw new PackageBuildException("blocked", new[] { new PackageIssue { Code = PackageIssueCodes.CreditsMissing } });
                writes++;
                doc.UpdateAssets(new[] { "assets/a.vrm", "assets/b.vrm" });
                return avatars;
            }, avatars: () => avatars);
            foreach (var action in new[] { "validate", "inspect" })
            {
                var reply = live.Execute(new JsonObject { ["action"] = action });
                Assert.Equal("assets/a.vrm", (string)reply["result"]["avatars"]["active"]);
            }
            var list = live.Execute(new JsonObject { ["action"] = "avatar" });
            Assert.Equal("assets/a.vrm", (string)list["result"]["active"]);
            Assert.Equal(0, writes);

            foreach (var action in new[] { "avatar", "credits" })
            {
                var request = new JsonObject { ["action"] = action, ["asset"] = "assets/b.vrm" };
                Assert.Equal("stale_revision", (string)live.Execute(request)["error"]);
                request["revision"] = live.Revision;
                Assert.True((bool)live.Execute(request)["ok"]);
                Assert.Equal("stale_revision", (string)live.Execute(request)["error"]);
            }
            Assert.Equal(2, writes);
            Assert.False(doc.IsDirty);
            var failure = live.Execute(new JsonObject { ["action"] = "export", ["revision"] = live.Revision });
            Assert.Equal("export_blocked", (string)failure["error"]);
            Assert.Equal("credits_missing", (string)failure["result"]["issues"][0]["code"]);
        }

        [Spec("E-LIVE-08", "a rehearsal reports actual effects without consuming the editor's initial state")]
        public void Rehearse()
        {
            var doc = Open();
            var live = new LiveEditor(doc);
            var request = new JsonObject { ["action"] = "rehearse" };
            var result = live.Execute(request);
            Assert.True((bool)result["ok"]);
            Assert.Equal("empty", (string)result["result"]["after"]["fill"]);
            Assert.Equal("completed", (string)result["result"]["after"]["last_action"]["outcome"]);
            Assert.Equal("half", doc.Room.Objects.Single(x => x.Id == "cup_01").State["fill"]);
            Assert.False(doc.IsDirty);
            doc.Execute(new SetVisible("desk_main", false));
            var changed = live.Execute(request);
            Assert.Equal("unbound", (string)changed["result"]["before"]["drink_status"]);
            Assert.Equal(0, changed["result"]["after"]["targets"].AsArray().Count(t => (string)t["verb"] == "drink"));
        }
        [Spec("E-LIVE-11", "goal-only rehearsals run to completion and sampling never changes contact deadlines")]
        public void Timeline()
        {
            var editor = new LiveEditor(Open());
            foreach (var verb in new[] { "work", "rest" })
            {
                var reply = editor.Execute(new JsonObject { ["action"] = "rehearse", ["verb"] = verb });
                Assert.True((bool)reply["ok"]);
                var report = reply["result"];
                Assert.Null(report["after"]["goal"]);
                Assert.Equal(verb == "work" ? 60000 : 30000, (int)report["duration_ms"]);
                Assert.Equal(verb, (string)report["choice"]["verb"]);
            }
            var request = new JsonObject { ["action"] = "rehearse", ["verb"] = "drink", ["sample_ms"] = 137 };
            var result = editor.Execute(request);
            Assert.True((bool)result["ok"]);
            var frames = result["result"]["samples"].AsArray();
            Assert.Equal(4000, (int)frames.Last()["time_ms"]);
            Assert.Equal("desk", (string)frames.Last()["holder"]);
            Assert.Equal(3, frames.First()["arm"]["wrist"].AsArray().Count);
            Assert.Equal("half", (string)frames.Last(f => (int)f["time_ms"] < 1800)["fill"]);
            Assert.Equal("empty", (string)frames.Single(f => (int)f["time_ms"] == 1800)["fill"]);
            Assert.Equal(4, result["result"]["checkpoints"].AsArray().Count);
            Assert.False((bool)result["dirty"]);
            request["sample_ms"] = 1;
            Assert.Equal("invalid_argument", (string)editor.Execute(request)["error"]);
        }

        [Spec("E-LIVE-12", "an unavailable requested interaction returns measured alternatives with no write")]
        public void Rig()
        {
            var editor = new LiveEditor(Open());
            var blocked = editor.Execute(new JsonObject
            {
                ["action"] = "rehearse", ["verb"] = "drink", ["target"] = "cup_01",
                ["rig"] = new JsonObject { ["upper_arm_m"] = .18, ["forearm_m"] = .18 }
            });
            Assert.False((bool)blocked["ok"]);
            Assert.Equal("action_unavailable", (string)blocked["error"]);
            var candidates = blocked["result"]["before"]["targets"].AsArray();
            var prop = candidates.Single(t => (string)t["id"] == "cup_01");
            Assert.Equal("unreachable", (string)prop["status"]);
            Assert.Equal("too_far", (string)prop["reach"]["failure"]);
            Assert.Equal(3, prop["reach"]["suggested_world_delta"].AsArray().Count);
            var fresh = editor.Execute(new JsonObject { ["action"] = "rehearse", ["verb"] = "drink" });
            Assert.Equal((string)fresh["revision"], (string)blocked["revision"]);
            Assert.Equal("empty", (string)fresh["result"]["after"]["fill"]);
        }
        [Spec("E-LIVE-13", "operation discovery exposes nested fields, correct optional inputs and audio alternatives")]
        public void Discover()
        {
            var editor = new LiveEditor(Open());
            JsonNode Details(string op) => editor.Execute(new JsonObject { ["action"] = "catalog", ["op"] = op });
            var operations = editor.Execute(new JsonObject { ["action"] = "catalog" })["result"]["operations"].AsArray();
            foreach (var entry in operations)
            {
                var details = Details((string)entry["op"]);
                Assert.True((bool)details["ok"], details.ToJsonString());
                var shape = details["result"]["input_schema"];
                Assert.Equal((string)entry["op"], (string)shape["properties"]["op"]["const"]);
                foreach (var key in entry["required"].AsArray())
                    Assert.NotNull(shape["properties"][(string)key]);
            }
            var add = Details("add_object_with_instance")["result"]["input_schema"]["properties"];
            Assert.NotNull(add["object"]["properties"]["anchors"]["items"]["properties"]["facing"]);
            Assert.Equal(3, (int)add["instance"]["properties"]["rot_euler_deg"]["minItems"]);
            Assert.NotNull(Details("reparent")["result"]["input_schema"]["properties"]["parent_id"]);
            Assert.Equal(2, Details("add_audio")["result"]["input_schema"]["oneOf"].AsArray().Count);
            Assert.False((bool)Details("invented")["ok"]);
        }

        [Spec("E-LIVE-14", "external authors can change and clear a model role with ordinary undo")]
        public void InstanceRole()
        {
            var doc = Open();
            var editor = new LiveEditor(doc);
            string Role() => doc.Scene.Instances.Single(i => i.Id == "desk_main").Role;
            JsonObject SetRole(string role) => editor.Execute(new JsonObject
            {
                ["action"] = "apply", ["revision"] = editor.Revision,
                ["plan"] = new JsonObject
                {
                    ["schema"] = "airoom.edit-plan/0.1", ["operations"] = new JsonArray
                    {
                        new JsonObject { ["op"] = "set_instance_role", ["id"] = "desk_main", ["role"] = role }
                    }
                }
            });
            Assert.True((bool)SetRole("floor")["ok"]);
            Assert.Equal("floor", Role());
            Assert.False((bool)SetRole("made_up")["ok"]);
            Assert.Equal("floor", Role());
            Assert.True((bool)SetRole("")["ok"]);
            Assert.Null(Role());
            doc.Undo();
            Assert.Equal("floor", Role());
            doc.Undo();
            Assert.Null(Role());
        }
    }
}
