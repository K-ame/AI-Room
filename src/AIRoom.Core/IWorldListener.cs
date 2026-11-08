namespace AIRoom.Core
{
    /// <summary>
    /// The only seam between the World Core and an engine layer (body, vital signs, camera).
    /// Notifications are queued while the world is busy and delivered after its lock is released,
    /// in the order they happened (docs/spec/world-core.md, R-CORE-3 and section 13).
    /// Implementations may call back into <see cref="World"/> from a callback.
    /// Arguments are copies; they are safe to keep.
    /// </summary>
    public interface IWorldListener
    {
        void OnSegmentStarted(ActiveSegment segment, SelfState self);
        void OnSegmentFinished(ActiveSegment segment, SelfState self, bool interrupted);
        void OnObjectStateChanged(string objectId, string key, string value);
        /// <summary>New gaze target (object id, "observer", "camera", "away"), or null when cleared.</summary>
        void OnGazeChanged(string gaze);
        void OnObserverChanged(bool present);
    }
}
