using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using AIRoom.Core;
using AIRoom.Editing;
using AIRoom.Editing.Commands;
using AIRoom.Host;

namespace AIRoom.Tests
{
    /// <summary>Executable form of docs/spec/editor-model.md section 1-5 (E-*).</summary>
    public sealed class EditingTests
    {
        // ---------------------------------------------------------------- helpers

        private static RoomDocument Doc()
        {
            return new RoomDocument(Fx.Room());
        }

        private static string N(RoomDefinition room)
        {
            return JsonSerializer.Serialize(room, AirJson.Indented);
        }

        private static ObjectDef Obj(RoomDefinition room, string id)
        {
            return room.Objects.First(o => o.Id == id);
        }

        private static AnchorDef Anchor(RoomDefinition room, string objectId, string anchorId)
        {
            return Obj(room, objectId).Anchors.First(a => a.Id == anchorId);
        }

        private static ObjectDef Cup(RoomDefinition room)
        {
            return Obj(room, "cup_01");
        }

        private static RoomDocument DocWithStart(string anchor, string zone = null)
        {
            var room = Fx.Room();
            room.Start = new StartDef { Anchor = anchor, Zone = zone };
            return new RoomDocument(room);
        }

        private static void AssertRejected(IEditCommand command)
        {
            AssertRejected(Doc(), command);
        }

        private static void AssertRejected(RoomDocument doc, IEditCommand command)
        {
            var before = doc.Snapshot();
            Assert.Throws<EditException>(() => doc.Execute(command));
            Assert.True(RoomCanonicalizer.AreEqual(before, doc.Room), command.Name + " changed the room while failing");
            Assert.False(doc.CanUndo, command.Name + " entered the undo stack");
            Assert.False(doc.IsDirty, command.Name + " dirtied the document");
        }

        // ---------------------------------------------------------------- E-DOC

        [Spec("E-DOC-01", "execute / undo / redo round-trips the room exactly")]
        public void DocRoundTrip()
        {
            var doc = Doc();
            var initial = doc.Snapshot();

            doc.Execute(new AddZone(new ZoneDef { Id = "spare", Label = "备用", Light = "warm" }));
            doc.Execute(new AddObject(new ObjectDef { Id = "lamp_01", Type = "lamp", Label = "灯", Zone = "spare", Node = "Props/Lamp" }));
            doc.Execute(new MoveAnchor("desk_chair", "seat", new float[] { 0.6f, 0.5f, 1.0f }));

            var edited = doc.Snapshot();
            Assert.False(RoomCanonicalizer.AreEqual(initial, edited), "the three commands should have changed the room");

            while (doc.CanUndo) doc.Undo();
            Assert.True(RoomCanonicalizer.AreEqual(initial, doc.Room), "undoing everything must restore the initial room");

            while (doc.CanRedo) doc.Redo();
            Assert.True(RoomCanonicalizer.AreEqual(edited, doc.Room), "redoing everything must restore the edited room");

            Assert.Equal(0, doc.Validate().Count);
        }

        [Spec("E-DOC-02", "a failed command leaves the document untouched")]
        public void FailedCommandIsAtomic()
        {
            var doc = Doc();
            var before = doc.Snapshot();
            int changed = 0;
            doc.Changed += () => changed++;

            Assert.Throws<EditException>(() => doc.Execute(new AddObject(new ObjectDef { Id = "desk_chair" })));
            Assert.Throws<EditException>(() => doc.Execute(new AddObject(new ObjectDef { Id = "x_01", Zone = "nowhere" })));

            Assert.False(doc.CanUndo);
            Assert.False(doc.IsDirty);
            Assert.Equal(0, changed);
            Assert.True(RoomCanonicalizer.AreEqual(before, doc.Room));
        }

        [Spec("E-DOC-03", "dirty tracking returns to clean at the saved point")]
        public void DirtyTracking()
        {
            var doc = Doc();
            int changed = 0;
            doc.Changed += () => changed++;

            Assert.False(doc.IsDirty);
            doc.Execute(new AddZone(new ZoneDef { Id = "z1" }));
            Assert.True(doc.IsDirty);

            doc.MarkSaved();
            Assert.False(doc.IsDirty);

            doc.Execute(new AddZone(new ZoneDef { Id = "z2" }));
            Assert.True(doc.IsDirty);

            doc.Undo();
            Assert.False(doc.IsDirty, "undoing back to the saved point must be clean");

            doc.Undo();
            Assert.True(doc.IsDirty);

            doc.Redo();
            Assert.False(doc.IsDirty);

            doc.Redo();
            Assert.True(doc.IsDirty);

            Assert.Equal(6, changed, "Changed must fire exactly once per execute, undo and redo");
        }

        [Spec("E-DOC-04", "the document may hold an invalid intermediate state")]
        public void InvalidIntermediateStateAllowed()
        {
            var doc = Doc();
            doc.Execute(new AddObject(new ObjectDef
            {
                Id = "lamp_01",
                Type = "lamp",
                Label = "灯",
                Anchors = new List<AnchorDef> { new AnchorDef { Id = "stand", Pose = "stand", Pos = new float[] { 0, 0, 0 } } }
            }));
            Assert.True(doc.Validate().Count > 0, "an object with anchors and no zone must be reported");

            doc.Execute(new SetObjectZone("lamp_01", "desk_area"));
            Assert.Equal(0, doc.Validate().Count);
        }

        [Spec("E-DOC-05", "Snapshot is independent of the document")]
        public void SnapshotIsIndependent()
        {
            var doc = Doc();
            var snapshot = doc.Snapshot();
            int zones = snapshot.Zones.Count;

            doc.Execute(new AddZone(new ZoneDef { Id = "z1" }));
            Assert.Equal(zones, snapshot.Zones.Count, "editing the document must not change the snapshot");

            snapshot.Zones[0].Label = "changed";
            Assert.Equal("工作台", doc.Room.Zones[0].Label, "changing the snapshot must not change the document");
        }

        [Spec("E-DOC-06", "a new command after undo clears the redo stack")]
        public void ExecuteClearsRedo()
        {
            var doc = Doc();
            doc.Execute(new AddZone(new ZoneDef { Id = "a" }));
            doc.Undo();
            Assert.True(doc.CanRedo);

            doc.Execute(new AddZone(new ZoneDef { Id = "b" }));
            Assert.False(doc.CanRedo);
        }

