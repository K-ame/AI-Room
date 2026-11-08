namespace AIRoom.Agent
{
    /// <summary>Everything the reference wake client needs. Parsed in Program.cs; tests build it directly.</summary>
    public sealed class AgentOptions
    {
        public string Url { get; set; } = "http://127.0.0.1:8765";
        public string TokenFile { get; set; }
        public string PromptPath { get; set; }
        public string OutputDir { get; set; } = "airroom-agent-run";

        public string BaseUrl { get; set; } = "https://api.deepseek.com";
        public string Model { get; set; } = "deepseek-chat";
        public string ApiKey { get; set; }
        public double Temperature { get; set; } = 1.0;

        public int MinSleepMin { get; set; } = 5;
        public int MaxSleepMin { get; set; } = 60;
        public int DefaultSleepMin { get; set; } = 10;
        public int MaxRounds { get; set; } = 8;
        public int MaxPlanRetries { get; set; } = 1;

        /// <summary>0 means unlimited. --once sets this to 1.</summary>
        public int MaxWakes { get; set; }

        /// <summary>0 means unlimited. Stops before starting another wake after this many minutes.</summary>
        public int DurationMin { get; set; }

        public string StopFile { get; set; }
        public bool Verbose { get; set; }

        /// <summary>A short unique prefix for plan ids; generated at startup.</summary>
        public string RunId { get; set; }
    }
}
