using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using AIRoom.Packaging;
using AIRoom.Settings;
using AIRoom.Shell.Data;
using AIRoom.Shell.Localization;

namespace AIRoom.Shell.Playback
{
    internal static class PlaybackText
    {
        public static string T(string key)
        {
            return LocalizationManager.Instance.Get(key);
        }

        public static string F(string key, params (string Name, object Value)[] values)
        {
            return LocalizationManager.Instance.Format(key, values);
        }
    }

    /// <summary>
    /// Starts one playback session: a private Host for the room plus the Unity player window.
    /// The token stays in its file; only the file path is passed on the command line.
    /// </summary>
    public sealed class PlaybackSession : IDisposable
    {
        private const string ListeningPrefix = "listening on ";

        /// <summary>
        /// The player exits with this code when Explorer destroyed its wallpaper window. The session
        /// keeps the host and the world alive by starting a replacement player; the value is mirrored
        /// by <c>AIRoomPlayer.WindowLostExitCode</c> in the Unity player.
        /// </summary>
        public const int WindowLostExitCode = 3;

        /// <summary>Stop restarting a player that keeps losing its window (e.g. a broken shell).</summary>
        private const int MaxPlayerRelaunches = 3;

        /// <summary>
        /// The shell steps aside only once the player has painted its loading page (a marker file
        /// works for every surface), so the user never stares at the desktop while the engine
        /// boots. The timeout prevents a broken player from pinning the shell.
        /// </summary>
        private const int PlayerReadyWaitMs = 4000;
        private const int PlayerReadyPollMs = 50;

        private readonly SynchronizationContext _ui;
        private readonly Action<string> _onFailed;
        private readonly Action _onReady;
        private readonly Action _onExit;

        private readonly object _gate = new object();
        private readonly List<string> _hostErrors = new List<string>();
        private readonly StreamWriter _hostLog;

        private Process _host;
        private Process _player;
        private Timer _readyTimer;
        private Timer _playerReadyTimer;
        private string _hostUrl;
        private int _state; // 0 starting, 1 ready, 2 finished
        private bool _disposed;

        // Kept so a player whose window died can be started again with the same world.
        private string _playerExecutable;
        private string _packageDirectory;
        private string _playerTitle;
        private string _tokenPath;
        private string _playerLogPath;
        private int _playerLogIndex;
        private int _playerRelaunches;
        private RuntimeSettings _runtime;
        private string _settingsPath;
        private string _roomId;
        private bool _reduceMotion;
        private bool _playtest;
        private string _playerReadyFile;

        internal PlaybackSession(Action<string> onFailed, Action onReady, Action onExit, StreamWriter hostLog)
        {
            _onFailed = onFailed ?? throw new ArgumentNullException(nameof(onFailed));
            _onReady = onReady ?? throw new ArgumentNullException(nameof(onReady));
            _onExit = onExit ?? throw new ArgumentNullException(nameof(onExit));
            _hostLog = hostLog;
            _ui = SynchronizationContext.Current;
        }

        public string HostUrl
        {
            get { lock (_gate) return _hostUrl; }
        }

