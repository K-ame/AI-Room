using System;
using System.Collections.Generic;
using AIRoom.Core;

namespace AIRoom.Editing
{
    /// <summary>Thrown when a command's preconditions are not met. The document is left unchanged.</summary>
    public class EditException : Exception
    {
        /// <summary>A short machine-readable reason, for example "duplicate_id", "referenced", "unknown_target", "unsupported_schema".</summary>
        public string Reason { get; }

        public EditException(string reason, string message) : base(message)
        {
            Reason = reason;
        }
    }

    /// <summary>
    /// One reversible edit. Apply must throw <see cref="EditException"/> before modifying anything when its
    /// preconditions are not met. Revert must restore exactly the state before Apply, including list positions.
    /// </summary>
    public interface IEditCommand
    {
        string Name { get; }
        void Apply(RoomDefinition room);
        void Revert(RoomDefinition room);
    }

    /// <summary>
    /// The only way an editing UI may modify a room. Normative behavior: docs/spec/editor-model.md section 1.
    /// Executable specification: tests/AIRoom.Tests (E-* tests).
    /// </summary>
    public sealed class RoomDocument
    {
        private readonly RoomDefinition _room;
        private readonly List<IEditCommand> _undo = new List<IEditCommand>();
        private readonly List<IEditCommand> _redo = new List<IEditCommand>();

        /// <summary>Number of applied commands at the saved point; -1 once that point is no longer reachable.</summary>
        private int _savedIndex;

        /// <summary>Takes ownership of the room; the caller must not modify it directly afterwards.</summary>
        public RoomDocument(RoomDefinition room)
        {
            _room = room ?? throw new ArgumentNullException(nameof(room));
        }

        /// <summary>The live model. Read it; change it only through <see cref="Execute"/>.</summary>
        public RoomDefinition Room => _room;

        public bool IsDirty => _undo.Count != _savedIndex;
        public bool CanUndo => _undo.Count > 0;
        public bool CanRedo => _redo.Count > 0;

        /// <summary>Raised exactly once after every Execute, Undo and Redo.</summary>
        public event Action Changed;

        public void Execute(IEditCommand command)
        {
            if (command == null) throw new ArgumentNullException(nameof(command));

            command.Apply(_room);

            if (_redo.Count > 0)
            {
                // Branching away from the redo path can make the saved point unreachable.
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
            command.Revert(_room);
            _undo.RemoveAt(_undo.Count - 1);
            _redo.Add(command);
            Changed?.Invoke();
        }

        public void Redo()
        {
            if (_redo.Count == 0) return;

            var command = _redo[_redo.Count - 1];
            command.Apply(_room);
            _redo.RemoveAt(_redo.Count - 1);
            _undo.Add(command);
            Changed?.Invoke();
        }

        /// <summary>Marks the current state as the saved state (undoing back to it makes the document clean again).</summary>
        public void MarkSaved()
        {
            _savedIndex = _undo.Count;
        }

        /// <summary>Same result as <see cref="RoomValidator.Validate"/> on the current room.</summary>
        public List<string> Validate()
        {
            return RoomValidator.Validate(_room);
        }

        /// <summary>Deep copy of the current room.</summary>
        public RoomDefinition Snapshot()
        {
            return RoomCloner.Room(_room);
        }
    }
}
