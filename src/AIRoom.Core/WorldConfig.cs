namespace AIRoom.Core
{
    /// <summary>Tunable behavior of the world. Every number here is an initial value meant to be adjusted.</summary>
    public class WorldConfig
    {
        // --- movement (logic-only world: positions come from anchors, otherwise a default) ---
        public double WalkSpeedMps { get; set; } = 1.2;
        public double MinWalkSeconds { get; set; } = 2;
        public double DefaultWalkSeconds { get; set; } = 10;

        // --- plan limits ---
        public int MaxStepsPerPlan { get; set; } = 5;
        public int MaxQueue { get; set; } = 8;
        public double MinDurationMin { get; set; } = 0.5;
        public double MaxDurationMin { get; set; } = 240;
        public double DefaultIdleMin { get; set; } = 10;
        public double DefaultUseMin { get; set; } = 5;
        public double MinHoldS { get; set; } = 1;
        public double MaxHoldS { get; set; } = 10;
        public double DefaultHoldS { get; set; } = 4;
        public double DefaultLookS { get; set; } = 3;
        public int MaxTextLength { get; set; } = 200;

        // --- rarity guard for approach_camera (0 disables the cooldown) ---
        public int CameraCooldownMin { get; set; } = 90;

        /// <summary>Pure-bystander mode: the agent is told nothing about the observer or the camera.</summary>
        public bool BystanderMode { get; set; }

        // --- observe ---
        public int RecentLogCount { get; set; } = 6;
        public int MaxNearby { get; set; } = 20;
        public int MinWakeHintMin { get; set; } = 5;
        public int MaxWakeHintMin { get; set; } = 60;
        public int DefaultWakeHintMin { get; set; } = 10;

        // --- life log ---
        public int LogCapacity { get; set; } = 1000;

        /// <summary>
        /// Language of the World's own agent-facing text: auto log entries and plan rejection
        /// details. "zh" (default), "en" or "ja"; room labels and agent notes are never translated.
        /// </summary>
        public string Locale { get; set; } = WorldText.DefaultLocale;

        // --- event outlet throttle ---
        public double EventMinIntervalMin { get; set; } = 5;
        public int EventMaxPerHour { get; set; } = 6;
    }
}
