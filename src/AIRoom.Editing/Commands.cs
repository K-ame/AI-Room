using System;
using System.Collections.Generic;
using AIRoom.Core;

namespace AIRoom.Editing.Commands
{
    public enum IdKind
    {
        Zone,
        Object
    }

    internal static class EditUtil
    {
        public static int IndexOfObject(RoomDefinition room, string id)
        {
            if (room.Objects == null) return -1;
            for (int i = 0; i < room.Objects.Count; i++)
                if (room.Objects[i] != null && room.Objects[i].Id == id) return i;
            return -1;
        }

        public static ObjectDef FindObject(RoomDefinition room, string id)
        {
            int index = IndexOfObject(room, id);
            if (index < 0) throw new EditException("unknown_target", "找不到物件: " + id);
            return room.Objects[index];
        }

        public static int IndexOfZone(RoomDefinition room, string id)
        {
            if (room.Zones == null) return -1;
            for (int i = 0; i < room.Zones.Count; i++)
                if (room.Zones[i] != null && room.Zones[i].Id == id) return i;
            return -1;
        }

        public static int IndexOfAnchor(ObjectDef obj, string id)
        {
            if (obj.Anchors == null) return -1;
            for (int i = 0; i < obj.Anchors.Count; i++)
                if (obj.Anchors[i] != null && obj.Anchors[i].Id == id) return i;
            return -1;
        }

        public static int IndexOfAffordance(ObjectDef obj, string verb)
        {
            if (obj.Affordances == null) return -1;
            for (int i = 0; i < obj.Affordances.Count; i++)
                if (obj.Affordances[i] != null && obj.Affordances[i].Verb == verb) return i;
            return -1;
        }

        public static bool IsAnchorReference(string value, string objectId)
        {
            return value != null && value.StartsWith(objectId + "/", StringComparison.Ordinal);
        }

        public static bool IsSpecificAnchorReference(string value, string objectId, string anchorId)
        {
            return value != null && value == objectId + "/" + anchorId;
        }


        public static bool Contains(List<string> values, string value)
        {
            return values != null && values.Contains(value);
        }
    }

    public sealed class AddZone : IEditCommand
    {
        private readonly ZoneDef _zone;
        private bool _zonesWereNull;
        private int _index;

        public AddZone(ZoneDef zone) { _zone = zone; }

        public string Name => "Add zone";

        public void Apply(RoomDefinition room)
        {
            if (_zone == null || string.IsNullOrWhiteSpace(_zone.Id))
                throw new EditException("invalid_argument", "区域必须带有 id");
            if (EditUtil.IndexOfZone(room, _zone.Id) >= 0)
                throw new EditException("duplicate_id", "区域 id 已存在: " + _zone.Id);

            _zonesWereNull = room.Zones == null;
            if (room.Zones == null) room.Zones = new List<ZoneDef>();
            _index = room.Zones.Count;
            room.Zones.Add(RoomCloner.Zone(_zone));
        }

        public void Revert(RoomDefinition room)
        {
            room.Zones.RemoveAt(_index);
            if (_zonesWereNull && room.Zones.Count == 0) room.Zones = null;
        }
    }

    public sealed class RemoveZone : IEditCommand
    {
        private readonly string _id;
        private ZoneDef _zone;
        private int _index;

        public RemoveZone(string id) { _id = id; }

        public string Name => "Remove zone";

        public void Apply(RoomDefinition room)
        {
            int index = EditUtil.IndexOfZone(room, _id);
            if (index < 0) throw new EditException("unknown_target", "找不到区域: " + _id);

            if (room.Objects != null)
                foreach (var obj in room.Objects)
                    if (obj != null && obj.Zone == _id)
                        throw new EditException("referenced", "物件 " + obj.Id + " 仍在该区域");

            if (room.Start != null && room.Start.Zone == _id)
                throw new EditException("referenced", "起始点仍在该区域");

            _index = index;
            _zone = RoomCloner.Zone(room.Zones[index]);
            room.Zones.RemoveAt(index);
        }

        public void Revert(RoomDefinition room)
        {
            if (room.Zones == null) room.Zones = new List<ZoneDef>();
            room.Zones.Insert(_index, RoomCloner.Zone(_zone));
        }
    }

