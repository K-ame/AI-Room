using System;
using System.Collections.Generic;
using AIRoom.Core;

namespace AIRoom.Presentation
{
    /// <summary>
    /// Finds the cue that a world event triggers: highest priority wins, ties go to the first declared.
    /// Rules: docs/spec/performance-layer.md sections 2.3 and 4.2.
    /// </summary>
    public sealed class CueMatcher
    {
        private readonly List<CueDef> _cues = new List<CueDef>();

        public CueMatcher(RoomDefinition room)
        {
            if (room == null || room.Cues == null) return;
            foreach (var cue in room.Cues)
                if (cue != null) _cues.Add(cue);
        }

        /// <summary>Best segment_started (or segment_finished) cue for this segment, ignoring priority &lt; minPriority.</summary>
        public CueDef MatchSegment(Segment segment, bool finished, int minPriority)
        {
            if (segment == null) return null;
            string key = SegmentKey(segment);
            string on = finished ? CueEvents.SegmentFinished : CueEvents.SegmentStarted;
            return Best(delegate (CueDef cue)
            {
                return string.Equals(cue.On, on, StringComparison.Ordinal)
                    && string.Equals(cue.Segment, key, StringComparison.Ordinal);
            }, minPriority);
        }

        public CueDef MatchGaze(string gaze, int minPriority)
        {
            if (string.IsNullOrEmpty(gaze)) return null;
            return Best(delegate (CueDef cue)
            {
                return string.Equals(cue.On, CueEvents.GazeChanged, StringComparison.Ordinal)
                    && string.Equals(cue.Gaze, gaze, StringComparison.Ordinal);
            }, minPriority);
        }

        public CueDef MatchState(string objectId, string key, string value, int minPriority)
        {
            if (string.IsNullOrEmpty(objectId) || string.IsNullOrEmpty(key) || value == null) return null;
            string state = objectId + ":" + key + "=" + value;
            return Best(delegate (CueDef cue)
            {
                return string.Equals(cue.On, CueEvents.StateChanged, StringComparison.Ordinal)
                    && string.Equals(cue.State, state, StringComparison.Ordinal);
            }, minPriority);
        }

        private CueDef Best(Func<CueDef, bool> matches, int minPriority)
        {
            CueDef best = null;
            int bestPriority = int.MinValue;
            foreach (var cue in _cues)
            {
                if (!matches(cue)) continue;
                int priority = cue.Priority ?? 0;
                if (priority < minPriority) continue;
                if (best == null || priority > bestPriority)
                {
                    best = cue;
                    bestPriority = priority;
                }
            }
            return best;
        }

        /// <summary>
        /// The type:detail key used by segment cues. `use` uses the affordance verb (use:draw), `emote`
        /// uses the emotion (emote:laugh), `look` the gaze target, `say` the text, `idle` the posture,
        /// `go_to` the destination and `approach_camera` the camera id. Travel uses the destination object
        /// because its verb is the generic go_to.
        /// </summary>
        public static string SegmentKey(Segment segment)
        {
            if (segment == null) return null;

            string detail;
            if (string.Equals(segment.Kind, SegKinds.Travel, StringComparison.Ordinal))
            {
                detail = segment.ObjectId;
            }
            else
            {
                switch (segment.StepType)
                {
                    case StepTypes.Use:
                        detail = segment.Verb;
                        break;
                    case StepTypes.Emote:
                        detail = segment.Emotion;
                        break;
                    case StepTypes.Look:
                        detail = segment.Gaze ?? segment.ObjectId;
                        break;
                    case StepTypes.Say:
                        detail = segment.SayText;
                        break;
                    case StepTypes.Idle:
                        detail = segment.ToPosture ?? segment.ObjectId;
                        break;
                    default:
                        detail = segment.ObjectId;
                        break;
                }
            }

            if (string.IsNullOrEmpty(detail)) detail = segment.Verb;
            return string.IsNullOrEmpty(detail) ? segment.StepType : segment.StepType + ":" + detail;
        }
    }
}
