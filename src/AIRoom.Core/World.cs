using System;
using System.Collections.Generic;
using System.Globalization;

namespace AIRoom.Core
{
    /// <summary>
    /// The engine-independent room simulation. Normative behavior: docs/spec/world-core.md.
    /// Executable specification: tests/AIRoom.Tests (W-* tests).
    ///
    /// All public members are thread-safe (one lock). Listener notifications are queued
    /// under the lock and dispatched after it is released, in the order they happened
    /// (R-CORE-2, R-CORE-3, section 13).
    /// </summary>
    public sealed partial class World
    {
        private readonly object _lock = new object();
        private readonly RoomDefinition _room;
        private readonly WorldConfig _config;
        private readonly IClock _clock;
        private readonly LifeLog _log;
        private readonly WorldText _text;
        private readonly List<IWorldListener> _listeners = new List<IWorldListener>();
        private readonly List<WorldEvent> _events = new List<WorldEvent>();
        private readonly Dictionary<string, PlanResult> _planResults = new Dictionary<string, PlanResult>(StringComparer.Ordinal);
        private readonly Queue<string> _planResultOrder = new Queue<string>();
        private const int MaxCachedPlanResults = 64;

        private EventGate _gate;
        private SelfState _self;
        private Dictionary<string, Dictionary<string, string>> _objectStates;
        private List<PlanStep> _queue = new List<PlanStep>();
        private List<Segment> _pending = new List<Segment>();
        private ActiveSegment _current;
        private DateTime _cursor;
        private bool _observerPresent;
        private DateTime _observerSince;
        private DateTime? _lastCameraApproach;
        private string _lastDaypart;
        private long _revision;

        /// <summary>Spec section 12. Throws <see cref="ArgumentException"/> when <see cref="RoomValidator"/> reports problems.</summary>
        public World(RoomDefinition room, WorldConfig config = null, IClock clock = null)
        {
            var problems = RoomValidator.Validate(room);
            if (problems.Count > 0)
                throw new ArgumentException("房间存在问题: " + string.Join("; ", problems));

            _room = room;
            _config = config ?? new WorldConfig();
            _clock = clock ?? new SystemClock();
            _log = new LifeLog(_config.LogCapacity);
            _text = WorldText.Create(_config.Locale);
            _gate = new EventGate(_config.EventMinIntervalMin, _config.EventMaxPerHour);

            var now = _clock.Now;
            _cursor = now;
            _self = InitialSelf(room);
            _objectStates = InitialObjectStates(room);
            _lastDaypart = DaypartOf(now.Hour);
        }

        public RoomDefinition Room
        {
            get { return _room; }
        }

        public WorldConfig Config
        {
            get { return _config; }
        }

        /// <summary>Tool room_observe. Spec section 9.</summary>
        public ObserveResult Observe()
        {
            var notes = new List<Action>();
            ObserveResult result;
            lock (_lock)
            {
                var now = _clock.Now;
                AdvanceTo(now, notes);
                result = BuildObserve(now);
            }
            Dispatch(notes);
            return result;
        }

        /// <summary>Tool room_plan. Spec sections 5 and 6. Atomic: any rejected step rejects the whole plan.</summary>
        public PlanResult Plan(PlanRequest request)
        {
            var notes = new List<Action>();
            PlanResult result;
            lock (_lock)
            {
                var now = _clock.Now;
                AdvanceTo(now, notes);
                if (_studio == null) result = PlanCore(request, now, notes);
                else
                {
                    result = new PlanResult { Revision = _revision };
                    result.Rejected.Add(Reject(-1, Reasons.InvalidParam, "studio_session"));
                }
            }
            Dispatch(notes);
            return result;
        }

        /// <summary>Tool room_log. Spec section 7 (agent notes).</summary>
        public void Log(string text)
        {
            var notes = new List<Action>();
            lock (_lock)
            {
                var now = _clock.Now;
                AdvanceTo(now, notes);
                var trimmed = text == null ? null : text.Trim();
                if (!string.IsNullOrEmpty(trimmed))
                {
                    if (trimmed.Length > _config.MaxTextLength) trimmed = trimmed.Substring(0, _config.MaxTextLength);
                    _log.Add(now, "agent", trimmed);
                    BumpRevision();
                }
            }
            Dispatch(notes);
        }