    public sealed class AddObject : IEditCommand
    {
        private readonly ObjectDef _object;
        private bool _objectsWereNull;
        private int _index;

        public AddObject(ObjectDef obj) { _object = obj; }

        public string Name => "Add object";

        public void Apply(RoomDefinition room)
        {
            if (_object == null || string.IsNullOrWhiteSpace(_object.Id))
                throw new EditException("invalid_argument", "物件必须带有 id");
            if (EditUtil.IndexOfObject(room, _object.Id) >= 0)
                throw new EditException("duplicate_id", "物件 id 已存在: " + _object.Id);
            if (!string.IsNullOrEmpty(_object.Zone) && EditUtil.IndexOfZone(room, _object.Zone) < 0)
                throw new EditException("unknown_target", "找不到区域: " + _object.Zone);

            _objectsWereNull = room.Objects == null;
            if (room.Objects == null) room.Objects = new List<ObjectDef>();
            _index = room.Objects.Count;
            room.Objects.Add(RoomCloner.Object(_object));
        }

        public void Revert(RoomDefinition room)
        {
            room.Objects.RemoveAt(_index);
            if (_objectsWereNull && room.Objects.Count == 0) room.Objects = null;
        }
    }

    public sealed class RemoveObject : IEditCommand
    {
        private readonly string _id;
        private ObjectDef _object;
        private int _index;

        public RemoveObject(string id) { _id = id; }

        public string Name => "Remove object";

        public void Apply(RoomDefinition room)
        {
            int index = EditUtil.IndexOfObject(room, _id);
            if (index < 0) throw new EditException("unknown_target", "找不到物件: " + _id);

            if (room.Start != null && EditUtil.IsAnchorReference(room.Start.Anchor, _id))
                throw new EditException("referenced", "起始点仍引用该物件的锚点");
            foreach (var camera in room.Cameras ?? new List<CameraDef>())
            {
                if (camera != null && camera.ApproachAnchor != null
                    && camera.ApproachAnchor.Facing != null
                    && camera.ApproachAnchor.Facing.Object == _id)
                    throw new EditException("referenced", "机位 " + camera.Id + " 仍朝向该物件");
            }

            for (int i = 0; i < room.Objects.Count; i++)
            {
                if (i == index) continue;
                var other = room.Objects[i];
                if (other == null) continue;

                if (other.Anchors != null)
                    foreach (var anchor in other.Anchors)
                        if (anchor != null && anchor.Facing != null && anchor.Facing.Object == _id)
                            throw new EditException("referenced", "物件 " + other.Id + " 的锚点仍朝向该物件");

                if (other.Affordances != null)
                    foreach (var affordance in other.Affordances)
                        if (affordance != null && EditUtil.IsAnchorReference(affordance.Anchor, _id))
                            throw new EditException("referenced", "物件 " + other.Id + " 的 affordance 仍使用该物件的锚点");
            }

            _index = index;
            _object = RoomCloner.Object(room.Objects[index]);
            room.Objects.RemoveAt(index);
        }

        public void Revert(RoomDefinition room)
        {
            if (room.Objects == null) room.Objects = new List<ObjectDef>();
            room.Objects.Insert(_index, RoomCloner.Object(_object));
        }
    }

    public sealed class RenameId : IEditCommand
    {
        private readonly IdKind _kind;
        private readonly string _oldId;
        private readonly string _newId;
        private readonly List<Action> _restore = new List<Action>();

        public RenameId(IdKind kind, string oldId, string newId)
        {
            _kind = kind;
            _oldId = oldId;
            _newId = newId;
        }

        public string Name => _kind == IdKind.Zone ? "Rename zone" : "Rename object";

        public void Apply(RoomDefinition room)
        {
            if (string.IsNullOrWhiteSpace(_newId))
                throw new EditException("invalid_argument", "新 id 不能为空");

            _restore.Clear();
            if (_kind == IdKind.Zone) RenameZone(room);
            else RenameObject(room);
        }

        public void Revert(RoomDefinition room)
        {
            for (int i = _restore.Count - 1; i >= 0; i--) _restore[i]();
            _restore.Clear();
        }

