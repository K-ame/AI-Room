using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using AIRoom.Core;
using AIRoom.Packaging;
using GLTFast;
using UniGLTF;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using VRM;

namespace AIRoom.Unity
{
    /// <summary>
    /// Offscreen renderer for the WPF editor viewport (ADR-0023). It loads one preview package,
    /// renders it with the camera the shell sends, and publishes frames into shared memory.
    /// No Host, character, HUD or world state is involved.
    /// </summary>
    [DefaultExecutionOrder(-1000)]
    public sealed class EditorViewportClient : MonoBehaviour
    {
        private const int MaxWidth = 2048;
        private const int MaxHeight = 1280;

        [Serializable]
        public sealed class ControlMessage
        {
            public string type;
            public string token;
            public string message;
            public string asset;
            public string animation;
            public float x;
            public float y;
            public float z;
            public float tx;
            public float ty;
            public float tz;
            public float fov;
            public int width;
            public int height;
            public bool visible;
            public float step;
        }

        private EditorViewportOptions _options;
        private UnityJsonCodec _json;
        private TcpClient _client;
        private StreamReader _reader;
        private StreamWriter _writer;

        private GameObject _root;
        private GameObject _gridRoot;
        private float _gridStep = 0.5f;
        private GameObject _sceneRoot;
        private SceneBuilder _builder;
        private SceneBuildResult _scene;
        private LoadedPackage _package;
        private PostFxRig _postFx;
        private Camera _camera;
        private RenderTexture _target;
        private SharedFrameWriter _frames;

        private GameObject _clipPreview;
        private GltfImport _clipPreviewImport;
        private RuntimeGltfInstance _clipPreviewVrm;
        private Animation _clipPreviewAnimation;
        private Coroutine _clipCoroutine;
        private bool _clipPlaying;
        private int _clipRequestId;

        private byte[] _frameBuffer = new byte[0];
        private byte[] _flipRow = new byte[0];
        private int _readbackWidth;
        private int _readbackHeight;
        private bool _readbackPending;
        private bool _readbackBgra;
        private bool _dirty = true;
        private int _renderUntilFrame = -1;
        private bool _ready;
        private bool _reloading;
        private bool _reloadPending;
        private bool _quitting;
        private bool _quitScheduled;
        private bool _disposed;

        private void Awake()
        {
            Application.runInBackground = true;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = 60;

            _options = EditorViewportOptions.Parse(Environment.GetCommandLineArgs());
            if (!_options.Enabled) return;
            // Localize before reading Error: the option diagnostics come from the catalogs.
            PlayerText.Initialize(_options.Language);
            string error = _options.Error;
            if (error != null)
            {
                Debug.LogError("[AIRoom] editor viewport: " + error);
                QuitSoon();
                return;
            }

            ParkWindow();
            _json = new UnityJsonCodec();
        }

        private async void Start()
        {
            if (_options == null || !_options.Enabled || _options.Error != null) return;
            ParkWindow();
            try
            {
                await ConnectAsync();
                _frames = new SharedFrameWriter(_options.FrameMap, MaxWidth, MaxHeight);
                CreateSceneRoot();
                await LoadSceneAsync();
                CreateTarget(1280, 720);
                CreateCamera();
                _ready = true;
                Send(new ControlMessage { type = "ready" });
                _dirty = true;
                Debug.Log("[AIRoom] EDITOR VIEWPORT READY package=" + _options.PackageDirectory);
                await ReadLoopAsync();
            }
            catch (Exception ex)
            {
                Debug.LogError("[AIRoom] editor viewport failed: " + ex);
                SendError(ex.Message);
                QuitSoon();
            }
        }

        // ---- connection -----------------------------------------------------

        private async Task ConnectAsync()
        {
            string token = File.ReadAllText(_options.TokenFile, Encoding.UTF8).Trim();
            if (token.Length == 0) throw new InvalidOperationException(PlayerText.T("player.host.tokenEmpty"));

            _client = new TcpClient { NoDelay = true };
            Task connect = _client.ConnectAsync("127.0.0.1", _options.ControlPort);
            Task completed = await Task.WhenAny(connect, Task.Delay(5000));
            if (!ReferenceEquals(completed, connect)) throw new TimeoutException(PlayerText.T("player.editor.connectTimeout"));
            await connect;

            NetworkStream stream = _client.GetStream();
            _reader = new StreamReader(stream, new UTF8Encoding(false));
            _writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };

