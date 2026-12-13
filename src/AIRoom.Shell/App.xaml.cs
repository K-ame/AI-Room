using System;
using System.Windows;
using AIRoom.Shell.Data;
using AIRoom.Shell.Localization;
using AIRoom.Shell.Editor;
using AIRoom.Settings;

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

            if (e.Args.Length > 0 && e.Args[0] == "--ai-project")
            {
                LaunchEditor(e.Args);
                return;
            }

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

        private void LaunchEditor(string[] args)
        {
            if (args.Length < 2) { Shutdown(2); return; }
            string root = null;
            bool offscreen = false;
            for (int i = 2; i < args.Length; i++)
            {
                if (args[i] == "--offscreen") offscreen = true;
                else if (args[i] == "--data-dir" && i + 1 < args.Length) root = args[++i];
                else { Shutdown(2); return; }
            }
            try
            {
                var paths = new AppPaths(root);
                paths.Ensure();
                var settings = SettingsStore.Load(paths);
                LocalizationManager.Instance.SetLanguage(settings.Common.Language);
                ThemeManager.Apply(settings.Common.Theme);
                var local = ProjectSettingsStore.Load(args[1]);
                var editor = new EditorWindow(args[1], settings,
                    EditorSettings.Resolve(settings.Editor, local.Overlay), paths);
                editor.StartWithAuthoring = true;
                MainWindow = editor;
                if (offscreen)
                {
                    editor.ShowInTaskbar = false;
                    editor.ShowActivated = false;
                    editor.WindowStartupLocation = WindowStartupLocation.Manual;
                    editor.Left = editor.Top = -20000;
                }
                editor.Show();
            }
            catch (Exception ex)
            {
                ShellLog.Error("Editor launch failed", ex);
                Shutdown(1);
            }
        }
    }
}
