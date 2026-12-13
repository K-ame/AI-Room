using System;
using System.Collections.Generic;
using AIRoom.Core;
using AIRoom.Editing.Commands;

namespace AIRoom.Editing
{
    /// <summary>
    /// A command that changes the room and the scene together. Preconditions must be checked before any mutation,
    /// so a rejected command leaves both documents untouched (editor-model.md section 7).
    /// </summary>
    public interface IProjectCommand
    {
        string Name { get; }
        void Apply(RoomDefinition room, SceneDefinition scene, IReadOnlyCollection<string> availableAssets);
        void Revert(RoomDefinition room, SceneDefinition scene, IReadOnlyCollection<string> availableAssets);
    }

    public sealed class ProjectSnapshot
    {
        public RoomDefinition Room { get; set; }
        public SceneDefinition Scene { get; set; }
    }

    public sealed class ProjectValidation
    {
        public List<string> RoomProblems { get; set; } = new List<string>();
        /// <summary>Room warnings (for example an unreachable closeup, R-PF-8); they never block export.</summary>
        public List<string> RoomWarnings { get; set; } = new List<string>();
        public List<SceneIssue> SceneIssues { get; set; } = new List<SceneIssue>();

        public bool HasErrors
        {
            get
            {
                if (RoomProblems != null && RoomProblems.Count > 0) return true;
                if (SceneIssues == null) return false;
                foreach (var issue in SceneIssues)
                    if (issue != null && issue.Severity == SceneIssueSeverity.Error) return true;
                return false;
            }
        }

        public bool HasWarnings
        {
            get
            {
                if (RoomWarnings != null && RoomWarnings.Count > 0) return true;
                if (SceneIssues == null) return false;
                foreach (var issue in SceneIssues)
                    if (issue != null && issue.Severity == SceneIssueSeverity.Warning) return true;
                return false;
            }
        }
    }

    /// <summary>
    /// The editor's single entry point: room, scene and project assets share one undo stack. Cross-document commands
    /// are atomic; one Undo reverts both halves. Normative behavior: editor-model.md section 7.
    /// </summary>
    public sealed class ProjectDocument
    {
        private readonly RoomDefinition _room;
        private readonly SceneDefinition _scene;
        private IReadOnlyCollection<string> _assets;
        private readonly List<IProjectCommand> _undo = new List<IProjectCommand>();
        private readonly List<IProjectCommand> _redo = new List<IProjectCommand>();

        /// <summary>Number of applied commands at the saved point; -1 once that point is no longer reachable.</summary>
        private int _savedIndex;

        public ProjectDocument(RoomDefinition room, SceneDefinition scene, IReadOnlyCollection<string> availableAssets = null)
        {
            _room = room ?? throw new ArgumentNullException(nameof(room));
            _scene = scene ?? throw new ArgumentNullException(nameof(scene));
            _assets = availableAssets;
        }

        public RoomDefinition Room => _room;
        public SceneDefinition Scene => _scene;
        public IReadOnlyCollection<string> AvailableAssets => _assets;
        public bool IsDirty => _undo.Count != _savedIndex;
        public bool CanUndo => _undo.Count > 0;
        public bool CanRedo => _redo.Count > 0;

        /// <summary>
        /// Maximum number of undo steps kept. Older commands are discarded once the stack grows past the
        /// limit; a saved point that falls off the bottom becomes unreachable, so the document stays dirty
        /// until the next save. Values below 1 disable trimming.
        /// </summary>
        public int UndoLimit { get; set; } = 100;

        public event Action Changed;

        /// <summary>Monotonic within one open document, including undo, redo and asset refresh.</summary>
        public long Revision { get; private set; }

        private void PublishChange()
        {
            Revision++;
            Changed?.Invoke();
        }

        public void Execute(IEditCommand command)
        {
            if (command == null) throw new ArgumentNullException(nameof(command));
            ExecuteCore(new RoomCommandAdapter(command));
        }

