using System;
using System.IO;

namespace AIRoom.Shell.Data
{
    public static class ShellLog
    {
        private static readonly object Gate = new object();

        public static string FilePath
        {
            get
            {
                string root = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "AIRoom",
                    "logs");
                return Path.Combine(root, "shell.log");
            }
        }

        public static void Info(string message)
        {
            Write("INFO", message, null);
        }

        public static void Error(string message, Exception exception = null)
        {
            Write("ERROR", message, exception);
        }

        private static void Write(string level, string message, Exception exception)
        {
            try
            {
                lock (Gate)
                {
                    string path = FilePath;
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    string line = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz") +
                                  " [" + level + "] " + message;
                    if (exception != null) line += Environment.NewLine + exception;
                    File.AppendAllText(path, line + Environment.NewLine);
                }
            }
            catch
            {
                // Logging must never take the shell down.
            }
        }
    }
}
