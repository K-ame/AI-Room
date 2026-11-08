using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using AIRoom.Packaging;

namespace AIRoom.Edit
{
    /// <summary>Options for one <c>airoom-edit play</c> call.</summary>
    public sealed class PlayOptions
    {
        /// <summary>Installed package id; mutually exclusive with <see cref="PackageDirectory"/>.</summary>
        public string Id { get; set; }
        public string Version { get; set; }
        /// <summary>Unpacked package directory (for example an editor playtest folder).</summary>
        public string PackageDirectory { get; set; }
        public string LibraryRoot { get; set; }
        public string Surface { get; set; } = "window";
        /// <summary>Stop after this many seconds once READY; null waits for the player to exit.</summary>
        public double? Seconds { get; set; }
        /// <summary>Time the player must stay alive before the session counts as READY.</summary>
        public double ReadyDelayS { get; set; } = 2;
        public string Language { get; set; }
        public string HostExecutable { get; set; }
        public string PlayerExecutable { get; set; }
    }

    /// <summary>A package resolved from an installed id or a directory, before launch paths are added.</summary>
    public sealed class ResolvedPackage
    {
        public string Id { get; set; }
        public string Version { get; set; }
        public string Title { get; set; }
        public string Directory { get; set; }
        public string RoomPath { get; set; }
    }

    /// <summary>Everything a launch needs, resolved from an installed id or a package directory.</summary>
    public sealed class PlaybackPlan
    {
        public string Id { get; set; }
        public string Version { get; set; }
        public string Title { get; set; }
        public string PackageDirectory { get; set; }
        public string RoomPath { get; set; }
        public string Surface { get; set; }
        public string TokenPath { get; set; }
        public string StatePath { get; set; }
        public string HostLogPath { get; set; }
        public string PlayerLogPath { get; set; }
    }

    /// <summary>A launch plan could not be built; <see cref="Code"/> is a row in the CLI error table.</summary>
    public sealed class PlaybackPlanException : Exception
    {
        public string Code { get; }

        public PlaybackPlanException(string code, string message) : base(message)
        {
            Code = code;
        }
    }

    public sealed class PlayLogPaths
    {
        public string Host { get; set; }
        public string Player { get; set; }
    }

    /// <summary>The outcome of <c>airoom-edit play</c>, shaped for the CLI's JSON output.</summary>
    public sealed class PlayResult
    {
        public const string SchemaId = "airoom.edit-play/0.1";

        public string Schema { get; set; } = SchemaId;
        public bool Ok { get; set; }
        public string Error { get; set; }
        public string Message { get; set; }
        public bool Ready { get; set; }
        public string Surface { get; set; }
        public string Package { get; set; }
        public string Title { get; set; }
        public string HostUrl { get; set; }
        public string StatePath { get; set; }
        public PlayLogPaths Logs { get; set; } = new PlayLogPaths();
        public double? Seconds { get; set; }
        /// <summary>"duration", "signal" or "player_exit"; null when the session failed.</summary>
        public string Stopped { get; set; }
        public int? PlayerExitCode { get; set; }
        public int Relaunches { get; set; }
        public List<string> Warnings { get; set; } = new List<string>();
    }

    /// <summary>
    /// Starts the same Host + Unity player pair the shell starts, without a WPF session. With
    /// <c>--seconds</c> the command doubles as an acceptance probe: it returns only after the player
    /// stayed alive long enough and the requested wall-clock time elapsed.
    /// </summary>
    public sealed class PlaybackCommand
    {
        private const string ListeningPrefix = "listening on ";
        private const int WindowLostExitCode = 3;
        private const int MaxPlayerRelaunches = 3;
        private static readonly string[] Surfaces = { "window", "pet", "wallpaper" };

        private readonly object _gate = new object();
        private volatile bool _stop;

        public void RequestStop()
        {
            _stop = true;
        }

