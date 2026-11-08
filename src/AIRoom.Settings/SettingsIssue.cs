using System;
using System.Collections.Generic;

namespace AIRoom.Settings
{
    /// <summary>One diagnostic from reading or validating a settings file (settings.md section 7.5).</summary>
    public sealed class SettingsIssue
    {
        public string Code { get; set; }
        public string Path { get; set; }
        public string Message { get; set; }
        public bool IsWarning { get; set; }

        public override string ToString()
        {
            return Code
                + (string.IsNullOrEmpty(Path) ? string.Empty : " [" + Path + "]")
                + ": " + Message;
        }
    }

    /// <summary>Author-declaration reason codes from settings.md section 7.5.</summary>
    public static class SettingsIssueCodes
    {
        public const string Invalid = "settings_invalid";
        public const string IdInvalid = "settings_id_invalid";
        public const string LabelInvalid = "settings_label_invalid";
        public const string TypeInvalid = "settings_type_invalid";
        public const string DefaultInvalid = "settings_default_invalid";
        public const string RangeInvalid = "settings_range_invalid";
        public const string ChoiceInvalid = "settings_choice_invalid";
        public const string RequirementUnknown = "settings_requirement_unknown";
        public const string RequirementCycle = "settings_requirement_cycle";
        public const string TooMany = "settings_too_many";
        public const string BindingUnknown = "settings_binding_unknown";
        public const string BindingTypeMismatch = "settings_binding_type_mismatch";
        public const string BindingDuplicate = "settings_binding_duplicate";

        /// <summary>Runtime-only: an application setting value was invalid and the default was used (R-SET-3).</summary>
        public const string ValueInvalid = "settings_value_invalid";

        /// <summary>Runtime-only: a stored user override was ignored or clamped (settings.md R-SET-3/R-SET-5).</summary>
        public const string OverrideInvalid = "settings_override_invalid";
    }

    public static class SettingsIssueList
    {
        public static bool HasErrors(IReadOnlyList<SettingsIssue> issues)
        {
            if (issues == null) return false;
            foreach (var issue in issues)
                if (issue != null && !issue.IsWarning) return true;
            return false;
        }

        public static bool HasWarnings(IReadOnlyList<SettingsIssue> issues)
        {
            if (issues == null) return false;
            foreach (var issue in issues)
                if (issue != null && issue.IsWarning) return true;
            return false;
        }

        public static List<SettingsIssue> Visible(IReadOnlyList<SettingsIssue> issues, bool warnings)
        {
            var list = new List<SettingsIssue>();
            if (issues == null) return list;
            foreach (var issue in issues)
                if (issue != null && issue.IsWarning == warnings) list.Add(issue);
            return list;
        }
    }
}
