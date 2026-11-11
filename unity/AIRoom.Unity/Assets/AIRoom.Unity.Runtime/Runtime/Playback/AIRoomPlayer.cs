using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using AIRoom.Core;
using AIRoom.Packaging;
using AIRoom.Presentation;
using UnityEngine;
using UnityEngine.Rendering;

namespace AIRoom.Unity
{
    /// <summary>
    /// Window-surface playback for the M2 vertical slice:
    /// load one package -> instantiate scene -> create room cameras -> poll Host GET /state -> present.
    /// The player never writes world state; pausing stops presentation locally while the Host continues.
    /// </summary>
    [DefaultExecutionOrder(-1000)]
    public sealed class AIRoomPlayer : MonoBehaviour, IPlaybackSettingsHost
    {
        /// <summary>
        /// Exit code that tells a supervising desktop shell "my window was destroyed, start me again".
        /// Mirrored by <c>PlaybackSession</c> in the shell; Ctrl+Alt+Q quits with 0 and never restarts.
        /// </summary>
        public const int WindowLostExitCode = 3;

        /// <summary>Standalone players restart themselves at most this many times in a row.</summary>
        private const int MaxSelfRelaunchCount = 3;

        /// <summary>
        /// On-demand interval used while nobody can see the room. One frame per million player-loop
        /// frames is, for all practical purposes, no rendering; the last frame stays on screen
        /// (R-PERF-9). Zero restores the normal target frame rate.
        /// </summary>
        private const int StopRenderFrameInterval = 1000000;

        /// <summary>How long the pause layer stays on screen before rendering stops.</summary>
        private const float PauseRenderGraceSeconds = 0.35f;

        /// <summary>
        /// The loading screen stays at full opacity for a moment after the last asset arrives, then
        /// dissolves into the room. Waiting for the first snapshot avoids revealing a default pose.
        /// </summary>
        private const float RevealSeconds = 0.55f;
        private const float ReduceMotionRevealSeconds = 0.12f;
        private const float FirstSnapshotWaitSeconds = 1.2f;

        /// <summary>
        /// A new Unity window is white until the engine presents its first frame. The player keeps
        /// the window hidden until the loading layer has been painted, then reveals it.
        /// </summary>
        private const float StartupRevealTimeoutSeconds = 2f;

        /// <summary>
        /// Player-loop rate while the pause layer is up or the player is stopped: low enough to
        /// idle (R-PERF-10), high enough that the pause card still reacts to a click. 4 Hz caps
        /// the input delay at about 250 ms. While throttled, OnDemandRendering must not also skip
        /// frames: IMGUI only dispatches events on frames that actually render.
        /// </summary>
        private const int StoppedFrameRate = 4;

        /// <summary>Remembers the monitor-wall choice between launches.</summary>
        private const string WallPrefKey = "airoom.monitorwall";

        /// <summary>Fallback audio state for a player started without the desktop shell.</summary>
        private const string VolumePrefKey = "airoom.audio.volume";
        private const string MutedPrefKey = "airoom.audio.muted";

        /// <summary>Look drag: degrees of view rotation per full window height of drag. Scaled by
        /// the active lens so a zoomed-in view does not turn hypersensitive.</summary>
        private const float ViewLookDegreesPerScreenHeight = 120f;

        /// <summary>Dead zone before a press becomes a view drag instead of a click.</summary>
        private const float ViewDragStartPixels = 4f;

        /// <summary>Free-fly speed while the right button is held (Shift speeds it up).</summary>
        private const float FlySpeedMetersPerSecond = 1.5f;

        private enum ViewGesture
        {
            None,
            Look,
            Orbit,
            Pan
        }

        private PlaybackOptions _options;
        private UnityJsonCodec _json;
        private LoadedPackage _package;
        private SceneBuilder _builder;
        private SceneBuildResult _scene;
        private RoomCameraRig _cameras;
        private RuntimeCameraDirector _cameraDirector;
        private PlaybackAudio _audio;
        private PostFxRig _postFx;
        private CharacterView _character;
        private HostClient _host;
        private PlaybackOverlay _overlay;
        private PlaybackSurface _surface;
        private PlaybackViewModel _view;
        private Transform _root;
        private WorldSnapshot _snapshot;
        private bool _loading = true;
        private bool _ready;
        private bool _paused;
        private bool _failed;
        private string _error;
        private string _loadingText;
        private float _loadingProgress = 0.03f;
        private float _readyAt;
        private float _revealAt = -1f;
        private float _revealDuration;
        private string _hostError;
        private float _fps = 60f;
        private float _startedAt;
        private bool _autoPauseDone;
        private bool _autoResumeDone;
        private bool _captureStarted;
        /// <summary>A frame-sequence render is running: presentation gates are bypassed and every
        /// frame advances by exactly <see cref="_captureFixedDelta"/>.</summary>
        private bool _captureSequenceRunning;
        private float _captureFixedDelta = 1f / 30f;
        private bool _observerReported;
        private bool _hovering = true;
        private bool _surfaceVisible = true;
        private bool _startupWindowHidden;
        private bool _startupPainted;
        private int _startupHiddenRepaints;
        private float _startupHiddenAt;
        private bool _renderStopped;
        private bool _renderThrottled;
        private float _renderStopAt;
        private float _nextStopProbe;
        private bool _resnap;
        private MonitorWall _wall;
        private bool _wallWanted;

        // Runtime settings (settings.md section 6) and the player's own change set.
        private string _displayMode = "windowed";
        private PlaybackGraphics _graphics;
        private string _quality = "high";
        private bool _vsync;
        private int _fpsCap = 60;
        private bool _liveFrameRateLogged;
        private bool _pauseOnFocusLoss = true;
        private bool _cameraNavigation;
        private bool _focusPaused;
        private bool _reduceMotion;
        private float _masterVolume = -1f;
        private bool _muted;
        private AuthorSettingsRuntime _roomSettings;
        private string _pendingLanguage;
        private bool _pendingReduceMotionSet;
        private bool _pendingRuntime;
        private bool _pendingRoom;
        private bool _pendingDirty;
        private float _flushAt;
        private bool _settingsWereOpen;
        private Vector3 _lastMousePosition;
        private float _lastMouseMoveAt;
        private ViewGesture _viewGesture;
        private int _viewGestureButton = -1;
        private bool _viewDragging;
        private Vector2 _viewGestureStart;
        private Vector2 _viewGestureLast;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Bootstrap()
        {
            string[] args = Environment.GetCommandLineArgs();
            if (EditorViewportOptions.IsRequested(args))
            {
                if (FindFirstObjectByType<EditorViewportClient>() != null) return;
                var viewport = new GameObject("AIRoomEditorViewport");
                DontDestroyOnLoad(viewport);
                viewport.AddComponent<EditorViewportClient>();
                return;
            }

            if (FindFirstObjectByType<AIRoomPlayer>() != null) return;
            var go = new GameObject("AIRoomPlayer");
            DontDestroyOnLoad(go);
            go.AddComponent<AIRoomPlayer>();
        }

        private void Awake()
        {
            Application.runInBackground = true;
            _options = PlaybackOptions.Parse(Environment.GetCommandLineArgs());

            // Runtime settings are applied before the scene loads so quality drives the first frame.
            _displayMode = _options.DisplayMode;
            _graphics = PlaybackGraphics.FromOptions(_options);
            _quality = _graphics.Quality;
            _vsync = _options.VSync;
            _fpsCap = _options.FpsCap;
            _pauseOnFocusLoss = _options.PauseOnFocusLoss;
            _cameraNavigation = _options.CameraNavigation;
            _reduceMotion = _options.ReduceMotion;
            _masterVolume = _options.MasterVolume >= 0f
                ? Mathf.Clamp01(_options.MasterVolume)
                : PlayerPrefs.GetFloat(VolumePrefKey, 0.8f);
            _muted = _options.RuntimeProvided
                ? _options.Muted
                : PlayerPrefs.GetInt(MutedPrefKey, 0) != 0;
            _graphics.ApplyAll();

            if (string.IsNullOrEmpty(_options.PackageDirectory))
            {
                string fromEnvironment = Environment.GetEnvironmentVariable("AIROOM_PACKAGE");
                if (!string.IsNullOrEmpty(fromEnvironment)) _options.PackageDirectory = fromEnvironment;
                else _options.PackageDirectory = FindSamplePackage();
            }
            if (string.IsNullOrEmpty(_options.HostUrl))
                _options.HostUrl = Environment.GetEnvironmentVariable("AIROOM_HOST_URL") ?? "http://127.0.0.1:8765";
            if (string.IsNullOrEmpty(_options.TokenFile))
                _options.TokenFile = Environment.GetEnvironmentVariable("AIROOM_TOKEN_FILE")
                                     ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".airoom", "token");

            PlayerText.Initialize(_options.Language);
            _loadingText = PlayerText.T("player.loading.package");
            _loadingProgress = 0.03f;
            _roomSettings = AuthorSettingsRuntime.Load(_options.PackageDirectory, _options.SettingsFile,
                _options.RoomId);
            _roomSettings.Changed += OnAuthorSettingChanged;
            _json = new UnityJsonCodec();
            _view = new PlaybackViewModel();
            _surface = new PlaybackSurface(_options.DisplayMode, _options.Width, _options.Height);
            if (_options.SurfaceInvalid)
                Debug.LogWarning("[AIRoom] surface: unknown value, using window.");
            PlaybackSurfaceKind kind = _surface.Resolve(_options.Surface);
            if (kind != PlaybackSurfaceKind.Window && !PlaybackSurface.SupportsWindowShells)
            {
                Debug.LogWarning("[AIRoom] surface: window shells need the Windows player, using window.");
                kind = PlaybackSurfaceKind.Window;
            }
            _surface.VisibilityChanged += OnSurfaceVisibility;
            _surface.ExpandRequested += ExpandToWindow;
            _surface.PauseToggleRequested += TogglePaused;
            _surface.SwitchToWindowRequested += ExpandToWindow;
            _surface.MonitorWallToggleRequested += ToggleWall;
            _surface.QuitRequested += Quit;
            _surface.WindowLost += OnSurfaceWindowLost;
            if (!_surface.Apply(kind) && kind == PlaybackSurfaceKind.Wallpaper)
                Debug.LogWarning("[AIRoom] surface: wallpaper unavailable, using window.");
            ApplySurfaceFrameRate(_surface.Kind);
            _startupWindowHidden = _surface.HideWindowForStartup();
            if (_startupWindowHidden) _startupHiddenAt = Time.realtimeSinceStartup;