        private void RenameZone(RoomDefinition room)
        {
            int index = EditUtil.IndexOfZone(room, _oldId);
            if (index < 0) throw new EditException("unknown_target", "找不到区域: " + _oldId);
            if (EditUtil.IndexOfZone(room, _newId) >= 0)
                throw new EditException("duplicate_id", "区域 id 已存在: " + _newId);
            if (SetCamera.IndexOf(room, _newId) >= 0)
                throw new EditException("duplicate_id", "区域 id 与机位 id 冲突: " + _newId);

            var zone = room.Zones[index];
            var old = zone.Id;
            zone.Id = _newId;
            _restore.Add(() => zone.Id = old);

            if (room.Objects != null)
                foreach (var obj in room.Objects)
                {
                    if (obj == null || obj.Zone != _oldId) continue;
                    var target = obj;
                    target.Zone = _newId;
                    _restore.Add(() => target.Zone = _oldId);
                }

            if (room.Start != null && room.Start.Zone == _oldId)
            {
                var start = room.Start;
                start.Zone = _newId;
                _restore.Add(() => start.Zone = _oldId);
            }
        }

        private void RenameObject(RoomDefinition room)
        {
            int index = EditUtil.IndexOfObject(room, _oldId);
            if (index < 0) throw new EditException("unknown_target", "找不到物件: " + _oldId);
            if (EditUtil.IndexOfObject(room, _newId) >= 0)
                throw new EditException("duplicate_id", "物件 id 已存在: " + _newId);
            if (SetCamera.IndexOf(room, _newId) >= 0)
                throw new EditException("duplicate_id", "物件 id 与机位 id 冲突: " + _newId);

            var target = room.Objects[index];
            var old = target.Id;
            target.Id = _newId;
            _restore.Add(() => target.Id = old);

            if (room.Objects != null)
                foreach (var obj in room.Objects)
                {
                    if (obj == null) continue;

                    if (obj.Anchors != null)
                        foreach (var anchor in obj.Anchors)
                        {
                            if (anchor == null || anchor.Facing == null || anchor.Facing.Object != _oldId) continue;
                            var current = anchor;
                            current.Facing.Object = _newId;
                            _restore.Add(() => current.Facing.Object = _oldId);
                        }

                    if (obj.Affordances != null)
                        foreach (var affordance in obj.Affordances)
                        {
                            if (affordance == null || !EditUtil.IsAnchorReference(affordance.Anchor, _oldId)) continue;
                            var current = affordance;
                            var original = current.Anchor;
                            current.Anchor = _newId + original.Substring(_oldId.Length);
                            _restore.Add(() => current.Anchor = original);
                        }
                }

            if (room.Start != null && EditUtil.IsAnchorReference(room.Start.Anchor, _oldId))
            {
                var start = room.Start;
                var original = start.Anchor;
                start.Anchor = _newId + original.Substring(_oldId.Length);
                _restore.Add(() => start.Anchor = original);
            }

            foreach (var camera in room.Cameras ?? new List<CameraDef>())
            {
                if (camera == null || camera.ApproachAnchor == null) continue;
                var facing = camera.ApproachAnchor.Facing;
                if (facing == null || facing.Object != _oldId) continue;
                facing.Object = _newId;
                _restore.Add(() => facing.Object = _oldId);
            }

            // Performance bindings and cue triggers reference object ids too.
            foreach (var performance in room.Performances ?? new List<PerformanceDef>())
            {
                if (performance == null) continue;

                var match = performance.Match;
                if (match != null)
                {
                    if (match.Object == _oldId)
                    {
                        match.Object = _newId;
                        _restore.Add(() => match.Object = _oldId);
                    }
                    if (EditUtil.IsAnchorReference(match.Anchor, _oldId))
                    {
                        var original = match.Anchor;
                        match.Anchor = _newId + original.Substring(_oldId.Length);
                        _restore.Add(() => match.Anchor = original);
                    }
                }

                foreach (var prop in performance.Props ?? new List<PropClipDef>())
                {
                    if (prop == null || prop.Object != _oldId) continue;
                    var current = prop;
                    current.Object = _newId;
                    _restore.Add(() => current.Object = _oldId);
                }
            }

            foreach (var cue in room.Cues ?? new List<CueDef>())
            {
                if (cue == null) continue;
                if (cue.Gaze == _oldId)
                {
                    var current = cue;
                    current.Gaze = _newId;
                    _restore.Add(() => current.Gaze = _oldId);
                }
                if (cue.State != null && cue.State.StartsWith(_oldId + ":", StringComparison.Ordinal))
                {
                    var current = cue;
                    var original = current.State;
                    current.State = _newId + original.Substring(_oldId.Length);
                    _restore.Add(() => current.State = original);
                }
            }
        }
    }

