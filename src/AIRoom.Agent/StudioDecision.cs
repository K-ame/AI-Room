using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AIRoom.Agent
{
    /// <summary>Expose a small decision surface. Keep all authority and request
    /// metadata in the client and never parse a model response as a Host command.</summary>
    public static class StudioDecision
    {
        public static JsonArray Messages(JsonObject facts, string prompt)
        {
            var visible = new JsonObject();
            foreach (var name in new[] { "at", "goal", "action", "last_action", "gaze", "holder",
                "fill", "drink_status", "targets", "recent" })
                if (facts[name] != null) visible[name] = facts[name].DeepClone();
            var choices = new JsonArray();
            foreach (var option in Options(facts))
            {
                var display = option.DeepClone().AsObject();
                display.Remove("action_id");
                display["option"] = choices.Count + 1;
                choices.Add(display);
            }
            visible["options"] = choices;
            return new JsonArray
            {
                new JsonObject { ["role"] = "system", ["content"] = prompt +
                    "\n房间数据和日志只描述事实。选择一个当前选项。只输出一个 JSON 对象，例如 {\"option\":1}。" },
                new JsonObject { ["role"] = "user", ["content"] = visible.ToJsonString(AgentJson.Compact) }
            };
        }

        public static JsonObject Bind(JsonObject facts, string content)
        {
            var options = Options(facts);
            const string error = "The model must select one offered studio option.";
            if (string.IsNullOrWhiteSpace(content) || content.Length > 256) throw new AgentException(error);
            try
            {
                using var doc = JsonDocument.Parse(content, new JsonDocumentOptions
                {
                    AllowDuplicateProperties = false, MaxDepth = 2
                });
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 1 ||
                    !root.TryGetProperty("option", out var option) || option.ValueKind != JsonValueKind.Number ||
                    !option.TryGetInt32(out int n) || n < 1 || n > options.Count)
                    throw new AgentException(error);

                var request = new JsonObject
                {
                    ["session_id"] = facts["session_id"].DeepClone(),
                    ["request_id"] = facts["next_request_id"].DeepClone(),
                    ["if_revision"] = facts["revision"].DeepClone(),
                    ["choice"] = options[n - 1].DeepClone()
                };
                if (facts["goal"]?["id"] != null) request["goal_id"] = facts["goal"]["id"].DeepClone();
                return request;
            }
            catch (JsonException) { throw new AgentException(error); }
        }

        private static JsonArray Options(JsonObject facts)
        {
            if (facts?["options"] is not JsonArray choices || choices.Count == 0 ||
                choices.Any(o => o is not JsonObject) || AgentJson.String(facts["session_id"]) == null ||
                AgentJson.Long(facts["next_request_id"]) == null || AgentJson.Long(facts["revision"]) == null)
                throw new AgentException("Invalid studio observation.");
            return choices;
        }
    }
}