        public PlayResult Run(PlayOptions options)
        {
            options = options ?? new PlayOptions();
            PlaybackPlan plan;
            try
            {
                plan = CreatePlan(options);
            }
            catch (PlaybackPlanException ex)
            {
                return Failure(ex.Code, ex.Message);
            }

            var result = new PlayResult
            {
                Surface = plan.Surface,
                Package = plan.PackageDirectory,
                Title = plan.Title,
                StatePath = plan.StatePath,
                Seconds = options.Seconds,
                Logs = new PlayLogPaths { Host = plan.HostLogPath, Player = plan.PlayerLogPath }
            };

            if (!OperatingSystem.IsWindows())
                return Failure("playback_unavailable", "playback requires Windows");

            string hostExecutable;
            string playerExecutable;
            try
            {
                hostExecutable = FindHostExecutable(options.HostExecutable);
                playerExecutable = FindPlayerExecutable(options.PlayerExecutable);
            }
            catch (PlaybackPlanException ex)
            {
                result.Error = ex.Code;
                result.Message = ex.Message;
                return result;
            }

            StreamWriter hostLog = null;
            Process host = null;
            Process player = null;
            try
            {
                try
                {
                    hostLog = new StreamWriter(plan.HostLogPath, false, new UTF8Encoding(false)) { AutoFlush = true };
                }
                catch (Exception ex)
                {
                    result.Error = "playback_unavailable";
                    result.Message = "could not write the host log: " + ex.Message;
                    return result;
                }

                string hostUrl;
                host = StartHost(hostExecutable, plan, hostLog, out hostUrl);
                if (host == null)
                {
                    result.Error = "host_failed";
                    result.Message = "the host did not report a listening address";
                    return result;
                }
                result.HostUrl = hostUrl;

                player = StartPlayer(playerExecutable, plan, hostUrl, plan.Surface, options.Language);
                if (player == null)
                {
                    result.Error = "player_failed";
                    result.Message = "the player process did not start";
                    return result;
                }

                string error;
                if (!WaitForReady(player, host, result, options.ReadyDelayS, out error))
                {
                    result.Error = error;
                    result.Message = "the player exited before the session became ready";
                    if (result.PlayerExitCode.HasValue)
                        result.Message += " (exit code " + result.PlayerExitCode.Value + ")";
                    return result;
                }

                result.Ready = true;
                DateTime readyAt = DateTime.UtcNow;
                player = RunLoop(playerExecutable, plan, hostUrl, options, player, host, result, readyAt);
                result.Ok = result.Error == null;
                return result;
            }
            catch (Exception ex)
            {
                result.Ok = false;
                result.Error = "internal_error";
                result.Message = ex.Message;
                return result;
            }
            finally
            {
                Kill(player);
                Kill(host);
                if (hostLog != null)
                {
                    try { hostLog.Dispose(); } catch (Exception) { }
                }
            }
        }

        // ---------------------------------------------------------------- plan

        /// <summary>Resolves the package without touching the state/log directories.</summary>
        public static ResolvedPackage ResolvePackage(PlayOptions options)
        {
            options = options ?? new PlayOptions();
            bool byPackage = !string.IsNullOrEmpty(options.PackageDirectory);
            bool byId = !string.IsNullOrEmpty(options.Id);
            if (byPackage && byId)
                throw new PlaybackPlanException("usage", "play takes either an installed id or --package, not both");
            if (!byPackage && !byId)
                throw new PlaybackPlanException("usage", "play requires an installed package id or --package <dir>");

            string packageDirectory;
            string id = null;
            string version = null;
            if (byPackage)
            {
                packageDirectory = Path.GetFullPath(options.PackageDirectory);
                if (!Directory.Exists(packageDirectory))
                    throw new PlaybackPlanException("package_missing",
                        "package directory does not exist: " + options.PackageDirectory);
            }
            else
            {
                string root = string.IsNullOrWhiteSpace(options.LibraryRoot)
                    ? EditPaths.LibraryRoot
                    : Path.GetFullPath(options.LibraryRoot);
                try
                {
                    var library = new PackageLibrary(root, new EditJsonCodec());
                    LibraryEntry entry = library.Open(options.Id, options.Version);
                    packageDirectory = library.OpenPath(entry.Id, entry.Version);
                    id = entry.Id;
                    version = entry.Version;
                }
                catch (PackageException ex)
                {
                    throw new PlaybackPlanException(ex.Code, ex.Message);
                }
            }

            PackageManifest manifest = ReadManifest(packageDirectory);
            string roomFile = manifest.Entry != null && !string.IsNullOrEmpty(manifest.Entry.Room)
                ? manifest.Entry.Room
                : ProjectFiles.RoomFileName;
            string roomPath = Path.GetFullPath(Path.Combine(packageDirectory,
                roomFile.Replace('/', Path.DirectorySeparatorChar)));
            if (!IsInside(packageDirectory, roomPath))
                throw new PlaybackPlanException("package_invalid", "entry.room escapes the package: " + roomFile);
            if (!File.Exists(roomPath))
                throw new PlaybackPlanException("package_invalid", "room file is missing from the package: " + roomFile);

            id = string.IsNullOrEmpty(id) ? manifest.Id : id;
            version = string.IsNullOrEmpty(version) ? manifest.Version : version;
            return new ResolvedPackage
            {
                Id = id,
                Version = version,
                Title = string.IsNullOrEmpty(manifest.Title)
                    ? (string.IsNullOrEmpty(id) ? "AIRoom" : id)
                    : manifest.Title,
                Directory = packageDirectory,
                RoomPath = roomPath
            };
        }

