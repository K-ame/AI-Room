using System;
using System.Collections.Generic;
using AIRoom.Core;
using AIRoom.Editing.Commands;

namespace AIRoom.Editing
{
    /// <summary>
    /// The only way an editing UI may modify scene data. Mirrors RoomDocument: one undo stack, saved-point dirty
    /// tracking, exactly one Changed per execute/undo/redo. Normative behavior: editor-model.md section 7.
    /// </summary>
    public sealed class SceneDocument
    {
        private readonly SceneDefinition _scene;
        private readonly RoomDefinition _room;
        private IReadOnlyCollection<string> _assets;
        private readonly List<ISceneCommand> _undo = new List<ISceneCommand>();
        private readonly List<ISceneCommand> _redo = new List<ISceneCommand>();

        /// <summary>Number of applied commands at the saved point; -1 once that point is no longer reachable.</summary>
        private int _savedIndex;

        /// <summary>Takes ownership of the scene; the caller must not modify it directly afterwards.</summary>
        public SceneDocument(SceneDefinition scene, RoomDefinition room = null, IReadOnlyCollection<string> availableAssets = null)
        {
            _scene = scene ?? throw new ArgumentNullException(nameof(scene));
            _room = room;
            _assets = availableAssets;
        }

        /// <summary>The live model. Read it; change it only through <see cref="Execute"/>.</summary>
        public SceneDefinition Scene => _scene;

        public bool IsDirty => _undo.Count != _savedIndex;
        public bool CanUndo => _undo.Count > 0;
        public bool CanRedo => _redo.Count > 0;

        /// <summary>Raised exactly once after every Execute, Undo and Redo.</summary>
        public event Action Changed;

        public void Execute(ISceneCommand command)
        {
            if (command == null) throw new ArgumentNullException(nameof(command));

            command.Apply(Context());

            if (_redo.Count > 0)
            {
                if (_savedIndex > _undo.Count) _savedIndex = -1;
                _redo.Clear();
            }

            _undo.Add(command);
            Changed?.Invoke();
        }

        public void Undo()
        {
            if (_undo.Count == 0) return;

            var command = _undo[_undo.Count - 1];
            command.Revert(Context());
            _undo.RemoveAt(_undo.Count - 1);
            _redo.Add(command);
            Changed?.Invoke();
        }

        public void Redo()
        {
            if (_redo.Count == 0) return;

            var command = _redo[_redo.Count - 1];
            command.Apply(Context());
            _redo.RemoveAt(_redo.Count - 1);
            _undo.Add(command);
            Changed?.Invoke();
        }

        public void MarkSaved()
        {
            _savedIndex = _undo.Count;
        }

        /// <summary>Replaces the asset list without touching the scene or the undo stack (see ProjectDocument).</summary>
        public void UpdateAssets(IReadOnlyCollection<string> availableAssets)
        {
            _assets = availableAssets;
            Changed?.Invoke();
        }

        /// <summary>Scene and cross-document problems; errors block export, warnings need confirmation.</summary>
        public List<SceneIssue> ValidateScene()
        {
            return SceneValidator.Validate(_scene, _room, _assets);
        }

        /// <summary>Deep copy of the current scene.</summary>
        public SceneDefinition Snapshot()
        {
            return SceneCloner.Scene(_scene);
        }

        private SceneContext Context()
        {
            return new SceneContext(_scene, _room, _assets);
        }
    }
}