            Send(new ControlMessage { type = "hello", token = token });
            Task<string> read = _reader.ReadLineAsync();
            Task done = await Task.WhenAny(read, Task.Delay(5000));
            if (!ReferenceEquals(done, read)) throw new TimeoutException(PlayerText.T("player.editor.handshakeTimeout"));
            string welcome = await read;
            if (string.IsNullOrEmpty(welcome)) throw new InvalidOperationException(PlayerText.T("player.editor.notHandshaken"));
            ControlMessage reply = JsonUtility.FromJson<ControlMessage>(welcome);
            if (reply == null || !string.Equals(reply.type, "welcome", StringComparison.Ordinal))
                throw new InvalidOperationException(PlayerText.T("player.editor.rejected"));
            Debug.Log("[AIRoom] editor viewport control connected");
        }

        private async Task ReadLoopAsync()
        {
            while (!_quitting)
            {
                string line = await _reader.ReadLineAsync();
                if (line == null) break;
                if (line.Length == 0) continue;
                ControlMessage message;
                try
                {
                    message = JsonUtility.FromJson<ControlMessage>(line);
                }
                catch (Exception ex)
                {
                    // One malformed line must not take the whole viewport down.
                    Debug.LogWarning("[AIRoom] editor viewport ignored a malformed control message: " + ex.Message);
                    continue;
                }
                if (message == null || string.IsNullOrEmpty(message.type)) continue;
                switch (message.type)
                {
                    case "camera":
                        ApplyCamera(message);
                        break;
                    case "resize":
                        Resize(message.width, message.height);
                        break;
                    case "grid":
                        ApplyGrid(message);
                        break;
                    case "clip":
                        ApplyClip(message);
                        break;
                    case "reload":
                        RequestReload();
                        break;
                    case "shutdown":
                        _quitting = true;
                        break;
                }
            }
            if (!_quitting) Debug.Log("[AIRoom] editor viewport control closed");
            QuitSoon();
        }

        private void ApplyCamera(ControlMessage message)
        {
            if (_camera == null) return;
            var eye = new Vector3(message.x, message.y, message.z);
            var target = new Vector3(message.tx, message.ty, message.tz);
            _camera.transform.position = eye;
            Vector3 direction = target - eye;
            if (direction.sqrMagnitude > 0.000001f)
                _camera.transform.rotation = Quaternion.LookRotation(direction, Vector3.up);
            float horizontal = Mathf.Clamp(message.fov, 10f, 120f);
            float aspect = Mathf.Max(0.01f, _camera.aspect);
            _camera.fieldOfView = 2f * Mathf.Atan(Mathf.Tan(horizontal * Mathf.Deg2Rad * 0.5f) / aspect) * Mathf.Rad2Deg;
            _dirty = true;
        }

        private void Resize(int width, int height)
        {
            if (_frames == null) return;
            width = Mathf.Clamp(width, 64, _frames.MaxWidth);
            height = Mathf.Clamp(height, 64, _frames.MaxHeight);
            if (_target != null && _target.width == width && _target.height == height) return;
            CreateTarget(width, height);
            _dirty = true;
        }

        private void ApplyGrid(ControlMessage message)
        {
            float step = message.step > 0f ? Mathf.Max(EditorGrid.MinStep, message.step) : _gridStep;
            if (Mathf.Abs(step - _gridStep) > 0.0001f)
            {
                _gridStep = step;
                if (_gridRoot != null) Destroy(_gridRoot);
                _gridRoot = _root != null ? EditorGrid.Create(_root.transform, _gridStep) : null;
            }
            if (_gridRoot != null) _gridRoot.SetActive(message.visible);
            _dirty = true;
        }

        private void RequestReload()
        {
            if (_reloading)
            {
                _reloadPending = true;
                return;
            }
            StartCoroutine(ReloadCoroutine());
        }

