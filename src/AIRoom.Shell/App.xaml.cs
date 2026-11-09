using System;
using System.Windows;
using AIRoom.Shell.Data;
using AIRoom.Shell.Localization;

namespace AIRoom.Shell
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            DispatcherUnhandledException += (_, args) =>
            {
                ShellLog.Error("Unhandled UI exception", args.Exception);
            };

            var paths = new AppPaths();
            var settings = SettingsStore.Load(paths);
            // A player that exited while the shell was down leaves its change set here.
            SettingsStore.ApplyPending(paths, settings);
            LocalizationManager.Instance.SetLanguage(settings.Common.Language);
            ThemeManager.Apply(settings.Common.Theme);
            var window = new MainWindow(paths, settings);
            MainWindow = window;
            window.Show();
        }
    }
}
