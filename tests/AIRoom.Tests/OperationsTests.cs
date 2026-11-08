using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using AIRoom.Host;

namespace AIRoom.Tests
{
    /// <summary>Executable specification of docs/spec/operations.md (WP-15).</summary>
    public sealed class OperationsTests
    {
        [Spec("H-OPS-01", "the token and request bodies never reach the log (R-OPS-3)")]
        public async Task LogsOmitSecrets()
        {
            using (var h = HostHarness.Start(o => o.LogLevel = "debug"))
            {
                await h.Post("/observe", "{}");
                await h.Post("/log", "{\"text\":\"request-body-marker\"}");

                // The response is written before the request line reaches the log; wait for it.
                var deadline = DateTime.UtcNow.AddSeconds(3);
                while (!ReadLogs(h.Dir).Contains("POST /log") && DateTime.UtcNow < deadline)
                    System.Threading.Thread.Sleep(50);

                var logs = ReadLogs(h.Dir);
                Assert.Contains(logs, "POST /log");
                Assert.NotContains(logs, h.Host.Token);
                Assert.NotContains(logs, "request-body-marker");
                Assert.NotContains(logs, "Authorization");
            }
        }

        [Spec("H-OPS-02", "log files rotate at the size limit and only the last five are kept (R-OPS-1)")]
        public void LogRotation()
        {
            var dir = TempDir();
            try
            {
                using (var logger = new HostLogger(dir, "info", new StringWriter(), maxFileBytes: 4096, keep: 3))
                {
                    for (int i = 0; i < 200; i++) logger.Info("line " + i + " " + new string('x', 80));
                }

                var files = Directory.GetFiles(dir, "host-*.log");
                Assert.True(files.Length > 0, "expected at least one log file");
                Assert.True(files.Length <= 3, "expected at most 3 log files but found " + files.Length);
                var text = string.Join("\n", files.Select(File.ReadAllText));
                Assert.Contains(text, "line 199");
            }
            finally
            {
                TryDelete(dir);
            }
        }

        [Spec("H-OPS-03", "a diagnostic package never contains the token or an absolute home path (R-OPS-3, operations 3)")]
        public async Task DiagnoseRedacts()
        {
            using (var h = HostHarness.Start(o => o.LogLevel = "debug"))
            {
                await h.Post("/log", "{\"text\":\"request-body-marker\"}");
                var path = HostDiagnostics.Generate(
                    new HostOptions { DataDirectory = h.Dir, RoomPath = Fx.RoomPath }, h.Dir, null);

                Assert.True(File.Exists(path), "the diagnostic package was not written");
                Assert.Equal(Path.GetFullPath(h.Dir), Path.GetDirectoryName(Path.GetFullPath(path)));

                var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                var entries = new System.Collections.Generic.List<string>();
                using (var archive = ZipFile.OpenRead(path))
                {
                    foreach (var entry in archive.Entries)
                    {
                        entries.Add(entry.FullName);
                        using (var reader = new StreamReader(entry.Open()))
                        {
                            var text = reader.ReadToEnd();
                            Assert.NotContains(text, h.Host.Token);
                            Assert.NotContains(text, "request-body-marker");
                            if (!string.IsNullOrEmpty(home)) Assert.NotContains(text, home);
                        }
                    }
                }

                Assert.True(entries.Contains("info.txt"), "info.txt is missing: " + string.Join(", ", entries));
                Assert.True(entries.Contains("room-report.txt"), "room-report.txt is missing: " + string.Join(", ", entries));
                Assert.True(entries.Contains("settings.json"), "settings.json is missing: " + string.Join(", ", entries));
            }
        }

        [Spec("H-LOCK-01", "a second instance on the same data directory exits with code 3 and a stale lock is taken over (R-OPS-6..10)")]
        public void SecondInstanceAndStaleLock()
        {
            var dir = TempDir();
            Process first = null;
            try
            {
                first = StartHost(dir, out var firstOutput);
                Assert.True(WaitForLine(firstOutput, "listening on", 20000), "the first host did not start");

                var second = StartHost(dir, out _);
                Assert.True(second.WaitForExit(20000), "the second host did not exit");
                Assert.Equal(3, second.ExitCode);
                Assert.Contains(second.StandardError.ReadToEnd(), "already running");

                // A killed host leaves its lock behind; the next start must take it over.
                first.Kill();
                first.WaitForExit(5000);
                first = null;

                var third = StartHost(dir, out var thirdOutput);
                Assert.True(WaitForLine(thirdOutput, "listening on", 20000), "the stale lock was not taken over");
                third.Kill();
                third.WaitForExit(5000);
            }
            finally
            {
                if (first != null)
                {
                    try { first.Kill(); } catch (Exception) { }
                }
                TryDelete(dir);
            }
        }

