using System;
using System.Collections.Generic;
using AIRoom.Core;

namespace AIRoom.Presentation
{
    /// <summary>
    /// Adapts a polling player to <see cref="CameraDirector"/>. Snapshots are diffed into segment, gaze
    /// and object-state events; the director's cuts are reported through <c>activate</c>.
    ///
    /// Manual camera switches suspend automatic cuts until the next world event, then the director's
    /// current shot wins again. The director still advances its dwell timers while manual mode is on, so
    /// resuming never leaves a shot that has already outlived hold_s.
    /// </summary>
    public sealed class RuntimeCameraDirector
    {
        private readonly CameraDirector _director;
        private readonly SnapshotEventFeed _feed = new SnapshotEventFeed();
        private readonly Action<string> _activate;
        private bool _manual;

        public RuntimeCameraDirector(RoomDefinition room, Action<string> activate)
        {
            if (room == null) throw new ArgumentNullException(nameof(room));
            _activate = activate;
            _director = new CameraDirector(room);
            _director.CameraChanged += OnCameraChanged;
        }

        public string PrimaryCameraId
        {
            get { return _director.PrimaryCameraId; }
        }

        public string CurrentCameraId
        {
            get { return _director.CurrentCameraId; }
        }

        public string CurrentCueId
        {
            get { return _director.CurrentCueId; }
        }

        public bool ManualActive
        {
            get { return _manual; }
        }

        /// <summary>
        /// Feeds a fresh Host snapshot. The first snapshot only primes the baseline. Events are stamped with
        /// the observation time because GET /state carries no event log; short-lived segments between two
        /// polls are therefore seen only by their surviving snapshot (documented in unity-runtime.md).
        /// </summary>
        public void Observe(WorldSnapshot snapshot, DateTime now)
        {
            if (snapshot == null) return;
            List<SnapshotEvent> events = _feed.Update(snapshot);
            for (int i = 0; i < events.Count; i++)
            {
                SnapshotEvent change = events[i];
                switch (change.Kind)
                {
                    case SnapshotEventKind.SegmentStarted:
                        _director.OnSegmentStarted(change.Segment, now);
                        break;
                    case SnapshotEventKind.SegmentFinished:
                        _director.OnSegmentFinished(change.Segment, now);
                        break;
                    case SnapshotEventKind.GazeChanged:
                        _director.OnGazeChanged(change.Gaze, now);
                        break;
                    case SnapshotEventKind.ObjectStateChanged:
                        _director.OnObjectStateChanged(change.ObjectId, change.Key, change.Value, now);
                        break;
                }
            }

            _director.Update(now);
            if (events.Count > 0 && _manual)
            {
                _manual = false;
                Activate(_director.CurrentCameraId);
            }
        }

        /// <summary>Advances hold and dwell timers without a new snapshot.</summary>
        public void Tick(DateTime now)
        {
            _director.Update(now);
        }

        /// <summary>User pressed a camera key: show it and pause automatic cuts until the next world event.</summary>
        public void ActivateManually(string cameraId)
        {
            if (string.IsNullOrEmpty(cameraId)) return;
            Activate(cameraId);
            _manual = true;
        }

        /// <summary>Marks an already-applied manual camera change without activating it a second time.</summary>
        public void NoteManual()
        {
            _manual = true;
        }

        private void OnCameraChanged(string cameraId)
        {
            if (_manual) return;
            Activate(cameraId);
        }

        private void Activate(string cameraId)
        {
            if (_activate == null || string.IsNullOrEmpty(cameraId)) return;
            _activate(cameraId);
        }
    }
}
