using System;
using AIRoom.Packaging;
using AIRoom.Settings;
using AIRoom.Shell.Localization;

namespace AIRoom.Shell.Data
{
    /// <summary>
    /// Renders validator diagnostics for dialogs. The validators live in netstandard assemblies that
    /// predate the UI catalog and emit English machine messages; the shell shows one localized
    /// sentence per reason code plus the affected path, and keeps the raw message only for codes a
    /// newer package may introduce.
    /// </summary>
    public static class IssueText
    {
        public static string Package(PackageIssue issue)
        {
            if (issue == null) return string.Empty;
            return Line("validator.package." + issue.Code, "validator.package.unknown",
                issue.Code, issue.Path, issue.Message);
        }

        public static string Settings(SettingsIssue issue)
        {
            if (issue == null) return string.Empty;
            return Line("validator.settings." + issue.Code, "validator.settings.unknown",
                issue.Code, issue.Path, issue.Message);
        }

        private static string Line(string key, string fallbackKey, string code, string path, string message)
        {
            LocalizationManager catalog = LocalizationManager.Instance;
            string text = catalog.Get(key);
            if (string.Equals(text, key, StringComparison.Ordinal))
                text = catalog.Format(fallbackKey, ("code", code), ("message", message));
            return string.IsNullOrEmpty(path)
                ? catalog.Format("validator.line", ("message", text))
                : catalog.Format("validator.linePath", ("message", text), ("path", path));
        }
    }
}