        [Spec("E-DOC-07", "UpdateAssets refreshes command inputs without touching documents or undo history")]
        public void AssetRefresh()
        {
            var room = new RoomDefinition { Schema = SceneSchemas.RoomV2, Id = "assets" };
            var scene = new SceneDefinition { Schema = SceneSchemas.Scene };
            var doc = new ProjectDocument(room, scene, new[] { "assets/old.glb" });
            int changed = 0;
            doc.Changed += () => changed++;

            var instance = new SceneInstance
            {
                Id = "new_inst",
                Asset = "assets/new.glb",
                Pos = new[] { 0f, 0f, 0f },
                RotEulerDeg = new[] { 0f, 0f, 0f },
                Scale = new[] { 1f, 1f, 1f }
            };
            Assert.Throws<EditException>(() => doc.Execute(new AddInstance(instance)));

            doc.UpdateAssets(new[] { "assets/old.glb", "assets/new.glb" });
            Assert.Equal(1, changed, "UpdateAssets raises Changed");
            Assert.False(doc.IsDirty, "refreshing assets must not dirty the documents");
            Assert.False(doc.CanUndo, "refreshing assets is not an undoable edit");

            doc.Execute(new AddInstance(instance));
            Assert.Equal(1, scene.Instances.Count);
            doc.UpdateAssets(new[] { "assets/new.glb" });
            Assert.True(doc.CanUndo, "refreshing assets must keep history");
            doc.Undo();
            Assert.Equal(0, scene.Instances.Count);
        }

        [Spec("E-DOC-08", "UndoLimit trims the oldest commands and keeps dirty tracking honest")]
        public void UndoLimitTrimsHistory()
        {
            var room = new RoomDefinition { Schema = SceneSchemas.RoomV2, Id = "history" };
            var scene = new SceneDefinition { Schema = SceneSchemas.Scene };
            var doc = new ProjectDocument(room, scene) { UndoLimit = 2 };

            doc.Execute(new AddZone(new ZoneDef { Id = "z1" }));
            doc.Execute(new AddZone(new ZoneDef { Id = "z2" }));
            doc.MarkSaved();
            Assert.False(doc.IsDirty);

            doc.Execute(new AddZone(new ZoneDef { Id = "z3" }));
            Assert.True(doc.IsDirty, "a command past the limit drops the saved point");

            doc.Undo();
            doc.Undo();
            Assert.False(doc.CanUndo, "only the newest commands stay on the stack");
            Assert.Equal(1, room.Zones.Count, "z1 was trimmed away and cannot be undone");
            Assert.True(doc.IsDirty, "the saved state included the trimmed command, so it is unreachable");

            doc.MarkSaved();
            Assert.False(doc.IsDirty);

            Assert.Throws<EditException>(() => doc.Execute(new AddZone(new ZoneDef { Id = "z1" })));
            Assert.Equal(1, room.Zones.Count, "z1 is still in the document even though it left the history");

            doc.UndoLimit = 0;
            doc.Execute(new AddZone(new ZoneDef { Id = "z2" }));
            doc.Execute(new AddZone(new ZoneDef { Id = "z3" }));
            doc.Execute(new AddZone(new ZoneDef { Id = "z4" }));
            doc.Undo();
            doc.Undo();
            Assert.True(doc.CanUndo, "a limit below 1 disables trimming");
        }

        // ---------------------------------------------------------------- E-CMD

        [Spec("E-CMD-01", "AddZone / RemoveZone preconditions and exact revert")]
        public void ZoneCommands()
        {
            var doc = Doc();
            Assert.Throws<EditException>(() => doc.Execute(new AddZone(new ZoneDef { Id = "desk_area" })));
            Assert.Throws<EditException>(() => doc.Execute(new RemoveZone("desk_area")));

            var startOnly = Fx.Room();
            startOnly.Start = new StartDef { Anchor = "desk_chair/seat", Zone = "spare" };
            startOnly.Zones.Add(new ZoneDef { Id = "spare" });
            var doc2 = new RoomDocument(startOnly);
            Assert.Throws<EditException>(() => doc2.Execute(new RemoveZone("spare")));

            var room = Fx.Room();
            room.Zones.Insert(1, new ZoneDef { Id = "spare", Label = "备用" });
            var doc3 = new RoomDocument(room);
            var before = doc3.Snapshot();
            doc3.Execute(new RemoveZone("spare"));
            Assert.Equal(before.Zones.Count - 1, doc3.Room.Zones.Count);
            doc3.Undo();
            Assert.True(RoomCanonicalizer.AreEqual(before, doc3.Room), "undo must restore the zone at its original position");
            Assert.Equal("spare", doc3.Room.Zones[1].Id);
        }

        [Spec("E-CMD-02", "AddObject / RemoveObject preconditions and exact revert")]
        public void ObjectCommands()
        {
            var doc = Doc();
            Assert.Throws<EditException>(() => doc.Execute(new AddObject(new ObjectDef { Id = "desk_chair" })));
            Assert.Throws<EditException>(() => doc.Execute(new AddObject(new ObjectDef { Id = "x_01", Zone = "nowhere" })));

            Assert.Throws<EditException>(() => doc.Execute(new RemoveObject("desk_chair")));

            var doc2 = DocWithStart("bookshelf_01/front");
            Assert.Throws<EditException>(() => doc2.Execute(new RemoveObject("bookshelf_01")));

            Assert.Throws<EditException>(() => doc.Execute(new RemoveObject("window_01")));

            var facingRoom = Fx.Room();
            facingRoom.PrimaryCamera().ApproachAnchor.Facing = new FacingDef { Object = "cup_01" };
            var doc3 = new RoomDocument(facingRoom);
            Assert.Throws<EditException>(() => doc3.Execute(new RemoveObject("cup_01")));

            var doc4 = Doc();
            var before = doc4.Snapshot();
            doc4.Execute(new RemoveObject("keyboard_01"));
            Assert.Equal(before.Objects.Count - 1, doc4.Room.Objects.Count);
            doc4.Undo();
            Assert.True(RoomCanonicalizer.AreEqual(before, doc4.Room), "undo must restore the object at its original position");
            Assert.Equal("keyboard_01", doc4.Room.Objects[before.Objects.Count - 1].Id);
        }

        [Spec("E-CMD-03", "renaming an object rewrites every reference")]
        public void RenameObject()
        {
            var doc = Doc();
            var before = doc.Snapshot();
            doc.Execute(new RenameId(IdKind.Object, "desk_chair", "work_chair"));

            Assert.Equal("work_chair", Obj(doc.Room, "work_chair").Id);
            Assert.Equal("work_chair/seat", doc.Room.Start.Anchor);
            Assert.Equal("work_chair/seat", Obj(doc.Room, "desk_pc").Affordances[0].Anchor);
            Assert.Equal("work_chair/seat", Cup(doc.Room).Affordances[0].Anchor);
            Assert.Equal(0, doc.Validate().Count);

            doc.Undo();
            Assert.True(RoomCanonicalizer.AreEqual(before, doc.Room), "undo must restore the old id and every reference");

            Assert.Throws<EditException>(() => doc.Execute(new RenameId(IdKind.Object, "desk_chair", "sofa_01")));
            Assert.Throws<EditException>(() => doc.Execute(new RenameId(IdKind.Object, "desk_chair", "")));
            Assert.Throws<EditException>(() => doc.Execute(new RenameId(IdKind.Object, "nobody", "someone")));
        }