        // ---- clip preview ---------------------------------------------------

        /// <summary>
        /// Loads the model named by the editor's clip library into the room and loops one of its
        /// animations (performance-layer.md §8.1). The preview is presentation-only: it lives beside
        /// the scene root and never touches package data. An empty animation stops the preview.
        /// </summary>
        private void ApplyClip(ControlMessage message)
        {
            StopClipPreview();
            if (string.IsNullOrEmpty(message.asset) || string.IsNullOrEmpty(message.animation)) return;
            int request = ++_clipRequestId;
            _clipCoroutine = StartCoroutine(ClipPreviewCoroutine(request, message.asset, message.animation));
        }

        private IEnumerator ClipPreviewCoroutine(int request, string asset, string animationName)
        {
            if (!ScenePaths.IsSafeClip(asset))
            {
                SendClipError(PlayerText.F("player.editor.clipUnsafe", ("asset", asset)));
                yield break;
            }

            string extension = Path.GetExtension(asset) ?? string.Empty;
            if (!string.Equals(extension, ".glb", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(extension, ".gltf", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(extension, ".vrm", StringComparison.OrdinalIgnoreCase))
            {
                SendClipError(PlayerText.F("player.editor.clipFormat", ("asset", asset)));
                yield break;
            }

            string fullPath = Path.Combine(_options.PackageDirectory, asset.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(fullPath))
            {
                SendClipError(PlayerText.F("player.editor.clipMissing", ("asset", asset)));
                yield break;
            }

            Task<ClipAsset> task = LoadClipAssetAsync(fullPath, extension);
            while (!task.IsCompleted) yield return null;

            if (request != _clipRequestId || _quitting)
            {
                if (task.Status == TaskStatus.RanToCompletion && task.Result != null) task.Result.Dispose();
                yield break;
            }
            _clipCoroutine = null;

            if (task.IsFaulted || task.IsCanceled)
            {
                string message = task.Exception != null
                    ? task.Exception.GetBaseException().Message
                    : PlayerText.T("player.editor.clipLoadFailed");
                SendClipError(message);
                yield break;
            }

            ClipAsset loaded = task.Result;
            AnimationClip clip = FindClip(loaded.Clips, animationName);
            if (clip == null)
            {
                loaded.Dispose();
                SendClipError(PlayerText.F("player.editor.clipNotFound", ("name", animationName)));
                yield break;
            }

            try
            {
                PlacePreview(loaded.Root);
                Animation animation = loaded.Root.GetComponentInChildren<Animation>(true);
                if (animation == null) animation = loaded.Root.AddComponent<Animation>();

                // glTF clips arrive as legacy Animation clips from both importers; setting the
                // flag again is harmless and keeps a Mecanim-imported clip playable here.
                clip.legacy = true;
                if (animation.GetClip(clip.name) == null) animation.AddClip(clip, clip.name);
                animation.playAutomatically = false;
                animation.wrapMode = WrapMode.Loop;
                AnimationState state = animation[clip.name];
                if (state != null)
                {
                    state.wrapMode = WrapMode.Loop;
                    state.speed = 1f;
                    state.enabled = true;
                }
                animation.Play(clip.name);

                _clipPreview = loaded.Root;
                _clipPreviewImport = loaded.Import;
                _clipPreviewVrm = loaded.Vrm;
                _clipPreviewAnimation = animation;
                _clipPlaying = true;
                _dirty = true;

                Debug.Log("[AIRoom] clip preview: " + asset + " · " + clip.name +
                          " · " + clip.length.ToString("0.00") + "s");
                Send(new ControlMessage { type = "clipReady", message = clip.name });
            }
            catch (Exception ex)
            {
                loaded.Dispose();
                SendClipError(ex.Message);
            }
        }

        /// <summary>
        /// Keeps an in-flight load cancellable: the request id advances on every stop, and a stale
        /// load result is destroyed instead of being attached to the scene.
        /// </summary>
        private void StopClipPreview()
        {
            _clipRequestId++;
            if (_clipCoroutine != null)
            {
                StopCoroutine(_clipCoroutine);
                _clipCoroutine = null;
            }
            _clipPlaying = false;
            if (_clipPreviewAnimation != null)
            {
                _clipPreviewAnimation.Stop();
                _clipPreviewAnimation = null;
            }
            if (_clipPreviewVrm != null)
            {
                if (_clipPreviewVrm.Root != null) Destroy(_clipPreviewVrm.Root);
                _clipPreviewVrm = null;
                _clipPreview = null;
            }
            if (_clipPreview != null)
            {
                Destroy(_clipPreview);
                _clipPreview = null;
            }
            if (_clipPreviewImport != null)
            {
                _clipPreviewImport.Dispose();
                _clipPreviewImport = null;
            }
            _dirty = true;
        }

        /// <summary>
        /// Puts the preview model on the floor in front of the current camera and turns it to face
        /// the observer, so the clip is visible without hunting for an anchored stage.
        /// </summary>
        private void PlacePreview(GameObject root)
        {
            if (root == null) return;
            if (_root != null) root.transform.SetParent(_root.transform, false);

            Vector3 forward = Vector3.forward;
            Vector3 position = new Vector3(0f, 0f, 2.6f);
            if (_camera != null)
            {
                forward = _camera.transform.forward;
                forward.y = 0f;
                if (forward.sqrMagnitude < 0.0001f) forward = Vector3.forward;
                forward.Normalize();
                position = _camera.transform.position + forward * 2.6f;
                position.y = 0f;
            }

            root.transform.position = position;
            root.transform.rotation = Quaternion.LookRotation(-forward, Vector3.up);
            root.SetActive(true);
        }

        private static AnimationClip FindClip(AnimationClip[] clips, string name)
        {
            if (clips == null) return null;
            foreach (AnimationClip clip in clips)
                if (clip != null && string.Equals(clip.name, name, StringComparison.Ordinal)) return clip;
            foreach (AnimationClip clip in clips)
                if (clip != null && string.Equals(clip.name, name, StringComparison.OrdinalIgnoreCase)) return clip;
            return null;
        }

        private static AnimationClip[] ToArray(IReadOnlyList<AnimationClip> clips)
        {
            if (clips == null || clips.Count == 0) return new AnimationClip[0];
            var array = new AnimationClip[clips.Count];
            for (int i = 0; i < clips.Count; i++) array[i] = clips[i];
            return array;
        }

        private async Task<ClipAsset> LoadClipAssetAsync(string fullPath, string extension)
        {
            if (string.Equals(extension, ".vrm", StringComparison.OrdinalIgnoreCase))
            {
                RuntimeGltfInstance instance = await VrmUtility.LoadAsync(fullPath, new RuntimeOnlyAwaitCaller());
                if (instance == null || instance.Root == null)
                    throw new InvalidOperationException(
                        PlayerText.F("player.editor.vrmLoadFailed", ("file", Path.GetFileName(fullPath))));
                instance.ShowMeshes();
                instance.EnableUpdateWhenOffscreen();
                return new ClipAsset { Root = instance.Root, Vrm = instance, Clips = ToArray(instance.AnimationClips) };
            }

            var import = new GltfImport();
            try
            {
                string directory = Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrEmpty(directory) &&
                    !directory.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal))
                    directory += Path.DirectorySeparatorChar;
                var baseUri = new Uri(directory ?? string.Empty);
                if (!await import.LoadFile(fullPath, baseUri))
                    throw new InvalidOperationException(
                        PlayerText.F("player.editor.gltfReadFailed", ("file", Path.GetFileName(fullPath))));

                var holder = new GameObject("Clip Preview");
                if (!await import.InstantiateMainSceneAsync(holder.transform))
                {
                    Destroy(holder);
                    throw new InvalidOperationException(
                        PlayerText.F("player.editor.gltfInstantiateFailed", ("file", Path.GetFileName(fullPath))));
                }
                return new ClipAsset { Root = holder, Import = import, Clips = ToArray(import.GetAnimationClips()) };
            }
            catch
            {
                import.Dispose();
                throw;
            }
        }

