using System;

namespace AIRoom.Core
{
    /// <summary>All time in the core goes through this interface so tests and demos can fast-forward.</summary>
    public interface IClock
    {
        DateTime Now { get; }
    }

    public sealed class SystemClock : IClock
    {
        public DateTime Now => DateTime.Now;
    }

    /// <summary>Starts at a given time and only moves when told to.</summary>
    public sealed class ManualClock : IClock
    {
        public DateTime Now { get; set; }

        public ManualClock(DateTime start)
        {
            Now = start;
        }

        public void Advance(TimeSpan span)
        {
            Now = Now + span;
        }

        public void AdvanceMinutes(double minutes)
        {
            Now = Now.AddMinutes(minutes);
        }
    }

    /// <summary>Real time multiplied by a speed factor, for demos (e.g. speed 60 = one hour per real minute).</summary>
    public sealed class ScaledClock : IClock
    {
        private readonly DateTime _simStart;
        private readonly DateTime _realStart;
        private readonly double _speed;

        public ScaledClock(double speed, DateTime? simStart = null)
        {
            _speed = speed <= 0 ? 1 : speed;
            _realStart = DateTime.UtcNow;
            _simStart = simStart ?? DateTime.Now;
        }

        public DateTime Now
        {
            get
            {
                var realElapsed = DateTime.UtcNow - _realStart;
                return _simStart.AddTicks((long)(realElapsed.Ticks * _speed));
            }
        }
    }
}