        [Spec("E-CMD-04", "renaming a zone rewrites every reference")]
        public void RenameZone()
        {
            var doc = Doc();
            doc.Execute(new SetStart(new StartDef { Anchor = "desk_chair/seat", Zone = "desk_area" }));
            var before = doc.Snapshot();

            doc.Execute(new RenameId(IdKind.Zone, "desk_area", "work_area"));
            Assert.True(doc.Room.Zones.Any(z => z.Id == "work_area"));
            foreach (var id in new[] { "desk_chair", "desk_pc", "cup_01" })
                Assert.Equal("work_area", Obj(doc.Room, id).Zone, id + " must follow the zone rename");
            Assert.Equal("work_area", doc.Room.Start.Zone);
            Assert.Equal(0, doc.Validate().Count);

            doc.Undo();
            Assert.True(RoomCanonicalizer.AreEqual(before, doc.Room));

            Assert.Throws<EditException>(() => doc.Execute(new RenameId(IdKind.Zone, "desk_area", "sofa_area")));
            Assert.Throws<EditException>(() => doc.Execute(new RenameId(IdKind.Zone, "desk_area", "")));
            Assert.Throws<EditException>(() => doc.Execute(new RenameId(IdKind.Zone, "nowhere", "somewhere")));
        }

        [Spec("E-CMD-05", "a rename rewrites facing references")]
        public void RenameRewritesFacing()
        {
            var doc = Doc();
            doc.Room.PrimaryCamera().ApproachAnchor.Facing = new FacingDef { Object = "desk_pc" };
            doc.Execute(new RenameId(IdKind.Object, "desk_pc", "work_pc"));
            Assert.Equal("work_pc", Anchor(doc.Room, "desk_chair", "seat").Facing.Object);
            Assert.Equal("work_pc", doc.Room.PrimaryCamera().ApproachAnchor.Facing.Object);

            doc.Undo();
            doc.Execute(new RenameId(IdKind.Object, "window_01", "window_main"));
            Assert.Equal("window_main", Anchor(doc.Room, "sofa_01", "seat").Facing.Object);

            doc.Undo();
            doc.Execute(new RenameId(IdKind.Object, "bookshelf_01", "shelf_main"));
            Assert.Equal("shelf_main", Anchor(doc.Room, "shelf_main", "front").Facing.Object);
        }

        [Spec("E-CMD-06", "SetObjectZone preconditions and exact revert")]
        public void SetObjectZoneCommand()
        {
            var doc = Doc();
            Assert.Throws<EditException>(() => doc.Execute(new SetObjectZone("desk_pc", "void")));
            Assert.Throws<EditException>(() => doc.Execute(new SetObjectZone("nobody", "desk_area")));

            var before = doc.Snapshot();
            doc.Execute(new SetObjectZone("desk_pc", "sofa_area"));
            Assert.Equal("sofa_area", Obj(doc.Room, "desk_pc").Zone);
            doc.Undo();
            Assert.True(RoomCanonicalizer.AreEqual(before, doc.Room));
        }

        [Spec("E-CMD-07", "anchor commands: uniqueness, references, 3-element positions, pose and exclusive facing")]
        public void AnchorCommands()
        {
            var doc = Doc();
            Assert.Throws<EditException>(() => doc.Execute(new AddAnchor("desk_chair", new AnchorDef { Id = "seat", Pose = "sit" })));
            Assert.Throws<EditException>(() => doc.Execute(new RemoveAnchor("desk_chair", "seat")));

            var doc2 = DocWithStart("bookshelf_01/front");
            Assert.Throws<EditException>(() => doc2.Execute(new RemoveAnchor("bookshelf_01", "front")));

            Assert.Throws<EditException>(() => doc.Execute(new MoveAnchor("desk_chair", "nobody", new float[] { 0, 0, 0 })));
            Assert.Throws<EditException>(() => doc.Execute(new MoveAnchor("desk_chair", "seat", new float[] { 0, 0 })));

            var before = doc.Snapshot();
            doc.Execute(new MoveAnchor("desk_chair", "seat", new float[] { 0.7f, 0.5f, 1.1f }));
            Assert.Near(0.7, Anchor(doc.Room, "desk_chair", "seat").Pos[0], 0.0001);
            doc.Undo();
            Assert.True(RoomCanonicalizer.AreEqual(before, doc.Room));

            doc.Execute(new AddAnchor("desk_chair", new AnchorDef { Id = "extra", Pose = "lean", Pos = new float[] { 1, 0, 1 } }));
            Assert.True(Obj(doc.Room, "desk_chair").Anchors.Any(a => a.Id == "extra"));
            doc.Execute(new RemoveAnchor("desk_chair", "extra"));
            Assert.False(Obj(doc.Room, "desk_chair").Anchors.Any(a => a.Id == "extra"));
            doc.Undo();
            Assert.True(Obj(doc.Room, "desk_chair").Anchors.Any(a => a.Id == "extra"));

            // SetAnchor replaces pose, position and facing in one undoable step.
            Assert.Throws<EditException>(() => doc.Execute(new SetAnchor("desk_chair",
                new AnchorDef { Id = "nobody", Pose = "sit" })));
            Assert.Throws<EditException>(() => doc.Execute(new SetAnchor("desk_chair",
                new AnchorDef { Id = "seat", Pose = "dance" })));
            Assert.Throws<EditException>(() => doc.Execute(new SetAnchor("desk_chair",
                new AnchorDef { Id = "seat", Pose = "sit", Pos = new float[] { 0, 0 } })));
            Assert.Throws<EditException>(() => doc.Execute(new SetAnchor("desk_chair",
                new AnchorDef { Id = "seat", Pose = "sit", Facing = new FacingDef { Object = "desk_pc", Yaw = 90 } })));
            Assert.Throws<EditException>(() => doc.Execute(new SetAnchor("desk_chair",
                new AnchorDef { Id = "seat", Pose = "sit", Facing = new FacingDef { Object = "nobody" } })));
            Assert.Throws<EditException>(() => doc.Execute(new SetAnchor("desk_chair",
                new AnchorDef { Id = "seat", Pose = "sit", Facing = new FacingDef { Yaw = 360 } })));

            int originalIndex = Obj(doc.Room, "desk_chair").Anchors.FindIndex(a => a.Id == "seat");
            var anchorBefore = doc.Snapshot();
            doc.Execute(new SetAnchor("desk_chair", new AnchorDef
            {
                Id = "seat",
                Pose = "lean",
                Pos = new float[] { 0.2f, 0.3f, 0.4f },
                Facing = new FacingDef { Yaw = 90 }
            }));
            var seat = Anchor(doc.Room, "desk_chair", "seat");
            Assert.Equal("lean", seat.Pose);
            Assert.Near(0.2, seat.Pos[0], 0.0001);
            Assert.Near(90.0, seat.Facing.Yaw.Value, 0.0001);
            Assert.Null(seat.Facing.Object);
            Assert.Equal(originalIndex, Obj(doc.Room, "desk_chair").Anchors.FindIndex(a => a.Id == "seat"));
            doc.Undo();
            Assert.True(RoomCanonicalizer.AreEqual(anchorBefore, doc.Room));

            // Facing an object is the other legal shape and survives a round trip.
            doc.Execute(new SetAnchor("desk_chair", new AnchorDef
            {
                Id = "seat",
                Pose = "sit",
                Pos = new float[] { 0.2f, 0.3f, 0.4f },
                Facing = new FacingDef { Object = "desk_pc" }
            }));
            Assert.Equal("desk_pc", Anchor(doc.Room, "desk_chair", "seat").Facing.Object);
            Assert.Null(Anchor(doc.Room, "desk_chair", "seat").Facing.Yaw);
        }

