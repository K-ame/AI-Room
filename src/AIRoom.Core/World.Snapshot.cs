using System;
using System.Collections.Generic;

namespace AIRoom.Core
{
    public sealed partial class World
    {
        // -----------------------------------------------------------------
        // Snapshot (spec section 11)
        // -----------------------------------------------------------------

        /// <summary>Returns a deep copy of the current state (after advancing to the clock's now).</summary>
        public WorldSnapshot ExportSnapshot()
        {
            var notes = new List<Action>();
            WorldSnapshot snapshot;
            lock (_lock)
            {
                var now = _clock.Now;
                AdvanceTo(now, notes);
                snapshot = new WorldSnapshot
                {
                    Schema = SnapshotSchemas.Current,
                    RoomId = _room.Id,
                    Revision = _revision,
                    // AdvanceTo only moves the internal cursor to now while idle; during an active segment it
                    // keeps the segment's start so the next segment can follow R-TIME-1. The snapshot still
                    // describes the world at "now", and playback uses this field to place clips and animation time.
                    Cursor = _studio == null ? now : _cursor,
                    Self = CloneSelf(_self),
                    ObjectStates = CloneStates(_objectStates),
                    Queue = CloneSteps(_queue),
                    Pending = CloneSegments(_pending),
                    Current = CloneActive(_current),
                    ObserverPresent = _observerPresent,
                    ObserverSince = _observerSince,
                    LastCameraApproach = _lastCameraApproach,
                    LastDaypart = _lastDaypart,
                    Log = CloneLog(_log.All())
                };
            }
            Dispatch(notes);
            return snapshot;
        }

        /// <summary>Replaces the current state with the snapshot (which must be from the same room).</summary>
        public void ImportSnapshot(WorldSnapshot snapshot)
        {
            if (_studio != null) throw new InvalidOperationException("A studio requires its own checkpoint.");
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
            if (!string.Equals(snapshot.RoomId, _room.Id, StringComparison.Ordinal))
                throw new ArgumentException("快照来自另一个房间: " + snapshot.RoomId, nameof(snapshot));
            if (snapshot.Schema != null
                && !string.Equals(snapshot.Schema, SnapshotSchemas.Current, StringComparison.Ordinal))
                throw new ArgumentException("不支持的快照 schema: " + snapshot.Schema, nameof(snapshot));

            lock (_lock)
            {
                _self = CloneSelf(snapshot.Self) ?? new SelfState { Posture = "standing" };
                _objectStates = CloneStates(snapshot.ObjectStates) ?? InitialObjectStates(_room);
                _queue = CloneSteps(snapshot.Queue);
                _pending = CloneSegments(snapshot.Pending);
                _current = CloneActive(snapshot.Current);
                _cursor = snapshot.Cursor;
                _revision = snapshot.Revision;
                _observerPresent = snapshot.ObserverPresent;
                _observerSince = snapshot.ObserverSince;
                _lastCameraApproach = snapshot.LastCameraApproach;
                _lastDaypart = snapshot.LastDaypart;
                _log.Load(CloneLog(snapshot.Log));
            }
        }

        private static SelfState CloneSelf(SelfState self)
        {
            if (self == null) return null;
            return new SelfState
            {
                AnchorKey = self.AnchorKey,
                Zone = self.Zone,
                Pos = CopyPos(self.Pos),
                Posture = self.Posture,
                LastEmotion = self.LastEmotion,
                LastEmotionIntensity = self.LastEmotionIntensity,
                LastEmotionAt = self.LastEmotionAt,
                LastSayText = self.LastSayText,
                LastSayAt = self.LastSayAt,
                Gaze = self.Gaze
            };
        }

        private static Segment CloneSegment(Segment seg)
        {
            if (seg == null) return null;
            return new Segment
            {
                Kind = seg.Kind,
                StepType = seg.StepType,
                Verb = seg.Verb,
                ObjectId = seg.ObjectId,
                Label = seg.Label,
                Seconds = seg.Seconds,
                Interruptible = seg.Interruptible,
                Silent = seg.Silent,
                StepMinutes = seg.StepMinutes,
                HasPose = seg.HasPose,
                ToAnchorKey = seg.ToAnchorKey,
                ToZone = seg.ToZone,
                ToPos = CopyPos(seg.ToPos),
                ToPosture = seg.ToPosture,
                SetsObject = seg.SetsObject,
                Sets = CopyDictionary(seg.Sets),
                Emotion = seg.Emotion,
                Intensity = seg.Intensity,
                SayText = seg.SayText,
                Gaze = seg.Gaze,
                MarksCameraApproach = seg.MarksCameraApproach
            };
        }

        private static List<Segment> CloneSegments(List<Segment> segments)
        {
            var copy = new List<Segment>();
            if (segments == null) return copy;
            foreach (var seg in segments) copy.Add(CloneSegment(seg));
            return copy;
        }

        private static ActiveSegment CloneActive(ActiveSegment active)
        {
            if (active == null) return null;
            return new ActiveSegment
            {
                Segment = CloneSegment(active.Segment),
                Start = active.Start,
                End = active.End
            };
        }

        private static PlanStep CloneStep(PlanStep step)
        {
            if (step == null) return null;
            return new PlanStep
            {
                Type = step.Type,
                Target = step.Target,
                Object = step.Object,
                Verb = step.Verb,
                DurationMin = step.DurationMin,
                Posture = step.Posture,
                At = step.At,
                HoldS = step.HoldS,
                Emotion = step.Emotion,
                Intensity = step.Intensity,
                Symbol = step.Symbol,
                Text = step.Text
            };
        }

        private static List<PlanStep> CloneSteps(List<PlanStep> steps)
        {
            var copy = new List<PlanStep>();
            if (steps == null) return copy;
            foreach (var step in steps) copy.Add(CloneStep(step));
            return copy;
        }

        private static Dictionary<string, Dictionary<string, string>> CloneStates(
            Dictionary<string, Dictionary<string, string>> states)
        {
            var copy = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
            if (states == null) return copy;
            foreach (var kv in states)
                copy[kv.Key] = kv.Value == null
                    ? new Dictionary<string, string>(StringComparer.Ordinal)
                    : new Dictionary<string, string>(kv.Value, StringComparer.Ordinal);
            return copy;
        }

        private static List<LifeLogEntry> CloneLog(List<LifeLogEntry> entries)
        {
            var copy = new List<LifeLogEntry>();
            if (entries == null) return copy;
            foreach (var entry in entries)
            {
                if (entry == null) continue;
                copy.Add(new LifeLogEntry { At = entry.At, Kind = entry.Kind, Text = entry.Text });
            }
            return copy;
        }
    }
}