    public sealed class SetObjectZone : IEditCommand
    {
        private readonly string _objectId;
        private readonly string _zoneId;
        private string _previous;

        public SetObjectZone(string objectId, string zoneId)
        {
            _objectId = objectId;
            _zoneId = zoneId;
        }

        public string Name => "Set object zone";

        public void Apply(RoomDefinition room)
        {
            var obj = EditUtil.FindObject(room, _objectId);
            if (_zoneId != null && EditUtil.IndexOfZone(room, _zoneId) < 0)
                throw new EditException("unknown_target", "找不到区域: " + _zoneId);

            _previous = obj.Zone;
            obj.Zone = _zoneId;
        }

        public void Revert(RoomDefinition room)
        {
            EditUtil.FindObject(room, _objectId).Zone = _previous;
        }
    }

    public sealed class AddAnchor : IEditCommand
    {
        private readonly string _objectId;
        private readonly AnchorDef _anchor;
        private bool _anchorsWereNull;
        private int _index;

        public AddAnchor(string objectId, AnchorDef anchor)
        {
            _objectId = objectId;
            _anchor = anchor;
        }

        public string Name => "Add anchor";

        public void Apply(RoomDefinition room)
        {
            var obj = EditUtil.FindObject(room, _objectId);
            if (_anchor == null || string.IsNullOrWhiteSpace(_anchor.Id))
                throw new EditException("invalid_argument", "锚点必须带有 id");
            if (EditUtil.IndexOfAnchor(obj, _anchor.Id) >= 0)
                throw new EditException("duplicate_id", "锚点 id 已存在: " + _anchor.Id);

            _anchorsWereNull = obj.Anchors == null;
            if (obj.Anchors == null) obj.Anchors = new List<AnchorDef>();
            _index = obj.Anchors.Count;
            obj.Anchors.Add(RoomCloner.Anchor(_anchor));
        }

        public void Revert(RoomDefinition room)
        {
            var obj = EditUtil.FindObject(room, _objectId);
            obj.Anchors.RemoveAt(_index);
            if (_anchorsWereNull && obj.Anchors.Count == 0) obj.Anchors = null;
        }
    }

    public sealed class RemoveAnchor : IEditCommand
    {
        private readonly string _objectId;
        private readonly string _anchorId;
        private AnchorDef _anchor;
        private int _index;

        public RemoveAnchor(string objectId, string anchorId)
        {
            _objectId = objectId;
            _anchorId = anchorId;
        }

        public string Name => "Remove anchor";

        public void Apply(RoomDefinition room)
        {
            var obj = EditUtil.FindObject(room, _objectId);
            int index = EditUtil.IndexOfAnchor(obj, _anchorId);
            if (index < 0) throw new EditException("unknown_target", "找不到锚点: " + _anchorId);

            if (room.Start != null && EditUtil.IsSpecificAnchorReference(room.Start.Anchor, _objectId, _anchorId))
                throw new EditException("referenced", "起始点仍使用该锚点");

            if (room.Objects != null)
                foreach (var owner in room.Objects)
                {
                    if (owner == null || owner.Affordances == null) continue;
                    foreach (var affordance in owner.Affordances)
                    {
                        if (affordance == null) continue;
                        if (owner == obj && string.IsNullOrEmpty(affordance.Anchor) && index == 0)
                            throw new EditException("referenced", "物件 " + owner.Id + " 的 affordance 隐式使用该锚点");
                        if (owner == obj && affordance.Anchor == _anchorId)
                            throw new EditException("referenced", "物件 " + owner.Id + " 的 affordance 仍使用该锚点");
                        if (EditUtil.IsSpecificAnchorReference(affordance.Anchor, _objectId, _anchorId))
                            throw new EditException("referenced", "物件 " + owner.Id + " 的 affordance 仍使用该锚点");
                    }
                }

            _index = index;
            _anchor = RoomCloner.Anchor(obj.Anchors[index]);
            obj.Anchors.RemoveAt(index);
        }

