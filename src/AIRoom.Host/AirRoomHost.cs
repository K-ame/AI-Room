using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AIRoom.Core;

namespace AIRoom.Host
{
    /// <summary>
    /// The long-running local daemon: owns one <see cref="World"/>, serves the local HTTP API,
    /// persists state, runs the event outlet. Normative behavior: docs/spec/host-api.md.
    /// Executable specification: tests/AIRoom.Tests (H-* tests).
    /// </summary>
    public sealed class AirRoomHost : IDisposable
    {
        private static readonly TimeSpan TickInterval = TimeSpan.FromMilliseconds(500);
        private static readonly TimeSpan SaveInterval = TimeSpan.FromSeconds(30);

        private readonly HostOptions _options;
        private readonly TextWriter _output;
        private readonly object _tickLock = new object();

        private World _world;
        internal StudioSession Studio { get; private set; }
        private IClock _clock;
        private string _token;
        private StateStore _state;
        private EventOutlet _outlet;
        private AgentWakeScheduler _wake;
        private MockAgent _mock;
        private ConsoleViewer _viewer;
        private HostHttpServer _server;
        private CancellationTokenSource _cts;
        private Task _loop;
        private HostLogger _logger;
        private bool _ownsLogger;
        private HostLock _lock;
        private string _dataDirectory;
        private bool _started;
        private bool _stopped;