        public void Start(string hostExecutable, string roomPath, string tokenPath, string statePath,
            string playerExecutable, string packageDirectory, string title, string playerLogPath,
            string surface, RuntimeSettings runtime, string settingsPath, string roomId,
            bool reduceMotion, bool playtest)
        {
            if (hostExecutable == null) throw new ArgumentNullException(nameof(hostExecutable));
            if (playerExecutable == null) throw new ArgumentNullException(nameof(playerExecutable));

            lock (_gate)
            {
                _runtime = runtime;
                _settingsPath = settingsPath;
                _roomId = roomId;
                _reduceMotion = reduceMotion;
                _playtest = playtest;
            }

            var startInfo = new ProcessStartInfo
            {
                FileName = hostExecutable,
                WorkingDirectory = Path.GetDirectoryName(hostExecutable),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            startInfo.ArgumentList.Add("--room");
            startInfo.ArgumentList.Add(roomPath);
            startInfo.ArgumentList.Add("--port");
            startInfo.ArgumentList.Add("0");
            startInfo.ArgumentList.Add("--token-file");
            startInfo.ArgumentList.Add(tokenPath);
            startInfo.ArgumentList.Add("--state");
            startInfo.ArgumentList.Add(statePath);
            startInfo.Environment["NO_PROXY"] = "localhost,127.0.0.1";
            startInfo.Environment["no_proxy"] = "localhost,127.0.0.1";

            var host = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
            host.OutputDataReceived += (sender, args) =>
            {
                if (args.Data == null) return;
                WriteHostLog(args.Data);
                TryStartPlayer(args.Data, playerExecutable, packageDirectory, title, tokenPath, playerLogPath, surface);
            };
            host.ErrorDataReceived += (sender, args) =>
            {
                if (args.Data == null) return;
                WriteHostLog("error: " + args.Data);
                lock (_gate)
                {
                    _hostErrors.Add(args.Data);
                    if (_hostErrors.Count > 20) _hostErrors.RemoveAt(0);
                }
            };
            host.Exited += HostExited;

            lock (_gate) _host = host;
            try
            {
                host.Start();
                host.BeginOutputReadLine();
                host.BeginErrorReadLine();
            }
            catch (Exception ex)
            {
                Fail(PlaybackText.F("playback.launchFailed", ("message", ex.Message)));
                return;
            }

            _readyTimer = new Timer(OnReadyTimeout, null, 15000, Timeout.Infinite);
        }

        private void TryStartPlayer(string line, string playerExecutable, string packageDirectory,
            string title, string tokenPath, string playerLogPath, string surface)
        {
            int index = line.IndexOf(ListeningPrefix, StringComparison.OrdinalIgnoreCase);
            if (index < 0) return;
            string url = line.Substring(index + ListeningPrefix.Length).Trim();
            lock (_gate)
            {
                if (_state != 0 || _player != null) return;
                _hostUrl = url;
                _playerExecutable = playerExecutable;
                _packageDirectory = packageDirectory;
                _playerTitle = title;
                _tokenPath = tokenPath;
                _playerLogPath = playerLogPath;
            }

            if (string.IsNullOrEmpty(url) || !url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            {
                Fail(PlaybackText.T("playback.noAddress"));
                return;
            }

            string readyFile = Path.Combine(Path.GetTempPath(),
                "airoom-player-" + Guid.NewGuid().ToString("N") + ".ready");
            Process player;
            try
            {
                player = StartPlayer(surface, playerLogPath, readyFile);
            }
            catch (Exception ex)
            {
                Fail(PlaybackText.F("playback.playerFailed", ("message", ex.Message)));
                return;
            }

            lock (_gate)
            {
                if (_state != 0)
                {
                    try { if (!player.HasExited) player.Kill(true); } catch (Exception) { }
                    return;
                }
                _player = player;
                _playerReadyFile = readyFile;
                _state = 1;
            }
            Timer timer = Interlocked.Exchange(ref _readyTimer, null);
            if (timer != null) timer.Dispose();
            WaitForPlayerReady(player, readyFile);
        }

        /// <summary>
        /// Keeps the shell on screen until the player reports that its loading page reached the
        /// screen. The player hides its window while the engine boots, and writes the marker file
        /// after the loading layer has been painted; the same signal covers window, pet and
        /// wallpaper surfaces.
        /// </summary>
        private void WaitForPlayerReady(Process player, string readyFile)
        {
            var started = Stopwatch.StartNew();
            Timer timer = null;
            timer = new Timer(_ =>
            {
                bool ready;
                try
                {
                    ready = File.Exists(readyFile);
                }
                catch (Exception)
                {
                    ready = false;
                }
                if (!ready && started.ElapsedMilliseconds < PlayerReadyWaitMs) return;
                TryDelete(readyFile);
                lock (_gate) _playerReadyFile = null;
                if (!ReferenceEquals(Interlocked.Exchange(ref _playerReadyTimer, null), timer)) return;
                timer.Dispose();
                lock (_gate)
                {
                    if (_state != 1 || !ReferenceEquals(_player, player)) return;
                }
                Post(_onReady);
            }, null, PlayerReadyPollMs, PlayerReadyPollMs);
            Timer previous = Interlocked.Exchange(ref _playerReadyTimer, timer);
            if (previous != null) previous.Dispose();
        }

        private Process StartPlayer(string surface, string playerLogPath, string readyFile)
        {
            var startInfo = CreatePlayerStartInfo(surface, playerLogPath, readyFile);
            var player = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
            player.Exited += PlayerExited;
            player.Start();
            return player;
        }

        private static void TryDelete(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            try { File.Delete(path); } catch (Exception) { }
        }

        private ProcessStartInfo CreatePlayerStartInfo(string surface, string playerLogPath, string readyFile)
        {
            string url;
            string executable;
            string packageDirectory;
            string title;
            string tokenPath;
            RuntimeSettings runtime;
            string settingsPath;
            string roomId;
            bool reduceMotion;
            bool playtest;
            lock (_gate)
            {
                url = _hostUrl;
                executable = _playerExecutable;
                packageDirectory = _packageDirectory;
                title = _playerTitle;
                tokenPath = _tokenPath;
                runtime = _runtime;
                settingsPath = _settingsPath;
                roomId = _roomId;
                reduceMotion = _reduceMotion;
                playtest = _playtest;
            }

            var startInfo = new ProcessStartInfo
            {
                FileName = executable,
                WorkingDirectory = Path.GetDirectoryName(executable),
                UseShellExecute = false,
                CreateNoWindow = false,
                RedirectStandardOutput = false,
                RedirectStandardError = false
            };
            startInfo.ArgumentList.Add("--package");
            startInfo.ArgumentList.Add(packageDirectory);
            startInfo.ArgumentList.Add("--host");
            startInfo.ArgumentList.Add(url);
            startInfo.ArgumentList.Add("--token-file");
            startInfo.ArgumentList.Add(tokenPath);
            // The shell owns the session; when the window is destroyed the session restarts the
            // player instead of the player forking a replacement shell-side.
            startInfo.ArgumentList.Add("--supervised");
            // No explicit surface means "the last one used"; the editor's playtest pins window.
            if (!string.IsNullOrEmpty(surface))
            {
                startInfo.ArgumentList.Add("--surface");
                startInfo.ArgumentList.Add(surface);
            }
            if (!string.IsNullOrEmpty(title))
            {
                startInfo.ArgumentList.Add("--title");
                startInfo.ArgumentList.Add(title);
            }
            // The player has its own copy of the catalogs (ADR-0010); pass the resolved UI language
            // so both windows switch together instead of the player following the OS on its own.
            startInfo.ArgumentList.Add("--language");
            startInfo.ArgumentList.Add(LocalizationManager.Instance.Language);
            startInfo.ArgumentList.Add("--reduce-motion");
            startInfo.ArgumentList.Add(reduceMotion ? "1" : "0");
            if (playtest) startInfo.ArgumentList.Add("--playtest");

            // Runtime settings (settings.md section 6) and the shared settings file, so the player's
            // pause layer can read the room overrides and leave its own change set for the shell.
            if (runtime != null)
            {
                startInfo.ArgumentList.Add("--display-mode");
                startInfo.ArgumentList.Add(runtime.DisplayMode);
                startInfo.ArgumentList.Add("--quality");
                startInfo.ArgumentList.Add(runtime.Quality);
                startInfo.ArgumentList.Add("--render-scale");
                startInfo.ArgumentList.Add(runtime.RenderScale.ToString(CultureInfo.InvariantCulture));
                startInfo.ArgumentList.Add("--msaa");
                startInfo.ArgumentList.Add(runtime.Msaa.ToString(CultureInfo.InvariantCulture));
                startInfo.ArgumentList.Add("--post-aa");
                startInfo.ArgumentList.Add(runtime.PostAa);
                startInfo.ArgumentList.Add("--texture-quality");
                startInfo.ArgumentList.Add(runtime.TextureQuality);
                startInfo.ArgumentList.Add("--aniso");
                startInfo.ArgumentList.Add(runtime.AnisotropicFiltering.ToString(CultureInfo.InvariantCulture));
                startInfo.ArgumentList.Add("--shadows");
                startInfo.ArgumentList.Add(runtime.Shadows);
                startInfo.ArgumentList.Add("--vsync");
                startInfo.ArgumentList.Add(runtime.VSync ? "1" : "0");
                startInfo.ArgumentList.Add("--fps-cap");
                startInfo.ArgumentList.Add(runtime.FpsCap.ToString(CultureInfo.InvariantCulture));
                startInfo.ArgumentList.Add("--pause-on-focus-loss");
                startInfo.ArgumentList.Add(runtime.PauseOnFocusLoss ? "1" : "0");
                startInfo.ArgumentList.Add("--camera-navigation");
                startInfo.ArgumentList.Add(runtime.CameraNavigation ? "1" : "0");
                startInfo.ArgumentList.Add("--master-volume");
                startInfo.ArgumentList.Add(runtime.MasterVolume.ToString("0.##", CultureInfo.InvariantCulture));
                startInfo.ArgumentList.Add("--muted");
                startInfo.ArgumentList.Add(runtime.Muted ? "1" : "0");
            }
            if (!string.IsNullOrEmpty(settingsPath))
            {
                startInfo.ArgumentList.Add("--settings-file");
                startInfo.ArgumentList.Add(settingsPath);
            }
            if (!string.IsNullOrEmpty(roomId))
            {
                startInfo.ArgumentList.Add("--room-id");
                startInfo.ArgumentList.Add(roomId);
            }
            if (!string.IsNullOrEmpty(readyFile))
            {
                startInfo.ArgumentList.Add("--ready-file");
                startInfo.ArgumentList.Add(readyFile);
            }
            if (!string.IsNullOrEmpty(playerLogPath))
            {
                startInfo.ArgumentList.Add("-logFile");
                startInfo.ArgumentList.Add(playerLogPath);
            }
            return startInfo;
        }

        private void HostExited(object sender, EventArgs e)
        {
            string detail = string.Empty;
            lock (_gate)
            {
                if (_hostErrors.Count > 0) detail = "\n\n" + string.Join("\n", _hostErrors);
            }
            Fail(PlaybackText.F("playback.exited", ("detail", detail)));
        }

        private void PlayerExited(object sender, EventArgs e)
        {
            var player = sender as Process;
            int exitCode = -1;
            try
            {
                if (player != null) exitCode = player.ExitCode;
            }
            catch (Exception)
            {
            }

            bool relaunch;
            lock (_gate)
            {
                if (_state != 1) return;
                // A replacement player can exit before RelaunchPlayer adopts it; end the session
                // rather than waiting forever for a window that is already gone.
                if (_player == null)
                {
                    _state = 2;
                    relaunch = false;
                }
                else if (!ReferenceEquals(_player, player))
                {
                    return;
                }
                else if (exitCode == WindowLostExitCode && _playerRelaunches < MaxPlayerRelaunches)
                {
                    _playerRelaunches++;
                    _player = null;
                    relaunch = true;
                }
                else
                {
                    _state = 2;
                    relaunch = false;
                }
            }

            if (relaunch)
            {
                RelaunchPlayer();
                return;
            }

            Timer timer = Interlocked.Exchange(ref _readyTimer, null);
            if (timer != null) timer.Dispose();
            Timer readyTimer = Interlocked.Exchange(ref _playerReadyTimer, null);
            if (readyTimer != null) readyTimer.Dispose();
            StopHost();
            Post(_onExit);
        }

        /// <summary>
        /// Starts a fresh player after Explorer destroyed the wallpaper window. The host and token are
        /// untouched, so the replacement joins the same world and the same room state.
        /// </summary>
        private void RelaunchPlayer()
        {
            Process player;
            try
            {
                // The old window lived under Explorer's WorkerW; start the replacement in that surface.
                player = StartPlayer("wallpaper", NextPlayerLogPath(), null);
            }
            catch (Exception ex)
            {
                ShellLog.Info("Could not relaunch the wallpaper player: " + ex.Message);
                FinishAfterPlayerLoss(PlaybackText.F("playback.playerFailed", ("message", ex.Message)));
                return;
            }

            lock (_gate)
            {
                if (_state != 1)
                {
                    try { if (!player.HasExited) player.Kill(true); } catch (Exception) { }
                    return;
                }
                _player = player;
            }
            ShellLog.Info("Relaunched the wallpaper player after Explorer destroyed its window.");
        }

        private string NextPlayerLogPath()
        {
            string path;
            lock (_gate) path = _playerLogPath;
            if (string.IsNullOrEmpty(path)) return null;
            _playerLogIndex++;
            string directory = Path.GetDirectoryName(path);
            string name = Path.GetFileNameWithoutExtension(path);
            string extension = Path.GetExtension(path);
            return Path.Combine(directory ?? string.Empty, name + "-restart" + _playerLogIndex + extension);
        }

        private void FinishAfterPlayerLoss(string message)
        {
            lock (_gate)
            {
                if (_state != 1) return;
                _state = 2;
            }
            Timer readyTimer = Interlocked.Exchange(ref _playerReadyTimer, null);
            if (readyTimer != null) readyTimer.Dispose();
            StopHost();
            Post(() => _onFailed(message));
        }

        private void OnReadyTimeout(object state)
        {
            Fail(PlaybackText.T("playback.timeout"));
        }

        private void Fail(string message)
        {
            if (Interlocked.CompareExchange(ref _state, 2, 0) != 0) return;
            Timer timer = Interlocked.Exchange(ref _readyTimer, null);
            if (timer != null) timer.Dispose();
            Timer readyTimer = Interlocked.Exchange(ref _playerReadyTimer, null);
            if (readyTimer != null) readyTimer.Dispose();
            StopHost();
            KillPlayer();
            Post(() => _onFailed(message));
        }

        /// <summary>
        /// Stops the playback Host through POST /shutdown so it saves the world and releases its lock,
        /// then falls back to a hard kill if it does not exit. The token stays in its file; only the
        /// in-memory request carries it, and nothing here is logged.
        /// </summary>
        private void StopHost()
        {
            Process host;
            string url;
            string tokenPath;
            lock (_gate)
            {
                host = _host;
                url = _hostUrl;
                tokenPath = _tokenPath;
            }
            try
            {
                if (host == null || host.HasExited) return;
                RequestShutdown(url, tokenPath);
                if (!host.WaitForExit(1500)) host.Kill(true);
            }
            catch (Exception)
            {
                try { if (host != null && !host.HasExited) host.Kill(true); } catch (Exception) { }
            }
        }

        private static void RequestShutdown(string url, string tokenPath)
        {
            if (string.IsNullOrEmpty(url) || string.IsNullOrEmpty(tokenPath)) return;
            string token;
            try
            {
                token = File.ReadAllText(tokenPath).Trim();
            }
            catch (Exception)
            {
                return;
            }
            if (token.Length == 0) return;

            using (var handler = new HttpClientHandler { UseProxy = false })
            using (var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(1) })
            using (var request = new HttpRequestMessage(HttpMethod.Post, url.TrimEnd('/') + "/shutdown"))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
                using (client.Send(request))
                {
                }
            }
        }