        [Spec("E-CMD-08", "affordance commands: anchors, sets, replace in place")]
        public void AffordanceCommands()
        {
            var doc = Doc();
            Assert.Throws<EditException>(() => doc.Execute(new SetAffordance("desk_chair", new AffordanceDef { Verb = "sit", Anchor = "nope" })));
            Assert.Throws<EditException>(() => doc.Execute(new SetAffordance("desk_pc", new AffordanceDef { Verb = "use", Anchor = "desk_chair/nope" })));
            Assert.Throws<EditException>(() => doc.Execute(new SetAffordance("desk_pc", new AffordanceDef { Verb = "use", Anchor = "nobody/seat" })));
            Assert.Throws<EditException>(() => doc.Execute(new SetAffordance("cup_01", new AffordanceDef
            {
                Verb = "drink", Anchor = "desk_chair/seat",
                Sets = new Dictionary<string, string> { { "size", "big" } }
            })));
            Assert.Throws<EditException>(() => doc.Execute(new SetAffordance("cup_01", new AffordanceDef
            {
                Verb = "drink", Anchor = "desk_chair/seat",
                Sets = new Dictionary<string, string> { { "fill", "emptyx" } }
            })));

            var before = doc.Snapshot();
            doc.Execute(new SetAffordance("sofa_01", new AffordanceDef { Verb = "sit", Anchor = "lie" }));
            var sofa = Obj(doc.Room, "sofa_01");
            Assert.Equal(2, sofa.Affordances.Count);
            Assert.Equal("sit", sofa.Affordances[0].Verb, "replacing a verb must keep its position");
            Assert.Equal("lie", sofa.Affordances[0].Anchor);
            Assert.Equal("lie", sofa.Affordances[1].Verb);
            doc.Undo();
            Assert.True(RoomCanonicalizer.AreEqual(before, doc.Room));

            Assert.Throws<EditException>(() => doc.Execute(new RemoveAffordance("sofa_01", "fly")));
            doc.Execute(new RemoveAffordance("sofa_01", "sit"));
            Assert.Equal(1, Obj(doc.Room, "sofa_01").Affordances.Count);
            doc.Undo();
            Assert.Equal(2, Obj(doc.Room, "sofa_01").Affordances.Count);
            Assert.Equal("sit", Obj(doc.Room, "sofa_01").Affordances[0].Verb);
        }

        [Spec("E-CMD-09", "state commands keep values in use")]
        public void StateCommands()
        {
            var doc = Doc();
            Assert.Throws<EditException>(() => doc.Execute(new SetStateDefinition("cup_01", "fill", new List<string> { "half", "full" })));
            Assert.Throws<EditException>(() => doc.Execute(new SetStateDefinition("cup_01", "fill", new List<string> { "empty", "full" })));

            var before = doc.Snapshot();
            doc.Execute(new SetStateDefinition("cup_01", "fill", new List<string> { "empty", "half", "full", "quarter" }));
            Assert.True(Cup(doc.Room).States["fill"].Contains("quarter"));
            doc.Undo();
            Assert.True(RoomCanonicalizer.AreEqual(before, doc.Room));

            Assert.Throws<EditException>(() => doc.Execute(new SetInitialState("cup_01", "fill", "fullx")));
            Assert.Throws<EditException>(() => doc.Execute(new SetInitialState("cup_01", "nokey", "half")));

            var beforeInitial = doc.Snapshot();
            doc.Execute(new SetInitialState("cup_01", "fill", "full"));
            Assert.Equal("full", Cup(doc.Room).State["fill"]);
            doc.Undo();
            Assert.True(RoomCanonicalizer.AreEqual(beforeInitial, doc.Room));
        }