        /// <summary>Spec section 10. Ignored in bystander mode.</summary>
        public void SetObserverPresent(bool present)
        {
            var notes = new List<Action>();
            lock (_lock)
            {
                var now = _clock.Now;
                AdvanceTo(now, notes);
                if (!_config.BystanderMode && _observerPresent != present)
                {
                    _observerPresent = present;
                    if (present) _observerSince = now;
                    _log.Add(now, "auto", present ? _text.ObserverArrived : _text.ObserverLeft);
                    AddEvent(MakeEvent(present ? EventNames.ObserverArrived : EventNames.ObserverLeft, now));
                    BumpRevision();
                    NotifyObserver(notes, present);
                }
            }
            Dispatch(notes);
        }

        /// <summary>Advances the simulation to the clock's current time (spec section 4).</summary>
        public void Tick()
        {
            var notes = new List<Action>();
            lock (_lock)
            {
                AdvanceTo(_clock.Now, notes);
            }
            Dispatch(notes);
        }

        /// <summary>Takes and clears pending events, passed through the throttle (spec section 8).</summary>
        public List<WorldEvent> DrainEvents()
        {
            var notes = new List<Action>();
            List<WorldEvent> result;
            lock (_lock)
            {
                AdvanceTo(_clock.Now, notes);
                var pending = new List<WorldEvent>(_events);
                _events.Clear();
                result = _gate.Filter(pending);
            }
            Dispatch(notes);
            return result;
        }

        public void AddListener(IWorldListener listener)
        {
            if (listener == null) return;
            lock (_lock) _listeners.Add(listener);
        }

        public void RemoveListener(IWorldListener listener)
        {
            if (listener == null) return;
            lock (_lock) _listeners.Remove(listener);
        }

        // -----------------------------------------------------------------
        // Time advance (spec section 4)
        // -----------------------------------------------------------------

        private void AdvanceTo(DateTime now, List<Action> notes)
        {
            if (now < _cursor) return;                       // clock went backwards: ignore
            if (_studio != null)
            {
                AdvanceStudio(now, notes);
                CheckDaypart(now);
                return;
            }

            int guard = 0;
            while (guard++ < 10000)
            {
                if (_current == null)
                {
                    if (_pending.Count == 0)
                    {
                        if (_queue.Count == 0) break;
                        var step = _queue[0];
                        _queue.RemoveAt(0);
                        Expand(step, _cursor);
                        continue;
                    }

                    var seg = _pending[0];
                    _pending.RemoveAt(0);
                    _current = new ActiveSegment
                    {
                        Segment = seg,
                        Start = _cursor,
                        End = _cursor.AddSeconds(seg.Seconds)
                    };
                    ApplySegmentStart(_current, notes);
                    continue;
                }

                if (_current.End <= now)
                {
                    _cursor = _current.End;
                    var finished = _current;
                    _current = null;
                    FinishSegment(finished, false, notes);
                    continue;
                }

                break;
            }

            if (_current == null) _cursor = now;             // R-TIME-3
            CheckDaypart(now);
        }

        private void ApplySegmentStart(ActiveSegment active, List<Action> notes)
        {
            var seg = active.Segment;
            if (seg.Kind != SegKinds.Travel && seg.HasPose) ApplyPose(seg);

            bool gazeChanged = false;
            if (seg.Gaze != null)
            {
                _self.Gaze = seg.Gaze;
                gazeChanged = true;
            }
            if (seg.MarksCameraApproach) _lastCameraApproach = active.Start;
            BumpRevision();

            NotifySegmentStarted(notes, active);
            if (gazeChanged) NotifyGazeChanged(notes, _self.Gaze);
        }

