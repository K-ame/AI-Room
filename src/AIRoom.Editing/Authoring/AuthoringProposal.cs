using System;
using System.Collections.Generic;
using AIRoom.Core;

namespace AIRoom.Editing.Authoring
{
    public sealed class AuthoringProposal
    {
        private readonly ProjectDocument _document;
        private SwapContents _pending;
        public long BaseRevision { get; }
        public AuthoringResult Result { get; }
        public bool CanApply => _pending != null && _document.Revision == BaseRevision;

        public AuthoringProposal(ProjectDocument document, AuthoringPlan plan)
        {
            _document = document ?? throw new ArgumentNullException(nameof(document));
            BaseRevision = document.Revision;
            Result = AuthoringExecutor.Execute(document.Room, document.Scene, document.AvailableAssets, plan);
            // Keep an independent private copy. Neither the caller's mutable DTOs nor
            // a UI reading the preview can change what was validated for this revision.
            if (Result.Ok) _pending = new SwapContents(RoomCloner.Room(Result.Room), SceneCloner.Scene(Result.Scene));
        }

        public bool Apply()
        {
            if (!CanApply) return false;
            var command = _pending;
            _pending = null;
            _document.Execute(command);
            return true;
        }

        public void Discard() => _pending = null;

        // The project and existing undo entries retain references to their own objects.
        // Exchanging the child graphs preserves those identities on both undo and redo.
        private sealed class SwapContents : IProjectCommand
        {
            private readonly RoomDefinition _room;
            private readonly SceneDefinition _scene;
            public string Name => "Apply authoring plan";

            public SwapContents(RoomDefinition room, SceneDefinition scene)
            {
                _room = room;
                _scene = scene;
            }

            public void Apply(RoomDefinition room, SceneDefinition scene, IReadOnlyCollection<string> assets)
            {
                (room.Schema, _room.Schema) = (_room.Schema, room.Schema);
                (room.Id, _room.Id) = (_room.Id, room.Id);
                (room.Name, _room.Name) = (_room.Name, room.Name);
                (room.Start, _room.Start) = (_room.Start, room.Start);
                (room.Zones, _room.Zones) = (_room.Zones, room.Zones);
                (room.Objects, _room.Objects) = (_room.Objects, room.Objects);
                (room.Cameras, _room.Cameras) = (_room.Cameras, room.Cameras);
                (room.Performances, _room.Performances) = (_room.Performances, room.Performances);
                (room.Cues, _room.Cues) = (_room.Cues, room.Cues);
                (room.Audio, _room.Audio) = (_room.Audio, room.Audio);
                (scene.Schema, _scene.Schema) = (_scene.Schema, scene.Schema);
                (scene.Environment, _scene.Environment) = (_scene.Environment, scene.Environment);
                (scene.Look, _scene.Look) = (_scene.Look, scene.Look);
                (scene.Grade, _scene.Grade) = (_scene.Grade, scene.Grade);
                (scene.Instances, _scene.Instances) = (_scene.Instances, scene.Instances);
                (scene.Lights, _scene.Lights) = (_scene.Lights, scene.Lights);
            }

            public void Revert(RoomDefinition room, SceneDefinition scene, IReadOnlyCollection<string> assets)
                => Apply(room, scene, assets);
        }
    }
}
