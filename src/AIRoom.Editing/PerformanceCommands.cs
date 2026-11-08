using System;
using System.Collections.Generic;
using AIRoom.Core;

namespace AIRoom.Editing.Commands
{
    /// <summary>
    /// Inserts or replaces a performance by id. Matched objects, anchors and prop objects must exist before
    /// anything changes; undo restores the previous entry at its original list position.
    /// </summary>
    public sealed class SetPerformance : IEditCommand
    {
        private readonly PerformanceDef _performance;
        private PerformanceDef _previous;
        private int _index;
        private bool _listWasNull;

        public SetPerformance(PerformanceDef performance) { _performance = performance; }

        public string Name => "Set performance";

        public void Apply(RoomDefinition room)
        {
            if (_performance == null || string.IsNullOrWhiteSpace(_performance.Id))
                throw new EditException("invalid_argument", "表演必须带有 id");
            if (_performance.Match == null || string.IsNullOrWhiteSpace(_performance.Match.Verb))
                throw new EditException("invalid_argument", "表演的 match.verb 不能为空");

            var objects = IndexObjects(room);
            var match = _performance.Match;
            if (!string.IsNullOrEmpty(match.Object) && !objects.ContainsKey(match.Object))
                throw new EditException("unknown_target", "match.object 不存在: " + match.Object);
            if (!string.IsNullOrEmpty(match.Anchor))
            {
                string key = match.Anchor.IndexOf('/') >= 0
                    ? match.Anchor
                    : (string.IsNullOrEmpty(match.Object) ? null : match.Object + "/" + match.Anchor);
                if (key == null)
                    throw new EditException("invalid_argument", "match.anchor 必须写成 objectId/anchorId，或与 match.object 同时给出");
                if (!AnchorExists(objects, key))
                    throw new EditException("unknown_target", "match.anchor 不存在: " + key);
            }

            bool lookPerformance = match.Verb == "look" || match.Verb == "approach_camera";
            foreach (var prop in _performance.Props ?? new List<PropClipDef>())
            {
                if (prop == null) throw new EditException("invalid_argument", "props 中存在空条目");
                if (string.IsNullOrEmpty(prop.Object)) throw new EditException("invalid_argument", "props 中的 object 不能为空");
                bool reserved = prop.Object == "observer" || prop.Object == "camera";
                if (reserved && !lookPerformance)
                    throw new EditException("forbidden_reference",
                        "props 引用了 " + prop.Object + "，只有 look/approach_camera 表演可以");
                if (!reserved && !objects.ContainsKey(prop.Object))
                    throw new EditException("unknown_target", "props 引用的物件不存在: " + prop.Object);
            }

            _listWasNull = room.Performances == null;
            if (_listWasNull) room.Performances = new List<PerformanceDef>();
            _index = IndexOf(room.Performances, _performance.Id);
            if (_index >= 0)
            {
                _previous = room.Performances[_index];
                room.Performances[_index] = RoomCloner.Performance(_performance);
            }
            else
            {
                _previous = null;
                _index = room.Performances.Count;
                room.Performances.Add(RoomCloner.Performance(_performance));
            }
        }

        public void Revert(RoomDefinition room)
        {
            if (_previous == null) room.Performances.RemoveAt(_index);
            else room.Performances[_index] = _previous;
            if (_listWasNull && room.Performances.Count == 0) room.Performances = null;
        }

        internal static int IndexOf(List<PerformanceDef> performances, string id)
        {
            if (performances == null) return -1;
            for (int i = 0; i < performances.Count; i++)
                if (performances[i] != null && string.Equals(performances[i].Id, id, StringComparison.Ordinal))
                    return i;
            return -1;
        }

        internal static Dictionary<string, ObjectDef> IndexObjects(RoomDefinition room)
        {
            var objects = new Dictionary<string, ObjectDef>(StringComparer.Ordinal);
            foreach (var obj in room.Objects ?? new List<ObjectDef>())
                if (obj != null && !string.IsNullOrEmpty(obj.Id) && !objects.ContainsKey(obj.Id))
                    objects.Add(obj.Id, obj);
            return objects;
        }

        internal static bool AnchorExists(Dictionary<string, ObjectDef> objects, string key)
        {
            int slash = key.IndexOf('/');
            if (slash <= 0 || slash == key.Length - 1) return false;
            ObjectDef obj;
            if (!objects.TryGetValue(key.Substring(0, slash), out obj)) return false;
            string anchorId = key.Substring(slash + 1);
            foreach (var anchor in obj.Anchors ?? new List<AnchorDef>())
                if (anchor != null && string.Equals(anchor.Id, anchorId, StringComparison.Ordinal)) return true;
            return false;
        }
    }

