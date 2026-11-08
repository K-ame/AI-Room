using System;
using System.Collections.Generic;
using AIRoom.Core;

namespace AIRoom.Presentation
{
    public enum SnapshotEventKind
    {
        SegmentStarted,
        SegmentFinished,
        GazeChanged,
        ObjectStateChanged
    }

    /// <summary>One change observed between two Host snapshots.</summary>
    public sealed class SnapshotEvent
    {
        public SnapshotEventKind Kind { get; private set; }
        public Segment Segment { get; private set; }
        /// <summary>Timing of the segment this event belongs to; null when the snapshot had no active segment.</summary>
        public ActiveSegment Active { get; private set; }
        public string Gaze { get; private set; }
        public string ObjectId { get; private set; }
        public string Key { get; private set; }
        public string Value { get; private set; }

        internal static SnapshotEvent SegmentEvent(SnapshotEventKind kind, Segment segment, ActiveSegment active)
        {
            return new SnapshotEvent { Kind = kind, Segment = segment, Active = active };
        }

        internal static SnapshotEvent GazeChanged(string gaze)
        {
            return new SnapshotEvent { Kind = SnapshotEventKind.GazeChanged, Gaze = gaze };
        }

        internal static SnapshotEvent State(string objectId, string key, string value)
        {
            return new SnapshotEvent
            {
                Kind = SnapshotEventKind.ObjectStateChanged,
                ObjectId = objectId,
                Key = key,
                Value = value
            };
        }
    }

    /// <summary>
    /// Turns successive <see cref="WorldSnapshot"/> polls into the listener-style events the presentation
    /// layer understands. The player is a separate process and cannot subscribe to Core's IWorldListener,
    /// so a 4 Hz snapshot diff is the only contract available (host-api.md: GET /state is read-only and
    /// GET /events carries only informational events).
    ///
    /// The first snapshot only seeds the baseline: opening the player mid-segment must not replay cues for
    /// things that happened before it started. Timestamps are supplied by the caller (observation time),
    /// so the same snapshots at the same times always produce the same events.
    /// </summary>
    public sealed class SnapshotEventFeed
    {
        private bool _primed;
        private string _segmentSignature;
        private Segment _segment;
        private ActiveSegment _active;
        private string _gaze;
        private readonly Dictionary<string, string> _states =
            new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>Detects what changed since the previous call; returns an empty list on the first call.</summary>
        public List<SnapshotEvent> Update(WorldSnapshot snapshot)
        {
            var events = new List<SnapshotEvent>();
            if (snapshot == null) return events;

            ActiveSegment current = snapshot.Current;
            Segment segment = current == null ? null : current.Segment;
            string signature = Signature(current, segment);

            if (!_primed)
            {
                _primed = true;
                Remember(current, segment, signature);
                _gaze = snapshot.Self == null ? null : snapshot.Self.Gaze;
                SeedStates(snapshot.ObjectStates);
                return events;
            }

            if (!string.Equals(signature, _segmentSignature, StringComparison.Ordinal))
            {
                if (_segment != null)
                    events.Add(SnapshotEvent.SegmentEvent(SnapshotEventKind.SegmentFinished, _segment, _active));
                if (segment != null)
                    events.Add(SnapshotEvent.SegmentEvent(SnapshotEventKind.SegmentStarted, segment, current));
                Remember(current, segment, signature);
            }

            string gaze = snapshot.Self == null ? null : snapshot.Self.Gaze;
            if (!Same(gaze, _gaze))
            {
                events.Add(SnapshotEvent.GazeChanged(gaze));
                _gaze = gaze;
            }

            DiffStates(snapshot.ObjectStates, events);
            return events;
        }

        private void Remember(ActiveSegment active, Segment segment, string signature)
        {
            _active = active;
            _segment = segment;
            _segmentSignature = signature;
        }

        /// <summary>
        /// Identity of the running segment for polling. Start ticks separate consecutive segments; the
        /// remaining fields cover a resumed state whose snapshot reuses a start time but changed shape.
        /// </summary>
        private static string Signature(ActiveSegment active, Segment segment)
        {
            if (active == null || segment == null) return null;
            return active.Start.Ticks + "|" + segment.Kind + "|" + segment.StepType + "|" +
                   segment.Verb + "|" + segment.ObjectId + "|" + segment.Emotion + "|" +
                   segment.Gaze + "|" + segment.SayText + "|" + segment.ToAnchorKey + "|" +
                   segment.ToPosture;
        }

        private void SeedStates(Dictionary<string, Dictionary<string, string>> states)
        {
            _states.Clear();
            if (states == null) return;
            foreach (var pair in states)
            {
                if (pair.Value == null) continue;
                foreach (var value in pair.Value)
                    _states[StateKey(pair.Key, value.Key)] = value.Value;
            }
        }

        /// <summary>
        /// Emits one event per changed or newly added value. Removed keys have no cue form in the spec and are
        /// only dropped from the baseline. Keys are visited in sorted order so a poll with several changes
        /// produces a stable event order.
        /// </summary>
        private void DiffStates(Dictionary<string, Dictionary<string, string>> states, List<SnapshotEvent> events)
        {
            var changed = new List<SnapshotEvent>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            if (states != null)
            {
                foreach (var pair in states)
                {
                    if (pair.Value == null) continue;
                    foreach (var value in pair.Value)
                    {
                        string key = StateKey(pair.Key, value.Key);
                        seen.Add(key);
                        string previous;
                        if (_states.TryGetValue(key, out previous) && Same(previous, value.Value)) continue;
                        _states[key] = value.Value;
                        changed.Add(SnapshotEvent.State(pair.Key, value.Key, value.Value));
                    }
                }
            }

            if (_states.Count != seen.Count)
            {
                var removed = new List<string>();
                foreach (string key in _states.Keys)
                    if (!seen.Contains(key)) removed.Add(key);
                foreach (string key in removed) _states.Remove(key);
            }

            changed.Sort(CompareStateEvents);
            events.AddRange(changed);
        }

        private static int CompareStateEvents(SnapshotEvent left, SnapshotEvent right)
        {
            int compare = string.CompareOrdinal(left.ObjectId, right.ObjectId);
            return compare != 0 ? compare : string.CompareOrdinal(left.Key, right.Key);
        }

        private static string StateKey(string objectId, string key)
        {
            return (objectId ?? string.Empty) + "\n" + (key ?? string.Empty);
        }

        private static bool Same(string left, string right)
        {
            return string.Equals(left, right, StringComparison.Ordinal);
        }
    }
}
