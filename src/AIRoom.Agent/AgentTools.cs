using System;
using System.IO;
using System.Text.Json.Nodes;

namespace AIRoom.Agent
{
    /// <summary>Loads the shared tool definitions and converts them to the OpenAI function-calling shape.</summary>
    public static class AgentTools
    {
        public static string LoadEmbeddedJson(string resourceName)
        {
            var assembly = typeof(AgentTools).Assembly;
            using (var stream = assembly.GetManifestResourceStream(resourceName))
            {
                if (stream == null)
                {
                    throw new AgentException("embedded resource is missing: " + resourceName);
                }
                using (var reader = new StreamReader(stream))
                {
                    return reader.ReadToEnd();
                }
            }
        }

        public static JsonArray BuildOpenAiTools(string toolsJson)
        {
            var root = AgentJson.ParseObject(toolsJson, "tools.json");
            var tools = root["tools"] as JsonArray;
            if (tools == null) throw new AgentException("tools.json has no tools array");

            var result = new JsonArray();
            foreach (var node in tools)
            {
                var tool = node as JsonObject;
                if (tool == null) continue;

                string name = AgentJson.String(tool["name"]);
                string description = AgentJson.String(tool["description"]);
                var schema = tool["inputSchema"] as JsonObject;
                if (string.IsNullOrEmpty(name) || schema == null) continue;

                result.Add(new JsonObject
                {
                    ["type"] = "function",
                    ["function"] = new JsonObject
                    {
                        ["name"] = name,
                        ["description"] = description ?? "",
                        ["parameters"] = schema.DeepClone()
                    }
                });
            }
            return result;
        }
    }
}