        private void KillPlayer()
        {
            Process player;
            lock (_gate) player = _player;
            try
            {
                if (player != null && !player.HasExited) player.Kill(true);
            }
            catch (Exception)
            {
            }
        }

        private void WriteHostLog(string line)
        {
            if (_hostLog == null) return;
            try
            {
                lock (_hostLog) _hostLog.WriteLine(line);
            }
            catch (Exception)
            {
            }
        }

        private void Post(Action action)
        {
            if (_ui != null) _ui.Post(_ => action(), null);
            else action();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Interlocked.Exchange(ref _state, 2);
            Timer timer = Interlocked.Exchange(ref _readyTimer, null);
            if (timer != null) timer.Dispose();
            Timer readyTimer = Interlocked.Exchange(ref _playerReadyTimer, null);
            if (readyTimer != null) readyTimer.Dispose();
            string readyFile;
            lock (_gate)
            {
                readyFile = _playerReadyFile;
                _playerReadyFile = null;
            }
            TryDelete(readyFile);
            StopHost();
            KillPlayer();
            if (_hostLog != null)
            {
                try { _hostLog.Dispose(); } catch (Exception) { }
            }
        }
    }

    public sealed class PlaybackLaunchException : Exception
    {
        public PlaybackLaunchException(string message) : base(message)
        {
        }
    }

