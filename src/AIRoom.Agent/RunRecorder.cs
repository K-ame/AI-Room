using System;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;

namespace AIRoom.Agent
{
    /// <summary>Writes the run metadata, the human-readable log, one JSONL line per wake, and raw responses.</summary>
    public sealed class RunRecorder : IDisposable
    {
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        private readonly string _root;
        private readonly string _rawDir;
        private readonly StreamWriter _wakes;
        private readonly StreamWriter _log;
        private readonly object _lock = new object();

        public RunRecorder(string outputDir, JsonObject runInfo, string prompt)
        {
            _root = Path.GetFullPath(string.IsNullOrWhiteSpace(outputDir) ? "airroom-agent-run" : outputDir);
            if (File.Exists(Path.Combine(_root, "wakes.jsonl")))
            {
                _root = Path.Combine(_root, "run-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
            }
            _rawDir = Path.Combine(_root, "raw");
            Directory.CreateDirectory(_rawDir);

            File.WriteAllText(Path.Combine(_root, "run.json"),
                (runInfo ?? new JsonObject()).ToJsonString(AgentJson.Indented), Utf8);
            File.WriteAllText(Path.Combine(_root, "prompt.md"), prompt ?? "", Utf8);

            _wakes = new StreamWriter(new FileStream(
                Path.Combine(_root, "wakes.jsonl"), FileMode.Append, FileAccess.Write, FileShare.Read), Utf8);
            _log = new StreamWriter(new FileStream(
                Path.Combine(_root, "agent.log"), FileMode.Append, FileAccess.Write, FileShare.Read), Utf8);
            _wakes.AutoFlush = true;
            _log.AutoFlush = true;
        }

        public string Root
        {
            get { return _root; }
        }

        public void Raw(string name, string text)
        {
            File.WriteAllText(Path.Combine(_rawDir, name), text ?? "", Utf8);
        }

        public void Raw(string name, JsonNode node)
        {
            Raw(name, node == null ? "" : node.ToJsonString(AgentJson.Indented));
        }

        public void Wake(JsonObject record)
        {
            lock (_lock)
            {
                _wakes.WriteLine((record ?? new JsonObject()).ToJsonString(AgentJson.Compact));
            }
        }

        public void Log(string message)
        {
            string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + (message ?? "");
            Console.WriteLine(line);
            lock (_lock)
            {
                _log.WriteLine(line);
            }
        }

        public void Dispose()
        {
            lock (_lock)
            {
                _wakes.Dispose();
                _log.Dispose();
            }
        }
    }
}
