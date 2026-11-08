using System;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AIRoom.Core;
using AIRoom.Editing;
using AIRoom.Shell.Data;
using AIRoom.Shell.Localization;

namespace AIRoom.Shell.Editor
{
    /// <summary>
    /// Owns the out-of-process renderer for the editor viewport (ADR-0023): starts the player in
    /// <c>--editor-viewport</c> mode, exchanges camera/reload commands over loopback TCP, and reads
    /// BGRA frames from shared memory into a <see cref="WriteableBitmap"/>.
    /// </summary>
    internal sealed class UnityViewportClient : IDisposable
    {
        internal const int MaxWidth = 2048;
        internal const int MaxHeight = 1280;
        private const int SlotCount = 3;
        private const int HeaderBytes = 64;
        private const int SlotHeaderBytes = 64;
        private const long SlotStride = SlotHeaderBytes + (long)MaxWidth * MaxHeight * 4;

        private readonly string _playerExecutable;
        private readonly string _packageDirectory;
        private readonly AppPaths _paths;
        private readonly string _mapName;
        private readonly string _mutexName;
        private readonly string _tokenPath;
        private readonly SynchronizationContext _ui;

        private readonly MemoryMappedFile _map;
        private readonly Mutex _mutex;
        private readonly DispatcherTimer _timer;
        private readonly DispatcherTimer _reloadTimer;
        private readonly byte[] _pixels = new byte[MaxWidth * MaxHeight * 4];
        private readonly object _sendGate = new object();

        private TcpListener _listener;
        private TcpClient _client;
        private StreamReader _reader;
        private StreamWriter _writer;
        private Process _process;
        private EditorPreviewPackage _package;
        private RoomDefinition _pendingRoom;
        private SceneDefinition _pendingScene;
        private EditorClipLibrary _pendingClips;
        private WriteableBitmap _bitmap;
        private long _lastSequence = -1;
        private int _frameWidth;
        private int _frameHeight;
        private int _pendingWidth;
        private int _pendingHeight;
        private bool _sizeDirty;
        private bool _cameraDirty;
        private bool _gridDirty;
        private bool _clipDirty;
        private string _clipAsset;
        private string _clipAnimation;
        private bool _pendingGridVisible = true;
        private double _pendingGridStep = 0.5;
        private CameraPose _camera;
        private bool _ready;
        private bool _disposed;
        private bool _failed;
        private int _ticks;

        private struct CameraPose
        {
            public double EyeX, EyeY, EyeZ;
            public double TargetX, TargetY, TargetZ;
            public double FieldOfView;
        }

        public UnityViewportClient(string playerExecutable, string packageDirectory, AppPaths paths)
        {
            _playerExecutable = playerExecutable ?? throw new ArgumentNullException(nameof(playerExecutable));
            _packageDirectory = packageDirectory ?? throw new ArgumentNullException(nameof(packageDirectory));
            _paths = paths ?? throw new ArgumentNullException(nameof(paths));
            _ui = SynchronizationContext.Current;

            string id = Guid.NewGuid().ToString("N");
            _mapName = "AIRoomViewport-" + id;
            _mutexName = _mapName + ".lock";
            long capacity = HeaderBytes + SlotCount * SlotStride;
            _map = MemoryMappedFile.CreateNew(_mapName, capacity, MemoryMappedFileAccess.ReadWrite);
            _mutex = new Mutex(false, _mutexName);
            _tokenPath = Path.Combine(_paths.Root, "editor-viewport", "token-" + id + ".txt");

            _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
            _timer.Tick += Timer_Tick;
            _reloadTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
            _reloadTimer.Tick += ReloadTimer_Tick;
        }

        public event Action Ready;
        public event Action<string> Failed;
        public event Action<WriteableBitmap> FrameReady;
        public event Action<string> ReloadFailed;
        public event Action<string> ClipPreviewFailed;

        public bool IsReady => _ready;

        public void Start(EditorPreviewPackage package)
        {
            if (package == null) throw new ArgumentNullException(nameof(package));
            _package = package;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_tokenPath));
                File.WriteAllText(_tokenPath, Convert.ToBase64String(Guid.NewGuid().ToByteArray()), new UTF8Encoding(false));

                _listener = new TcpListener(IPAddress.Loopback, 0);
                _listener.Start(1);
                int port = ((IPEndPoint)_listener.LocalEndpoint).Port;