        private void FinishSegment(ActiveSegment active, bool interrupted, List<Action> notes)
        {
            var seg = active.Segment;
            if (seg.Kind == SegKinds.Travel && seg.HasPose) ApplyPose(seg);

            if (!interrupted)
            {
                if (seg.Kind == SegKinds.Use)
                {
                    ApplySets(seg, notes);
                    _log.Add(active.End, "auto",
                        _text.UseCompleted(seg.Verb, seg.Label, Num(seg.StepMinutes)));
                }
                else if (seg.Kind == SegKinds.Idle)
                {
                    _log.Add(active.End, "auto",
                        _text.IdleCompleted(seg.Label, _text.PostureWord(_self.Posture), Num(seg.StepMinutes)));
                }
                else if (seg.Kind == SegKinds.Travel)
                {
                    if (!seg.Silent) _log.Add(active.End, "auto", _text.WalkedTo(seg.Label));
                }
                else if (seg.Kind == SegKinds.Look)
                {
                    if (seg.Gaze == "observer") _log.Add(active.End, "auto", _text.LookedAtObserver);
                }
                else if (seg.Kind == SegKinds.Emote)
                {
                    _self.LastEmotion = seg.Emotion;
                    _self.LastEmotionIntensity = seg.Intensity;
                    _self.LastEmotionAt = active.End;
                    _log.Add(active.End, "auto", _text.Mood(seg.Emotion));
                }
                else if (seg.Kind == SegKinds.Say)
                {
                    _self.LastSayText = seg.SayText;
                    _self.LastSayAt = active.End;
                    _log.Add(active.End, "auto", _text.Said(seg.SayText));
                }
                else if (seg.Kind == SegKinds.ApproachHold)
                {
                    _log.Add(active.End, "auto", _text.Approached(Num(seg.Seconds)));
                }
            }
            else
            {
                if (seg.Kind == SegKinds.Use || seg.Kind == SegKinds.Idle)
                    _log.Add(active.End, "auto", _text.Interrupted(seg.Verb));
            }
            BumpRevision();

            bool gazeCleared = false;
            if (seg.Gaze != null && _self.Gaze != null)
            {
                _self.Gaze = null;
                gazeCleared = true;
            }

            if (gazeCleared) NotifyGazeChanged(notes, null);
            NotifySegmentFinished(notes, active, interrupted);

            if (!interrupted && _queue.Count == 0 && _pending.Count == 0)
                AddEvent(MakeEvent(EventNames.ActivityFinished, active.End));
        }

        private void InterruptCurrent(DateTime now, List<Action> notes)
        {
            var active = new ActiveSegment
            {
                Segment = _current.Segment,
                Start = _current.Start,
                End = now
            };
            _current = null;
            _cursor = now;
            FinishSegment(active, true, notes);
        }

        /// <summary>
        /// Ends the current plan where it stands: the active segment is interrupted without applying
        /// its effects, queued and pending segments are dropped, and the world clock moves to now.
        /// The Host calls this after restoring a snapshot, so a restarted world continues from the
        /// local time instead of replaying the plan it missed while it was not running (R-TIME-4).
        /// </summary>
        public void AbandonPlan()
        {
            if (_studio != null) throw new InvalidOperationException("Use the studio abandon decision.");
            var notes = new List<Action>();
            lock (_lock)
            {
                var now = _clock.Now;
                if (_current != null)
                {
                    var active = new ActiveSegment
                    {
                        Segment = _current.Segment,
                        Start = _current.Start,
                        End = now
                    };
                    _current = null;
                    FinishSegment(active, true, notes);
                }
                _pending.Clear();
                _queue.Clear();
                _cursor = now;
                CheckDaypart(now);
            }
            Dispatch(notes);
        }

        private void ApplySets(Segment seg, List<Action> notes)
        {
            if (seg.Sets == null || seg.Sets.Count == 0) return;
            Dictionary<string, string> state;
            if (seg.SetsObject == null || !_objectStates.TryGetValue(seg.SetsObject, out state))
            {
                state = new Dictionary<string, string>(StringComparer.Ordinal);
                if (seg.SetsObject != null) _objectStates[seg.SetsObject] = state;
            }
            foreach (var kv in seg.Sets)
            {
                state[kv.Key] = kv.Value;
                NotifyObjectStateChanged(notes, seg.SetsObject, kv.Key, kv.Value);
            }
        }