        public static PlaybackPlan CreatePlan(PlayOptions options)
        {
            options = options ?? new PlayOptions();
            string surface = string.IsNullOrEmpty(options.Surface) ? "window" : options.Surface;
            if (Array.IndexOf(Surfaces, surface) < 0)
                throw new PlaybackPlanException("usage", "surface must be window, pet or wallpaper: " + surface);
            if (options.Seconds.HasValue && options.Seconds.Value < 0)
                throw new PlaybackPlanException("usage", "seconds must be zero or greater");
            if (options.ReadyDelayS < 0)
                throw new PlaybackPlanException("usage", "ready delay must be zero or greater");

            ResolvedPackage package = ResolvePackage(options);
            string stateName = string.IsNullOrEmpty(package.Id)
                ? "cli-" + EditPaths.SafeName(Path.GetFileName(package.Directory))
                : EditPaths.SafeName(package.Id);

            Directory.CreateDirectory(EditPaths.StateRoot);
            Directory.CreateDirectory(EditPaths.LogsRoot);
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            return new PlaybackPlan
            {
                Id = package.Id,
                Version = package.Version,
                Title = package.Title,
                PackageDirectory = package.Directory,
                RoomPath = package.RoomPath,
                Surface = surface,
                TokenPath = EditPaths.TokenPath,
                StatePath = Path.Combine(EditPaths.StateRoot, stateName + ".json"),
                HostLogPath = Path.Combine(EditPaths.LogsRoot, "cli-playback-" + stamp + "-host.log"),
                PlayerLogPath = Path.Combine(EditPaths.LogsRoot, "cli-playback-" + stamp + "-player.log")
            };
        }

        private static PackageManifest ReadManifest(string packageDirectory)
        {
            string path = Path.Combine(packageDirectory, "manifest.airoom.json");
            if (!File.Exists(path))
                throw new PlaybackPlanException("package_invalid",
                    "manifest.airoom.json is missing from " + packageDirectory);
            PackageManifest manifest;
            try
            {
                manifest = JsonSerializer.Deserialize<PackageManifest>(File.ReadAllText(path), EditJson.Compact);
            }
            catch (Exception ex)
            {
                throw new PlaybackPlanException("package_invalid", "manifest.airoom.json is not valid: " + ex.Message);
            }
            if (manifest == null)
                throw new PlaybackPlanException("package_invalid", "manifest.airoom.json is empty");
            return manifest;
        }

        public static List<string> HostArguments(PlaybackPlan plan)
        {
            return new List<string>
            {
                "--room", plan.RoomPath,
                "--port", "0",
                "--token-file", plan.TokenPath,
                "--state", plan.StatePath
            };
        }

        public static List<string> PlayerArguments(PlaybackPlan plan, string hostUrl, string language)
        {
            var arguments = new List<string>
            {
                "--package", plan.PackageDirectory,
                "--host", hostUrl,
                "--token-file", plan.TokenPath,
                "--supervised",
                "--surface", plan.Surface,
                "--title", plan.Title,
                "-logFile", plan.PlayerLogPath
            };
            if (!string.IsNullOrEmpty(language))
            {
                arguments.Add("--language");
                arguments.Add(language);
            }
            return arguments;
        }

        // ------------------------------------------------------------- processes

        private Process StartHost(string executable, PlaybackPlan plan, StreamWriter log, out string hostUrl)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = executable,
                WorkingDirectory = Path.GetDirectoryName(executable),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            foreach (string argument in HostArguments(plan)) startInfo.ArgumentList.Add(argument);
            startInfo.Environment["NO_PROXY"] = "localhost,127.0.0.1";
            startInfo.Environment["no_proxy"] = "localhost,127.0.0.1";

            var url = new ManualResetEventSlim(false);
            string address = null;
            var host = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
            host.OutputDataReceived += (sender, args) =>
            {
                if (args.Data == null) return;
                WriteLine(log, args.Data);
                int index = args.Data.IndexOf(ListeningPrefix, StringComparison.OrdinalIgnoreCase);
                if (index < 0) return;
                lock (_gate)
                {
                    if (address != null) return;
                    address = args.Data.Substring(index + ListeningPrefix.Length).Trim();
                }
                url.Set();
            };
            host.ErrorDataReceived += (sender, args) =>
            {
                if (args.Data != null) WriteLine(log, "error: " + args.Data);
            };