        private void SendClipError(string message)
        {
            Debug.LogWarning("[AIRoom] clip preview: " + message);
            Send(new ControlMessage
            {
                type = "clipError",
                message = message ?? PlayerText.T("player.editor.clipPreviewFailed")
            });
        }

        private sealed class ClipAsset
        {
            public GameObject Root;
            public GltfImport Import;
            public RuntimeGltfInstance Vrm;
            public AnimationClip[] Clips;

            public void Dispose()
            {
                if (Vrm != null)
                {
                    if (Vrm.Root != null) UnityEngine.Object.Destroy(Vrm.Root);
                    Vrm = null;
                }
                else if (Root != null)
                {
                    UnityEngine.Object.Destroy(Root);
                }
                Root = null;
                if (Import != null)
                {
                    Import.Dispose();
                    Import = null;
                }
                Clips = null;
            }
        }

        // ---- scene ----------------------------------------------------------

        private void CreateSceneRoot()
        {
            _root = new GameObject("Editor Viewport");
            DontDestroyOnLoad(_root);
            _gridRoot = EditorGrid.Create(_root.transform, _gridStep);
        }

        private async Task LoadSceneAsync()
        {
            var loaded = PackageSceneLoader.Load(_options.PackageDirectory, _json);
            foreach (PackageIssue issue in loaded.Issues) Debug.LogWarning("[AIRoom] package: " + issue);
            PackageIssue fatal = FirstFatal(loaded.Issues);
            if (fatal != null)
                throw new InvalidOperationException(PlayerText.F("player.editor.packageInvalid",
                    ("code", fatal.Code), ("message", fatal.Message)));

            var generation = new GameObject("Scene " + Time.frameCount);
            generation.transform.SetParent(_root.transform, false);
            var builder = new SceneBuilder(loaded, generation.transform);
            SceneBuildResult built = await builder.BuildAsync();
            foreach (string warning in built.Warnings) Debug.LogWarning("[AIRoom] scene: " + warning);

            var postFx = new PostFxRig();
            postFx.Build(loaded.Scene, generation.transform);

            GameObject previousRoot = _sceneRoot;
            SceneBuilder previousBuilder = _builder;
            PostFxRig previousFx = _postFx;

            _sceneRoot = generation;
            _builder = builder;
            _scene = built;
            _package = loaded;
            _postFx = postFx;

            if (previousRoot != null) Destroy(previousRoot);
            if (previousBuilder != null) previousBuilder.Dispose();
            if (previousFx != null) previousFx.Dispose();

            if (_camera != null && _target != null)
            {
                _camera.clearFlags = CameraClearFlags.SolidColor;
                _camera.backgroundColor = BackgroundColor(loaded.Scene);
            }
            _dirty = true;
        }

