using System;
using System.Collections.Generic;
using AIRoom.Core;

namespace AIRoom.Presentation
{
    /// <summary>
    /// Picks the most specific performance for a segment and a deterministic micro-action for a phase.
    /// Pure and stateless: the same inputs always give the same result, across restarts too.
    /// Rules: docs/spec/performance-layer.md sections 2.1 and 3.
    /// </summary>
    public sealed class PerformanceSelector
    {
        private readonly List<PerformanceDef> _performances = new List<PerformanceDef>();

        public PerformanceSelector(RoomDefinition room)
        {
            if (room == null || room.Performances == null) return;
            foreach (var performance in room.Performances)
                if (performance != null && performance.Match != null)
                    _performances.Add(performance);
        }

        /// <summary>
        /// Best match for verb + optional object + optional anchor; null when nothing matches.
        /// Specificity: verb+object+anchor &gt; verb+object &gt; verb+anchor &gt; verb; ties keep declaration order.
        /// </summary>
        public PerformanceDef Select(string verb, string objectId, string anchorKey)
        {
            if (string.IsNullOrEmpty(verb)) return null;

            PerformanceDef best = null;
            int bestRank = -1;
            foreach (var performance in _performances)
            {
                var match = performance.Match;
                if (!string.Equals(match.Verb, verb, StringComparison.Ordinal)) continue;
                if (!string.IsNullOrEmpty(match.Object)
                    && !string.Equals(match.Object, objectId, StringComparison.Ordinal)) continue;
                if (!string.IsNullOrEmpty(match.Anchor) && !AnchorMatches(match, anchorKey)) continue;

                int rank = (string.IsNullOrEmpty(match.Object) ? 0 : 2)
                         + (string.IsNullOrEmpty(match.Anchor) ? 0 : 1);
                if (rank > bestRank)
                {
                    best = performance;
                    bestRank = rank;
                }
            }
            return best;
        }

        private static bool AnchorMatches(PerformanceMatchDef match, string anchorKey)
        {
            if (string.IsNullOrEmpty(anchorKey)) return false;
            if (match.Anchor.IndexOf('/') >= 0)
                return string.Equals(match.Anchor, anchorKey, StringComparison.Ordinal);
            return !string.IsNullOrEmpty(match.Object)
                && string.Equals(match.Object + "/" + match.Anchor, anchorKey, StringComparison.Ordinal);
        }

        /// <summary>Segment-progress phase: early [0, 0.34), mid [0.34, 0.67), late [0.67, 1].</summary>
        public static string PhaseAt(double progress)
        {
            if (!(progress > 0)) progress = 0;          // also catches NaN
            else if (progress > 1) progress = 1;
            if (progress < MicroActionPhases.EarlyEnd) return MicroActionPhases.Early;
            if (progress < MicroActionPhases.MidEnd) return MicroActionPhases.Mid;
            return MicroActionPhases.Late;
        }

        /// <summary>
        /// Deterministic choice among the actions of one phase. The input is exactly the performance id and
        /// the segment start time (performance-layer.md section 3); no random numbers, no clock, no hashing of
        /// object identity, so a restart picks the same action.
        /// </summary>
        public MicroActionDef SelectMicro(PerformanceDef performance, string phase, DateTime segmentStart)
        {
            if (performance == null || performance.Micro == null || string.IsNullOrEmpty(phase)) return null;

            int count = 0;
            foreach (var action in performance.Micro)
                if (action != null && string.Equals(action.At, phase, StringComparison.Ordinal)) count++;
            if (count == 0) return null;

            int pick = (int)(Hash(performance.Id, segmentStart.Ticks) % (uint)count);
            foreach (var action in performance.Micro)
            {
                if (action == null || !string.Equals(action.At, phase, StringComparison.Ordinal)) continue;
                if (pick-- == 0) return action;
            }
            return null;
        }

        public MicroActionDef SelectMicro(PerformanceDef performance, double progress, DateTime segmentStart)
        {
            return SelectMicro(performance, PhaseAt(progress), segmentStart);
        }

        /// <summary>FNV-1a over the id, then the segment start ticks; stable across processes and platforms.</summary>
        private static uint Hash(string performanceId, long ticks)
        {
            unchecked
            {
                uint hash = 2166136261u;
                if (performanceId != null)
                {
                    foreach (char c in performanceId)
                    {
                        hash ^= c;
                        hash *= 16777619u;
                    }
                }
                for (int shift = 0; shift < 64; shift += 8)
                {
                    hash ^= (byte)(ticks >> shift);
                    hash *= 16777619u;
                }
                return hash;
            }
        }
    }
}