    /// <summary>Resolves executables and starts a <see cref="PlaybackSession"/>.</summary>
    public static class PlaybackLauncher
    {
        public static PlaybackSession Launch(LibraryItem item, AppPaths paths, AppSettings settings,
            Action<string> onFailed, Action onReady, Action onExit, string surface = null)
        {
            if (item == null) throw new ArgumentNullException(nameof(item));
            if (paths == null) throw new ArgumentNullException(nameof(paths));

            string packageDirectory = item.PackagePath;
            if (string.IsNullOrEmpty(packageDirectory) || !Directory.Exists(packageDirectory))
                throw new PlaybackLaunchException(PlaybackText.T("playback.noInstalledDir"));

            string roomPath = ResolveRoomPath(item, packageDirectory);
            return StartSession(item.Title, packageDirectory, roomPath, SafeName(item.Id), paths,
                surface, settings, item.Id, false, onFailed, onReady, onExit);
        }

        /// <summary>
        /// Launches playback from a package directory the caller has already prepared (editor playtest).
        /// The room file must live inside that directory. No library record is required.
        /// </summary>
        public static PlaybackSession LaunchDirectory(string title, string packageDirectory, string roomPath,
            AppPaths paths, AppSettings settings, string roomId, Action<string> onFailed, Action onReady,
            Action onExit)
        {
            if (paths == null) throw new ArgumentNullException(nameof(paths));
            if (string.IsNullOrEmpty(packageDirectory) || !Directory.Exists(packageDirectory))
                throw new PlaybackLaunchException(PlaybackText.T("playback.noInstalledDir"));

            string packageRoot = Path.GetFullPath(packageDirectory);
            if (string.IsNullOrEmpty(roomPath) || !File.Exists(roomPath))
                throw new PlaybackLaunchException(PlaybackText.F("playback.missingEntry",
                    ("entry", roomPath ?? string.Empty)));
            string roomFull = Path.GetFullPath(roomPath);
            if (!IsInside(packageRoot, roomFull))
                throw new PlaybackLaunchException(PlaybackText.T("playback.entryOutside"));

            string safeTitle = string.IsNullOrEmpty(title) ? "AI Room" : title;
            return StartSession(safeTitle, packageRoot, roomFull, "playtest-" + SafeName(safeTitle),
                paths, "window", settings, roomId, true, onFailed, onReady, onExit);
        }

