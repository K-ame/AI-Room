using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using AIRoom.Core;
using AIRoom.Host;

namespace AIRoom.Tests
{
    // These tests cover pieces that are already implemented in the foundation. They must keep passing.

    public sealed class RoomValidatorTests
    {
        [Spec("RV-01", "the sample room is valid")]
        public void SampleRoomIsValid()
        {
            var problems = RoomValidator.Validate(Fx.Room());
            Assert.Equal(0, problems.Count, string.Join("; ", problems));
        }

        [Spec("RV-02", "common authoring mistakes are all reported")]
        public void ReportsMistakes()
        {
            var room = Fx.Room();
            room.Schema = "nonsense";
            room.Objects.Add(new ObjectDef { Id = "sofa_01", Zone = "sofa_area" });                    // duplicate id
            room.Objects.First(o => o.Id == "bookshelf_01").Zone = "nowhere";                          // unknown zone
            room.Objects.First(o => o.Id == "desk_pc").Affordances[0].Anchor = "desk_chair/nope";      // unknown anchor
            room.Objects.First(o => o.Id == "cup_01").State["fill"] = "overflowing";                   // value not allowed
            room.Cameras[0].ApproachAnchor.Pos = new float[] { 2, 0 };
            room.Start.Anchor = "ghost/anchor";

            var all = string.Join("\n", RoomValidator.Validate(room));
            Assert.Contains(all, "schema");
            Assert.Contains(all, "重复");
            Assert.Contains(all, "zone 不存在");
            Assert.Contains(all, "anchor 不存在");
            Assert.Contains(all, "不在允许范围内");
            Assert.Contains(all, "approach_anchor");
            Assert.Contains(all, "start.anchor 不存在");
        }
    }

    public sealed class LifeLogTests
    {
        [Spec("LL-01", "the log keeps a rolling window and formats recent entries")]
        public void RollingWindowAndFormat()
        {
            var log = new LifeLog(5);                       // capacity is floored at 10
            var t = new DateTime(2026, 11, 3, 10, 0, 0);
            for (int i = 0; i < 15; i++) log.Add(t.AddMinutes(i), "auto", "e" + i);
            Assert.Equal(10, log.Count);
            var recent = log.Recent(3, t.AddMinutes(20));
            Assert.SequenceEqual(new[] { "10:12 e12", "10:13 e13", "10:14 e14" }, recent);

            var other = new LifeLog(10);
            other.Add(t.AddDays(-1), "agent", "yesterday");
            Assert.SequenceEqual(new[] { "11-02 10:00 yesterday" }, other.Recent(1, t));
        }

        [Spec("LL-02", "blank notes are ignored and text is trimmed")]
        public void IgnoresBlank()
        {
            var log = new LifeLog(10);
            var t = new DateTime(2026, 11, 3, 10, 0, 0);
            log.Add(t, "agent", "   ");
            log.Add(t, "agent", null);
            log.Add(t, "agent", "  hello  ");
            Assert.Equal(1, log.Count);
            Assert.Equal("hello", log.All()[0].Text);
        }
    }

    public sealed class EventGateTests
    {
        [Spec("EG-01", "events are throttled per type and per hour")]
        public void Throttles()
        {
            var t = new DateTime(2026, 11, 3, 10, 0, 0);
            var gate = new EventGate(5, 2);
            WorldEvent E(string name, int minute) { return new WorldEvent { Event = name, At = t.AddMinutes(minute) }; }

            var passed = gate.Filter(new[] { E("a", 0), E("a", 2), E("b", 3), E("c", 4), E("a", 61) });
            Assert.SequenceEqual(new[] { "a@0", "b@3", "a@61" }, passed.Select(e => e.Event + "@" + (int)(e.At - t).TotalMinutes));
        }
    }

    public sealed class ClockTests
    {
        [Spec("CK-01", "manual and scaled clocks behave")]
        public void Clocks()
        {
            var manual = new ManualClock(new DateTime(2026, 1, 1, 0, 0, 0));
            manual.AdvanceMinutes(90);
            Assert.Equal(new DateTime(2026, 1, 1, 1, 30, 0), manual.Now);

            var start = new DateTime(2026, 1, 1, 0, 0, 0);
            var scaled = new ScaledClock(3600, start);
            Thread.Sleep(100);
            Assert.True((scaled.Now - start).TotalSeconds > 120, "scaled clock should run fast");
        }
    }

