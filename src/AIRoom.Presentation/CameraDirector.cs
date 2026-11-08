using System;
using System.Collections.Generic;
using AIRoom.Core;

namespace AIRoom.Presentation
{
    /// <summary>
    /// Engine-independent camera director: decides which camera is shown and when a temporary shot ends.
    /// It never moves a camera, never changes Core state, and the same events at the same times give the same
    /// output. Rules: docs/spec/performance-layer.md section 4.
    /// </summary>
    public sealed class CameraDirector
    {
        private const double GlobalMinDwellS = 0.5;
        private const double WideMinDwellS = 2.0;
        private const double CloseupMaxDwellS = 6.0;
        private const double InsertMaxDwellS = 2.0;

        /// <summary>Priority below which a cue never fires during a travel segment (performance-layer.md 2.3).</summary>
        public const int TravelMinPriority = 20;

        private sealed class Shot
        {
            public string CameraId;
            public string CueId;
            public int Priority;
            public DateTime EnteredAt;
            public double MinDwellS;
            public double MaxDwellS;
            /// <summary>Non-null when a gaze_changed cue entered this shot; leaving that target ends it.</summary>
            public string GazeTarget;

            public bool IsDefault { get { return CueId == null; } }
        }

        private sealed class Pending
        {
            public CueDef Cue;
            public string GazeTarget;
        }

        private readonly CueMatcher _cues;
        private readonly Dictionary<string, CameraDef> _cameras =
            new Dictionary<string, CameraDef>(StringComparer.Ordinal);
        private readonly string _primaryId;

        private Shot _shot;
        private Pending _pending;
        private bool _gazeLeft;
        private Segment _segment;

        public CameraDirector(RoomDefinition room)
        {
            if (room == null) throw new ArgumentNullException(nameof(room));

            _cues = new CueMatcher(room);
            var cameras = room.Cameras ?? new List<CameraDef>();
            foreach (var camera in cameras)
                if (camera != null && !string.IsNullOrEmpty(camera.Id) && !_cameras.ContainsKey(camera.Id))
                    _cameras.Add(camera.Id, camera);

            var primary = room.PrimaryCamera();
            _primaryId = primary != null ? primary.Id : null;
            _shot = DefaultShot(_primaryId);
        }

        public string PrimaryCameraId { get { return _primaryId; } }
        public string CurrentCameraId { get { return _shot.CameraId; } }

        /// <summary>The cue that owns the current shot, or null on the default primary shot.</summary>
        public string CurrentCueId { get { return _shot.CueId; } }

        public bool IsOnPrimary
        {
            get { return string.Equals(_shot.CameraId, _primaryId, StringComparison.Ordinal); }
        }

        /// <summary>Raised when the visible camera changes; the argument is the new camera id.</summary>
        public event Action<string> CameraChanged;

        public void OnSegmentStarted(Segment segment, DateTime now)
        {
            _segment = segment;
            _pending = null;

            var cue = _cues.MatchSegment(segment, false, MinPriority(segment));
            if (cue != null) TryApply(cue, now, null);
            Update(now);
        }

        public void OnSegmentFinished(Segment segment, DateTime now)
        {
            _segment = segment;
            _pending = null;
            _gazeLeft = false;

            // A finishing cue is a fresh decision: it may keep or replace the current shot. Without one the
            // director cuts back to the primary (performance-layer.md 4.3).
            var cue = _cues.MatchSegment(segment, true, MinPriority(segment));
            if (cue != null && IsKnownCamera(cue.Camera))
            {
                Switch(cue, now, null);
                return;
            }

            if (!IsOnPrimary) SwitchToPrimary(now);
        }

        public void OnGazeChanged(string gaze, DateTime now)
        {
            bool wasGazeShot = _shot != null && _shot.GazeTarget != null;
            _gazeLeft = wasGazeShot
                && !string.Equals(_shot.GazeTarget, gaze, StringComparison.Ordinal);

            if (!string.IsNullOrEmpty(gaze))
            {
                var cue = _cues.MatchGaze(gaze, MinPriority(_segment));
                if (cue != null && !TryApply(cue, now, gaze) && _gazeLeft && IsKnownCamera(cue.Camera))
                {
                    // The old gaze shot must end first; the new target takes over when its floor is reached.
                    Defer(cue, gaze);
                }
            }

            Update(now);
        }

        public void OnObjectStateChanged(string objectId, string key, string value, DateTime now)
        {
            var cue = _cues.MatchState(objectId, key, value, MinPriority(_segment));
            if (cue != null) TryApply(cue, now, null);
            Update(now);
        }

        /// <summary>
        /// The character came back into view: reset to the primary camera. A gaze cue that matches at this
        /// instant still applies (performance-layer.md section 7).
        /// </summary>
        public void OnVisibilityRestored(string gaze, DateTime now)
        {
            _pending = null;
            _gazeLeft = false;

            if (!IsOnPrimary) SwitchToPrimary(now);

            if (!string.IsNullOrEmpty(gaze))
            {
                var cue = _cues.MatchGaze(gaze, MinPriority(_segment));
                if (cue != null && IsKnownCamera(cue.Camera)) Switch(cue, now, gaze);
            }
        }

