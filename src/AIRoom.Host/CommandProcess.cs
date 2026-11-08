using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace AIRoom.Host
{
    /// <summary>The outcome of one command run. <see cref="ExitCode"/> is -1 when the process did not start or was killed.</summary>
    internal sealed class CommandResult
    {
        public bool Started { get; set; }
        public bool TimedOut { get; set; }
        public int ExitCode { get; set; }
        public string StandardOutput { get; set; }
        public string StandardError { get; set; }

        public bool Succeeded
        {
            get { return Started && !TimedOut && ExitCode == 0; }
        }
    }

    /// <summary>
    /// Runs a locally configured command with a payload on standard input. Shared by the event
    /// outlet and the Agent wake scheduler so both use the same process rules (R-SEC-7):
    /// no payload on the command line, no window, redirected pipes, kill on timeout.
    /// </summary>
    internal static class CommandProcess
    {
        public static CommandResult Run(string command, string input, TimeSpan timeout,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            var result = new CommandResult { ExitCode = -1 };
            if (string.IsNullOrEmpty(command)) return result;

            Process process;
            try { process = Process.Start(CreateStartInfo(command)); }
            catch (Exception) { return result; }
            if (process == null) return result;

            result.Started = true;
            using (process)
            using (cancellationToken.Register(() =>
            {
                try { process.Kill(true); } catch (Exception) { }
            }))
            {
                // Drain both pipes while waiting: a child that writes more than the pipe buffer
                // would otherwise block and be killed at the timeout.
                var stdout = Task.Run(() => Read(process.StandardOutput));
                var stderr = Task.Run(() => Read(process.StandardError));

                try
                {
                    process.StandardInput.Write(input ?? "");
                    process.StandardInput.Close();
                }
                catch (Exception) { }

                bool exited;
                try
                {
                    var milliseconds = timeout <= TimeSpan.Zero
                        ? Timeout.Infinite
                        : (int)Math.Min(int.MaxValue, Math.Ceiling(timeout.TotalMilliseconds));
                    exited = process.WaitForExit(milliseconds);
                }
                catch (Exception) { exited = false; }

                if (!exited)
                {
                    result.TimedOut = true;
                    try { process.Kill(true); } catch (Exception) { }
                    try { process.WaitForExit(2000); } catch (Exception) { }
                }

                try { Task.WaitAll(new[] { stdout, stderr }, 2000); } catch (Exception) { }
                try { result.ExitCode = process.ExitCode; } catch (Exception) { result.ExitCode = -1; }
                result.StandardOutput = CompletedText(stdout);
                result.StandardError = CompletedText(stderr);
            }
            return result;
        }

        private static string Read(StreamReader reader)
        {
            try { return reader.ReadToEnd(); }
            catch (Exception) { return ""; }
        }

        private static string CompletedText(Task<string> task)
        {
            try { return task.IsCompleted ? task.Result : ""; }
            catch (Exception) { return ""; }
        }

        /// <summary>
        /// Quotes the command for cmd.exe /d /s /c. /s strips exactly one pair of outer quotes
        /// and parses the rest verbatim. A general command line (<c>powershell -File ...</c>)
        /// must therefore keep a single pair; wrapping it twice makes cmd treat the entire
        /// quoted string as the program name. A path that names an existing file, on the other
        /// hand, may itself contain spaces (<c>C:\claude code\wake.cmd</c>), and after /s strips
        /// the outer pair it would be split at the first space. Such a path gets a second pair.
        /// The path may be followed by arguments; the longest existing-file prefix is quoted.
        /// </summary>
        internal static string QuoteForCmd(string command)
        {
            string trimmed = command.Trim();
            if (trimmed.StartsWith("\"", StringComparison.Ordinal))
                return "\"" + command + "\"";

            string withoutTrailing = trimmed.TrimEnd();
            int split = withoutTrailing.Length;
            while (split > 0)
            {
                string candidate = withoutTrailing.Substring(0, split).TrimEnd();
                if (candidate.Length > 0 && File.Exists(candidate))
                {
                    string rest = withoutTrailing.Substring(split).TrimStart();
                    return "\"\"" + candidate + "\"" + (rest.Length > 0 ? " " + rest : "") + "\"";
                }
                split = withoutTrailing.LastIndexOf(' ', split - 1);
                if (split <= 0) break;
            }
            return "\"" + command + "\"";
        }

        private static ProcessStartInfo CreateStartInfo(string command)
        {
            var info = new ProcessStartInfo
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            if (OperatingSystem.IsWindows())
            {
                info.FileName = Environment.GetEnvironmentVariable("COMSPEC") ?? "cmd.exe";
                info.Arguments = "/d /s /c " + QuoteForCmd(command);
            }
            else
            {
                info.FileName = "/bin/sh";
                info.ArgumentList.Add("-c");
                info.ArgumentList.Add(command);
            }
            return info;
        }
    }
}
