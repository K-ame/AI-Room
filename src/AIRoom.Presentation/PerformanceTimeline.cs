using System;
using System.Collections.Generic;
using AIRoom.Core;

namespace AIRoom.Presentation
{
    /// <summary>
    /// One prop animation track for the editor timeline (performance-layer.md 8.3). The index is the
    /// entry's position in <see cref="PerformanceDef.Props"/>, so dragging a range can replace exactly
    /// one declaration without reordering the list.
    /// </summary>
    public sealed class PerformancePropTrack
    {
        internal PerformancePropTrack(int index, PropClipDef prop)
        {
            Index = index;
            Object = prop.Object;
            Clip = prop.Clip;
            Start = prop.Start ?? 0;
            End = prop.End ?? 1;
        }

        public int Index { get; private set; }
        public string Object { get; private set; }
        public string Clip { get; private set; }
        /// <summary>Authored normalized start, defaulting to 0. Range errors stay visible for the validator.</summary>
        public double Start { get; private set; }
        /// <summary>Authored normalized end, defaulting to 1.</summary>
        public double End { get; private set; }
    }

    /// <summary>
    /// One micro-action marker. Multiple actions can share a phase; the marker sits at the band centre
    /// and the playback selector still picks exactly one of them deterministically (section 3).
    /// </summary>
    public sealed class PerformanceMicroTrack
    {
        internal PerformanceMicroTrack(int index, MicroActionDef action, bool knownPhase,
            double bandStart, double bandEnd)
        {
            Index = index;
            Clip = action.Clip;
            Phase = action.At;
            KnownPhase = knownPhase;
            BandStart = bandStart;
            BandEnd = bandEnd;
        }

        public int Index { get; private set; }
        public string Clip { get; private set; }
        public string Phase { get; private set; }
        /// <summary>False for a hand-edited phase outside early/mid/late; the marker still shows.</summary>
        public bool KnownPhase { get; private set; }
        public double BandStart { get; private set; }
        public double BandEnd { get; private set; }
        public double Center { get { return (BandStart + BandEnd) / 2; } }
    }

    /// <summary>
    /// Static track model behind the editor performance timeline (performance-layer.md 8.3). It uses the
    /// same phase boundaries as <see cref="PerformanceSelector.PhaseAt"/> so the ruler and playback cannot
    /// drift apart. Pure: it reads the performance and never writes room data.
    /// </summary>
    public sealed class PerformanceTimeline
    {
        private PerformanceTimeline(string bodyClip, bool bodyLoop, List<PerformancePropTrack> props,
            List<PerformanceMicroTrack> micro)
        {
            BodyClip = bodyClip;
            BodyLoop = bodyLoop;
            Props = props;
            Micro = micro;
        }

        public string BodyClip { get; private set; }
        public bool BodyLoop { get; private set; }
        public IReadOnlyList<PerformancePropTrack> Props { get; private set; }
        public IReadOnlyList<PerformanceMicroTrack> Micro { get; private set; }

        public static PerformanceTimeline Build(PerformanceDef performance)
        {
            var props = new List<PerformancePropTrack>();
            var micro = new List<PerformanceMicroTrack>();
            if (performance == null)
                return new PerformanceTimeline(null, false, props, micro);

            var body = performance.Body;
            string bodyClip = body == null ? null : body.Clip;
            bool bodyLoop = body != null && body.Loop == true;

            var sourceProps = performance.Props;
            for (int i = 0; sourceProps != null && i < sourceProps.Count; i++)
                if (sourceProps[i] != null)
                    props.Add(new PerformancePropTrack(i, sourceProps[i]));

            var sourceMicro = performance.Micro;
            for (int i = 0; sourceMicro != null && i < sourceMicro.Count; i++)
            {
                var action = sourceMicro[i];
                if (action == null) continue;
                double start, end;
                bool known = TryGetPhaseRange(action.At, out start, out end);
                micro.Add(new PerformanceMicroTrack(i, action, known, start, end));
            }

            return new PerformanceTimeline(bodyClip, bodyLoop, props, micro);
        }

        /// <summary>Phase band for early/mid/late; unknown phases cover the whole segment so they stay visible.</summary>
        public static bool TryGetPhaseRange(string phase, out double start, out double end)
        {
            if (string.Equals(phase, MicroActionPhases.Early, StringComparison.Ordinal))
            {
                start = 0;
                end = MicroActionPhases.EarlyEnd;
                return true;
            }
            if (string.Equals(phase, MicroActionPhases.Mid, StringComparison.Ordinal))
            {
                start = MicroActionPhases.EarlyEnd;
                end = MicroActionPhases.MidEnd;
                return true;
            }
            if (string.Equals(phase, MicroActionPhases.Late, StringComparison.Ordinal))
            {
                start = MicroActionPhases.MidEnd;
                end = 1;
                return true;
            }

            start = 0;
            end = 1;
            return false;
        }
    }
}