        [Spec("E-CMD-10", "camera and start commands")]
        public void CameraAndStartCommands()
        {
            var doc = Doc();
            Assert.Throws<EditException>(() => doc.Execute(new SetCamera(new CameraDef { Id = "cam2" })));
            Assert.Throws<EditException>(() => doc.Execute(new SetCamera(new CameraDef
            {
                Id = "cam2",
                Node = "Cams/Two",
                ApproachAnchor = new ApproachAnchorDef { Pos = new float[] { 1, 2 } }
            })));
            Assert.Throws<EditException>(() => doc.Execute(new SetCamera(new CameraDef
            {
                Id = "cam2",
                Node = "Cams/Two",
                FovDeg = 121
            })));
            Assert.Throws<EditException>(() => doc.Execute(new SetCamera(new CameraDef
            {
                Id = "cam2",
                Node = "Cams/Two",
                ApproachAnchor = new ApproachAnchorDef
                {
                    Pos = new float[] { 1, 0, 2 },
                    Facing = new FacingDef { Object = "sofa_01", Yaw = 90 }
                }
            })));
            Assert.Throws<EditException>(() => doc.Execute(new SetCamera(new CameraDef { Id = "sofa_01", Node = "Cams/Clash" })));
            Assert.Throws<EditException>(() => doc.Execute(new RenameId(IdKind.Object, "desk_pc", "cam_main")));
            Assert.Throws<EditException>(() => doc.Execute(new RenameId(IdKind.Zone, "desk_area", "cam_main")));

            var before = doc.Snapshot();
            doc.Execute(new SetCamera(new CameraDef
            {
                Id = "cam2",
                Node = "Cams/Two",
                Primary = true,
                ApproachAnchor = new ApproachAnchorDef
                {
                    Pos = new float[] { 1, 0, 2 },
                    Facing = new FacingDef { Object = "sofa_01" }
                }
            }));
            Assert.Equal("cam2", doc.Room.PrimaryCamera().Id);
            Assert.True(doc.Room.Cameras[0].Primary != true, "setting a new primary must clear the old one");
            doc.Undo();
            Assert.True(RoomCanonicalizer.AreEqual(before, doc.Room));

            doc.Execute(new RemoveCamera());
            Assert.Equal(1, doc.Room.Cameras.Count);
            Assert.Equal("cam_desk", doc.Room.PrimaryCamera().Id);
            doc.Undo();
            Assert.Equal("cam_main", doc.Room.PrimaryCamera().Id);

            doc.Execute(new RemoveCamera("cam_desk"));
            Assert.Equal(1, doc.Room.Cameras.Count);
            Assert.Equal("cam_main", doc.Room.PrimaryCamera().Id);
            doc.Undo();
            Assert.True(RoomCanonicalizer.AreEqual(before, doc.Room));

            Assert.Throws<EditException>(() => doc.Execute(new SetStart(new StartDef { Anchor = "nobody/seat" })));
            Assert.Throws<EditException>(() => doc.Execute(new SetStart(new StartDef { Anchor = "desk_chair/nope" })));
            Assert.Throws<EditException>(() => doc.Execute(new SetStart(new StartDef { Anchor = "desk_chair/seat", Zone = "void" })));

            var beforeStart = doc.Snapshot();
            doc.Execute(new SetStart(new StartDef { Anchor = "sofa_01/lie", Zone = "sofa_area", Posture = "sit" }));
            Assert.Equal("sofa_01/lie", doc.Room.Start.Anchor);
            doc.Undo();
            Assert.True(RoomCanonicalizer.AreEqual(beforeStart, doc.Room));
        }

        [Spec("E-CMD-11", "every command is atomic when rejected")]
        public void CommandsAreAtomic()
        {
            AssertRejected(new AddZone(new ZoneDef { Id = "desk_area" }));
            AssertRejected(new RemoveZone("desk_area"));
            AssertRejected(new AddObject(new ObjectDef { Id = "desk_chair" }));
            AssertRejected(new AddObject(new ObjectDef { Id = "x_01", Zone = "void" }));
            AssertRejected(new RemoveObject("desk_chair"));
            AssertRejected(new RenameId(IdKind.Object, "nobody", "x"));
            AssertRejected(new RenameId(IdKind.Zone, "desk_area", "sofa_area"));
            AssertRejected(new SetObjectZone("desk_pc", "void"));
            AssertRejected(new AddAnchor("desk_chair", new AnchorDef { Id = "seat" }));
            AssertRejected(new RemoveAnchor("desk_chair", "seat"));
            AssertRejected(new MoveAnchor("desk_chair", "seat", new float[] { 1, 2 }));
            AssertRejected(new SetAffordance("desk_chair", new AffordanceDef { Verb = "sit", Anchor = "nope" }));
            AssertRejected(new RemoveAffordance("desk_chair", "fly"));
            AssertRejected(new SetStateDefinition("cup_01", "fill", new List<string> { "half", "full" }));
            AssertRejected(new SetInitialState("cup_01", "fill", "fullx"));
            AssertRejected(new SetCamera(new CameraDef { Id = "x" }));
            AssertRejected(new SetStart(new StartDef { Anchor = "nobody/seat" }));

            var room = Fx.Room();
            room.Cameras = null;
            var doc = new RoomDocument(room);
            var before = doc.Snapshot();
            Assert.Throws<EditException>(() => doc.Execute(new RemoveCamera()));
            Assert.True(RoomCanonicalizer.AreEqual(before, doc.Room));
        }

        // ---------------------------------------------------------------- E-CAN

        private static void AddExtraEntries(RoomDefinition room)
        {
            var cup = Cup(room);
            cup.States["level"] = new List<string> { "low", "high" };
            cup.State["level"] = "low";
            cup.StateVisuals["level"] = new Dictionary<string, string> { { "low", "Low" }, { "high", "High" } };
            cup.Affordances[0].Sets["level"] = "low";
        }

        private static void ReorderDictionaries(RoomDefinition room)
        {
            foreach (var o in room.Objects)
            {
                if (o.States != null) o.States = o.States.Reverse().ToDictionary(kv => kv.Key, kv => kv.Value);
                if (o.State != null) o.State = o.State.Reverse().ToDictionary(kv => kv.Key, kv => kv.Value);
                if (o.StateVisuals != null)
                    o.StateVisuals = o.StateVisuals.Reverse().ToDictionary(
                        kv => kv.Key,
                        kv => kv.Value.Reverse().ToDictionary(x => x.Key, x => x.Value));
                foreach (var a in o.Affordances ?? new List<AffordanceDef>())
                    if (a.Sets != null) a.Sets = a.Sets.Reverse().ToDictionary(kv => kv.Key, kv => kv.Value);
            }
        }

