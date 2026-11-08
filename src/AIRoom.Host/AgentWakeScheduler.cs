using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AIRoom.Core;

namespace AIRoom.Host
{
    /// <summary>
    /// Runs one locally configured command when the Agent should wake (docs/spec/agent-wake.md).
    /// Triggers are coalesced in a five second window; at most one process runs at a time. The
    /// command never blocks the tick thread and event content only travels on standard input
    /// (R-SEC-7). Event and observer triggers are additive; failures keep the buffered events for
    /// the next attempt.
    /// </summary>
    internal sealed class AgentWakeScheduler : IWorldListener, IDisposable
    {
        internal const int BufferCapacity = 200;
        internal static readonly TimeSpan CoalesceWindow = TimeSpan.FromSeconds(5);
        internal static readonly TimeSpan MaxInterval = TimeSpan.FromMinutes(60);

        private readonly string _command;
        private readonly TimeSpan _baseInterval;
        private readonly TimeSpan _timeout;
        private readonly int _maxPerHour;
        private readonly TimeSpan _minGap;
        private readonly IClock _clock;
        private readonly HostLogger _logger;
        private readonly WakeCommandRunner _runner;
        private readonly string _token;
        private readonly DateTime _startedAt;
        private readonly object _lock = new object();
        private readonly List<WorldEvent> _buffer = new List<WorldEvent>();
        private readonly List<DateTime> _attempts = new List<DateTime>();
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private readonly ManualResetEventSlim _idle = new ManualResetEventSlim(true);

        private TimeSpan _interval;
        private DateTime _nextHeartbeatAt;
        private DateTime? _lastWake;
        private DateTime? _retryAfter;
        private DateTime _windowStart;
        private bool _windowOpen;
        private bool _running;
        private bool _disposed;
        private bool _truncated;
        private int _observerGeneration;
        private int _observerDelivered;
        private long _heartbeatGeneration;
        private long _heartbeatDelivered;
        private int _failures;
        private int _emptyHeartbeats;
        private bool _planAcceptedSinceWake;
        private int _merged;
        private Task _run;

        public AgentWakeScheduler(string command, int intervalMinutes, int timeoutSeconds, int maxPerHour,
            int minGapSeconds, IClock clock, HostLogger logger, string token = null, WakeCommandRunner runner = null)
        {
            if (string.IsNullOrEmpty(command)) throw new ArgumentException("wake command is required", nameof(command));
            if (intervalMinutes < 1) throw new ArgumentException("wake interval must be at least 1 minute", nameof(intervalMinutes));
            if (timeoutSeconds < 1) throw new ArgumentException("wake timeout must be at least 1 second", nameof(timeoutSeconds));
            if (maxPerHour < 0) throw new ArgumentException("wake hourly cap must not be negative", nameof(maxPerHour));
            if (minGapSeconds < 0) throw new ArgumentException("wake minimum gap must not be negative", nameof(minGapSeconds));
            if (clock == null) throw new ArgumentNullException(nameof(clock));

            _command = command;
            _baseInterval = TimeSpan.FromMinutes(intervalMinutes);
            _interval = _baseInterval;
            _timeout = TimeSpan.FromSeconds(timeoutSeconds);
            _maxPerHour = maxPerHour;
            _minGap = TimeSpan.FromSeconds(minGapSeconds);
            _clock = clock;
            _logger = logger;
            _token = token;
            _runner = runner ?? CommandProcess.Run;

            _startedAt = _clock.Now;
            _nextHeartbeatAt = _startedAt + _interval;
        }

        /// <summary>True when no wake process is running and the previous attempt has been recorded.</summary>
        public bool IsIdle
        {
            get { lock (_lock) return !_running; }
        }

        public bool WaitForIdle(int milliseconds)
        {
            return _idle.Wait(milliseconds);
        }

        /// <summary>Adds events to the wake buffer; ordering is preserved (spec section 6).</summary>
        public void OnEvents(IEnumerable<WorldEvent> events)
        {
            if (events == null) return;
            lock (_lock)
            {
                if (_disposed) return;
                var any = false;
                foreach (var ev in events)
                {
                    if (ev == null) continue;
                    if (_buffer.Count >= BufferCapacity)
                    {
                        _buffer.RemoveAt(0);
                        _truncated = true;
                    }
                    _buffer.Add(ev);
                    _merged++;
                    any = true;
                }
                if (!any) return;
                ResetIdleLocked();
                OpenWindowLocked(_clock.Now);
            }
        }

