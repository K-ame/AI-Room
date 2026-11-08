using System.IO;
using AIRoom.Settings;

namespace AIRoom.Shell.Data
{
    /// <summary>
    /// Shell adapter for settings.airoom.json. Validation and binding rules live in AIRoom.Settings
    /// (settings.md section 7); a broken file never takes the room down, it only hides the declarations
    /// that failed.
    /// </summary>
    public static class AuthorSettingsReader
    {
        public const string FileName = AuthorSettingsValidator.FileName;

        public static AuthorSettingsDocument Read(string packageDirectory)
        {
            if (string.IsNullOrEmpty(packageDirectory)) return null;
            string path = Path.Combine(packageDirectory, FileName);
            if (!File.Exists(path)) return null;

            // Runtime reads ignore unknown fields (settings.md section 7.5): a newer author tool may add
            // fields this build does not know, and that must not hide the whole declaration.
            var validation = AuthorSettingsValidator.ReadFile(path, false);
            foreach (var issue in validation.Errors)
                ShellLog.Error("settings.airoom.json: " + issue);
            foreach (var issue in validation.Warnings)
                ShellLog.Info("settings.airoom.json: " + issue);
            return validation.Document;
        }
    }
}