        private static PlaybackSession StartSession(string title, string packageDirectory, string roomPath,
            string stateName, AppPaths paths, string surface, AppSettings settings, string roomId,
            bool playtest, Action<string> onFailed, Action onReady, Action onExit)
        {
            string host = FindHostExecutable();
            string player = FindPlayerExecutable();

            paths.Ensure();
            string tokenPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".airoom", "token");
            string stateDirectory = Path.Combine(paths.Root, "state");
            Directory.CreateDirectory(stateDirectory);
            string statePath = Path.Combine(stateDirectory, stateName + ".json");

            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            string hostLogPath = Path.Combine(paths.LogsRoot, "playback-" + stamp + "-host.log");
            string playerLogPath = Path.Combine(paths.LogsRoot, "playback-" + stamp + "-player.log");
            StreamWriter hostLog;
            try
            {
                hostLog = new StreamWriter(hostLogPath, false, new UTF8Encoding(false)) { AutoFlush = true };
            }
            catch (Exception ex)
            {
                throw new PlaybackLaunchException(PlaybackText.F("playback.logFailed", ("message", ex.Message)));
            }

            var session = new PlaybackSession(onFailed, onReady, onExit, hostLog);
            try
            {
                session.Start(host, roomPath, tokenPath, statePath, player, packageDirectory,
                    title, playerLogPath, surface, settings == null ? new RuntimeSettings() : settings.Runtime,
                    paths.SettingsPath, roomId,
                    settings != null && settings.Common.ReduceMotion, playtest);
            }
            catch
            {
                session.Dispose();
                throw;
            }
            return session;
        }