        private static IEnumerable<Action<RoomDefinition>> Mutations()
        {
            yield return r => r.Schema = "airoom.room/9.9";
            yield return r => r.Id = "other";
            yield return r => r.Name = "other";
            yield return r => r.Start = null;
            yield return r => r.Start.Anchor = "sofa_01/lie";
            yield return r => r.Start.Zone = "sofa_area";
            yield return r => r.Start.Posture = "stand";
            yield return r => r.Zones = null;
            yield return r => r.Zones.Add(new ZoneDef { Id = "extra" });
            yield return r => r.Zones.RemoveAt(0);
            yield return r => { var t = r.Zones[0]; r.Zones[0] = r.Zones[1]; r.Zones[1] = t; };
            yield return r => r.Zones[0].Id = "x";
            yield return r => r.Zones[0].Label = "x";
            yield return r => r.Zones[0].Purposes = null;
            yield return r => r.Zones[0].Purposes.Add("sleep");
            yield return r => r.Zones[0].Light = "x";
            yield return r => r.Objects = null;
            yield return r => r.Objects.Add(new ObjectDef { Id = "extra" });
            yield return r => r.Objects.RemoveAt(0);
            yield return r => { var t = r.Objects[0]; r.Objects[0] = r.Objects[1]; r.Objects[1] = t; };
            yield return r => r.Objects[0].Id = "x";
            yield return r => r.Objects[0].Type = "x";
            yield return r => r.Objects[0].Label = "x";
            yield return r => r.Objects[0].Node = "x";
            yield return r => r.Objects[0].Zone = "sofa_area";
            yield return r => r.Objects[0].Inferred = false;
            yield return r => r.Objects[0].Confirmed = false;
            yield return r => r.Objects[0].Anchors = null;
            yield return r => r.Objects[0].Anchors.Add(new AnchorDef { Id = "x", Pose = "sit" });
            yield return r => r.Objects[0].Anchors.RemoveAt(0);
            yield return r => r.Objects[0].Anchors[0].Id = "x";
            yield return r => r.Objects[0].Anchors[0].Pose = "lie";
            yield return r => r.Objects[0].Anchors[0].Pos = null;
            yield return r => r.Objects[0].Anchors[0].Pos[0] += 1;
            yield return r => r.Objects[0].Anchors[0].Facing = new FacingDef { Object = "sofa_01" };
            yield return r => r.Objects[0].Anchors[0].Facing = new FacingDef { Yaw = 90 };
            yield return r => r.Objects[0].Affordances = null;
            yield return r => r.Objects[0].Affordances.Add(new AffordanceDef { Verb = "x", Anchor = "seat" });
            yield return r => r.Objects[0].Affordances.RemoveAt(0);
            yield return r => r.Objects[0].Affordances[0].Verb = "x";
            yield return r => r.Objects[0].Affordances[0].Anchor = "other/seat";
            yield return r => r.Objects[0].Affordances[0].DefaultDurationMin = 3;
            yield return r => Cup(r).States = null;
            yield return r => Cup(r).States["fill"].Add("overflow");
            yield return r => Cup(r).States["fill"] = new List<string> { "empty", "full" };
            yield return r => Cup(r).States.Remove("level");
            yield return r => Cup(r).State = null;
            yield return r => Cup(r).State["fill"] = "full";
            yield return r => Cup(r).State.Remove("level");
            yield return r => Cup(r).StateVisuals = null;
            yield return r => Cup(r).StateVisuals["fill"]["empty"] = "X";
            yield return r => Cup(r).StateVisuals.Remove("level");
            yield return r => Cup(r).StateVisuals["fill"].Remove("half");
            yield return r => Cup(r).Affordances[0].Sets = null;
            yield return r => Cup(r).Affordances[0].Sets["fill"] = "full";
            yield return r => Cup(r).Affordances[0].Sets.Remove("level");
            yield return r => r.Cameras = null;
            yield return r => r.Cameras.Add(new CameraDef { Id = "cam_extra", Node = "x" });
            yield return r => { var t = r.Cameras[0]; r.Cameras[0] = r.Cameras[1]; r.Cameras[1] = t; };
            yield return r => r.Cameras[0].Id = "x";
            yield return r => r.Cameras[0].Label = "x";
            yield return r => r.Cameras[0].Node = "x";
            yield return r => r.Cameras[0].Pos[0] += 1;
            yield return r => r.Cameras[0].LookAt = null;
            yield return r => r.Cameras[0].FovDeg = 75;
            yield return r => r.Cameras[0].Primary = false;
            yield return r => r.Cameras[0].ApproachAnchor = null;
            yield return r => r.Cameras[0].ApproachAnchor.Pos = null;
            yield return r => r.Cameras[0].ApproachAnchor.Pos[0] += 1;
            yield return r => r.Cameras[0].ApproachAnchor.Facing = new FacingDef { Object = "sofa_01" };
        }

        [Spec("E-CAN-01", "canonical form is stable and equality is field-exact")]
        public void CanonicalEquality()
        {
            var a = Fx.Room();
            var b = Fx.Room();
            AddExtraEntries(a);
            AddExtraEntries(b);
            ReorderDictionaries(b);

            var ca = RoomCanonicalizer.Normalize(a);
            var cb = RoomCanonicalizer.Normalize(b);
            Assert.Equal(N(ca), N(cb), "dictionary insertion order must not change the serialized form");

            var aJson = N(a);
            var copy = RoomCanonicalizer.Normalize(a);
            Assert.Equal(aJson, N(a), "Normalize must not modify its input");
            copy.Id = "changed";
            copy.Zones[0].Label = "changed";
            copy.Objects[0].Anchors[0].Pos[0] = 99;
            Assert.Equal(aJson, N(a), "Normalize must return a deep copy");

            var reordered = Fx.Room();
            var first = reordered.Zones[0];
            var second = reordered.Zones[1];
            reordered.Zones[0] = second;
            reordered.Zones[1] = first;
            var normalized = RoomCanonicalizer.Normalize(reordered);
            Assert.Equal(second.Id, normalized.Zones[0].Id, "list order must be preserved");
            Assert.Equal(first.Id, normalized.Zones[1].Id, "list order must be preserved");

            Assert.True(RoomCanonicalizer.AreEqual(a, b));
            foreach (var mutation in Mutations())
            {
                var mutated = Fx.Room();
                AddExtraEntries(mutated);
                mutation(mutated);
                Assert.False(RoomCanonicalizer.AreEqual(a, mutated), "AreEqual missed a field change");
            }

            var nullZones = Fx.Room();
            nullZones.Zones = null;
            var emptyZones = Fx.Room();
            emptyZones.Zones = new List<ZoneDef>();
            Assert.False(RoomCanonicalizer.AreEqual(nullZones, emptyZones), "null and empty must differ");
        }

        [Spec("E-CAN-02", "the same content serializes to identical bytes")]
        public void StableSerialization()
        {
            var room = Fx.Room();
            var once = N(room);
            var twice = N(room);
            Assert.Equal(once, twice);

            var round = JsonSerializer.Deserialize<RoomDefinition>(once, AirJson.Compact);
            Assert.Equal(once, N(round));
        }

        // ---------------------------------------------------------------- E-MIG