        /// <summary>Advances timers: minimum dwell, hold_s and the gaze-release floor.</summary>
        public void Update(DateTime now)
        {
            if (_shot == null || _shot.IsDefault) return;

            if (_gazeLeft)
            {
                // Leaving the gaze target ends the shot immediately, but never sooner than the 0.5 s floor.
                if (now >= _shot.EnteredAt.AddSeconds(GlobalMinDwellS)) EndTemporary(now);
                return;
            }

            if (_pending != null && now >= _shot.EnteredAt.AddSeconds(_shot.MinDwellS))
            {
                var pending = _pending;
                _pending = null;
                Switch(pending.Cue, now, pending.GazeTarget);
                return;
            }

            if (!double.IsInfinity(_shot.MaxDwellS)
                && now >= _shot.EnteredAt.AddSeconds(_shot.MaxDwellS))
                EndTemporary(now);
        }

        private void EndTemporary(DateTime now)
        {
            var pending = _pending;
            _pending = null;
            _gazeLeft = false;

            if (pending != null) Switch(pending.Cue, now, pending.GazeTarget);
            else SwitchToPrimary(now);
        }

        /// <summary>
        /// Applies a cue if it may replace the current shot. A higher-priority cue waits for the current
        /// shot's minimum dwell and is then applied by Update; a lower or equal priority cue is ignored.
        /// </summary>
        private bool TryApply(CueDef cue, DateTime now, string gazeTarget)
        {
            if (cue == null || !IsKnownCamera(cue.Camera)) return false;

            int priority = cue.Priority ?? 0;
            if (_shot != null && !_shot.IsDefault && priority <= _shot.Priority) return false;

            if (_shot != null && !_shot.IsDefault && now < _shot.EnteredAt.AddSeconds(_shot.MinDwellS))
            {
                Defer(cue, gazeTarget);
                return false;
            }

            Switch(cue, now, gazeTarget);
            return true;
        }

        /// <summary>Keeps only the best deferred cue; ties keep the one that arrived first.</summary>
        private void Defer(CueDef cue, string gazeTarget)
        {
            if (_pending != null && (cue.Priority ?? 0) <= (_pending.Cue.Priority ?? 0)) return;
            _pending = new Pending { Cue = cue, GazeTarget = gazeTarget };
        }

        private void Switch(CueDef cue, DateTime now, string gazeTarget)
        {
            var camera = _cameras[cue.Camera];

            double minDwell = EffectiveMinDwell(cue, camera);
            double maxDwell = EffectiveMaxDwell(cue, camera);

            string previousId = _shot != null ? _shot.CameraId : null;
            _shot = new Shot
            {
                CameraId = camera.Id,
                CueId = cue.Id,
                Priority = cue.Priority ?? 0,
                EnteredAt = now,
                MinDwellS = minDwell,
                MaxDwellS = maxDwell,
                GazeTarget = gazeTarget
            };
            _pending = null;
            _gazeLeft = false;

            if (!string.Equals(previousId, camera.Id, StringComparison.Ordinal))
                CameraChanged?.Invoke(camera.Id);
        }

        private void SwitchToPrimary(DateTime now)
        {
            string previousId = _shot != null ? _shot.CameraId : null;
            _shot = DefaultShot(_primaryId);
            _shot.EnteredAt = now;
            _pending = null;
            _gazeLeft = false;

            if (!string.Equals(previousId, _primaryId, StringComparison.Ordinal) && _primaryId != null)
                CameraChanged?.Invoke(_primaryId);
        }

        private static Shot DefaultShot(string cameraId)
        {
            return new Shot
            {
                CameraId = cameraId,
                Priority = int.MinValue,
                MinDwellS = 0,
                MaxDwellS = double.PositiveInfinity
            };
        }

        private static double DefaultMinDwell(string role)
        {
            return string.IsNullOrEmpty(role) || string.Equals(role, CameraRoles.Wide, StringComparison.Ordinal)
                ? WideMinDwellS
                : GlobalMinDwellS;
        }

        private static double DefaultMaxDwell(string role)
        {
            if (string.Equals(role, CameraRoles.Closeup, StringComparison.Ordinal)) return CloseupMaxDwellS;
            if (string.Equals(role, CameraRoles.Insert, StringComparison.Ordinal)) return InsertMaxDwellS;
            return double.PositiveInfinity;
        }

        /// <summary>
        /// The shortest time this cue keeps its shot. Exposed so the editor timeline shows the same number
        /// the director enforces instead of growing a second rule set (performance-layer.md 8.4 and 8.6).
        /// </summary>
        public static double EffectiveMinDwell(CueDef cue, CameraDef camera)
        {
            string role = camera == null ? null : camera.Role;
            double minDwell = cue != null && cue.MinDwellS.HasValue ? cue.MinDwellS.Value : DefaultMinDwell(role);
            if (double.IsNaN(minDwell) || double.IsInfinity(minDwell) || minDwell < GlobalMinDwellS)
                minDwell = GlobalMinDwellS;
            return minDwell;
        }

        /// <summary>
        /// The longest time this cue keeps its shot; positive infinity means it only ends on the next event.
        /// Same rules and consumer as <see cref="EffectiveMinDwell"/>.
        /// </summary>
        public static double EffectiveMaxDwell(CueDef cue, CameraDef camera)
        {
            string role = camera == null ? null : camera.Role;
            double maxDwell = cue != null && cue.HoldS.HasValue ? cue.HoldS.Value : DefaultMaxDwell(role);
            if (double.IsNaN(maxDwell) || maxDwell <= 0)
                maxDwell = DefaultMaxDwell(role);
            return maxDwell;
        }

        private static int MinPriority(Segment segment)
        {
            return segment != null && string.Equals(segment.Kind, SegKinds.Travel, StringComparison.Ordinal)
                ? TravelMinPriority
                : 0;
        }

        private bool IsKnownCamera(string id)
        {
            return !string.IsNullOrEmpty(id) && _cameras.ContainsKey(id);
        }
    }
}
