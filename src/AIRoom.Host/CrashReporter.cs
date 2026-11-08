using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace AIRoom.Host
{
    /// <summary>
    /// Local crash artifacts (operations section 4): a redacted plain-text summary always, and on
    /// Windows an optional minidump. Nothing is uploaded and at most three dumps are kept.
    /// </summary>
    internal static class CrashReporter
    {
        private const int MaxDumps = 3;
        private const long MaxDumpBytes = 200L * 1024 * 1024;
        private const uint MiniDumpNormal = 0;

        public static void Record(string dataDirectory, Exception exception, bool minidump, HostLogger logger)
        {
            try
            {
                var directory = HostDataPaths.CrashDirectory(dataDirectory);
                System.IO.Directory.CreateDirectory(directory);

                var summary = "time: " + DateTimeOffset.Now.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", CultureInfo.InvariantCulture)
                    + Environment.NewLine
                    + "type: " + (exception == null ? "unknown" : exception.GetType().FullName)
                    + Environment.NewLine
                    + "message: " + (exception == null ? string.Empty : exception.Message)
                    + Environment.NewLine + Environment.NewLine
                    + (exception == null ? string.Empty : exception.ToString());
                File.WriteAllText(Path.Combine(directory, "last-crash.txt"),
                    Redaction.Apply(summary), new UTF8Encoding(false));

                if (minidump && OperatingSystem.IsWindows())
                    TryWriteDump(directory, logger);

                TrimDumps(directory);
            }
            catch (Exception ex)
            {
                if (logger != null) logger.Warn("could not write the crash report: " + ex.GetType().Name);
            }
        }

        private static void TryWriteDump(string directory, HostLogger logger)
        {
            try
            {
                var path = Path.Combine(directory,
                    "crash-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".dmp");
                using (var process = Process.GetCurrentProcess())
                using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    var ok = MiniDumpWriteDump(process.Handle, (uint)process.Id, file.SafeFileHandle,
                        MiniDumpNormal, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                    if (!ok)
                    {
                        file.Close();
                        try { File.Delete(path); } catch (Exception) { }
                        if (logger != null) logger.Warn("the minidump could not be written");
                    }
                }
            }
            catch (Exception ex)
            {
                if (logger != null) logger.Warn("the minidump could not be written: " + ex.GetType().Name);
            }
        }

        private static void TrimDumps(string directory)
        {
            var dumps = new DirectoryInfo(directory).GetFiles("*.dmp")
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .ToList();
            for (int i = 0; i < dumps.Count; i++)
            {
                if (i >= MaxDumps || dumps[i].Length > MaxDumpBytes)
                {
                    try { dumps[i].Delete(); } catch (Exception) { }
                }
            }
        }

        [DllImport("Dbghelp.dll", SetLastError = true)]
        private static extern bool MiniDumpWriteDump(IntPtr hProcess, uint processId, SafeFileHandle hFile,
            uint dumpType, IntPtr exceptionParam, IntPtr userStreamParam, IntPtr callbackParam);
    }
}