                string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
                string logPath = Path.Combine(_paths.LogsRoot, "editor-viewport-" + stamp + ".log");
                var startInfo = new ProcessStartInfo
                {
                    FileName = _playerExecutable,
                    WorkingDirectory = Path.GetDirectoryName(_playerExecutable),
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                startInfo.ArgumentList.Add("--editor-viewport");
                startInfo.ArgumentList.Add("--package");
                startInfo.ArgumentList.Add(_packageDirectory);
                startInfo.ArgumentList.Add("--control-port");
                startInfo.ArgumentList.Add(port.ToString(System.Globalization.CultureInfo.InvariantCulture));
                startInfo.ArgumentList.Add("--token-file");
                startInfo.ArgumentList.Add(_tokenPath);
                startInfo.ArgumentList.Add("--frame-map");
                startInfo.ArgumentList.Add(_mapName);
                startInfo.ArgumentList.Add("--language");
                startInfo.ArgumentList.Add(LocalizationManager.Instance.Language);
                startInfo.ArgumentList.Add("-logFile");
                startInfo.ArgumentList.Add(logPath);

                _process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
                _process.Exited += Process_Exited;
                _process.Start();

                _timer.Start();
                Task accept = AcceptAsync();
            }
            catch (Exception ex)
            {
                Fail(EditorText.F("editor.viewport.launchFailed", ("message", ex.Message)));
            }
        }

        public void SetViewportSize(int width, int height)
        {
            width = Math.Max(64, Math.Min(MaxWidth, width));
            height = Math.Max(64, Math.Min(MaxHeight, height));
            if (width == _pendingWidth && height == _pendingHeight) return;
            _pendingWidth = width;
            _pendingHeight = height;
            _sizeDirty = true;
        }

        public void SetCamera(double eyeX, double eyeY, double eyeZ,
            double targetX, double targetY, double targetZ, double horizontalFov)
        {
            _camera = new CameraPose
            {
                EyeX = eyeX,
                EyeY = eyeY,
                EyeZ = eyeZ,
                TargetX = targetX,
                TargetY = targetY,
                TargetZ = targetZ,
                FieldOfView = horizontalFov
            };
            _cameraDirty = true;
        }

        /// <summary>Mirrors the editor grid: visibility follows the scene/game toggle, spacing follows grid_size.</summary>
        public void SetGrid(bool visible, double step)
        {
            double normalized = step > 0 ? Math.Max(0.1, Math.Min(10, step)) : _pendingGridStep;
            if (visible == _pendingGridVisible && Math.Abs(normalized - _pendingGridStep) < 0.0001) return;
            _pendingGridVisible = visible;
            _pendingGridStep = normalized;
            _gridDirty = true;
        }

        /// <summary>
        /// Asks the viewport player to load <paramref name="asset"/> and loop <paramref name="animation"/>
        /// next to the room (performance-layer.md §8.1). An empty animation stops the preview.
        /// </summary>
        public void PreviewClip(string asset, string animation)
        {
            _clipAsset = asset;
            _clipAnimation = animation;
            _clipDirty = true;
        }

        public void StopClipPreview()
        {
            if (_clipAnimation == null && !_clipDirty) return;
            _clipAsset = null;
            _clipAnimation = null;
            _clipDirty = true;
        }

        /// <summary>Queues a debounced package update and scene reload.</summary>
        public void UpdateDocuments(RoomDefinition room, SceneDefinition scene, EditorClipLibrary clips)
        {
            if (room == null || scene == null) return;
            _pendingRoom = room;
            _pendingScene = scene;
            _pendingClips = clips;
            _reloadTimer.Stop();
            _reloadTimer.Start();
        }

        private async Task AcceptAsync()
        {
            try
            {
                Task<TcpClient> accept = _listener.AcceptTcpClientAsync();
                Task completed = await Task.WhenAny(accept, Task.Delay(15000));
                if (!ReferenceEquals(completed, accept))
                {
                    Fail(EditorText.T("editor.viewport.noControlChannel"));
                    return;
                }

                TcpClient client = await accept;
                client.NoDelay = true;
                NetworkStream stream = client.GetStream();
                var reader = new StreamReader(stream, new UTF8Encoding(false));
                var writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };

                Task<string> read = reader.ReadLineAsync();
                Task done = await Task.WhenAny(read, Task.Delay(8000));
                if (!ReferenceEquals(done, read))
                {
                    CloseClient(client);
                    Fail(EditorText.T("editor.viewport.handshakeTimeout"));
                    return;
                }
                string hello = await read;
                if (!TokenMatches(hello))
                {
                    CloseClient(client);
                    Fail(EditorText.T("editor.viewport.invalidToken"));
                    return;
                }

                writer.WriteLine("{\"type\":\"welcome\"}");
                lock (_sendGate)
                {
                    _client = client;
                    _reader = reader;
                    _writer = writer;
                }
                await ReadLoopAsync(reader);
            }
            catch (Exception ex)
            {
                if (!_disposed) Fail(EditorText.F("editor.viewport.channelFailed", ("message", ex.Message)));
            }
        }

        private async Task ReadLoopAsync(StreamReader reader)
        {
            while (!_disposed)
            {
                string line = await reader.ReadLineAsync();
                if (line == null) break;
                if (line.Length == 0) continue;

                string type = null;
                string message = null;
                try
                {
                    using (JsonDocument document = JsonDocument.Parse(line))
                    {
                        JsonElement root = document.RootElement;
                        if (root.TryGetProperty("type", out JsonElement typeValue)) type = typeValue.GetString();
                        if (root.TryGetProperty("message", out JsonElement messageValue)) message = messageValue.GetString();
                    }
                }
                catch (JsonException)
                {
                    continue;
                }

                if (string.Equals(type, "ready", StringComparison.Ordinal))
                {
                    Post(() =>
                    {
                        if (_disposed) return;
                        _ready = true;
                        _sizeDirty = true;
                        _cameraDirty = true;
                        _gridDirty = true;
                        Ready?.Invoke();
                    });
                }
                else if (string.Equals(type, "clipError", StringComparison.Ordinal))
                {
                    // A bad clip is not fatal: keep the viewport alive and report on the console.
                    Post(() => ClipPreviewFailed?.Invoke(message ?? EditorText.T("editor.viewport.reportedError")));
                }
                else if (string.Equals(type, "error", StringComparison.Ordinal))
                {
                    Post(() => Fail(message ?? EditorText.T("editor.viewport.reportedError")));
                    break;
                }
            }
        }

        private bool TokenMatches(string hello)
        {
            if (string.IsNullOrEmpty(hello)) return false;
            try
            {
                using (JsonDocument document = JsonDocument.Parse(hello))
                {
                    JsonElement root = document.RootElement;
                    string type = root.TryGetProperty("type", out JsonElement typeValue) ? typeValue.GetString() : null;
                    string token = root.TryGetProperty("token", out JsonElement tokenValue) ? tokenValue.GetString() : null;
                    if (!string.Equals(type, "hello", StringComparison.Ordinal)) return false;
                    string expected = File.ReadAllText(_tokenPath, Encoding.UTF8).Trim();
                    return !string.IsNullOrEmpty(token) && string.Equals(token, expected, StringComparison.Ordinal);
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        private void Timer_Tick(object sender, EventArgs e)
        {
            if (_disposed) return;
            _ticks++;

            if (_ready)
            {
                if (_sizeDirty)
                {
                    _sizeDirty = false;
                    Send("{\"type\":\"resize\",\"width\":" + _pendingWidth.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                         ",\"height\":" + _pendingHeight.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}");
                }
                if (_cameraDirty)
                {
                    _cameraDirty = false;
                    CameraPose pose = _camera;
                    Send("{\"type\":\"camera\",\"x\":" + Number(pose.EyeX) + ",\"y\":" + Number(pose.EyeY) +
                         ",\"z\":" + Number(pose.EyeZ) + ",\"tx\":" + Number(pose.TargetX) +
                         ",\"ty\":" + Number(pose.TargetY) + ",\"tz\":" + Number(pose.TargetZ) +
                         ",\"fov\":" + Number(pose.FieldOfView) + "}");
                }
                if (_gridDirty)
                {
                    _gridDirty = false;
                    Send("{\"type\":\"grid\",\"visible\":" + (_pendingGridVisible ? "true" : "false") +
                         ",\"step\":" + Number(_pendingGridStep) + "}");
                }
                if (_clipDirty)
                {
                    _clipDirty = false;
                    Send("{\"type\":\"clip\",\"asset\":" + JsonSerializer.Serialize(_clipAsset ?? string.Empty) +
                         ",\"animation\":" + JsonSerializer.Serialize(_clipAnimation ?? string.Empty) + "}");
                }
            }

            if ((_ticks & 1) == 0) ReadFrame();
        }

        private static string Number(double value)
        {
            return value.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture);
        }

        private void ReloadTimer_Tick(object sender, EventArgs e)
        {
            _reloadTimer.Stop();
            if (_disposed || _package == null || _pendingRoom == null || _pendingScene == null) return;
            if (!_ready)
            {
                // The player is still reading the initial package; wait before rewriting it.
                _reloadTimer.Start();
                return;
            }
            try
            {
                _package.Update(_pendingRoom, _pendingScene, _pendingClips ?? new EditorClipLibrary());
                if (_ready) Send("{\"type\":\"reload\"}");
            }
            catch (Exception ex)
            {
                ReloadFailed?.Invoke(ex.Message);
            }
        }

        private void ReadFrame()
        {
            bool acquired = false;
            try
            {
                acquired = _mutex.WaitOne(10);
            }
            catch (AbandonedMutexException)
            {
                acquired = true;
            }
            if (!acquired) return;

            int width = 0;
            int height = 0;
            long sequence = 0;
            bool copied = false;
            try
            {
                using (MemoryMappedViewAccessor accessor = _map.CreateViewAccessor(0,
                           HeaderBytes + SlotCount * SlotStride, MemoryMappedFileAccess.Read))
                {
                    int latest = accessor.ReadInt32(32);
                    if (latest >= 0 && latest < SlotCount)
                    {
                        long slotOffset = HeaderBytes + latest * SlotStride;
                        long seq = accessor.ReadInt64(slotOffset);
                        if (seq > _lastSequence)
                        {
                            width = accessor.ReadInt32(slotOffset + 8);
                            height = accessor.ReadInt32(slotOffset + 12);
                            int stride = accessor.ReadInt32(slotOffset + 16);
                            int expected = width * 4;
                            if (width > 0 && height > 0 && width <= MaxWidth && height <= MaxHeight &&
                                stride >= expected && expected > 0)
                            {
                                int length = expected * height;
                                accessor.ReadArray(slotOffset + SlotHeaderBytes, _pixels, 0, length);
                                sequence = seq;
                                copied = true;
                            }
                        }
                    }
                }
            }
            finally
            {
                _mutex.ReleaseMutex();
            }

            if (!copied) return;
            _lastSequence = sequence;
            _frameWidth = width;
            _frameHeight = height;

            if (_bitmap == null || _bitmap.PixelWidth != width || _bitmap.PixelHeight != height)
            {
                _bitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgra32, null);
                FrameReady?.Invoke(_bitmap);
            }
            _bitmap.WritePixels(new System.Windows.Int32Rect(0, 0, width, height), _pixels, width * 4, 0);
        }

        private void Send(string json)
        {
            lock (_sendGate)
            {
                if (_writer == null) return;
                try
                {
                    _writer.WriteLine(json);
                }
                catch (Exception)
                {
                    // The read loop or the process exit reports the failure.
                }
            }
        }

        private void Process_Exited(object sender, EventArgs e)
        {
            if (_disposed || _failed) return;
            Post(() => Fail(EditorText.T("editor.viewport.exited")));
        }

        private void Fail(string message)
        {
            if (_disposed || _failed) return;
            _failed = true;
            _ready = false;
            _timer.Stop();
            _reloadTimer.Stop();
            Failed?.Invoke(message ?? EditorText.T("editor.viewport.unavailableDetail"));
        }

        private void Post(Action action)
        {
            if (_ui != null) _ui.Post(_ => { if (!_disposed) action(); }, null);
            else action();
        }

        private void CloseClient(TcpClient client)
        {
            try { client.Close(); } catch (Exception) { }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _timer.Stop();
            _reloadTimer.Stop();
            if (_writer != null)
            {
                try { _writer.WriteLine("{\"type\":\"shutdown\"}"); } catch (Exception) { }
            }
            try { if (_reader != null) _reader.Dispose(); } catch (Exception) { }
            try { if (_writer != null) _writer.Dispose(); } catch (Exception) { }
            try { if (_client != null) _client.Close(); } catch (Exception) { }
            try { if (_listener != null) _listener.Stop(); } catch (Exception) { }

            if (_process != null)
            {
                try
                {
                    if (!_process.HasExited)
                    {
                        if (!_process.WaitForExit(1200)) _process.Kill(true);
                    }
                }
                catch (Exception)
                {
                }
                _process.Dispose();
                _process = null;
            }

            try { _mutex.Dispose(); } catch (Exception) { }
            try { _map.Dispose(); } catch (Exception) { }
            try { if (File.Exists(_tokenPath)) File.Delete(_tokenPath); } catch (Exception) { }
        }
    }
}