            try
            {
                host.Start();
                host.BeginOutputReadLine();
                host.BeginErrorReadLine();
            }
            catch (Exception ex)
            {
                WriteLine(log, "could not start the host: " + ex.Message);
                Kill(host);
                hostUrl = null;
                return null;
            }

            var deadline = DateTime.UtcNow.AddSeconds(15);
            while (DateTime.UtcNow < deadline && !_stop)
            {
                if (url.Wait(100))
                {
                    lock (_gate) hostUrl = address;
                    return hostUrl != null && hostUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                        ? host
                        : null;
                }
                if (host.HasExited)
                {
                    WriteLine(log, "the host exited with code " + SafeExitCode(host));
                    break;
                }
            }

            WriteLine(log, "the host did not report a listening address within 15 seconds");
            Kill(host);
            hostUrl = null;
            return null;
        }

        private Process StartPlayer(string executable, PlaybackPlan plan, string hostUrl, string surface,
            string language, int relaunch = 0)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = executable,
                WorkingDirectory = Path.GetDirectoryName(executable),
                UseShellExecute = false,
                CreateNoWindow = false,
                // The CLI's stdout carries exactly one JSON object, so the player's console output
                // is drained to stderr. Unity's own log still goes to -logFile.
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            PlaybackPlan playerPlan = plan;
            if (!string.Equals(surface, plan.Surface, StringComparison.Ordinal) || relaunch > 0)
            {
                string logPath = plan.PlayerLogPath;
                if (relaunch > 0 && !string.IsNullOrEmpty(logPath))
                {
                    string directory = Path.GetDirectoryName(logPath);
                    string name = Path.GetFileNameWithoutExtension(logPath);
                    string extension = Path.GetExtension(logPath);
                    logPath = Path.Combine(directory ?? string.Empty,
                        name + "-restart" + relaunch + extension);
                }
                playerPlan = new PlaybackPlan
                {
                    PackageDirectory = plan.PackageDirectory,
                    RoomPath = plan.RoomPath,
                    Title = plan.Title,
                    Surface = surface,
                    TokenPath = plan.TokenPath,
                    PlayerLogPath = logPath
                };
            }
            foreach (string argument in PlayerArguments(playerPlan, hostUrl, language))
                startInfo.ArgumentList.Add(argument);