    /// <summary>Removes a performance by id; undo restores it at its original position.</summary>
    public sealed class RemovePerformance : IEditCommand
    {
        private readonly string _id;
        private PerformanceDef _removed;
        private int _index;

        public RemovePerformance(string id) { _id = id; }

        public string Name => "Remove performance";

        public void Apply(RoomDefinition room)
        {
            _index = SetPerformance.IndexOf(room.Performances, _id);
            if (_index < 0) throw new EditException("unknown_target", "找不到表演: " + _id);
            _removed = room.Performances[_index];
            room.Performances.RemoveAt(_index);
        }

        public void Revert(RoomDefinition room)
        {
            if (room.Performances == null) room.Performances = new List<PerformanceDef>();
            room.Performances.Insert(_index, _removed);
        }
    }

    /// <summary>
    /// Renames every clip reference in the performance layer (body, prop and micro clips). Undo restores
    /// the exact previous strings, including declaration order. Sound cues are audio paths and are not
    /// touched. The editor clip manifest itself is updated alongside this command by the shell.
    /// </summary>
    public sealed class RenameClip : IEditCommand
    {
        private readonly string _oldId;
        private readonly string _newId;
        private readonly List<Action> _restore = new List<Action>();

        public RenameClip(string oldId, string newId)
        {
            _oldId = oldId;
            _newId = newId;
        }

        public string Name => "Rename clip";

        public void Apply(RoomDefinition room)
        {
            if (string.IsNullOrEmpty(_oldId) || string.IsNullOrEmpty(_newId))
                throw new EditException("invalid_argument", "clip id 不能为空");
            _restore.Clear();
            if (string.Equals(_oldId, _newId, StringComparison.Ordinal)) return;

            foreach (var performance in room == null ? null : room.Performances)
            {
                if (performance == null) continue;

                var body = performance.Body;
                if (body != null && string.Equals(body.Clip, _oldId, StringComparison.Ordinal))
                {
                    body.Clip = _newId;
                    _restore.Add(() => body.Clip = _oldId);
                }

                foreach (var prop in performance.Props ?? new List<PropClipDef>())
                {
                    if (prop == null || !string.Equals(prop.Clip, _oldId, StringComparison.Ordinal)) continue;
                    var current = prop;
                    current.Clip = _newId;
                    _restore.Add(() => current.Clip = _oldId);
                }

                foreach (var micro in performance.Micro ?? new List<MicroActionDef>())
                {
                    if (micro == null || !string.Equals(micro.Clip, _oldId, StringComparison.Ordinal)) continue;
                    var current = micro;
                    current.Clip = _newId;
                    _restore.Add(() => current.Clip = _oldId);
                }
            }
        }

        public void Revert(RoomDefinition room)
        {
            for (int i = _restore.Count - 1; i >= 0; i--) _restore[i]();
            _restore.Clear();
        }
    }

    /// <summary>Sets or clears one camera's director role. The role must be wide, medium, closeup or insert.</summary>
    public sealed class SetCameraRole : IEditCommand
    {
        private readonly string _cameraId;
        private readonly string _role;
        private string _previous;
        private bool _hadValue;

        public SetCameraRole(string cameraId, string role)
        {
            _cameraId = cameraId;
            _role = role;
        }

        public string Name => "Set camera role";

        public void Apply(RoomDefinition room)
        {
            int index = SetCamera.IndexOf(room, _cameraId);
            if (index < 0) throw new EditException("unknown_target", "找不到机位: " + _cameraId);

            if (!string.IsNullOrEmpty(_role))
            {
                bool known = false;
                foreach (var role in CameraRoles.All)
                    if (string.Equals(role, _role, StringComparison.Ordinal)) { known = true; break; }
                if (!known) throw new EditException("invalid_argument", "role 必须是 wide/medium/closeup/insert 之一");
            }

            var camera = room.Cameras[index];
            _hadValue = camera.Role != null;
            _previous = camera.Role;
            camera.Role = string.IsNullOrEmpty(_role) ? null : _role;
        }

        public void Revert(RoomDefinition room)
        {
            int index = SetCamera.IndexOf(room, _cameraId);
            if (index < 0) return;
            room.Cameras[index].Role = _hadValue ? _previous : null;
        }
    }

