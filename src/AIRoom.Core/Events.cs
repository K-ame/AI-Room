using System;
using System.Collections.Generic;

namespace AIRoom.Core
{
    /// <summary>An informational notification for the optional event outlet. Events inform; they never command.</summary>
    public class WorldEvent
    {
        public string Event { get; set; }
        public DateTime At { get; set; }
        public Dictionary<string, object> Digest { get; set; }
    }

    public static class EventNames
    {
        public const string ObserverArrived = "observer_arrived";
        public const string ObserverLeft = "observer_left";
        public const string ActivityFinished = "activity_finished";
        public const string DaypartChanged = "daypart_changed";
        public const string UserMessage = "user_message";
    }

    /// <summary>Throttle: a minimum interval per event type and a maximum number of events per hour.</summary>
    public class EventGate
    {
        private readonly double _minIntervalMin;
        private readonly int _maxPerHour;
        private readonly Dictionary<string, DateTime> _lastByType = new Dictionary<string, DateTime>();
        private readonly List<DateTime> _sent = new List<DateTime>();

        public EventGate(double minIntervalMin, int maxPerHour)
        {
            _minIntervalMin = minIntervalMin;
            _maxPerHour = maxPerHour;
        }

        public List<WorldEvent> Filter(IEnumerable<WorldEvent> events)
        {
            var passed = new List<WorldEvent>();
            foreach (var ev in events)
            {
                DateTime last;
                if (_lastByType.TryGetValue(ev.Event, out last) && (ev.At - last).TotalMinutes < _minIntervalMin)
                    continue;

                _sent.RemoveAll(t => (ev.At - t).TotalMinutes >= 60);
                if (_sent.Count >= _maxPerHour) continue;

                _lastByType[ev.Event] = ev.At;
                _sent.Add(ev.At);
                passed.Add(ev);
            }
            return passed;
        }
    }
}