            _overlay = new PlaybackOverlay(this, () => SetPaused(false), Quit, NextCamera,
                () => SwitchSurface(PlaybackSurfaceKind.Pet),
                () => SwitchSurface(PlaybackSurfaceKind.Wallpaper),
                ExpandToWindow, ToggleWall, SelectWallCamera);
            if (!string.IsNullOrEmpty(_options.OpenSettings))
            {
                _overlay.OpenSettings(_options.OpenSettings);
                Debug.Log("[AIRoom] diagnostic settings page=" + _options.OpenSettings);
            }
            _startedAt = Time.realtimeSinceStartup;
        }

        private async void Start()
        {
            try
            {
                await LoadAsync();
            }
            catch (Exception ex)
            {
                Fail(ex.Message);
            }
        }

        private async System.Threading.Tasks.Task LoadAsync()
        {
            if (string.IsNullOrEmpty(_options.PackageDirectory))
            {
                Fail(PlayerText.T("player.error.noPackage"));
                return;
            }

            _loadingText = PlayerText.T("player.loading.verify");
            _loadingProgress = 0.12f;
            _package = PackageSceneLoader.Load(_options.PackageDirectory, _json);
            foreach (var issue in _package.Issues)
                Debug.LogWarning("[AIRoom] package: " + issue);
            if (_package.Issues.Exists(IsFatal))
            {
                Fail(PlayerText.F("player.error.packageInvalid", ("issues", SummarizeIssues(_package.Issues))));
                return;
            }

            // The shell passes the room id; a standalone launch can still key its overrides by the
            // package's room.id (settings.md R-SET-4).
            if (_roomSettings != null && string.IsNullOrEmpty(_roomSettings.RoomId) &&
                _package.Room != null && !string.IsNullOrEmpty(_package.Room.Id))
            {
                _roomSettings.Changed -= OnAuthorSettingChanged;
                _roomSettings = AuthorSettingsRuntime.Load(_package.Directory, _options.SettingsFile,
                    _package.Room.Id);
                _roomSettings.Changed += OnAuthorSettingChanged;
            }

            var root = new GameObject("PlaybackRoot");
            DontDestroyOnLoad(root);
            _root = root.transform;

            _builder = new SceneBuilder(_package, _root);
            _loadingText = PlayerText.T("player.loading.scene");
            _loadingProgress = 0.3f;
            _scene = await _builder.BuildAsync();
            foreach (string warning in _scene.Warnings)
                Debug.LogWarning("[AIRoom] scene: " + warning);

            _loadingText = PlayerText.T("player.loading.cameras");
            _loadingProgress = 0.56f;
            Color background = BackgroundColor(_package.Scene);
            _cameras = new RoomCameraRig();
            _cameras.Build(_package.Room, _scene, background, _root);
            // Cameras and author lights exist now; re-apply so post AA and shadow off/on land.
            _graphics.Bind(_cameras, _scene);
            _graphics.ApplyAll();
            _wall = new MonitorWall(_cameras);
            _wallWanted = _options.Wall || PlayerPrefs.GetInt(WallPrefKey, 0) != 0;
            _cameraDirector = new RuntimeCameraDirector(_package.Room, ActivateDirectedCamera);
            if (!string.IsNullOrEmpty(_options.CameraId)) _cameras.Activate(_options.CameraId);

            _postFx = new PostFxRig();
            _postFx.Build(_package.Scene, _root);

            _character = new CharacterView(_root, _package.Scene != null && _package.Scene.Grade != null
                ? _package.Scene.Grade.Character
                : null);
            _postFx.SetFocusTarget(FocusTarget);
            string avatarPath = ResolveAvatarPath(_package);
            if (!string.IsNullOrEmpty(avatarPath))
            {
                _loadingText = PlayerText.T("player.loading.character");
                _loadingProgress = 0.74f;
                if (!await _character.TryLoadAvatarAsync(avatarPath))
                    Debug.LogWarning("[AIRoom] avatar: using the proxy body.");
            }
            if (_character.HasAvatar)
            {
                _loadingText = PlayerText.T("player.loading.clips");
                _loadingProgress = 0.86f;
                await _character.PrepareClipsAsync(_package.Clips, _package.Room, _package.Directory, avatarPath);
            }

            _loadingText = PlayerText.T("player.loading.audio");
            _loadingProgress = 0.94f;
            _audio = PlaybackAudio.Create(_root, _package.Directory, _package.Room);
            await _audio.LoadAsync();
            _audio.ApplyMaster(_masterVolume, _muted);
            ApplyAuthorSettings();

            _host = new HostClient(_options.HostUrl, _options.TokenFile, _json);
            if (!_host.IsConfigured)
            {
                _hostError = _host.LastError;
                Debug.LogWarning("[AIRoom] host: " + _hostError);
            }

            _loadingProgress = 1f;
            _loadingText = PlayerText.T("player.loading.enter");
            _loading = false;
            _ready = true;
            _readyAt = Time.realtimeSinceStartup;
            _startedAt = _readyAt;
            ApplyWallState();
            StartCoroutine(StateLoop());
            StartCoroutine(ReportObserver(true));
            Debug.Log("[AIRoom] PLAYBACK READY package=" + _package.Directory +
                      " instances=" + _scene.Instances.Count +
                      " proxies=" + _scene.Proxies +
                      " cameras=" + _cameras.Count +
                      " wall=" + (_wall != null && _wall.Shown ? "on" : "off") +
                      " screen=" + Screen.width + "x" + Screen.height +
                      " display=" + Display.main.systemWidth + "x" + Display.main.systemHeight +
                      " mode=" + Screen.fullScreenMode);
            LogCameraDiagnostics();
            if (_options.Stats)
            {
                LogRenderStats();
                StartCoroutine(LogFrameTiming());
            }
        }

        private void LogCameraDiagnostics()
        {
            Camera active = _cameras != null ? _cameras.Active : null;
            if (active == null || _scene == null) return;
            Vector3 position = active.transform.position;
            Vector3 euler = active.transform.eulerAngles;
            Debug.Log("[AIRoom] camera " + active.name + " pos=" + Format(position) +
                      " euler=" + Format(euler) + " fov=" + active.fieldOfView);
            string[] keys = { "room_shell", "desk_main", "desk_chair", "cam_rig", "sofa_01" };
            foreach (string key in keys)
            {
                Vector3 pivot;
                if (!_scene.Pivots.TryGetValue(key, out pivot)) continue;
                Vector3 screen = active.WorldToScreenPoint(pivot);
                Debug.Log("[AIRoom] pivot " + key + " world=" + Format(pivot) +
                          " screen=" + Mathf.RoundToInt(screen.x) + "," + Mathf.RoundToInt(screen.y) +
                          " depth=" + screen.z.ToString("0.00"));
            }
        }

        private static string Format(Vector3 value)
        {
            return "(" + value.x.ToString("0.00") + ", " + value.y.ToString("0.00") + ", " +
                   value.z.ToString("0.00") + ")";
        }

        /// <summary>
        /// One-shot scene budget snapshot for performance acceptance (--stats). Draw calls are
        /// counted per submesh plus the shadow-caster and MToon outline passes; URP uses no depth
        /// prepass with this asset. The total is an upper bound, excluding post-processing and UI.
        /// </summary>
        private void LogRenderStats()
        {
            Renderer[] renderers = FindObjectsByType<Renderer>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
            var seenMeshes = new HashSet<Mesh>();
            var seenMaterials = new HashSet<Material>();
            long triangles = 0;
            int submeshes = 0;
            int shadowDraws = 0;
            int outlineDraws = 0;
            int activeRenderers = 0;
            foreach (Renderer renderer in renderers)
            {
                if (renderer == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy) continue;
                Material[] materials = renderer.sharedMaterials;
                Mesh mesh = null;
                if (renderer is SkinnedMeshRenderer skinned) mesh = skinned.sharedMesh;
                else
                {
                    MeshFilter filter = renderer.GetComponent<MeshFilter>();
                    if (filter != null) mesh = filter.sharedMesh;
                }

                int draws = mesh != null ? mesh.subMeshCount : materials.Length;
                if (draws <= 0) continue;
                activeRenderers++;
                submeshes += draws;
                if (mesh != null && seenMeshes.Add(mesh))
                {
                    for (int submesh = 0; submesh < mesh.subMeshCount; submesh++)
                        triangles += mesh.GetIndexCount(submesh) / 3;
                }

                for (int submesh = 0; submesh < draws; submesh++)
                {
                    Material material = materials.Length == 0
                        ? null
                        : materials[Mathf.Min(submesh, materials.Length - 1)];
                    if (material == null) continue;
                    seenMaterials.Add(material);
                    if (material.shader != null &&
                        string.Equals(material.shader.name, AirRoomVrmMaterialGenerator.MToonShaderName,
                            StringComparison.Ordinal) &&
                        material.GetFloat("_OutlineWidthMode") >= 0.5f &&
                        material.GetShaderPassEnabled("MToonOutline"))
                        outlineDraws++;
                }

                if (renderer.shadowCastingMode != ShadowCastingMode.Off) shadowDraws += draws;
            }

            Debug.Log("[AIRoom] stats scene: renderers=" + activeRenderers +
                      " submeshes=" + submeshes +
                      " materials=" + seenMaterials.Count +
                      " triangles=" + triangles +
                      " shadowDraws=" + shadowDraws +
                      " outlineDraws=" + outlineDraws +
                      " estimatedDrawCalls=" + (submeshes + shadowDraws + outlineDraws) +
                      " (+sky/post/ui)");
            if (_wall != null && _wall.Shown)
                Debug.Log("[AIRoom] stats wall: views=" + _wall.ViewCount +
                          " layout=" + _wall.LayoutName +
                          " tile=" + _wall.TileWidth + "x" + _wall.TileHeight);
        }