    public sealed class JsonConventionTests
    {
        [Spec("JS-01", "AirJson writes snake_case, omits nulls, keeps Chinese readable, reads case-insensitively")]
        public void Conventions()
        {
            var request = S.Req(true, S.Use("bookshelf_01", "read", 25), S.Emote("开心"));
            var json = JsonSerializer.Serialize(request, AirJson.Compact);
            Assert.Contains(json, "\"duration_min\":25");
            Assert.Contains(json, "\"replace\":true");
            Assert.NotContains(json, "hold_s");
            Assert.Contains(json, "开心");

            var back = JsonSerializer.Deserialize<PlanRequest>(json.Replace("duration_min", "DURATION_MIN"), AirJson.Compact);
            Assert.Equal(25.0, back.Steps[0].DurationMin.Value);
            Assert.Equal("开心", back.Steps[1].Emotion);
        }

        [Spec("JS-02", "the sample room loads into the DTOs")]
        public void SampleRoomLoads()
        {
            var room = Fx.Room();
            Assert.Equal("studio_01", room.Id);
            Assert.Equal(7, room.Objects.Count);
            Assert.Equal("desk_chair/seat", room.Objects[1].Affordances[0].Anchor);
            Assert.Equal(2.0f, room.PrimaryCamera().ApproachAnchor.Pos[0]);
            Assert.Equal("half", room.Objects.First(o => o.Id == "cup_01").State["fill"]);
        }

        [Spec("JS-03", "tools.json defines the three tools")]
        public void ToolsContract()
        {
            using (var doc = JsonDocument.Parse(Fx.ReadRepoFile("schemas", "tools.json")))
            {
                var tools = doc.RootElement.GetProperty("tools").EnumerateArray().ToList();
                Assert.SequenceEqual(new[] { "room_observe", "room_plan", "room_log" }, tools.Select(t => t.GetProperty("name").GetString()));
                foreach (var tool in tools) Assert.Equal("object", tool.GetProperty("inputSchema").GetProperty("type").GetString());
            }
        }

        [Spec("JS-04", "snapshot DTOs survive a JSON round trip")]
        public void SnapshotRoundTrip()
        {
            var t = Fx.T0.AddSeconds(2.5222);
            var snapshot = new WorldSnapshot
            {
                RoomId = "studio_01",
                Cursor = t,
                Self = new SelfState { AnchorKey = "desk_chair/seat", Zone = "desk_area", Pos = new[] { 0.5f, 0.9f }, Posture = "sitting", LastEmotion = "calm" },
                ObjectStates = new Dictionary<string, Dictionary<string, string>> { { "cup_01", new Dictionary<string, string> { { "fill", "half" } } } },
                Queue = new List<PlanStep> { S.Idle("sit", "sofa_01", 15) },
                Pending = new List<Segment> { new Segment { Kind = SegKinds.Use, Verb = "read", ObjectId = "bookshelf_01", Seconds = 1500, HasPose = true, ToPos = new[] { 3.5f, 0.5f }, Sets = new Dictionary<string, string> { { "fill", "empty" } } } },
                Current = new ActiveSegment { Segment = new Segment { Kind = SegKinds.Travel, Verb = "go_to", Seconds = 2.5222 }, Start = Fx.T0, End = t },
                ObserverPresent = true,
                ObserverSince = Fx.T0,
                LastCameraApproach = Fx.T0.AddMinutes(-5),
                LastDaypart = "night",
                Log = new List<LifeLogEntry> { new LifeLogEntry { At = Fx.T0, Kind = "agent", Text = "你好" } }
            };

            var json = JsonSerializer.Serialize(snapshot, AirJson.Indented);
            var back = JsonSerializer.Deserialize<WorldSnapshot>(json, AirJson.Indented);

            Assert.Equal(snapshot.Cursor.Ticks, back.Cursor.Ticks);
            Assert.Equal("sitting", back.Self.Posture);
            Assert.Equal(0.9f, back.Self.Pos[1]);
            Assert.Equal("half", back.ObjectStates["cup_01"]["fill"]);
            Assert.Equal("sofa_01", back.Queue[0].At);
            Assert.Equal("empty", back.Pending[0].Sets["fill"]);
            Assert.Equal(t.Ticks, back.Current.End.Ticks);
            Assert.Equal(snapshot.LastCameraApproach.Value.Ticks, back.LastCameraApproach.Value.Ticks);
            Assert.Equal("你好", back.Log[0].Text);
        }
    }
}