        public void Revert(RoomDefinition room)
        {
            var obj = EditUtil.FindObject(room, _objectId);
            if (obj.Anchors == null) obj.Anchors = new List<AnchorDef>();
            obj.Anchors.Insert(_index, RoomCloner.Anchor(_anchor));
        }
    }

    /// <summary>
    /// Replaces an anchor in place: pose, position and facing. The id is the key and cannot be
    /// changed here; use RenameId-style flows for that. Facing is either an object or a yaw,
    /// never both, so the editor cannot produce a shape the room validator rejects.
    /// </summary>
    public sealed class SetAnchor : IEditCommand
    {
        private readonly string _objectId;
        private readonly AnchorDef _anchor;
        private AnchorDef _previous;
        private int _index = -1;

        public SetAnchor(string objectId, AnchorDef anchor)
        {
            _objectId = objectId;
            _anchor = anchor;
        }

        public string Name => "Set anchor";

        public void Apply(RoomDefinition room)
        {
            var obj = EditUtil.FindObject(room, _objectId);
            if (_anchor == null || string.IsNullOrWhiteSpace(_anchor.Id))
                throw new EditException("invalid_argument", "锚点必须带有 id");

            _index = EditUtil.IndexOfAnchor(obj, _anchor.Id);
            if (_index < 0) throw new EditException("unknown_target", "找不到锚点: " + _anchor.Id);
            if (!IsKnownPose(_anchor.Pose))
                throw new EditException("invalid_argument", "锚点 pose 必须是 sit/lie/stand/touch/lean 之一");
            if (_anchor.Pos != null && _anchor.Pos.Length != 3)
                throw new EditException("invalid_argument", "锚点坐标必须是三个浮点数");
            ValidateFacing(room, _anchor.Facing);

            _previous = RoomCloner.Anchor(obj.Anchors[_index]);
            obj.Anchors[_index] = RoomCloner.Anchor(_anchor);
        }

        public void Revert(RoomDefinition room)
        {
            var obj = EditUtil.FindObject(room, _objectId);
            int index = EditUtil.IndexOfAnchor(obj, _anchor.Id);
            if (index >= 0) obj.Anchors[index] = RoomCloner.Anchor(_previous);
        }

        private static bool IsKnownPose(string pose)
        {
            switch (pose)
            {
                case "sit":
                case "lie":
                case "stand":
                case "touch":
                case "lean":
                    return true;
                default:
                    return false;
            }
        }

        private static void ValidateFacing(RoomDefinition room, FacingDef facing)
        {
            if (facing == null) return;

            bool hasObject = !string.IsNullOrWhiteSpace(facing.Object);
            bool hasYaw = facing.Yaw.HasValue;
            if (hasObject == hasYaw)
                throw new EditException("invalid_argument", "朝向必须且只能给出 object 或 yaw");
            if (hasYaw)
            {
                double yaw = facing.Yaw.Value;
                if (double.IsNaN(yaw) || double.IsInfinity(yaw) || yaw < 0 || yaw >= 360)
                    throw new EditException("invalid_argument", "朝向角度必须在 [0, 360) 内");
            }
            else if (EditUtil.IndexOfObject(room, facing.Object) < 0)
            {
                throw new EditException("unknown_target", "朝向的物件不存在: " + facing.Object);
            }
        }
    }

    public sealed class MoveAnchor : IEditCommand
    {
        private readonly string _objectId;
        private readonly string _anchorId;
        private readonly float[] _pos;
        private float[] _previous;

        public MoveAnchor(string objectId, string anchorId, float[] pos)
        {
            _objectId = objectId;
            _anchorId = anchorId;
            _pos = pos;
        }

        public string Name => "Move anchor";

        public void Apply(RoomDefinition room)
        {
            var obj = EditUtil.FindObject(room, _objectId);
            int index = EditUtil.IndexOfAnchor(obj, _anchorId);
            if (index < 0) throw new EditException("unknown_target", "找不到锚点: " + _anchorId);
            if (_pos == null || _pos.Length != 3)
                throw new EditException("invalid_argument", "锚点坐标必须是三个浮点数");

            _previous = RoomCloner.Floats(obj.Anchors[index].Pos);
            obj.Anchors[index].Pos = RoomCloner.Floats(_pos);
        }

