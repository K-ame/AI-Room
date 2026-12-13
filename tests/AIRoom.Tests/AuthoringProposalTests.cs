using System;
using System.Linq;
using AIRoom.Editing;
using AIRoom.Editing.Authoring;
using AIRoom.Editing.Commands;

namespace AIRoom.Tests
{
    public sealed class AuthoringProposalTests
    {
        private static ProjectDocument Open() => new ProjectDocument(StudioTests.Room(), StudioTests.Scene());

        private static AuthoringPlan Plan() => new AuthoringPlan
        {
            Schema = AuthoringPlan.SchemaId,
            Operations =
            {
                new AuthoringOperation { Op = "set_visible", Id = "desk_main", Visible = false },
                new AuthoringOperation { Op = "set_initial_state", ObjectId = "cup_01", Key = "fill", Value = "empty" }
            }
        };

        private static bool Shown(ProjectDocument doc, string id = "desk_main") =>
            doc.Scene.Instances.Single(x => x.Id == id).Visible;
        private static string Fill(ProjectDocument doc) =>
            doc.Room.Objects.Single(x => x.Id == "cup_01").State["fill"];

        [Spec("E-LIVE-01", "a preview includes unsaved edits and is isolated from the plan, preview reader and document")]
        public void Isolation()
        {
            var doc = Open();
            doc.Execute(new SetVisible("mouse_01", false));
            var plan = Plan();
            var proposal = new AuthoringProposal(doc, plan);
            Assert.True(proposal.Result.Ok, proposal.Result.Message);
            Assert.False(proposal.Result.Scene.Instances.Single(x => x.Id == "mouse_01").Visible);
            Assert.True(Shown(doc));
            Assert.Equal("half", Fill(doc));
            proposal.Result.Room.Objects.Clear();
            plan.Operations[0].Visible = true;
            Assert.True(proposal.Apply());
            Assert.False(Shown(doc));
            Assert.False(Shown(doc, "mouse_01"));
            Assert.Equal("empty", Fill(doc));
            Assert.False(proposal.Apply());
        }

        [Spec("E-LIVE-02", "one undo restores both documents, including identities held by earlier commands")]
        public void SingleUndo()
        {
            var doc = Open();
            var room = doc.Room;
            var scene = doc.Scene;
            var before = scene.Instances.Single(x => x.Id == "mouse_01");
            doc.Execute(new SetVisible("mouse_01", false));
            doc.MarkSaved();
            var proposal = new AuthoringProposal(doc, Plan());
            int calls = 0;
            doc.Changed += () => calls++;
            Assert.True(proposal.Apply());
            Assert.Equal(1, calls);
            Assert.True(doc.IsDirty);
            Assert.True(ReferenceEquals(room, doc.Room) && ReferenceEquals(scene, doc.Scene));
            doc.Execute(new SetInitialState("cup_01", "fill", "full"));
            doc.Undo();
            doc.Undo();
            Assert.False(doc.IsDirty);
            Assert.True(Shown(doc));
            Assert.Equal("half", Fill(doc));
            Assert.True(ReferenceEquals(before, doc.Scene.Instances.Single(x => x.Id == "mouse_01")));
            doc.Undo();
            Assert.True(Shown(doc, "mouse_01"));
            doc.Redo();
            doc.Redo();
            Assert.Equal("empty", Fill(doc));
            Assert.False(Shown(doc));
            doc.Redo();
            Assert.Equal("full", Fill(doc));
        }

        [Spec("E-LIVE-03", "invalid, stale, discarded and asset-invalidated previews never change live history")]
        public void Rejection()
        {
            var doc = Open();
            var bad = Plan();
            bad.Operations.Last().ObjectId = "missing";
            var failed = new AuthoringProposal(doc, bad);
            Assert.False(failed.Result.Ok);
            Assert.False(failed.Apply());
            Assert.False(doc.CanUndo);
            var stale = new AuthoringProposal(doc, Plan());
            doc.Execute(new SetVisible("mouse_01", false));
            doc.Undo();
            Assert.False(stale.Apply());
            Assert.True(doc.CanRedo);
            var assets = new AuthoringProposal(doc, Plan());
            doc.UpdateAssets(new[] { "assets/studio_kit.gltf" });
            Assert.False(assets.Apply());
            var rejected = new AuthoringProposal(doc, Plan());
            rejected.Discard();
            Assert.False(rejected.Apply());
            Assert.True(Shown(doc));
            Assert.True(doc.CanRedo);
            Assert.False(doc.IsDirty);
        }
    }
}