        private void ApplyPose(Segment seg)
        {
            _self.AnchorKey = seg.ToAnchorKey;
            _self.Zone = seg.ToZone;
            _self.Pos = CopyPos(seg.ToPos);
            if (seg.ToPosture != null) _self.Posture = seg.ToPosture;
        }

        private void CheckDaypart(DateTime now)
        {
            var daypart = DaypartOf(now.Hour);
            if (daypart == _lastDaypart) return;
            _lastDaypart = daypart;
            BumpRevision();
            var ev = MakeEvent(EventNames.DaypartChanged, now);
            ev.Digest["daypart"] = daypart;
            AddEvent(ev);
        }

        /// <summary>Marks a change the Agent could notice. Passing time alone does not bump it.</summary>
        private void BumpRevision()
        {
            _revision++;
        }

        // -----------------------------------------------------------------
        // Events (spec section 8)
        // -----------------------------------------------------------------

        private void AddEvent(WorldEvent ev)
        {
            _events.Add(ev);
            while (_events.Count > 200) _events.RemoveAt(0);
        }

        private WorldEvent MakeEvent(string name, DateTime at)
        {
            var digest = new Dictionary<string, object>();
            digest["self"] = new Dictionary<string, object>
            {
                { "at", AtOf(_self) },
                { "activity", CurrentVerb() }
            };
            if (!_config.BystanderMode)
                digest["observer"] = new Dictionary<string, object> { { "present", _observerPresent } };
            return new WorldEvent { Event = name, At = at, Digest = digest };
        }

        private string CurrentVerb()
        {
            return _current == null ? "idle" : ActivityVerb(_current.Segment);
        }

        // -----------------------------------------------------------------
        // Listener dispatch (R-CORE-3, section 13)
        // -----------------------------------------------------------------

        private static void Dispatch(List<Action> notes)
        {
            if (notes == null) return;
            for (int i = 0; i < notes.Count; i++) notes[i]();
        }

        private void NotifySegmentStarted(List<Action> notes, ActiveSegment active)
        {
            if (_listeners.Count == 0) return;
            var listeners = _listeners.ToArray();
            var segment = CloneActive(active);
            var self = CloneSelf(_self);
            notes.Add(delegate
            {
                foreach (var l in listeners) l.OnSegmentStarted(CloneActive(segment), CloneSelf(self));
            });
        }

        private void NotifySegmentFinished(List<Action> notes, ActiveSegment active, bool interrupted)
        {
            if (_listeners.Count == 0) return;
            var listeners = _listeners.ToArray();
            var segment = CloneActive(active);
            var self = CloneSelf(_self);
            notes.Add(delegate
            {
                foreach (var l in listeners) l.OnSegmentFinished(CloneActive(segment), CloneSelf(self), interrupted);
            });
        }

        private void NotifyObjectStateChanged(List<Action> notes, string objectId, string key, string value)
        {
            if (_listeners.Count == 0) return;
            var listeners = _listeners.ToArray();
            notes.Add(delegate
            {
                foreach (var l in listeners) l.OnObjectStateChanged(objectId, key, value);
            });
        }

        private void NotifyGazeChanged(List<Action> notes, string gaze)
        {
            if (_listeners.Count == 0) return;
            var listeners = _listeners.ToArray();
            notes.Add(delegate
            {
                foreach (var l in listeners) l.OnGazeChanged(gaze);
            });
        }

        private void NotifyObserver(List<Action> notes, bool present)
        {
            if (_listeners.Count == 0) return;
            var listeners = _listeners.ToArray();
            notes.Add(delegate
            {
                foreach (var l in listeners) l.OnObserverChanged(present);
            });
        }

        // -----------------------------------------------------------------
        // Small shared helpers
        // -----------------------------------------------------------------

        private sealed class Pose
        {
            public string Key;
            public string Zone;
            public float[] Pos;
            public string Posture;
        }

        private sealed class Destination
        {
            public string Key;
            public string Zone;
            public float[] Pos;
            public string Label;
            public string Posture;
        }

        private Pose PoseFromSelf()
        {
            return new Pose
            {
                Key = _self.AnchorKey,
                Zone = _self.Zone,
                Pos = CopyPos(_self.Pos),
                Posture = _self.Posture
            };
        }