        public void Revert(RoomDefinition room)
        {
            var obj = EditUtil.FindObject(room, _objectId);
            int index = EditUtil.IndexOfAnchor(obj, _anchorId);
            obj.Anchors[index].Pos = RoomCloner.Floats(_previous);
        }
    }

    public sealed class SetAffordance : IEditCommand
    {
        private readonly string _objectId;
        private readonly AffordanceDef _affordance;
        private AffordanceDef _previous;
        private int _index = -1;
        private bool _affordancesWereNull;

        public SetAffordance(string objectId, AffordanceDef affordance)
        {
            _objectId = objectId;
            _affordance = affordance;
        }

        public string Name => "Set affordance";

        public void Apply(RoomDefinition room)
        {
            var obj = EditUtil.FindObject(room, _objectId);
            if (_affordance == null || string.IsNullOrWhiteSpace(_affordance.Verb))
                throw new EditException("invalid_argument", "affordance 必须带有 verb");

            ValidateAnchor(room, obj, _affordance.Anchor);
            ValidateSets(obj, _affordance.Sets);

            int index = EditUtil.IndexOfAffordance(obj, _affordance.Verb);
            _previous = index >= 0 ? RoomCloner.Affordance(obj.Affordances[index]) : null;
            _affordancesWereNull = obj.Affordances == null;
            if (obj.Affordances == null) obj.Affordances = new List<AffordanceDef>();

            if (index >= 0)
            {
                _index = index;
                obj.Affordances[index] = RoomCloner.Affordance(_affordance);
            }
            else
            {
                _index = obj.Affordances.Count;
                obj.Affordances.Add(RoomCloner.Affordance(_affordance));
            }
        }

        public void Revert(RoomDefinition room)
        {
            var obj = EditUtil.FindObject(room, _objectId);
            if (_previous != null)
            {
                obj.Affordances[_index] = RoomCloner.Affordance(_previous);
            }
            else
            {
                obj.Affordances.RemoveAt(_index);
                if (_affordancesWereNull && obj.Affordances.Count == 0) obj.Affordances = null;
            }
        }

        private static void ValidateAnchor(RoomDefinition room, ObjectDef owner, string anchorRef)
        {
            if (string.IsNullOrEmpty(anchorRef))
            {
                if (owner.Anchors == null || owner.Anchors.Count == 0)
                    throw new EditException("unknown_target", "物件 " + owner.Id + " 没有可用锚点");
                return;
            }

            int slash = anchorRef.IndexOf('/');
            if (slash < 0)
            {
                if (EditUtil.IndexOfAnchor(owner, anchorRef) < 0)
                    throw new EditException("unknown_target", "找不到锚点: " + anchorRef);
                return;
            }

            var objectId = anchorRef.Substring(0, slash);
            var anchorId = anchorRef.Substring(slash + 1);
            int index = EditUtil.IndexOfObject(room, objectId);
            if (index < 0) throw new EditException("unknown_target", "找不到物件: " + objectId);
            if (EditUtil.IndexOfAnchor(room.Objects[index], anchorId) < 0)
                throw new EditException("unknown_target", "找不到锚点: " + anchorId);
        }

        private static void ValidateSets(ObjectDef owner, Dictionary<string, string> sets)
        {
            if (sets == null) return;
            foreach (var pair in sets)
            {
                List<string> allowed;
                if (pair.Key == null || pair.Value == null || owner.States == null
                    || !owner.States.TryGetValue(pair.Key, out allowed)
                    || !EditUtil.Contains(allowed, pair.Value))
                    throw new EditException("invalid_state", "状态 " + pair.Key + " 不允许取值 " + pair.Value);
            }
        }
    }

    public sealed class RemoveAffordance : IEditCommand
    {
        private readonly string _objectId;
        private readonly string _verb;
        private AffordanceDef _previous;
        private int _index;

        public RemoveAffordance(string objectId, string verb)
        {
            _objectId = objectId;
            _verb = verb;
        }

        public string Name => "Remove affordance";

        public void Apply(RoomDefinition room)
        {
            var obj = EditUtil.FindObject(room, _objectId);
            int index = EditUtil.IndexOfAffordance(obj, _verb);
            if (index < 0) throw new EditException("unknown_target", "找不到 affordance: " + _verb);

            _index = index;
            _previous = RoomCloner.Affordance(obj.Affordances[index]);
            obj.Affordances.RemoveAt(index);
        }

