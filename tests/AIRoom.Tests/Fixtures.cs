using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using AIRoom.Core;
using AIRoom.Host;

namespace AIRoom.Tests
{
    /// <summary>Shared test data and helpers. Positions below are the floor coordinates [x, z] of anchors in samples/rooms/studio_01.room.airoom.json.</summary>
    internal static class Fx
    {
        /// <summary>The fixed "now" of most tests: night, 22:40.</summary>
        public static readonly DateTime T0 = new DateTime(2026, 11, 3, 22, 40, 0);

        public static readonly (double X, double Z) DeskSeat = (0.5, 0.9);
        public static readonly (double X, double Z) SofaSeat = (3.5, 3.0);
        public static readonly (double X, double Z) ShelfFront = (3.5, 0.5);
        public static readonly (double X, double Z) WindowFront = (2.0, 0.2);
        public static readonly (double X, double Z) CameraPoint = (2.0, 1.6);

        public static string RepoRoot
        {
            get
            {
                var dir = new DirectoryInfo(AppContext.BaseDirectory);
                while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AIRoom.sln"))) dir = dir.Parent;
                if (dir == null) throw new InvalidOperationException("AIRoom.sln not found above " + AppContext.BaseDirectory);
                return dir.FullName;
            }
        }

        public static string RoomPath
        {
            get { return Path.Combine(RepoRoot, "samples", "rooms", "studio_01.room.airoom.json"); }
        }

        public static string ReadRepoFile(params string[] parts)
        {
            return File.ReadAllText(Path.Combine(new[] { RepoRoot }.Concat(parts).ToArray()));
        }

        /// <summary>A fresh copy of the sample room (each call returns an independent instance).</summary>
        public static RoomDefinition Room()
        {
            return JsonSerializer.Deserialize<RoomDefinition>(File.ReadAllText(RoomPath), AirJson.Compact);
        }

        public static (World World, ManualClock Clock) NewWorld(WorldConfig config = null, RoomDefinition room = null, DateTime? start = null)
        {
            var clock = new ManualClock(start ?? T0);
            var world = new World(room ?? Room(), config ?? new WorldConfig(), clock);
            return (world, clock);
        }

        // ---- plan helpers ----

        public static PlanResult Accept(World world, params PlanStep[] steps)
        {
            return Accept(world, false, steps);
        }

        public static PlanResult Accept(World world, bool replace, params PlanStep[] steps)
        {
            var result = world.Plan(S.Req(replace, steps));
            Assert.True(result.Accepted, "plan should be accepted but: " + Reasons(result));
            return result;
        }

        public static string Reasons(PlanResult r)
        {
            if (r.Rejected == null || r.Rejected.Count == 0) return "(no rejections)";
            return string.Join("; ", r.Rejected.Select(x => "#" + x.Index + " " + x.Reason + " " + x.Detail));
        }

        // ---- misc helpers ----

        public static int Count<T>(IEnumerable<T> items)
        {
            return items == null ? 0 : items.Count();
        }

        public static Dictionary<string, string> Cup(ObserveResult o)
        {
            return o.Nearby.First(n => n.Id == "cup_01").State;
        }

        /// <summary>Walking time in seconds between two floor positions, as defined in world-core.md section 6.1.</summary>
        public static double Walk((double X, double Z) a, (double X, double Z) b, WorldConfig config = null)
        {
            var c = config ?? new WorldConfig();
            double dx = a.X - b.X, dz = a.Z - b.Z;
            return Math.Max(c.MinWalkSeconds, Math.Sqrt(dx * dx + dz * dz) / c.WalkSpeedMps);
        }

        public static string ObserveJson(World world)
        {
            return JsonSerializer.Serialize(world.Observe(), AirJson.Compact);
        }

        /// <summary>Rough token estimate: about 4 ASCII characters per token, about 1.5 tokens per non-ASCII character.</summary>
        public static double EstimateTokens(string text)
        {
            double tokens = 0;
            foreach (char ch in text) tokens += ch < 128 ? 0.25 : 1.5;
            return tokens;
        }

        public static T Clone<T>(T value)
        {
            return JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, AirJson.Compact), AirJson.Compact);
        }
    }

    /// <summary>Short builders for plan steps.</summary>
    internal static class S
    {
        public static PlanStep GoTo(string target) { return new PlanStep { Type = StepTypes.GoTo, Target = target }; }
        public static PlanStep Use(string obj, string verb, double? minutes = null) { return new PlanStep { Type = StepTypes.Use, Object = obj, Verb = verb, DurationMin = minutes }; }
        public static PlanStep Idle(string posture, string at = null, double? minutes = null) { return new PlanStep { Type = StepTypes.Idle, Posture = posture, At = at, DurationMin = minutes }; }
        public static PlanStep Look(string target, double? holdS = null) { return new PlanStep { Type = StepTypes.Look, Target = target, HoldS = holdS }; }
        public static PlanStep Emote(string emotion, double? intensity = null) { return new PlanStep { Type = StepTypes.Emote, Emotion = emotion, Intensity = intensity }; }
        public static PlanStep Say(string text) { return new PlanStep { Type = StepTypes.Say, Text = text }; }
        public static PlanStep Approach(double? holdS = null) { return new PlanStep { Type = StepTypes.ApproachCamera, HoldS = holdS }; }

        public static PlanRequest Req(bool replace, params PlanStep[] steps)
        {
            return new PlanRequest { Replace = replace, Steps = new List<PlanStep>(steps) };
        }
    }

    /// <summary>Records listener callbacks as short strings, in the order they arrive.</summary>
    internal sealed class RecordingListener : IWorldListener
    {
        private readonly object _lock = new object();
        private readonly List<string> _events = new List<string>();
        public Action<string> OnEvent { get; set; }

        public List<string> Events
        {
            get { lock (_lock) return new List<string>(_events); }
        }

        private void Add(string text)
        {
            lock (_lock) _events.Add(text);
            var hook = OnEvent;
            if (hook != null) hook(text);
        }

        public void OnSegmentStarted(ActiveSegment segment, SelfState self) { Add("start:" + segment.Segment.Verb); }
        public void OnSegmentFinished(ActiveSegment segment, SelfState self, bool interrupted) { Add("finish:" + segment.Segment.Verb + ":" + interrupted); }
        public void OnObjectStateChanged(string objectId, string key, string value) { Add("state:" + objectId + "." + key + "=" + value); }
        public void OnGazeChanged(string gaze) { Add("gaze:" + (gaze ?? "null")); }
        public void OnObserverChanged(bool present) { Add("observer:" + present); }
    }
}