            try
            {
                var player = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
                player.OutputDataReceived += (sender, args) => WriteDiagnostic(args.Data);
                player.ErrorDataReceived += (sender, args) => WriteDiagnostic(args.Data);
                player.Start();
                player.BeginOutputReadLine();
                player.BeginErrorReadLine();
                return player;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static void WriteDiagnostic(string line)
        {
            if (line == null) return;
            try { Console.Error.WriteLine("player: " + line); }
            catch (Exception) { }
        }

        private bool WaitForReady(Process player, Process host, PlayResult result, double delayS, out string error)
        {
            error = null;
            var deadline = DateTime.UtcNow.AddSeconds(Math.Max(0, delayS));
            while (DateTime.UtcNow < deadline)
            {
                if (_stop)
                {
                    error = "interrupted";
                    return false;
                }
                if (player.WaitForExit(100))
                {
                    result.PlayerExitCode = SafeExitCode(player);
                    error = "player_exited";
                    return false;
                }
                if (host.HasExited)
                {
                    error = "host_exited";
                    return false;
                }
            }
            return true;
        }

        private Process RunLoop(string playerExecutable, PlaybackPlan plan, string hostUrl,
            PlayOptions options, Process player, Process host, PlayResult result, DateTime readyAt)
        {
            DateTime? deadline = options.Seconds.HasValue ? readyAt.AddSeconds(options.Seconds.Value) : (DateTime?)null;
            int relaunches = 0;
            while (!_stop)
            {
                if (player.WaitForExit(100))
                {
                    int exitCode = SafeExitCode(player);
                    result.PlayerExitCode = exitCode;
                    Kill(player);
                    if (exitCode == WindowLostExitCode && relaunches < MaxPlayerRelaunches)
                    {
                        relaunches++;
                        result.Relaunches = relaunches;
                        Process replacement = StartPlayer(playerExecutable, plan, hostUrl, "wallpaper",
                            options.Language, relaunches);
                        if (replacement == null)
                        {
                            result.Error = "player_failed";
                            result.Message = "the player could not be restarted after its window was lost";
                            return null;
                        }
                        // The old desktop window is gone; the session continues on the wallpaper surface.
                        player = replacement;
                        result.Surface = "wallpaper";
                        result.PlayerExitCode = null;
                        continue;
                    }

                    if (exitCode != 0)
                    {
                        result.Error = "player_exited";
                        result.Message = "the player exited with code " + exitCode;
                        return null;
                    }
                    result.Stopped = "player_exit";
                    return null;
                }

                if (host.HasExited)
                {
                    result.Error = "host_exited";
                    result.Message = "the host exited while the player was running";
                    return player;
                }

                if (deadline.HasValue && DateTime.UtcNow >= deadline.Value)
                {
                    result.Stopped = "duration";
                    return player;
                }
            }

            result.Stopped = "signal";
            return player;
        }

        // ----------------------------------------------------------- executables

        public static string FindHostExecutable(string overridePath)
        {
            return FindExecutable(overridePath, "airoom-host",
                new[]
                {
                    "airoom-host.exe", "airoom-host",
                    Path.Combine("host", "airoom-host.exe"), Path.Combine("host", "airoom-host")
                },
                Path.Combine("src", "AIRoom.Host", "bin"));
        }

        public static string FindPlayerExecutable(string overridePath)
        {
            if (!OperatingSystem.IsWindows())
                throw new PlaybackPlanException("playback_unavailable", "playback requires Windows");
            return FindExecutable(overridePath, "AIRoomPlayer.exe",
                new[]
                {
                    Path.Combine("AIRoomPlayer", "AIRoomPlayer.exe"), "AIRoomPlayer.exe"
                },
                Path.Combine("unity", "AIRoom.Unity", "Builds", "Windows"));
        }

        private static string FindExecutable(string overridePath, string searchName,
            string[] localRelativePaths, string repositoryDirectory)
        {
            if (!string.IsNullOrWhiteSpace(overridePath))
            {
                string full = Path.GetFullPath(overridePath);
                if (!File.Exists(full))
                    throw new PlaybackPlanException("playback_unavailable",
                        "executable does not exist: " + overridePath);
                return full;
            }

            string baseDirectory = AppContext.BaseDirectory;
            foreach (string relative in localRelativePaths)
            {
                string candidate = Path.Combine(baseDirectory, relative);
                if (File.Exists(candidate)) return candidate;
            }

            string repository = FindRepositoryRoot();
            if (repository != null)
            {
                string directory = Path.Combine(repository, repositoryDirectory);
                if (Directory.Exists(directory))
                {
                    var found = new List<string>(Directory.GetFiles(directory, "*", SearchOption.AllDirectories));
                    found.RemoveAll(path =>
                    {
                        string name = Path.GetFileName(path);
                        return !string.Equals(name, searchName, StringComparison.OrdinalIgnoreCase) &&
                               !(searchName == "airoom-host" &&
                                 string.Equals(name, "airoom-host.exe", StringComparison.OrdinalIgnoreCase));
                    });
                    found.Sort((left, right) =>
                        File.GetLastWriteTimeUtc(right).CompareTo(File.GetLastWriteTimeUtc(left)));
                    if (found.Count > 0) return found[0];
                }
            }

            throw new PlaybackPlanException("playback_unavailable",
                searchName + " was not found next to airoom-edit or in the repository build output; " +
                "pass --host/--player");
        }

        private static string FindRepositoryRoot()
        {
            foreach (string start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
            {
                try
                {
                    var directory = new DirectoryInfo(start);
                    while (directory != null)
                    {
                        if (File.Exists(Path.Combine(directory.FullName, "AIRoom.sln")))
                            return directory.FullName;
                        directory = directory.Parent;
                    }
                }
                catch (Exception)
                {
                }
            }
            return null;
        }

        // --------------------------------------------------------------- helpers

        private static bool IsInside(string root, string candidate)
        {
            string prefix = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                            + Path.DirectorySeparatorChar;
            return candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }

        private static int SafeExitCode(Process process)
        {
            try { return process.ExitCode; }
            catch (Exception) { return -1; }
        }

        private static void WriteLine(StreamWriter writer, string line)
        {
            if (writer == null) return;
            try
            {
                lock (writer) writer.WriteLine(line);
            }
            catch (Exception)
            {
            }
        }

        private static void Kill(Process process)
        {
            if (process == null) return;
            try
            {
                if (!process.HasExited) process.Kill(true);
            }
            catch (Exception)
            {
            }
            try { process.Dispose(); }
            catch (Exception) { }
        }

        private static PlayResult Failure(string error, string message)
        {
            return new PlayResult { Ok = false, Error = error, Message = message };
        }
    }
}
