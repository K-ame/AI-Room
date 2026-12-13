using System;
using System.Linq;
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
    }
}