        private IEnumerator ReloadCoroutine()
        {
            _reloading = true;
            Task task = LoadSceneAsync();
            while (!task.IsCompleted) yield return null;
            _reloading = false;
            if (task.IsFaulted)
            {
                string message = task.Exception != null
                    ? task.Exception.GetBaseException().Message
                    : PlayerText.T("player.editor.reloadFailed");
                Debug.LogError("[AIRoom] editor viewport reload failed: " + message);
                Send(new ControlMessage { type = "error", message = message });
            }
            else
            {
                _dirty = true;
                Send(new ControlMessage { type = "reloaded" });
            }

            if (_reloadPending)
            {
                _reloadPending = false;
                RequestReload();
            }
        }

        // ---- rendering ------------------------------------------------------

        private void CreateTarget(int width, int height)
        {
            if (_target != null)
            {
                if (_camera != null) _camera.targetTexture = null;
                _target.Release();
                Destroy(_target);
                _target = null;
            }

            var descriptor = new RenderTextureDescriptor(width, height,
                GraphicsFormat.B8G8R8A8_SRGB, GraphicsFormat.D24_UNorm_S8_UInt);
            descriptor.msaaSamples = 1;
            descriptor.useMipMap = false;
            descriptor.autoGenerateMips = false;
            _target = new RenderTexture(descriptor) { name = "AIRoom Editor Viewport" };
            _readbackBgra = _target.Create();
            if (!_readbackBgra)
            {
                Debug.LogWarning("[AIRoom] BGRA render texture failed; falling back to ARGB32.");
                Destroy(_target);
                _target = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
                {
                    name = "AIRoom Editor Viewport"
                };
                _target.Create();
            }
            if (_camera != null)
            {
                _camera.targetTexture = _target;
                _camera.aspect = (float)width / height;
            }
        }

