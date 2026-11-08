using System;
using System.Collections.Generic;
using AIRoom.Core;

namespace AIRoom.Presentation
{
    /// <summary>One sound the playback layer should start. Engine-neutral: the player resolves the clip.</summary>
    public sealed class AudioCue
    {
        public AudioCue(string clip, double volume, bool loop, bool spatial, string source)
        {
            Clip = clip;
            Volume = volume;
            Loop = loop;
            Spatial = spatial;
            Source = source;
        }

        /// <summary>Package-relative path under assets/audio/ (audio.md section 2).</summary>
        public string Clip { get; private set; }
        public double Volume { get; private set; }
        public bool Loop { get; private set; }
        /// <summary>Performance sounds default to true; M1 mixing is 2D, so the player may ignore it.</summary>
        public bool Spatial { get; private set; }
        /// <summary>Effect id or performance id, for logs only.</summary>
        public string Source { get; private set; }
    }

    /// <summary>
    /// Decides which declared sounds fire for the snapshots the player observes. The player is a
    /// separate process without IWorldListener, so this reuses SnapshotEventFeed like the camera
    /// director; decode and mixing stay in Unity (audio.md section 5).
    ///
    /// Rules applied here:
    /// - the first snapshot only seeds the baseline; opening mid-segment plays no start cue;
    /// - a segment that is replaced before its End counts as interrupted and plays no finish/end cue;
    /// - room effects bind to object + verb and start/finish (audio.md section 2);
    /// - performance sounds bind to start/end/gaze/micro/state and the performance selected for the
    ///   segment (performance-layer.md section 6);
    /// - micro sounds fire once when the deterministic micro selection enters a phase.
    /// </summary>
    public sealed class RuntimeAudioDirector
    {
        /// <summary>Polling granularity: a transition observed this close to End counts as completed.</summary>
        private const double CompletionToleranceMs = 250;

        private readonly RoomDefinition _room;
        private readonly PerformanceSelector _performances;
        private readonly SnapshotEventFeed _feed = new SnapshotEventFeed();
        private readonly List<AmbientAudioDef> _ambient = new List<AmbientAudioDef>();

        private PerformanceDef _performance;
        private ActiveSegment _active;
        private string _phase;

        public RuntimeAudioDirector(RoomDefinition room)
        {
            _room = room;
            _performances = new PerformanceSelector(room);
            if (room == null || room.Audio == null || room.Audio.Ambient == null) return;
            foreach (var ambient in room.Audio.Ambient)
                if (ambient != null) _ambient.Add(ambient);
        }

        /// <summary>Ambient tracks in declaration order; empty when the room is silent.</summary>
        public IReadOnlyList<AmbientAudioDef> Ambient
        {
            get { return _ambient; }
        }

        /// <summary>True when the last Observe saw a segment boundary; the player stops looping cues.</summary>
        public bool SegmentChanged { get; private set; }

        /// <summary>
        /// Diffs one poll and appends the cues it triggers. The caller owns and reuses <paramref name="cues"/>.
        /// </summary>
        public void Observe(WorldSnapshot snapshot, DateTime now, List<AudioCue> cues)
        {
            if (cues == null) throw new ArgumentNullException(nameof(cues));
            SegmentChanged = false;
            if (snapshot == null) return;

            List<SnapshotEvent> events = _feed.Update(snapshot);
            for (int i = 0; i < events.Count; i++)
            {
                SnapshotEvent change = events[i];
                switch (change.Kind)
                {
                    case SnapshotEventKind.SegmentFinished:
                        SegmentChanged = true;
                        if (change.Segment != null && Completed(change.Active, now))
                        {
                            AddRoomEffects(change.Segment, true, cues);
                            AddPerformanceSounds("end", cues);
                        }
                        _performance = null;
                        _active = null;
                        _phase = null;
                        break;

                    case SnapshotEventKind.SegmentStarted:
                        SegmentChanged = true;
                        _active = change.Active;
                        _performance = SelectPerformance(change.Segment, snapshot.Self);
                        _phase = null;
                        AddRoomEffects(change.Segment, false, cues);
                        AddPerformanceSounds("start", cues);
                        // The early micro action starts at progress 0; enter its phase now.
                        Tick(now, cues);
                        break;

                    case SnapshotEventKind.GazeChanged:
                        AddPerformanceSounds("gaze", cues);
                        break;

                    case SnapshotEventKind.ObjectStateChanged:
                        AddPerformanceSounds("state:" + change.ObjectId, cues);
                        break;
                }
            }
        }