        /// <summary>Observer presence changes always trigger, even when the matching event is throttled.</summary>
        public void OnObserverChanged(bool present)
        {
            lock (_lock)
            {
                if (_disposed) return;
                _observerGeneration++;
                _merged++;
                ResetIdleLocked();
                OpenWindowLocked(_clock.Now);
            }
        }

        /// <summary>An accepted plan ends the idle sequence but does not itself wake the Agent.</summary>
        public void OnPlanAccepted()
        {
            lock (_lock)
            {
                if (_disposed) return;
                _planAcceptedSinceWake = true;
                ResetIdleLocked();
            }
        }

        /// <summary>Called by the host tick; starts a background run when the window and limits allow.</summary>
        public void Tick()
        {
            string reason = null;
            WorldEvent[] events = null;
            int observerGeneration = 0;
            long heartbeatGeneration = 0;
            int merged = 0;
            bool truncated = false;
            TimeSpan timeout = TimeSpan.Zero;
            DateTime now;

            lock (_lock)
            {
                if (_disposed) return;
                now = _clock.Now;

                if (_heartbeatGeneration == _heartbeatDelivered && now >= _nextHeartbeatAt)
                {
                    _heartbeatGeneration++;
                    _merged++;
                    OpenWindowLocked(now);
                }

                if (_running || !_windowOpen) return;
                if (now < _windowStart + CoalesceWindow) return;
                if (_retryAfter.HasValue && now < _retryAfter.Value) return;
                if (_lastWake.HasValue && now - _lastWake.Value < _minGap) return;

                PruneAttemptsLocked(now);
                var hasEvents = _buffer.Count > 0;
                var hasObserver = _observerGeneration > _observerDelivered;
                var hasHeartbeat = _heartbeatGeneration > _heartbeatDelivered;

                if (_maxPerHour > 0 && _attempts.Count >= _maxPerHour)
                {
                    if (!hasEvents && !hasObserver)
                    {
                        // A heartbeat alone never queues past the hourly cap: skip this beat and
                        // let the next interval try again.
                        if (hasHeartbeat)
                        {
                            _heartbeatDelivered = _heartbeatGeneration;
                            _nextHeartbeatAt = now + _interval;
                        }
                        _windowOpen = false;
                    }
                    return;
                }

                if (!hasEvents && !hasObserver && !hasHeartbeat)
                {
                    _windowOpen = false;
                    return;
                }

                reason = hasEvents ? "events" : hasObserver ? "observer" : "heartbeat";
                events = _buffer.ToArray();
                observerGeneration = _observerGeneration;
                heartbeatGeneration = _heartbeatGeneration;
                merged = _merged;
                truncated = _truncated;
                _merged = 0;
                timeout = _timeout;

                _running = true;
                _windowOpen = false;
                _lastWake = now;
                _attempts.Add(now);
                _idle.Reset();
            }

            var payload = JsonSerializer.Serialize(new WakePayload
            {
                Wake = reason,
                At = now,
                Events = events,
                Truncated = truncated
            }, AirJson.Compact);

            var started = Stopwatch.StartNew();
            _run = Task.Run(() => Execute(reason, events, observerGeneration, heartbeatGeneration,
                merged, truncated, payload, timeout, started));
        }