        private static Pose ApplyPoseEffect(Pose pose, Segment seg)
        {
            if (!seg.HasPose) return pose;
            pose.Key = seg.ToAnchorKey;
            pose.Zone = seg.ToZone;
            pose.Pos = CopyPos(seg.ToPos);
            if (seg.ToPosture != null) pose.Posture = seg.ToPosture;
            return pose;
        }

        private static bool SamePlace(Pose pose, Destination dest)
        {
            if (dest.Key != null) return string.Equals(pose.Key, dest.Key, StringComparison.Ordinal);
            return pose.Key == null && string.Equals(pose.Zone, dest.Zone, StringComparison.Ordinal);
        }

        private double TravelSeconds(Pose from, Destination to)
        {
            if (from.Pos == null || to.Pos == null) return _config.DefaultWalkSeconds;
            double dx = from.Pos[0] - to.Pos[0];
            double dz = from.Pos[1] - to.Pos[1];
            double seconds = Math.Sqrt(dx * dx + dz * dz) / _config.WalkSpeedMps;
            return Math.Max(_config.MinWalkSeconds, seconds);
        }

        private static float[] FloorPos(float[] xyz)
        {
            return xyz == null ? null : new[] { xyz[0], xyz[2] };
        }

        private static float[] CopyPos(float[] pos)
        {
            return pos == null ? null : new[] { pos[0], pos[1] };
        }

        private static string AtOf(SelfState self)
        {
            if (self.AnchorKey != null && self.AnchorKey.StartsWith("camera:", StringComparison.Ordinal))
                return self.AnchorKey.Substring("camera:".Length);
            if (!string.IsNullOrEmpty(self.AnchorKey))
            {
                int slash = self.AnchorKey.IndexOf('/');
                return slash >= 0 ? self.AnchorKey.Substring(0, slash) : self.AnchorKey;
            }
            return self.Zone;
        }

        private static string ActivityVerb(Segment seg)
        {
            if (seg == null) return "idle";
            switch (seg.Kind)
            {
                case SegKinds.Travel: return "go_to";
                case SegKinds.Use: return seg.Verb;
                case SegKinds.Idle: return "idle";
                case SegKinds.Look: return "look";
                case SegKinds.Emote: return "emote";
                case SegKinds.Say: return "say";
                case SegKinds.ApproachHold: return "approach_camera";
                default: return "idle";
            }
        }

        private static string DaypartOf(int hour)
        {
            if (hour >= 5 && hour <= 10) return "morning";
            if (hour >= 11 && hour <= 16) return "afternoon";
            if (hour >= 17 && hour <= 20) return "evening";
            return "night";
        }

        private static string PostureOf(string pose)
        {
            switch ((pose ?? "").Trim().ToLowerInvariant())
            {
                case "sit": return "sitting";
                case "lie": return "lying";
                case "lean": return "leaning";
                default: return "standing";
            }
        }

        private static string Num(double value)
        {
            return Math.Round(value, 1).ToString("0.#", CultureInfo.InvariantCulture);
        }

        private static string FormatLocal(DateTime value)
        {
            return value.ToString("yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture);
        }

        private static string FormatEnd(DateTime end, DateTime now)
        {
            return end.Date == now.Date
                ? end.ToString("HH:mm", CultureInfo.InvariantCulture)
                : end.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);
        }

        private bool IsBusy()
        {
            return _current != null || _pending.Count > 0 || _queue.Count > 0;
        }

        private int ComputeWakeHint(DateTime now)
        {
            if (!IsBusy()) return _config.DefaultWakeHintMin;
            double minutes = (EstimateBusyUntil(now) - now).TotalMinutes;
            int hint = (int)Math.Ceiling(minutes);
            if (hint < _config.MinWakeHintMin) hint = _config.MinWakeHintMin;
            if (hint > _config.MaxWakeHintMin) hint = _config.MaxWakeHintMin;
            return hint;
        }