        /// <summary>
        /// Advances the micro-action phase clock. Safe to call every frame; a cue is emitted only when
        /// the phase changes, so a poll that skipped a phase cannot replay the missed ones.
        /// </summary>
        public void Tick(DateTime now, List<AudioCue> cues)
        {
            if (cues == null) throw new ArgumentNullException(nameof(cues));
            if (_performance == null || _active == null) return;

            double progress;
            if (!Progress(_active, now, out progress)) return;
            string phase = PerformanceSelector.PhaseAt(progress);
            if (string.Equals(phase, _phase, StringComparison.Ordinal)) return;
            _phase = phase;

            MicroActionDef micro = _performances.SelectMicro(_performance, phase, _active.Start);
            if (micro == null || string.IsNullOrEmpty(micro.Clip)) return;
            AddPerformanceSounds("micro:" + micro.Clip, cues);
        }

        private PerformanceDef SelectPerformance(Segment segment, SelfState self)
        {
            if (segment == null) return null;
            // Travel and approach hold have no authored performance (performance-layer.md 3).
            if (string.Equals(segment.Kind, SegKinds.Travel, StringComparison.Ordinal) ||
                string.Equals(segment.Kind, SegKinds.ApproachHold, StringComparison.Ordinal))
                return null;
            return _performances.Select(segment.Verb, segment.ObjectId, self == null ? null : self.AnchorKey);
        }

        private void AddRoomEffects(Segment segment, bool finish, List<AudioCue> cues)
        {
            if (segment == null || _room == null || _room.Audio == null || _room.Audio.Effects == null) return;
            // audio.md section 2: the implicit travel step of use/idle never triggers an effect.
            if (string.Equals(segment.Kind, SegKinds.Travel, StringComparison.Ordinal)) return;

            foreach (var effect in _room.Audio.Effects)
            {
                if (effect == null || effect.On == null) continue;
                if (!string.Equals(effect.On.Object, segment.ObjectId, StringComparison.Ordinal)) continue;
                if (!string.Equals(effect.On.Verb, segment.Verb, StringComparison.Ordinal)) continue;

                string when = string.IsNullOrEmpty(effect.When) ? "start" : effect.When;
                if (finish ? !string.Equals(when, "finish", StringComparison.Ordinal)
                           : !string.Equals(when, "start", StringComparison.Ordinal))
                    continue;
                if (string.IsNullOrEmpty(effect.File)) continue;

                cues.Add(new AudioCue(effect.File, effect.Volume ?? 0.7, false, false, effect.Id));
            }
        }

        private void AddPerformanceSounds(string trigger, List<AudioCue> cues)
        {
            if (_performance == null || _performance.Sounds == null || string.IsNullOrEmpty(trigger)) return;

            foreach (var sound in _performance.Sounds)
            {
                if (sound == null || string.IsNullOrEmpty(sound.Clip)) continue;
                if (!string.Equals(sound.On, trigger, StringComparison.Ordinal)) continue;
                cues.Add(new AudioCue(sound.Clip, sound.Volume ?? 1.0, sound.Loop == true,
                    sound.Spatial != false, _performance.Id));
            }
        }

        /// <summary>
        /// A segment replaced within one polling interval of its End completed normally; anything
        /// earlier was interrupted, so its finish/end cues stay silent (audio.md section 2).
        /// </summary>
        private static bool Completed(ActiveSegment active, DateTime now)
        {
            if (active == null) return false;
            DateTime end = active.End;
            return InKind(now, end) >= end.AddMilliseconds(-CompletionToleranceMs);
        }

        private static bool Progress(ActiveSegment active, DateTime now, out double progress)
        {
            progress = 0;
            if (active == null) return false;

            DateTime start = active.Start;
            DateTime end = active.End;
            double total = (end - start).TotalSeconds;
            if (!(total > 0)) return false;

            double elapsed = (InKind(now, end) - start).TotalSeconds;
            if (double.IsNaN(elapsed)) return false;

            progress = elapsed / total;
            if (progress < 0) progress = 0;
            else if (progress > 1) progress = 1;
            return true;
        }

        /// <summary>
        /// The Host sends segment times in its own clock kind (local for SystemClock, UTC for tests and
        /// snapshots written with Z). Compare against a caller clock of the same kind without assuming
        /// an offset; an unspecified reference is compared as raw ticks.
        /// </summary>
        private static DateTime InKind(DateTime value, DateTime reference)
        {
            if (reference.Kind == DateTimeKind.Utc)
                return value.Kind == DateTimeKind.Utc ? value : value.ToUniversalTime();
            if (reference.Kind == DateTimeKind.Local)
                return value.Kind == DateTimeKind.Local ? value : value.ToLocalTime();
            return value.Kind == DateTimeKind.Unspecified ? value : DateTime.SpecifyKind(value, DateTimeKind.Unspecified);
        }
    }
}