        private void CreateCamera()
        {
            var go = new GameObject("Editor Camera");
            go.transform.SetParent(_root.transform, false);
            _camera = go.AddComponent<Camera>();
            _camera.fieldOfView = 60f;
            _camera.nearClipPlane = 0.03f;
            _camera.farClipPlane = 500f;
            _camera.clearFlags = CameraClearFlags.SolidColor;
            _camera.backgroundColor = BackgroundColor(_package != null ? _package.Scene : null);
            _camera.allowHDR = true;
            _camera.allowMSAA = true;
            _camera.enabled = false;
            _camera.targetTexture = _target;

            var data = go.GetComponent<UniversalAdditionalCameraData>();
            if (data == null) data = go.AddComponent<UniversalAdditionalCameraData>();
            data.renderPostProcessing = true;
            data.antialiasing = AntialiasingMode.SubpixelMorphologicalAntiAliasing;
            data.antialiasingQuality = AntialiasingQuality.Medium;
        }

        private void Update()
        {
            if (!_ready || _quitting) return;
            // A playing clip animates every frame, so the viewport must keep rendering until it stops.
            if (_clipPlaying) _dirty = true;
            if (_dirty)
            {
                _dirty = false;
                _renderUntilFrame = Time.frameCount + 3;
            }

            bool render = Time.frameCount <= _renderUntilFrame;
            if (_camera != null) _camera.enabled = render;
            if (render && !_readbackPending && _target != null)
                StartCoroutine(CaptureAfterFrame());
        }

        private IEnumerator CaptureAfterFrame()
        {
            yield return new WaitForEndOfFrame();
            if (_readbackPending || _target == null || _camera == null || !_camera.enabled) yield break;
            _readbackPending = true;
            _readbackWidth = _target.width;
            _readbackHeight = _target.height;
            if (_readbackBgra) AsyncGPUReadback.Request(_target, 0, OnReadback);
            else AsyncGPUReadback.Request(_target, 0, TextureFormat.BGRA32, OnReadback);
        }

        private void OnReadback(AsyncGPUReadbackRequest request)
        {
            _readbackPending = false;
            if (request.hasError)
            {
                Debug.LogWarning("[AIRoom] editor viewport readback failed");
                return;
            }

            var data = request.GetData<byte>();
            if (_frameBuffer.Length < data.Length) _frameBuffer = new byte[data.Length];
            data.CopyTo(_frameBuffer);
            // AsyncGPUReadback returns render-texture rows bottom-up on D3D; the shared frame
            // contract (unity-runtime.md section 7) is top-down.
            FlipRows(_frameBuffer, _readbackWidth * 4, _readbackHeight);
            if (_frames != null) _frames.Write(_frameBuffer, _readbackWidth, _readbackHeight);
        }

        private void FlipRows(byte[] pixels, int rowBytes, int height)
        {
            if (rowBytes <= 0 || height <= 1) return;
            if (_flipRow.Length < rowBytes) _flipRow = new byte[rowBytes];
            for (int top = 0, bottom = height - 1; top < bottom; top++, bottom--)
            {
                int topOffset = top * rowBytes;
                int bottomOffset = bottom * rowBytes;
                Buffer.BlockCopy(pixels, topOffset, _flipRow, 0, rowBytes);
                Buffer.BlockCopy(pixels, bottomOffset, pixels, topOffset, rowBytes);
                Buffer.BlockCopy(_flipRow, 0, pixels, bottomOffset, rowBytes);
            }
        }

        // ---- messages -------------------------------------------------------

        private void Send(ControlMessage message)
        {
            if (_writer == null || message == null) return;
            try
            {
                _writer.WriteLine(JsonUtility.ToJson(message));
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[AIRoom] editor viewport send failed: " + ex.Message);
            }
        }