        [Spec("E-MIG-01", "v0.1 migrates to v0.2: camera becomes a primary camera and facing strings become objects")]
        public void Migration()
        {
            var migrator = new RoomMigrator();
            var v1 = """
            {
              "schema": "airoom.room/0.1",
              "id": "legacy_room",
              "zones": [ { "id": "desk_area" } ],
              "objects": [
                {
                  "id": "sofa_01",
                  "zone": "desk_area",
                  "anchors": [ { "id": "seat", "pose": "sit", "facing": "window_01" } ]
                },
                {
                  "id": "window_01",
                  "zone": "desk_area",
                  "anchors": [ { "id": "front", "pose": "stand", "facing": { "yaw": 90 } } ]
                }
              ],
              "camera": {
                "id": "cam_main",
                "node": "Cams/Main",
                "approach_anchor": { "pos": [2, 0, 1.6], "facing": "sofa_01" }
              },
              "x_extra": { "keep": true }
            }
            """;
            var v2 = """
            {
              "schema": "airoom.room/0.2",
              "id": "legacy_room",
              "zones": [ { "id": "desk_area" } ],
              "objects": [
                {
                  "id": "sofa_01",
                  "zone": "desk_area",
                  "anchors": [ { "id": "seat", "pose": "sit", "facing": { "object": "window_01" } } ]
                },
                {
                  "id": "window_01",
                  "zone": "desk_area",
                  "anchors": [ { "id": "front", "pose": "stand", "facing": { "yaw": 90 } } ]
                }
              ],
              "cameras": [
                {
                  "id": "cam_main",
                  "node": "Cams/Main",
                  "primary": true,
                  "approach_anchor": { "pos": [2, 0, 1.6], "facing": { "object": "sofa_01" } }
                }
              ]
            }
            """;

            var migrated = migrator.Migrate(v1);
            Assert.Contains(migrated, "\"schema\": \"" + RoomMigrator.CurrentSchema + "\"");
            Assert.NotContains(migrated, "\"camera\"");
            Assert.Contains(migrated, "\"primary\": true");
            Assert.Contains(migrated, "\"x_extra\"");

            var actual = JsonSerializer.Deserialize<RoomDefinition>(migrated, AirJson.Compact);
            Assert.Equal(1, actual.Cameras.Count);
            Assert.Equal("cam_main", actual.Cameras[0].Id);
            Assert.True(actual.Cameras[0].Primary == true);
            Assert.Equal("sofa_01", actual.Cameras[0].ApproachAnchor.Facing.Object);
            Assert.Null(actual.Cameras[0].ApproachAnchor.Facing.Yaw);
            Assert.Equal("window_01", actual.Objects[0].Anchors[0].Facing.Object);
            Assert.Null(actual.Objects[1].Anchors[0].Facing.Object);
            Assert.Equal(90.0, actual.Objects[1].Anchors[0].Facing.Yaw.Value);

            // Canonical comparison against the equivalent hand-written v0.2 document.
            var expected = JsonSerializer.Deserialize<RoomDefinition>(v2, AirJson.Compact);
            Assert.True(RoomCanonicalizer.AreEqual(expected, actual), "migration must preserve all fields");

            // Idempotent; a current document is returned byte for byte.
            Assert.Equal(migrated, migrator.Migrate(migrated));
            var current = Fx.ReadRepoFile("samples", "rooms", "studio_01.room.airoom.json");
            Assert.Equal(current, migrator.Migrate(current));

            // A v0.1 document that already uses cameras keeps its order and does not invent a primary.
            var multi = migrator.Migrate("""
            {
              "schema": "airoom.room/0.1",
              "id": "multi",
              "zones": [],
              "objects": [],
              "cameras": [
                { "id": "cam_a", "node": "Cams/A" },
                { "id": "cam_b", "node": "Cams/B", "approach_anchor": { "pos": [0, 0, 0], "facing": "shelf" } }
              ]
            }
            """);
            var multiRoom = JsonSerializer.Deserialize<RoomDefinition>(multi, AirJson.Compact);
            Assert.SequenceEqual(new[] { "cam_a", "cam_b" }, multiRoom.Cameras.Select(c => c.Id));
            Assert.Null(multiRoom.Cameras[0].Primary);
            Assert.Equal("shelf", multiRoom.Cameras[1].ApproachAnchor.Facing.Object);

            // A null legacy camera disappears instead of lingering as an unknown field.
            var nullCamera = migrator.Migrate("""
            {
              "schema": "airoom.room/0.1",
              "id": "empty",
              "zones": [],
              "objects": [],
              "camera": null
            }
            """);
            Assert.NotContains(nullCamera, "camera");
            Assert.Equal(0, JsonSerializer.Deserialize<RoomDefinition>(nullCamera, AirJson.Compact).Cameras.Count);

            foreach (var bad in new[]
            {
                "{}",
                "{\"schema\":\"bogus/1\"}",
                "{\"schema\":\"airoom.room/99.0\"}",
                "{\"schema\":null}",
                "{\"schema\":",
                "{\"schema\":\"airoom.room/0.1\",\"camera\":\"x\"}",
                "{\"schema\":\"airoom.room/0.1\",\"camera\":{},\"cameras\":[]}"
            })
            {
                var error = Assert.Throws<EditException>(() => migrator.Migrate(bad));
                Assert.Equal("unsupported_schema", error.Reason, "input: " + bad);
            }
        }

        // ---------------------------------------------------------------- E-INF

        private static SceneNodeInfo Node(string id, string name, float[] center, float[] size)
        {
            return new SceneNodeInfo { Id = id, Name = name, Path = "Props/" + id, Center = center, Size = size };
        }

        private static InferenceSuggestion Find(List<InferenceSuggestion> suggestions, string id)
        {
            return suggestions.FirstOrDefault(s => s.ObjectId == id);
        }

        private static void AssertPos(float[] expected, float[] actual, string message)
        {
            Assert.NotNull(actual, message);
            Assert.Equal(3, actual.Length, message);
            for (int i = 0; i < 3; i++) Assert.Near(expected[i], actual[i], 0.001, message + " component " + i);
        }

        [Spec("E-INF-01", "rule-based inference: anchors and verbs from names and bounds")]
        public void InferenceBasics()
        {
            var nodes = new List<SceneNodeInfo>
            {
                Node("sofa", "Sofa", new float[] { 2, 0.4f, 3 }, new float[] { 2, 0.8f, 0.9f }),
                Node("chair", "Chair", new float[] { 0.5f, 0.45f, 0.9f }, new float[] { 0.5f, 0.9f, 0.5f }),
                Node("shelf", "Bookshelf", new float[] { 3.5f, 1, 0.3f }, new float[] { 1.2f, 2, 0.4f }),
                Node("window", "Window", new float[] { 2, 1.5f, 0 }, new float[] { 1.5f, 1.2f, 0.1f }),
                Node("rug", "Rug", new float[] { 1, 0.01f, 1 }, new float[] { 1, 0.02f, 1 })
            };

            var result = new RuleBasedInferenceProvider().Infer(nodes);

            var sofa = Find(result, "sofa");
            Assert.NotNull(sofa);
            Assert.Equal("sofa", sofa.Type);
            Assert.Equal("Sofa", sofa.Label);
            AssertPos(new[] { 2f, 0.5f, 3f }, sofa.Anchors.First(a => a.Id == "seat").Pos, "sofa seat");
            AssertPos(new[] { 2f, 0.5f, 3.4f }, sofa.Anchors.First(a => a.Id == "lie").Pos, "sofa lie");
            Assert.SequenceEqual(new[] { "sit", "lie" }, sofa.Affordances.Select(a => a.Verb));

            var chair = Find(result, "chair");
            Assert.NotNull(chair);
            Assert.Equal("chair", chair.Type);
            AssertPos(new[] { 0.5f, 0.5f, 0.9f }, chair.Anchors.First(a => a.Id == "seat").Pos, "chair seat");

            var shelf = Find(result, "shelf");
            Assert.NotNull(shelf);
            Assert.Equal("bookshelf", shelf.Type);
            AssertPos(new[] { 3.5f, 0f, 1.1f }, shelf.Anchors.First(a => a.Id == "front").Pos, "shelf front");
            Assert.SequenceEqual(new[] { "read" }, shelf.Affordances.Select(a => a.Verb));

            var window = Find(result, "window");
            Assert.NotNull(window);
            Assert.Equal("window", window.Type);
            AssertPos(new[] { 2f, 0f, 0.65f }, window.Anchors.First(a => a.Id == "front").Pos, "window front");
            Assert.SequenceEqual(new[] { "look_out" }, window.Affordances.Select(a => a.Verb));

            Assert.Null(Find(result, "rug"), "an unknown node should get no suggestion");

            foreach (var s in result)
            {
                Assert.True(s.Confidence > 0 && s.Confidence <= 1, "confidence must be in (0,1]");
                Assert.False(string.IsNullOrWhiteSpace(s.Reason), "every suggestion needs a reason");
            }
        }