        public void Execute(ISceneCommand command)
        {
            if (command == null) throw new ArgumentNullException(nameof(command));
            ExecuteCore(new SceneCommandAdapter(command));
        }

        public void Execute(IProjectCommand command)
        {
            if (command == null) throw new ArgumentNullException(nameof(command));
            ExecuteCore(command);
        }

        public void Undo()
        {
            if (_undo.Count == 0) return;

            var command = _undo[_undo.Count - 1];
            command.Revert(_room, _scene, _assets);
            _undo.RemoveAt(_undo.Count - 1);
            _redo.Add(command);
            PublishChange();
        }

        public void Redo()
        {
            if (_redo.Count == 0) return;

            var command = _redo[_redo.Count - 1];
            command.Apply(_room, _scene, _assets);
            _redo.RemoveAt(_redo.Count - 1);
            _undo.Add(command);
            PublishChange();
        }

        public void MarkSaved()
        {
            _savedIndex = _undo.Count;
        }

        /// <summary>
        /// Replaces the asset list without touching the documents or the undo stack. Used after files are imported
        /// or removed on disk; commands executed later see the new set, commands already on the stack keep their
        /// history. Raises <see cref="Changed"/> so views can refresh.
        /// </summary>
        public void UpdateAssets(IReadOnlyCollection<string> availableAssets)
        {
            _assets = availableAssets;
            PublishChange();
        }

        public ProjectValidation Validate()
        {
            return new ProjectValidation
            {
                RoomProblems = RoomValidator.Validate(_room, _assets),
                RoomWarnings = RoomValidator.ValidateWarnings(_room),
                SceneIssues = SceneValidator.Validate(_scene, _room, _assets)
            };
        }

        public ProjectSnapshot Snapshot()
        {
            return new ProjectSnapshot
            {
                Room = RoomCloner.Room(_room),
                Scene = SceneCloner.Scene(_scene)
            };
        }

        private void ExecuteCore(IProjectCommand command)
        {
            command.Apply(_room, _scene, _assets);

            if (_redo.Count > 0)
            {
                if (_savedIndex > _undo.Count) _savedIndex = -1;
                _redo.Clear();
            }

            _undo.Add(command);

            if (UndoLimit > 0 && _undo.Count > UndoLimit)
            {
                int excess = _undo.Count - UndoLimit;
                _undo.RemoveRange(0, excess);
                if (_savedIndex >= 0)
                {
                    _savedIndex -= excess;
                    if (_savedIndex < 0) _savedIndex = -1;
                }
            }

            PublishChange();
        }

        private sealed class RoomCommandAdapter : IProjectCommand
        {
            private readonly IEditCommand _command;
            public RoomCommandAdapter(IEditCommand command) { _command = command; }
            public string Name => _command.Name;
            public void Apply(RoomDefinition room, SceneDefinition scene, IReadOnlyCollection<string> assets)
            {
                _command.Apply(room);
            }
            public void Revert(RoomDefinition room, SceneDefinition scene, IReadOnlyCollection<string> assets)
            {
                _command.Revert(room);
            }
        }

        private sealed class SceneCommandAdapter : IProjectCommand
        {
            private readonly ISceneCommand _command;
            public SceneCommandAdapter(ISceneCommand command) { _command = command; }
            public string Name => _command.Name;
            public void Apply(RoomDefinition room, SceneDefinition scene, IReadOnlyCollection<string> assets)
            {
                _command.Apply(new SceneContext(scene, room, assets));
            }
            public void Revert(RoomDefinition room, SceneDefinition scene, IReadOnlyCollection<string> assets)
            {
                _command.Revert(new SceneContext(scene, room, assets));
            }
        }
    }

    /// <summary>Adds one semantic object and the scene instance it points at as a single undoable edit.</summary>
    public sealed class AddObjectWithInstance : IProjectCommand
    {
        private readonly ObjectDef _object;
        private readonly SceneInstance _instance;
        private bool _roomObjectsWereNull;
        private bool _sceneInstancesWereNull;
        private int _roomIndex;
        private int _sceneIndex;

