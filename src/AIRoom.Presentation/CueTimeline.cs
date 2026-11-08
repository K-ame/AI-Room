using System;
using System.Collections.Generic;
using AIRoom.Core;

namespace AIRoom.Presentation
{
    /// <summary>
    /// One row of the editor cue timeline (performance-layer.md 8.4): declaration order, effective dwell
    /// limits, and whether a higher-priority cue owns the same trigger. Pure and stateless.
    /// </summary>
    public sealed class CueTimelineEntry
    {
        internal CueTimelineEntry(CueDef cue, CameraDef camera, double minDwellS, double maxDwellS,
            bool triggerValid, CueDef overriddenBy, bool travelGated)
        {
            Cue = cue;
            Camera = camera;
            MinDwellS = minDwellS;
            MaxDwellS = maxDwellS;
            TriggerValid = triggerValid;
            OverriddenBy = overriddenBy;
            TravelGated = travelGated;
        }

        public CueDef Cue { get; private set; }
        /// <summary>The target camera, or null when the cue points at an unknown id.</summary>
        public CameraDef Camera { get; private set; }
        public double MinDwellS { get; private set; }
        /// <summary>Positive infinity when the shot only ends on the next qualifying event.</summary>
        public double MaxDwellS { get; private set; }
        /// <summary>False for a cue whose event or trigger fields are malformed.</summary>
        public bool TriggerValid { get; private set; }
        /// <summary>The cue that wins this trigger, when it is a different declaration.</summary>
        public CueDef OverriddenBy { get; private set; }
        /// <summary>True for a travel cue below the director's travel priority floor.</summary>
        public bool TravelGated { get; private set; }

        public bool Playable
        {
            get
            {
                return Cue != null && Camera != null && TriggerValid && OverriddenBy == null && !TravelGated;
            }
        }
    }

    /// <summary>
    /// Builds the static timeline behind the cue editor. Override detection asks <see cref="CueMatcher"/>
    /// with a synthetic event derived from the cue's own trigger, so the timeline and playback share one
    /// matching rule instead of the editor growing a copy (performance-layer.md 8.4 and 8.6).
    /// </summary>
    public static class CueTimeline
    {
        public static IReadOnlyList<CueTimelineEntry> Build(RoomDefinition room)
        {
            var entries = new List<CueTimelineEntry>();
            if (room == null) return entries;

            var matcher = new CueMatcher(room);
            var cameras = new Dictionary<string, CameraDef>(StringComparer.Ordinal);
            foreach (var camera in room.Cameras ?? new List<CameraDef>())
            {
                if (camera == null || string.IsNullOrEmpty(camera.Id) || cameras.ContainsKey(camera.Id)) continue;
                cameras.Add(camera.Id, camera);
            }

            foreach (var cue in room.Cues ?? new List<CueDef>())
            {
                if (cue == null) continue;

                CameraDef camera;
                cameras.TryGetValue(cue.Camera ?? string.Empty, out camera);

                bool travelGated = IsTravelSegmentKey(cue.Segment)
                    && (cue.Priority ?? 0) < CameraDirector.TravelMinPriority;
                int minPriority = travelGated ? CameraDirector.TravelMinPriority : 0;

                CueDef winner;
                bool triggerValid = TryFindWinner(matcher, cue, minPriority, out winner);
                CueDef overriddenBy = triggerValid && winner != null && !ReferenceEquals(winner, cue)
                    ? winner
                    : null;

                entries.Add(new CueTimelineEntry(
                    cue,
                    camera,
                    camera == null ? 0 : CameraDirector.EffectiveMinDwell(cue, camera),
                    camera == null ? double.PositiveInfinity : CameraDirector.EffectiveMaxDwell(cue, camera),
                    triggerValid,
                    overriddenBy,
                    travelGated));
            }

            return entries;
        }

        /// <summary>
        /// Asks the real matcher which cue wins the event this cue is authored for. Returns false for a
        /// malformed or unknown trigger, so the timeline can mark it instead of pretending it will fire.
        /// </summary>
        private static bool TryFindWinner(CueMatcher matcher, CueDef cue, int minPriority, out CueDef winner)
        {
            winner = null;

            if (string.Equals(cue.On, CueEvents.SegmentStarted, StringComparison.Ordinal)
                || string.Equals(cue.On, CueEvents.SegmentFinished, StringComparison.Ordinal))
            {
                var segment = SyntheticSegment(cue.Segment);
                if (segment == null) return false;
                bool finished = string.Equals(cue.On, CueEvents.SegmentFinished, StringComparison.Ordinal);
                winner = matcher.MatchSegment(segment, finished, minPriority);
                return true;
            }

            if (string.Equals(cue.On, CueEvents.GazeChanged, StringComparison.Ordinal))
            {
                if (string.IsNullOrEmpty(cue.Gaze)) return false;
                winner = matcher.MatchGaze(cue.Gaze, minPriority);
                return true;
            }

            if (string.Equals(cue.On, CueEvents.StateChanged, StringComparison.Ordinal))
            {
                string objectId, key, value;
                if (!TryParseState(cue.State, out objectId, out key, out value)) return false;
                winner = matcher.MatchState(objectId, key, value, minPriority);
                return true;
            }

            return false;
        }

        /// <summary>
        /// Rebuilds the segment shape a cue's `type:detail` key describes, so CueMatcher can be asked the
        /// same question the world will ask at playback time.
        /// </summary>
        private static Segment SyntheticSegment(string key)
        {
            if (string.IsNullOrEmpty(key)) return null;

            int colon = key.IndexOf(':');
            string type = colon < 0 ? key : key.Substring(0, colon);
            string detail = colon < 0 ? null : key.Substring(colon + 1);
            if (string.IsNullOrEmpty(type)) return null;

            var segment = new Segment { StepType = type, Kind = type };
            switch (type)
            {
                case StepTypes.Use:
                    segment.Verb = detail;
                    segment.ObjectId = detail;
                    break;
                case StepTypes.Emote:
                    segment.Emotion = detail;
                    break;
                case StepTypes.Look:
                    segment.Gaze = detail;
                    segment.ObjectId = detail;
                    break;
                case StepTypes.Say:
                    segment.SayText = detail;
                    break;
                case StepTypes.Idle:
                    segment.ToPosture = detail;
                    segment.ObjectId = detail;
                    break;
                case StepTypes.GoTo:
                    segment.Kind = SegKinds.Travel;
                    segment.ObjectId = detail;
                    break;
                default:
                    segment.ObjectId = detail;
                    break;
            }
            return segment;
        }

        private static bool TryParseState(string state, out string objectId, out string key, out string value)
        {
            objectId = null;
            key = null;
            value = null;
            if (string.IsNullOrEmpty(state)) return false;

            int colon = state.IndexOf(':');
            int equals = state.IndexOf('=');
            if (colon <= 0 || equals <= colon + 1) return false;

            objectId = state.Substring(0, colon);
            key = state.Substring(colon + 1, equals - colon - 1);
            value = state.Substring(equals + 1);
            return true;
        }

        /// <summary>A `go_to:` key is a travel segment; the director only fires travel cues at priority 20+.</summary>
        private static bool IsTravelSegmentKey(string segment)
        {
            return !string.IsNullOrEmpty(segment)
                && segment.StartsWith(StepTypes.GoTo + ":", StringComparison.Ordinal);
        }
    }
}