        private IEnumerator LogFrameTiming()
        {
            // The first seconds include shader warm-up and avatar upload; measure after that.
            yield return new WaitForSecondsRealtime(5f);
            if (!FrameTimingManager.IsFeatureEnabled())
            {
                Debug.Log("[AIRoom] stats: FrameTimingManager is disabled in this build.");
                yield break;
            }

            var timings = new FrameTiming[1];
            float cpu = 0f;
            float main = 0f;
            float renderThread = 0f;
            float wait = 0f;
            float gpu = 0f;
            int samples = 0;
            float until = Time.realtimeSinceStartup + 3f;
            while (Time.realtimeSinceStartup < until)
            {
                if (FrameTimingManager.GetLatestTimings(1, timings) > 0)
                {
                    cpu += (float)timings[0].cpuFrameTime;
                    main += (float)timings[0].cpuMainThreadFrameTime;
                    renderThread += (float)timings[0].cpuRenderThreadFrameTime;
                    wait += (float)timings[0].cpuMainThreadPresentWaitTime;
                    gpu += (float)timings[0].gpuFrameTime;
                    samples++;
                }
                yield return null;
            }
            if (samples == 0)
                Debug.Log("[AIRoom] stats: no frame timing samples.");
            else
                Debug.Log("[AIRoom] stats frame: cpuMs=" + (cpu / samples).ToString("0.00") +
                          " mainMs=" + (main / samples).ToString("0.00") +
                          " renderThreadMs=" + (renderThread / samples).ToString("0.00") +
                          " presentWaitMs=" + (wait / samples).ToString("0.00") +
                          " gpuMs=" + (gpu / samples).ToString("0.00") +
                          " samples=" + samples);
        }

        private void Fail(string message)
        {
            _loading = false;
            _failed = true;
            _error = message;
            Debug.LogError("[AIRoom] " + message);
        }

        private IEnumerator StateLoop()
        {
            while (true)
            {
                if (_host != null)
                {
                    var request = _host.FetchStateAsync();
                    yield return new WaitUntil(() => request.IsCompleted);

                    if (request.IsFaulted)
                    {
                        string error = request.Exception.GetBaseException().Message;
                        if (!string.Equals(_hostError, error, StringComparison.Ordinal))
                            Debug.LogWarning("[AIRoom] host: " + error);
                        _hostError = error;
                    }
                    else if (request.Result == null)
                    {
                        _hostError = PlayerText.T("player.error.emptyState");
                    }
                    else
                    {
                        bool first = _snapshot == null;
                        _snapshot = request.Result;
                        _hostError = null;
                        if (_cameraDirector != null && AutoDirectorEnabled)
                            _cameraDirector.Observe(_snapshot, DateTime.UtcNow);
                        if (_audio != null)
                            _audio.Observe(_snapshot, DateTime.UtcNow);
                        if (first && _character != null && _scene != null)
                            _character.Apply(_snapshot, _package.Room, _scene, _cameras, 0f, true);
                    }
                }
                yield return new WaitForSecondsRealtime(0.25f);
            }
        }

        private IEnumerator ReportObserver(bool present)
        {
            if (_host == null) yield break;
            var request = _host.SetObserverAsync(present);
            yield return new WaitUntil(() => request.IsCompleted);
            if (request.IsFaulted)
            {
                string error = request.Exception.GetBaseException().Message;
                Debug.LogWarning("[AIRoom] observer: " + error);
                _hostError = error;
            }
            else
            {
                _observerReported = present;
            }
        }

        /// <summary>
        /// True from the first loading frame until the room has faded in. Input waits for the room:
        /// Esc or a camera key pressed over the loading screen must not open a layer nobody can see.
        /// </summary>
        private bool LoadingPresentationActive
        {
            get
            {
                if (_loading) return true;
                if (!_ready || _failed) return false;
                return _revealAt < 0f || Time.realtimeSinceStartup < _revealAt + _revealDuration;
            }
        }

        /// <summary>
        /// Assets are ready, but the first snapshot may still be in flight. Hold the loading screen
        /// until that snapshot lands (or a short timeout for an unreachable Host) so the first room
        /// frame is the current pose rather than the default avatar.
        /// </summary>
        private void UpdateLoadingPresentation()
        {
            if (!_ready || _loading || _failed || _revealAt >= 0f) return;
            bool synced = _snapshot != null || _host == null || !_host.IsConfigured;
            float waited = Time.realtimeSinceStartup - _readyAt;
            if (!synced && waited < FirstSnapshotWaitSeconds) return;
            _revealAt = Time.realtimeSinceStartup;
            _revealDuration = _reduceMotion ? ReduceMotionRevealSeconds : RevealSeconds;
            Debug.Log("[AIRoom] loading reveal synced=" + (synced ? "true" : "false") +
                      " waited=" + waited.ToString("0.00") + "s");
        }

        /// <summary>
        /// Safety net for the hidden startup window: if no Repaint reaches the loading layer
        /// (some drivers stop presenting a hidden window), show it anyway instead of leaving the
        /// player invisible forever.
        /// </summary>
        private void UpdateStartupReveal()
        {
            if (!_startupWindowHidden) return;
            // The loading layer was painted into the previous frame, which has already been
            // presented to the swap chain; showing now cannot expose the engine's blank surface.
            if (_startupPainted)
            {
                RevealStartupWindow();
                return;
            }
            if (Time.realtimeSinceStartup - _startupHiddenAt < StartupRevealTimeoutSeconds) return;
            Debug.LogWarning("[AIRoom] startup window reveal timed out: repaints=" + _startupHiddenRepaints);
            RevealStartupWindow();
        }

        private void RevealStartupWindow()
        {
            if (!_startupWindowHidden) return;
            _startupWindowHidden = false;
            if (_surface != null) _surface.ShowAfterStartup();
            SignalPlayerReady();
            Debug.Log("[AIRoom] startup window revealed: repaints=" + _startupHiddenRepaints +
                      " after=" + (Time.realtimeSinceStartup - _startupHiddenAt).ToString("0.000") + "s");
        }

        /// <summary>
        /// Tells the supervising shell that the loading page is on screen so it can step aside.
        /// A marker file works for every surface, including the wallpaper window reparented under
        /// Explorer, where the process has no ordinary main window to observe.
        /// </summary>
        private void SignalPlayerReady()
        {
            if (_options == null || string.IsNullOrEmpty(_options.ReadyFile)) return;
            string path = _options.ReadyFile;
            _options.ReadyFile = null;
            try
            {
                File.WriteAllText(path, "ready");
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[AIRoom] ready file failed: " + ex.Message);
            }
        }

        private void Update()
        {
            UpdateStartupReveal();
            UpdateLoadingPresentation();
            float realDelta = Time.unscaledDeltaTime;
            if (realDelta > 0f) _fps = Mathf.Lerp(_fps, 1f / realDelta, 0.08f);
            // A capture render must advance the world by a fixed step. captureFramerate only
            // rescales Time.deltaTime, and playback runs on unscaled time, so the step is passed
            // in explicitly instead.
            float delta = _captureSequenceRunning ? _captureFixedDelta : realDelta;

            bool pet = _surface != null && _surface.IsPet;
            bool noHud = pet || (_surface != null && _surface.IsWallpaper);
            if (_surface != null)
            {
                _hovering = _surface.CursorInside();
                bool overButtons = false;
                if (pet && _hovering && !_loading && string.IsNullOrEmpty(_error))
                {
                    Vector2 guiMouse = new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y);
                    overButtons = PetButtons.Hits(guiMouse, Screen.width);
                }
                _surface.Update(overButtons);
            }

            // The pet and wallpaper surfaces have no HUD: Esc, camera keys and camera numbers belong
            // to the window; the wallpaper is controlled from its tray icon and global hotkeys.
            bool settingsOpen = _overlay != null && _overlay.SettingsOpen;
            if (_ready && !_failed && !noHud && !LoadingPresentationActive)
            {
                if (Input.GetKeyDown(KeyCode.Escape))
                {
                    if (settingsOpen) _overlay.CloseSettings();
                    else SetPaused(!_paused);
                }
                else if (!settingsOpen)
                {
                    if (Input.GetKeyDown(KeyCode.C) && !_viewDragging && CameraSwitchAllowed()) NextCamera();
                    if (Input.GetKeyDown(KeyCode.V) && !_viewDragging && CameraSwitchAllowed()) ToggleWall();
                    if (Input.GetKeyDown(KeyCode.LeftBracket) && !_viewDragging && CameraSwitchAllowed()) CycleCamera(-1);
                    if (Input.GetKeyDown(KeyCode.RightBracket) && !_viewDragging && CameraSwitchAllowed()) CycleCamera(1);
                    for (int i = 0; i < 9; i++)
                        if (Input.GetKeyDown(KeyCode.Alpha1 + i) && !_viewDragging && CameraSwitchAllowed()) ActivateCamera(i);
                    if (Input.GetKeyDown(KeyCode.R) && _cameraNavigation && !_viewDragging && _cameras != null)
                    {
                        // Back to the author's shot after exploring; the next directed event may cut again.
                        _cameras.ResetView();
                        if (_cameraDirector != null) _cameraDirector.NoteManual();
                    }
                    if (_audio != null)
                    {
                        if (Input.GetKeyDown(KeyCode.M)) SetMuted(!_muted);
                        if (Input.GetKeyDown(KeyCode.Minus) || Input.GetKeyDown(KeyCode.KeypadMinus))
                            SetMasterVolume(_masterVolume - 0.1f);
                        if (Input.GetKeyDown(KeyCode.Equals) || Input.GetKeyDown(KeyCode.KeypadPlus))
                            SetMasterVolume(_masterVolume + 0.1f);
                    }
                }
            }

            UpdateViewNavigation(settingsOpen, noHud);
            if (_cameras != null) _cameras.Tick(_reduceMotion ? 1f : delta);

            // The director advances hold_s/dwell timers on the real clock; snapshots only carry events.
            if (_ready && _cameraDirector != null && AutoDirectorEnabled) _cameraDirector.Tick(DateTime.UtcNow);
            if (_ready && _audio != null) _audio.Tick(DateTime.UtcNow);

            // Body presentation also stops while nobody can see the room (R-PERF-8); on return it
            // snaps to the current world state instead of replaying what was missed (ADR-0014).
            // A capture render keeps presenting even while the window is covered or unfocused.
            bool presenting = _captureSequenceRunning || (!_paused && !_focusPaused && _surfaceVisible);
            if (_ready && presenting && _character != null && _snapshot != null)
            {
                bool snap = _resnap;
                _resnap = false;
                _character.Apply(_snapshot, _package.Room, _scene, _cameras, snap ? 0f : delta, snap);
            }
            if (_postFx != null)
            {
                _postFx.UpdateFocus(
                    _cameras != null && _cameras.ActiveRole == CameraRoles.Closeup,
                    _cameras != null ? _cameras.Active : null);
                _postFx.SetWideLens(_cameras != null &&
                    (_cameras.ActiveRole == CameraRoles.Wide || _cameras.ActiveRole == CameraRoles.Medium));
            }