        private bool CanApproachNow(DateTime now)
        {
            if (_config.BystanderMode) return false;
            var camera = _room.PrimaryCamera();
            if (camera == null || !HasApproachPoint(camera)) return false;
            if (!_observerPresent) return false;
            if (InCameraCooldown(now)) return false;
            return !HasApproachPendingOrRunning();
        }

        private bool InCameraCooldown(DateTime now)
        {
            if (_config.CameraCooldownMin <= 0 || !_lastCameraApproach.HasValue) return false;
            return (now - _lastCameraApproach.Value).TotalMinutes < _config.CameraCooldownMin;
        }

        private bool HasApproachPendingOrRunning()
        {
            if (_current != null && _current.Segment.StepType == StepTypes.ApproachCamera) return true;
            foreach (var seg in _pending)
                if (seg.StepType == StepTypes.ApproachCamera) return true;
            foreach (var step in _queue)
                if (NormalizeType(step.Type) == StepTypes.ApproachCamera) return true;
            return false;
        }

        // -----------------------------------------------------------------
        // Initial state (spec section 12)
        // -----------------------------------------------------------------

        private SelfState InitialSelf(RoomDefinition room)
        {
            var self = new SelfState { Posture = "standing" };
            var start = room.Start;
            if (start != null && !string.IsNullOrEmpty(start.Anchor))
            {
                ObjectDef owner;
                AnchorDef anchor;
                if (TryFindAnchor(start.Anchor, out owner, out anchor))
                {
                    self.AnchorKey = start.Anchor;
                    self.Zone = owner.Zone;
                    self.Pos = FloorPos(anchor.Pos);
                    self.Posture = PostureOf(anchor.Pose);
                }
            }
            else if (start != null && !string.IsNullOrEmpty(start.Zone))
            {
                self.Zone = start.Zone;
            }
            else if (room.Zones != null && room.Zones.Count > 0)
            {
                self.Zone = room.Zones[0].Id;
            }

            if (start != null && !string.IsNullOrWhiteSpace(start.Posture))
            {
                var basePosture = NormalizePosture(start.Posture);
                self.Posture = basePosture != null ? PostureOf(basePosture) : start.Posture.Trim();
            }
            return self;
        }

        private static Dictionary<string, Dictionary<string, string>> InitialObjectStates(RoomDefinition room)
        {
            var states = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
            foreach (var obj in room.Objects ?? new List<ObjectDef>())
            {
                var initial = new Dictionary<string, string>(StringComparer.Ordinal);
                if (obj.State != null)
                    foreach (var kv in obj.State) initial[kv.Key] = kv.Value;
                states[obj.Id] = initial;
            }
            return states;
        }

        // -----------------------------------------------------------------
        // Room lookups
        // -----------------------------------------------------------------

        private ObjectDef FindObject(string id)
        {
            if (id == null) return null;
            foreach (var obj in _room.Objects ?? new List<ObjectDef>())
                if (string.Equals(obj.Id, id, StringComparison.Ordinal)) return obj;
            return null;
        }

        private ZoneDef FindZone(string id)
        {
            if (id == null) return null;
            foreach (var zone in _room.Zones ?? new List<ZoneDef>())
                if (string.Equals(zone.Id, id, StringComparison.Ordinal)) return zone;
            return null;
        }

        private static AffordanceDef FindAffordance(ObjectDef obj, string verb)
        {
            if (obj == null || verb == null) return null;
            foreach (var aff in obj.Affordances ?? new List<AffordanceDef>())
                if (aff.Verb != null && string.Equals(aff.Verb.Trim(), verb.Trim(), StringComparison.OrdinalIgnoreCase))
                    return aff;
            return null;
        }

        private bool TryFindAnchor(string key, out ObjectDef owner, out AnchorDef anchor)
        {
            owner = null;
            anchor = null;
            if (key == null) return false;
            int slash = key.IndexOf('/');
            if (slash <= 0 || slash >= key.Length - 1) return false;
            var objectId = key.Substring(0, slash);
            var anchorId = key.Substring(slash + 1);
            var obj = FindObject(objectId);
            if (obj == null) return false;
            foreach (var a in obj.Anchors ?? new List<AnchorDef>())
                if (string.Equals(a.Id, anchorId, StringComparison.Ordinal))
                {
                    owner = obj;
                    anchor = a;
                    return true;
                }
            return false;
        }

