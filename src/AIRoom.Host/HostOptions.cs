using System.IO;
using AIRoom.Core;

namespace AIRoom.Host
{
    /// <summary>Everything the host needs. Fields mirror the command-line options in docs/spec/host-api.md section 1.</summary>
    public sealed class HostOptions
    {
        public string RoomPath { get; set; }
        public string StudioScene { get; set; }
        /// <summary>0 picks a free port.</summary>
        public int Port { get; set; } = 8765;
        /// <summary>Explicit data directory; null uses the platform default (operations section 1).</summary>
        public string DataDirectory { get; set; }
        /// <summary>Use airoom-data next to the executable instead of the platform data directory.</summary>
        public bool Portable { get; set; }
        /// <summary>Defaults to &lt;data&gt;/token when null. The v0.1 token is migrated once.</summary>
        public string TokenFile { get; set; }
        /// <summary>Defaults to &lt;data&gt;/state/airoom-state.json when null.</summary>
        public string StatePath { get; set; }
        public bool Persist { get; set; } = true;
        /// <summary>Rolling file log in &lt;data&gt;/logs (operations section 2).</summary>
        public bool Logging { get; set; } = true;
        /// <summary>"info" (default) or "debug".</summary>
        public string LogLevel { get; set; } = "info";
        /// <summary>Injected by the program and tests; created from Logging/LogLevel when null.</summary>
        internal HostLogger Logger { get; set; }
        /// <summary>One host per data directory (operations section 7); disable only for tests.</summary>
        public bool LockEnabled { get; set; } = true;
        /// <summary>Write a local minidump when the top level catches an exception (Windows only).</summary>
        public bool Minidump { get; set; } = true;
        public bool Diagnose { get; set; }
        public string DiagnosePath { get; set; }
        public string ConfigPath { get; set; }
        /// <summary>Overrides ConfigPath when set (used by tests).</summary>
        public WorldConfig WorldConfig { get; set; }
        public double Speed { get; set; } = 1;
        public bool Bystander { get; set; }
        public bool View { get; set; }
        public bool MockAgent { get; set; }
        public int? MockSeed { get; set; }
        public string WebhookUrl { get; set; }
        public string WebhookCommand { get; set; }
        /// <summary>Local wake command; empty disables the Agent wake scheduler (agent-wake section 1).</summary>
        public string WakeCommand { get; set; }
        public int WakeIntervalMin { get; set; } = 12;
        public int WakeTimeoutS { get; set; } = 60;
        /// <summary>0 means unlimited.</summary>
        public int WakeMaxPerHour { get; set; } = 60;
        public int WakeMinGapS { get; set; } = 10;
        /// <summary>Tests inject a fake runner; null runs the command as a child process.</summary>
        internal WakeCommandRunner WakeRunner { get; set; }
        /// <summary>Overrides Speed when set (tests inject a ManualClock).</summary>
        public IClock Clock { get; set; }
        /// <summary>Where the host writes its console output. Defaults to Console.Out.</summary>
        public TextWriter Output { get; set; }
        /// <summary>Tests set this to false and call AirRoomHost.TickOnce() themselves.</summary>
        public bool BackgroundTick { get; set; } = true;
    }
}
