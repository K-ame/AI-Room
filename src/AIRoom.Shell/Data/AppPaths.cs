using System;
using System.IO;
using AIRoom.Shell.Localization;

namespace AIRoom.Shell.Data
{
    /// <summary>Per-user data directory (docs/spec/operations.md section 1).</summary>
    public sealed class AppPaths
    {
        public AppPaths(string root = null)
        {
            Root = root != null ? Path.GetFullPath(root) : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AIRoom");
            LibraryRoot = Path.Combine(Root, "library");
            ProjectsRoot = Path.Combine(Root, "projects");
            LogsRoot = Path.Combine(Root, "logs");
            SettingsPath = Path.Combine(Root, "settings.json");
            UsagePath = Path.Combine(Root, "usage.json");
            ProjectsIndexPath = Path.Combine(Root, "projects.json");
            InitializedPath = Path.Combine(Root, ".initialized");
            SeedRoot = Path.Combine(AppContext.BaseDirectory, "Seed", "studio_01");
        }

        public string Root { get; }
        public string LibraryRoot { get; }
        public string ProjectsRoot { get; }
        public string LogsRoot { get; }
        public string SettingsPath { get; }
        public string UsagePath { get; }
        public string ProjectsIndexPath { get; }
        public string InitializedPath { get; }
        public string SeedRoot { get; }

        public void Ensure()
        {
            Directory.CreateDirectory(Root);
            Directory.CreateDirectory(ProjectsRoot);
            Directory.CreateDirectory(LogsRoot);
        }

        public static string RelativeTime(DateTimeOffset? value)
        {
            LocalizationManager strings = LocalizationManager.Instance;
            if (!value.HasValue) return strings.Get("time.never");
            var span = DateTimeOffset.Now - value.Value;
            if (span.TotalSeconds < 60) return strings.Get("time.justNow");
            if (span.TotalMinutes < 60) return strings.FormatCount("time.minutesAgo", (int)span.TotalMinutes, ("count", (int)span.TotalMinutes));
            if (span.TotalHours < 24) return strings.FormatCount("time.hoursAgo", (int)span.TotalHours, ("count", (int)span.TotalHours));
            if (span.TotalDays < 2) return strings.Get("time.yesterday");
            if (span.TotalDays < 7) return strings.FormatCount("time.daysAgo", (int)span.TotalDays, ("count", (int)span.TotalDays));
            return value.Value.ToLocalTime().ToString("yyyy/M/d");
        }
    }
}