        private string AffordanceAnchorKey(ObjectDef obj, AffordanceDef aff)
        {
            if (string.IsNullOrEmpty(aff.Anchor))
            {
                var anchor = obj.Anchors != null && obj.Anchors.Count > 0 ? obj.Anchors[0] : null;
                return anchor == null ? null : obj.Id + "/" + anchor.Id;
            }
            return aff.Anchor.IndexOf('/') >= 0 ? aff.Anchor : obj.Id + "/" + aff.Anchor;
        }

        private Destination AffordanceDestination(ObjectDef obj, AffordanceDef aff, string label)
        {
            var key = AffordanceAnchorKey(obj, aff);
            ObjectDef owner;
            AnchorDef anchor;
            if (key != null && TryFindAnchor(key, out owner, out anchor))
            {
                return new Destination
                {
                    Key = key,
                    Zone = owner.Zone,
                    Pos = FloorPos(anchor.Pos),
                    Label = label,
                    Posture = PostureOf(anchor.Pose)
                };
            }
            return new Destination
            {
                Key = null,
                Zone = obj.Zone,
                Pos = null,
                Label = label,
                Posture = "standing"
            };
        }

        private static AnchorDef StanceAnchor(ObjectDef obj)
        {
            var anchors = obj.Anchors ?? new List<AnchorDef>();
            foreach (var a in anchors)
            {
                var pose = (a.Pose ?? "").Trim().ToLowerInvariant();
                if (pose == "stand" || pose == "touch") return a;
            }
            return anchors.Count > 0 ? anchors[0] : null;
        }

        private Destination ObjectDestination(ObjectDef obj)
        {
            var label = obj.Label ?? obj.Id;
            var anchor = StanceAnchor(obj);
            if (anchor == null)
                return new Destination { Key = null, Zone = obj.Zone, Pos = null, Label = label, Posture = "standing" };
            return new Destination
            {
                Key = obj.Id + "/" + anchor.Id,
                Zone = obj.Zone,
                Pos = FloorPos(anchor.Pos),
                Label = label,
                Posture = PostureOf(anchor.Pose)
            };
        }

        private Destination CameraDestination(Pose pose)
        {
            var camera = _room.PrimaryCamera();
            if (camera == null) return null;
            return new Destination
            {
                Key = "camera:" + camera.Id,
                Zone = pose.Zone,
                Pos = camera.ApproachAnchor == null ? null : FloorPos(camera.ApproachAnchor.Pos),
                Label = camera.Id,
                Posture = "standing"
            };
        }

        private string CurrentPlaceId(Pose pose)
        {
            if (pose.Key != null && pose.Key.StartsWith("camera:", StringComparison.Ordinal))
                return pose.Key.Substring("camera:".Length);
            if (!string.IsNullOrEmpty(pose.Key))
            {
                int slash = pose.Key.IndexOf('/');
                return slash >= 0 ? pose.Key.Substring(0, slash) : pose.Key;
            }
            return pose.Zone;
        }

        private string CurrentPlaceLabel(Pose pose)
        {
            var id = CurrentPlaceId(pose);
            var obj = FindObject(id);
            if (obj != null) return obj.Label ?? obj.Id;
            var zone = FindZone(id);
            if (zone != null) return zone.Label ?? zone.Id;
            return id ?? "";
        }

        private static string Trim(string value)
        {
            return value == null ? null : value.Trim();
        }

        private static string NormalizeType(string type)
        {
            return type == null ? null : type.Trim().ToLowerInvariant();
        }

        /// <summary>Maps sit/sitting, lie/lying, lean/leaning, stand/standing to the base word, else null.</summary>
        private static string NormalizePosture(string posture)
        {
            switch (NormalizeType(posture))
            {
                case "sit":
                case "sitting": return "sit";
                case "lie":
                case "lying": return "lie";
                case "lean":
                case "leaning": return "lean";
                case "stand":
                case "standing": return "stand";
                default: return null;
            }
        }
    }
}