        public AirRoomHost(HostOptions options)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));
            _options = options;
            _output = options.Output ?? Console.Out;
        }

        /// <summary>
        /// Raised on the HTTP worker when a client calls POST /shutdown. The process entry point turns
        /// this into the same graceful stop as Ctrl+C, so state is saved and the lock is released.
        /// </summary>
        public event Action ShutdownRequested;

        internal void RequestShutdown()
        {
            Action handler = ShutdownRequested;
            if (handler != null) handler();
        }

        /// <summary>Loads and validates the room, creates the world, binds 127.0.0.1, starts ticking (unless BackgroundTick is false).</summary>
        public void Start()
        {
            if (_started) throw new InvalidOperationException("host is already started");

            _dataDirectory = HostDataPaths.ResolveDataDirectory(_options.DataDirectory, _options.Portable);
            _logger = _options.Logger ?? (_options.Logging
                ? new HostLogger(HostDataPaths.LogDirectory(_dataDirectory), _options.LogLevel)
                : null);
            _ownsLogger = _options.Logger == null;
            _logger?.Info("host starting version=" + Version + " pid=" + Environment.ProcessId
                + " data=" + _dataDirectory);

            var room = LoadRoom();
            var config = LoadConfig();
            if (_options.Bystander) config.BystanderMode = true;

            if (_options.LockEnabled)
            {
                try
                {
                    _lock = HostLock.Acquire(HostDataPaths.LockFile(_dataDirectory), room.Id, TimeSpan.FromSeconds(2));
                }
                catch (HostAlreadyRunningException)
                {
                    if (_ownsLogger) { _logger?.Dispose(); _logger = null; }
                    throw;
                }

                if (_lock.TookOverStale)
                    Notice("previous run did not exit cleanly; logs: " + HostDataPaths.LogDirectory(_dataDirectory));
            }

            _clock = _options.Clock ?? (_options.Speed == 1.0
                ? (IClock)new SystemClock()
                : new ScaledClock(_options.Speed));

            if (_options.StudioScene != null)
                Studio = new StudioSession(_options, room, config, _clock, _dataDirectory);
            else
                _world = new World(room, config, _clock);

            var tokenPath = TokenStore.ResolvePath(_options.TokenFile, _dataDirectory);
            var legacyToken = string.IsNullOrEmpty(_options.TokenFile) ? HostDataPaths.LegacyTokenFile() : null;
            _token = TokenStore.LoadOrCreate(tokenPath, legacyToken, Notice);

            var statePath = _options.Persist && Studio == null
                ? (string.IsNullOrEmpty(_options.StatePath) ? HostDataPaths.StateFile(_dataDirectory) : _options.StatePath)
                : null;
            if (statePath != null) StateStore.MigrateLegacy(statePath, HostDataPaths.LegacyStateFile(), Notice);
            if (Studio == null)
            {
                _state = new StateStore(statePath, _output);
                _state.TryLoad(_world);
            }

            if (!string.IsNullOrEmpty(_options.WebhookUrl) || !string.IsNullOrEmpty(_options.WebhookCommand))
                _outlet = new EventOutlet(_options.WebhookUrl, _options.WebhookCommand, _output);

            if (!string.IsNullOrEmpty(_options.WakeCommand))
            {
                _wake = new AgentWakeScheduler(_options.WakeCommand, _options.WakeIntervalMin,
                    _options.WakeTimeoutS, _options.WakeMaxPerHour, _options.WakeMinGapS,
                    _clock, _logger, _token, _options.WakeRunner);
                _world.AddListener(_wake);
            }

            if (_options.MockAgent)
                _mock = new MockAgent(_world, _options.MockSeed, _clock.Now);

            if (_options.View)
            {
                _viewer = new ConsoleViewer(_world, _output);
                _world.AddListener(_viewer);
            }

            _server = new HostHttpServer(this, _options.Port, _token, _output, _logger);
            _server.Start();

            _started = true;
            _output.WriteLine("listening on " + BaseUrl);
            _logger?.Info("listening on " + BaseUrl + " room=" + room.Id);

            if (_options.BackgroundTick)
            {
                _cts = new CancellationTokenSource();
                _loop = Task.Run(() => Loop(_cts.Token));
            }
        }

        private RoomDefinition LoadRoom()
        {
            if (string.IsNullOrEmpty(_options.RoomPath))
                throw new ArgumentException("必须通过 --room 指定房间文件");
            if (!File.Exists(_options.RoomPath))
                throw new ArgumentException("房间文件不存在: " + _options.RoomPath);

            string migrated;
            string error;
            if (!RoomJsonMigrator.TryMigrate(File.ReadAllText(_options.RoomPath), out migrated, out error))
                throw new ArgumentException("房间文件无法读取或 schema 不受支持: " + error);

            RoomDefinition room;
            try
            {
                room = JsonSerializer.Deserialize<RoomDefinition>(migrated, AirJson.Compact);
            }
            catch (Exception ex) when (ex is JsonException || ex is IOException)
            {
                throw new ArgumentException("房间文件无法读取或不是合法 JSON: " + _options.RoomPath);
            }
            if (room == null) throw new ArgumentException("房间文件为空: " + _options.RoomPath);
            return room;
        }

        private WorldConfig LoadConfig()
        {
            if (_options.WorldConfig != null) return _options.WorldConfig;
            if (string.IsNullOrEmpty(_options.ConfigPath)) return new WorldConfig();

            WorldConfig config;
            try
            {
                config = JsonSerializer.Deserialize<WorldConfig>(File.ReadAllText(_options.ConfigPath), AirJson.Compact);
            }
            catch (Exception ex) when (ex is JsonException || ex is IOException)
            {
                throw new ArgumentException("配置文件无法读取或不是合法 JSON: " + _options.ConfigPath);
            }
            return config ?? new WorldConfig();
        }

        private async Task Loop(CancellationToken token)
        {
            var lastSave = DateTime.UtcNow;
            using (var ticks = new PeriodicTimer(TickInterval))
            {
                try
                {
                    while (await ticks.WaitForNextTickAsync(token).ConfigureAwait(false))
                    {
                        try { TickOnce(); }
                        catch (Exception ex)
                        {
                            _output.WriteLine("airoom-host: tick failed: " + ex.GetType().Name);
                            _logger?.Error("tick failed: " + ex.GetType().Name + ": " + ex.Message);
                        }

                        if (_state != null && _state.Enabled &&
                            (DateTime.UtcNow - lastSave) >= SaveInterval)
                        {
                            lastSave = DateTime.UtcNow;
                            var world = _world;
                            var state = _state;
                            _ = Task.Run(() => { try { state.Save(world); } catch (Exception) { } });
                        }
                    }
                }
                catch (OperationCanceledException) { }
            }
        }

        public void Stop()
        {
            if (_stopped) return;
            _stopped = true;
            _logger?.Info("host stopping");

            if (_cts != null)
            {
                try { _cts.Cancel(); } catch (Exception) { }
                try { if (_loop != null) _loop.Wait(3000); } catch (Exception) { }
            }

            if (_server != null)
            {
                _server.Dispose();
                _server = null;
            }

            if (_viewer != null)
            {
                _world.RemoveListener(_viewer);
                _viewer.Dispose();
                _viewer = null;
            }

            if (_wake != null)
            {
                _world.RemoveListener(_wake);
                _wake.Dispose();
                _wake = null;
            }

            if (Studio != null)
            {
                try { Studio.Close(); }
                catch (Exception ex) { _output.WriteLine("airoom-host: studio save failed: " + ex.GetType().Name); }
            }
            else SaveState();

            if (_outlet != null)
            {
                _outlet.Dispose();
                _outlet = null;
            }

            if (_lock != null)
            {
                _lock.Dispose();
                _lock = null;
            }

            _logger?.Info("host stopped");
            if (_ownsLogger)
            {
                _logger?.Dispose();
                _logger = null;
            }
        }

        /// <summary>Version shown in /health, the startup log and --diagnose.</summary>
        public static string Version
        {
            get
            {
                var version = typeof(AirRoomHost).Assembly.GetName().Version;
                return version == null ? "0.0.0" : version.ToString(3);
            }
        }

        /// <summary>Writes a migration or lifecycle notice to the log and to standard output once.</summary>
        private void Notice(string message)
        {
            _logger?.Info(message);
            _output.WriteLine("airoom-host: " + message);
        }

        /// <summary>The actual port after Start (useful when Port was 0).</summary>
        public int Port
        {
            get { return _server == null ? _options.Port : _server.Port; }
        }

        /// <summary>"http://127.0.0.1:{port}"</summary>
        public string BaseUrl
        {
            get { return "http://127.0.0.1:" + Port; }
        }

        /// <summary>The bearer token (read from or generated into the token file).</summary>
        public string Token
        {
            get { return _token; }
        }

        public World World
        {
            get { return _world; }
        }

        /// <summary>True when a webhook outlet or the wake scheduler consumes the world event stream.</summary>
        internal bool ConsumesEvents
        {
            get { return _outlet != null || _wake != null; }
        }

        internal AgentWakeScheduler WakeScheduler
        {
            get { return _wake; }
        }

        /// <summary>Resets the wake idle backoff after an accepted plan (agent-wake section 5).</summary>
        internal void NotifyPlanAccepted()
        {
            if (_wake != null) _wake.OnPlanAccepted();
        }

        /// <summary>One synchronous tick: World.Tick, event outlet, mock agent. Tests call this instead of waiting.</summary>
        public void TickOnce()
        {
            lock (_tickLock)
            {
                if (Studio != null)
                {
                    Studio.Tick();
                    return;
                }
                if (_world == null) throw new InvalidOperationException("host is not started");

                _world.Tick();

                if (_outlet != null || _wake != null)
                {
                    // Both consumers get the same filtered stream; they must not steal events from
                    // each other (agent-wake section 6).
                    var events = _world.DrainEvents();
                    if (_outlet != null)
                        foreach (var ev in events) _outlet.Enqueue(ev);
                    if (_wake != null) _wake.OnEvents(events);
                }

                if (_wake != null) _wake.Tick();

                if (_mock != null) _mock.Tick(_clock.Now);
                if (_viewer != null) _viewer.Tick(_clock.Now);
            }
        }

        /// <summary>Writes the snapshot atomically (spec section 5).</summary>
        public void SaveState()
        {
            if (_state == null || _world == null) return;
            try { _state.Save(_world); }
            catch (Exception ex) { _output.WriteLine("airoom-host: warning: could not save state: " + ex.GetType().Name); }
        }

        public void Dispose()
        {
            Stop();
            if (_cts != null)
            {
                try { _cts.Dispose(); } catch (Exception) { }
                _cts = null;
            }
        }
    }
}