        public void Revert(RoomDefinition room)
        {
            var obj = EditUtil.FindObject(room, _objectId);
            if (obj.Affordances == null) obj.Affordances = new List<AffordanceDef>();
            obj.Affordances.Insert(_index, RoomCloner.Affordance(_previous));
        }
    }

    public sealed class SetStateDefinition : IEditCommand
    {
        private readonly string _objectId;
        private readonly string _key;
        private readonly List<string> _values;
        private bool _hadKey;
        private bool _statesWereNull;
        private List<string> _previous;

        public SetStateDefinition(string objectId, string key, List<string> values)
        {
            _objectId = objectId;
            _key = key;
            _values = values;
        }

        public string Name => "Set state definition";

        public void Apply(RoomDefinition room)
        {
            var obj = EditUtil.FindObject(room, _objectId);
            if (string.IsNullOrEmpty(_key))
                throw new EditException("invalid_argument", "状态键不能为空");
            if (_values == null)
                throw new EditException("invalid_argument", "状态取值列表不能为空");
            foreach (var value in _values)
                if (value == null)
                    throw new EditException("invalid_argument", "状态取值不能为空");

            List<string> existing = null;
            _hadKey = obj.States != null && obj.States.TryGetValue(_key, out existing);
            _previous = _hadKey ? RoomCloner.Strings(existing) : null;

            if (_hadKey)
            {
                string current;
                if (obj.State != null && obj.State.TryGetValue(_key, out current)
                    && !EditUtil.Contains(_values, current))
                    throw new EditException("referenced", "初始状态仍使用取值 " + current);

                if (obj.Affordances != null)
                    foreach (var affordance in obj.Affordances)
                    {
                        if (affordance == null || affordance.Sets == null) continue;
                        string value;
                        if (affordance.Sets.TryGetValue(_key, out value) && !EditUtil.Contains(_values, value))
                            throw new EditException("referenced", "affordance " + affordance.Verb + " 仍使用取值 " + value);
                    }
            }

            _statesWereNull = obj.States == null;
            if (obj.States == null) obj.States = new Dictionary<string, List<string>>();
            obj.States[_key] = RoomCloner.Strings(_values);
        }

        public void Revert(RoomDefinition room)
        {
            var obj = EditUtil.FindObject(room, _objectId);
            if (_hadKey) obj.States[_key] = RoomCloner.Strings(_previous);
            else obj.States.Remove(_key);
            if (_statesWereNull && obj.States.Count == 0) obj.States = null;
        }
    }

    public sealed class SetInitialState : IEditCommand
    {
        private readonly string _objectId;
        private readonly string _key;
        private readonly string _value;
        private bool _hadValue;
        private bool _stateWasNull;
        private string _previous;

        public SetInitialState(string objectId, string key, string value)
        {
            _objectId = objectId;
            _key = key;
            _value = value;
        }

        public string Name => "Set initial state";

        public void Apply(RoomDefinition room)
        {
            var obj = EditUtil.FindObject(room, _objectId);

            List<string> allowed;
            if (obj.States == null || !obj.States.TryGetValue(_key, out allowed))
                throw new EditException("unknown_target", "找不到状态键: " + _key);
            if (_value == null || !EditUtil.Contains(allowed, _value))
                throw new EditException("invalid_argument", "状态 " + _key + " 不允许取值 " + _value);

            _stateWasNull = obj.State == null;
            _hadValue = obj.State != null && obj.State.TryGetValue(_key, out _previous);
            if (_stateWasNull) _previous = null;

            if (obj.State == null) obj.State = new Dictionary<string, string>();
            obj.State[_key] = _value;
        }

        public void Revert(RoomDefinition room)
        {
            var obj = EditUtil.FindObject(room, _objectId);
            if (_hadValue) obj.State[_key] = _previous;
            else obj.State.Remove(_key);
            if (_stateWasNull && obj.State.Count == 0) obj.State = null;
        }
    }

    /// <summary>Inserts or replaces a camera by id. Setting primary clears the flag on every other camera.</summary>
    public sealed class SetCamera : IEditCommand
    {
        private readonly CameraDef _camera;
        private List<CameraDef> _previous;
        private bool _camerasWereNull;

        public SetCamera(CameraDef camera) { _camera = camera; }