            float elapsed = Time.realtimeSinceStartup - _startedAt;
            if (!_autoPauseDone && _ready && !LoadingPresentationActive &&
                !string.IsNullOrEmpty(_options.AutoPauseAt))
            {
                float pauseAt;
                if (float.TryParse(_options.AutoPauseAt, System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out pauseAt) && elapsed >= pauseAt)
                {
                    _autoPauseDone = true;
                    SetPaused(true);
                    Debug.Log("[AIRoom] AUTO PAUSE at " + pauseAt.ToString("0.0") + "s");
                }
            }

            bool captureWanted = !string.IsNullOrEmpty(_options.CapturePath) ||
                                 !string.IsNullOrEmpty(_options.CaptureDirectory);
            if (captureWanted && (_ready || _failed) && !_captureStarted &&
                elapsed >= Mathf.Max(0.1f, _options.CaptureDelay))
            {
                _captureStarted = true;
                if (!string.IsNullOrEmpty(_options.CaptureDirectory))
                    StartCoroutine(CaptureSequenceAndQuit(elapsed));
                else
                    StartCoroutine(CaptureAndQuit(elapsed));
            }

            // The wall reads the active camera set by input/director this frame and re-points the
            // cameras at their tile textures before rendering.
            if (_wall != null) _wall.Update();
            if (_surface != null) _surface.Wall = _wall != null && _wall.Shown;
            UpdateRenderState();
            ProbeRenderStop();
            ProbePausedGui();
            UpdateCursor();
            UpdatePendingSettings();
        }

        /// <summary>--stats: confirm the engine really skips render frames while stopped.</summary>
        private void ProbeRenderStop()
        {
            if (!_renderStopped || _options == null || !_options.Stats) return;
            if (Time.unscaledTime < _nextStopProbe) return;
            _nextStopProbe = Time.unscaledTime + 1f;
            Debug.Log("[AIRoom] stats stop: willCurrentFrameRender=" +
                      OnDemandRendering.willCurrentFrameRender +
                      " frame=" + Time.frameCount + " targetFps=" + Application.targetFrameRate);
        }

        private int _guiEvents;
        private int _guiRepaints;
        private int _guiDraws;
        private float _nextGuiProbe;

        /// <summary>--stats: prove the pause card reached IMGUI before frames stopped.</summary>
        private void ProbePausedGui()
        {
            if (!_paused || _options == null || !_options.Stats) return;
            if (Time.unscaledTime < _nextGuiProbe) return;
            _nextGuiProbe = Time.unscaledTime + 1f;
            Debug.Log("[AIRoom] stats gui: events=" + _guiEvents + " repaints=" + _guiRepaints +
                      " draws=" + _guiDraws +
                      " visible=" + _surfaceVisible + " stopped=" + _renderStopped +
                      " frame=" + Time.frameCount);
            _guiEvents = 0;
            _guiRepaints = 0;
            _guiDraws = 0;
        }

        /// <summary>
        /// Stops drawing when the room has no observer: minimized, cloaked, fully covered or paused.
        /// The pause layer gets a short grace period so the user sees the card before the last frame
        /// freezes. World polling and the Host keep running; only rendering stops (R-PERF-9/12).
        /// </summary>
        private void UpdateRenderState()
        {
            if (!_ready || _loading || _failed) return;

            // A render sequence owns the frame loop until it finishes; nothing may stop or
            // throttle rendering underneath it.
            if (_captureSequenceRunning)
            {
                SetRenderThrottled(false);
                SetRenderStopped(false);
                return;
            }

            // A diagnostic capture must not depend on desktop focus: keep presenting until the
            // screenshot is taken, then the normal covered-window rule takes over again.
            bool capturePending = _options != null &&
                                  (!string.IsNullOrEmpty(_options.CapturePath) ||
                                   !string.IsNullOrEmpty(_options.CaptureDirectory)) &&
                                  !_captureStarted;
            if (capturePending)
            {
                SetRenderStopped(false);
                return;
            }
            if (!_surfaceVisible)
            {
                SetRenderStopped(true);
                return;
            }

            // The settings pages need live input, so they keep rendering even while paused.
            bool paused = _paused || _focusPaused;
            if (!paused || (_overlay != null && _overlay.SettingsOpen))
            {
                SetRenderThrottled(false);
                SetRenderStopped(false);
                return;
            }

            // The window pause card is the only interactive layer that can be on screen while the
            // room is paused. IMGUI does not run on frames OnDemandRendering skips (verified with
            // --stats: events stay at 0 every second while stopped), so a hard stop would leave
            // every button on the card dead. Keep a real but throttled render loop instead.
            // A focus-loss pause draws no card, and hidden windows cannot be clicked, so both
            // still fall through to the full stop below.
            if (_paused && _surface != null && _surface.Kind == PlaybackSurfaceKind.Window)
            {
                SetRenderThrottled(true);
                return;
            }

            SetRenderThrottled(false);
            if (_renderStopped) return;
            if (_renderStopAt <= 0f)
            {
                _renderStopAt = Time.unscaledTime + PauseRenderGraceSeconds;
                return;
            }
            if (Time.unscaledTime >= _renderStopAt) SetRenderStopped(true);
        }

        private void SetRenderStopped(bool stopped)
        {
            if (_renderStopped == stopped) return;
            _renderStopped = stopped;
            _renderThrottled = false;
            _renderStopAt = 0f;
            ApplyFramePolicy();
            _nextStopProbe = 0f;
            Debug.Log("[AIRoom] rendering " + (stopped ? "stopped" : "resumed") +
                      " targetFps=" + Application.targetFrameRate +
                      " t=" + Time.unscaledTime.ToString("0.000"));
        }

        /// <summary>
        /// Keeps the pause card interactive without running the room at full rate. This is a real
        /// 4 Hz render loop, not OnDemandRendering: the latter skips the whole frame, including
        /// IMGUI, which is exactly what made the paused settings button unresponsive.
        /// </summary>
        private void SetRenderThrottled(bool throttled)
        {
            if (_renderThrottled == throttled) return;
            _renderThrottled = throttled;
            if (throttled) _renderStopped = false;
            _renderStopAt = 0f;
            ApplyFramePolicy();
            Debug.Log("[AIRoom] rendering " + (throttled ? "throttled" : "live") +
                      " targetFps=" + Application.targetFrameRate +
                      " t=" + Time.unscaledTime.ToString("0.000"));
        }

        private void ApplyFramePolicy()
        {
            if (_renderStopped)
            {
                OnDemandRendering.renderFrameInterval = StopRenderFrameInterval;
                QualitySettings.vSyncCount = 0;
                Application.targetFrameRate = StoppedFrameRate;
            }
            else if (_renderThrottled)
            {
                // The loop rate is the throttle; skipping frames here would starve OnGUI.
                OnDemandRendering.renderFrameInterval = 0;
                QualitySettings.vSyncCount = 0;
                Application.targetFrameRate = StoppedFrameRate;
            }
            else
            {
                OnDemandRendering.renderFrameInterval = 0;
                ApplyLiveFrameRate();
            }
        }

        /// <summary>
        /// VSync owns the rate when it is on; the frame limit is documented in settings as only
        /// applying without it. Capping a 60 Hz rate on a 144 Hz panel makes each frame wait a
        /// different number of refreshes, which reads as stutter even at a perfect average rate.
        /// </summary>
        private void ApplyLiveFrameRate()
        {
            bool vsync = ShouldVSync();
            int vSyncCount = vsync ? 1 : 0;
            int targetFps = vsync
                ? -1
                : SurfaceFrameRate(_surface != null ? _surface.Kind : PlaybackSurfaceKind.Window);
            // Compare against the live engine values, not a cached pair: the stopped/throttled
            // paths write the frame rate directly, and resuming must put the live rate back.
            bool changed = !_liveFrameRateLogged ||
                           QualitySettings.vSyncCount != vSyncCount ||
                           Application.targetFrameRate != targetFps;
            QualitySettings.vSyncCount = vSyncCount;
            Application.targetFrameRate = targetFps;
            _liveFrameRateLogged = true;
            if (changed)
                Debug.Log("[AIRoom] frame policy vsync=" + vSyncCount + " targetFps=" + targetFps +
                          " cap=" + _fpsCap);
        }

        private IEnumerator CaptureAndQuit(float elapsed)
        {
            yield return new WaitForEndOfFrame();
            // Acceptance captures frame an author's camera around the character; log the camera
            // pose and where the subject lands so a mis-framed shot can be diagnosed from the
            // player log instead of from the picture alone.
            Camera active = _cameras != null ? _cameras.Active : null;
            if (active != null)
            {
                string subject = "none";
                if (_character != null && _character.Root != null)
                {
                    Vector3 head = _character.FocusPoint;
                    Vector3 viewport = active.WorldToViewportPoint(head);
                    subject = "root=" + _character.Root.position.ToString("0.00") +
                              " head=" + head.ToString("0.00") +
                              " viewport=" + viewport.ToString("0.000");
                }
                Debug.Log("[AIRoom] CAPTURE camera=" + active.transform.position.ToString("0.00") +
                          " forward=" + active.transform.forward.ToString("0.000") +
                          " role=" + (_cameras != null ? _cameras.ActiveRole : "?") +
                          " focus=" + (_postFx != null ? _postFx.FocusDistance.ToString("0.00") : "?") +
                          " subject " + subject);
            }
            string path = Path.GetFullPath(_options.CapturePath);
            string directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            ScreenCapture.CaptureScreenshot(path);
            Debug.Log("[AIRoom] CAPTURE " + path + " fps=" + Mathf.RoundToInt(_fps) +
                      " elapsed=" + elapsed.ToString("0.0") + "s");
            yield return new WaitForSecondsRealtime(0.6f);
            Debug.Log("[AIRoom] CAPTURE DONE frames=" + Time.frameCount);
            Quit();
        }

        /// <summary>
        /// Diagnostic animation render. Each presented frame is written as a numbered PNG and the
        /// world advances by exactly 1/capture-fps, so the sequence plays back at real speed even
        /// when PNG encoding is slower than the target frame time. Combine the PNGs with any
        /// encoder (for example ffmpeg -framerate N -i frame_%04d.png …) to get a video.
        /// </summary>
        private IEnumerator CaptureSequenceAndQuit(float elapsed)
        {
            int fps = Mathf.Clamp(_options.CaptureFps, 1, 120);
            int frames = Mathf.Max(1, _options.CaptureFrames);
            string directory = Path.GetFullPath(_options.CaptureDirectory);
            Directory.CreateDirectory(directory);
            _captureFixedDelta = 1f / fps;
            _captureSequenceRunning = true;
            // Capture time keeps shader clocks and Time.time in step with the recorded frames.
            Time.captureFramerate = fps;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;
            Debug.Log("[AIRoom] RENDER start dir=" + directory + " fps=" + fps +
                      " frames=" + frames + " delay=" + elapsed.ToString("0.0") + "s");
            yield return new WaitForEndOfFrame();
            float started = Time.realtimeSinceStartup;
            int written = 0;
            for (int i = 0; i < frames; i++)
            {
                Texture2D shot = ScreenCapture.CaptureScreenshotAsTexture();
                if (shot != null)
                {
                    byte[] png = shot.EncodeToPNG();
                    File.WriteAllBytes(Path.Combine(directory, "frame_" + i.ToString("0000") + ".png"), png);
                    UnityEngine.Object.Destroy(shot);
                    written++;
                }
                if (i % Mathf.Max(1, fps) == 0)
                    Debug.Log("[AIRoom] RENDER frame " + i + "/" + frames);
                yield return new WaitForEndOfFrame();
            }
            Debug.Log("[AIRoom] RENDER DONE frames=" + written + "/" + frames + " in " +
                      (Time.realtimeSinceStartup - started).ToString("0.0") + "s");
            yield return new WaitForSecondsRealtime(0.2f);
            Quit();
        }

        private void SetPaused(bool paused)
        {
            if (_paused == paused) return;
            _paused = paused;
            if (_surface != null) _surface.Paused = paused;
            ApplyPresentationState();
            if (paused)
            {
                // Let the pause layer reach the screen before rendering stops.
                _renderStopAt = Time.unscaledTime + PauseRenderGraceSeconds;
            }
            else
            {
                // Resuming (button, tray or a surface switch) never leaves the settings page on top.
                if (_overlay != null) _overlay.CloseSettings();
                _resnap = true;
                _renderStopAt = 0f;
                SetRenderStopped(false);
            }
            Debug.Log("[AIRoom] presentation " + (paused ? "paused" : "resumed") +
                      " t=" + Time.unscaledTime.ToString("0.000"));
            if (!paused) FlushPending();
            if (_host != null) StartCoroutine(ReportObserver(!paused && _surfaceVisible));
        }

        /// <summary>
        /// Audio and body presentation follow the same presence rule as rendering: the room is
        /// being watched only while it is neither paused nor hidden. World logic is untouched.
        /// </summary>
        private void ApplyPresentationState()
        {
            if (_audio != null) _audio.SetPaused(_paused || _focusPaused || !_surfaceVisible);
        }

        /// <summary>
        /// focus-loss pause (settings.md runtime.pause_on_focus_loss, editor-ui.md 5.4): presentation
        /// stops, but this is not a user pause. No pause card, and the observer stays present.
        /// </summary>
        private void SetFocusPaused(bool paused)
        {
            if (_focusPaused == paused) return;
            _focusPaused = paused;
            ApplyPresentationState();
            if (paused)
            {
                _renderStopAt = Time.unscaledTime + PauseRenderGraceSeconds;
                Debug.Log("[AIRoom] focus lost: presentation paused");
            }
            else
            {
                _resnap = true;
                _renderStopAt = 0f;
                SetRenderStopped(false);
                Debug.Log("[AIRoom] focus regained: presentation resumed");
            }
        }

        private void OnApplicationFocus(bool hasFocus)
        {
            if (_options == null || !_ready || _failed) return;
            if (_captureSequenceRunning) return;
            if (!_pauseOnFocusLoss) return;
            if (_surface == null || _surface.Kind != PlaybackSurfaceKind.Window) return;
            SetFocusPaused(!hasFocus);
        }

        private void NextCamera()
        {
            CycleCamera(1);
        }

        private void CycleCamera(int delta)
        {
            if (_cameras == null || !CameraSwitchAllowed()) return;
            int next = _cameras.ActiveIndex + delta;
            if (_cameras.Count > 0)
            {
                next %= _cameras.Count;
                if (next < 0) next += _cameras.Count;
            }
            ActivateCamera(next);
        }

        /// <summary>
        /// A camera key is a user override: it wins now, and automatic cues take over again at the next
        /// world event (RuntimeCameraDirector). Ignored while there is no camera at that index.
        /// </summary>
        private void ActivateCamera(int index)
        {
            if (_cameras == null || !CameraSwitchAllowed()) return;
            if (!_cameras.Activate(index)) return;
            if (_cameraDirector != null) _cameraDirector.NoteManual();
            ShowCameraHint();
        }

        private void ActivateDirectedCamera(string cameraId)
        {
            if (!AutoDirectorEnabled) return;
            if (_viewDragging)
            {
                // The user is holding a drag; a cut here would yank the view out from under them.
                // Keep manual mode on so the shot is rebuilt after the drag ends.
                if (_cameraDirector != null) _cameraDirector.NoteManual();
                return;
            }
            if (_cameras == null || !_cameras.Activate(cameraId)) return;
            string cue = _cameraDirector == null ? null : _cameraDirector.CurrentCueId;
            Debug.Log("[AIRoom] director camera=" + cameraId + " cue=" + (string.IsNullOrEmpty(cue) ? "-" : cue));
        }

        private bool CameraSwitchAllowed()
        {
            return _roomSettings == null ||
                   _roomSettings.GetToggle(PlaybackBindingCatalog.CameraUserSwitch);
        }

        private bool AutoDirectorEnabled
        {
            get
            {
                return _roomSettings == null ||
                       _roomSettings.GetToggle(PlaybackBindingCatalog.CameraAutoDirector);
            }
        }

        /// <summary>ui.hints / ui.hint_style: a short line after a manual camera switch.</summary>
        private void ShowCameraHint()
        {
            if (_overlay == null || _cameras == null) return;
            if (_roomSettings != null && !_roomSettings.GetToggle(PlaybackBindingCatalog.UiHints)) return;
            bool detailed = _roomSettings != null &&
                            string.Equals(_roomSettings.GetChoice(PlaybackBindingCatalog.UiHintStyle),
                                "detailed", StringComparison.Ordinal);
            _overlay.ShowHint(PlayerText.F(
                detailed ? "player.toast.cameraDetailed" : "player.toast.camera",
                ("camera", _cameras.ActiveLabel)));
        }

        /// <summary>Applies every declared binding after the scene, cameras and audio exist.</summary>
        private void ApplyAuthorSettings()
        {
            if (_roomSettings == null) return;
            ApplyAuthorMix();
            if (_cameras != null && !AutoDirectorEnabled && string.IsNullOrEmpty(_options.CameraId))
                _cameras.ActivatePrimary();
        }

        private void ApplyAuthorMix()
        {
            if (_roomSettings == null || _audio == null) return;
            _audio.SetAuthorMix(
                _roomSettings.GetToggle(PlaybackBindingCatalog.AudioAmbientEnabled),
                (float)_roomSettings.GetNumber(PlaybackBindingCatalog.AudioAmbientVolume),
                _roomSettings.GetToggle(PlaybackBindingCatalog.AudioEffectsEnabled),
                (float)_roomSettings.GetNumber(PlaybackBindingCatalog.AudioEffectsVolume));
        }

        private void OnAuthorSettingChanged(string binding)
        {
            if (_roomSettings == null) return;
            if (string.Equals(binding, PlaybackBindingCatalog.CameraAutoDirector, StringComparison.Ordinal))
            {
                if (!AutoDirectorEnabled && _cameras != null) _cameras.ActivatePrimary();
            }
            ApplyAuthorMix();
            MarkRoomChanged();
        }

        private void MarkRoomChanged()
        {
            if (_options == null || string.IsNullOrEmpty(_options.SettingsFile)) return;
            _pendingRoom = true;
            _pendingDirty = true;
            _flushAt = Time.unscaledTime + 0.5f;
        }

        private void MarkRuntimeChanged()
        {
            if (_options == null || string.IsNullOrEmpty(_options.SettingsFile)) return;
            _pendingRuntime = true;
            _pendingDirty = true;
            _flushAt = Time.unscaledTime + 0.5f;
        }

        private void MarkCommonChanged()
        {
            if (_options == null || string.IsNullOrEmpty(_options.SettingsFile)) return;
            _pendingDirty = true;
            _flushAt = Time.unscaledTime + 0.5f;
        }

        /// <summary>
        /// Writes the change set next to settings.json; the shell merges it through the same
        /// normalization as the app settings and deletes the file (settings.md section 3.1).
        /// </summary>
        private void FlushPending()
        {
            if (!_pendingDirty || _options == null || string.IsNullOrEmpty(_options.SettingsFile)) return;
            var snapshot = new PlaybackSettingsSnapshot
            {
                RoomId = _roomSettings != null ? _roomSettings.RoomId : _options.RoomId,
                Language = _pendingLanguage,
                ReduceMotion = _pendingReduceMotionSet ? (bool?)_reduceMotion : null,
                IncludeRuntime = _pendingRuntime,
                DisplayMode = _displayMode,
                Quality = _quality,
                RenderScale = _graphics.RenderScale,
                Msaa = _graphics.Msaa,
                PostAa = _graphics.PostAa,
                TextureQuality = _graphics.TextureQuality,
                AnisotropicFiltering = _graphics.AnisotropicFiltering,
                Shadows = _graphics.Shadows,
                VSync = _vsync,
                FpsCap = _fpsCap,
                PauseOnFocusLoss = _pauseOnFocusLoss,
                CameraNavigation = _cameraNavigation,
                MasterVolume = _masterVolume < 0f ? 0.8f : _masterVolume,
                Muted = _muted,
                IncludeRoom = _pendingRoom,
                Room = _roomSettings != null ? _roomSettings.Overrides() : null
            };
            if (!PlaybackSettingsWriter.Write(_options.SettingsFile, snapshot))
            {
                // Keep the change set dirty and retry later instead of dropping the user's edits.
                _flushAt = Time.unscaledTime + 5f;
                return;
            }
            // The flags stay set for the rest of the session: the shell only merges the change set
            // after playback ends, so a later flush must never drop a section an earlier flush
            // wrote (borderless mode followed by a room toggle lost the runtime block otherwise).
            _pendingDirty = false;
            Debug.Log("[AIRoom] settings: player change set written");
        }

        private void UpdatePendingSettings()
        {
            bool open = _overlay != null && _overlay.SettingsOpen;
            if (_settingsWereOpen && !open) FlushPending();
            _settingsWereOpen = open;
            if (_pendingDirty && Time.unscaledTime >= _flushAt) FlushPending();
        }

        /// <summary>
        /// Mouse navigation in the window surface, mirroring the editor viewport:
        /// left-drag looks around without moving the camera, Ctrl+left-drag orbits around a pivot
        /// close to the current view, right-drag looks, middle-drag pans, the wheel zooms the lens,
        /// and WASD/QE moves the camera through the room. Any gesture counts as a manual camera
        /// override; the auto-director resumes
        /// at the next world event. Only the window surface qualifies: the pet window uses
        /// left-drag to move itself, and the wallpaper has no HUD or pointer input. Paused,
        /// settings and wall mode all suppress navigation. The runtime setting
        /// runtime.camera_navigation gates the whole feature (off by default).
        /// </summary>
        private void UpdateViewNavigation(bool settingsOpen, bool noHud)
        {
            bool allowed = _cameraNavigation &&
                           _ready && !_failed && !noHud && !_paused && !_focusPaused &&
                           !LoadingPresentationActive && _surfaceVisible && Application.isFocused &&
                           _surface != null && _surface.Kind == PlaybackSurfaceKind.Window &&
                           _cameras != null && _cameras.Count > 0 &&
                           !(_wall != null && _wall.Shown) && !settingsOpen;
            if (!allowed)
            {
                EndViewDrag("blocked");
                _viewGesture = ViewGesture.None;
                _viewGestureButton = -1;
                return;
            }

            Vector2 mouse = Input.mousePosition;
            if (_viewGesture == ViewGesture.None)
            {
                if (Input.GetMouseButtonDown(0))
                    BeginViewDrag(OrbitModifierHeld ? ViewGesture.Orbit : ViewGesture.Look, 0, mouse);
                else if (Input.GetMouseButtonDown(1))
                    BeginViewDrag(ViewGesture.Look, 1, mouse);
                else if (Input.GetMouseButtonDown(2))
                    BeginViewDrag(ViewGesture.Pan, 2, mouse);
            }

            if (_viewGesture != ViewGesture.None && Input.GetMouseButton(_viewGestureButton))
            {
                if (!_viewDragging &&
                    (mouse - _viewGestureStart).sqrMagnitude >= ViewDragStartPixels * ViewDragStartPixels)
                {
                    _viewDragging = true;
                    _viewGestureLast = mouse;
                    if (_viewGesture == ViewGesture.Orbit) _cameras.BeginOrbit();
                    if (_cameraDirector != null) _cameraDirector.NoteManual();
                    Debug.Log("[AIRoom] view drag started mode=" + _viewGesture +
                              " t=" + Time.realtimeSinceStartup.ToString("0.000") +
                              " mouse=" + Mathf.RoundToInt(mouse.x) + "," + Mathf.RoundToInt(mouse.y));
                }

                if (_viewDragging)
                {
                    Vector2 delta = mouse - _viewGestureLast;
                    _viewGestureLast = mouse;
                    float scale = ViewLookDegreesPerScreenHeight * _cameras.LensScale /
                                  Mathf.Max(1, Screen.height);
                    switch (_viewGesture)
                    {
                        case ViewGesture.Look:
                            // Mouse up and right look up and right; pitch is clamped by the rig.
                            _cameras.Look(delta.x * scale, delta.y * scale);
                            break;
                        case ViewGesture.Orbit:
                            _cameras.Orbit(delta.x, delta.y);
                            break;
                        case ViewGesture.Pan:
                            _cameras.Pan(delta.x, delta.y);
                            break;
                    }
                }
            }
            else if (_viewGesture != ViewGesture.None)
            {
                EndViewDrag("release");
                _viewGesture = ViewGesture.None;
                _viewGestureButton = -1;
            }

            float scroll = Input.mouseScrollDelta.y;
            if (Mathf.Abs(scroll) > 0.01f)
            {
                _cameras.Zoom(scroll);
                if (_cameraDirector != null) _cameraDirector.NoteManual();
            }

            // Keyboard movement stays available on its own, not only while the right button is held.
            FlyWithKeys();
        }

        // Ctrl rather than Alt: Windows treats Alt+click as a window-menu/window-move gesture,
        // so a player-window orbit bound to Alt loses or garbles the click before Unity sees it.
        private static bool OrbitModifierHeld
        {
            get { return Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl); }
        }

        private void BeginViewDrag(ViewGesture gesture, int button, Vector2 mouse)
        {
            _viewGesture = gesture;
            _viewGestureButton = button;
            _viewDragging = false;
            _viewGestureStart = mouse;
            _viewGestureLast = mouse;
        }

        /// <summary>WASD/QE moves the camera relative to where it is looking, as in the editor viewport.</summary>
        private void FlyWithKeys()
        {
            Vector3 move = Vector3.zero;
            if (Input.GetKey(KeyCode.W)) move.z += 1f;
            if (Input.GetKey(KeyCode.S)) move.z -= 1f;
            if (Input.GetKey(KeyCode.D)) move.x += 1f;
            if (Input.GetKey(KeyCode.A)) move.x -= 1f;
            if (Input.GetKey(KeyCode.E)) move.y += 1f;
            if (Input.GetKey(KeyCode.Q)) move.y -= 1f;
            if (move.sqrMagnitude <= 0f) return;
            float speed = FlySpeedMetersPerSecond;
            if ((Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift))) speed *= 2.5f;
            _cameras.Move(move.normalized * (speed * Time.unscaledDeltaTime));
            if (_cameraDirector != null) _cameraDirector.NoteManual();
        }

        private void EndViewDrag(string reason)
        {
            if (!_viewDragging) return;
            _viewDragging = false;
            Camera active = _cameras != null ? _cameras.Active : null;
            float yaw = _cameras != null ? _cameras.LookYaw : 0f;
            float pitch = _cameras != null ? _cameras.LookPitch : 0f;
            Debug.Log("[AIRoom] view drag ended mode=" + _viewGesture + " reason=" + reason +
                      " pos=" + (active != null ? Format(active.transform.position) : "-") +
                      " fov=" + (active != null ? active.fieldOfView.ToString("0.0") : "-") +
                      " yaw=" + yaw.ToString("0.0") +
                      " pitch=" + pitch.ToString("0.0") +
                      " t=" + Time.realtimeSinceStartup.ToString("0.000"));
        }

        /// <summary>Hides the cursor after two idle seconds in fullscreen/borderless (editor-ui.md 5.1).</summary>
        private void UpdateCursor()
        {
            if (_surface == null) return;
            Vector3 mouse = Input.mousePosition;
            if ((mouse - _lastMousePosition).sqrMagnitude > 1f)
            {
                _lastMousePosition = mouse;
                _lastMouseMoveAt = Time.unscaledTime;
            }
            bool full = _surface.Kind == PlaybackSurfaceKind.Window &&
                        (string.Equals(_displayMode, "fullscreen", StringComparison.Ordinal) ||
                         string.Equals(_displayMode, "borderless", StringComparison.Ordinal));
            bool hide = _viewDragging || (full && _ready && !_paused && !_focusPaused &&
                        !(_overlay != null && _overlay.SettingsOpen) &&
                        Time.unscaledTime - _lastMouseMoveAt > 2f);
            if (Cursor.visible == hide) Cursor.visible = !hide;
        }

        // ------------------------------------------------------------------ IPlaybackSettingsHost

        public string Language
        {
            get { return PlayerText.Language; }
        }

        public void SetLanguage(string code)
        {
            string requested = string.IsNullOrEmpty(code) || string.Equals(code, "system", StringComparison.Ordinal)
                ? null
                : code;
            string before = PlayerText.Language;
            PlayerText.SetLanguage(requested);
            if (_overlay != null) _overlay.RefreshFont();
            if (string.Equals(before, PlayerText.Language, StringComparison.Ordinal)) return;
            _pendingLanguage = requested ?? "system";
            MarkCommonChanged();
        }

        public bool ReduceMotion
        {
            get { return _reduceMotion; }
        }

        public void SetReduceMotion(bool value)
        {
            if (_reduceMotion == value) return;
            _reduceMotion = value;
            _pendingReduceMotionSet = true;
            MarkCommonChanged();
        }

        public string DisplayMode
        {
            get { return _displayMode; }
        }

        public void SetDisplayMode(string mode)
        {
            string normalized = PlaybackSurface.NormalizeDisplayMode(mode);
            if (string.Equals(_displayMode, normalized, StringComparison.Ordinal)) return;
            _displayMode = normalized;
            if (_surface != null) _surface.SetDisplayMode(normalized);
            MarkRuntimeChanged();
        }

        public string Quality
        {
            get { return _quality; }
        }

        public void SetQuality(string quality)
        {
            if (!_graphics.SetPreset(quality)) return;
            _quality = _graphics.Quality;
            MarkRuntimeChanged();
        }

        public int RenderScale
        {
            get { return _graphics.RenderScale; }
        }

        public void SetRenderScale(int value)
        {
            if (_graphics.SetRenderScale(value)) AdvancedGraphicsChanged();
        }

        public int Msaa
        {
            get { return _graphics.Msaa; }
        }

        public void SetMsaa(int value)
        {
            if (_graphics.SetMsaa(value)) AdvancedGraphicsChanged();
        }

        public string PostAa
        {
            get { return _graphics.PostAa; }
        }

        public void SetPostAa(string value)
        {
            if (_graphics.SetPostAa(value)) AdvancedGraphicsChanged();
        }

        public string TextureQuality
        {
            get { return _graphics.TextureQuality; }
        }

        public void SetTextureQuality(string value)
        {
            if (_graphics.SetTextureQuality(value)) AdvancedGraphicsChanged();
        }

        public int AnisotropicFiltering
        {
            get { return _graphics.AnisotropicFiltering; }
        }

        public void SetAnisotropicFiltering(int value)
        {
            if (_graphics.SetAnisotropicFiltering(value)) AdvancedGraphicsChanged();
        }

        public string Shadows
        {
            get { return _graphics.Shadows; }
        }

        public void SetShadows(string value)
        {
            if (_graphics.SetShadows(value)) AdvancedGraphicsChanged();
        }

        /// <summary>Any advanced change detaches quality from the presets and applies immediately.</summary>
        private void AdvancedGraphicsChanged()
        {
            _quality = _graphics.Quality;
            MarkRuntimeChanged();
        }

        public bool VSync
        {
            get { return _vsync; }
        }

        public void SetVSync(bool value)
        {
            if (_vsync == value) return;
            _vsync = value;
            ApplySurfaceFrameRate(_surface != null ? _surface.Kind : PlaybackSurfaceKind.Window);
            MarkRuntimeChanged();
        }

        public int FpsCap
        {
            get { return _fpsCap; }
        }

        public void SetFpsCap(int cap)
        {
            int normalized = cap <= 0 ? 0 : cap;
            if (_fpsCap == normalized) return;
            _fpsCap = normalized;
            ApplySurfaceFrameRate(_surface != null ? _surface.Kind : PlaybackSurfaceKind.Window);
            MarkRuntimeChanged();
        }

        public bool PauseOnFocusLoss
        {
            get { return _pauseOnFocusLoss; }
        }

        public void SetPauseOnFocusLoss(bool value)
        {
            if (_pauseOnFocusLoss == value) return;
            _pauseOnFocusLoss = value;
            if (!value && _focusPaused) SetFocusPaused(false);
            MarkRuntimeChanged();
        }

        public bool CameraNavigation
        {
            get { return _cameraNavigation; }
        }

        public void SetCameraNavigation(bool value)
        {
            if (_cameraNavigation == value) return;
            _cameraNavigation = value;
            // Leaving free-camera mode returns to the author's shot instead of freezing whatever
            // improvised framing the last gesture left behind.
            if (!value && _cameras != null) _cameras.ResetView();
            MarkRuntimeChanged();
        }

        public float MasterVolume
        {
            get { return _masterVolume; }
        }

        public void SetMasterVolume(float volume)
        {
            float clamped = Mathf.Clamp01(volume);
            if (Mathf.Abs(clamped - _masterVolume) <= 0.0001f) return;
            _masterVolume = clamped;
            if (_audio != null) _audio.ApplyMaster(_masterVolume, _muted);
            MarkRuntimeChanged();
        }

        public bool Muted
        {
            get { return _muted; }
        }

        public void SetMuted(bool value)
        {
            if (_muted == value) return;
            _muted = value;
            if (_audio != null) _audio.ApplyMaster(_masterVolume, _muted);
            MarkRuntimeChanged();
        }

        public AuthorSettingsRuntime RoomSettings
        {
            get { return _roomSettings; }
        }

        /// <summary>
        /// Toggles the monitor wall (window: V or the pause card; wallpaper: tray or Ctrl+Alt+V).
        /// The choice persists; a room with fewer than two cameras cannot show a wall.
        /// </summary>
        private void ToggleWall()
        {
            if (!_ready || _failed || _cameras == null || _cameras.Count < 2) return;
            _wallWanted = !_wallWanted;
            PlayerPrefs.SetInt(WallPrefKey, _wallWanted ? 1 : 0);
            PlayerPrefs.Save();
            ApplyWallState();
            Debug.Log("[AIRoom] wall=" + (_wallWanted ? "on" : "off") +
                      " views=" + (_wall != null ? _wall.ViewCount : 0) +
                      " layout=" + (_wall != null ? _wall.LayoutName : "-"));
        }

        private void ApplyWallState()
        {
            bool allowed = _ready && !_failed && _wallWanted && _surface != null &&
                           _surface.Kind != PlaybackSurfaceKind.Pet &&
                           _cameras != null && _cameras.Count > 1;
            if (_wall != null) _wall.SetShown(allowed);
            if (_surface != null) _surface.Wall = _wall != null && _wall.Shown;
        }

        /// <summary>Clicking a tile focuses that camera full-screen, like a security monitor.</summary>
        private void SelectWallCamera(int index)
        {
            if (_wall == null || !_wall.Shown || _cameras == null) return;
            ActivateCamera(index);
            _wallWanted = false;
            PlayerPrefs.SetInt(WallPrefKey, 0);
            PlayerPrefs.Save();
            ApplyWallState();
            Debug.Log("[AIRoom] wall focus camera=" + (_cameras.IdAt(index) ?? "-"));
        }

        /// <summary>
        /// Switches the window shell without restarting the player (PRES-1..3): the same scene, the
        /// same world, the same host connection. Switching always resumes presentation: the pet
        /// surface has no pause layer, and a paused wallpaper would otherwise freeze on its last
        /// frame with no visible way to resume.
        /// </summary>
        private void SwitchSurface(PlaybackSurfaceKind kind)
        {
            if (_surface == null || _surface.Kind == kind) return;
            if (kind != PlaybackSurfaceKind.Window && !PlaybackSurface.SupportsWindowShells) return;
            if (_paused) SetPaused(false);
            bool applied = _surface.Apply(kind);
            if (!applied && kind == PlaybackSurfaceKind.Wallpaper)
                Debug.LogWarning("[AIRoom] surface: wallpaper unavailable, using window.");
            ApplySurfaceFrameRate(_surface.Kind);
            // The pet window is too small for a grid; the wall returns with the next window or
            // wallpaper surface (the choice itself is remembered).
            ApplyWallState();
            _hovering = true;
            Debug.Log("[AIRoom] surface=" + SurfaceName(_surface.Kind));
        }

        private static string SurfaceName(PlaybackSurfaceKind kind)
        {
            if (kind == PlaybackSurfaceKind.Pet) return "pet";
            if (kind == PlaybackSurfaceKind.Wallpaper) return "wallpaper";
            return "window";
        }

        private void ApplySurfaceFrameRate(PlaybackSurfaceKind kind)
        {
            // A stopped or paused player keeps its low loop rate until it renders live again.
            if (_renderStopped || _renderThrottled) return;
            ApplyLiveFrameRate();
        }

        /// <summary>The wallpaper surface caps itself at 30 fps (presentation-modes §5).</summary>
        private int SurfaceFrameRate(PlaybackSurfaceKind kind)
        {
            if (kind == PlaybackSurfaceKind.Wallpaper)
                return _fpsCap > 0 && _fpsCap < 30 ? _fpsCap : 30;
            return _fpsCap <= 0 ? -1 : _fpsCap;
        }

        /// <summary>VSync is meaningless for a desktop wallpaper that must stay cheap.</summary>
        private bool ShouldVSync()
        {
            return _vsync && (_surface == null || _surface.Kind != PlaybackSurfaceKind.Wallpaper);
        }

        private void TogglePaused()
        {
            SetPaused(!_paused);
        }

        private void ExpandToWindow()
        {
            SwitchSurface(PlaybackSurfaceKind.Window);
        }

        /// <summary>
        /// Minimizing, cloaking or fully covering the window makes the observer leave (PRES-8).
        /// Rendering stops at once while hidden; on return it starts again from the current world
        /// state. The Host keeps ticking either way.
        /// </summary>
        private void OnSurfaceVisibility(bool visible)
        {
            _surfaceVisible = visible;
            _resnap = true;
            if (visible)
            {
                SetRenderStopped(false);
                _renderStopAt = _paused ? Time.unscaledTime + PauseRenderGraceSeconds : 0f;
            }
            else
            {
                // Loading runs on the main loop, and the stopped frame rate would stretch asset
                // loading by an order of magnitude. UpdateRenderState applies the stop once the
                // room is ready and the desktop is still hidden.
                if (_ready && !_loading) SetRenderStopped(true);
            }
            ApplyPresentationState();
            if (_host == null) return;
            Debug.Log("[AIRoom] surface visibility=" + (visible ? "visible" : "hidden"));
            StartCoroutine(ReportObserver(visible && !_paused));
        }

        /// <summary>
        /// Explorer restart destroyed the wallpaper window. A reparented child window cannot survive
        /// its parent, so the only recovery is a new player process: the shell restarts it when the
        /// session is supervised, otherwise the player starts its own successor and exits.
        /// </summary>
        private void OnSurfaceWindowLost()
        {
            if (_host != null) _host.SetObserverBestEffort(false);
            if (_options != null && _options.Supervised)
            {
                Debug.Log("[AIRoom] wallpaper: asking the shell to restart the player.");
                Application.Quit(WindowLostExitCode);
                return;
            }
            if (_options == null || _options.RelaunchCount >= MaxSelfRelaunchCount || !RelaunchSelf())
            {
                Debug.LogError("[AIRoom] wallpaper: could not restart the player; quitting.");
                Application.Quit(WindowLostExitCode);
                return;
            }
            Debug.Log("[AIRoom] wallpaper: started a replacement player; exiting.");
            Application.Quit();
        }

        /// <summary>
        /// Starts a copy of this player with the same arguments, minus the old log file (a new player
        /// writes its own) and the previous relaunch counter. The surface is pinned to wallpaper
        /// because that is the only surface whose window can disappear this way.
        /// </summary>
        private bool RelaunchSelf()
        {
            try
            {
                string executable = System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName;
                string[] args = Environment.GetCommandLineArgs();
                var builder = new System.Text.StringBuilder();
                for (int i = 1; i < args.Length; i++)
                {
                    string arg = args[i] ?? string.Empty;
                    if (string.Equals(arg, "-logFile", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(arg, "-logfile", StringComparison.OrdinalIgnoreCase))
                    {
                        i++;
                        continue;
                    }
                    if (arg.StartsWith("--relaunch-count", StringComparison.OrdinalIgnoreCase))
                    {
                        if (string.Equals(arg, "--relaunch-count", StringComparison.OrdinalIgnoreCase)) i++;
                        continue;
                    }
                    builder.Append(QuoteArgument(arg)).Append(' ');
                }
                builder.Append("--surface wallpaper --relaunch-count ").Append(_options.RelaunchCount + 1);
                var startInfo = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = executable,
                    Arguments = builder.ToString(),
                    WorkingDirectory = Path.GetDirectoryName(executable),
                    UseShellExecute = false,
                    CreateNoWindow = false
                };
                using (var process = System.Diagnostics.Process.Start(startInfo))
                {
                    if (process == null) return false;
                    Debug.Log("[AIRoom] wallpaper: replacement player pid=" + process.Id);
                }
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogError("[AIRoom] wallpaper: could not restart the player: " + ex.Message);
                return false;
            }
        }

        /// <summary>Quotes one command line argument the way CommandLineToArgvW parses it.</summary>
        private static string QuoteArgument(string value)
        {
            if (string.IsNullOrEmpty(value)) return "\"\"";
            if (value.IndexOf(' ') < 0 && value.IndexOf('\t') < 0 && value.IndexOf('"') < 0) return value;
            var builder = new System.Text.StringBuilder("\"");
            int backslashes = 0;
            foreach (char c in value)
            {
                if (c == '\\')
                {
                    backslashes++;
                    continue;
                }
                if (c == '"')
                {
                    builder.Append('\\', backslashes * 2 + 1).Append('"');
                    backslashes = 0;
                    continue;
                }
                if (backslashes > 0)
                {
                    builder.Append('\\', backslashes);
                    backslashes = 0;
                }
                builder.Append(c);
            }
            if (backslashes > 0) builder.Append('\\', backslashes * 2);
            return builder.Append('"').ToString();
        }

        private void OnApplicationPause(bool paused)
        {
            if (_host == null) return;
            if (paused) StartCoroutine(ReportObserver(false));
            else if (!_paused) StartCoroutine(ReportObserver(true));
        }

        private void OnApplicationQuit()
        {
            FlushPending();
            if (_host != null) _host.SetObserverBestEffort(false);
            Cleanup();
        }

        private void OnDestroy()
        {
            Cleanup();
        }

        private void Cleanup()
        {
            StopAllCoroutines();
            if (_roomSettings != null)
            {
                _roomSettings.Changed -= OnAuthorSettingChanged;
                _roomSettings = null;
            }
            _cameraDirector = null;
            if (_audio != null) { _audio.Shutdown(); _audio = null; }
            if (_wall != null) { _wall.Dispose(); _wall = null; }
            if (_cameras != null) { _cameras.Dispose(); _cameras = null; }
            if (_postFx != null) { _postFx.Dispose(); _postFx = null; }
            if (_character != null) { _character.Dispose(); _character = null; }
            if (_builder != null) { _builder.Dispose(); _builder = null; }
            if (_overlay != null) { _overlay.Dispose(); _overlay = null; }
            if (_surface != null) { _surface.Dispose(); _surface = null; }
            if (_root != null) { Destroy(_root.gameObject); _root = null; }
        }

        private void Quit()
        {
            FlushPending();
            if (_host != null) _host.SetObserverBestEffort(false);
            Application.Quit();
#if UNITY_EDITOR
            Debug.Log("[AIRoom] Application.Quit is a no-op in the editor; stop Play mode manually.");
#endif
        }

        private void OnGUI()
        {
            if (_paused)
            {
                _guiEvents++;
                if (Event.current != null && Event.current.type == EventType.Repaint) _guiRepaints++;
            }
            if (_overlay == null || _view == null) return;

            // The OS window starts hidden so the engine's white pre-first-frame surface is never
            // seen. Paint the loading layer while hidden, then reveal the window on a later frame
            // so its first visible content is already the loading screen.
            if (_startupWindowHidden)
            {
                BuildViewModel();
                _overlay.Draw(_view);
                if (Event.current != null && Event.current.type == EventType.Repaint)
                {
                    _startupHiddenRepaints++;
                    _startupPainted = true;
                }
                return;
            }

            // Hidden surfaces have nobody to click anything. A visible pause card is held on a
            // throttled real render loop (UpdateRenderState) instead of a hard stop, because
            // IMGUI only dispatches events on rendered frames.
            if (!_surfaceVisible) return;
            BuildViewModel();
            _overlay.Draw(_view);
            if (Event.current != null && Event.current.type == EventType.Repaint) SignalPlayerReady();
            if (_paused) _guiDraws++;
        }

        private void BuildViewModel()
        {
            bool loadingView = _loading;
            float loadingFade = 1f;
            if (!_loading && _ready && !_failed)
            {
                if (_revealAt < 0f)
                {
                    loadingView = true;
                }
                else
                {
                    float t = _revealDuration <= 0f
                        ? 1f
                        : Mathf.Clamp01((Time.realtimeSinceStartup - _revealAt) / _revealDuration);
                    loadingFade = Mathf.SmoothStep(1f, 0f, t);
                    loadingView = t < 1f;
                }
            }

            _view.Loading = loadingView;
            _view.LoadingFade = loadingFade;
            _view.LoadingProgress = _loadingProgress;
            _view.ReduceMotion = _reduceMotion;
            _view.LoadingText = _loadingText;
            _view.Paused = _paused;
            _view.Error = _error;
            _view.Surface = _surface == null ? "window" : SurfaceName(_surface.Kind);
            _view.CanUsePet = PlaybackSurface.SupportsWindowShells;
            _view.CanUseWallpaper = PlaybackSurface.SupportsWindowShells;
            _view.Hovering = _hovering;
            _view.CameraCount = _cameras != null ? _cameras.Count : 0;
            _view.Wall = _wall;
            _view.WallShown = _wall != null && _wall.Ready;
            _view.WallInteractive = _surface != null && _surface.Kind == PlaybackSurfaceKind.Window;
            _view.CameraSwitchEnabled = CameraSwitchAllowed();
            _view.Playtest = _options != null && _options.Playtest;
        }

        private static string Describe(PackageIssue issue)
        {
            string path = string.IsNullOrEmpty(issue.Path)
                ? ""
                : PlayerText.F("player.warn.issuePath", ("path", issue.Path));
            return PlayerText.F("player.warn.issue", ("code", issue.Code), ("path", path), ("message", issue.Message));
        }

        /// <summary>
        /// Photography focus follows the active shot: the character's head while the shot frames
        /// her, otherwise the camera's authored aim point. Keeping the focus pinned to the
        /// character turned every desk and sofa camera into an unintended bokeh shot.
        /// </summary>
        private Vector3 FocusTarget()
        {
            Camera camera = _cameras != null ? _cameras.Active : null;
            if (camera != null && _character != null && _character.HasAvatar)
            {
                Vector3 head = _character.FocusPoint;
                Vector3 viewport = camera.WorldToViewportPoint(head);
                if (viewport.z > 0f &&
                    viewport.x > -0.1f && viewport.x < 1.1f &&
                    viewport.y > -0.1f && viewport.y < 1.1f)
                    return head;
            }
            return _cameras != null ? _cameras.ActiveLookTarget : Vector3.zero;
        }

        /// <summary>
        /// A project folder legitimately lacks a manifest file list, and editors leave stray files
        /// (backups, OS metadata) behind. Everything else means the package is malformed or its
        /// bytes do not match the manifest, so it must not be rendered.
        /// </summary>
        private static bool IsFatal(PackageIssue issue)
        {
            if (issue == null) return false;
            if (string.Equals(issue.Code, PackageIssueCodes.FileNotListed, StringComparison.Ordinal)) return false;
            if (string.Equals(issue.Code, PackageIssueCodes.SceneMissing, StringComparison.Ordinal)) return false;
            // Stray files never get loaded, so an unsupported extension cannot break playback.
            // Import and export keep validating strictly; only the playback gate is relaxed.
            if (string.Equals(issue.Code, PackageIssueCodes.UnknownType, StringComparison.Ordinal)) return false;
            // A bad clip map only disables clip playback; the room still plays with procedural poses.
            if (string.Equals(issue.Code, PackageIssueCodes.ClipManifestInvalid, StringComparison.Ordinal)) return false;
            return true;
        }

        private static string SummarizeIssues(List<PackageIssue> issues)
        {
            var builder = new System.Text.StringBuilder();
            int shown = 0;
            foreach (var issue in issues)
            {
                if (!IsFatal(issue)) continue;
                if (shown >= 4)
                {
                    builder.AppendLine("…");
                    break;
                }
                if (shown > 0) builder.AppendLine();
                builder.Append(Describe(issue));
                shown++;
            }
            return builder.ToString();
        }

        private static Color BackgroundColor(SceneDefinition scene)
        {
            if (scene == null || scene.Environment == null) return new Color(0.04f, 0.045f, 0.06f);
            Color fog = ColorUtil.Parse(scene.Environment.Fog != null ? scene.Environment.Fog.Color : null, new Color(0.04f, 0.045f, 0.06f));
            Color ambient = ColorUtil.Parse(scene.Environment.AmbientColor, new Color(0.08f, 0.09f, 0.12f));
            return Color.Lerp(fog, ambient, 0.25f);
        }

        /// <summary>
        /// Avatar resolution order: manifest models[] entries that point at a .vrm, then the
        /// conventional assets/avatar.vrm. Both are package data; the player never downloads one.
        /// </summary>
        private static string ResolveAvatarPath(LoadedPackage package)
        {
            if (package == null || string.IsNullOrEmpty(package.Directory)) return null;

            if (package.Manifest != null && package.Manifest.Models != null)
            {
                foreach (ModelLicense model in package.Manifest.Models)
                {
                    if (model == null || string.IsNullOrEmpty(model.Path)) continue;
                    if (!model.Path.EndsWith(".vrm", StringComparison.OrdinalIgnoreCase)) continue;
                    string candidate = Path.GetFullPath(Path.Combine(package.Directory, model.Path));
                    if (File.Exists(candidate)) return candidate;
                    Debug.LogWarning("[AIRoom] avatar: manifest path is missing: " + candidate);
                }
            }

            string fallback = Path.Combine(package.Directory, "assets", "avatar.vrm");
            return File.Exists(fallback) ? fallback : null;
        }

        private static string FindSamplePackage()
        {
            try
            {
                var directory = new DirectoryInfo(Application.dataPath);
                while (directory != null && !File.Exists(Path.Combine(directory.FullName, "AIRoom.sln")))
                    directory = directory.Parent;
                if (directory != null)
                {
                    string sample = Path.Combine(directory.FullName, "samples", "projects", "studio_01");
                    if (Directory.Exists(sample)) return sample;
                }
            }
            catch (Exception)
            {
            }
            return null;
        }
    }
}