        private void Execute(string reason, WorldEvent[] events, int observerGeneration, long heartbeatGeneration,
            int merged, bool truncated, string payload, TimeSpan timeout, Stopwatch stopwatch)
        {
            CommandResult result;
            try
            {
                result = _runner(_command, payload, timeout, _cts.Token);
            }
            catch (Exception)
            {
                result = new CommandResult { Started = false, ExitCode = -1 };
            }
            stopwatch.Stop();

            var duration = (long)stopwatch.Elapsed.TotalMilliseconds;
            var succeeded = result != null && result.Succeeded;
            var failures = 0;
            var backoff = TimeSpan.Zero;

            lock (_lock)
            {
                if (_disposed)
                {
                    _running = false;
                    _idle.Set();
                    return;
                }

                if (succeeded)
                {
                    foreach (var ev in events) _buffer.Remove(ev);
                    _truncated = false;
                    if (observerGeneration > _observerDelivered) _observerDelivered = observerGeneration;
                    if (heartbeatGeneration > _heartbeatDelivered) _heartbeatDelivered = heartbeatGeneration;
                    _failures = 0;
                    _retryAfter = null;

                    var empty = reason == "heartbeat" && events.Length == 0 && !_planAcceptedSinceWake;
                    if (empty)
                    {
                        _emptyHeartbeats++;
                        if (_emptyHeartbeats >= 3)
                        {
                            _emptyHeartbeats = 0;
                            var doubled = TimeSpan.FromTicks(_interval.Ticks * 2);
                            _interval = doubled > MaxInterval ? MaxInterval : doubled;
                        }
                    }
                    else
                    {
                        _emptyHeartbeats = 0;
                    }

                    _planAcceptedSinceWake = false;
                    _nextHeartbeatAt = _lastWake.Value + _interval;

                    // Triggers that arrived while the process was running get their own window.
                    if (_buffer.Count > 0 || _observerGeneration > _observerDelivered ||
                        _heartbeatGeneration > _heartbeatDelivered)
                        OpenWindowLocked(_clock.Now);
                }
                else
                {
                    _failures++;
                    failures = _failures;
                    backoff = FailureDelay(_failures);
                    _retryAfter = _clock.Now + backoff;
                    OpenWindowLocked(_clock.Now);
                }

                _running = false;
                _idle.Set();
            }

            if (_logger == null) return;

            var exit = result == null ? "none" : (result.TimedOut ? "timeout" : result.ExitCode.ToString());
            _logger.Info("wake " + (succeeded ? "ok" : "failed")
                + " reason=" + reason
                + " merged=" + merged
                + " events=" + events.Length
                + " truncated=" + (truncated ? "true" : "false")
                + " exit=" + exit
                + " duration_ms=" + duration
                + (succeeded ? " backoff=none" : " failures=" + failures + " backoff_s=" + (long)Math.Ceiling(backoff.TotalSeconds)));

            if (result == null) return;
            LogOutput("stdout", result.StandardOutput);
            LogOutput("stderr", result.StandardError);
        }

        private void LogOutput(string name, string text)
        {
            if (string.IsNullOrEmpty(text) || _logger == null) return;
            var safe = _token == null ? text : Redaction.Apply(text, _token);
            if (safe.Length > 4000) safe = safe.Substring(0, 4000);
            _logger.Debug("wake " + name + ": " + safe);
        }

        /// <summary>10 s, 30 s, 2 min, 5 min, 15 min; five consecutive failures pause 30 min before probing.</summary>
        internal static TimeSpan FailureDelay(int failures)
        {
            switch (failures)
            {
                case 1: return TimeSpan.FromSeconds(10);
                case 2: return TimeSpan.FromSeconds(30);
                case 3: return TimeSpan.FromMinutes(2);
                case 4: return TimeSpan.FromMinutes(5);
                case 5: return TimeSpan.FromMinutes(15);
                default: return TimeSpan.FromMinutes(30);
            }
        }

        private void ResetIdleLocked()
        {
            _interval = _baseInterval;
            _emptyHeartbeats = 0;
            var baseline = _lastWake ?? _startedAt;
            _nextHeartbeatAt = baseline + _interval;
        }

        private void OpenWindowLocked(DateTime now)
        {
            if (_windowOpen) return;
            _windowOpen = true;
            _windowStart = now;
        }

        private void PruneAttemptsLocked(DateTime now)
        {
            _attempts.RemoveAll(t => now - t >= TimeSpan.FromHours(1));
        }

        public void Dispose()
        {
            Task run;
            lock (_lock)
            {
                if (_disposed) return;
                _disposed = true;
                run = _run;
            }

            try { _cts.Cancel(); } catch (Exception) { }
            try { if (run != null) run.Wait(2000); } catch (Exception) { }
        }

        // The scheduler only needs observer presence; the other listener calls are not wake triggers.
        void IWorldListener.OnSegmentStarted(ActiveSegment segment, SelfState self) { }
        void IWorldListener.OnSegmentFinished(ActiveSegment segment, SelfState self, bool interrupted) { }
        void IWorldListener.OnObjectStateChanged(string objectId, string key, string value) { }
        void IWorldListener.OnGazeChanged(string gaze) { }

        private sealed class WakePayload
        {
            public string Wake { get; set; }
            public DateTime At { get; set; }
            public IReadOnlyList<WorldEvent> Events { get; set; }
            public bool Truncated { get; set; }
        }
    }

    internal delegate CommandResult WakeCommandRunner(string command, string payload, TimeSpan timeout,
        CancellationToken cancellationToken);
}