        public string Name => "Set camera";

        public void Apply(RoomDefinition room)
        {
            if (_camera == null || string.IsNullOrWhiteSpace(_camera.Id))
                throw new EditException("invalid_argument", "机位必须带有 id");
            if (EditUtil.IndexOfZone(room, _camera.Id) >= 0 || EditUtil.IndexOfObject(room, _camera.Id) >= 0)
                throw new EditException("duplicate_id", "机位 id 与 zone/object id 冲突: " + _camera.Id);
            var problems = RoomValidator.ValidateCamera(_camera);
            if (problems.Count > 0)
                throw new EditException("invalid_argument", string.Join("; ", problems));

            _camerasWereNull = room.Cameras == null;
            _previous = RoomCloner.Cameras(room.Cameras);
            if (room.Cameras == null) room.Cameras = new List<CameraDef>();

            int index = IndexOf(room, _camera.Id);
            var copy = RoomCloner.Camera(_camera);
            if (index >= 0) room.Cameras[index] = copy;
            else room.Cameras.Add(copy);

            if (copy.Primary == true)
                foreach (var camera in room.Cameras)
                    if (camera != null && !ReferenceEquals(camera, copy)) camera.Primary = false;
        }

        public void Revert(RoomDefinition room)
        {
            room.Cameras = _camerasWereNull ? null : RoomCloner.Cameras(_previous);
        }

        internal static int IndexOf(RoomDefinition room, string id)
        {
            if (room.Cameras == null) return -1;
            for (int i = 0; i < room.Cameras.Count; i++)
                if (room.Cameras[i] != null && room.Cameras[i].Id == id) return i;
            return -1;
        }

        internal static int PrimaryIndex(RoomDefinition room)
        {
            if (room.Cameras == null || room.Cameras.Count == 0) return -1;
            for (int i = 0; i < room.Cameras.Count; i++)
                if (room.Cameras[i] != null && room.Cameras[i].Primary == true) return i;
            return 0;
        }
    }

    /// <summary>Removes the primary camera, or the camera with the given id.</summary>
    public sealed class RemoveCamera : IEditCommand
    {
        private readonly string _id;
        private List<CameraDef> _previous;

        public RemoveCamera() { }
        public RemoveCamera(string id) { _id = id; }

        public string Name => "Remove camera";

        public void Apply(RoomDefinition room)
        {
            int index = _id == null ? SetCamera.PrimaryIndex(room) : SetCamera.IndexOf(room, _id);
            if (index < 0)
                throw new EditException("unknown_target", _id == null ? "房间没有主镜头" : "找不到机位: " + _id);

            _previous = RoomCloner.Cameras(room.Cameras);
            room.Cameras.RemoveAt(index);
        }

        public void Revert(RoomDefinition room)
        {
            room.Cameras = RoomCloner.Cameras(_previous);
        }
    }

    public sealed class SetStart : IEditCommand
    {
        private readonly StartDef _start;
        private StartDef _previous;

        public SetStart(StartDef start) { _start = start; }

        public string Name => "Set start";

        public void Apply(RoomDefinition room)
        {
            if (_start != null)
            {
                if (!string.IsNullOrEmpty(_start.Anchor))
                {
                    int slash = _start.Anchor.IndexOf('/');
                    if (slash < 0) throw new EditException("unknown_target", "起始锚点必须写成 object/anchor: " + _start.Anchor);
                    var objectId = _start.Anchor.Substring(0, slash);
                    var anchorId = _start.Anchor.Substring(slash + 1);
                    int index = EditUtil.IndexOfObject(room, objectId);
                    if (index < 0) throw new EditException("unknown_target", "找不到物件: " + objectId);
                    if (EditUtil.IndexOfAnchor(room.Objects[index], anchorId) < 0)
                        throw new EditException("unknown_target", "找不到锚点: " + anchorId);
                }

                if (!string.IsNullOrEmpty(_start.Zone) && EditUtil.IndexOfZone(room, _start.Zone) < 0)
                    throw new EditException("unknown_target", "找不到区域: " + _start.Zone);
            }

            _previous = RoomCloner.Start(room.Start);
            room.Start = RoomCloner.Start(_start);
        }

        public void Revert(RoomDefinition room)
        {
            room.Start = RoomCloner.Start(_previous);
        }
    }
}