    /// <summary>Appends a camera cue. The target camera must already exist.</summary>
    public sealed class AddCue : IEditCommand
    {
        private readonly CueDef _cue;
        private int _index;
        private bool _listWasNull;

        public AddCue(CueDef cue) { _cue = cue; }

        public string Name => "Add cue";

        public void Apply(RoomDefinition room)
        {
            if (_cue == null || string.IsNullOrWhiteSpace(_cue.Id))
                throw new EditException("invalid_argument", "cue 必须带有 id");
            if (IndexOf(room.Cues, _cue.Id) >= 0)
                throw new EditException("duplicate_id", "cue id 已存在: " + _cue.Id);
            if (string.IsNullOrWhiteSpace(_cue.Camera))
                throw new EditException("invalid_argument", "cue 必须指定 camera");
            if (SetCamera.IndexOf(room, _cue.Camera) < 0)
                throw new EditException("unknown_target", "cue 的 camera 不存在: " + _cue.Camera);
            if (string.IsNullOrEmpty(_cue.On) || !IsKnownEvent(_cue.On))
                throw new EditException("invalid_argument",
                    "cue.on 必须是 segment_started/segment_finished/gaze_changed/state_changed 之一");

            _listWasNull = room.Cues == null;
            if (_listWasNull) room.Cues = new List<CueDef>();
            _index = room.Cues.Count;
            room.Cues.Add(RoomCloner.Cue(_cue));
        }

        public void Revert(RoomDefinition room)
        {
            room.Cues.RemoveAt(_index);
            if (_listWasNull && room.Cues.Count == 0) room.Cues = null;
        }

        internal static int IndexOf(List<CueDef> cues, string id)
        {
            if (cues == null) return -1;
            for (int i = 0; i < cues.Count; i++)
                if (cues[i] != null && string.Equals(cues[i].Id, id, StringComparison.Ordinal)) return i;
            return -1;
        }

        internal static bool IsKnownEvent(string on)
        {
            foreach (var name in CueEvents.All)
                if (string.Equals(name, on, StringComparison.Ordinal)) return true;
            return false;
        }
    }

    /// <summary>
    /// Replaces an existing cue in place. Declaration order decides tie-breaking between equal
    /// priorities, so editing must not remove-and-append; undo restores the previous cue at the
    /// same index.
    /// </summary>
    public sealed class SetCue : IEditCommand
    {
        private readonly CueDef _cue;
        private CueDef _previous;
        private int _index = -1;

        public SetCue(CueDef cue) { _cue = cue; }

        public string Name => "Set cue";

        public void Apply(RoomDefinition room)
        {
            if (_cue == null || string.IsNullOrWhiteSpace(_cue.Id))
                throw new EditException("invalid_argument", "cue 必须带有 id");
            _index = AddCue.IndexOf(room.Cues, _cue.Id);
            if (_index < 0) throw new EditException("unknown_target", "找不到 cue: " + _cue.Id);
            if (string.IsNullOrWhiteSpace(_cue.Camera))
                throw new EditException("invalid_argument", "cue 必须指定 camera");
            if (SetCamera.IndexOf(room, _cue.Camera) < 0)
                throw new EditException("unknown_target", "cue 的 camera 不存在: " + _cue.Camera);
            if (!AddCue.IsKnownEvent(_cue.On))
                throw new EditException("invalid_argument",
                    "cue.on 必须是 segment_started/segment_finished/gaze_changed/state_changed 之一");

            _previous = room.Cues[_index];
            room.Cues[_index] = RoomCloner.Cue(_cue);
        }

        public void Revert(RoomDefinition room)
        {
            int index = AddCue.IndexOf(room.Cues, _cue.Id);
            if (index >= 0) room.Cues[index] = _previous;
        }
    }

    /// <summary>Removes a cue by id; undo restores it at its original position.</summary>
    public sealed class RemoveCue : IEditCommand
    {
        private readonly string _id;
        private CueDef _removed;
        private int _index;

        public RemoveCue(string id) { _id = id; }

        public string Name => "Remove cue";

        public void Apply(RoomDefinition room)
        {
            _index = AddCue.IndexOf(room.Cues, _id);
            if (_index < 0) throw new EditException("unknown_target", "找不到 cue: " + _id);
            _removed = room.Cues[_index];
            room.Cues.RemoveAt(_index);
        }

        public void Revert(RoomDefinition room)
        {
            if (room.Cues == null) room.Cues = new List<CueDef>();
            room.Cues.Insert(_index, _removed);
        }
    }
}