        private void SendError(string message)
        {
            Send(new ControlMessage
            {
                type = "error",
                message = message ?? PlayerText.T("player.editor.unknownError")
            });
        }

        private void OnApplicationQuit()
        {
            Cleanup();
        }

        private void OnDestroy()
        {
            Cleanup();
        }

        private void Cleanup()
        {
            if (_disposed) return;
            _disposed = true;
            StopAllCoroutines();
            StopClipPreview();
            try { if (_writer != null) _writer.Dispose(); } catch (Exception) { }
            try { if (_reader != null) _reader.Dispose(); } catch (Exception) { }
            try { if (_client != null) _client.Close(); } catch (Exception) { }
            _writer = null;
            _reader = null;
            _client = null;
            if (_frames != null) { _frames.Dispose(); _frames = null; }
            if (_postFx != null) { _postFx.Dispose(); _postFx = null; }
            if (_builder != null) { _builder.Dispose(); _builder = null; }
            if (_target != null) { _target.Release(); Destroy(_target); _target = null; }
            if (_root != null) { Destroy(_root); _root = null; }
        }

        private void QuitSoon()
        {
            if (_quitScheduled) return;
            _quitScheduled = true;
            _quitting = true;
            StartCoroutine(QuitAfterDelay());
        }

        private IEnumerator QuitAfterDelay()
        {
            yield return new WaitForSecondsRealtime(0.2f);
            Application.Quit();
        }

        // ---- helpers --------------------------------------------------------

        private static PackageIssue FirstFatal(List<PackageIssue> issues)
        {
            if (issues == null) return null;
            foreach (PackageIssue issue in issues)
            {
                if (issue == null) continue;
                if (string.Equals(issue.Code, PackageIssueCodes.FileNotListed, StringComparison.Ordinal)) continue;
                if (string.Equals(issue.Code, PackageIssueCodes.SceneMissing, StringComparison.Ordinal)) continue;
                if (string.Equals(issue.Code, PackageIssueCodes.ClipManifestInvalid, StringComparison.Ordinal)) continue;
                return issue;
            }
            return null;
        }

        private static Color BackgroundColor(SceneDefinition scene)
        {
            if (scene == null || scene.Environment == null) return new Color(0.04f, 0.045f, 0.06f);
            Color fog = ColorUtil.Parse(scene.Environment.Fog != null ? scene.Environment.Fog.Color : null,
                new Color(0.04f, 0.045f, 0.06f));
            Color ambient = ColorUtil.Parse(scene.Environment.AmbientColor, new Color(0.08f, 0.09f, 0.12f));
            return Color.Lerp(fog, ambient, 0.25f);
        }

        // ---- window parking -------------------------------------------------

#if UNITY_STANDALONE_WIN
        private const int GwlExStyle = -20;
        private const int WsExToolwindow = 0x00000080;
        private const uint SwpNoZorder = 0x0004;
        private const uint SwpNoActivate = 0x0010;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindow(string className, string windowName);

        [DllImport("user32.dll")]
        private static extern IntPtr GetActiveWindow();

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr window, int index);

        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr window, int index, int value);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter,
            int x, int y, int width, int height, uint flags);
#endif

        /// <summary>
        /// The standalone player always creates a window. Keep it off-screen and out of the
        /// taskbar so only the editor's frame layer is visible; the window still renders.
        /// </summary>
        private static void ParkWindow()
        {
#if UNITY_STANDALONE_WIN
            try
            {
                IntPtr handle = FindWindow(null, Application.productName);
                if (handle == IntPtr.Zero) handle = GetActiveWindow();
                if (handle == IntPtr.Zero) return;
                int style = GetWindowLong(handle, GwlExStyle);
                SetWindowLong(handle, GwlExStyle, style | WsExToolwindow);
                SetWindowPos(handle, IntPtr.Zero, -30000, -30000, 320, 180, SwpNoZorder | SwpNoActivate);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[AIRoom] could not park the editor viewport window: " + ex.Message);
            }
#endif
        }
    }
}
