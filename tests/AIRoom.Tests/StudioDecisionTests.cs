using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIRoom.Agent;
using AIRoom.Core;
using AIRoom.Host;

namespace AIRoom.Tests
{
    public sealed class StudioDecisionTests
    {
        private static JsonObject Facts()
        {
            var world = World.CreateStudio(StudioTests.Room(), StudioTests.Scene(), "private-session", new ManualClock(Fx.T0));
            var o = world.ObserveStudio();
            world.DecideStudio(new StudioRequest
            {
                SessionId = o.SessionId, RequestId = o.NextRequestId, Choice = o.Options.First(x => x.Verb == "work"),
                IfRevision = o.Revision
            });
            return JsonSerializer.SerializeToNode(world.ObserveStudio(), AirJson.Compact).AsObject();
        }

        [Spec("STUDIO-A01", "the model sees only decision facts, then one option is bound to its observed envelope")]
        public void Bind()
        {
            var facts = Facts();
            var before = facts.ToJsonString();
            var messages = StudioDecision.Messages(facts, "My desk");
            Assert.NotContains(messages.ToJsonString(), "private-session");
            Assert.NotContains(messages.ToJsonString(), "request_id");
            Assert.NotContains(messages.ToJsonString(), "revision");
            Assert.Contains(messages.ToJsonString(), "window_01");
            var options = facts["options"].AsArray();
            for (int i = 0; i < options.Count; i++)
            {
                var request = StudioDecision.Bind(facts, "{\"option\":" + (i + 1) + "}");
                Assert.Equal("private-session", (string)request["session_id"]);
                Assert.Equal(2L, (long)request["request_id"]);
                Assert.Equal("g1", (string)request["goal_id"]);
                Assert.Equal((long)facts["revision"], (long)request["if_revision"]);
                Assert.True(JsonNode.DeepEquals(request["choice"], options[i]));
                request["choice"]["target"] = "changed";
            }
            Assert.Equal(before, facts.ToJsonString());
        }

        [Spec("STUDIO-A02", "malformed or fabricated model choices never become room commands")]
        public void Reject()
        {
            var facts = Facts();
            foreach (string invalid in new[] { null, "not json", "[]", "{}", "1", "{\"option\":true}",
                "{\"option\":1.1}", "{\"option\":-1}", "{\"option\":0}", "{\"option\":99}",
                "{\"option\":\"1\"}", "{\"option\":1,\"target\":\"empty\"}", "{\"option\":1,\"option\":2}" })
                Assert.Throws<AgentException>(() => StudioDecision.Bind(facts, invalid));
        }
    }
}