        [Spec("H-CRASH-01", "an unhandled exception is logged and exits 1 without a stack trace on stdout (operations 4)")]
        public void CrashExitCode()
        {
            var dir = TempDir();
            try
            {
                // A token path that is a directory makes the first file write fail after logging
                // is live, so the top level handler has a real exception to report.
                var info = HostStartInfo(dir);
                info.ArgumentList.Add("--token-file");
                info.ArgumentList.Add(dir);

                using (var process = Process.Start(info))
                {
                    Assert.True(process.WaitForExit(20000), "the host did not exit");
                    var stdout = process.StandardOutput.ReadToEnd();
                    var stderr = process.StandardError.ReadToEnd();
                    Assert.Equal(1, process.ExitCode);
                    Assert.NotContains(stdout, "   at ");
                    Assert.NotContains(stdout, "Exception");
                    Assert.Contains(stderr, "airoom-host:");

                    var logs = ReadLogs(dir);
                    Assert.Contains(logs, "unhandled exception");
                }
            }
            finally
            {
                TryDelete(dir);
            }
        }

        [Spec("X-PRIV-01", "the default configuration makes no outbound network calls (R-OPS-11)")]
        public void NoOutboundNetworkByDefault()
        {
            var offenders = new System.Collections.Generic.List<string>();
            var networking = new[] { "HttpClient", "WebRequest", "WebClient", "TcpClient", "UdpClient", "new Socket" };

            // EventOutlet is the configured webhook (the one allowed outbound path) and
            // HostHttpServer is the loopback listener.
            foreach (var file in Directory.GetFiles(Path.Combine(Fx.RepoRoot, "src", "AIRoom.Host"), "*.cs"))
            {
                var name = Path.GetFileName(file);
                if (name == "EventOutlet.cs" || name == "HostHttpServer.cs") continue;
                var text = File.ReadAllText(file);
                foreach (var token in networking)
                    if (text.Contains(token)) offenders.Add(name + ": " + token);
            }

            foreach (var file in Directory.GetFiles(Path.Combine(Fx.RepoRoot, "src", "AIRoom.Core"), "*.cs"))
            {
                var text = File.ReadAllText(file);
                foreach (var token in new[] { "System.Net", "HttpClient", "Socket" })
                    if (text.Contains(token)) offenders.Add(Path.GetFileName(file) + ": " + token);
            }

            Assert.Equal(0, offenders.Count, string.Join(", ", offenders));
        }

        private static string ReadLogs(string dataDirectory)
        {
            var directory = Path.Combine(dataDirectory, "logs");
            if (!Directory.Exists(directory)) return string.Empty;
            return string.Join("\n", Directory.GetFiles(directory, "host-*.log").Select(ReadShared));
        }

        /// <summary>The host keeps its log writer open; reads must share write access.</summary>
        private static string ReadShared(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(stream, Encoding.UTF8))
                return reader.ReadToEnd();
        }

        private static ProcessStartInfo HostStartInfo(string dataDirectory)
        {
            var info = new ProcessStartInfo("dotnet")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            info.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "airoom-host.dll"));
            info.ArgumentList.Add("--room");
            info.ArgumentList.Add(Fx.RoomPath);
            info.ArgumentList.Add("--data-dir");
            info.ArgumentList.Add(dataDirectory);
            info.ArgumentList.Add("--port");
            info.ArgumentList.Add("0");
            info.ArgumentList.Add("--no-persist");
            return info;
        }

        private static Process StartHost(string dataDirectory, out Func<string> output)
        {
            var process = Process.Start(HostStartInfo(dataDirectory));
            var builder = new StringBuilder();
            var sync = new object();
            process.OutputDataReceived += (sender, e) =>
            {
                if (e.Data == null) return;
                lock (sync) builder.AppendLine(e.Data);
            };
            process.BeginOutputReadLine();
            output = () => { lock (sync) return builder.ToString(); };
            return process;
        }

        private static bool WaitForLine(Func<string> output, string marker, int timeoutMilliseconds)
        {
            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMilliseconds);
            while (DateTime.UtcNow < deadline)
            {
                if (output().Contains(marker)) return true;
                System.Threading.Thread.Sleep(100);
            }
            return output().Contains(marker);
        }

        private static string TempDir()
        {
            var dir = Path.Combine(Path.GetTempPath(), "airoom-ops-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static void TryDelete(string dir)
        {
            try { Directory.Delete(dir, true); } catch (Exception) { }
        }
    }
}