        [Spec("E-INF-02", "desk and cup use the nearest chair")]
        public void InferenceNearestChair()
        {
            var nodes = new List<SceneNodeInfo>
            {
                Node("chair_a", "Chair A", new float[] { 0, 0.45f, 0 }, new float[] { 0.5f, 0.9f, 0.5f }),
                Node("chair_b", "Chair B", new float[] { 2, 0.45f, 0 }, new float[] { 0.5f, 0.9f, 0.5f }),
                Node("desk", "Desk", new float[] { 0.4f, 0.7f, 0 }, new float[] { 1.2f, 0.1f, 0.6f }),
                Node("cup", "Cup", new float[] { 1.6f, 0.7f, 0 }, new float[] { 0.1f, 0.1f, 0.1f })
            };

            var result = new RuleBasedInferenceProvider().Infer(nodes);
            Assert.Equal("chair_a/seat", Find(result, "desk").Affordances.Single(a => a.Verb == "use").Anchor);
            Assert.Equal("chair_b/seat", Find(result, "cup").Affordances.Single(a => a.Verb == "drink").Anchor);

            var tie = new List<SceneNodeInfo>
            {
                Node("b_chair", "Chair B", new float[] { 0, 0.45f, 0 }, new float[] { 0.5f, 0.9f, 0.5f }),
                Node("a_chair", "Chair A", new float[] { 2, 0.45f, 0 }, new float[] { 0.5f, 0.9f, 0.5f }),
                Node("desk", "Desk", new float[] { 1, 0.7f, 0 }, new float[] { 1.2f, 0.1f, 0.6f })
            };
            var tieResult = new RuleBasedInferenceProvider().Infer(tie);
            Assert.Equal("a_chair/seat", Find(tieResult, "desk").Affordances.Single(a => a.Verb == "use").Anchor, "ties break on the smallest node id");

            var alone = new List<SceneNodeInfo>
            {
                Node("desk", "Desk", new float[] { 0.4f, 0.7f, 0 }, new float[] { 1.2f, 0.1f, 0.6f }),
                Node("cup", "Cup", new float[] { 1.6f, 0.7f, 0 }, new float[] { 0.1f, 0.1f, 0.1f })
            };
            var aloneResult = new RuleBasedInferenceProvider().Infer(alone);
            Assert.Equal(0, Find(aloneResult, "desk").Affordances.Count, "no chair means no use affordance");
            Assert.Equal(0, Find(aloneResult, "cup").Affordances.Count, "no chair means no drink affordance");
        }

        [Spec("E-INF-03", "keywords are case-insensitive and accept Chinese names")]
        public void InferenceKeywords()
        {
            var nodes = new List<SceneNodeInfo>
            {
                Node("n1", "ARMCHAIR", new float[] { 0, 0.4f, 0 }, new float[] { 1, 0.8f, 1 }),
                Node("n2", "SOFA", new float[] { 0, 0.4f, 0 }, new float[] { 1, 0.8f, 1 }),
                Node("n3", "床", new float[] { 0, 0.4f, 0 }, new float[] { 2, 0.8f, 1 }),
                Node("n4", "书桌", new float[] { 0, 0.4f, 0 }, new float[] { 1, 0.8f, 1 }),
                Node("n5", "书架", new float[] { 0, 1, 0 }, new float[] { 1, 2, 0.3f }),
                Node("n6", "窗", new float[] { 0, 1, 0 }, new float[] { 1, 1, 0.1f }),
                Node("n7", "电子琴", new float[] { 0, 0.5f, 0 }, new float[] { 1, 1, 0.4f }),
                Node("n8", "杯子", new float[] { 0, 0.7f, 0 }, new float[] { 0.1f, 0.1f, 0.1f })
            };

            var result = new RuleBasedInferenceProvider().Infer(nodes);

            Assert.Equal("chair", Find(result, "n1").Type);
            Assert.Equal("sofa", Find(result, "n2").Type);
            Assert.Equal("bed", Find(result, "n3").Type);
            Assert.Equal("desk", Find(result, "n4").Type);
            Assert.Equal("bookshelf", Find(result, "n5").Type);
            Assert.Equal("window", Find(result, "n6").Type);
            Assert.Equal("keyboard_instrument", Find(result, "n7").Type);
            Assert.Equal("cup", Find(result, "n8").Type);
        }

        [Spec("E-INF-04", "inference is deterministic, pure and safe on malformed nodes")]
        public void InferenceRobust()
        {
            var provider = new RuleBasedInferenceProvider();
            Assert.Equal(0, provider.Infer(new List<SceneNodeInfo>()).Count);
            Assert.Equal(0, provider.Infer(null).Count);

            var nodes = new List<SceneNodeInfo>
            {
                new SceneNodeInfo { Id = "a", Name = null },
                new SceneNodeInfo { Id = "b", Name = "Chair" },
                new SceneNodeInfo { Id = "c", Name = "Bed", Center = new float[] { 0, 0, 0 }, Size = new float[] { 0, 0, 0 } },
                new SceneNodeInfo { Id = "d", Name = "Sofa", Center = new float[] { 0, -1, 0 }, Size = new float[] { -1, -2, -1 } },
                new SceneNodeInfo { Id = "e", Name = "Cup", Center = new float[] { 0 }, Size = null }
            };
            var before = JsonSerializer.Serialize(nodes, AirJson.Compact);

            var first = provider.Infer(nodes);
            var second = provider.Infer(nodes);

            Assert.Equal(before, JsonSerializer.Serialize(nodes, AirJson.Compact), "inference must not modify its input");
            Assert.Equal(JsonSerializer.Serialize(first, AirJson.Compact), JsonSerializer.Serialize(second, AirJson.Compact), "inference must be deterministic");
        }
    }
}