        public AddObjectWithInstance(ObjectDef obj, SceneInstance instance)
        {
            _object = obj;
            _instance = instance;
        }

        public string Name => "Add object with instance";

        public void Apply(RoomDefinition room, SceneDefinition scene, IReadOnlyCollection<string> availableAssets)
        {
            if (room == null) throw new EditException("invalid_argument", "room 为空");
            if (scene == null) throw new EditException("invalid_argument", "scene 为空");
            if (_object == null || string.IsNullOrWhiteSpace(_object.Id))
                throw new EditException("invalid_argument", "物件必须带有 id");
            if (_instance == null || !SceneIds.IsValid(_instance.Id))
                throw new EditException("invalid_argument", "实例必须带有合法 id");
            if (!string.IsNullOrEmpty(_object.Node) && !string.Equals(_object.Node, _instance.Id, StringComparison.Ordinal))
                throw new EditException("invalid_argument", "object.node 必须指向同一实例");

            foreach (var existing in room.Objects ?? new List<ObjectDef>())
                if (existing != null && string.Equals(existing.Id, _object.Id, StringComparison.Ordinal))
                    throw new EditException("duplicate_id", "物件 id 已存在: " + _object.Id);
            if (!string.IsNullOrEmpty(_object.Zone) && IndexOfZone(room, _object.Zone) < 0)
                throw new EditException("unknown_target", "区域不存在: " + _object.Zone);

            SceneEditUtil.ValidateInstance(_instance);
            if (SceneEditUtil.IndexOfInstance(scene.Instances, _instance.Id) >= 0)
                throw new EditException("duplicate_id", "实例 id 已存在: " + _instance.Id);
            if (!string.IsNullOrEmpty(_instance.Parent))
            {
                if (SceneEditUtil.IndexOfInstance(scene.Instances, _instance.Parent) < 0)
                    throw new EditException("unknown_target", "父实例不存在: " + _instance.Parent);
                if (string.Equals(_instance.Parent, _instance.Id, StringComparison.Ordinal))
                    throw new EditException("parent_cycle", "实例不能以自己为父实例");
            }
            if (availableAssets != null && !Contains(availableAssets, _instance.Asset))
                throw new EditException("asset_missing", "asset 不在包内: " + _instance.Asset);

            _sceneInstancesWereNull = scene.Instances == null;
            if (_sceneInstancesWereNull)
            {
                scene.Instances = new List<SceneInstance>();
            }
            _sceneIndex = scene.Instances.Count;
            scene.Instances.Add(SceneCloner.Instance(_instance));

            _roomObjectsWereNull = room.Objects == null;
            if (_roomObjectsWereNull)
            {
                room.Objects = new List<ObjectDef>();
            }
            _roomIndex = room.Objects.Count;
            var copy = RoomCloner.Object(_object);
            if (string.IsNullOrEmpty(copy.Node)) copy.Node = _instance.Id;
            room.Objects.Add(copy);
        }

        public void Revert(RoomDefinition room, SceneDefinition scene, IReadOnlyCollection<string> availableAssets)
        {
            var objects = room.Objects;
            objects.RemoveAt(_roomIndex);
            if (_roomObjectsWereNull && objects.Count == 0) room.Objects = null;

            var instances = scene.Instances;
            instances.RemoveAt(_sceneIndex);
            if (_sceneInstancesWereNull && instances.Count == 0) scene.Instances = null;
        }

        private static int IndexOfZone(RoomDefinition room, string id)
        {
            if (room.Zones == null) return -1;
            for (int i = 0; i < room.Zones.Count; i++)
                if (room.Zones[i] != null && string.Equals(room.Zones[i].Id, id, StringComparison.Ordinal)) return i;
            return -1;
        }

        private static bool Contains(IReadOnlyCollection<string> assets, string path)
        {
            foreach (var asset in assets)
                if (string.Equals(asset, path, StringComparison.Ordinal)) return true;
            return false;
        }
    }
}
