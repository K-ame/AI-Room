using System;
using AIRoom.Settings;

namespace AIRoom.Shell.Data
{
    /// <summary>
    /// Shell adapter for the settings engine (settings.md section 3.1). The model and file format live in
    /// AIRoom.Settings so they can be tested without WPF; this class only maps the shell's data path and
    /// writes diagnostics to the shell log.
    /// </summary>
    public static class SettingsStore
    {
        public static AppSettings Load(AppPaths paths)
        {
            var result = AppSettingsStore.Load(paths.SettingsPath);
            foreach (var issue in result.Issues)
                ShellLog.Info("settings: " + issue);
            if (result.RecoveredFromBackup)
                ShellLog.Info("settings: loaded the last usable backup");
            return result.Settings;
        }

        public static bool Save(AppPaths paths, AppSettings settings)
        {
            paths.Ensure();
            var result = AppSettingsStore.Save(paths.SettingsPath, settings);
            if (!result.Success)
            {
                ShellLog.Error("Could not write settings.json: " + result.Error);
                return false;
            }
            return true;
        }
    }

    public static class ThemeManager
    {
        public static void Apply(string theme)
        {
            var app = System.Windows.Application.Current;
            if (app == null) return;

            string source = theme == "light" ? "Themes/Light.xaml" : "Themes/Dark.xaml";
            var dictionaries = app.Resources.MergedDictionaries;
            for (int i = 0; i < dictionaries.Count; i++)
            {
                var dictionary = dictionaries[i];
                string current = dictionary.Source == null ? string.Empty : dictionary.Source.OriginalString;
                if (!current.EndsWith("Dark.xaml", StringComparison.OrdinalIgnoreCase) &&
                    !current.EndsWith("Light.xaml", StringComparison.OrdinalIgnoreCase))
                    continue;

                var replacement = new System.Windows.ResourceDictionary
                {
                    Source = new Uri(source, UriKind.Relative)
                };
                dictionaries[i] = replacement;
                return;
            }

            dictionaries.Add(new System.Windows.ResourceDictionary
            {
                Source = new Uri(source, UriKind.Relative)
            });
        }
    }
}
