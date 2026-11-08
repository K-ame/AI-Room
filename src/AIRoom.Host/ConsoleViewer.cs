using System;
using System.Globalization;
using System.IO;
using AIRoom.Core;

namespace AIRoom.Host
{
    /// <summary>Terminal viewer (host-api section 8). Read-only: it never changes the world.</summary>
    internal sealed class ConsoleViewer : IWorldListener, IDisposable
    {
        private readonly World _world;
        private readonly TextWriter _output;
        private readonly bool _interactive;
        private DateTime _lastDraw;

        public ConsoleViewer(World world, TextWriter output)
        {
            _world = world;
            _output = output;
            _interactive = ReferenceEquals(output, Console.Out) && !Console.IsOutputRedirected;
        }

        public void Tick(DateTime now)
        {
            if (!_interactive) return;
            if ((now - _lastDraw).TotalSeconds < 2) return;
            _lastDraw = now;
            Draw(now);
        }

        private void Draw(DateTime now)
        {
            var observe = _world.Observe();
            try { _output.Write("\u001b[2J\u001b[H"); } catch (Exception) { }
            _output.WriteLine("AI Room  " + now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + "  " + observe.Time.Daypart);
            _output.WriteLine("at " + observe.Self.At + " (" + observe.Self.Zone + ", " + observe.Self.Posture + ")");
            if (observe.Self.Activity != null)
                _output.WriteLine("doing " + observe.Self.Activity.Verb + " " + observe.Self.Activity.Object +
                                  "  remaining " + observe.Self.Activity.RemainingMin.ToString("0.#", CultureInfo.InvariantCulture) + " min");
            else
                _output.WriteLine("doing nothing");
            _output.WriteLine("queued " + (observe.Self.Queued == null ? 0 : observe.Self.Queued.Count));
            if (observe.Observer != null)
                _output.WriteLine("observer " + (observe.Observer.Present ? "present" : "away"));
            foreach (var line in observe.Recent)
                _output.WriteLine("  " + line);
            _output.Flush();
        }

        public void OnSegmentStarted(ActiveSegment segment, SelfState self)
        {
            if (_interactive) return;
            _output.WriteLine(Stamp(segment.Start) + " start " + Describe(segment));
        }

        public void OnSegmentFinished(ActiveSegment segment, SelfState self, bool interrupted)
        {
            if (_interactive) return;
            _output.WriteLine(Stamp(segment.End) + (interrupted ? " interrupted " : " finish ") + Describe(segment));
        }

        private static string Describe(ActiveSegment segment)
        {
            var seg = segment.Segment;
            return seg.Kind + " " + (seg.Verb ?? "") + " " + (seg.ObjectId ?? seg.Label ?? "");
        }

        private static string Stamp(DateTime at)
        {
            return at.ToString("HH:mm", CultureInfo.InvariantCulture);
        }

        public void OnObjectStateChanged(string objectId, string key, string value)
        {
        }

        public void OnGazeChanged(string gaze)
        {
        }

        public void OnObserverChanged(bool present)
        {
        }

        public void Dispose()
        {
        }
    }
}