        private static string ResolveRoomPath(LibraryItem item, string packageDirectory)
        {
            string entry = item.Manifest != null && item.Manifest.Entry != null
                ? item.Manifest.Entry.Room
                : null;
            if (string.IsNullOrEmpty(entry)) entry = "room.airoom.json";
            entry = entry.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);

            string packageRoot = Path.GetFullPath(packageDirectory);
            string candidate;
            try
            {
                candidate = Path.GetFullPath(Path.Combine(packageRoot, entry));
            }
            catch (Exception)
            {
                throw new PlaybackLaunchException(PlaybackText.T("playback.invalidEntry"));
            }

            if (!IsInside(packageRoot, candidate))
                throw new PlaybackLaunchException(PlaybackText.T("playback.entryOutside"));
            if (!File.Exists(candidate))
                throw new PlaybackLaunchException(PlaybackText.F("playback.missingEntry", ("entry", entry)));
            return candidate;
        }

        private static bool IsInside(string root, string candidate)
        {
            string prefix = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                            + Path.DirectorySeparatorChar;
            return candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }

        private static string FindHostExecutable()
        {
            string baseDirectory = AppContext.BaseDirectory;
            var direct = new[]
            {
                Path.Combine(baseDirectory, "airoom-host.exe"),
                Path.Combine(baseDirectory, "host", "airoom-host.exe")
            };
            foreach (string path in direct)
                if (File.Exists(path)) return path;

            string repository = FindRepositoryRoot();
            if (repository != null)
            {
                string bin = Path.Combine(repository, "src", "AIRoom.Host", "bin");
                if (Directory.Exists(bin))
                {
                    var candidates = new List<string>(Directory.GetFiles(bin, "airoom-host.exe", SearchOption.AllDirectories));
                    candidates.Sort((left, right) =>
                        File.GetLastWriteTimeUtc(right).CompareTo(File.GetLastWriteTimeUtc(left)));
                    if (candidates.Count > 0) return candidates[0];
                }
            }

            throw new PlaybackLaunchException(PlaybackText.T("playback.noHost"));
        }

        /// <summary>The editor viewport uses the same bundled player as playback (ADR-0023).</summary>
        internal static bool TryFindPlayerExecutable(out string path)
        {
            try
            {
                path = FindPlayerExecutable();
                return true;
            }
            catch (Exception)
            {
                path = null;
                return false;
            }
        }

        private static string FindPlayerExecutable()
        {
            string baseDirectory = AppContext.BaseDirectory;
            var direct = new[]
            {
                Path.Combine(baseDirectory, "AIRoomPlayer", "AIRoomPlayer.exe"),
                Path.Combine(baseDirectory, "AIRoomPlayer.exe")
            };
            foreach (string path in direct)
                if (File.Exists(path)) return path;

            string repository = FindRepositoryRoot();
            if (repository != null)
            {
                string built = Path.Combine(repository, "unity", "AIRoom.Unity", "Builds", "Windows", "AIRoomPlayer.exe");
                if (File.Exists(built)) return built;
            }

            throw new PlaybackLaunchException(PlaybackText.T("playback.noPlayer"));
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

        private static string SafeName(string value)
        {
            if (string.IsNullOrEmpty(value)) return "room";
            var builder = new StringBuilder(value.Length);
            char[] invalid = Path.GetInvalidFileNameChars();
            foreach (char c in value)
                builder.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);
            return builder.ToString();
        }
    }
}
