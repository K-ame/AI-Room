using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using AIRoom.Core;
using AIRoom.Editing;
using AIRoom.Editing.Commands;
using AIRoom.Packaging;
using AIRoom.Presentation;
using AIRoom.Settings;
using AIRoom.Shell.Data;
using AIRoom.Shell.Localization;
using AIRoom.Shell.Playback;
using Microsoft.Win32;

namespace AIRoom.Shell.Editor
{
    /// <summary>Catalog access for the editor; the window is modal, so the language is fixed while it is open.</summary>
    internal static class EditorText
    {
        public static string T(string key)
        {
            return LocalizationManager.Instance.Get(key);
        }

        public static string F(string key, params (string Name, object Value)[] values)
        {
            return LocalizationManager.Instance.Format(key, values);
        }

        /// <summary>
        /// Uses the key's ".one" variant when count is exactly 1; English needs it, Chinese and
        /// Japanese keep the same wording in both catalogs.
        /// </summary>
        public static string Count(string key, int count, params (string Name, object Value)[] values)
        {
            return LocalizationManager.Instance.FormatCount(key, count, values);
        }
    }

    /// <summary>Unity-style scene editor built on the real AIRoom project model.</summary>
    public partial class EditorWindow : Window
    {
        private readonly string _projectDirectory;
        private readonly AppSettings _settings;
        private EditorSettings _editorSettings;
        private readonly AppPaths _paths;
        private readonly DispatcherTimer _toastTimer;
        private readonly DispatcherTimer _autosaveTimer;
        private string _settingsTab = "common";
        private bool _settingsLoading;
        private PlaybackSession _playback;
        private WindowState _windowStateBeforePlaytest = WindowState.Normal;
        private bool _closed;
        private EditorProject _project;
        private ProjectDocument _document;
        private List<EditorTreeRow> _treeRows = new List<EditorTreeRow>();
        private readonly HashSet<string> _collapsedTreeKeys = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> _collapsedSections = new HashSet<string>(StringComparer.Ordinal);
        private readonly List<EditorConsoleEntry> _consoleEntries = new List<EditorConsoleEntry>();
        private List<EditorAssetTile> _assetTiles = new List<EditorAssetTile>();
        private readonly List<string> _importQueue = new List<string>();
        private EditorAssetTile _contextTile;
        private string _conflictSource;
        private string _conflictName;
        private int _importedCount;
        private int _importSkippedCount;
        private int _importFailedCount;

        private object _selection;
        private string _selectionKey;
        private string _previewCameraId;
        private string _gameCameraId;
        private string _tool = "select";
        private string _consoleFilter = "all";
        private string _bottomTab = "assets";
        private bool _localSpace;
        private bool _snap;
        private bool _showGrid = true;
        private bool _showOverlays = true;
        private bool _gameView;
        private bool _loaded;
        private bool _loadFailed;
        private bool _allowClose;
        private bool _suppressTreeSelection;
        private bool _suppressComboEvents;
        private bool _suppressCenterTabs;
        private int _frameCount;
        private DateTime _fpsStart = DateTime.UtcNow;
        private int _validationErrors;
        private int _validationWarnings;
        private List<CueTimelineEntry> _cueTimelineEntries = new List<CueTimelineEntry>();
        private List<EditorCueTimelineRow> _cueTimelineRows = new List<EditorCueTimelineRow>();
        private readonly List<TrackRowVisual> _trackRows = new List<TrackRowVisual>();
        private DispatcherTimer _cuePlayTimer;
        private List<CueTimelineEntry> _cuePlayQueue;
        private int _cuePlayIndex;
        private List<EditorClipRow> _clipRows = new List<EditorClipRow>();
        private string _previewClipId;
        private bool _clipsScanned;
        private string _clipRenameId;
        private StackPanel _audioAmbientHost;
        private StackPanel _audioEffectHost;
        private MediaPlayer _audioPlayer;
        private string _audioPreviewPath;
        private StackPanel _cardBody;
        private UnityViewportClient _viewportClient;
        private bool _viewportLive;
        private int _viewportFailures;
        private DateTime _viewportRetryAfter = DateTime.MinValue;

        public EditorWindow(string projectDirectory, AppSettings settings = null,
            EditorSettings editorSettings = null, AppPaths paths = null)
        {
            _projectDirectory = projectDirectory;
            _settings = settings ?? new AppSettings();
            _settings.Normalize();
            _editorSettings = editorSettings ?? EditorSettings.Clone(_settings.Editor);
            _paths = paths ?? new AppPaths();
            InitializeComponent();

            _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.6) };
            _toastTimer.Tick += ToastTimer_Tick;
            _autosaveTimer = new DispatcherTimer();
            _autosaveTimer.Tick += AutosaveTimer_Tick;
            Closed += Window_Closed;

            ApplyCommonSettings(false);

            _suppressComboEvents = true;
            if (ViewPresetCombo.Items.Count > 0) ViewPresetCombo.SelectedIndex = 0;
            _suppressComboEvents = false;

            UpdateSearchPlaceholder();
            UpdateAssetSearchPlaceholder();
        }

        // =====================================================================
        //  lifecycle
        // =====================================================================

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            if (_loaded) return;
            _loaded = true;

            Viewport.SelectionRequested += Viewport_SelectionRequested;
            Viewport.CameraChanged += Viewport_CameraChanged;
            Viewport.TransformCommitted += Viewport_TransformCommitted;
            Viewport.SizeChanged += Viewport_SizeChanged;
            CompositionTarget.Rendering += CompositionTarget_Rendering;
            _fpsStart = DateTime.UtcNow;

            try
            {
                _project = EditorProject.Load(_projectDirectory);
                _project.AcquireSessionLock();
                _document = new ProjectDocument(_project.Room, _project.Scene,
                    _project.AvailableAssetsForValidation());
                _document.Changed += Document_Changed;
                _document.MarkSaved();

                Title = _project.Title + " — " + EditorText.T("editor.windowTitle");
                ProjectTitle.Text = _project.Title;

                BuildAssetTiles();
                Viewport.SetSnapSizes(_editorSettings.GridSize, _editorSettings.AngleSnapDeg,
                    _editorSettings.ScaleSnap);
                Viewport.SetGridSize(_editorSettings.GridSize);
                Viewport.SetProject(_document, Models);

                _snap = _editorSettings.GridSnap;
                _showGrid = _editorSettings.GridVisible;
                _showOverlays = _editorSettings.ShowGizmos;
                Viewport.SetSnap(_snap);
                Viewport.SetShowGrid(_showGrid);
                Viewport.SetShowOverlays(_showOverlays);
                if (SnapButton != null) SnapButton.IsChecked = _snap;
                if (OverlayButton != null) OverlayButton.IsChecked = _showOverlays;
                _document.UndoLimit = _editorSettings.UndoLimit;
                Viewport.CameraSpeed = _editorSettings.ViewportCameraSpeed;
                ApplyStatsVisibility();
                ApplyAutosave();
                ApplyCommonSettings(false);
                BuildTree();
                ReloadCameraCombo();
                SelectInitial();
                UpdateDocumentState();
                RefreshValidation();
                RefreshCueTimeline();
                RefreshPerformanceTracks();
                RefreshConsole();
                UpdateBottomTab(_document.Room.Start != null && _document.Room.Objects?.Count > 0
                    ? "rehearsal" : "assets");
                UpdateViewportStats();

                AppendConsole("info", EditorText.F("editor.console.projectOpened", ("path", _project.Directory)));
                AppendConsole("info", EditorText.F("editor.console.projectSummary",
                    ("room", _project.Room.Id),
                    ("zones", _project.Room.Zones == null ? 0 : _project.Room.Zones.Count),
                    ("objects", _project.Room.Objects == null ? 0 : _project.Room.Objects.Count),
                    ("instances", _project.Scene.Instances == null ? 0 : _project.Scene.Instances.Count),
                    ("cameras", _project.Room.Cameras == null ? 0 : _project.Room.Cameras.Count),
                    ("lights", _project.Scene.Lights == null ? 0 : _project.Scene.Lights.Count)));
            }
            catch (Exception ex)
            {
                _loadFailed = true;
                ShellLog.Error("Could not open editor project", ex);
                ShowMessage(EditorText.T("editor.project.openFailedTitle"), ex.Message);
                AppendConsole("error", EditorText.F("editor.console.exportFailed", ("message", ex.Message)));
            }

            UpdateSearchPlaceholder();
            UpdateAssetSearchPlaceholder();
            UpdateStatusTool();
            if (_document != null) StartViewportClient();
            if (StartWithAuthoring)
            {
                if (_loadFailed) Application.Current.Shutdown(1);
                else StartAuthoring();
            }
        }

        private void Window_Closed(object sender, EventArgs e)
        {
            _closed = true;
            StopRehearsal();
            StopAuthoring();
            CompositionTarget.Rendering -= CompositionTarget_Rendering;
            if (Viewport != null)
            {
                Viewport.TransformCommitted -= Viewport_TransformCommitted;
                Viewport.SizeChanged -= Viewport_SizeChanged;
            }
            DisposeViewportClient();
            if (_project != null) _project.ReleaseSessionLock();
            if (_document != null) _document.Changed -= Document_Changed;
            if (_playback != null)
            {
                _playback.Dispose();
                _playback = null;
            }
            _toastTimer.Stop();
            if (_autosaveTimer != null) _autosaveTimer.Stop();
            if (_cuePlayTimer != null) _cuePlayTimer.Stop();
            StopAudioPreview();
            if (_audioPlayer != null)
            {
                _audioPlayer.Close();
                _audioPlayer = null;
            }
        }

        private void Window_Closing(object sender, CancelEventArgs e)
        {
            if (_allowClose || _loadFailed || _document == null || !_document.IsDirty) return;
            e.Cancel = true;
            CloseDialog.Visibility = Visibility.Visible;
        }

        // =====================================================================
        //  embedded Unity viewport (ADR-0023)
        // =====================================================================

        private void StartViewportClient()
        {
            if (_closed || _viewportClient != null) return;
            if (_viewportFailures >= 3) return;
            if (DateTime.UtcNow < _viewportRetryAfter) return;

            if (!PlaybackLauncher.TryFindPlayerExecutable(out string player))
            {
                RecordViewportFailure();
                AppendConsole("info", EditorText.T("editor.console.viewportUnavailable"));
                UpdateViewportStats();
                return;
            }

            try
            {
                EditorPreviewPackage package = EditorPreviewPackage.Build(_project, _document.Room,
                    _document.Scene, _paths);
                var client = new UnityViewportClient(player, package.PackageDirectory, _paths);
                client.Ready += ViewportClient_Ready;
                client.Failed += ViewportClient_Failed;
                client.ReloadFailed += ViewportClient_ReloadFailed;
                client.ClipPreviewFailed += ViewportClient_ClipPreviewFailed;
                client.FrameReady += ViewportClient_FrameReady;
                _viewportClient = client;

                SendViewportSize();
                SendViewportCamera();
                SendViewportGrid();
                client.Start(package);
            }
            catch (Exception ex)
            {
                RecordViewportFailure();
                AppendConsole("warning", EditorText.F("editor.console.viewportFailed", ("message", ex.Message)));
                DisposeViewportClient();
            }
        }

        /// <summary>
        /// The renderer is restarted on the next document change after a failure, with a five-second
        /// cool-down; three failures in one editing session stop the automatic retries (unity-runtime §8.4).
        /// </summary>
        private void RecordViewportFailure()
        {
            _viewportFailures++;
            _viewportRetryAfter = DateTime.UtcNow.AddSeconds(5);
        }

        private void DisposeViewportClient()
        {
            UnityViewportClient client = _viewportClient;
            _viewportClient = null;
            if (client != null)
            {
                client.Ready -= ViewportClient_Ready;
                client.Failed -= ViewportClient_Failed;
                client.ReloadFailed -= ViewportClient_ReloadFailed;
                client.ClipPreviewFailed -= ViewportClient_ClipPreviewFailed;
                client.FrameReady -= ViewportClient_FrameReady;
                client.Dispose();
            }

            SetViewportLive(false);
            if (Viewport != null) Viewport.ClearRenderFrame();
            UpdateViewportStats();
        }

        /// <summary>
        /// The hierarchy footer explains the proxy 3D world, so it only belongs on screen while that
        /// world is what the user is looking at. Once Unity frames arrive the viewport is real.
        /// </summary>
        private void SetViewportLive(bool live)
        {
            _viewportLive = live;
            if (HierarchyProxyNote != null)
                HierarchyProxyNote.Visibility = live ? Visibility.Collapsed : Visibility.Visible;
        }

        private void ViewportClient_Ready()
        {
            if (_closed) return;
            _viewportFailures = 0;
            AppendConsole("info", EditorText.T("editor.console.viewportReady"));
        }

        private void ViewportClient_Failed(string message)
        {
            if (_closed) return;
            RecordViewportFailure();
            DisposeViewportClient();
            AppendConsole("warning", EditorText.F("editor.console.viewportFailed", ("message", message)));
        }

        private void ViewportClient_ReloadFailed(string message)
        {
            if (_closed) return;
            AppendConsole("warning", EditorText.F("editor.console.viewportReloadFailed", ("message", message)));
        }

        private void ViewportClient_ClipPreviewFailed(string message)
        {
            if (_closed) return;
            _previewClipId = null;
            if (_clipsScanned) RefreshClipLibrary();
            AppendConsole("warning", EditorText.F("editor.console.clipPreviewFailed", ("message", message)));
            ShowToast(EditorText.F("editor.toast.clipPreviewFailed", ("message", message)));
        }

        private void ViewportClient_FrameReady(WriteableBitmap bitmap)
        {
            if (_closed) return;
            Viewport.SetRenderFrame(bitmap);
            if (_viewportLive) return;
            SetViewportLive(true);
            UpdateViewportStats();
        }

        private void Viewport_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            SendViewportSize();
            SendViewportCamera();
        }

        private void SendViewportSize()
        {
            if (_viewportClient == null || Viewport == null) return;
            double width = Viewport.ActualWidth;
            double height = Viewport.ActualHeight;
            if (width < 1 || height < 1) return;

            DpiScale dpi = VisualTreeHelper.GetDpi(Viewport);
            // ActualWidth is measured in the scaled layout; multiply by ui_scale so the Unity frame
            // still matches the physical viewport instead of turning soft when the UI is zoomed.
            double uiScale = Math.Max(0.75, Math.Min(2.0, _settings.Common.UiScale));
            double rawWidth = width * dpi.DpiScaleX * uiScale;
            double rawHeight = height * dpi.DpiScaleY * uiScale;
            double factor = Math.Min(0.75, Math.Min(UnityViewportClient.MaxWidth / rawWidth,
                UnityViewportClient.MaxHeight / rawHeight));
            if (factor <= 0) return;
            _viewportClient.SetViewportSize(
                (int)Math.Round(rawWidth * factor),
                (int)Math.Round(rawHeight * factor));
        }

        private void SendViewportCamera()
        {
            if (_viewportClient == null || Viewport == null) return;
            Point3D eye = Viewport.CameraPosition;
            Point3D target = Viewport.CameraTarget;
            _viewportClient.SetCamera(eye.X, eye.Y, eye.Z, target.X, target.Y, target.Z,
                Viewport.FieldOfView);
        }

        private void SendViewportGrid()
        {
            if (_viewportClient == null) return;
            _viewportClient.SetGrid(_showGrid && !_gameView, _editorSettings.GridSize);
        }

        // =====================================================================
        //  document / selection
        // =====================================================================

        private void Document_Changed()
        {
            if (_document == null) return;

            string key = _selectionKey;
            object resolved = ResolveSelection(key);
            _selection = resolved;
            EnsureTreeVisible(resolved);

            Viewport.Refresh();
            if (_viewportClient != null) _viewportClient.UpdateDocuments(_document.Room, _document.Scene, _project.Clips);
            else if (_loaded) StartViewportClient();
            ReloadCameraCombo();
            BuildTree();

            Viewport.SetSelection(resolved);
            SelectTreeRow(false);
            UpdateSelectionChrome();
            BuildInspector();
            UpdateDocumentState();
            RefreshValidation();
            RefreshCueTimeline();
            RefreshPerformanceTracks();
            if (_clipsScanned)
            {
                RebuildClipFilters();
                RefreshClipLibrary();
            }
            RefreshAssetGrid();
            if (_bottomTab == "audio") RefreshAudioPanel();
            if (_bottomTab == "rehearsal") RefreshRehearsal(true);
            UpdateViewportStats();
        }

        private void ChangeSelection(object selection, bool scrollIntoView)
        {
            _selection = selection;
            _selectionKey = SelectionKey(selection);
            if (EnsureTreeVisible(selection)) BuildTree();

            Viewport.SetSelection(selection);
            SelectTreeRow(scrollIntoView);
            UpdateSelectionChrome();
            BuildInspector();
            RefreshPerformanceTracks();
        }

        private void SelectInitial()
        {
            if (_document == null) return;
            if (_document.Scene.Instances != null)
            {
                foreach (var instance in _document.Scene.Instances)
                {
                    if (instance == null) continue;
                    if (!string.Equals(instance.Id, "room_shell", StringComparison.Ordinal))
                    {
                        ChangeSelection(instance, true);
                        return;
                    }
                }
            }

            var camera = _document.Room.PrimaryCamera();
            if (camera != null)
            {
                ChangeSelection(camera, true);
                return;
            }

            ChangeSelection(new EditorSceneEnvironment(_document.Scene.Environment), true);
        }

        private bool EnsureTreeVisible(object selection)
        {
            bool changed = false;
            Action<string> expand = key =>
            {
                if (!string.IsNullOrEmpty(key) && _collapsedTreeKeys.Remove(key)) changed = true;
            };

            var instance = selection as SceneInstance;
            if (instance != null)
            {
                expand("group:instances");
                var current = instance;
                var guard = new HashSet<string>(StringComparer.Ordinal);
                while (current != null && !string.IsNullOrEmpty(current.Id) && guard.Add(current.Id))
                {
                    expand("inst-expand:" + current.Id);
                    if (string.IsNullOrEmpty(current.Parent)) break;
                    current = FindInstance(current.Parent);
                }
                return changed;
            }

            var obj = selection as ObjectDef;
            if (obj != null)
            {
                expand("group:zones");
                expand("zone-expand:" + obj.Zone);
                return changed;
            }

            var anchor = selection as EditorAnchorSelection;
            if (anchor != null && anchor.Owner != null)
            {
                expand("group:zones");
                expand("zone-expand:" + anchor.Owner.Zone);
                expand("obj-expand:" + anchor.Owner.Id);
                return changed;
            }

            if (selection is ZoneDef) expand("group:zones");
            else if (selection is CameraDef) expand("group:cameras");
            else if (selection is PerformanceDef) expand("group:performances");
            else if (selection is CueDef) expand("group:cues");
            else if (selection is SceneLight) expand("group:lights");
            else if (selection is EditorSceneEnvironment) expand("group:environment");
            return changed;
        }

        private static string SelectionKey(object selection)
        {
            var instance = selection as SceneInstance;
            if (instance != null && instance.Id != null) return "inst:" + instance.Id;

            var obj = selection as ObjectDef;
            if (obj != null && obj.Id != null) return "obj:" + obj.Id;

            var anchor = selection as EditorAnchorSelection;
            if (anchor != null && anchor.Owner != null && anchor.Owner.Id != null && anchor.Anchor != null && anchor.Anchor.Id != null)
                return "anchor:" + anchor.Owner.Id + "/" + anchor.Anchor.Id;

            var camera = selection as CameraDef;
            if (camera != null && camera.Id != null) return "cam:" + camera.Id;

            var performance = selection as PerformanceDef;
            if (performance != null && performance.Id != null) return "perf:" + performance.Id;

            var cue = selection as CueDef;
            if (cue != null && cue.Id != null) return "cue:" + cue.Id;

            var light = selection as SceneLight;
            if (light != null && light.Id != null) return "light:" + light.Id;

            var zone = selection as ZoneDef;
            if (zone != null && zone.Id != null) return "zone:" + zone.Id;

            if (selection is EditorSceneEnvironment) return "env";
            return null;
        }

        private object ResolveSelection(string key)
        {
            if (_document == null || string.IsNullOrEmpty(key)) return null;

            if (string.Equals(key, "env", StringComparison.Ordinal))
                return new EditorSceneEnvironment(_document.Scene.Environment);

            if (key.StartsWith("inst:", StringComparison.Ordinal))
            {
                string id = key.Substring(5);
                foreach (var instance in _document.Scene.Instances ?? new List<SceneInstance>())
                    if (instance != null && string.Equals(instance.Id, id, StringComparison.Ordinal)) return instance;
                return null;
            }

            if (key.StartsWith("obj:", StringComparison.Ordinal))
            {
                string id = key.Substring(4);
                foreach (var obj in _document.Room.Objects ?? new List<ObjectDef>())
                    if (obj != null && string.Equals(obj.Id, id, StringComparison.Ordinal)) return obj;
                return null;
            }

            if (key.StartsWith("anchor:", StringComparison.Ordinal))
            {
                string value = key.Substring(7);
                int slash = value.IndexOf('/');
                if (slash < 0) return null;
                string objectId = value.Substring(0, slash);
                string anchorId = value.Substring(slash + 1);
                foreach (var obj in _document.Room.Objects ?? new List<ObjectDef>())
                {
                    if (obj == null || !string.Equals(obj.Id, objectId, StringComparison.Ordinal)) continue;
                    foreach (var anchor in obj.Anchors ?? new List<AnchorDef>())
                        if (anchor != null && string.Equals(anchor.Id, anchorId, StringComparison.Ordinal))
                            return new EditorAnchorSelection(obj, anchor);
                }
                return null;
            }

            if (key.StartsWith("cam:", StringComparison.Ordinal))
            {
                string id = key.Substring(4);
                foreach (var camera in _document.Room.Cameras ?? new List<CameraDef>())
                    if (camera != null && string.Equals(camera.Id, id, StringComparison.Ordinal)) return camera;
                return null;
            }

            if (key.StartsWith("perf:", StringComparison.Ordinal))
            {
                string id = key.Substring(5);
                foreach (var performance in _document.Room.Performances ?? new List<PerformanceDef>())
                    if (performance != null && string.Equals(performance.Id, id, StringComparison.Ordinal)) return performance;
                return null;
            }

            if (key.StartsWith("cue:", StringComparison.Ordinal))
            {
                string id = key.Substring(4);
                foreach (var cue in _document.Room.Cues ?? new List<CueDef>())
                    if (cue != null && string.Equals(cue.Id, id, StringComparison.Ordinal)) return cue;
                return null;
            }

            if (key.StartsWith("light:", StringComparison.Ordinal))
            {
                string id = key.Substring(6);
                foreach (var light in _document.Scene.Lights ?? new List<SceneLight>())
                    if (light != null && string.Equals(light.Id, id, StringComparison.Ordinal)) return light;
                return null;
            }

            if (key.StartsWith("zone:", StringComparison.Ordinal))
            {
                string id = key.Substring(5);
                foreach (var zone in _document.Room.Zones ?? new List<ZoneDef>())
                    if (zone != null && string.Equals(zone.Id, id, StringComparison.Ordinal)) return zone;
                return null;
            }

            return null;
        }

        // =====================================================================
        //  hierarchy
        // =====================================================================

        private void BuildTree()
        {
            var rows = new List<EditorTreeRow>();
            if (_document == null)
            {
                _treeRows = rows;
                BindTreeRows();
                return;
            }

            var objects = _document.Room.Objects ?? new List<ObjectDef>();
            var zones = _document.Room.Zones ?? new List<ZoneDef>();
            var instances = _document.Scene.Instances ?? new List<SceneInstance>();
            var cameras = _document.Room.Cameras ?? new List<CameraDef>();
            var performances = _document.Room.Performances ?? new List<PerformanceDef>();
            var cues = _document.Room.Cues ?? new List<CueDef>();
            var lights = _document.Scene.Lights ?? new List<SceneLight>();
            string query = TreeSearch == null ? string.Empty : (TreeSearch.Text ?? string.Empty).Trim();
            bool searching = query.Length > 0;
            Func<string, bool> expanded = key => searching || !_collapsedTreeKeys.Contains(key);

            rows.Add(MakeGroupRow("group:zones", EditorText.T("editor.tree.groupZones"), zones.Count, expanded("group:zones")));
            if (expanded("group:zones"))
            {
                var accounted = new HashSet<ObjectDef>();
                foreach (var zone in zones)
                {
                    if (zone == null) continue;
                    var zoneObjects = objects.Where(o => o != null && string.Equals(o.Zone, zone.Id, StringComparison.Ordinal)).ToList();
                    foreach (var obj in zoneObjects) accounted.Add(obj);
                    bool zoneExpanded = expanded("zone-expand:" + zone.Id);
                    rows.Add(new EditorTreeRow
                    {
                        Key = "zone-expand:" + zone.Id,
                        Label = zone.Label ?? zone.Id,
                        Detail = EditorText.Count("editor.tree.zoneObjectCount", zoneObjects.Count, ("count", zoneObjects.Count)),
                        Glyph = "▤",
                        GlyphBrush = ResourceBrush("MutedBrush"),
                        Indent = new Thickness(13, 0, 0, 0),
                        Tag = zone,
                        IsGroup = true,
                        HasChildren = zoneObjects.Count > 0,
                        IsExpanded = zoneExpanded
                    });
                    if (zoneExpanded)
                        foreach (var obj in zoneObjects) AddObjectRows(rows, obj, 1, expanded);
                }

                foreach (var obj in objects)
                {
                    if (obj == null || accounted.Contains(obj)) continue;
                    AddObjectRows(rows, obj, 0, expanded);
                }
            }

            rows.Add(MakeGroupRow("group:instances", EditorText.T("editor.tree.groupInstances"), instances.Count, expanded("group:instances")));
            if (expanded("group:instances")) AddInstanceRows(rows, instances, expanded);

            rows.Add(MakeGroupRow("group:cameras", EditorText.T("editor.tree.groupCameras"), cameras.Count, expanded("group:cameras")));
            if (expanded("group:cameras"))
            {
                foreach (var camera in cameras)
                {
                    if (camera == null) continue;
                    rows.Add(new EditorTreeRow
                    {
                        Label = string.IsNullOrEmpty(camera.Label) ? camera.Id : camera.Label,
                        Detail = camera.Primary == true ? EditorText.T("editor.tree.primaryCamera") : camera.Id,
                        Glyph = "▷",
                        GlyphBrush = ResourceBrush("AxisZBrush"),
                        Indent = new Thickness(13, 0, 0, 0),
                        Tag = camera
                    });
                }
            }

            rows.Add(MakeGroupRow("group:performances", EditorText.T("editor.tree.groupPerformances"), performances.Count, expanded("group:performances")));
            if (expanded("group:performances"))
            {
                foreach (var performance in performances)
                {
                    if (performance == null) continue;
                    rows.Add(new EditorTreeRow
                    {
                        Label = performance.Id,
                        Detail = PerformanceMatchSummary(performance),
                        Glyph = "◈",
                        GlyphBrush = ResourceBrush("AccentBrush"),
                        Indent = new Thickness(13, 0, 0, 0),
                        Tag = performance
                    });
                }
            }

            rows.Add(MakeGroupRow("group:cues", EditorText.T("editor.tree.groupCues"), cues.Count, expanded("group:cues")));
            if (expanded("group:cues"))
            {
                foreach (var cue in cues)
                {
                    if (cue == null) continue;
                    rows.Add(new EditorTreeRow
                    {
                        Label = cue.Id,
                        Detail = CueSummary(cue),
                        Glyph = "▸",
                        GlyphBrush = ResourceBrush("WarningBrush"),
                        Indent = new Thickness(13, 0, 0, 0),
                        Tag = cue
                    });
                }
            }

            rows.Add(MakeGroupRow("group:lights", EditorText.T("editor.tree.groupLights"), lights.Count, expanded("group:lights")));
            if (expanded("group:lights"))
            {
                foreach (var light in lights)
                {
                    if (light == null) continue;
                    rows.Add(new EditorTreeRow
                    {
                        Label = light.Id,
                        Detail = LightTypeLabel(light.Type),
                        Glyph = "✦",
                        GlyphBrush = ResourceBrush("WarningBrush"),
                        Indent = new Thickness(13, 0, 0, 0),
                        Tag = light
                    });
                }
            }

            rows.Add(MakeGroupRow("group:environment", EditorText.T("editor.tree.groupEnvironment"), 1, expanded("group:environment")));
            if (expanded("group:environment"))
            {
                rows.Add(new EditorTreeRow
                {
                    Label = EditorText.T("editor.tree.sceneEnvironment"),
                    Detail = "ambient · sky · fog",
                    Glyph = "◐",
                    GlyphBrush = ResourceBrush("SuccessBrush"),
                    Indent = new Thickness(13, 0, 0, 0),
                    Tag = new EditorSceneEnvironment(_document.Scene.Environment)
                });
            }

            _treeRows = rows;
            BindTreeRows();
            if (TreeSummary != null)
            {
                TreeSummary.Text = instances.Count.ToString(CultureInfo.InvariantCulture);
                TreeSummary.ToolTip = EditorText.F("editor.tree.summary",
                    ("instances", instances.Count), ("objects", objects.Count));
            }
        }

        private static EditorTreeRow MakeGroupRow(string key, string label, int count, bool expanded)
        {
            return new EditorTreeRow
            {
                Key = key,
                Label = label,
                Detail = count.ToString(CultureInfo.InvariantCulture),
                Glyph = string.Empty,
                IsHeader = true,
                HasChildren = count > 0,
                IsExpanded = expanded,
                Indent = new Thickness(0)
            };
        }

        private static string PerformanceMatchSummary(PerformanceDef performance)
        {
            var match = performance.Match;
            string verb = match == null || string.IsNullOrEmpty(match.Verb) ? "—" : match.Verb;
            if (match != null && !string.IsNullOrEmpty(match.Object))
            {
                if (string.IsNullOrEmpty(match.Anchor)) return verb + " · " + match.Object;
                // A slash means the anchor is already a full objectId/anchorId key (same rule as PerformanceSelector).
                return verb + " · " + (match.Anchor.IndexOf('/') >= 0
                    ? match.Anchor
                    : match.Object + "/" + match.Anchor);
            }
            if (match != null && !string.IsNullOrEmpty(match.Anchor))
                return verb + " · " + match.Anchor;
            return verb;
        }

        /// <summary>Localized label for a canonical expression preset; the JSON value stays the preset name.</summary>
        private static string ExpressionPresetLabel(string preset)
        {
            switch (preset)
            {
                case FacialExpressions.Happy: return EditorText.T("editor.expression.happy");
                case FacialExpressions.Angry: return EditorText.T("editor.expression.angry");
                case FacialExpressions.Sad: return EditorText.T("editor.expression.sad");
                case FacialExpressions.Relaxed: return EditorText.T("editor.expression.relaxed");
                case FacialExpressions.Surprised: return EditorText.T("editor.expression.surprised");
                case FacialExpressions.Neutral: return EditorText.T("editor.expression.neutral");
                default: return preset;
            }
        }

        private static string CueSummary(CueDef cue)
        {
            string on = string.IsNullOrEmpty(cue.On) ? "—" : cue.On;
            return string.IsNullOrEmpty(cue.Camera) ? on : on + " → " + cue.Camera;
        }

        private static string MatchSpecificityLabel(PerformanceMatchDef match)
        {
            bool hasObject = match != null && !string.IsNullOrEmpty(match.Object);
            bool hasAnchor = match != null && !string.IsNullOrEmpty(match.Anchor);
            if (hasObject && hasAnchor) return EditorText.T("editor.match.verbObjectAnchor");
            if (hasObject) return EditorText.T("editor.match.verbObject");
            if (hasAnchor) return EditorText.T("editor.match.verbAnchor");
            return EditorText.T("editor.match.verb");
        }

        /// <summary>
        /// What the real playback selector would choose for this entry's own condition. Uses
        /// AIRoom.Presentation.PerformanceSelector so the editor never grows a second rule set.
        /// </summary>
        private string MatchSelectionLabel(PerformanceDef performance)
        {
            var match = performance == null ? null : performance.Match;
            if (match == null || string.IsNullOrEmpty(match.Verb))
                return EditorText.T("editor.match.noSelection");
            if (!string.IsNullOrEmpty(match.Anchor) && string.IsNullOrEmpty(match.Object))
                return EditorText.T("editor.match.invalidAnchor");

            string anchorKey = !string.IsNullOrEmpty(match.Anchor)
                ? (match.Anchor.IndexOf('/') >= 0 ? match.Anchor : match.Object + "/" + match.Anchor)
                : null;
            var winner = new PerformanceSelector(_document.Room).Select(match.Verb, match.Object, anchorKey);
            if (winner == null) return EditorText.T("editor.match.noSelection");
            if (ReferenceEquals(winner, performance)) return EditorText.T("editor.match.wins");
            return EditorText.F("editor.match.shadowedBy", ("id", winner.Id));
        }

        private static bool AffordanceHasPerformance(PerformanceSelector selector, string objectId, AffordanceDef affordance)
        {
            if (selector == null || affordance == null || string.IsNullOrEmpty(affordance.Verb)) return false;
            string anchorKey = null;
            if (!string.IsNullOrEmpty(affordance.Anchor))
                anchorKey = affordance.Anchor.IndexOf('/') >= 0
                    ? affordance.Anchor
                    : objectId + "/" + affordance.Anchor;
            return selector.Select(affordance.Verb, objectId, anchorKey) != null;
        }

        private void AddObjectRows(List<EditorTreeRow> rows, ObjectDef obj, int depth, Func<string, bool> expanded)
        {
            if (obj == null) return;
            int anchors = obj.Anchors == null ? 0 : obj.Anchors.Count;
            bool open = expanded("obj-expand:" + obj.Id);
            rows.Add(new EditorTreeRow
            {
                Key = "obj-expand:" + obj.Id,
                Label = string.IsNullOrEmpty(obj.Label) ? obj.Id : obj.Label,
                Detail = obj.Type ?? "object",
                Glyph = "◇",
                GlyphBrush = ResourceBrush("AccentBrush"),
                Indent = new Thickness(depth * 13, 0, 0, 0),
                Tag = obj,
                HasChildren = anchors > 0,
                IsExpanded = open
            });

            if (!open || anchors == 0) return;
            foreach (var anchor in obj.Anchors)
            {
                if (anchor == null) continue;
                rows.Add(new EditorTreeRow
                {
                    Label = anchor.Id,
                    Detail = anchor.Pose ?? "anchor",
                    Glyph = "·",
                    GlyphBrush = ResourceBrush("WarningBrush"),
                    Indent = new Thickness((depth + 1) * 13, 0, 0, 0),
                    Tag = new EditorAnchorSelection(obj, anchor)
                });
            }
        }

        private void AddInstanceRows(List<EditorTreeRow> rows, List<SceneInstance> instances, Func<string, bool> expanded)
        {
            var byId = new Dictionary<string, SceneInstance>(StringComparer.Ordinal);
            foreach (var instance in instances)
                if (instance != null && !string.IsNullOrEmpty(instance.Id)) byId[instance.Id] = instance;

            var children = new Dictionary<string, List<SceneInstance>>(StringComparer.Ordinal);
            var roots = new List<SceneInstance>();
            foreach (var instance in instances)
            {
                if (instance == null) continue;
                string parent = instance.Parent;
                if (!string.IsNullOrEmpty(parent) && byId.ContainsKey(parent) &&
                    !string.Equals(parent, instance.Id, StringComparison.Ordinal))
                {
                    List<SceneInstance> list;
                    if (!children.TryGetValue(parent, out list))
                    {
                        list = new List<SceneInstance>();
                        children[parent] = list;
                    }
                    list.Add(instance);
                }
                else
                {
                    roots.Add(instance);
                }
            }

            var visited = new HashSet<string>(StringComparer.Ordinal);
            foreach (var root in roots) AddInstanceRow(rows, root, children, visited, 1, expanded);
            foreach (var instance in instances)
                if (instance != null) AddInstanceRow(rows, instance, children, visited, 1, expanded);
        }

        private void AddInstanceRow(List<EditorTreeRow> rows, SceneInstance instance,
            Dictionary<string, List<SceneInstance>> children, HashSet<string> visited, int depth,
            Func<string, bool> expanded)
        {
            if (instance == null) return;
            string id = instance.Id;
            if (!string.IsNullOrEmpty(id) && !visited.Add(id)) return;

            string label;
            if (string.Equals(instance.Id, "room_shell", StringComparison.Ordinal))
                label = EditorText.T("editor.tree.roomShell");
            else label = EditorProject.DisplayName(instance);
            if (string.IsNullOrEmpty(label)) label = instance.Id;

            List<SceneInstance> nested = null;
            bool hasChildren = !string.IsNullOrEmpty(id) && children.TryGetValue(id, out nested) && nested.Count > 0;
            if (!hasChildren) nested = null;
            bool open = expanded("inst-expand:" + id);

            string detail = instance.Id;
            if (!instance.Visible) detail += EditorText.T("editor.tree.hidden");
            rows.Add(new EditorTreeRow
            {
                Key = "inst-expand:" + id,
                Label = label,
                Detail = detail,
                Glyph = "■",
                GlyphBrush = instance.Visible ? ResourceBrush("TextBrush") : ResourceBrush("FaintBrush"),
                Indent = new Thickness(depth * 13, 0, 0, 0),
                Tag = instance,
                HasChildren = hasChildren,
                IsExpanded = open,
                ShowVisibility = true,
                IsVisible = instance.Visible,
                IsDimmed = !instance.Visible
            });

            if (!open || !hasChildren) return;
            foreach (var child in nested)
                AddInstanceRow(rows, child, children, visited, depth + 1, expanded);
        }

        private void BindTreeRows()
        {
            if (EditorTree == null) return;
            string query = TreeSearch == null ? string.Empty : (TreeSearch.Text ?? string.Empty).Trim();
            IEnumerable<EditorTreeRow> visible = _treeRows;
            if (query.Length > 0)
            {
                visible = _treeRows.Where(row =>
                    (!string.IsNullOrEmpty(row.Label) && row.Label.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0) ||
                    (!string.IsNullOrEmpty(row.Detail) && row.Detail.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0));
            }

            _suppressTreeSelection = true;
            EditorTree.ItemsSource = visible.ToList();
            _suppressTreeSelection = false;
            SelectTreeRow(false);
        }

        private void SelectTreeRow(bool scrollIntoView)
        {
            if (EditorTree == null) return;
            _suppressTreeSelection = true;
            try
            {
                object match = null;
                foreach (object entry in EditorTree.Items)
                {
                    var row = entry as EditorTreeRow;
                    if (row != null && row.Tag != null && string.Equals(SelectionKey(row.Tag), _selectionKey, StringComparison.Ordinal))
                    {
                        match = row;
                        break;
                    }
                }
                EditorTree.SelectedItem = match;
                if (match != null && scrollIntoView) EditorTree.ScrollIntoView(match);
            }
            finally
            {
                _suppressTreeSelection = false;
            }
        }

        private void EditorTree_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressTreeSelection) return;
            var row = EditorTree.SelectedItem as EditorTreeRow;
            if (row == null || row.IsHeader || row.Tag == null) return;
            ChangeSelection(row.Tag, false);
        }

        private void EditorTree_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            var row = EditorTree.SelectedItem as EditorTreeRow;
            if (row == null || row.Tag == null) return;
            FocusSelection();
            e.Handled = true;
        }

        private void TreeExpander_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            var button = sender as Button;
            var row = button == null ? null : button.Tag as EditorTreeRow;
            if (row == null || !row.HasChildren || string.IsNullOrEmpty(row.Key)) return;
            if (!_collapsedTreeKeys.Remove(row.Key)) _collapsedTreeKeys.Add(row.Key);
            BuildTree();
        }

        private void TreeVisibility_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            var button = sender as Button;
            var row = button == null ? null : button.Tag as EditorTreeRow;
            var instance = row == null ? null : row.Tag as SceneInstance;
            if (instance == null) return;
            ExecuteCommand(new SetVisible(instance.Id, !instance.Visible),
                instance.Visible ? EditorText.T("editor.toast.instanceHidden") : EditorText.T("editor.toast.instanceShown"));
        }

        private void TreeSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            UpdateSearchPlaceholder();
            if (!_loaded) return;
            BuildTree();
        }

        private void UpdateSearchPlaceholder()
        {
            if (TreeSearchPlaceholder == null || TreeSearch == null) return;
            TreeSearchPlaceholder.Visibility = string.IsNullOrEmpty(TreeSearch.Text)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        private void TreeAddButton_Click(object sender, RoutedEventArgs e)
        {
            if (TreeAddButton == null) return;
            OpenMenu(TreeAddButton, TreeAddButton.ContextMenu);
            e.Handled = true;
        }

        // =====================================================================
        //  assets / console / validation
        // =====================================================================

        private void BuildAssetTiles()
        {
            _assetTiles = new List<EditorAssetTile>();
            if (_project == null) return;
            foreach (string relative in _project.Assets)
            {
                if (string.IsNullOrEmpty(relative)) continue;
                string name = Path.GetFileName(relative);
                string extension = Path.GetExtension(relative).TrimStart('.').ToLowerInvariant();
                string kind = extension.Length == 0 ? "FILE" : extension.ToUpperInvariant();
                _assetTiles.Add(new EditorAssetTile
                {
                    Name = string.IsNullOrEmpty(name) ? relative : name,
                    RelativePath = relative,
                    Kind = kind,
                    IsModel = EditorProject.IsSupportedModel(relative),
                    Accent = AssetAccent(extension)
                });
            }
            RefreshAssetGrid();
        }

        private void RefreshAssetGrid()
        {
            if (AssetGrid == null) return;
            string query = AssetSearch == null ? string.Empty : (AssetSearch.Text ?? string.Empty).Trim();
            IEnumerable<EditorAssetTile> view = _assetTiles;
            if (query.Length > 0)
            {
                view = view.Where(tile =>
                    (!string.IsNullOrEmpty(tile.Name) && tile.Name.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0) ||
                    (!string.IsNullOrEmpty(tile.RelativePath) && tile.RelativePath.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0) ||
                    (!string.IsNullOrEmpty(tile.Kind) && tile.Kind.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0));
            }
            AssetGrid.ItemsSource = view.ToList();
            UpdateBottomSummary();
        }

        private void AssetSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            UpdateAssetSearchPlaceholder();
            if (!_loaded) return;
            RefreshAssetGrid();
        }

        private void UpdateAssetSearchPlaceholder()
        {
            if (AssetSearchPlaceholder == null || AssetSearch == null) return;
            AssetSearchPlaceholder.Visibility = string.IsNullOrEmpty(AssetSearch.Text)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        private void AssetTile_MouseDown(object sender, MouseButtonEventArgs e)
        {
            var element = sender as FrameworkElement;
            var tile = element == null ? null : element.DataContext as EditorAssetTile;
            if (tile == null) return;

            if (e.ClickCount >= 2)
            {
                OpenAsset(tile);
                e.Handled = true;
            }
            else if (BottomSummary != null)
            {
                BottomSummary.Text = tile.RelativePath;
            }
        }

        private void OpenAsset(EditorAssetTile tile)
        {
            if (tile == null || _project == null || string.IsNullOrEmpty(tile.RelativePath)) return;
            string full = Path.Combine(_project.Directory, tile.RelativePath.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(full)) return;
            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + full + "\"")
                {
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                ShowToast(EditorText.F("editor.toast.locateAssetFailed", ("message", ex.Message)));
            }
        }

        private void AssetTile_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            var element = sender as FrameworkElement;
            _contextTile = element == null ? null : element.DataContext as EditorAssetTile;
            var menu = element == null ? null : element.ContextMenu;
            if (menu != null && menu.Items.Count > 0)
            {
                var addItem = menu.Items[0] as MenuItem;
                if (addItem != null)
                    addItem.IsEnabled = _contextTile != null && EditorProject.IsSupportedModel(_contextTile.RelativePath);
            }
        }

        private void AssetAddToScene_Click(object sender, RoutedEventArgs e)
        {
            AddInstanceFromAsset(_contextTile);
        }

        private void AssetShowInExplorer_Click(object sender, RoutedEventArgs e)
        {
            OpenAsset(_contextTile);
        }

        private void AddInstanceFromAsset(EditorAssetTile tile)
        {
            if (_document == null || tile == null || !EditorProject.IsSupportedModel(tile.RelativePath)) return;

            string id = EditorProject.UniqueInstanceId(_document.Scene, tile.RelativePath);
            var target = Viewport.CameraTarget;
            var instance = new SceneInstance
            {
                Id = id,
                Asset = tile.RelativePath,
                Pos = new[] { (float)target.X, 0f, (float)target.Z },
                RotEulerDeg = new[] { 0f, 0f, 0f },
                Scale = new[] { 1f, 1f, 1f },
                Visible = true
            };

            if (!ExecuteCommand(new AddInstance(instance), EditorText.F("editor.toast.instanceAdded", ("id", id)))) return;
            var added = FindInstance(id);
            if (added != null) ChangeSelection(added, true);
        }

        private void ImportAsset_Click(object sender, RoutedEventArgs e)
        {
            if (_project == null) return;
            var dialog = new OpenFileDialog
            {
                Title = EditorText.T("editor.import.title"),
                Filter = EditorText.T("editor.import.filter"),
                Multiselect = true,
                InitialDirectory = _project.Directory
            };
            if (dialog.ShowDialog(this) != true) return;
            ImportFiles(dialog.FileNames);
        }

        private void ProjectPanel_DragOver(object sender, DragEventArgs e)
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        private void ProjectPanel_Drop(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            var files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files != null) ImportFiles(files);
            e.Handled = true;
        }

        private void ImportFiles(IEnumerable<string> paths)
        {
            if (_project == null || paths == null) return;
            _importQueue.Clear();
            _importQueue.AddRange(paths);
            _importedCount = 0;
            _importSkippedCount = 0;
            _importFailedCount = 0;
            ProcessNextImport();
        }

        private void ProcessNextImport()
        {
            if (_project == null) return;
            while (_importQueue.Count > 0)
            {
                string source = _importQueue[0];
                _importQueue.RemoveAt(0);
                if (string.IsNullOrEmpty(source)) continue;

                string name = Path.GetFileName(source);
                if (System.IO.Directory.Exists(source) || !EditorProject.IsImportableAsset(source))
                {
                    _importFailedCount++;
                    AppendConsole("warning", EditorText.F("editor.assets.unsupported", ("name", name)));
                    continue;
                }

                string fullSource = Path.GetFullPath(source);
                string target = _project.ImportTargetPath(name);
                if (string.Equals(fullSource, target, StringComparison.OrdinalIgnoreCase))
                {
                    _importSkippedCount++;
                    continue;
                }

                if (File.Exists(target))
                {
                    _conflictSource = source;
                    _conflictName = name;
                    ImportConflictText.Text = EditorText.F("editor.importConflict.body", ("name", name));
                    ImportConflictOverlay.Visibility = Visibility.Visible;
                    return;
                }

                CopyImport(source, name, false);
            }
            FinishImports();
        }

        private void CopyImport(string source, string name, bool overwrite)
        {
            try
            {
                _project.ImportAsset(source, name, overwrite);
                _importedCount++;
                if (EditorProject.IsVrm(name)) ReportVrmLicense(name);
            }
            catch (Exception ex)
            {
                _importFailedCount++;
                ShellLog.Error("Asset import failed", ex);
                AppendConsole("error", EditorText.F("editor.assets.importFailed",
                    ("name", name), ("message", ex.Message)));
            }
        }

        /// <summary>Shows the VRM license recorded at import and the ADR-0005 avatar-permission caveat.</summary>
        private void ReportVrmLicense(string name)
        {
            ModelLicense license = _project.FindModelLicense("assets/" + name);
            AppendConsole("info", EditorText.F("editor.assets.vrmImported",
                ("name", name), ("redistribution", RedistributionLabel(license)),
                ("credit", CreditLabel(license))));
            if (license != null && !string.IsNullOrEmpty(license.AvatarPermission))
                AppendConsole("info", EditorText.T("editor.assets.vrmAvatarPermission"));
        }

        /// <summary>Restates every model's redistribution and credit terms before an export.</summary>
        private void ReportVrmLicensesForExport()
        {
            if (_project.Manifest == null || _project.Manifest.Models == null) return;
            bool any = false;
            foreach (var model in _project.Manifest.Models)
            {
                if (model == null || !EditorProject.IsVrm(model.Path)) continue;
                any = true;
                AppendConsole("info", EditorText.F("editor.assets.vrmExportNotice",
                    ("name", Path.GetFileName(model.Path)), ("redistribution", RedistributionLabel(model)),
                    ("credit", CreditLabel(model))));
            }
            if (any) AppendConsole("info", EditorText.T("editor.assets.vrmAvatarPermission"));
        }

        private static string RedistributionLabel(ModelLicense license)
        {
            return license != null && license.AllowRedistribution == true
                ? EditorText.T("editor.assets.vrmRedistributionAllowed")
                : EditorText.T("editor.assets.vrmRedistributionForbidden");
        }

        private static string CreditLabel(ModelLicense license)
        {
            return license != null &&
                   string.Equals(license.CreditNotation, "required", StringComparison.OrdinalIgnoreCase)
                ? EditorText.T("editor.assets.vrmCreditRequired")
                : EditorText.T("editor.assets.vrmCreditOptional");
        }

        private void FinishImports()
        {
            if (_project == null) return;
            if (_importedCount > 0)
            {
                _project.ReloadAssets();
                BuildAssetTiles();
                _clipsScanned = false;
                RefreshDocumentAssets();
                if (_bottomTab == "audio") RefreshAudioPanel();
                string text = EditorText.Count("editor.assets.imported", _importedCount, ("count", _importedCount));
                AppendConsole("info", text);
                ShowToast(text);
            }
            if (_importSkippedCount > 0)
                AppendConsole("info", EditorText.Count("editor.assets.importSkipped", _importSkippedCount,
                    ("count", _importSkippedCount)));
            if (_importFailedCount > 0)
                AppendConsole("warning", EditorText.Count("editor.assets.importFailedSummary", _importFailedCount,
                    ("count", _importFailedCount)));
        }

        private void ImportConflictSkip_Click(object sender, RoutedEventArgs e)
        {
            ResolveImportConflict(false, false);
        }

        private void ImportConflictKeepBoth_Click(object sender, RoutedEventArgs e)
        {
            ResolveImportConflict(false, true);
        }

        private void ImportConflictReplace_Click(object sender, RoutedEventArgs e)
        {
            ResolveImportConflict(true, false);
        }

        private void ImportConflictCancel_Click(object sender, RoutedEventArgs e)
        {
            _importQueue.Clear();
            _conflictSource = null;
            _conflictName = null;
            ImportConflictOverlay.Visibility = Visibility.Collapsed;
            FinishImports();
        }

        private void ResolveImportConflict(bool replace, bool keepBoth)
        {
            ImportConflictOverlay.Visibility = Visibility.Collapsed;
            string source = _conflictSource;
            string name = _conflictName;
            _conflictSource = null;
            _conflictName = null;
            if (source != null)
            {
                if (replace) CopyImport(source, name, true);
                else if (keepBoth) CopyImport(source, _project.UniqueAssetFileName(name), false);
                else _importSkippedCount++;
            }
            ProcessNextImport();
        }

        private void ConsoleFilter_Checked(object sender, RoutedEventArgs e)
        {
            var radio = sender as RadioButton;
            if (radio == null || radio.Tag == null || ConsoleList == null) return;
            _consoleFilter = radio.Tag as string ?? "all";
            RefreshConsole();
        }

        private void ConsoleClear_Click(object sender, RoutedEventArgs e)
        {
            _consoleEntries.Clear();
            RefreshConsole();
        }

        private void AppendConsole(string level, string message)
        {
            if (string.IsNullOrEmpty(message)) return;
            string normalized = level == "error" || level == "warning" ? level : "info";
            Brush foreground = normalized == "error" ? ResourceBrush("DangerBrush")
                : normalized == "warning" ? ResourceBrush("WarningBrush")
                : ResourceBrush("ConsoleInfoBrush");
            _consoleEntries.Add(new EditorConsoleEntry
            {
                Time = DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
                Level = normalized,
                Glyph = normalized == "error" ? "✕" : normalized == "warning" ? "!" : "·",
                Message = message,
                Foreground = foreground
            });
            if (_consoleEntries.Count > 400) _consoleEntries.RemoveRange(0, _consoleEntries.Count - 400);
            RefreshConsole();
        }

        private void RefreshConsole()
        {
            if (ConsoleList == null) return;
            IEnumerable<EditorConsoleEntry> view = _consoleEntries;
            if (!string.Equals(_consoleFilter, "all", StringComparison.Ordinal))
                view = view.Where(entry => string.Equals(entry.Level, _consoleFilter, StringComparison.Ordinal));
            var list = view.ToList();
            ConsoleList.ItemsSource = list;
            UpdateBottomSummary();
            if (string.Equals(_bottomTab, "console", StringComparison.Ordinal) && list.Count > 0)
                ConsoleList.ScrollIntoView(list[list.Count - 1]);
        }

        private void RefreshValidation()
        {
            if (ValidationList == null) return;
            var rows = new List<EditorValidationRow>();
            int errors = 0;
            int warnings = 0;

            if (_document != null)
            {
                ProjectValidation validation = _document.Validate();
                Brush errorBrush = ResourceBrush("DangerBrush");
                Brush warningBrush = ResourceBrush("WarningBrush");

                foreach (var problem in validation.RoomProblems ?? new List<string>())
                {
                    errors++;
                    rows.Add(new EditorValidationRow { Glyph = "✕", Text = problem, Foreground = errorBrush });
                }
                foreach (var issue in validation.SceneIssues ?? new List<SceneIssue>())
                {
                    if (issue == null) continue;
                    bool error = issue.Severity == SceneIssueSeverity.Error;
                    if (error) errors++; else warnings++;
                    rows.Add(new EditorValidationRow
                    {
                        Glyph = error ? "✕" : "!",
                        Text = issue.Message + (string.IsNullOrEmpty(issue.Path) ? string.Empty : "  [" + issue.Path + "]"),
                        Foreground = error ? errorBrush : warningBrush,
                        Tag = issue
                    });
                }

                // Editor-only warning (performance-layer.md §8.2): never blocks export.
                foreach (string warning in UnboundPerformanceWarnings())
                {
                    warnings++;
                    rows.Add(new EditorValidationRow
                    {
                        Glyph = "!",
                        Text = warning,
                        Foreground = warningBrush
                    });
                }
            }

            if (rows.Count == 0)
            {
                rows.Add(new EditorValidationRow
                {
                    Glyph = "✓",
                    Text = EditorText.T("editor.validation.noProblems"),
                    Foreground = ResourceBrush("SuccessBrush")
                });
            }

            _validationErrors = errors;
            _validationWarnings = warnings;
            ValidationList.ItemsSource = rows;
            if (ValidationTab != null)
                ValidationTab.Content = errors + warnings > 0
                    ? EditorText.F("editor.validation.tabCount", ("count", errors + warnings))
                    : EditorText.T("editor.bottom.validation");
            UpdateBottomSummary();
        }

        /// <summary>
        /// Editor-only warnings (performance-layer.md §8.2): object verbs with no performance bound.
        /// They never block export; the validation panel shows them and export logs them once more.
        /// </summary>
        private List<string> UnboundPerformanceWarnings()
        {
            var warnings = new List<string>();
            if (_document == null) return warnings;
            var selector = new PerformanceSelector(_document.Room);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var obj in _document.Room.Objects ?? new List<ObjectDef>())
            {
                if (obj == null || string.IsNullOrEmpty(obj.Id)) continue;
                foreach (var affordance in obj.Affordances ?? new List<AffordanceDef>())
                {
                    if (affordance == null || string.IsNullOrEmpty(affordance.Verb)) continue;
                    if (AffordanceHasPerformance(selector, obj.Id, affordance)) continue;
                    string anchor = string.IsNullOrEmpty(affordance.Anchor)
                        ? EditorText.T("editor.info.defaultAnchor")
                        : affordance.Anchor;
                    if (!seen.Add(obj.Id + "\n" + affordance.Verb + "\n" + anchor)) continue;
                    warnings.Add(EditorText.F("editor.validation.unboundPerformance",
                        ("object", obj.Id), ("verb", affordance.Verb), ("anchor", anchor)));
                }
            }
            return warnings;
        }

        // =====================================================================
        //  cue timeline (performance-layer.md 8.4)
        // =====================================================================

        private void RefreshCueTimeline()
        {
            if (CueTimelineList == null) return;
            StopCuePlayback(false);

            _cueTimelineEntries = _document == null
                ? new List<CueTimelineEntry>()
                : new List<CueTimelineEntry>(CueTimeline.Build(_document.Room));

            var rows = new List<EditorCueTimelineRow>();
            int number = 0;
            foreach (var entry in _cueTimelineEntries)
            {
                if (entry == null || entry.Cue == null) continue;
                number++;

                string note;
                Brush noteBrush;
                if (!entry.TriggerValid)
                {
                    note = EditorText.T("editor.cue.note.invalidTrigger");
                    noteBrush = ResourceBrush("WarningBrush");
                }
                else if (entry.Camera == null)
                {
                    note = EditorText.T("editor.cue.note.missingCamera");
                    noteBrush = ResourceBrush("DangerBrush");
                }
                else if (entry.TravelGated)
                {
                    note = EditorText.T("editor.cue.note.travelGated");
                    noteBrush = ResourceBrush("WarningBrush");
                }
                else if (entry.OverriddenBy != null)
                {
                    note = EditorText.F("editor.cue.note.overriddenBy", ("id", entry.OverriddenBy.Id));
                    noteBrush = ResourceBrush("FaintBrush");
                }
                else
                {
                    note = string.Empty;
                    noteBrush = ResourceBrush("FaintBrush");
                }

                string cameraPart = entry.Camera == null
                    ? EditorText.T("editor.cue.noCamera")
                    : CameraLabel(entry.Camera);
                string rolePart = entry.Camera == null
                    ? "—"
                    : CameraRoleLabel(string.IsNullOrEmpty(entry.Camera.Role) ? CameraRoles.Wide : entry.Camera.Role);
                string dwell = entry.Camera == null
                    ? "—"
                    : EditorText.F("editor.cue.dwellSummary",
                        ("min", FormatNumber(entry.MinDwellS)),
                        ("max", double.IsPositiveInfinity(entry.MaxDwellS)
                            ? "∞"
                            : FormatNumber(entry.MaxDwellS) + "s"));

                var row = new EditorCueTimelineRow
                {
                    Number = number,
                    Cue = entry.Cue,
                    Camera = entry.Camera,
                    Playable = entry.Playable,
                    Trigger = CueTriggerSummary(entry.Cue),
                    Shot = cameraPart + " · " + rolePart
                        + " · " + EditorText.F("editor.cue.priorityShort", ("priority", entry.Cue.Priority ?? 0))
                        + " · " + dwell,
                    Note = note,
                    NoteBrush = noteBrush
                };
                ApplyCueTimelineRowStyle(row, false);
                rows.Add(row);
            }

            if (rows.Count == 0)
            {
                var empty = new EditorCueTimelineRow
                {
                    Trigger = EditorText.T("editor.cue.noCues"),
                    Shot = string.Empty,
                    Note = string.Empty,
                    NoteBrush = ResourceBrush("FaintBrush")
                };
                ApplyCueTimelineRowStyle(empty, false);
                rows.Add(empty);
            }

            _cueTimelineRows = rows;
            CueTimelineList.ItemsSource = rows;
            UpdateBottomSummary();
        }

        private void ApplyCueTimelineRowStyle(EditorCueTimelineRow row, bool current)
        {
            if (row == null) return;
            if (current)
            {
                row.Glyph = "▶";
                row.Foreground = ResourceBrush("AccentBrush");
            }
            else if (row.Cue == null)
            {
                row.Glyph = "·";
                row.Foreground = ResourceBrush("FaintBrush");
            }
            else if (row.Playable)
            {
                row.Glyph = "▸";
                row.Foreground = ResourceBrush("MutedBrush");
            }
            else
            {
                row.Glyph = "✕";
                row.Foreground = ResourceBrush("FaintBrush");
            }
        }

        private static string CueTriggerSummary(CueDef cue)
        {
            if (cue == null) return "—";
            string on = CueEventLabel(cue.On);
            if (string.Equals(cue.On, CueEvents.SegmentStarted, StringComparison.Ordinal)
                || string.Equals(cue.On, CueEvents.SegmentFinished, StringComparison.Ordinal))
                return string.IsNullOrEmpty(cue.Segment) ? on : on + " · " + cue.Segment;
            if (string.Equals(cue.On, CueEvents.GazeChanged, StringComparison.Ordinal))
                return string.IsNullOrEmpty(cue.Gaze) ? on : on + " · " + cue.Gaze;
            if (string.Equals(cue.On, CueEvents.StateChanged, StringComparison.Ordinal))
                return string.IsNullOrEmpty(cue.State) ? on : on + " · " + cue.State;
            return string.IsNullOrEmpty(cue.On) ? "—" : cue.On;
        }

        private void CuePlay_Click(object sender, RoutedEventArgs e)
        {
            var queue = _cueTimelineEntries == null
                ? new List<CueTimelineEntry>()
                : _cueTimelineEntries.Where(entry => entry != null && entry.Playable).ToList();
            if (queue.Count == 0)
            {
                ShowToast(EditorText.T("editor.toast.noPlayableCues"));
                return;
            }

            if (_cuePlayTimer == null)
            {
                _cuePlayTimer = new DispatcherTimer();
                _cuePlayTimer.Tick += CuePlayTimer_Tick;
            }

            _cuePlayQueue = queue;
            _cuePlayIndex = -1;
            AdvanceCuePlayback();
        }

        private void AdvanceCuePlayback()
        {
            if (_cuePlayQueue == null || _cuePlayTimer == null) return;

            _cuePlayIndex++;
            if (_cuePlayIndex >= _cuePlayQueue.Count)
            {
                StopCuePlayback(true);
                return;
            }

            var entry = _cuePlayQueue[_cuePlayIndex];
            if (entry.Camera != null) Viewport.PreviewCamera(entry.Camera);
            HighlightCueRow(entry.Cue);

            // The director keeps a shot for at least its minimum dwell (or until hold_s ends it, when that
            // is shorter). The preview caps a single beat so a long authored floor does not stall the run.
            double seconds = Math.Min(entry.MinDwellS, entry.MaxDwellS);
            if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds <= 0) seconds = 1.0;
            seconds = Math.Min(seconds, 5.0);

            _cuePlayTimer.Interval = TimeSpan.FromSeconds(seconds);
            _cuePlayTimer.Start();
        }

        private void CuePlayTimer_Tick(object sender, EventArgs e)
        {
            if (_cuePlayTimer != null) _cuePlayTimer.Stop();
            AdvanceCuePlayback();
        }

        private void HighlightCueRow(CueDef cue)
        {
            foreach (var row in _cueTimelineRows)
                ApplyCueTimelineRowStyle(row, row.Cue != null && ReferenceEquals(row.Cue, cue));
            if (CueTimelineList != null && _cueTimelineRows.Count > 0) CueTimelineList.Items.Refresh();
        }

        private void StopCuePlayback(bool clearPreview)
        {
            if (_cuePlayTimer != null) _cuePlayTimer.Stop();
            bool wasActive = _cuePlayQueue != null;
            _cuePlayQueue = null;
            _cuePlayIndex = 0;

            if (wasActive || clearPreview)
            {
                foreach (var row in _cueTimelineRows) ApplyCueTimelineRowStyle(row, false);
                if (CueTimelineList != null && _cueTimelineRows.Count > 0) CueTimelineList.Items.Refresh();
            }
            if (wasActive && clearPreview && Viewport != null) Viewport.PreviewCamera(null);
        }

        private void CueStop_Click(object sender, RoutedEventArgs e)
        {
            StopCuePlayback(true);
        }

        private void CueTimeline_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_cuePlayQueue != null || _cueTimelineEntries == null) return;
            var row = CueTimelineList == null ? null : CueTimelineList.SelectedItem as EditorCueTimelineRow;
            if (row == null || row.Cue == null) return;

            if (row.Camera != null) Viewport.PreviewCamera(row.Camera);
            if (!ReferenceEquals(row.Cue, _selection)) ChangeSelection(row.Cue, true);
        }

        // =====================================================================
        //  performance tracks (performance-layer.md 8.3)
        // =====================================================================

        private const double TrackLabelWidth = 152;
        private const double TrackMinGap = 0.01;

        /// <summary>
        /// Rebuilds the performance track tab for the selected performance: a body lane, one lane per
        /// declared prop with draggable start/end handles, and one marker per micro-action. The phase bands
        /// use the same boundaries as <see cref="PerformanceSelector.PhaseAt"/>.
        /// </summary>
        private void RefreshPerformanceTracks()
        {
            if (TrackHost == null) return;
            TrackHost.Children.Clear();
            _trackRows.Clear();

            var performance = _document == null ? null : _selection as PerformanceDef;
            if (performance == null)
            {
                if (TrackTitle != null) TrackTitle.Text = string.Empty;
                TrackHost.Children.Add(new TextBlock
                {
                    Text = EditorText.T("editor.track.noSelection"),
                    FontSize = 10,
                    Foreground = ResourceBrush("FaintBrush"),
                    Margin = new Thickness(2, 8, 0, 0),
                    TextWrapping = TextWrapping.Wrap
                });
                UpdateBottomSummary();
                return;
            }

            if (TrackTitle != null)
                TrackTitle.Text = performance.Id + "  ·  " + PerformanceMatchSummary(performance);

            var timeline = PerformanceTimeline.Build(performance);
            TrackHost.Children.Add(CreateTrackPhaseHeader());

            TrackHost.Children.Add(CreateTrackGroupLabel(EditorText.T("editor.track.body"), 0, false));
            TrackHost.Children.Add(CreateBodyTrackRow(timeline));

            TrackHost.Children.Add(CreateTrackGroupLabel(EditorText.T("editor.track.props"),
                timeline.Props.Count, true));
            if (timeline.Props.Count == 0)
                TrackHost.Children.Add(CreateTrackEmptyRow(EditorText.T("editor.track.noProps")));
            foreach (var prop in timeline.Props)
                TrackHost.Children.Add(CreatePropTrackRow(prop));

            TrackHost.Children.Add(CreateTrackGroupLabel(EditorText.T("editor.track.micro"),
                timeline.Micro.Count, true));
            if (timeline.Micro.Count == 0)
                TrackHost.Children.Add(CreateTrackEmptyRow(EditorText.T("editor.track.noMicro")));
            foreach (var micro in timeline.Micro)
                TrackHost.Children.Add(CreateMicroTrackRow(micro));

            UpdateBottomSummary();
        }

        private FrameworkElement CreateTrackPhaseHeader()
        {
            var grid = CreateTrackGrid(17);
            grid.Margin = new Thickness(0, 1, 0, 2);

            var bands = new Grid();
            AddPhaseColumns(bands);
            int[] starts = { 0, 34, 67 };
            int[] ends = { 34, 67, 100 };
            for (int i = 0; i < MicroActionPhases.All.Length; i++)
            {
                var cell = new Border
                {
                    BorderBrush = ResourceBrush("EditorBorderSoftBrush"),
                    BorderThickness = new Thickness(i == 0 ? 0 : 1, 0, 0, 0),
                    Padding = new Thickness(5, 0, 5, 0)
                };
                cell.Child = new TextBlock
                {
                    Text = EditorText.F("editor.track.phaseRange",
                        ("phase", MicroPhaseLabel(MicroActionPhases.All[i])),
                        ("start", starts[i]), ("end", ends[i])),
                    FontSize = 8.5,
                    Foreground = ResourceBrush("FaintBrush"),
                    HorizontalAlignment = i == 0
                        ? HorizontalAlignment.Left
                        : (i == MicroActionPhases.All.Length - 1
                            ? HorizontalAlignment.Right
                            : HorizontalAlignment.Center),
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(cell, i);
                bands.Children.Add(cell);
            }

            Grid.SetColumn(bands, 1);
            grid.Children.Add(bands);
            return grid;
        }

        private FrameworkElement CreateTrackGroupLabel(string title, int count, bool showCount)
        {
            var grid = CreateTrackGrid(17);
            grid.Margin = new Thickness(0, 6, 0, 1);
            grid.Children.Add(new TextBlock
            {
                Text = showCount ? title + "  " + count.ToString(CultureInfo.InvariantCulture) : title,
                FontSize = 8.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = ResourceBrush("FaintBrush"),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            return grid;
        }

        private FrameworkElement CreateTrackEmptyRow(string text)
        {
            var grid = CreateTrackGrid(19);
            grid.Margin = new Thickness(0, 0, 0, 2);
            var label = new TextBlock
            {
                Text = text,
                FontSize = 9.5,
                Foreground = ResourceBrush("FaintBrush"),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(label, 1);
            grid.Children.Add(label);
            return grid;
        }

        private FrameworkElement CreateBodyTrackRow(PerformanceTimeline timeline)
        {
            var grid = CreateTrackGrid(24);
            grid.Margin = new Thickness(0, 0, 0, 2);
            grid.Children.Add(CreateTrackLabel(EditorText.T("editor.track.body")));

            Canvas canvas;
            var area = CreateTrackArea(22, out canvas);
            bool hasClip = !string.IsNullOrEmpty(timeline.BodyClip);
            string text = hasClip
                ? timeline.BodyClip + (timeline.BodyLoop ? "  ·  " + EditorText.T("editor.track.loop") : string.Empty)
                : EditorText.T("editor.track.bodyEmpty");

            var bar = new Border
            {
                Height = 18,
                Background = hasClip ? TrackTint(26) : Brushes.Transparent,
                BorderBrush = hasClip ? TrackTint(130) : ResourceBrush("DangerBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(7, 0, 7, 0),
                ToolTip = text,
                Child = new TextBlock
                {
                    Text = text,
                    FontSize = 9.5,
                    Foreground = hasClip ? ResourceBrush("TextBrush") : ResourceBrush("DangerBrush"),
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                }
            };
            Canvas.SetTop(bar, 2);
            canvas.Children.Add(bar);
            canvas.SizeChanged += (s, e) =>
            {
                Canvas.SetLeft(bar, 0);
                bar.Width = Math.Max(0, canvas.ActualWidth);
            };

            Grid.SetColumn(area, 1);
            grid.Children.Add(area);
            return grid;
        }

        private FrameworkElement CreatePropTrackRow(PerformancePropTrack prop)
        {
            var grid = CreateTrackGrid(22);
            grid.Margin = new Thickness(0, 0, 0, 2);

            string objectId = string.IsNullOrEmpty(prop.Object) ? "—" : prop.Object;
            string clip = string.IsNullOrEmpty(prop.Clip) ? "—" : prop.Clip;
            grid.Children.Add(CreateTrackLabel(objectId + " · " + clip));

            Canvas canvas;
            var area = CreateTrackArea(22, out canvas);
            var row = new TrackRowVisual
            {
                Canvas = canvas,
                Index = prop.Index,
                Start = prop.Start,
                End = prop.End,
                OriginalStart = prop.Start,
                OriginalEnd = prop.End
            };

            row.Range = new TextBlock
            {
                FontSize = 9,
                Foreground = ResourceBrush("TextBrush"),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            row.Bar = new Border
            {
                Height = 16,
                Background = TrackTint(28),
                BorderBrush = TrackTint(140),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(7, 0, 7, 0),
                Child = row.Range
            };
            Canvas.SetTop(row.Bar, 3);
            canvas.Children.Add(row.Bar);

            row.LeftHandle = CreateTrackHandle();
            row.RightHandle = CreateTrackHandle();
            Canvas.SetTop(row.LeftHandle, 1);
            Canvas.SetTop(row.RightHandle, 1);
            canvas.Children.Add(row.LeftHandle);
            canvas.Children.Add(row.RightHandle);

            var left = row.LeftHandle;
            var right = row.RightHandle;
            left.MouseLeftButtonDown += (s, e) => BeginTrackDrag(row, left, true, e);
            left.MouseMove += (s, e) => MoveTrackDrag(row, left, e);
            left.MouseLeftButtonUp += (s, e) => EndTrackDrag(row, left, true, e);
            left.LostMouseCapture += (s, e) => EndTrackDrag(row, left, false, null);
            right.MouseLeftButtonDown += (s, e) => BeginTrackDrag(row, right, false, e);
            right.MouseMove += (s, e) => MoveTrackDrag(row, right, e);
            right.MouseLeftButtonUp += (s, e) => EndTrackDrag(row, right, true, e);
            right.LostMouseCapture += (s, e) => EndTrackDrag(row, right, false, null);

            canvas.SizeChanged += (s, e) => LayoutPropTrack(row);
            _trackRows.Add(row);
            LayoutPropTrack(row);

            Grid.SetColumn(area, 1);
            grid.Children.Add(area);
            return grid;
        }

        private FrameworkElement CreateMicroTrackRow(PerformanceMicroTrack micro)
        {
            var grid = CreateTrackGrid(20);
            grid.Margin = new Thickness(0, 0, 0, 2);

            string phase = micro.KnownPhase
                ? MicroPhaseLabel(micro.Phase)
                : EditorText.T("editor.track.unknownPhase");
            string clip = string.IsNullOrEmpty(micro.Clip) ? "—" : micro.Clip;
            grid.Children.Add(CreateTrackLabel(phase + " · " + clip));

            Canvas canvas;
            var area = CreateTrackArea(20, out canvas);
            Brush color = MicroPhaseBrush(micro.Phase, micro.KnownPhase);
            var chip = new Border
            {
                Height = 18,
                Background = TintOf(color, 38),
                BorderBrush = TintOf(color, 170),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(7, 0, 7, 0),
                ToolTip = phase + " · " + clip,
                Child = new TextBlock
                {
                    Text = clip,
                    FontSize = 9,
                    Foreground = color,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                }
            };
            chip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double chipWidth = Math.Ceiling(chip.DesiredSize.Width);
            chip.Width = chipWidth;
            Canvas.SetTop(chip, 1);
            canvas.Children.Add(chip);
            canvas.SizeChanged += (s, e) =>
            {
                double width = canvas.ActualWidth;
                if (width <= 0) return;
                if (chip.Width > width) chip.Width = width;
                double left = micro.Center * width - chip.Width / 2;
                left = Math.Max(0, Math.Min(width - chip.Width, left));
                Canvas.SetLeft(chip, left);
            };

            Grid.SetColumn(area, 1);
            grid.Children.Add(area);
            return grid;
        }

        private Border CreateTrackHandle()
        {
            return new Border
            {
                Width = 7,
                Height = 20,
                Background = ResourceBrush("AccentBrush"),
                BorderBrush = ResourceBrush("EditorPanelBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(2),
                Cursor = Cursors.SizeWE,
                ToolTip = EditorText.T("editor.track.dragHandle")
            };
        }

        private void BeginTrackDrag(TrackRowVisual row, Border handle, bool leftEdge, MouseButtonEventArgs e)
        {
            if (row == null || row.Dragging || e.ChangedButton != MouseButton.Left) return;
            row.Dragging = true;
            row.LeftEdge = leftEdge;
            row.OriginalStart = row.Start;
            row.OriginalEnd = row.End;
            handle.CaptureMouse();
            e.Handled = true;
        }

        private void MoveTrackDrag(TrackRowVisual row, Border handle, MouseEventArgs e)
        {
            if (row == null || !row.Dragging || !handle.IsMouseCaptured) return;
            double width = row.Canvas.ActualWidth;
            if (width <= 0) return;

            double value = SnapTrackProgress(e.GetPosition(row.Canvas).X / width);
            if (row.LeftEdge)
                row.Start = Math.Min(value, Math.Max(0, row.End - TrackMinGap));
            else
                row.End = Math.Max(value, Math.Min(1, row.Start + TrackMinGap));

            LayoutPropTrack(row);
            e.Handled = true;
        }

        private void EndTrackDrag(TrackRowVisual row, Border handle, bool commit, MouseButtonEventArgs e)
        {
            if (row == null || !row.Dragging) return;
            row.Dragging = false;
            if (handle != null && handle.IsMouseCaptured) handle.ReleaseMouseCapture();
            if (e != null) e.Handled = true;
            if (commit) CommitTrackRange(row);
        }

        private void LayoutPropTrack(TrackRowVisual row)
        {
            if (row == null || row.Canvas == null || row.Bar == null) return;
            double width = row.Canvas.ActualWidth;
            if (width <= 0) return;

            double start = ClampProgress(row.Start);
            double end = ClampProgress(row.End);
            if (end < start) end = start;
            if (end - start < TrackMinGap) end = Math.Min(1, start + TrackMinGap);

            double left = start * width;
            double barWidth = Math.Min(Math.Max(2, (end - start) * width), Math.Max(0, width - left));
            Canvas.SetLeft(row.Bar, left);
            row.Bar.Width = barWidth;

            double handleLeft = Math.Max(0, Math.Min(width - 7, left - 3.5));
            double handleRight = Math.Max(0, Math.Min(width - 7, left + barWidth - 3.5));
            Canvas.SetLeft(row.LeftHandle, handleLeft);
            Canvas.SetLeft(row.RightHandle, handleRight);

            row.Range.Text = FormatTrackProgress(row.Start) + " – " + FormatTrackProgress(row.End);
            row.Bar.ToolTip = row.Range.Text;
        }

        /// <summary>Commits one dragged range as a single undoable SetPerformance; unchanged drags are no-ops.</summary>
        private void CommitTrackRange(TrackRowVisual row)
        {
            var performance = _selection as PerformanceDef;
            if (performance == null || _document == null) return;
            if (performance.Props == null || row.Index < 0 || row.Index >= performance.Props.Count) return;
            if (Math.Abs(row.Start - row.OriginalStart) < 0.0005
                && Math.Abs(row.End - row.OriginalEnd) < 0.0005) return;

            var props = new List<PropClipDef>();
            for (int i = 0; i < performance.Props.Count; i++)
            {
                var source = performance.Props[i];
                if (source == null)
                {
                    props.Add(null);
                    continue;
                }
                props.Add(new PropClipDef
                {
                    Object = source.Object,
                    Clip = source.Clip,
                    Start = i == row.Index ? row.Start : source.Start,
                    End = i == row.Index ? row.End : source.End
                });
            }

            ExecuteCommand(new SetPerformance(new PerformanceDef
            {
                Id = performance.Id,
                Match = performance.Match,
                Body = performance.Body,
                Expression = performance.Expression,
                Props = props,
                Micro = performance.Micro,
                Sounds = performance.Sounds
            }), EditorText.T("editor.toast.propRangeUpdated"));
        }

        private Grid CreateTrackGrid(double height)
        {
            var grid = new Grid { Height = height };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(TrackLabelWidth) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            return grid;
        }

        private TextBlock CreateTrackLabel(string text)
        {
            return new TextBlock
            {
                Text = text,
                FontSize = 9.5,
                Foreground = ResourceBrush("MutedBrush"),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 10, 0),
                ToolTip = text
            };
        }

        private Grid CreateTrackArea(double height, out Canvas canvas)
        {
            var area = new Grid { Height = height, ClipToBounds = true };

            var bands = new Grid();
            AddPhaseColumns(bands);
            for (int i = 0; i < 3; i++)
            {
                var band = new Border { Background = TrackTint(i == 1 ? (byte)14 : (byte)7) };
                Grid.SetColumn(band, i);
                bands.Children.Add(band);
            }
            area.Children.Add(bands);

            canvas = new Canvas { ClipToBounds = true };
            area.Children.Add(canvas);

            // Separators sit above the bars so the phase split stays readable across a full-width lane.
            var overlay = new Grid { IsHitTestVisible = false };
            AddPhaseColumns(overlay);
            for (int i = 1; i < 3; i++)
            {
                var line = new Border
                {
                    Width = 1,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Background = ResourceBrush("EditorBorderSoftBrush")
                };
                Grid.SetColumn(line, i);
                overlay.Children.Add(line);
            }
            area.Children.Add(overlay);
            return area;
        }

        private static void AddPhaseColumns(Grid grid)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(33, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(33, GridUnitType.Star) });
        }

        private Brush TrackTint(byte alpha)
        {
            return TintOf(ResourceBrush("AccentBrush"), alpha);
        }

        private static Brush TintOf(Brush brush, byte alpha)
        {
            var solid = brush as SolidColorBrush;
            return solid == null ? brush : SoftColor(solid.Color, alpha);
        }

        private Brush MicroPhaseBrush(string phase, bool known)
        {
            if (!known) return ResourceBrush("DangerBrush");
            if (string.Equals(phase, MicroActionPhases.Early, StringComparison.Ordinal))
                return ResourceBrush("AccentBrush");
            if (string.Equals(phase, MicroActionPhases.Mid, StringComparison.Ordinal))
                return ResourceBrush("WarningBrush");
            if (string.Equals(phase, MicroActionPhases.Late, StringComparison.Ordinal))
                return ResourceBrush("SuccessBrush");
            return ResourceBrush("FaintBrush");
        }

        private static double ClampProgress(double value)
        {
            if (!(value > 0)) return 0;                 // also catches NaN
            return value > 1 ? 1 : value;
        }

        private static double SnapTrackProgress(double value)
        {
            return Math.Round(ClampProgress(value) * 100.0, MidpointRounding.AwayFromZero) / 100.0;
        }

        private static string FormatTrackProgress(double value)
        {
            return value.ToString("0.00", CultureInfo.InvariantCulture);
        }

        private sealed class TrackRowVisual
        {
            public Canvas Canvas;
            public Border Bar;
            public Border LeftHandle;
            public Border RightHandle;
            public TextBlock Range;
            public int Index;
            public double Start;
            public double End;
            public double OriginalStart;
            public double OriginalEnd;
            public bool Dragging;
            public bool LeftEdge;
        }

        // =====================================================================
        //  clip library (performance-layer.md 8.1)
        // =====================================================================

        /// <summary>
        /// First open scans every glTF/GLB/VRM in the project and imports animations that are not in the
        /// manifest yet; ids come from <see cref="EditorClipLibrary.SuggestId"/>. Later opens reuse the scan.
        /// </summary>
        private void EnsureClipLibrary()
        {
            if (_project == null || ClipList == null) return;
            if (!_clipsScanned)
            {
                _clipsScanned = true;
                ScanClips(false);
                return;
            }
            RefreshClipLibrary();
        }

        private void ClipScan_Click(object sender, RoutedEventArgs e)
        {
            ScanClips(true);
        }

        private void ScanClips(bool announce)
        {
            if (_project == null) return;
            EditorClipScan scan = EditorClipScanner.Scan(_project.Directory, _project.Assets);
            int added = 0;
            foreach (var found in scan.Clips)
            {
                if (_project.Clips.FindBySource(found.Asset, found.Animation.Name) != null) continue;
                _project.Clips.Add(found.Asset, found.Animation.Name, true,
                    found.Animation.DurationS, found.Animation.Nodes);
                added++;
            }

            if (added > 0)
            {
                try
                {
                    _project.SaveClips();
                }
                catch (Exception ex)
                {
                    AppendConsole("error", EditorText.F("editor.console.editFailed", ("message", ex.Message)));
                }
                RefreshDocumentAssets();
                if (_viewportClient != null && _document != null)
                    _viewportClient.UpdateDocuments(_document.Room, _document.Scene, _project.Clips);
            }

            foreach (var issue in scan.Issues)
            {
                string where = string.IsNullOrEmpty(issue.Animation)
                    ? issue.Asset
                    : issue.Asset + " · " + issue.Animation;
                AppendConsole("warning", EditorText.F("editor.clip.issue",
                    ("where", where ?? string.Empty), ("message", issue.Error ?? string.Empty)));
            }

            RebuildClipFilters();
            RefreshClipLibrary();

            if (announce)
            {
                ShowToast(EditorText.F("editor.toast.clipScan",
                    ("added", added), ("clips", _project.Clips.Clips.Count), ("issues", scan.Issues.Count)));
            }
        }

        private void RefreshClipLibrary()
        {
            if (ClipList == null) return;
            var usage = _document == null
                ? new Dictionary<string, ClipUsage>(StringComparer.Ordinal)
                : ClipUsageIndex.Build(_document.Room);

            string assetFilter = SelectedFilterTag(ClipAssetFilter);
            string objectFilter = SelectedFilterTag(ClipObjectFilter);
            string verbFilter = SelectedFilterTag(ClipVerbFilter);

            var rows = new List<EditorClipRow>();
            int bound = 0;
            foreach (var clip in _project == null ? null : _project.Clips.Clips)
            {
                if (clip == null || string.IsNullOrEmpty(clip.Id)) continue;
                ClipUsage used;
                usage.TryGetValue(clip.Id, out used);

                if (assetFilter != null && !string.Equals(clip.Asset, assetFilter, StringComparison.Ordinal)) continue;
                if (objectFilter != null && (used == null || !used.Objects.Contains(objectFilter))) continue;
                if (verbFilter != null && (used == null || !used.Verbs.Contains(verbFilter))) continue;
                if (used != null && used.Objects.Count + used.Verbs.Count > 0) bound++;

                bool previewing = string.Equals(clip.Id, _previewClipId, StringComparison.Ordinal);
                rows.Add(new EditorClipRow
                {
                    Glyph = previewing ? "▶" : "▸",
                    Id = clip.Id,
                    Source = clip.Asset + " · " + clip.Animation,
                    Duration = (clip.Loop ? "↻ " : string.Empty) + FormatNumber(clip.DurationS) + "s",
                    Bones = string.IsNullOrEmpty(BonesSummary(clip))
                        ? "—"
                        : EditorText.F("editor.clip.bones", ("count", clip.Bones == null ? 0 : clip.Bones.Count)),
                    Note = ClipUsageSummary(used),
                    Foreground = previewing ? ResourceBrush("AccentBrush") : ResourceBrush("MutedBrush"),
                    NoteBrush = used == null ? ResourceBrush("FaintBrush") : ResourceBrush("MutedBrush"),
                    Clip = clip
                });
            }

            if (rows.Count == 0)
            {
                rows.Add(new EditorClipRow
                {
                    Id = _project == null || _project.Clips.Clips.Count == 0
                        ? EditorText.T("editor.clip.emptyLibrary")
                        : EditorText.T("editor.clip.emptyFilter"),
                    Foreground = ResourceBrush("FaintBrush"),
                    NoteBrush = ResourceBrush("FaintBrush")
                });
            }

            _clipRows = rows;
            object selected = ClipList.SelectedItem;
            ClipList.ItemsSource = rows;
            if (selected != null)
            {
                var previous = selected as EditorClipRow;
                foreach (var row in rows)
                    if (previous != null && row.Clip != null && ReferenceEquals(row.Clip, previous.Clip))
                        ClipList.SelectedItem = row;
            }
            if (ClipPreviewButton != null)
                ClipPreviewButton.IsEnabled = ClipList.SelectedItem is EditorClipRow selectedRow && selectedRow.Clip != null;
            UpdateBottomSummary();
        }

        private static string BonesSummary(EditorClipDef clip)
        {
            return clip == null || clip.Bones == null || clip.Bones.Count == 0
                ? null
                : string.Join(", ", clip.Bones);
        }

        private string ClipUsageSummary(ClipUsage usage)
        {
            if (usage == null || usage.Objects.Count + usage.Verbs.Count == 0)
                return EditorText.T("editor.clip.unbound");
            string objects = string.Join(", ", usage.Objects);
            string verbs = string.Join(", ", usage.Verbs);
            if (objects.Length == 0) return verbs;
            if (verbs.Length == 0) return objects;
            return objects + " · " + verbs;
        }

        private void RebuildClipFilters()
        {
            if (ClipAssetFilter == null || ClipObjectFilter == null || ClipVerbFilter == null || _project == null) return;

            string asset = SelectedFilterTag(ClipAssetFilter);
            string objectId = SelectedFilterTag(ClipObjectFilter);
            string verb = SelectedFilterTag(ClipVerbFilter);

            var assets = new List<string>();
            var objects = new List<string>();
            var verbs = new List<string>();
            var usage = _document == null
                ? new Dictionary<string, ClipUsage>(StringComparer.Ordinal)
                : ClipUsageIndex.Build(_document.Room);

            foreach (var clip in _project.Clips.Clips)
            {
                if (clip == null) continue;
                if (!string.IsNullOrEmpty(clip.Asset) && !assets.Contains(clip.Asset)) assets.Add(clip.Asset);
                ClipUsage used;
                if (!usage.TryGetValue(clip.Id, out used)) continue;
                foreach (string value in used.Objects) if (!objects.Contains(value)) objects.Add(value);
                foreach (string value in used.Verbs) if (!verbs.Contains(value)) verbs.Add(value);
            }
            assets.Sort(StringComparer.OrdinalIgnoreCase);
            objects.Sort(StringComparer.OrdinalIgnoreCase);
            verbs.Sort(StringComparer.OrdinalIgnoreCase);

            _suppressComboEvents = true;
            FillFilter(ClipAssetFilter, EditorText.T("editor.clip.allAssets"), assets, asset);
            FillFilter(ClipObjectFilter, EditorText.T("editor.clip.allObjects"), objects, objectId);
            FillFilter(ClipVerbFilter, EditorText.T("editor.clip.allVerbs"), verbs, verb);
            _suppressComboEvents = false;
        }

        private static void FillFilter(ComboBox combo, string allLabel, List<string> values, string selected)
        {
            combo.Items.Clear();
            combo.Items.Add(new ComboBoxItem { Content = allLabel, Tag = null });
            int index = 0;
            foreach (string value in values)
            {
                combo.Items.Add(new ComboBoxItem { Content = value, Tag = value });
                if (string.Equals(value, selected, StringComparison.Ordinal)) index = combo.Items.Count - 1;
            }
            combo.SelectedIndex = index;
        }

        private static string SelectedFilterTag(ComboBox combo)
        {
            var item = combo == null ? null : combo.SelectedItem as ComboBoxItem;
            return item == null ? null : item.Tag as string;
        }

        private void ClipFilter_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressComboEvents || !_loaded) return;
            RefreshClipLibrary();
        }

        private void ClipList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (ClipPreviewButton == null) return;
            var row = ClipList == null ? null : ClipList.SelectedItem as EditorClipRow;
            ClipPreviewButton.IsEnabled = row != null && row.Clip != null;
            if (row != null && row.Clip != null && BottomSummary != null)
                BottomSummary.Text = row.Clip.Id + " · " + row.Clip.Asset + " · " + row.Clip.Animation;
        }

        private void ClipList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            PreviewSelectedClip();
        }

        private void ClipPreview_Click(object sender, RoutedEventArgs e)
        {
            PreviewSelectedClip();
        }

        private void PreviewSelectedClip()
        {
            var row = ClipList == null ? null : ClipList.SelectedItem as EditorClipRow;
            if (row == null || row.Clip == null)
            {
                ShowToast(EditorText.T("editor.toast.pickClip"));
                return;
            }
            if (_viewportClient == null)
            {
                ShowToast(EditorText.T("editor.viewport.unavailableDetail"));
                return;
            }

            _viewportClient.PreviewClip(row.Clip.Asset, row.Clip.Animation);
            _previewClipId = row.Clip.Id;
            RefreshClipLibrary();
            ShowToast(EditorText.F("editor.toast.clipPreview", ("id", row.Clip.Id)));
        }

        private void ClipStop_Click(object sender, RoutedEventArgs e)
        {
            StopClipPreview();
        }

        private void StopClipPreview()
        {
            _previewClipId = null;
            if (_viewportClient != null) _viewportClient.StopClipPreview();
            if (ClipList != null && _clipRows.Count > 0)
            {
                foreach (var row in _clipRows)
                {
                    if (row.Clip != null && row.Glyph == "▶")
                    {
                        RefreshClipLibrary();
                        break;
                    }
                }
            }
        }

        private void ClipRename_Click(object sender, RoutedEventArgs e)
        {
            var row = ClipList == null ? null : ClipList.SelectedItem as EditorClipRow;
            if (row == null || row.Clip == null)
            {
                ShowToast(EditorText.T("editor.toast.pickClip"));
                return;
            }
            _clipRenameId = row.Clip.Id;
            ClipRenameSource.Text = row.Clip.Asset + " · " + row.Clip.Animation;
            ClipRenameInput.Text = row.Clip.Id;
            ClipRenameDialog.Visibility = Visibility.Visible;
            ClipRenameInput.Focus();
            ClipRenameInput.SelectAll();
        }

        private void ClipRenameConfirm_Click(object sender, RoutedEventArgs e)
        {
            string oldId = _clipRenameId;
            string newId = ClipRenameInput.Text == null ? string.Empty : ClipRenameInput.Text.Trim();
            ClipRenameDialog.Visibility = Visibility.Collapsed;
            _clipRenameId = null;
            if (string.IsNullOrEmpty(oldId) || _project == null) return;

            string error;
            if (!_project.Clips.Rename(oldId, newId, out error))
            {
                ShowToast(EditorText.F("editor.toast.clipRenameFailed", ("message", error ?? string.Empty)));
                return;
            }
            if (string.Equals(oldId, newId, StringComparison.Ordinal)) return;

            try
            {
                _project.SaveClips();
            }
            catch (Exception ex)
            {
                ShowToast(EditorText.F("editor.toast.clipRenameFailed", ("message", ex.Message)));
                _project.Clips.Rename(newId, oldId, out error);
                return;
            }

            // Rewrite performance references through the undo stack so Ctrl+Z restores the room.
            if (_document != null) ExecuteCommand(new RenameClip(oldId, newId), null);
            RefreshDocumentAssets();
            RebuildClipFilters();
            RefreshClipLibrary();
            ShowToast(EditorText.F("editor.toast.clipRenamed", ("id", newId)));
        }

        private void ClipRenameCancel_Click(object sender, RoutedEventArgs e)
        {
            ClipRenameDialog.Visibility = Visibility.Collapsed;
            _clipRenameId = null;
        }

        private void ClipRenameInput_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                ClipRenameConfirm_Click(sender, e);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                ClipRenameCancel_Click(sender, e);
                e.Handled = true;
            }
        }

        /// <summary>Recomputes the validator input: project files plus manifest clip ids.</summary>
        private void RefreshDocumentAssets()
        {
            if (_document == null || _project == null) return;
            _document.UpdateAssets(_project.AvailableAssetsForValidation());
        }

        private void BottomTab_Checked(object sender, RoutedEventArgs e)
        {
            var radio = sender as RadioButton;
            if (radio == null || radio.Tag == null || ProjectPanel == null) return;
            UpdateBottomTab(radio.Tag as string);
        }

        private void UpdateBottomTab(string tab)
        {
            if (ProjectPanel == null || ConsolePanel == null || ValidationPanel == null) return;
            _bottomTab = tab ?? "assets";
            if (RehearsalPanel != null)
            {
                RehearsalPanel.Visibility = _bottomTab == "rehearsal" ? Visibility.Visible : Visibility.Collapsed;
                if (_bottomTab == "rehearsal") RefreshRehearsal(false);
                else StopRehearsal();
            }
            ProjectPanel.Visibility = _bottomTab == "assets" ? Visibility.Visible : Visibility.Collapsed;
            ConsolePanel.Visibility = _bottomTab == "console" ? Visibility.Visible : Visibility.Collapsed;
            ValidationPanel.Visibility = _bottomTab == "validation" ? Visibility.Visible : Visibility.Collapsed;
            if (CuePanel != null) CuePanel.Visibility = _bottomTab == "cues" ? Visibility.Visible : Visibility.Collapsed;
            if (TrackPanel != null) TrackPanel.Visibility = _bottomTab == "tracks" ? Visibility.Visible : Visibility.Collapsed;
            if (ClipPanel != null) ClipPanel.Visibility = _bottomTab == "clips" ? Visibility.Visible : Visibility.Collapsed;
            if (AudioPanel != null) AudioPanel.Visibility = _bottomTab == "audio" ? Visibility.Visible : Visibility.Collapsed;
            if (_bottomTab != "cues") StopCuePlayback(false);
            if (_bottomTab != "clips") StopClipPreview();
            if (_bottomTab != "audio") StopAudioPreview();
            if (_bottomTab == "clips") EnsureClipLibrary();
            if (_bottomTab == "tracks") RefreshPerformanceTracks();
            if (_bottomTab == "audio") RefreshAudioPanel();

            if (_bottomTab == "validation" && ValidationTab != null && ValidationTab.IsChecked != true) ValidationTab.IsChecked = true;
            else if (_bottomTab == "console" && ConsoleTab != null && ConsoleTab.IsChecked != true) ConsoleTab.IsChecked = true;
            else if (_bottomTab == "cues" && CueTab != null && CueTab.IsChecked != true) CueTab.IsChecked = true;
            else if (_bottomTab == "tracks" && TrackTab != null && TrackTab.IsChecked != true) TrackTab.IsChecked = true;
            else if (_bottomTab == "clips" && ClipTab != null && ClipTab.IsChecked != true) ClipTab.IsChecked = true;
            else if (_bottomTab == "audio" && AudioTab != null && AudioTab.IsChecked != true) AudioTab.IsChecked = true;
            else if (_bottomTab == "rehearsal" && RehearsalTab.IsChecked != true) RehearsalTab.IsChecked = true;
            else if (_bottomTab == "assets" && ProjectTab != null && ProjectTab.IsChecked != true) ProjectTab.IsChecked = true;

            UpdateBottomSummary();
            if (_bottomTab == "console" && ConsoleList != null && ConsoleList.Items.Count > 0)
                ConsoleList.ScrollIntoView(ConsoleList.Items[ConsoleList.Items.Count - 1]);
        }

        private void UpdateBottomSummary()
        {
            if (BottomSummary == null) return;
            if (_bottomTab == "rehearsal")
            {
                BottomSummary.Text = EditorText.T("editor.rehearsalHint");
                return;
            }
            if (_bottomTab == "console")
            {
                int warnings = _consoleEntries.Count(entry => entry.Level == "warning");
                int errors = _consoleEntries.Count(entry => entry.Level == "error");
                BottomSummary.Text = EditorText.F("editor.console.summary",
                    ("count", _consoleEntries.Count), ("warnings", warnings), ("errors", errors));
                return;
            }

            if (_bottomTab == "validation")
            {
                BottomSummary.Text = _validationErrors + _validationWarnings == 0
                    ? EditorText.T("editor.validation.ok")
                    : EditorText.F("editor.validation.summary",
                        ("errors", _validationErrors), ("warnings", _validationWarnings));
                return;
            }

            if (_bottomTab == "cues")
            {
                int playable = _cueTimelineEntries == null
                    ? 0
                    : _cueTimelineEntries.Count(entry => entry != null && entry.Playable);
                BottomSummary.Text = EditorText.F("editor.cue.summary",
                    ("count", _cueTimelineEntries == null ? 0 : _cueTimelineEntries.Count),
                    ("playable", playable));
                return;
            }

            if (_bottomTab == "tracks")
            {
                var performance = _selection as PerformanceDef;
                int props = performance == null || performance.Props == null
                    ? 0
                    : performance.Props.Count(prop => prop != null);
                int micro = performance == null || performance.Micro == null
                    ? 0
                    : performance.Micro.Count(action => action != null);
                BottomSummary.Text = performance == null
                    ? string.Empty
                    : EditorText.F("editor.track.summary", ("props", props), ("micro", micro));
                return;
            }

            if (_bottomTab == "clips")
            {
                int totalClips = _project == null || _project.Clips == null ? 0 : _project.Clips.Clips.Count;
                int shownClips = _clipRows == null ? 0 : _clipRows.Count(row => row.Clip != null);
                BottomSummary.Text = EditorText.F("editor.clip.summary",
                    ("shown", shownClips), ("total", totalClips));
                return;
            }

            if (_bottomTab == "audio")
            {
                int ambient = _document == null || _document.Room.Audio == null
                    || _document.Room.Audio.Ambient == null ? 0 : _document.Room.Audio.Ambient.Count;
                int effects = _document == null || _document.Room.Audio == null
                    || _document.Room.Audio.Effects == null ? 0 : _document.Room.Audio.Effects.Count;
                BottomSummary.Text = EditorText.F("editor.audio.summary",
                    ("ambient", ambient), ("effects", effects));
                return;
            }

            int shown = AssetGrid == null || AssetGrid.Items == null ? _assetTiles.Count : AssetGrid.Items.Count;
            string query = AssetSearch == null ? string.Empty : (AssetSearch.Text ?? string.Empty).Trim();
            BottomSummary.Text = query.Length == 0
                ? EditorText.Count("editor.assets.summaryAll", _assetTiles.Count, ("count", _assetTiles.Count))
                : EditorText.F("editor.assets.summaryFiltered", ("shown", shown), ("total", _assetTiles.Count));
        }

        // =====================================================================
        //  room audio (audio.md section 4)
        // =====================================================================

        private void AudioImport_Click(object sender, RoutedEventArgs e)
        {
            if (_project == null) return;
            var dialog = new OpenFileDialog
            {
                Title = EditorText.T("editor.audio.importTitle"),
                Filter = EditorText.T("editor.audio.importFilter"),
                Multiselect = true,
                InitialDirectory = _project.Directory
            };
            if (dialog.ShowDialog(this) != true) return;
            ImportFiles(dialog.FileNames);
        }

        private void AudioAddAmbient_Click(object sender, RoutedEventArgs e)
        {
            if (_document == null) return;
            if (_audioAmbientHost == null) RefreshAudioPanel();
            if (_audioAmbientHost == null) return;
            AddAudioRow(_audioAmbientHost, true, null, null);
        }

        private void AudioAddEffect_Click(object sender, RoutedEventArgs e)
        {
            if (_document == null) return;
            if (_audioEffectHost == null) RefreshAudioPanel();
            if (_audioEffectHost == null) return;
            AddAudioRow(_audioEffectHost, false, null, null);
        }

        private void AudioStop_Click(object sender, RoutedEventArgs e)
        {
            StopAudioPreview();
        }

        /// <summary>Rebuilds the whole panel from the document; unsaved rows are discarded like inspector edits.</summary>
        private void RefreshAudioPanel()
        {
            if (AudioHost == null || _document == null || _project == null) return;
            AudioHost.Children.Clear();
            _audioAmbientHost = null;
            _audioEffectHost = null;

            var ambient = _document.Room.Audio == null || _document.Room.Audio.Ambient == null
                ? new List<AmbientAudioDef>()
                : _document.Room.Audio.Ambient;
            var effects = _document.Room.Audio == null || _document.Room.Audio.Effects == null
                ? new List<EffectAudioDef>()
                : _document.Room.Audio.Effects;

            if (ambient.Count == 0 && effects.Count == 0)
            {
                AudioHost.Children.Add(new TextBlock
                {
                    Text = EditorText.T("editor.audio.empty"),
                    FontSize = 10,
                    Foreground = ResourceBrush("FaintBrush"),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(2, 4, 2, 8)
                });
            }

            List<string> files = _project.AudioAssets();
            _audioAmbientHost = AddAudioSection(EditorText.T("editor.audio.section.ambient"));
            foreach (var track in ambient)
                if (track != null) AddAudioRow(_audioAmbientHost, true, track, null, files);

            _audioEffectHost = AddAudioSection(EditorText.T("editor.audio.section.effects"));
            foreach (var effect in effects)
                if (effect != null) AddAudioRow(_audioEffectHost, false, null, effect, files);

            UpdateBottomSummary();
        }

        private StackPanel AddAudioSection(string title)
        {
            AudioHost.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 9,
                FontWeight = FontWeights.SemiBold,
                Foreground = ResourceBrush("FaintBrush"),
                Margin = new Thickness(2, 6, 0, 4)
            });
            var host = new StackPanel();
            AudioHost.Children.Add(host);
            return host;
        }

        private void AddAudioRow(StackPanel host, bool isAmbient, AmbientAudioDef ambient, EffectAudioDef effect,
            List<string> files = null)
        {
            string sourceId = isAmbient
                ? ambient == null ? null : ambient.Id
                : effect == null ? null : effect.Id;
            string sourceFile = isAmbient
                ? ambient == null ? null : ambient.File
                : effect == null ? null : effect.File;
            string effectObject = effect == null || effect.On == null ? null : effect.On.Object;
            string effectVerb = effect == null || effect.On == null ? null : effect.On.Verb;
            if (files == null && _project != null) files = _project.AudioAssets();

            var row = new AudioRowControls();
            var content = new StackPanel();

            var head = new Grid();
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var idCell = new StackPanel();
            idCell.Children.Add(RowLabel(EditorText.T("editor.audio.field.id")));
            row.Id = CreateTextBox(sourceId ?? string.Empty, sourceId != null, 26);
            idCell.Children.Add(row.Id);
            head.Children.Add(idCell);
            var remove = CreateRowRemoveButton();
            remove.Click += (s, e) => RemoveAudioRow(row, host);
            Grid.SetColumn(remove, 1);
            head.Children.Add(remove);
            content.Children.Add(head);

            var fileGrid = new Grid { Margin = new Thickness(0, 6, 0, 0) };
            fileGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            fileGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.File = new ComboBox
            {
                Style = AppStyle("AppComboBox"),
                Height = 26,
                FontSize = 10.5,
                MaxDropDownHeight = 260
            };
            var none = new ComboBoxItem { Content = "—", Tag = string.Empty };
            row.File.Items.Add(none);
            row.File.SelectedItem = none;
            ComboBoxItem chosen = null;
            foreach (string audio in files ?? new List<string>())
            {
                var item = new ComboBoxItem { Content = audio, Tag = audio };
                row.File.Items.Add(item);
                if (string.Equals(audio, sourceFile, StringComparison.Ordinal)) chosen = item;
            }
            if (chosen == null && !string.IsNullOrEmpty(sourceFile))
            {
                // Keep a missing or hand-edited file visible instead of silently resetting it.
                chosen = new ComboBoxItem { Content = sourceFile, Tag = sourceFile };
                row.File.Items.Add(chosen);
            }
            if (chosen != null) row.File.SelectedItem = chosen;
            var fileCell = new StackPanel();
            fileCell.Children.Add(RowLabel(EditorText.T("editor.audio.field.file")));
            fileCell.Children.Add(row.File);
            Grid.SetColumn(fileCell, 0);
            fileGrid.Children.Add(fileCell);
            var preview = CreateActionButton(EditorText.T("editor.audio.preview"), "GhostButton", null);
            preview.Height = 26;
            preview.Margin = new Thickness(6, 0, 0, 0);
            preview.VerticalAlignment = VerticalAlignment.Bottom;
            preview.Click += (s, e) => PreviewAudioRow(row);
            Grid.SetColumn(preview, 1);
            fileGrid.Children.Add(preview);
            content.Children.Add(fileGrid);

            double? sourceVolume = isAmbient
                ? ambient == null ? null : ambient.Volume
                : effect == null ? null : effect.Volume;
            row.Volume = CreateTextBox(sourceVolume.HasValue ? FormatNumber(sourceVolume.Value) : string.Empty,
                false, 26);
            AddInlineField(content, EditorText.T("editor.audio.field.volume"), row.Volume, new Thickness(0, 6, 0, 0));

            if (isAmbient)
            {
                row.Fade = CreateTextBox(
                    ambient != null && ambient.FadeMs.HasValue
                        ? ambient.FadeMs.Value.ToString(CultureInfo.InvariantCulture)
                        : string.Empty, false, 26);
                AddInlineField(content, EditorText.T("editor.audio.field.fade"), row.Fade, new Thickness(0, 6, 0, 0));

                var switches = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 7, 0, 0) };
                CheckBox loop;
                AddRowSwitch(switches, EditorText.T("editor.audio.field.loop"),
                    ambient == null || ambient.Loop != false, out loop);
                row.Loop = loop;
                content.Children.Add(switches);
            }
            else
            {
                row.Object = CreateSubjectCombo(effectObject, false);
                row.Verb = new ComboBox
                {
                    Style = AppStyle("AppComboBox"),
                    Height = 26,
                    FontSize = 10.5,
                    MaxDropDownHeight = 240
                };
                // The first fill keeps the declared verb; changing the object starts over at "—" so a
                // verb the new object does not offer can never be submitted silently.
                Action<string> refreshVerbs = selected =>
                    FillAudioVerbs(row.Verb, SelectedTag(row.Object), selected);
                row.Object.SelectionChanged += (s, e) => refreshVerbs(null);
                refreshVerbs(effectVerb);

                var targetGrid = new Grid { Margin = new Thickness(0, 6, 0, 0) };
                targetGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                targetGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                AddInlineField(targetGrid, 0, EditorText.T("editor.audio.field.object"), row.Object);
                AddInlineField(targetGrid, 1, EditorText.T("editor.audio.field.verb"), row.Verb);
                content.Children.Add(targetGrid);

                row.When = new ComboBox
                {
                    Style = AppStyle("AppComboBox"),
                    Height = 26,
                    FontSize = 10.5,
                    MaxDropDownHeight = 240
                };
                string when = effect != null
                    && string.Equals(effect.When, AudioWhen.Finish, StringComparison.Ordinal)
                    ? AudioWhen.Finish
                    : AudioWhen.Start;
                var startItem = new ComboBoxItem { Content = EditorText.T("editor.audio.when.start"), Tag = AudioWhen.Start };
                var finishItem = new ComboBoxItem { Content = EditorText.T("editor.audio.when.finish"), Tag = AudioWhen.Finish };
                row.When.Items.Add(startItem);
                row.When.Items.Add(finishItem);
                row.When.SelectedItem = string.Equals(when, AudioWhen.Finish, StringComparison.Ordinal) ? finishItem : startItem;
                AddInlineField(content, EditorText.T("editor.audio.field.when"), row.When, new Thickness(0, 6, 0, 0));
            }

            var apply = CreateActionButton(EditorText.T("editor.audio.apply"), "PrimaryButton", null);
            apply.Margin = new Thickness(0, 7, 0, 0);
            apply.Click += (s, e) => ApplyAudioRow(row, sourceId, isAmbient);
            content.Children.Add(apply);

            row.Container = CreateRowBorder(content);
            host.Children.Add(row.Container);
        }

        private void FillAudioVerbs(ComboBox combo, string objectId, string selected)
        {
            combo.Items.Clear();
            var none = new ComboBoxItem { Content = "—", Tag = string.Empty };
            combo.Items.Add(none);
            combo.SelectedItem = none;
            if (string.IsNullOrEmpty(objectId) || _document == null) return;

            ObjectDef target = null;
            foreach (var candidate in _document.Room.Objects ?? new List<ObjectDef>())
                if (candidate != null && string.Equals(candidate.Id, objectId, StringComparison.Ordinal))
                {
                    target = candidate;
                    break;
                }
            if (target == null || target.Affordances == null) return;

            ComboBoxItem chosen = null;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var affordance in target.Affordances)
            {
                if (affordance == null || string.IsNullOrEmpty(affordance.Verb) || !seen.Add(affordance.Verb)) continue;
                var item = new ComboBoxItem { Content = affordance.Verb, Tag = affordance.Verb };
                combo.Items.Add(item);
                if (string.Equals(affordance.Verb, selected, StringComparison.Ordinal)) chosen = item;
            }
            if (chosen != null) combo.SelectedItem = chosen;
            else if (!string.IsNullOrEmpty(selected))
            {
                var stale = new ComboBoxItem { Content = selected, Tag = selected };
                combo.Items.Add(stale);
                combo.SelectedItem = stale;
            }
        }

        private static string SelectedTag(ComboBox combo)
        {
            var item = combo == null ? null : combo.SelectedItem as ComboBoxItem;
            return item == null ? null : item.Tag as string;
        }

        private void ApplyAudioRow(AudioRowControls row, string sourceId, bool isAmbient)
        {
            if (_document == null || _project == null) return;
            string id = (row.Id.Text ?? string.Empty).Trim();
            if (id.Length == 0)
            {
                ShowToast(EditorText.T("editor.audio.idRequired"));
                return;
            }

            string file = SelectedTag(row.File);
            if (string.IsNullOrEmpty(file))
            {
                ShowToast(EditorText.T("editor.audio.fileRequired"));
                return;
            }

            double? volume;
            if (!TryParseOptionalNumber(row.Volume.Text, "editor.audio.volumeInvalid", out volume)) return;
            var assets = _project.AvailableAssetsForValidation();

            if (isAmbient)
            {
                double? fade;
                if (!TryParseOptionalNumber(row.Fade.Text, "editor.audio.fadeInvalid", out fade)) return;

                var track = new AmbientAudioDef
                {
                    Id = id,
                    File = file,
                    Volume = volume,
                    // Unchecked is an explicit false; checked keeps the spec default (loop) by leaving it null.
                    Loop = row.Loop.IsChecked == true ? (bool?)null : false,
                    FadeMs = fade.HasValue ? (int?)Math.Round(fade.Value) : null
                };
                if (string.IsNullOrEmpty(sourceId))
                    ExecuteCommand(new AddAudio(track, assets), EditorText.T("editor.toast.audioAdded"));
                else
                    ExecuteCommand(new UpdateAudio(sourceId, track, assets), EditorText.T("editor.toast.audioUpdated"));
                return;
            }

            string objectId = SelectedTag(row.Object);
            if (string.IsNullOrEmpty(objectId))
            {
                ShowToast(EditorText.T("editor.audio.objectRequired"));
                return;
            }
            string verb = SelectedTag(row.Verb);
            if (string.IsNullOrEmpty(verb))
            {
                ShowToast(EditorText.T("editor.audio.verbRequired"));
                return;
            }
            string when = SelectedTag(row.When);
            if (string.IsNullOrEmpty(when)) when = AudioWhen.Start;

            var effect = new EffectAudioDef
            {
                Id = id,
                File = file,
                Volume = volume,
                On = new AudioOnDef { Object = objectId, Verb = verb },
                When = when
            };
            if (string.IsNullOrEmpty(sourceId))
                ExecuteCommand(new AddAudio(effect, assets), EditorText.T("editor.toast.audioAdded"));
            else
                ExecuteCommand(new UpdateAudio(sourceId, effect, assets), EditorText.T("editor.toast.audioUpdated"));
        }

        private void RemoveAudioRow(AudioRowControls row, StackPanel host)
        {
            if (row == null) return;
            if (row.Id.IsReadOnly)
            {
                ExecuteCommand(new RemoveAudio(row.Id.Text.Trim()), EditorText.T("editor.toast.audioRemoved"));
                return;
            }
            host.Children.Remove(row.Container);
            UpdateBottomSummary();
        }

        /// <summary>
        /// Plays one file through WPF's media stack. Ogg needs a system decoder; a missing one surfaces as
        /// a MediaFailed toast instead of a silent no-op.
        /// </summary>
        private void PreviewAudioRow(AudioRowControls row)
        {
            if (_project == null) return;
            string relative = SelectedTag(row.File);
            if (string.IsNullOrEmpty(relative))
            {
                ShowToast(EditorText.T("editor.audio.fileRequired"));
                return;
            }

            string full = Path.Combine(_project.Directory, relative.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(full))
            {
                ShowToast(EditorText.F("editor.toast.audioPreviewFailed",
                    ("name", Path.GetFileName(relative)), ("message", EditorText.T("editor.audio.fileMissing"))));
                return;
            }

            if (_audioPlayer == null)
            {
                _audioPlayer = new MediaPlayer();
                _audioPlayer.MediaEnded += (s, e) => Dispatcher.BeginInvoke(new Action(ClearAudioPreview));
                _audioPlayer.MediaFailed += (s, e) => Dispatcher.BeginInvoke(new Action(() =>
                {
                    string name = string.IsNullOrEmpty(_audioPreviewPath)
                        ? string.Empty
                        : Path.GetFileName(_audioPreviewPath);
                    string message = e.ErrorException == null ? string.Empty : e.ErrorException.Message;
                    ClearAudioPreview();
                    ShowToast(EditorText.F("editor.toast.audioPreviewFailed", ("name", name), ("message", message)));
                }));
            }

            try
            {
                _audioPlayer.Open(new Uri(full));
                _audioPlayer.Volume = 0.8;
                _audioPlayer.Play();
                _audioPreviewPath = relative;
            }
            catch (Exception ex)
            {
                ShellLog.Error("Could not preview audio", ex);
                ShowToast(EditorText.F("editor.toast.audioPreviewFailed",
                    ("name", Path.GetFileName(relative)), ("message", ex.Message)));
            }
        }

        private void StopAudioPreview()
        {
            if (_audioPlayer == null) return;
            try { _audioPlayer.Stop(); }
            catch { }
            _audioPlayer.Close();
            _audioPreviewPath = null;
        }

        private void ClearAudioPreview()
        {
            if (_audioPlayer == null) return;
            try { _audioPlayer.Stop(); }
            catch { }
            _audioPreviewPath = null;
        }

        private sealed class AudioRowControls
        {
            public TextBox Id;
            public ComboBox File;
            public TextBox Volume;
            public TextBox Fade;
            public CheckBox Loop;
            public ComboBox Object;
            public ComboBox Verb;
            public ComboBox When;
            public Border Container;
        }

        // =====================================================================
        //  inspector
        // =====================================================================

        private void BuildInspector()
        {
            if (InspectorHost == null) return;
            InspectorHost.Children.Clear();
            InspectorScroll.ScrollToTop();
            _cardBody = null;

            if (_selection == null)
            {
                InspectorScroll.Visibility = Visibility.Collapsed;
                InspectorEmpty.Visibility = Visibility.Visible;
                InspectorKind.Text = string.Empty;
                return;
            }

            InspectorScroll.Visibility = Visibility.Visible;
            InspectorEmpty.Visibility = Visibility.Collapsed;

            var instance = _selection as SceneInstance;
            if (instance != null) { BuildInstanceInspector(instance); return; }

            var obj = _selection as ObjectDef;
            if (obj != null) { BuildObjectInspector(obj); return; }

            var anchor = _selection as EditorAnchorSelection;
            if (anchor != null) { BuildAnchorInspector(anchor); return; }

            var camera = _selection as CameraDef;
            if (camera != null) { BuildCameraInspector(camera); return; }

            var performance = _selection as PerformanceDef;
            if (performance != null) { BuildPerformanceInspector(performance); return; }

            var cue = _selection as CueDef;
            if (cue != null) { BuildCueInspector(cue); return; }

            var light = _selection as SceneLight;
            if (light != null) { BuildLightInspector(light); return; }

            var zone = _selection as ZoneDef;
            if (zone != null) { BuildZoneInspector(zone); return; }

            var environment = _selection as EditorSceneEnvironment;
            if (environment != null) { BuildEnvironmentInspector(environment); }
        }

        private void BuildInstanceInspector(SceneInstance instance)
        {
            AddInspectorHeader(EditorText.T("editor.type.instance"), EditorProject.DisplayName(instance), instance.Id,
                "◈", ResourceBrush("AccentBrush"));
            AddInfo(EditorText.T("editor.info.asset"), instance.Asset);
            AddInfo(EditorText.T("editor.info.node"),
                string.IsNullOrEmpty(instance.Node) ? EditorText.T("editor.value.assetRoot") : instance.Node);

            var ownerObject = FindObjectForInstance(instance.Id);
            if (ownerObject != null)
            {
                AddButtonRow(CreateActionButton(EditorText.T("editor.action.selectObjectDef"), "GhostButton",
                    (s, e) => ChangeSelection(ownerObject, true)));
            }

            AddSection(EditorText.T("editor.section.transform"), "TRANSFORM");
            AddVectorField(EditorText.T("editor.field.positionMeters"), Copy(instance.Pos, 0f), 0f, out var position);
            AddVectorField(EditorText.T("editor.field.rotationDegrees"), Copy(instance.RotEulerDeg, 0f), 0f, out var rotation);
            AddVectorField(EditorText.T("editor.field.scale"), Copy(instance.Scale, 1f), 1f, out var scale);

            var apply = CreateActionButton(EditorText.T("editor.action.applyTransform"), "PrimaryButton", null);
            apply.Click += (s, e) =>
            {
                if (!TryReadVector(position, EditorText.T("editor.field.positionShort"), out var pos)) return;
                if (!TryReadVector(rotation, EditorText.T("editor.field.rotationShort"), out var rot)) return;
                if (!TryReadVector(scale, EditorText.T("editor.field.scale"), out var sca)) return;
                ExecuteCommand(new SetTransform(instance.Id, pos, rot, sca), EditorText.T("editor.toast.transformApplied"));
            };
            var reset = CreateActionButton(EditorText.T("editor.action.reset"), "GhostButton", (s, e) =>
                ExecuteCommand(new SetTransform(instance.Id,
                    new[] { 0f, 0f, 0f }, new[] { 0f, 0f, 0f }, new[] { 1f, 1f, 1f }),
                    EditorText.T("editor.toast.transformReset")));
            AddButtonRow(apply, reset);
            AddCaptionText(EditorText.T("editor.caption.gizmoHint"));

            AddSection(EditorText.T("editor.section.visibility"), "VISIBILITY");
            var visible = AddSwitchField(EditorText.T("editor.field.visibleInScene"), instance.Visible,
                EditorText.T("editor.caption.visibleHint"));
            visible.Checked += (s, e) => ExecuteCommand(new SetVisible(instance.Id, true),
                EditorText.T("editor.toast.instanceShown"));
            visible.Unchecked += (s, e) => ExecuteCommand(new SetVisible(instance.Id, false),
                EditorText.T("editor.toast.instanceHidden"));

            AddSection(EditorText.T("editor.section.instanceRole"), "ROLE");
            var roleCombo = new ComboBox
            {
                Style = AppStyle("AppComboBox"),
                Height = 26,
                FontSize = 10.5,
                MaxDropDownHeight = 240
            };
            ComboBoxItem selectedRole = null;
            foreach (var role in new[] { string.Empty, SceneInstanceRoles.RoomShell, SceneInstanceRoles.Floor })
            {
                var item = new ComboBoxItem { Content = EditorText.T(RoleLabelKey(role)), Tag = role };
                roleCombo.Items.Add(item);
                if (string.Equals(role, instance.Role ?? string.Empty, StringComparison.Ordinal)) selectedRole = item;
            }
            roleCombo.SelectedItem = selectedRole ?? roleCombo.Items[0];
            AddField(EditorText.T("editor.field.instanceRole"), roleCombo,
                EditorText.T("editor.caption.instanceRoleHint"));
            var applyRole = CreateActionButton(EditorText.T("editor.action.applyInstanceRole"), "SecondaryButton", null);
            applyRole.Click += (s, e) =>
            {
                var item = roleCombo.SelectedItem as ComboBoxItem;
                string role = item == null ? string.Empty : (item.Tag as string ?? string.Empty);
                if (string.Equals(instance.Role ?? string.Empty, role, StringComparison.Ordinal))
                {
                    ShowToast(EditorText.T("editor.toast.instanceRoleUnchanged"));
                    return;
                }
                ExecuteCommand(new SetInstanceRole(instance.Id, role),
                    EditorText.T("editor.toast.instanceRoleUpdated"));
            };
            AddButtonRow(applyRole);

            AddSection(EditorText.T("editor.section.hierarchy"), "HIERARCHY");
            var parentCombo = new ComboBox
            {
                Style = AppStyle("AppComboBox"),
                Height = 26,
                FontSize = 10.5,
                MaxDropDownHeight = 240
            };
            var noParent = new ComboBoxItem { Content = EditorText.T("editor.caption.parentNone"), Tag = string.Empty };
            parentCombo.Items.Add(noParent);
            parentCombo.SelectedItem = noParent;
            foreach (var other in _document.Scene.Instances ?? new List<SceneInstance>())
            {
                if (other == null || string.Equals(other.Id, instance.Id, StringComparison.Ordinal)) continue;
                var item = new ComboBoxItem { Content = other.Id, Tag = other.Id };
                parentCombo.Items.Add(item);
                if (string.Equals(other.Id, instance.Parent, StringComparison.Ordinal)) parentCombo.SelectedItem = item;
            }
            AddField(EditorText.T("editor.field.parentInstance"), parentCombo, EditorText.T("editor.caption.parentHint"));
            var applyParent = CreateActionButton(EditorText.T("editor.action.applyParent"), "SecondaryButton", null);
            applyParent.Click += (s, e) =>
            {
                var item = parentCombo.SelectedItem as ComboBoxItem;
                string parent = item == null ? string.Empty : (item.Tag as string ?? string.Empty);
                if (string.Equals(instance.Parent ?? string.Empty, parent, StringComparison.Ordinal))
                {
                    ShowToast(EditorText.T("editor.toast.parentUnchanged"));
                    return;
                }
                ExecuteCommand(new Reparent(instance.Id, parent), EditorText.T("editor.toast.parentUpdated"));
            };
            AddButtonRow(applyParent);

            if (instance.MaterialOverrides != null && instance.MaterialOverrides.Count > 0)
            {
                AddSection(EditorText.T("editor.section.materials"), "MATERIALS");
                AddInfo(EditorText.T("editor.materials.count"),
                    instance.MaterialOverrides.Count.ToString(CultureInfo.InvariantCulture));
                foreach (var material in instance.MaterialOverrides)
                    if (material != null)
                        AddInfo(material.Node ?? EditorText.T("editor.materials.nodeFallback"),
                            material.BaseColor ?? EditorText.T("editor.materials.inherit"));
            }
        }

        private static string RoleLabelKey(string role)
        {
            if (string.Equals(role, SceneInstanceRoles.RoomShell, StringComparison.Ordinal))
                return "editor.instanceRole.roomShell";
            if (string.Equals(role, SceneInstanceRoles.Floor, StringComparison.Ordinal))
                return "editor.instanceRole.floor";
            return "editor.instanceRole.none";
        }

        private void BuildObjectInspector(ObjectDef obj)
        {
            AddInspectorHeader(EditorText.T("editor.type.object"), obj.Label ?? obj.Id, obj.Id,
                "◇", ResourceBrush("AccentBrush"));
            AddInfo(EditorText.T("editor.info.type"), obj.Type ?? "—");
            AddInfo(EditorText.T("editor.info.zone"), obj.Zone ?? EditorText.T("editor.info.unzoned"));
            AddInfo(EditorText.T("editor.info.node"), string.IsNullOrEmpty(obj.Node) ? "—" : obj.Node);
            if (obj.Inferred)
                AddInfo(EditorText.T("editor.info.origin"), EditorText.T(obj.Confirmed
                    ? "editor.info.inferredConfirmed"
                    : "editor.info.inferredUnconfirmed"));

            var instance = FindInstanceForObject(obj);
            if (instance != null)
            {
                AddButtonRow(CreateActionButton(EditorText.T("editor.action.selectInstance"), "SecondaryButton",
                    (s, e) => ChangeSelection(instance, true)));
            }

            AddSection(EditorText.T("editor.section.binding"), "BINDING");
            var bindingCombo = new ComboBox
            {
                Style = AppStyle("AppComboBox"),
                Height = 26,
                FontSize = 10.5,
                MaxDropDownHeight = 240
            };
            var none = new ComboBoxItem { Content = EditorText.T("editor.value.unbound"), Tag = string.Empty };
            bindingCombo.Items.Add(none);
            bindingCombo.SelectedItem = none;
            foreach (var candidate in _document.Scene.Instances ?? new List<SceneInstance>())
            {
                if (candidate == null) continue;
                var item = new ComboBoxItem
                {
                    Content = candidate.Id + " · " + EditorProject.DisplayName(candidate),
                    Tag = candidate.Id
                };
                bindingCombo.Items.Add(item);
                if (string.Equals(candidate.Id, obj.Node, StringComparison.Ordinal)) bindingCombo.SelectedItem = item;
            }
            AddField(EditorText.T("editor.field.sceneInstance"), bindingCombo, EditorText.T("editor.caption.bindHint"));

            bool legacyBinding = !string.IsNullOrEmpty(obj.Node) && FindInstance(obj.Node) == null;
            if (legacyBinding) AddCaptionText(EditorText.T("editor.caption.legacyBindingHint"));

            var applyBinding = CreateActionButton(EditorText.T("editor.action.bindNode"), "SecondaryButton", null);
            applyBinding.Click += (s, e) =>
            {
                var item = bindingCombo.SelectedItem as ComboBoxItem;
                string node = item == null ? string.Empty : (item.Tag as string ?? string.Empty);
                if (string.Equals(obj.Node ?? string.Empty, node, StringComparison.Ordinal))
                {
                    ShowToast(EditorText.T("editor.toast.nodeUnchanged"));
                    return;
                }
                ExecuteCommand(new SetObjectNode(obj.Id, node), EditorText.T("editor.toast.nodeUpdated"));
            };
            AddButtonRow(applyBinding);

            AddSection(EditorText.T("editor.section.anchors"), "ANCHORS");
            if (obj.Anchors == null || obj.Anchors.Count == 0)
            {
                AddCaptionText(EditorText.T("editor.noAnchors"));
            }
            else
            {
                foreach (var anchor in obj.Anchors)
                {
                    if (anchor == null) continue;
                    var captured = anchor;
                    AddListRow(anchor.Id, anchor.Pose ?? "anchor", EditorText.T("editor.action.select"),
                        (s, e) => ChangeSelection(new EditorAnchorSelection(obj, captured), true));
                }
            }

            AddSection(EditorText.T("editor.section.affordances"), "AFFORDANCES");
            if (obj.Affordances == null || obj.Affordances.Count == 0)
            {
                AddCaptionText(EditorText.T("editor.noAffordances"));
            }
            else
            {
                var selector = new PerformanceSelector(_document.Room);
                foreach (var affordance in obj.Affordances)
                {
                    if (affordance == null) continue;
                    string detail = string.IsNullOrEmpty(affordance.Anchor)
                        ? EditorText.T("editor.info.defaultAnchor")
                        : affordance.Anchor;
                    if (!AffordanceHasPerformance(selector, obj.Id, affordance))
                        detail += " · " + EditorText.T("editor.info.noPerformance");
                    AddInfo(affordance.Verb ?? EditorText.T("editor.info.verb"), detail);
                }
            }

            if (obj.States != null && obj.States.Count > 0)
            {
                AddSection(EditorText.T("editor.section.states"), "STATES");
                foreach (var pair in obj.States)
                {
                    string current;
                    if (obj.State == null || !obj.State.TryGetValue(pair.Key, out current))
                        current = EditorText.T("editor.value.notSet");
                    AddInfo(pair.Key, current + " · " + string.Join(" / ", pair.Value ?? new List<string>()));
                }
            }
        }

        private sealed class FacingControls
        {
            public ComboBox Mode;
            public ComboBox Object;
            public TextBox Yaw;
        }

        private void BuildAnchorInspector(EditorAnchorSelection selection)
        {
            string owner = selection.Owner == null ? string.Empty : (selection.Owner.Label ?? selection.Owner.Id);
            AddInspectorHeader(EditorText.T("editor.type.anchor"), selection.Anchor.Id,
                owner + " / " + selection.Anchor.Id, "◎", ResourceBrush("WarningBrush"));
            AddInfo(EditorText.T("editor.info.ownerObject"), owner);

            var selectOwner = CreateActionButton(EditorText.T("editor.action.selectOwner"), "GhostButton",
                (s, e) => ChangeSelection(selection.Owner, true));
            var selectInstance = CreateActionButton(EditorText.T("editor.action.selectInstance"), "GhostButton", null);
            var instance = FindInstanceForObject(selection.Owner);
            selectInstance.IsEnabled = instance != null;
            selectInstance.Click += (s, e) => ChangeSelection(instance, true);
            AddButtonRow(selectOwner, selectInstance);

            AddSection(EditorText.T("editor.section.anchors"), "POSE");
            var pose = new ComboBox
            {
                Style = AppStyle("AppComboBox"),
                Height = 26,
                FontSize = 10.5,
                MaxDropDownHeight = 240
            };
            AddPoseItems(pose, selection.Anchor.Pose);
            AddField(EditorText.T("editor.info.pose"), pose);

            var facing = AddFacingFields(selection.Anchor.Facing);

            AddSection(EditorText.T("editor.section.anchorPosition"), "TRANSFORM");
            AddVectorField(EditorText.T("editor.field.positionMeters"), Copy(selection.Anchor.Pos, 0f), 0f, out var position);

            var apply = CreateActionButton(EditorText.T("editor.action.applyAnchor"), "PrimaryButton", null);
            apply.Click += (s, e) =>
            {
                if (!TryReadVector(position, EditorText.T("editor.field.positionMeters"), out var pos)) return;
                if (!TryReadFacing(facing, out var facingValue)) return;
                var item = pose.SelectedItem as ComboBoxItem;
                string poseValue = item == null ? selection.Anchor.Pose : item.Tag as string;
                ExecuteCommand(new SetAnchor(selection.Owner.Id, new AnchorDef
                {
                    Id = selection.Anchor.Id,
                    Pose = poseValue,
                    Pos = pos,
                    Facing = facingValue
                }), EditorText.T("editor.toast.anchorUpdated"));
            };
            AddButtonRow(apply);
        }

        private void AddPoseItems(ComboBox combo, string selected)
        {
            ComboBoxItem chosen = null;
            foreach (string pose in new[] { "stand", "sit", "lie", "lean", "touch" })
            {
                var item = new ComboBoxItem { Content = PoseLabel(pose), Tag = pose };
                combo.Items.Add(item);
                if (string.Equals(pose, selected, StringComparison.Ordinal)) chosen = item;
            }
            combo.SelectedItem = chosen ?? combo.Items[0];
        }

        private static string PoseLabel(string pose)
        {
            string key = "editor.pose." + pose;
            string label = EditorText.T(key);
            return string.Equals(label, key, StringComparison.Ordinal) ? pose : label;
        }

        /// <summary>
        /// Facing is object-or-yaw, never both. The mode picker enables exactly one input so the
        /// UI cannot generate the invalid combination the room validator rejects.
        /// </summary>
        private FacingControls AddFacingFields(FacingDef facing)
        {
            var mode = new ComboBox
            {
                Style = AppStyle("AppComboBox"),
                Height = 26,
                FontSize = 10.5,
                MaxDropDownHeight = 240
            };
            var none = new ComboBoxItem { Content = EditorText.T("editor.value.facingNone"), Tag = "none" };
            var toObject = new ComboBoxItem { Content = EditorText.T("editor.value.facingObject"), Tag = "object" };
            var toYaw = new ComboBoxItem { Content = EditorText.T("editor.value.facingYaw"), Tag = "yaw" };
            mode.Items.Add(none);
            mode.Items.Add(toObject);
            mode.Items.Add(toYaw);
            bool hasObject = facing != null && !string.IsNullOrWhiteSpace(facing.Object);
            bool hasYaw = facing != null && facing.Yaw.HasValue;
            mode.SelectedItem = hasObject ? toObject : (hasYaw ? toYaw : none);
            AddField(EditorText.T("editor.field.facing"), mode, EditorText.T("editor.caption.facingHint"));

            var objects = new ComboBox
            {
                Style = AppStyle("AppComboBox"),
                Height = 26,
                FontSize = 10.5,
                MaxDropDownHeight = 240
            };
            foreach (var candidate in _document.Room.Objects ?? new List<ObjectDef>())
            {
                if (candidate == null || string.IsNullOrEmpty(candidate.Id)) continue;
                var item = new ComboBoxItem
                {
                    Content = string.IsNullOrEmpty(candidate.Label) ? candidate.Id : candidate.Label,
                    Tag = candidate.Id
                };
                objects.Items.Add(item);
                if (hasObject && string.Equals(candidate.Id, facing.Object, StringComparison.Ordinal))
                    objects.SelectedItem = item;
            }
            if (objects.Items.Count > 0 && objects.SelectedItem == null) objects.SelectedIndex = 0;
            AddField(EditorText.T("editor.field.facingObject"), objects);

            var yaw = CreateTextBox(hasYaw ? FormatNumber((float)facing.Yaw.Value) : string.Empty, false, 26);
            AddField(EditorText.T("editor.field.facingYaw"), yaw, EditorText.T("editor.caption.facingYawHint"));

            var controls = new FacingControls { Mode = mode, Object = objects, Yaw = yaw };
            mode.SelectionChanged += (s, e) => SyncFacingControls(controls);
            SyncFacingControls(controls);
            return controls;
        }

        private static void SyncFacingControls(FacingControls controls)
        {
            var item = controls.Mode.SelectedItem as ComboBoxItem;
            string mode = item == null ? "none" : (item.Tag as string ?? "none");
            controls.Object.IsEnabled = string.Equals(mode, "object", StringComparison.Ordinal);
            controls.Yaw.IsEnabled = string.Equals(mode, "yaw", StringComparison.Ordinal);
        }

        private bool TryReadFacing(FacingControls controls, out FacingDef facing)
        {
            facing = null;
            var item = controls.Mode.SelectedItem as ComboBoxItem;
            string mode = item == null ? "none" : (item.Tag as string ?? "none");
            if (string.Equals(mode, "object", StringComparison.Ordinal))
            {
                var selected = controls.Object.SelectedItem as ComboBoxItem;
                string objectId = selected == null ? null : selected.Tag as string;
                if (string.IsNullOrEmpty(objectId))
                {
                    ShowToast(EditorText.T("editor.toast.facingObjectRequired"));
                    return false;
                }
                facing = new FacingDef { Object = objectId };
                return true;
            }
            if (string.Equals(mode, "yaw", StringComparison.Ordinal))
            {
                double parsed;
                if (!double.TryParse(controls.Yaw.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed)
                    || parsed < 0 || parsed >= 360)
                {
                    ShowToast(EditorText.T("editor.toast.facingYawInvalid"));
                    return false;
                }
                facing = new FacingDef { Yaw = parsed };
            }
            return true;
        }

        private void BuildCameraInspector(CameraDef camera)
        {
            AddInspectorHeader(EditorText.T("editor.type.camera"), string.IsNullOrEmpty(camera.Label) ? camera.Id : camera.Label,
                camera.Id, "▷", ResourceBrush("AxisZBrush"));
            AddInfo(EditorText.T("editor.info.node"), string.IsNullOrEmpty(camera.Node) ? "—" : camera.Node);
            AddInfo(EditorText.T("editor.info.primaryCamera"), EditorText.T(camera.Primary == true
                ? "editor.info.yes"
                : "editor.info.no"));

            AddSection(EditorText.T("editor.section.camera"), "CAMERA");
            var label = CreateTextBox(camera.Label ?? string.Empty, false, 26);
            AddField(EditorText.T("editor.field.displayName"), label);

            bool hasPose = camera.Pos != null && camera.LookAt != null;
            TextBox[] position = null;
            TextBox[] lookAt = null;
            if (hasPose)
            {
                AddVectorField(EditorText.T("editor.field.positionMeters"), Copy(camera.Pos, 0f), 0f, out position);
                AddVectorField(EditorText.T("editor.field.lookAtMeters"), Copy(camera.LookAt, 0f), 0f, out lookAt);
            }
            else
            {
                AddCaptionText(EditorText.T("editor.caption.cameraFollowsNode"));
            }

            var fov = CreateTextBox(camera.FovDeg.HasValue ? FormatNumber(camera.FovDeg.Value) : string.Empty, false, 26);
            AddField(EditorText.T("editor.field.verticalFov"), fov, EditorText.T("editor.caption.fovHint"));

            var role = new ComboBox
            {
                Style = AppStyle("AppComboBox"),
                Height = 26,
                FontSize = 10.5,
                MaxDropDownHeight = 240
            };
            var defaultRole = new ComboBoxItem { Content = EditorText.T("editor.role.default"), Tag = string.Empty };
            role.Items.Add(defaultRole);
            role.SelectedItem = defaultRole;
            foreach (string name in CameraRoles.All)
            {
                var item = new ComboBoxItem { Content = CameraRoleLabel(name), Tag = name };
                role.Items.Add(item);
                if (string.Equals(name, camera.Role, StringComparison.Ordinal)) role.SelectedItem = item;
            }
            AddField(EditorText.T("editor.field.cameraRole"), role, EditorText.T("editor.caption.cameraRoleHint"));

            var primary = AddSwitchField(EditorText.T("editor.field.setPrimary"), camera.Primary == true,
                EditorText.T("editor.caption.primaryHint"));

            AddSection(EditorText.T("editor.section.approachAnchor"), "APPROACH");
            var approach = AddSwitchField(EditorText.T("editor.field.enableApproachAnchor"),
                camera.ApproachAnchor != null, EditorText.T("editor.caption.approachHint"));
            AddVectorField(EditorText.T("editor.field.positionMeters"),
                Copy(camera.ApproachAnchor == null ? null : camera.ApproachAnchor.Pos, 0f), 0f, out var approachPosition);
            var approachFacing = AddFacingFields(camera.ApproachAnchor == null ? null : camera.ApproachAnchor.Facing);

            var apply = CreateActionButton(EditorText.T("editor.action.applyCamera"), "PrimaryButton", null);
            apply.Click += (s, e) =>
            {
                float[] pos = null;
                float[] look = null;
                if (hasPose)
                {
                    if (!TryReadVector(position, EditorText.T("editor.field.positionMeters"), out pos)) return;
                    if (!TryReadVector(lookAt, EditorText.T("editor.field.lookAtMeters"), out look)) return;
                    if (Math.Abs(pos[0] - look[0]) < 0.0001f &&
                        Math.Abs(pos[1] - look[1]) < 0.0001f &&
                        Math.Abs(pos[2] - look[2]) < 0.0001f)
                    {
                        ShowToast(EditorText.T("editor.toast.lookAtCoincides"));
                        return;
                    }
                }

                double? fovValue;
                if (!TryParseOptionalDouble(fov.Text, out fovValue)) return;

                ApproachAnchorDef approachValue = null;
                if (approach.IsChecked == true)
                {
                    if (!TryReadVector(approachPosition, EditorText.T("editor.field.positionMeters"), out var approachPos)) return;
                    if (!TryReadFacing(approachFacing, out var approachFacingValue)) return;
                    approachValue = new ApproachAnchorDef { Pos = approachPos, Facing = approachFacingValue };
                }

                var roleItem = role.SelectedItem as ComboBoxItem;
                string roleValue = roleItem == null ? null : roleItem.Tag as string;

                ExecuteCommand(new SetCamera(new CameraDef
                {
                    Id = camera.Id,
                    Label = string.IsNullOrWhiteSpace(label.Text) ? null : label.Text.Trim(),
                    Node = camera.Node,
                    Pos = pos,
                    LookAt = look,
                    FovDeg = fovValue,
                    Primary = primary.IsChecked == true,
                    Role = string.IsNullOrEmpty(roleValue) ? null : roleValue,
                    ApproachAnchor = approachValue
                }), EditorText.T("editor.toast.cameraUpdated"));
            };

            var preview = CreateActionButton(EditorText.T("editor.action.previewInViewport"), "SecondaryButton",
                (s, e) => SelectPreviewCamera(camera.Id));
            preview.IsEnabled = hasPose;
            if (!hasPose) preview.ToolTip = EditorText.T("editor.toast.cameraFollowsNodeNoPreview");
            AddButtonRow(apply, preview);
        }

        private sealed class CueTriggerControls
        {
            public ComboBox On;
            public TextBox Segment;
            public ComboBox Gaze;
            public TextBox State;
        }

        private void BuildPerformanceInspector(PerformanceDef performance)
        {
            AddInspectorHeader(EditorText.T("editor.type.performance"), performance.Id,
                PerformanceMatchSummary(performance), "◈", ResourceBrush("AccentBrush"));
            AddInfo(EditorText.T("editor.info.id"), performance.Id);

            var match = performance.Match ?? new PerformanceMatchDef();
            AddSection(EditorText.T("editor.section.performanceMatch"), "MATCH");
            var verb = CreateTextBox(match.Verb ?? string.Empty, false, 26);
            AddField(EditorText.T("editor.field.matchVerb"), verb, EditorText.T("editor.caption.matchVerbHint"));

            var objectCombo = new ComboBox
            {
                Style = AppStyle("AppComboBox"),
                Height = 26,
                FontSize = 10.5,
                MaxDropDownHeight = 240
            };
            var anyObject = new ComboBoxItem { Content = EditorText.T("editor.value.anyObject"), Tag = string.Empty };
            objectCombo.Items.Add(anyObject);
            objectCombo.SelectedItem = anyObject;
            foreach (var candidate in _document.Room.Objects ?? new List<ObjectDef>())
            {
                if (candidate == null || string.IsNullOrEmpty(candidate.Id)) continue;
                var item = new ComboBoxItem
                {
                    Content = string.IsNullOrEmpty(candidate.Label) ? candidate.Id : candidate.Label,
                    Tag = candidate.Id
                };
                objectCombo.Items.Add(item);
                if (string.Equals(candidate.Id, match.Object, StringComparison.Ordinal)) objectCombo.SelectedItem = item;
            }
            // A stale reference (hand-edited JSON) stays visible instead of being silently dropped.
            if (!string.IsNullOrEmpty(match.Object) && objectCombo.SelectedItem == anyObject)
            {
                var stale = new ComboBoxItem { Content = match.Object, Tag = match.Object };
                objectCombo.Items.Add(stale);
                objectCombo.SelectedItem = stale;
            }
            AddField(EditorText.T("editor.field.matchObject"), objectCombo, EditorText.T("editor.caption.matchObjectHint"));

            var anchor = CreateTextBox(match.Anchor ?? string.Empty, false, 26);
            AddField(EditorText.T("editor.field.matchAnchor"), anchor, EditorText.T("editor.caption.matchAnchorHint"));

            AddSection(EditorText.T("editor.section.matchPreview"), "SELECTION");
            AddCaptionText(EditorText.T("editor.caption.matchPreviewHint"));
            AddInfo(EditorText.T("editor.info.condition"), PerformanceMatchSummary(performance));
            AddInfo(EditorText.T("editor.info.specificity"), MatchSpecificityLabel(match));
            AddInfo(EditorText.T("editor.info.selectedPerformance"), MatchSelectionLabel(performance));

            var body = performance.Body ?? new PerformanceBodyDef();
            AddSection(EditorText.T("editor.section.performanceBody"), "BODY");
            var clip = CreateTextBox(body.Clip ?? string.Empty, false, 26);
            AddField(EditorText.T("editor.field.bodyClip"), clip, EditorText.T("editor.caption.bodyClipHint"));
            var loop = AddSwitchField(EditorText.T("editor.field.loop"), body.Loop == true,
                EditorText.T("editor.caption.loopHint"));

            AddSection(EditorText.T("editor.section.performanceExpression"), "FACE");
            AddCaptionText(EditorText.T("editor.caption.expressionHint"));
            var expression = performance.Expression ?? new PerformanceExpressionDef();
            var expressionCombo = new ComboBox
            {
                Style = AppStyle("AppComboBox"),
                Height = 26,
                FontSize = 10.5,
                MaxDropDownHeight = 240
            };
            var noExpression = new ComboBoxItem { Content = EditorText.T("editor.value.noExpression"), Tag = string.Empty };
            expressionCombo.Items.Add(noExpression);
            ComboBoxItem customExpression = null;
            ComboBoxItem selectedExpression = noExpression;
            string authoredName = (expression.Name ?? string.Empty).Trim();
            foreach (string preset in FacialExpressions.Presets)
            {
                var item = new ComboBoxItem { Content = ExpressionPresetLabel(preset), Tag = preset };
                expressionCombo.Items.Add(item);
                if (string.Equals(preset, authoredName, StringComparison.OrdinalIgnoreCase))
                    selectedExpression = item;
            }
            customExpression = new ComboBoxItem
            {
                Content = EditorText.T("editor.value.customExpression"),
                Tag = "custom"
            };
            expressionCombo.Items.Add(customExpression);
            string customName = string.Empty;
            if (selectedExpression == noExpression && authoredName.Length > 0)
            {
                // A hand-edited or custom shape key stays editable instead of being silently dropped.
                selectedExpression = customExpression;
                customName = authoredName;
            }
            expressionCombo.SelectedItem = selectedExpression;
            AddField(EditorText.T("editor.field.expressionPreset"), expressionCombo, null);
            var expressionCustom = CreateTextBox(customName, false, 26);
            AddField(EditorText.T("editor.field.expressionCustom"), expressionCustom, null);
            var expressionWeight = CreateTextBox(
                expression.Weight.HasValue ? FormatNumber(expression.Weight.Value) : string.Empty, false, 26);
            AddField(EditorText.T("editor.field.expressionWeight"), expressionWeight,
                EditorText.T("editor.caption.expressionWeightHint"));

            AddSection(EditorText.T("editor.section.performanceProps"), "PROPS");
            AddCaptionText(EditorText.T("editor.caption.propsHint"));
            var propsHost = new StackPanel();
            CurrentCardBody.Children.Add(propsHost);
            var propRows = new List<PropRowControls>();
            Action<PropClipDef> addPropRow = source => propRows.Add(AddPropRow(propsHost, source));
            foreach (var prop in performance.Props ?? new List<PropClipDef>())
                if (prop != null) addPropRow(prop);
            var addProp = CreateActionButton(EditorText.T("editor.action.addProp"), "GhostButton", null);
            addProp.Click += (s, e) => addPropRow(null);
            AddButtonRow(addProp);

            AddSection(EditorText.T("editor.section.performanceMicro"), "MICRO");
            AddCaptionText(EditorText.T("editor.caption.microHint"));
            var microHost = new StackPanel();
            CurrentCardBody.Children.Add(microHost);
            var microRows = new List<MicroRowControls>();
            Action<MicroActionDef> addMicroRow = source => microRows.Add(AddMicroRow(microHost, source));
            foreach (var action in performance.Micro ?? new List<MicroActionDef>())
                if (action != null) addMicroRow(action);
            var addMicro = CreateActionButton(EditorText.T("editor.action.addMicro"), "GhostButton", null);
            addMicro.Click += (s, e) => addMicroRow(null);
            AddButtonRow(addMicro);

            AddSection(EditorText.T("editor.section.performanceSounds"), "SOUNDS");
            AddCaptionText(EditorText.T("editor.caption.soundsHint"));
            var soundsHost = new StackPanel();
            CurrentCardBody.Children.Add(soundsHost);
            var soundRows = new List<SoundRowControls>();
            Action<SoundCueDef> addSoundRow = source => soundRows.Add(AddSoundRow(soundsHost, source));
            foreach (var sound in performance.Sounds ?? new List<SoundCueDef>())
                if (sound != null) addSoundRow(sound);
            var addSound = CreateActionButton(EditorText.T("editor.action.addSound"), "GhostButton", null);
            addSound.Click += (s, e) => addSoundRow(null);
            AddButtonRow(addSound);

            var apply = CreateActionButton(EditorText.T("editor.action.applyPerformance"), "PrimaryButton", null);
            apply.Click += (s, e) =>
            {
                var selected = objectCombo.SelectedItem as ComboBoxItem;
                string objectId = selected == null ? null : selected.Tag as string;
                string anchorText = (anchor.Text ?? string.Empty).Trim();

                var expressionItem = expressionCombo.SelectedItem as ComboBoxItem;
                string expressionTag = expressionItem == null ? null : expressionItem.Tag as string;
                string expressionName = null;
                if (string.Equals(expressionTag, "custom", StringComparison.Ordinal))
                {
                    expressionName = (expressionCustom.Text ?? string.Empty).Trim();
                    if (expressionName.Length == 0)
                    {
                        ShowToast(EditorText.T("editor.toast.expressionRequired"));
                        return;
                    }
                }
                else if (!string.IsNullOrEmpty(expressionTag))
                {
                    expressionName = expressionTag;
                }
                double? expressionWeightValue;
                if (!TryParseOptionalNumber(expressionWeight.Text, "editor.toast.performanceNumberInvalid",
                    out expressionWeightValue)) return;
                if (expressionWeightValue.HasValue &&
                    (expressionWeightValue.Value < 0.0 || expressionWeightValue.Value > 1.0))
                {
                    ShowToast(EditorText.T("editor.toast.expressionWeightInvalid"));
                    return;
                }

                var props = new List<PropClipDef>();
                foreach (var row in propRows)
                {
                    if (row.Removed) continue;
                    var subject = row.Object.SelectedItem as ComboBoxItem;
                    string propObject = subject == null ? null : subject.Tag as string;
                    string propClip = (row.Clip.Text ?? string.Empty).Trim();
                    bool untouched = string.IsNullOrEmpty(propObject) && propClip.Length == 0
                        && string.IsNullOrWhiteSpace(row.Start.Text) && string.IsNullOrWhiteSpace(row.End.Text);
                    if (untouched) continue;
                    if (string.IsNullOrEmpty(propObject))
                    {
                        ShowToast(EditorText.T("editor.toast.propObjectRequired"));
                        return;
                    }
                    double? startValue;
                    double? endValue;
                    if (!TryParseOptionalNumber(row.Start.Text, "editor.toast.performanceNumberInvalid", out startValue)) return;
                    if (!TryParseOptionalNumber(row.End.Text, "editor.toast.performanceNumberInvalid", out endValue)) return;
                    props.Add(new PropClipDef
                    {
                        Object = propObject,
                        Clip = propClip.Length == 0 ? null : propClip,
                        Start = startValue,
                        End = endValue
                    });
                }

                var micro = new List<MicroActionDef>();
                foreach (var row in microRows)
                {
                    if (row.Removed) continue;
                    string microClip = (row.Clip.Text ?? string.Empty).Trim();
                    if (microClip.Length == 0) continue;
                    var atItem = row.At.SelectedItem as ComboBoxItem;
                    micro.Add(new MicroActionDef
                    {
                        Clip = microClip,
                        At = atItem == null ? MicroActionPhases.Early : atItem.Tag as string
                    });
                }

                var sounds = new List<SoundCueDef>();
                foreach (var row in soundRows)
                {
                    if (row.Removed) continue;
                    string soundClip = (row.Clip.Text ?? string.Empty).Trim();
                    string detailText = (row.Detail.Text ?? string.Empty).Trim();
                    string volumeText = (row.Volume.Text ?? string.Empty).Trim();
                    if (soundClip.Length == 0 && detailText.Length == 0 && volumeText.Length == 0) continue;

                    var kindItem = row.Kind.SelectedItem as ComboBoxItem;
                    string kind = kindItem == null ? null : kindItem.Tag as string;
                    string on;
                    if (string.Equals(kind, "micro", StringComparison.Ordinal)
                        || string.Equals(kind, "state", StringComparison.Ordinal))
                    {
                        if (detailText.Length == 0)
                        {
                            ShowToast(EditorText.T("editor.toast.soundTriggerRequired"));
                            return;
                        }
                        on = kind + ":" + detailText;
                    }
                    else
                    {
                        on = kind;
                    }

                    double? volumeValue;
                    if (!TryParseOptionalNumber(row.Volume.Text, "editor.toast.performanceNumberInvalid", out volumeValue)) return;
                    sounds.Add(new SoundCueDef
                    {
                        On = on,
                        Clip = soundClip.Length == 0 ? null : soundClip,
                        Volume = volumeValue,
                        Loop = row.Loop.IsChecked == true ? (bool?)true : null,
                        Spatial = row.Spatial.IsChecked == true ? (bool?)true : null
                    });
                }

                ExecuteCommand(new SetPerformance(new PerformanceDef
                {
                    Id = performance.Id,
                    Match = new PerformanceMatchDef
                    {
                        Verb = (verb.Text ?? string.Empty).Trim(),
                        Object = string.IsNullOrEmpty(objectId) ? null : objectId,
                        Anchor = anchorText.Length == 0 ? null : anchorText
                    },
                    Body = new PerformanceBodyDef
                    {
                        Clip = (clip.Text ?? string.Empty).Trim(),
                        Loop = loop.IsChecked == true ? (bool?)true : null
                    },
                    Expression = expressionName == null ? null : new PerformanceExpressionDef
                    {
                        Name = expressionName,
                        Weight = expressionWeightValue
                    },
                    Props = props.Count == 0 ? null : props,
                    Micro = micro.Count == 0 ? null : micro,
                    Sounds = sounds.Count == 0 ? null : sounds
                }), EditorText.T("editor.toast.performanceUpdated"));
            };
            var delete = CreateActionButton(EditorText.T("editor.action.deletePerformance"), "SecondaryButton",
                (s, e) => ExecuteCommand(new RemovePerformance(performance.Id), EditorText.T("editor.toast.performanceDeleted")));
            AddButtonRow(apply, delete);
        }

        private sealed class PropRowControls
        {
            public Border Container;
            public ComboBox Object;
            public TextBox Clip;
            public TextBox Start;
            public TextBox End;
            public bool Removed;
        }

        private sealed class MicroRowControls
        {
            public Border Container;
            public ComboBox At;
            public TextBox Clip;
            public bool Removed;
        }

        private sealed class SoundRowControls
        {
            public Border Container;
            public ComboBox Kind;
            public TextBox Detail;
            public TextBox Clip;
            public TextBox Volume;
            public CheckBox Loop;
            public CheckBox Spatial;
            public bool Removed;
        }

        private PropRowControls AddPropRow(StackPanel host, PropClipDef source)
        {
            var row = new PropRowControls();
            var content = new StackPanel();

            var head = new Grid();
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Object = CreateSubjectCombo(source == null ? null : source.Object, true);
            var subjectCell = new StackPanel();
            subjectCell.Children.Add(RowLabel(EditorText.T("editor.field.propObject")));
            subjectCell.Children.Add(row.Object);
            head.Children.Add(subjectCell);
            var remove = CreateRowRemoveButton();
            remove.Click += (s, e) => { row.Removed = true; host.Children.Remove(row.Container); };
            Grid.SetColumn(remove, 1);
            head.Children.Add(remove);
            content.Children.Add(head);

            row.Clip = CreateTextBox(source == null ? string.Empty : source.Clip ?? string.Empty, false, 26);
            AddInlineField(content, EditorText.T("editor.field.propClip"), row.Clip, new Thickness(0, 6, 0, 0));

            var range = new Grid { Margin = new Thickness(0, 6, 0, 0) };
            range.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            range.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.Start = CreateTextBox(
                source != null && source.Start.HasValue ? FormatNumber(source.Start.Value) : string.Empty, false, 26);
            row.End = CreateTextBox(
                source != null && source.End.HasValue ? FormatNumber(source.End.Value) : string.Empty, false, 26);
            AddInlineField(range, 0, EditorText.T("editor.field.propStart"), row.Start);
            AddInlineField(range, 1, EditorText.T("editor.field.propEnd"), row.End);
            content.Children.Add(range);

            row.Container = CreateRowBorder(content);
            host.Children.Add(row.Container);
            return row;
        }

        private MicroRowControls AddMicroRow(StackPanel host, MicroActionDef source)
        {
            var row = new MicroRowControls();
            var content = new StackPanel();

            var head = new Grid();
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.At = new ComboBox
            {
                Style = AppStyle("AppComboBox"),
                Height = 26,
                FontSize = 10.5,
                MaxDropDownHeight = 240
            };
            ComboBoxItem chosen = null;
            foreach (string phase in MicroActionPhases.All)
            {
                var item = new ComboBoxItem { Content = MicroPhaseLabel(phase), Tag = phase };
                row.At.Items.Add(item);
                if (string.Equals(phase, source == null ? MicroActionPhases.Early : source.At, StringComparison.Ordinal))
                    chosen = item;
            }
            if (chosen == null && source != null && !string.IsNullOrEmpty(source.At))
            {
                // Keep an unrecognised phase visible instead of silently rewriting it.
                chosen = new ComboBoxItem { Content = source.At, Tag = source.At };
                row.At.Items.Add(chosen);
            }
            row.At.SelectedItem = chosen ?? row.At.Items[0];
            var phaseCell = new StackPanel();
            phaseCell.Children.Add(RowLabel(EditorText.T("editor.field.microAt")));
            phaseCell.Children.Add(row.At);
            head.Children.Add(phaseCell);
            var remove = CreateRowRemoveButton();
            remove.Click += (s, e) => { row.Removed = true; host.Children.Remove(row.Container); };
            Grid.SetColumn(remove, 1);
            head.Children.Add(remove);
            content.Children.Add(head);

            row.Clip = CreateTextBox(source == null ? string.Empty : source.Clip ?? string.Empty, false, 26);
            AddInlineField(content, EditorText.T("editor.field.microClip"), row.Clip, new Thickness(0, 6, 0, 0));

            row.Container = CreateRowBorder(content);
            host.Children.Add(row.Container);
            return row;
        }

        private SoundRowControls AddSoundRow(StackPanel host, SoundCueDef source)
        {
            var row = new SoundRowControls();
            var content = new StackPanel();

            string kind = "start";
            string detail = string.Empty;
            string on = source == null ? null : source.On;
            if (!string.IsNullOrEmpty(on))
            {
                if (on.StartsWith("micro:", StringComparison.Ordinal))
                {
                    kind = "micro";
                    detail = on.Substring("micro:".Length);
                }
                else if (on.StartsWith("state:", StringComparison.Ordinal))
                {
                    kind = "state";
                    detail = on.Substring("state:".Length);
                }
                else
                {
                    kind = on;
                }
            }

            var head = new Grid();
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Kind = new ComboBox
            {
                Style = AppStyle("AppComboBox"),
                Height = 26,
                FontSize = 10.5,
                MaxDropDownHeight = 240
            };
            ComboBoxItem chosen = null;
            foreach (string name in new[] { "start", "end", "gaze", "micro", "state" })
            {
                var item = new ComboBoxItem { Content = SoundKindLabel(name), Tag = name };
                row.Kind.Items.Add(item);
                if (string.Equals(name, kind, StringComparison.Ordinal)) chosen = item;
            }
            if (chosen == null)
            {
                // Preserve an unrecognised trigger such as a hand-edited value.
                chosen = new ComboBoxItem { Content = kind, Tag = kind };
                row.Kind.Items.Add(chosen);
            }
            row.Kind.SelectedItem = chosen;
            var kindCell = new StackPanel();
            kindCell.Children.Add(RowLabel(EditorText.T("editor.field.soundTrigger")));
            kindCell.Children.Add(row.Kind);
            head.Children.Add(kindCell);
            var remove = CreateRowRemoveButton();
            remove.Click += (s, e) => { row.Removed = true; host.Children.Remove(row.Container); };
            Grid.SetColumn(remove, 1);
            head.Children.Add(remove);
            content.Children.Add(head);

            row.Detail = CreateTextBox(detail, false, 26);
            AddInlineField(content, EditorText.T("editor.field.soundTriggerDetail"), row.Detail, new Thickness(0, 6, 0, 0));
            Action syncDetail = () =>
            {
                string selectedKind = (row.Kind.SelectedItem as ComboBoxItem) == null
                    ? null
                    : (row.Kind.SelectedItem as ComboBoxItem).Tag as string;
                row.Detail.IsEnabled = string.Equals(selectedKind, "micro", StringComparison.Ordinal)
                    || string.Equals(selectedKind, "state", StringComparison.Ordinal);
            };
            row.Kind.SelectionChanged += (s, e) => syncDetail();
            syncDetail();

            row.Clip = CreateTextBox(source == null ? string.Empty : source.Clip ?? string.Empty, false, 26);
            AddInlineField(content, EditorText.T("editor.field.soundClip"), row.Clip, new Thickness(0, 6, 0, 0));
            row.Volume = CreateTextBox(
                source != null && source.Volume.HasValue ? FormatNumber(source.Volume.Value) : string.Empty, false, 26);
            AddInlineField(content, EditorText.T("editor.field.soundVolume"), row.Volume, new Thickness(0, 6, 0, 0));

            var switches = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 7, 0, 0) };
            CheckBox loopCheck;
            CheckBox spatialCheck;
            AddRowSwitch(switches, EditorText.T("editor.field.soundLoop"), source != null && source.Loop == true, out loopCheck);
            AddRowSwitch(switches, EditorText.T("editor.field.soundSpatial"), source != null && source.Spatial == true, out spatialCheck);
            row.Loop = loopCheck;
            row.Spatial = spatialCheck;
            content.Children.Add(switches);

            row.Container = CreateRowBorder(content);
            host.Children.Add(row.Container);
            return row;
        }

        private ComboBox CreateSubjectCombo(string selected, bool includeReserved)
        {
            var combo = new ComboBox
            {
                Style = AppStyle("AppComboBox"),
                Height = 26,
                FontSize = 10.5,
                MaxDropDownHeight = 240
            };
            var none = new ComboBoxItem { Content = "—", Tag = string.Empty };
            combo.Items.Add(none);
            combo.SelectedItem = none;
            bool found = false;
            foreach (var candidate in _document.Room.Objects ?? new List<ObjectDef>())
            {
                if (candidate == null || string.IsNullOrEmpty(candidate.Id)) continue;
                var item = new ComboBoxItem
                {
                    Content = string.IsNullOrEmpty(candidate.Label) ? candidate.Id : candidate.Label,
                    Tag = candidate.Id
                };
                combo.Items.Add(item);
                if (string.Equals(candidate.Id, selected, StringComparison.Ordinal))
                {
                    combo.SelectedItem = item;
                    found = true;
                }
            }
            if (includeReserved)
            {
                foreach (string reserved in new[] { "observer", "camera" })
                {
                    var item = new ComboBoxItem
                    {
                        Content = EditorText.T("editor.gaze." + reserved),
                        Tag = reserved
                    };
                    combo.Items.Add(item);
                    if (string.Equals(selected, reserved, StringComparison.Ordinal))
                    {
                        combo.SelectedItem = item;
                        found = true;
                    }
                }
            }
            if (!string.IsNullOrEmpty(selected) && !found)
            {
                var stale = new ComboBoxItem { Content = selected, Tag = selected };
                combo.Items.Add(stale);
                combo.SelectedItem = stale;
            }
            return combo;
        }

        private Button CreateRowRemoveButton()
        {
            var remove = CreateActionButton(EditorText.T("editor.action.remove"), "GhostButton", null);
            remove.Height = 22;
            remove.FontSize = 9.5;
            remove.Padding = new Thickness(6, 0, 6, 0);
            remove.Margin = new Thickness(6, 0, 0, 0);
            remove.VerticalAlignment = VerticalAlignment.Center;
            return remove;
        }

        private Border CreateRowBorder(FrameworkElement content)
        {
            return new Border
            {
                Background = ResourceBrush("EditorFieldBrush"),
                BorderBrush = ResourceBrush("EditorBorderSoftBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(7, 6, 7, 6),
                Margin = new Thickness(0, 0, 0, 5),
                Child = content
            };
        }

        private void AddInlineField(StackPanel parent, string label, FrameworkElement editor, Thickness margin)
        {
            var cell = new StackPanel { Margin = margin };
            cell.Children.Add(RowLabel(label));
            cell.Children.Add(editor);
            parent.Children.Add(cell);
        }

        private void AddInlineField(Grid parent, int column, string label, FrameworkElement editor)
        {
            var cell = new StackPanel { Margin = new Thickness(column == 0 ? 0 : 4, 0, column == 0 ? 4 : 0, 0) };
            cell.Children.Add(RowLabel(label));
            cell.Children.Add(editor);
            Grid.SetColumn(cell, column);
            parent.Children.Add(cell);
        }

        private TextBlock RowLabel(string text)
        {
            return new TextBlock
            {
                Text = text,
                FontSize = 8.5,
                Foreground = ResourceBrush("FaintBrush"),
                Margin = new Thickness(1, 0, 0, 2)
            };
        }

        private void AddRowSwitch(StackPanel parent, string label, bool isChecked, out CheckBox check)
        {
            var cell = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 14, 0)
            };
            cell.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 9.5,
                Foreground = ResourceBrush("MutedBrush"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 5, 0)
            });
            check = new CheckBox
            {
                Style = AppStyle("Switch"),
                IsChecked = isChecked,
                VerticalAlignment = VerticalAlignment.Center
            };
            cell.Children.Add(check);
            parent.Children.Add(cell);
        }

        private static string MicroPhaseLabel(string phase)
        {
            if (string.Equals(phase, MicroActionPhases.Early, StringComparison.Ordinal)) return EditorText.T("editor.micro.early");
            if (string.Equals(phase, MicroActionPhases.Mid, StringComparison.Ordinal)) return EditorText.T("editor.micro.mid");
            if (string.Equals(phase, MicroActionPhases.Late, StringComparison.Ordinal)) return EditorText.T("editor.micro.late");
            return phase;
        }

        private static string SoundKindLabel(string kind)
        {
            if (string.Equals(kind, "start", StringComparison.Ordinal)) return EditorText.T("editor.sound.kind.start");
            if (string.Equals(kind, "end", StringComparison.Ordinal)) return EditorText.T("editor.sound.kind.end");
            if (string.Equals(kind, "gaze", StringComparison.Ordinal)) return EditorText.T("editor.sound.kind.gaze");
            if (string.Equals(kind, "micro", StringComparison.Ordinal)) return EditorText.T("editor.sound.kind.micro");
            if (string.Equals(kind, "state", StringComparison.Ordinal)) return EditorText.T("editor.sound.kind.state");
            return kind;
        }

        private void BuildCueInspector(CueDef cue)
        {
            AddInspectorHeader(EditorText.T("editor.type.cue"), cue.Id, CueSummary(cue),
                "▸", ResourceBrush("WarningBrush"));
            AddInfo(EditorText.T("editor.info.id"), cue.Id);

            AddSection(EditorText.T("editor.section.cueTrigger"), "TRIGGER");
            var on = new ComboBox
            {
                Style = AppStyle("AppComboBox"),
                Height = 26,
                FontSize = 10.5,
                MaxDropDownHeight = 240
            };
            ComboBoxItem chosenEvent = null;
            foreach (string name in CueEvents.All)
            {
                var item = new ComboBoxItem { Content = CueEventLabel(name), Tag = name };
                on.Items.Add(item);
                if (string.Equals(name, cue.On, StringComparison.Ordinal)) chosenEvent = item;
            }
            if (chosenEvent == null && !string.IsNullOrEmpty(cue.On))
            {
                // Keep an unrecognised event visible so applying does not silently rewrite it.
                chosenEvent = new ComboBoxItem { Content = cue.On, Tag = cue.On };
                on.Items.Add(chosenEvent);
            }
            on.SelectedItem = chosenEvent ?? on.Items[0];
            AddField(EditorText.T("editor.field.cueOn"), on, EditorText.T("editor.caption.cueOnHint"));

            var segment = CreateTextBox(cue.Segment ?? string.Empty, false, 26);
            AddField(EditorText.T("editor.field.cueSegment"), segment, EditorText.T("editor.caption.cueSegmentHint"));

            var gaze = new ComboBox
            {
                Style = AppStyle("AppComboBox"),
                Height = 26,
                FontSize = 10.5,
                MaxDropDownHeight = 240
            };
            var gazeItems = new List<ComboBoxItem>
            {
                new ComboBoxItem { Content = EditorText.T("editor.gaze.observer"), Tag = "observer" },
                new ComboBoxItem { Content = EditorText.T("editor.gaze.camera"), Tag = "camera" },
                new ComboBoxItem { Content = EditorText.T("editor.gaze.away"), Tag = "away" }
            };
            foreach (var candidate in _document.Room.Objects ?? new List<ObjectDef>())
            {
                if (candidate == null || string.IsNullOrEmpty(candidate.Id)) continue;
                gazeItems.Add(new ComboBoxItem
                {
                    Content = string.IsNullOrEmpty(candidate.Label) ? candidate.Id : candidate.Label,
                    Tag = candidate.Id
                });
            }
            foreach (var item in gazeItems) gaze.Items.Add(item);
            gaze.SelectedItem = gazeItems[0];
            foreach (var item in gazeItems)
                if (string.Equals(item.Tag as string, cue.Gaze, StringComparison.Ordinal)) gaze.SelectedItem = item;
            if (!string.IsNullOrEmpty(cue.Gaze) && !string.Equals((gaze.SelectedItem as ComboBoxItem)?.Tag as string, cue.Gaze, StringComparison.Ordinal))
            {
                var stale = new ComboBoxItem { Content = cue.Gaze, Tag = cue.Gaze };
                gaze.Items.Add(stale);
                gaze.SelectedItem = stale;
            }
            AddField(EditorText.T("editor.field.cueGaze"), gaze, EditorText.T("editor.caption.cueGazeHint"));

            var state = CreateTextBox(cue.State ?? string.Empty, false, 26);
            AddField(EditorText.T("editor.field.cueState"), state, EditorText.T("editor.caption.cueStateHint"));

            AddSection(EditorText.T("editor.section.cueShot"), "SHOT");
            var cameraCombo = new ComboBox
            {
                Style = AppStyle("AppComboBox"),
                Height = 26,
                FontSize = 10.5,
                MaxDropDownHeight = 240
            };
            foreach (var candidate in _document.Room.Cameras ?? new List<CameraDef>())
            {
                if (candidate == null || string.IsNullOrEmpty(candidate.Id)) continue;
                var item = new ComboBoxItem
                {
                    Content = string.IsNullOrEmpty(candidate.Label) ? candidate.Id : candidate.Label,
                    Tag = candidate.Id
                };
                cameraCombo.Items.Add(item);
                if (string.Equals(candidate.Id, cue.Camera, StringComparison.Ordinal)) cameraCombo.SelectedItem = item;
            }
            if (!string.IsNullOrEmpty(cue.Camera) && cameraCombo.SelectedItem == null)
            {
                var stale = new ComboBoxItem { Content = cue.Camera, Tag = cue.Camera };
                cameraCombo.Items.Add(stale);
                cameraCombo.SelectedItem = stale;
            }
            else if (cameraCombo.SelectedItem == null && cameraCombo.Items.Count > 0)
            {
                cameraCombo.SelectedIndex = 0;
            }
            AddField(EditorText.T("editor.field.cueCamera"), cameraCombo);

            var priority = CreateTextBox(cue.Priority.HasValue
                ? cue.Priority.Value.ToString(CultureInfo.InvariantCulture)
                : string.Empty, false, 26);
            AddField(EditorText.T("editor.field.cuePriority"), priority, EditorText.T("editor.caption.cuePriorityHint"));
            var hold = CreateTextBox(cue.HoldS.HasValue ? FormatNumber(cue.HoldS.Value) : string.Empty, false, 26);
            AddField(EditorText.T("editor.field.cueHold"), hold, EditorText.T("editor.caption.cueHoldHint"));
            var minDwell = CreateTextBox(cue.MinDwellS.HasValue ? FormatNumber(cue.MinDwellS.Value) : string.Empty, false, 26);
            AddField(EditorText.T("editor.field.cueMinDwell"), minDwell, EditorText.T("editor.caption.cueMinDwellHint"));

            var triggerControls = new CueTriggerControls { On = on, Segment = segment, Gaze = gaze, State = state };
            on.SelectionChanged += (s, e) => SyncCueTriggerControls(triggerControls);
            SyncCueTriggerControls(triggerControls);

            var apply = CreateActionButton(EditorText.T("editor.action.applyCue"), "PrimaryButton", null);
            apply.Click += (s, e) =>
            {
                var cameraItem = cameraCombo.SelectedItem as ComboBoxItem;
                string cameraId = cameraItem == null ? null : cameraItem.Tag as string;
                if (string.IsNullOrEmpty(cameraId))
                {
                    ShowToast(EditorText.T("editor.toast.cueCameraRequired"));
                    return;
                }

                int? priorityValue = null;
                if (!string.IsNullOrWhiteSpace(priority.Text))
                {
                    int parsed;
                    if (!int.TryParse(priority.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed))
                    {
                        ShowToast(EditorText.T("editor.toast.cuePriorityInvalid"));
                        return;
                    }
                    priorityValue = parsed;
                }

                double? holdValue;
                if (!TryParseOptionalNumber(hold.Text, "editor.toast.cueSecondsInvalid", out holdValue)) return;
                double? minDwellValue;
                if (!TryParseOptionalNumber(minDwell.Text, "editor.toast.cueSecondsInvalid", out minDwellValue)) return;

                var eventItem = on.SelectedItem as ComboBoxItem;
                string eventName = eventItem == null ? null : eventItem.Tag as string;
                string segmentValue = null;
                string gazeValue = null;
                string stateValue = null;
                if (string.Equals(eventName, CueEvents.SegmentStarted, StringComparison.Ordinal)
                    || string.Equals(eventName, CueEvents.SegmentFinished, StringComparison.Ordinal))
                {
                    string text = (segment.Text ?? string.Empty).Trim();
                    segmentValue = text.Length == 0 ? null : text;
                }
                else if (string.Equals(eventName, CueEvents.GazeChanged, StringComparison.Ordinal))
                {
                    var gazeItem = gaze.SelectedItem as ComboBoxItem;
                    gazeValue = gazeItem == null ? null : gazeItem.Tag as string;
                }
                else if (string.Equals(eventName, CueEvents.StateChanged, StringComparison.Ordinal))
                {
                    string text = (state.Text ?? string.Empty).Trim();
                    stateValue = text.Length == 0 ? null : text;
                }

                ExecuteCommand(new SetCue(new CueDef
                {
                    Id = cue.Id,
                    On = eventName,
                    Segment = segmentValue,
                    Gaze = gazeValue,
                    State = stateValue,
                    Camera = cameraId,
                    Priority = priorityValue,
                    HoldS = holdValue,
                    MinDwellS = minDwellValue
                }), EditorText.T("editor.toast.cueUpdated"));
            };
            var delete = CreateActionButton(EditorText.T("editor.action.deleteCue"), "SecondaryButton",
                (s, e) => ExecuteCommand(new RemoveCue(cue.Id), EditorText.T("editor.toast.cueDeleted")));
            AddButtonRow(apply, delete);
        }

        private static void SyncCueTriggerControls(CueTriggerControls controls)
        {
            var item = controls.On.SelectedItem as ComboBoxItem;
            string on = item == null ? null : item.Tag as string;
            controls.Segment.IsEnabled = string.Equals(on, CueEvents.SegmentStarted, StringComparison.Ordinal)
                || string.Equals(on, CueEvents.SegmentFinished, StringComparison.Ordinal);
            controls.Gaze.IsEnabled = string.Equals(on, CueEvents.GazeChanged, StringComparison.Ordinal);
            controls.State.IsEnabled = string.Equals(on, CueEvents.StateChanged, StringComparison.Ordinal);
        }

        private static string CueEventLabel(string on)
        {
            if (string.Equals(on, CueEvents.SegmentStarted, StringComparison.Ordinal)) return EditorText.T("editor.cue.on.segmentStarted");
            if (string.Equals(on, CueEvents.SegmentFinished, StringComparison.Ordinal)) return EditorText.T("editor.cue.on.segmentFinished");
            if (string.Equals(on, CueEvents.GazeChanged, StringComparison.Ordinal)) return EditorText.T("editor.cue.on.gazeChanged");
            if (string.Equals(on, CueEvents.StateChanged, StringComparison.Ordinal)) return EditorText.T("editor.cue.on.stateChanged");
            return on;
        }

        private static string CameraRoleLabel(string role)
        {
            if (string.Equals(role, CameraRoles.Wide, StringComparison.Ordinal)) return EditorText.T("editor.role.wide");
            if (string.Equals(role, CameraRoles.Medium, StringComparison.Ordinal)) return EditorText.T("editor.role.medium");
            if (string.Equals(role, CameraRoles.Closeup, StringComparison.Ordinal)) return EditorText.T("editor.role.closeup");
            if (string.Equals(role, CameraRoles.Insert, StringComparison.Ordinal)) return EditorText.T("editor.role.insert");
            return role;
        }

        private void BuildLightInspector(SceneLight light)
        {
            AddInspectorHeader(EditorText.T("editor.type.light"), light.Id, LightTypeLabel(light.Type),
                "✦", ResourceBrush("WarningBrush"));
            AddInfo(EditorText.T("editor.info.type"), LightTypeLabel(light.Type));

            AddSection(EditorText.T("editor.section.light"), "LIGHT");
            var color = CreateTextBox(light.ColorSrgb ?? "#FFE8C8", false, 26);
            AddField(EditorText.T("editor.field.color"), color, EditorText.T("editor.caption.colorHint"));
            var intensity = CreateTextBox(FormatNumber(light.Intensity ?? 1f), false, 26);
            AddField(EditorText.T("editor.field.intensity"), intensity);

            bool ambient = string.Equals(light.Type, SceneLightTypes.Ambient, StringComparison.Ordinal);
            bool point = string.Equals(light.Type, SceneLightTypes.Point, StringComparison.Ordinal);
            bool spot = string.Equals(light.Type, SceneLightTypes.Spot, StringComparison.Ordinal);
            bool directional = string.Equals(light.Type, SceneLightTypes.Directional, StringComparison.Ordinal);

            TextBox[] position = null;
            TextBox[] lookAt = null;
            TextBox[] rotation = null;
            bool useLookAt = false;

            AddSection(EditorText.T("editor.section.transform"), "TRANSFORM");
            if (!ambient)
            {
                AddVectorField(EditorText.T("editor.field.positionMeters"), Copy(light.Pos, 0f), 0f, out position);
                if (directional || spot)
                {
                    useLookAt = light.LookAt != null || light.RotEulerDeg == null;
                    if (useLookAt)
                        AddVectorField(EditorText.T("editor.field.lookAtMeters"), Copy(light.LookAt, 0f), 0f, out lookAt);
                    else
                        AddVectorField(EditorText.T("editor.field.rotationDegreesPlain"), Copy(light.RotEulerDeg, 0f), 0f, out rotation);
                }
            }
            else
            {
                AddCaptionText(EditorText.T("editor.caption.ambientNoPosition"));
            }

            AddSection(EditorText.T("editor.section.rangeShadows"), "RANGE & SHADOWS");
            TextBox range = null;
            TextBox spotAngle = null;
            if (point || spot)
            {
                range = CreateTextBox(FormatNumber(light.RangeM ?? 4f), false, 26);
                AddField(EditorText.T("editor.field.rangeMeters"), range, EditorText.T("editor.caption.rangeHint"));
                if (spot)
                {
                    spotAngle = CreateTextBox(FormatNumber(light.SpotAngleDeg ?? 45f), false, 26);
                    AddField(EditorText.T("editor.field.spotAngle"), spotAngle, EditorText.T("editor.caption.spotHint"));
                }
            }

            var shadows = AddSwitchField(EditorText.T("editor.field.castShadows"), light.Shadows,
                EditorText.T("editor.caption.shadowsHint"));

            var apply = CreateActionButton(EditorText.T("editor.action.applyLight"), "PrimaryButton", null);
            apply.Click += (s, e) =>
            {
                float intensityValue;
                if (!TryParseFloat(intensity.Text, EditorText.T("editor.field.intensity"), out intensityValue)) return;

                float[] pos = light.Pos;
                if (!ambient && !TryReadVector(position, EditorText.T("editor.field.positionMeters"), out pos)) return;

                float[] look = light.LookAt;
                float[] rot = light.RotEulerDeg;
                if (useLookAt && !TryReadVector(lookAt, EditorText.T("editor.field.lookAtMeters"), out look)) return;
                if (!useLookAt && (directional || spot)
                    && !TryReadVector(rotation, EditorText.T("editor.field.rotationDegreesPlain"), out rot)) return;

                float? rangeValue = light.RangeM;
                if (point || spot)
                {
                    float parsedRange;
                    if (!TryParseFloat(range.Text, EditorText.T("editor.field.rangeMeters"), out parsedRange)) return;
                    if (parsedRange <= 0f)
                    {
                        ShowToast(EditorText.T("editor.toast.rangePositive"));
                        return;
                    }
                    rangeValue = parsedRange;
                }

                float? spotValue = light.SpotAngleDeg;
                if (spot)
                {
                    float parsedSpot;
                    if (!TryParseFloat(spotAngle.Text, EditorText.T("editor.field.spotAngle"), out parsedSpot)) return;
                    spotValue = parsedSpot;
                }

                ExecuteCommand(new SetLight(new SceneLight
                {
                    Id = light.Id,
                    Type = light.Type,
                    Pos = ambient ? light.Pos : pos,
                    RotEulerDeg = useLookAt ? null : rot,
                    LookAt = useLookAt ? look : null,
                    ColorSrgb = color.Text.Trim(),
                    Intensity = intensityValue,
                    RangeM = rangeValue,
                    SpotAngleDeg = spotValue,
                    Shadows = shadows.IsChecked == true
                }), EditorText.T("editor.toast.lightUpdated"));
            };
            AddButtonRow(apply);
        }

        private void BuildEnvironmentInspector(EditorSceneEnvironment selection)
        {
            var env = selection.Environment ?? new SceneEnvironment();
            AddInspectorHeader(EditorText.T("editor.type.environment"), EditorText.T("editor.tree.sceneEnvironment"),
                "scene.environment", "◐", ResourceBrush("SuccessBrush"));
            AddInfo(EditorText.T("editor.info.sky"),
                string.IsNullOrEmpty(env.Sky) ? EditorText.T("editor.value.notSet") : env.Sky);
            AddInfo(EditorText.T("editor.info.fog"), env.Fog == null
                ? EditorText.T("editor.info.fogDisabled")
                : (env.Fog.Color ?? EditorText.T("editor.info.fogEnabled")) + " · " + FormatNumber(env.Fog.Density ?? 0f));

            AddSection(EditorText.T("editor.section.environmentLight"), "ENVIRONMENT");
            var color = CreateTextBox(env.AmbientColor ?? "#20242E", false, 26);
            AddField(EditorText.T("editor.field.color"), color, EditorText.T("editor.caption.colorHint"));
            var intensity = CreateTextBox(FormatNumber(env.AmbientIntensity ?? 0.35f), false, 26);
            AddField(EditorText.T("editor.field.intensity"), intensity);
            var exposure = CreateTextBox(FormatNumber(env.Exposure ?? 1f), false, 26);
            AddField(EditorText.T("editor.field.exposure"), exposure, EditorText.T("editor.caption.exposureHint"));

            var apply = CreateActionButton(EditorText.T("editor.action.applyEnvironment"), "PrimaryButton", null);
            apply.Click += (s, e) =>
            {
                float intensityValue;
                if (!TryParseFloat(intensity.Text, EditorText.T("editor.field.intensity"), out intensityValue)) return;
                float exposureValue;
                if (!TryParseFloat(exposure.Text, EditorText.T("editor.field.exposure"), out exposureValue)) return;

                ExecuteCommand(new SetEnvironment(new SceneEnvironment
                {
                    AmbientColor = color.Text.Trim(),
                    AmbientIntensity = intensityValue,
                    Sky = env.Sky,
                    Fog = env.Fog,
                    Exposure = exposureValue
                }), EditorText.T("editor.toast.environmentUpdated"));
            };
            AddButtonRow(apply);
        }

        private void BuildZoneInspector(ZoneDef zone)
        {
            AddInspectorHeader(EditorText.T("editor.type.zone"), zone.Label ?? zone.Id, zone.Id,
                "▤", ResourceBrush("MutedBrush"));
            AddInfo(EditorText.T("editor.zone.purpose"), zone.Purposes == null || zone.Purposes.Count == 0
                ? EditorText.T("editor.zone.undeclared")
                : string.Join(" / ", zone.Purposes));
            AddInfo(EditorText.T("editor.zone.lights"),
                zone.Light ?? EditorText.T("editor.value.unspecified"));

            AddSection(EditorText.T("editor.section.zoneObjects"), "OBJECTS");
            bool any = false;
            foreach (var obj in _document.Room.Objects ?? new List<ObjectDef>())
            {
                if (obj == null || !string.Equals(obj.Zone, zone.Id, StringComparison.Ordinal)) continue;
                any = true;
                var captured = obj;
                AddListRow(obj.Label ?? obj.Id, obj.Type ?? EditorText.T("editor.type.object"),
                    EditorText.T("editor.action.select"), (s, e) => ChangeSelection(captured, true));
            }
            if (!any) AddCaptionText(EditorText.T("editor.zone.empty"));
        }

        // =====================================================================
        //  inspector building blocks
        // =====================================================================

        private void AddInspectorHeader(string kind, string title, string subtitle, string glyph, Brush accent)
        {
            InspectorKind.Text = kind;
            var solid = accent as SolidColorBrush;
            Color accentColor = solid != null ? solid.Color : Color.FromRgb(110, 168, 254);

            var card = CreateCardBorder();
            var outer = new Grid();
            outer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            outer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var hero = new Grid { Margin = new Thickness(10, 9, 10, 7) };
            hero.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            hero.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            hero.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var icon = new Border
            {
                Width = 34,
                Height = 34,
                CornerRadius = new CornerRadius(5),
                Background = SoftColor(accentColor, 42),
                VerticalAlignment = VerticalAlignment.Top
            };
            icon.Child = new TextBlock
            {
                Text = glyph,
                FontSize = 16,
                Foreground = accent,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            hero.Children.Add(icon);

            var text = new StackPanel { Margin = new Thickness(9, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock
            {
                Text = string.IsNullOrEmpty(title) ? EditorText.T("editor.value.unnamed") : title,
                FontSize = 14.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = ResourceBrush("TextStrongBrush"),
                TextWrapping = TextWrapping.Wrap
            });
            if (!string.IsNullOrEmpty(subtitle))
            {
                text.Children.Add(new TextBlock
                {
                    Text = subtitle,
                    FontSize = 9.5,
                    Foreground = ResourceBrush("FaintBrush"),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 2, 0, 0)
                });
            }
            Grid.SetColumn(text, 1);
            hero.Children.Add(text);

            var chip = new Border
            {
                Background = ResourceBrush("EditorFieldBrush"),
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(6, 2, 6, 2),
                VerticalAlignment = VerticalAlignment.Top
            };
            chip.Child = new TextBlock
            {
                Text = kind,
                FontSize = 8.5,
                Foreground = ResourceBrush("MutedBrush")
            };
            Grid.SetColumn(chip, 2);
            hero.Children.Add(chip);

            outer.Children.Add(hero);

            _cardBody = new StackPanel { Margin = new Thickness(10, 0, 10, 9) };
            Grid.SetRow(_cardBody, 1);
            outer.Children.Add(_cardBody);
            card.Child = outer;
            InspectorHost.Children.Add(card);
        }

        private void AddSection(string title, string english)
        {
            // The English tag is stable across languages; the localized title is not.
            string key = (_selectionKey ?? string.Empty) + "|" + (string.IsNullOrEmpty(english) ? title : english);
            bool collapsed = _collapsedSections.Contains(key);

            var card = CreateCardBorder();
            var outer = new Grid();
            outer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            outer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var header = new Border
            {
                Background = Brushes.Transparent,
                Padding = new Thickness(10, 7, 10, 6),
                Cursor = Cursors.Hand
            };
            var headerGrid = new Grid();
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(13) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var chevron = new TextBlock
            {
                Text = collapsed ? "▸" : "▾",
                FontSize = 9,
                Foreground = ResourceBrush("FaintBrush"),
                VerticalAlignment = VerticalAlignment.Center
            };
            headerGrid.Children.Add(chevron);

            var titleText = new TextBlock
            {
                Text = title,
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = ResourceBrush("TextStrongBrush"),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(titleText, 1);
            headerGrid.Children.Add(titleText);

            if (!string.IsNullOrEmpty(english))
            {
                var englishText = new TextBlock
                {
                    Text = english,
                    FontSize = 8,
                    Foreground = ResourceBrush("FaintBrush"),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(8, 1, 0, 0)
                };
                Grid.SetColumn(englishText, 2);
                headerGrid.Children.Add(englishText);
            }

            header.Child = headerGrid;
            outer.Children.Add(header);

            var body = new StackPanel
            {
                Margin = new Thickness(10, 0, 10, 9),
                Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible
            };
            body.Children.Add(new Border
            {
                Height = 1,
                Background = ResourceBrush("EditorBorderSoftBrush"),
                Margin = new Thickness(0, 0, 0, 8)
            });
            Grid.SetRow(body, 1);
            outer.Children.Add(body);

            header.MouseLeftButtonDown += (s, e) =>
            {
                bool visible = body.Visibility == Visibility.Visible;
                body.Visibility = visible ? Visibility.Collapsed : Visibility.Visible;
                chevron.Text = visible ? "▸" : "▾";
                if (visible) _collapsedSections.Add(key);
                else _collapsedSections.Remove(key);
                e.Handled = true;
            };

            card.Child = outer;
            InspectorHost.Children.Add(card);
            _cardBody = body;
        }

        private Border CreateCardBorder()
        {
            return new Border
            {
                Background = ResourceBrush("EditorPanelRaisedBrush"),
                BorderBrush = ResourceBrush("EditorBorderSoftBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Margin = new Thickness(0, 0, 0, 7)
            };
        }

        private StackPanel CurrentCardBody
        {
            get
            {
                if (_cardBody == null) AddSection(EditorText.T("editor.section.properties"), "PROPERTIES");
                return _cardBody ?? InspectorHost;
            }
        }

        private void AddInfo(string label, string value)
        {
            var grid = new Grid { Margin = new Thickness(0, 0, 0, 5) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(76) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 10,
                Foreground = ResourceBrush("MutedBrush"),
                VerticalAlignment = VerticalAlignment.Top
            });
            var text = new TextBlock
            {
                Text = string.IsNullOrEmpty(value) ? "—" : value,
                FontSize = 10.5,
                Foreground = ResourceBrush("TextBrush"),
                TextWrapping = TextWrapping.Wrap
            };
            Grid.SetColumn(text, 1);
            grid.Children.Add(text);
            CurrentCardBody.Children.Add(grid);
        }

        private void AddCaptionText(string text)
        {
            CurrentCardBody.Children.Add(new TextBlock
            {
                Text = text,
                FontSize = 9.5,
                Foreground = ResourceBrush("FaintBrush"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 6)
            });
        }

        private void AddField(string label, FrameworkElement editor, string help = null)
        {
            var stack = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
            stack.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 10,
                Foreground = ResourceBrush("MutedBrush"),
                Margin = new Thickness(0, 0, 0, 3)
            });
            stack.Children.Add(editor);
            if (!string.IsNullOrEmpty(help))
            {
                stack.Children.Add(new TextBlock
                {
                    Text = help,
                    FontSize = 8.5,
                    Foreground = ResourceBrush("FaintBrush"),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 3, 0, 0)
                });
            }
            CurrentCardBody.Children.Add(stack);
        }

        private void AddVectorField(string label, float[] values, float fallback, out TextBox[] boxes)
        {
            boxes = new TextBox[3];
            var stack = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
            stack.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 10,
                Foreground = ResourceBrush("MutedBrush"),
                Margin = new Thickness(0, 0, 0, 3)
            });

            var grid = new Grid();
            for (int i = 0; i < 3; i++)
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            string[] axes = { "X", "Y", "Z" };
            string[] axisBrushes = { "AxisXBrush", "AxisYBrush", "AxisZBrush" };
            for (int i = 0; i < 3; i++)
            {
                var cell = new StackPanel { Margin = new Thickness(i == 0 ? 0 : 4, 0, 0, 0) };
                cell.Children.Add(new TextBlock
                {
                    Text = axes[i],
                    FontSize = 8.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = ResourceBrush(axisBrushes[i]),
                    Margin = new Thickness(1, 0, 0, 2)
                });
                var box = CreateTextBox(values != null && values.Length > i ? FormatNumber(values[i]) : FormatNumber(fallback),
                    false, 26);
                box.Padding = new Thickness(6, 0, 6, 0);
                box.FontSize = 10.5;
                boxes[i] = box;
                cell.Children.Add(box);
                Grid.SetColumn(cell, i);
                grid.Children.Add(cell);
            }

            stack.Children.Add(grid);
            CurrentCardBody.Children.Add(stack);
        }

        private CheckBox AddSwitchField(string label, bool isChecked, string help)
        {
            var grid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var text = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
            text.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 10,
                Foreground = ResourceBrush("TextBrush")
            });
            if (!string.IsNullOrEmpty(help))
            {
                text.Children.Add(new TextBlock
                {
                    Text = help,
                    FontSize = 8.5,
                    Foreground = ResourceBrush("FaintBrush"),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 3, 0, 0)
                });
            }
            grid.Children.Add(text);

            var check = new CheckBox
            {
                Style = AppStyle("Switch"),
                IsChecked = isChecked,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(check, 1);
            grid.Children.Add(check);
            CurrentCardBody.Children.Add(grid);
            return check;
        }

        private void AddButtonRow(params Button[] buttons)
        {
            var panel = new WrapPanel { Margin = new Thickness(0, 2, 0, 4) };
            foreach (var button in buttons)
            {
                if (button == null) continue;
                button.Margin = new Thickness(0, 0, 6, 4);
                panel.Children.Add(button);
            }
            CurrentCardBody.Children.Add(panel);
        }

        private void AddListRow(string title, string detail, string buttonText, RoutedEventHandler click)
        {
            var border = new Border
            {
                Background = ResourceBrush("EditorFieldBrush"),
                BorderBrush = ResourceBrush("EditorBorderSoftBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(8, 5, 5, 5),
                Margin = new Thickness(0, 0, 0, 5)
            };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var text = new StackPanel();
            text.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 10.5,
                Foreground = ResourceBrush("TextBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            if (!string.IsNullOrEmpty(detail))
                text.Children.Add(new TextBlock
                {
                    Text = detail,
                    FontSize = 8.5,
                    Foreground = ResourceBrush("FaintBrush")
                });
            grid.Children.Add(text);

            var button = CreateActionButton(buttonText, "GhostButton", click);
            button.Height = 22;
            button.FontSize = 9.5;
            button.Padding = new Thickness(6, 0, 6, 0);
            button.VerticalAlignment = VerticalAlignment.Center;
            button.Margin = new Thickness(6, 0, 0, 0);
            Grid.SetColumn(button, 1);
            grid.Children.Add(button);

            border.Child = grid;
            CurrentCardBody.Children.Add(border);
        }

        private Button CreateActionButton(string text, string styleKey, RoutedEventHandler click)
        {
            var button = new Button
            {
                Content = text,
                Style = AppStyle(styleKey),
                Height = 27,
                MinWidth = 0,
                Padding = new Thickness(9, 0, 9, 0),
                FontSize = 10.5
            };
            if (styleKey == "PrimaryButton")
            {
                var label = new TextBlock { Text = text, FontSize = 11.5, FontWeight = FontWeights.SemiBold };
                label.SetResourceReference(ForegroundProperty, "OnAccentBrush");
                button.Content = label;
            }
            if (click != null) button.Click += click;
            return button;
        }

        private TextBox CreateTextBox(string text, bool readOnly, double height)
        {
            var box = new TextBox
            {
                Text = text ?? string.Empty,
                Style = AppStyle("AppTextBox"),
                Height = height,
                FontSize = 10.5,
                Padding = new Thickness(7, 0, 7, 0),
                IsReadOnly = readOnly
            };
            if (readOnly)
            {
                box.Foreground = ResourceBrush("MutedBrush");
                box.Background = ResourceBrush("BgDeepBrush");
            }
            return box;
        }

        private Style AppStyle(string key)
        {
            return (Style)FindResource(key);
        }

        private Brush ResourceBrush(string key)
        {
            return TryFindResource(key) as Brush ?? Brushes.White;
        }

        private static Brush SoftColor(Color color, byte alpha)
        {
            var brush = new SolidColorBrush(Color.FromArgb(alpha, color.R, color.G, color.B));
            brush.Freeze();
            return brush;
        }

        private static Brush AssetAccent(string extension)
        {
            switch (extension)
            {
                case "gltf":
                case "glb":
                case "obj":
                case "fbx":
                    return FrozenBrush(0x61, 0xAF, 0xEF);
                case "png":
                case "jpg":
                case "jpeg":
                case "webp":
                    return FrozenBrush(0x98, 0xC3, 0x79);
                case "ogg":
                case "wav":
                    return FrozenBrush(0x4E, 0xC9, 0xB0);
                case "json":
                    return FrozenBrush(0xE5, 0xC0, 0x7B);
                case "bin":
                    return FrozenBrush(0xC6, 0x78, 0xDD);
                default:
                    return FrozenBrush(0x8C, 0x90, 0x9A);
            }
        }

        private static Brush FrozenBrush(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }

        // =====================================================================
        //  commands
        // =====================================================================

        private bool ExecuteCommand(ISceneCommand command, string success)
        {
            if (_document == null || command == null) return false;
            try
            {
                _document.Execute(command);
                if (!string.IsNullOrEmpty(success)) ShowToast(success);
                return true;
            }
            catch (EditException ex)
            {
                AppendConsole("warning", EditorText.F("editor.console.commandRejected",
                    ("command", command.Name), ("message", ex.Message)));
                ShowToast(EditorText.F("editor.toast.notApplied", ("message", ex.Message)));
                return false;
            }
            catch (Exception ex)
            {
                ShellLog.Error("Editor command failed", ex);
                AppendConsole("error", EditorText.F("editor.console.editFailed", ("message", ex.Message)));
                ShowMessage(EditorText.T("editor.dialog.editFailed"), ex.Message);
                return false;
            }
        }

        private bool ExecuteCommand(IEditCommand command, string success)
        {
            if (_document == null || command == null) return false;
            try
            {
                _document.Execute(command);
                if (!string.IsNullOrEmpty(success)) ShowToast(success);
                return true;
            }
            catch (EditException ex)
            {
                AppendConsole("warning", EditorText.F("editor.console.commandRejected",
                    ("command", command.Name), ("message", ex.Message)));
                ShowToast(EditorText.F("editor.toast.notApplied", ("message", ex.Message)));
                return false;
            }
            catch (Exception ex)
            {
                ShellLog.Error("Editor command failed", ex);
                AppendConsole("error", EditorText.F("editor.console.editFailed", ("message", ex.Message)));
                ShowMessage(EditorText.T("editor.dialog.editFailed"), ex.Message);
                return false;
            }
        }

        private void Undo_Click(object sender, RoutedEventArgs e)
        {
            if (_document == null) return;
            _document.Undo();
        }

        private void Redo_Click(object sender, RoutedEventArgs e)
        {
            if (_document == null) return;
            _document.Redo();
        }

        private bool SaveDocument(bool silent)
        {
            if (_document == null || _project == null) return false;
            try
            {
                _project.Save(_document.Room, _document.Scene);
                _document.MarkSaved();
                UpdateDocumentState();
                RefreshValidation();
                if (!silent) ShowToast(EditorText.T("editor.saved"));
                AppendConsole("info", EditorText.T("editor.console.saved"));
                return true;
            }
            catch (Exception ex)
            {
                ShellLog.Error("Could not save project", ex);
                ShowMessage(EditorText.T("editor.dialog.saveFailed"), ex.Message);
                AppendConsole("error", EditorText.F("editor.console.saveFailed", ("message", ex.Message)));
                return false;
            }
        }

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            SaveDocument(false);
        }

        private void Export_Click(object sender, RoutedEventArgs e)
        {
            if (_document == null || _project == null) return;
            if (_document.IsDirty && !SaveDocument(true)) return;

            var dialog = new SaveFileDialog
            {
                Title = EditorText.T("editor.export.title"),
                Filter = EditorText.T("editor.export.filter"),
                AddExtension = true,
                DefaultExt = ".airoom",
                FileName = SafeFileName(_project.Title) + ".airoom",
                InitialDirectory = _project.Directory
            };
            if (dialog.ShowDialog(this) != true) return;

            try
            {
                var settingsValidation = AuthorSettingsValidator.ReadFile(
                    Path.Combine(_project.Directory, AuthorSettingsValidator.FileName));
                if (settingsValidation.HasErrors)
                {
                    var settingsText = new StringBuilder(EditorText.T("editor.settingsInvalidExport"));
                    foreach (var issue in settingsValidation.Errors.Take(8))
                        settingsText.AppendLine().Append(IssueText.Settings(issue));
                    ShowMessage(EditorText.T("editor.dialog.exportFailed"), settingsText.ToString());
                    AppendConsole("error", EditorText.T("editor.settingsInvalidExport"));
                    return;
                }
                foreach (var warning in settingsValidation.Warnings)
                    AppendConsole("warning", EditorText.F("editor.console.settingsWarning",
                        ("message", warning.Message)));
                foreach (string warning in UnboundPerformanceWarnings())
                    AppendConsole("warning", warning);

                var clipReport = ClipPreflightReport.Check(_project, _document.Room);
                foreach (string warning in clipReport.Warnings)
                    AppendConsole("warning", warning);
                if (clipReport.Errors.Count > 0)
                {
                    var clipText = new StringBuilder(EditorText.T("editor.export.clipPreflightBlocked"));
                    foreach (string error in clipReport.Errors.Take(8))
                        clipText.AppendLine().Append(error);
                    foreach (string error in clipReport.Errors)
                        AppendConsole("error", error);
                    ShowMessage(EditorText.T("editor.dialog.exportFailed"), clipText.ToString());
                    return;
                }

                ReportVrmLicensesForExport();
                BuildEditorPackage(dialog.FileName);
                AppendConsole("info", EditorText.F("editor.console.exported", ("path", dialog.FileName)));
                ShowToast(EditorText.T("editor.toast.exportDone"));
                UpdateBottomTab("console");
            }
            catch (PackageBuildException ex)
            {
                var text = new StringBuilder();
                if (ex.Issues != null && ex.Issues.Count > 0)
                {
                    text.Append(EditorText.T("editor.exportInvalidBody"));
                    foreach (var issue in ex.Issues.Take(8))
                        text.AppendLine().Append(IssueText.Package(issue));
                }
                else
                {
                    text.Append(ex.Message);
                }
                ShellLog.Error("Package export failed", ex);
                ShowMessage(EditorText.T("editor.dialog.exportFailed"), text.ToString());
                AppendConsole("error", EditorText.F("editor.console.exportFailed", ("message", ex.Message)));
            }
            catch (Exception ex)
            {
                ShellLog.Error("Package export failed", ex);
                ShowMessage(EditorText.T("editor.dialog.exportFailed"), ex.Message);
                AppendConsole("error", EditorText.F("editor.console.exportFailed", ("message", ex.Message)));
            }
        }

        private void Play_Click(object sender, RoutedEventArgs e)
        {
            if (_document == null || _project == null) return;
            if (_playback != null)
            {
                ShowToast(EditorText.T("toast.playerRunning"));
                return;
            }

            PlaytestPackage package;
            try
            {
                Mouse.OverrideCursor = Cursors.Wait;
                package = PlaytestPackage.Build(_project, _document.Room, _document.Scene, _paths);
            }
            catch (Exception ex)
            {
                ShellLog.Error("Could not build the playtest package", ex);
                ShowMessage(EditorText.T("editor.dialog.playtestFailed"), ex.Message);
                AppendConsole("error", EditorText.F("editor.console.playtestFailed", ("message", ex.Message)));
                return;
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }

            AppendConsole("info", EditorText.F("editor.console.playtest", ("path", package.PackageDirectory)));
            UpdateBottomTab("console");

            PlaybackSession session = null;
            try
            {
                session = PlaybackLauncher.LaunchDirectory(
                    _project.Title,
                    package.PackageDirectory,
                    package.RoomPath,
                    _paths,
                    _settings,
                    ResolveRoomId(),
                    message =>
                    {
                        if (_closed || !ReferenceEquals(_playback, session)) return;
                        _playback = null;
                        if (session != null) session.Dispose();
                        ApplyPlayerSettings();
                        RestoreAfterPlaytest();
                        PlayButton.IsEnabled = true;
                        ShowMessage(EditorText.F("dialog.playbackFailed", ("title", _project.Title)), message);
                    },
                    () =>
                    {
                        if (_closed || !ReferenceEquals(_playback, session)) return;
                        _windowStateBeforePlaytest = WindowState;
                        WindowState = WindowState.Minimized;
                    },
                    () =>
                    {
                        if (_closed || !ReferenceEquals(_playback, session)) return;
                        _playback = null;
                        if (session != null) session.Dispose();
                        ApplyPlayerSettings();
                        RestoreAfterPlaytest();
                        PlayButton.IsEnabled = true;
                        ShowToast(EditorText.T("toast.returned"));
                    });
                _playback = session;
                PlayButton.IsEnabled = false;
                ShowToast(EditorText.T("toast.launchingPlayer"));
            }
            catch (Exception ex)
            {
                if (session != null) session.Dispose();
                ShellLog.Error("Could not start playtest playback", ex);
                ShowMessage(EditorText.T("editor.dialog.playtestFailed"), ex.Message);
                AppendConsole("error", EditorText.F("editor.console.playtestFailed", ("message", ex.Message)));
            }
        }

        private void RestoreAfterPlaytest()
        {
            if (_closed) return;
            if (WindowState == WindowState.Minimized)
                WindowState = _windowStateBeforePlaytest;
            Activate();
        }

        /// <summary>The room id keys the user's author-setting overrides (settings.md R-SET-4).</summary>
        private string ResolveRoomId()
        {
            if (_project == null) return null;
            if (_project.Manifest != null && !string.IsNullOrEmpty(_project.Manifest.Id))
                return _project.Manifest.Id;
            if (_project.Room != null && !string.IsNullOrEmpty(_project.Room.Id))
                return _project.Room.Id;
            return System.IO.Path.GetFileName(_project.Directory);
        }

        /// <summary>
        /// Merges settings the playtest player changed while this window was minimized and refreshes
        /// what depends on them (settings.md section 3.1).
        /// </summary>
        private void ApplyPlayerSettings()
        {
            if (_settings == null || _paths == null) return;
            if (!SettingsStore.ApplyPending(_paths, _settings)) return;
            string languageBefore = LocalizationManager.Instance.Language;
            LocalizationManager.Instance.SetLanguage(_settings.Common.Language);
            ThemeManager.Apply(_settings.Common.Theme);
            ApplyCommonSettings(true);
            LoadSettingsControls();
            if (!string.Equals(languageBefore, LocalizationManager.Instance.Language, StringComparison.Ordinal))
            {
                if (_project != null) Title = _project.Title + " — " + EditorText.T("editor.windowTitle");
                BuildTree();
                UpdateDocumentState();
                UpdateSelectionChrome();
                UpdateViewportStats();
            }
        }

        private void DeleteSelection()
        {
            if (_document == null || _selection == null) return;

            var instance = _selection as SceneInstance;
            if (instance != null)
            {
                ExecuteCommand(new RemoveInstance(instance.Id), EditorText.T("editor.toast.instanceDeleted"));
                return;
            }

            var light = _selection as SceneLight;
            if (light != null)
            {
                ExecuteCommand(new RemoveLight(light.Id), EditorText.T("editor.toast.lightDeleted"));
                return;
            }

            var camera = _selection as CameraDef;
            if (camera != null)
            {
                ExecuteCommand(new RemoveCamera(camera.Id), EditorText.T("editor.toast.cameraDeleted"));
                return;
            }

            var performance = _selection as PerformanceDef;
            if (performance != null)
            {
                ExecuteCommand(new RemovePerformance(performance.Id), EditorText.T("editor.toast.performanceDeleted"));
                return;
            }

            var cue = _selection as CueDef;
            if (cue != null)
            {
                ExecuteCommand(new RemoveCue(cue.Id), EditorText.T("editor.toast.cueDeleted"));
                return;
            }

            var anchor = _selection as EditorAnchorSelection;
            if (anchor != null)
            {
                ExecuteCommand(new RemoveAnchor(anchor.Owner.Id, anchor.Anchor.Id),
                    EditorText.T("editor.toast.anchorDeleted"));
            }
        }

        // =====================================================================
        //  viewport / camera
        // =====================================================================

        private void Viewport_SelectionRequested(object selection)
        {
            ChangeSelection(selection, true);
        }

        private void Viewport_CameraChanged()
        {
            if (StatusCamera != null) StatusCamera.Text = Viewport.CameraSummary;
            SendViewportCamera();
        }

        private void Viewport_TransformCommitted(TransformCommit commit)
        {
            if (_document == null || commit == null || commit.Target == null) return;

            var instance = commit.Target as SceneInstance;
            if (instance != null)
            {
                instance.Pos = commit.OldPosition ?? Copy(instance.Pos, 0f);
                instance.RotEulerDeg = commit.OldRotation ?? Copy(instance.RotEulerDeg, 0f);
                instance.Scale = commit.OldScale ?? Copy(instance.Scale, 1f);
                ExecuteCommand(new SetTransform(instance.Id,
                    commit.NewPosition ?? Copy(instance.Pos, 0f),
                    commit.NewRotation ?? Copy(instance.RotEulerDeg, 0f),
                    commit.NewScale ?? Copy(instance.Scale, 1f)), null);
                return;
            }

            var camera = commit.Target as CameraDef;
            if (camera != null)
            {
                camera.Pos = commit.OldPosition ?? camera.Pos;
                camera.LookAt = commit.OldLookAt ?? camera.LookAt;
                var updated = CloneCamera(camera);
                updated.Pos = commit.NewPosition ?? camera.Pos;
                updated.LookAt = commit.NewLookAt ?? camera.LookAt;
                ExecuteCommand(new SetCamera(updated), null);
                return;
            }

            var light = commit.Target as SceneLight;
            if (light != null)
            {
                light.Pos = commit.OldPosition ?? light.Pos;
                light.RotEulerDeg = commit.OldRotation ?? light.RotEulerDeg;
                light.LookAt = commit.OldLookAt ?? light.LookAt;
                var updated = CloneLight(light);
                updated.Pos = commit.NewPosition ?? light.Pos;
                updated.RotEulerDeg = commit.NewRotation ?? light.RotEulerDeg;
                updated.LookAt = commit.NewLookAt ?? light.LookAt;
                ExecuteCommand(new SetLight(updated), null);
                return;
            }

            var anchor = commit.Target as EditorAnchorSelection;
            if (anchor != null)
            {
                anchor.Anchor.Pos = commit.OldPosition ?? anchor.Anchor.Pos;
                ExecuteCommand(new MoveAnchor(anchor.Owner.Id, anchor.Anchor.Id,
                    commit.NewPosition ?? anchor.Anchor.Pos), null);
            }
        }

        private static CameraDef CloneCamera(CameraDef camera)
        {
            return new CameraDef
            {
                Id = camera.Id,
                Label = camera.Label,
                Node = camera.Node,
                Pos = CopyOrNull(camera.Pos),
                LookAt = CopyOrNull(camera.LookAt),
                FovDeg = camera.FovDeg,
                Primary = camera.Primary,
                Role = camera.Role,
                ApproachAnchor = camera.ApproachAnchor
            };
        }

        private static SceneLight CloneLight(SceneLight light)
        {
            return new SceneLight
            {
                Id = light.Id,
                Type = light.Type,
                Pos = CopyOrNull(light.Pos),
                RotEulerDeg = CopyOrNull(light.RotEulerDeg),
                LookAt = CopyOrNull(light.LookAt),
                ColorSrgb = light.ColorSrgb,
                Intensity = light.Intensity,
                RangeM = light.RangeM,
                SpotAngleDeg = light.SpotAngleDeg,
                Shadows = light.Shadows
            };
        }

        private static float[] CopyOrNull(float[] values)
        {
            return values == null ? null : new[] { values[0], values[1], values[2] };
        }

        private void CenterTab_Checked(object sender, RoutedEventArgs e)
        {
            if (!_loaded || _suppressCenterTabs) return;
            var radio = sender as RadioButton;
            if (radio == null) return;
            _gameView = string.Equals(radio.Tag as string, "game", StringComparison.Ordinal);
            ApplyGameView(true);
        }

        private void ApplyGameView(bool focus)
        {
            if (Viewport == null || SceneChrome == null || GameChrome == null) return;
            SceneChrome.Visibility = _gameView ? Visibility.Collapsed : Visibility.Visible;
            GameChrome.Visibility = _gameView ? Visibility.Visible : Visibility.Collapsed;
            Viewport.SetShowOverlays(!_gameView && _showOverlays);
            if (CenterModeText != null)
                CenterModeText.Text = _gameView
                    ? EditorText.T("editor.game.modePreview")
                    : EditorText.T("editor.center.sceneMode");
            if (GameCenterPanel != null) GameCenterPanel.Visibility = Visibility.Collapsed;

            if (_gameView)
            {
                var camera = FindCamera(_gameCameraId);
                if (camera == null)
                {
                    var primary = _document == null ? null : _document.Room.PrimaryCamera();
                    if (primary != null)
                    {
                        camera = primary;
                        _gameCameraId = primary.Id;
                        SyncGameCameraCombo(primary.Id);
                    }
                }

                if (camera == null)
                {
                    Viewport.PreviewCamera(null);
                    if (GameViewInfo != null) GameViewInfo.Text = EditorText.T("editor.game.noCameraFree");
                    if (GameCenterTitle != null) GameCenterTitle.Text = EditorText.T("editor.game.titleFree");
                    if (GameCenterHint != null) GameCenterHint.Text = EditorText.T("editor.game.hintAddCamera");
                    if (GameCenterPanel != null) GameCenterPanel.Visibility = Visibility.Visible;
                }
                else if (!CameraHasPose(camera))
                {
                    Viewport.PreviewCamera(null);
                    if (GameViewInfo != null)
                        GameViewInfo.Text = CameraLabel(camera) + EditorText.T("editor.game.followsNodeSuffix");
                    if (GameCenterTitle != null) GameCenterTitle.Text = EditorText.T("editor.game.titleFree");
                    if (GameCenterHint != null) GameCenterHint.Text = EditorText.T("editor.game.hintNoPose");
                    if (GameCenterPanel != null) GameCenterPanel.Visibility = Visibility.Visible;
                }
                else
                {
                    Viewport.PreviewCamera(camera);
                    if (GameViewInfo != null)
                        GameViewInfo.Text = CameraLabel(camera) + EditorText.F("editor.game.fovSuffix",
                            ("fov", FormatNumber(camera.FovDeg ?? 60)));
                    if (GameCenterTitle != null) GameCenterTitle.Text = EditorText.T("editor.game.title");
                    if (GameCenterHint != null) GameCenterHint.Text = EditorText.T("editor.game.hint");
                }
            }
            else
            {
                CameraDef preview = string.IsNullOrEmpty(_previewCameraId) ? null : FindCamera(_previewCameraId);
                if (preview != null && !CameraHasPose(preview))
                {
                    _previewCameraId = null;
                    preview = null;
                }
                Viewport.PreviewCamera(preview);
            }

            if (StatusCamera != null) StatusCamera.Text = Viewport.CameraSummary;
            UpdateViewportStats();
            SendViewportCamera();
            SendViewportGrid();
            if (focus) Viewport.Focus();
        }

        private void SyncGameCameraCombo(string cameraId)
        {
            if (GameCameraCombo == null) return;
            _suppressComboEvents = true;
            try
            {
                for (int i = 0; i < GameCameraCombo.Items.Count; i++)
                {
                    var item = GameCameraCombo.Items[i] as ComboBoxItem;
                    var camera = item == null ? null : item.Tag as CameraDef;
                    if (camera != null && string.Equals(camera.Id, cameraId, StringComparison.Ordinal))
                    {
                        GameCameraCombo.SelectedIndex = i;
                        break;
                    }
                }
            }
            finally
            {
                _suppressComboEvents = false;
            }
        }

        private void ViewPreset_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressComboEvents || !_loaded || _document == null) return;
            var item = ViewPresetCombo.SelectedItem as ComboBoxItem;
            ApplyViewPreset(item == null ? "perspective" : (item.Tag as string ?? "perspective"));
            Viewport.Focus();
        }

        private void ApplyViewPreset(string preset)
        {
            if (Viewport == null) return;
            _previewCameraId = null;
            _suppressComboEvents = true;
            try
            {
                for (int i = 0; i < ViewPresetCombo.Items.Count; i++)
                {
                    var item = ViewPresetCombo.Items[i] as ComboBoxItem;
                    if (item != null && string.Equals(item.Tag as string, preset, StringComparison.Ordinal))
                    {
                        ViewPresetCombo.SelectedIndex = i;
                        break;
                    }
                }
            }
            finally
            {
                _suppressComboEvents = false;
            }

            if (_gameView)
            {
                _gameView = false;
                _suppressCenterTabs = true;
                SceneTab.IsChecked = true;
                _suppressCenterTabs = false;
                ApplyGameView(false);
            }

            Viewport.PreviewCamera(null);
            Viewport.ApplyViewPreset(preset);
            if (StatusCamera != null) StatusCamera.Text = Viewport.CameraSummary;
            UpdateViewportStats();
        }

        private void SelectViewPreset(int index)
        {
            if (ViewPresetCombo == null || index < 0 || index >= ViewPresetCombo.Items.Count) return;
            var item = ViewPresetCombo.Items[index] as ComboBoxItem;
            ApplyViewPreset(item == null ? "perspective" : (item.Tag as string ?? "perspective"));
        }

        private void CameraPreview_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressComboEvents || !_loaded || _document == null) return;
            var item = CameraPreviewCombo.SelectedItem as ComboBoxItem;
            var camera = item == null ? null : item.Tag as CameraDef;
            if (camera != null && !CameraHasPose(camera))
            {
                ShowToast(EditorText.T("editor.toast.cameraFollowsNodeNoPreview"));
                _suppressComboEvents = true;
                CameraPreviewCombo.SelectedIndex = 0;
                _suppressComboEvents = false;
                _previewCameraId = null;
                Viewport.PreviewCamera(null);
                if (StatusCamera != null) StatusCamera.Text = Viewport.CameraSummary;
                return;
            }

            _previewCameraId = camera == null ? null : camera.Id;
            if (!_gameView) Viewport.PreviewCamera(camera);
            if (StatusCamera != null) StatusCamera.Text = Viewport.CameraSummary;
            UpdateViewportStats();
            Viewport.Focus();
        }

        private void GameCamera_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressComboEvents || !_loaded || _document == null) return;
            var item = GameCameraCombo.SelectedItem as ComboBoxItem;
            var camera = item == null ? null : item.Tag as CameraDef;
            _gameCameraId = camera == null ? null : camera.Id;
            if (_gameView) ApplyGameView(false);
        }

        private void ReloadCameraCombo()
        {
            if (CameraPreviewCombo == null || GameCameraCombo == null || _document == null) return;
            var cameras = _document.Room.Cameras ?? new List<CameraDef>();

            _suppressComboEvents = true;
            try
            {
                CameraPreviewCombo.Items.Clear();
                CameraPreviewCombo.Items.Add(new ComboBoxItem
                {
                    Content = EditorText.T("editor.game.freeCamera"), Tag = null
                });
                int previewIndex = 1;
                int previewSelected = 0;
                foreach (var camera in cameras)
                {
                    if (camera == null) continue;
                    var item = new ComboBoxItem
                    {
                        Content = CameraLabel(camera),
                        Tag = camera
                    };
                    CameraPreviewCombo.Items.Add(item);
                    if (!string.IsNullOrEmpty(_previewCameraId) &&
                        string.Equals(camera.Id, _previewCameraId, StringComparison.Ordinal))
                    {
                        previewSelected = previewIndex;
                    }
                    previewIndex++;
                }
                CameraPreviewCombo.SelectedIndex = previewSelected;
                if (previewSelected == 0) _previewCameraId = null;

                GameCameraCombo.Items.Clear();
                int gameSelected = -1;
                int gameIndex = 0;
                foreach (var camera in cameras)
                {
                    if (camera == null) continue;
                    var item = new ComboBoxItem
                    {
                        Content = CameraLabel(camera) + (camera.Primary == true
                            ? EditorText.T("editor.game.primarySuffix")
                            : string.Empty),
                        Tag = camera
                    };
                    GameCameraCombo.Items.Add(item);
                    if (!string.IsNullOrEmpty(_gameCameraId) &&
                        string.Equals(camera.Id, _gameCameraId, StringComparison.Ordinal))
                    {
                        gameSelected = gameIndex;
                    }
                    gameIndex++;
                }

                if (gameSelected < 0 && cameras.Count > 0)
                {
                    var primary = _document.Room.PrimaryCamera();
                    if (primary != null)
                    {
                        for (int i = 0; i < GameCameraCombo.Items.Count; i++)
                        {
                            var item = GameCameraCombo.Items[i] as ComboBoxItem;
                            var camera = item == null ? null : item.Tag as CameraDef;
                            if (camera != null && string.Equals(camera.Id, primary.Id, StringComparison.Ordinal))
                            {
                                gameSelected = i;
                                break;
                            }
                        }
                    }
                    if (gameSelected < 0 && GameCameraCombo.Items.Count > 0) gameSelected = 0;
                }

                GameCameraCombo.SelectedIndex = gameSelected;
                var selectedItem = GameCameraCombo.SelectedItem as ComboBoxItem;
                var selectedCamera = selectedItem == null ? null : selectedItem.Tag as CameraDef;
                _gameCameraId = selectedCamera == null ? null : selectedCamera.Id;
            }
            finally
            {
                _suppressComboEvents = false;
            }

            if (_gameView)
            {
                ApplyGameView(false);
            }
            else if (!string.IsNullOrEmpty(_previewCameraId))
            {
                var preview = FindCamera(_previewCameraId);
                if (preview == null || !CameraHasPose(preview))
                {
                    _previewCameraId = null;
                    _suppressComboEvents = true;
                    CameraPreviewCombo.SelectedIndex = 0;
                    _suppressComboEvents = false;
                    Viewport.PreviewCamera(null);
                }
                else
                {
                    Viewport.PreviewCamera(preview);
                }
            }

            if (StatusCamera != null) StatusCamera.Text = Viewport.CameraSummary;
        }

        private void SelectPreviewCamera(string cameraId)
        {
            _previewCameraId = cameraId;
            if (CameraPreviewCombo != null)
            {
                _suppressComboEvents = true;
                try
                {
                    int selected = 0;
                    for (int i = 0; i < CameraPreviewCombo.Items.Count; i++)
                    {
                        var item = CameraPreviewCombo.Items[i] as ComboBoxItem;
                        var camera = item == null ? null : item.Tag as CameraDef;
                        if (cameraId == null && camera == null) { selected = i; break; }
                        if (camera != null && string.Equals(camera.Id, cameraId, StringComparison.Ordinal)) { selected = i; break; }
                    }
                    CameraPreviewCombo.SelectedIndex = selected;
                }
                finally
                {
                    _suppressComboEvents = false;
                }
            }

            if (_gameView)
            {
                _gameView = false;
                _suppressCenterTabs = true;
                SceneTab.IsChecked = true;
                _suppressCenterTabs = false;
                ApplyGameView(false);
            }
            else
            {
                Viewport.PreviewCamera(cameraId == null ? null : FindCamera(cameraId));
            }
            if (StatusCamera != null) StatusCamera.Text = Viewport.CameraSummary;
            UpdateViewportStats();
        }

        private CameraDef FindCamera(string id)
        {
            if (_document == null || string.IsNullOrEmpty(id)) return null;
            foreach (var camera in _document.Room.Cameras ?? new List<CameraDef>())
                if (camera != null && string.Equals(camera.Id, id, StringComparison.Ordinal)) return camera;
            return null;
        }

        private static bool CameraHasPose(CameraDef camera)
        {
            return camera != null && camera.Pos != null && camera.LookAt != null;
        }

        private static string CameraLabel(CameraDef camera)
        {
            if (camera == null) return EditorText.T("editor.game.cameraFallback");
            return string.IsNullOrEmpty(camera.Label) ? camera.Id : camera.Label;
        }

        private ObjectDef FindObjectForInstance(string instanceId)
        {
            if (_document == null || string.IsNullOrEmpty(instanceId)) return null;
            foreach (var obj in _document.Room.Objects ?? new List<ObjectDef>())
                if (obj != null && (string.Equals(obj.Node, instanceId, StringComparison.Ordinal) ||
                                    string.Equals(obj.Id, instanceId, StringComparison.Ordinal))) return obj;
            return null;
        }

        private SceneInstance FindInstanceForObject(ObjectDef obj)
        {
            if (_document == null || obj == null) return null;
            string id = string.IsNullOrEmpty(obj.Node) ? obj.Id : obj.Node;
            return FindInstance(id);
        }

        private SceneInstance FindInstance(string id)
        {
            if (_document == null || string.IsNullOrEmpty(id)) return null;
            foreach (var instance in _document.Scene.Instances ?? new List<SceneInstance>())
                if (instance != null && string.Equals(instance.Id, id, StringComparison.Ordinal)) return instance;
            return null;
        }

        private void Tool_Checked(object sender, RoutedEventArgs e)
        {
            var radio = sender as RadioButton;
            if (radio == null) return;
            _tool = radio.Tag as string ?? "select";
            if (Viewport != null) Viewport.SetTool(_tool);
            UpdateStatusTool();
            UpdateSelectionChrome();
        }

        private void SpaceToggle_Changed(object sender, RoutedEventArgs e)
        {
            _localSpace = SpaceButton != null && SpaceButton.IsChecked == true;
            if (SpaceButton != null)
                SpaceButton.Content = EditorText.T(_localSpace ? "editor.tool.spaceLocal" : "editor.tool.spaceWorld");
            if (Viewport != null) Viewport.SetLocalSpace(_localSpace);
            UpdateStatusTool();
        }

        private void SnapToggle_Changed(object sender, RoutedEventArgs e)
        {
            _snap = SnapButton != null && SnapButton.IsChecked == true;
            if (Viewport != null) Viewport.SetSnap(_snap);
            UpdateStatusTool();
            UpdateViewportStats();
        }

        private void OverlayToggle_Changed(object sender, RoutedEventArgs e)
        {
            _showOverlays = OverlayButton == null || OverlayButton.IsChecked == true;
            if (Viewport != null) Viewport.SetShowOverlays(_showOverlays);
        }

        private void FocusSelection()
        {
            if (_selection == null) return;
            if (_gameView)
            {
                _gameView = false;
                _suppressCenterTabs = true;
                SceneTab.IsChecked = true;
                _suppressCenterTabs = false;
                ApplyGameView(false);
            }
            Viewport.FocusSelection();
            Viewport.Focus();
        }

        private void UpdateViewportStats()
        {
            if (ViewportStats == null || Viewport == null) return;
            bool live = _viewportLive && Viewport.HasRenderFrame;
            RendererLabel.Text = EditorText.T(live ? "editor.realTime" : "editor.layout");
            ViewportStats.Text = Viewport.StatsSummary;
            HierarchyProxyNote.Text = EditorText.F("editor.previewStats",
                ("meshes", Viewport.MeshInstances.Count), ("proxies", Viewport.ProxyInstances.Count));
        }

        private void CompositionTarget_Rendering(object sender, EventArgs e)
        {
            _frameCount++;
            DateTime now = DateTime.UtcNow;
            double seconds = (now - _fpsStart).TotalSeconds;
            if (seconds < 1.0) return;
            if (StatusFps != null)
                StatusFps.Text = Math.Round(_frameCount / seconds).ToString(CultureInfo.InvariantCulture) + " fps";
            _frameCount = 0;
            _fpsStart = now;
        }

        // =====================================================================
        //  menus / adding objects
        // =====================================================================

        private void MenuBarButton_Click(object sender, RoutedEventArgs e)
        {
            var button = sender as Button;
            if (button == null) return;
            OpenMenu(button, button.ContextMenu);
            e.Handled = true;
        }

        private void OpenMenu(Button anchor, ContextMenu menu)
        {
            if (anchor == null || menu == null) return;
            menu.PlacementTarget = anchor;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
        }

        private void EditorMenuCommand_Click(object sender, RoutedEventArgs e)
        {
            var item = sender as MenuItem;
            if (item == null || !(item.Tag is string command)) return;
            ExecuteEditorCommand(command);
        }

        private void ExecuteEditorCommand(string command)
        {
            if (string.IsNullOrEmpty(command)) return;
            switch (command)
            {
                case "save":
                    SaveDocument(false);
                    break;
                case "export":
                    Export_Click(this, new RoutedEventArgs());
                    break;
                case "close":
                    Close();
                    break;
                case "undo":
                    _document?.Undo();
                    break;
                case "redo":
                    _document?.Redo();
                    break;
                case "focus":
                    FocusSelection();
                    break;
                case "delete":
                    DeleteSelection();
                    break;
                case "toggle:visible":
                    {
                        var instance = _selection as SceneInstance;
                        if (instance == null)
                        {
                            ShowToast(EditorText.T("editor.toast.selectInstanceFirst"));
                            break;
                        }
                        ExecuteCommand(new SetVisible(instance.Id, !instance.Visible),
                            instance.Visible ? EditorText.T("editor.toast.instanceHidden") : EditorText.T("editor.toast.instanceShown"));
                        break;
                    }
                case "view:perspective":
                    ApplyViewPreset("perspective");
                    break;
                case "view:top":
                    ApplyViewPreset("top");
                    break;
                case "view:front":
                    ApplyViewPreset("front");
                    break;
                case "view:left":
                    ApplyViewPreset("left");
                    break;
                case "view:grid":
                    _showGrid = !_showGrid;
                    Viewport.SetShowGrid(_showGrid);
                    SendViewportGrid();
                    ShowToast(EditorText.T(_showGrid ? "editor.toast.gridShown" : "editor.toast.gridHidden"));
                    break;
                case "view:space":
                    if (SpaceButton != null) SpaceButton.IsChecked = SpaceButton.IsChecked != true;
                    break;
                case "view:snap":
                    if (SnapButton != null) SnapButton.IsChecked = SnapButton.IsChecked != true;
                    break;
                case "view:overlays":
                    if (OverlayButton != null) OverlayButton.IsChecked = OverlayButton.IsChecked != true;
                    break;
                case "add:point":
                    AddLightOfType("point");
                    break;
                case "add:spot":
                    AddLightOfType("spot");
                    break;
                case "add:directional":
                    AddLightOfType("directional");
                    break;
                case "add:camera":
                    AddCameraFromView();
                    break;
                case "add:performance":
                    AddPerformanceFromMenu();
                    break;
                case "add:cue":
                    AddCueFromMenu();
                    break;
                case "help":
                    HelpOverlay.Visibility = Visibility.Visible;
                    break;
                case "about":
                    ShowMessage(EditorText.T("editor.dialog.aboutTitle"), EditorText.T("editor.dialog.aboutBody"));
                    break;
            }
        }

        private void AddLightOfType(string type)
        {
            if (_document == null) return;
            string prefix;
            SceneLight light = new SceneLight
            {
                ColorSrgb = "#FFE8C8",
                Shadows = true
            };

            if (string.Equals(type, "spot", StringComparison.Ordinal))
            {
                prefix = "spot";
                light.Type = SceneLightTypes.Spot;
                light.Pos = new[] { 2.0f, 2.6f, 1.8f };
                light.LookAt = new[] { 2.0f, 0.0f, 1.8f };
                light.Intensity = 8f;
                light.RangeM = 6f;
                light.SpotAngleDeg = 40f;
            }
            else if (string.Equals(type, "directional", StringComparison.Ordinal))
            {
                prefix = "sun";
                light.Type = SceneLightTypes.Directional;
                light.Pos = new[] { 0.0f, 4.0f, 0.0f };
                light.RotEulerDeg = new[] { 50f, -30f, 0f };
                light.Intensity = 1.2f;
            }
            else
            {
                prefix = "point";
                light.Type = SceneLightTypes.Point;
                light.Pos = new[] { 2.0f, 2.4f, 1.8f };
                light.Intensity = 6f;
                light.RangeM = 5f;
            }

            light.Id = UniqueLightId(prefix);
            string id = light.Id;
            if (!ExecuteCommand(new AddLight(light),
                EditorText.F("editor.toast.addedLight", ("type", LightTypeLabel(light.Type))))) return;

            var added = (_document.Scene.Lights ?? new List<SceneLight>())
                .FirstOrDefault(candidate => candidate != null && string.Equals(candidate.Id, id, StringComparison.Ordinal));
            if (added != null) ChangeSelection(added, true);
        }

        private string UniqueLightId(string prefix)
        {
            var used = new HashSet<string>(StringComparer.Ordinal);
            foreach (var light in _document == null ? new List<SceneLight>() : _document.Scene.Lights ?? new List<SceneLight>())
                if (light != null && !string.IsNullOrEmpty(light.Id)) used.Add(light.Id);
            int index = 1;
            while (used.Contains(prefix + "_" + index.ToString(CultureInfo.InvariantCulture)))
                index++;
            return prefix + "_" + index.ToString(CultureInfo.InvariantCulture);
        }

        private void AddCameraFromView()
        {
            if (_document == null) return;
            var used = new HashSet<string>(StringComparer.Ordinal);
            foreach (var existing in _document.Room.Cameras ?? new List<CameraDef>())
                if (existing != null && !string.IsNullOrEmpty(existing.Id)) used.Add(existing.Id);
            foreach (var zone in _document.Room.Zones ?? new List<ZoneDef>())
                if (zone != null && !string.IsNullOrEmpty(zone.Id)) used.Add(zone.Id);
            foreach (var obj in _document.Room.Objects ?? new List<ObjectDef>())
                if (obj != null && !string.IsNullOrEmpty(obj.Id)) used.Add(obj.Id);

            int index = 1;
            while (used.Contains("camera_" + index.ToString(CultureInfo.InvariantCulture))) index++;
            string id = "camera_" + index.ToString(CultureInfo.InvariantCulture);

            var camera = new CameraDef
            {
                Id = id,
                Label = EditorText.T("editor.newCameraLabel"),
                Pos = ToArray(Viewport.CameraPosition),
                LookAt = ToArray(Viewport.CameraTarget),
                FovDeg = 60,
                Primary = _document.Room.Cameras == null || _document.Room.Cameras.Count == 0
            };

            if (!ExecuteCommand(new SetCamera(camera), EditorText.T("editor.toast.cameraAdded"))) return;
            _gameCameraId = id;
            ReloadCameraCombo();
            var added = FindCamera(id);
            if (added != null) ChangeSelection(added, true);
        }

        private static float[] ToArray(System.Windows.Media.Media3D.Point3D point)
        {
            return new[] { (float)point.X, (float)point.Y, (float)point.Z };
        }

        private void AddPerformanceFromMenu()
        {
            if (_document == null) return;
            string id = UniqueId("performance",
                (_document.Room.Performances ?? new List<PerformanceDef>()).Select(p => p == null ? null : p.Id));
            var performance = new PerformanceDef
            {
                Id = id,
                Match = new PerformanceMatchDef { Verb = "use" },
                Body = new PerformanceBodyDef { Clip = string.Empty }
            };
            if (!ExecuteCommand(new SetPerformance(performance), EditorText.T("editor.toast.performanceAdded"))) return;

            var added = (_document.Room.Performances ?? new List<PerformanceDef>())
                .FirstOrDefault(candidate => candidate != null && string.Equals(candidate.Id, id, StringComparison.Ordinal));
            if (added != null) ChangeSelection(added, true);
        }

        private void AddCueFromMenu()
        {
            if (_document == null) return;
            var targetCamera = (_document.Room.Cameras ?? new List<CameraDef>())
                .FirstOrDefault(candidate => candidate != null && !string.IsNullOrEmpty(candidate.Id));
            if (targetCamera == null)
            {
                ShowToast(EditorText.T("editor.toast.cueNeedsCamera"));
                return;
            }

            string id = UniqueId("cue",
                (_document.Room.Cues ?? new List<CueDef>()).Select(c => c == null ? null : c.Id));
            // Default to a gaze cue with a valid trigger, so a freshly added cue can be saved
            // without editing anything (segment cues need a type:detail segment first).
            var cue = new CueDef
            {
                Id = id,
                On = CueEvents.GazeChanged,
                Gaze = "observer",
                Camera = targetCamera.Id
            };
            if (!ExecuteCommand(new AddCue(cue), EditorText.T("editor.toast.cueAdded"))) return;

            var added = (_document.Room.Cues ?? new List<CueDef>())
                .FirstOrDefault(candidate => candidate != null && string.Equals(candidate.Id, id, StringComparison.Ordinal));
            if (added != null) ChangeSelection(added, true);
        }

        private static string UniqueId(string prefix, IEnumerable<string> existing)
        {
            var used = new HashSet<string>(StringComparer.Ordinal);
            foreach (var id in existing)
                if (!string.IsNullOrEmpty(id)) used.Add(id);
            int index = 1;
            while (used.Contains(prefix + "_" + index.ToString(CultureInfo.InvariantCulture)))
                index++;
            return prefix + "_" + index.ToString(CultureInfo.InvariantCulture);
        }

        // =====================================================================
        //  chrome / keyboard / overlays
        // =====================================================================

        private void EditorBack_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void Window_StateChanged(object sender, EventArgs e)
        {
            if (MaxGlyph == null) return;
            MaxGlyph.Text = WindowState == WindowState.Maximized ? "" : "";
            WindowBorder.BorderThickness = WindowState == WindowState.Maximized ? new Thickness(0) : new Thickness(1);
        }

        private void Minimize_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState.Minimized;
        }

        private void Maximize_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void DragArea_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (IsInteractiveSource(e.OriginalSource as DependencyObject)) return;
            if (e.ClickCount == 2)
            {
                Maximize_Click(sender, new RoutedEventArgs());
                e.Handled = true;
                return;
            }
            if (e.ButtonState != MouseButtonState.Pressed) return;
            try { DragMove(); }
            catch { }
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
            bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;

            if (MessageOverlay.Visibility == Visibility.Visible)
            {
                if (e.Key == Key.Escape || e.Key == Key.Enter) MessageClose_Click(sender, new RoutedEventArgs());
                return;
            }
            if (ImportConflictOverlay.Visibility == Visibility.Visible)
            {
                if (e.Key == Key.Escape) ImportConflictCancel_Click(sender, new RoutedEventArgs());
                return;
            }
            if (CloseDialog.Visibility == Visibility.Visible)
            {
                if (e.Key == Key.Escape) CloseCancel_Click(sender, new RoutedEventArgs());
                return;
            }
            if (SettingsOverlay.Visibility == Visibility.Visible)
            {
                if (e.Key == Key.Escape)
                {
                    SettingsOverlay.Visibility = Visibility.Collapsed;
                    e.Handled = true;
                }
                return;
            }
            if (HelpOverlay.Visibility == Visibility.Visible)
            {
                if (e.Key == Key.Escape) HelpClose_Click(sender, new RoutedEventArgs());
                return;
            }

            if (e.Key == Key.Escape && Viewport != null && Viewport.IsDragging)
            {
                Viewport.CancelDrag();
                e.Handled = true;
                return;
            }

            if (ctrl && e.Key == Key.S)
            {
                SaveDocument(false);
                e.Handled = true;
                return;
            }

            bool textEditing = IsTextEditing();
            if (ctrl && !textEditing && e.Key == Key.Z)
            {
                if (shift) _document?.Redo(); else _document?.Undo();
                e.Handled = true;
                return;
            }
            if (ctrl && !textEditing && e.Key == Key.Y)
            {
                _document?.Redo();
                e.Handled = true;
                return;
            }

            if (textEditing) return;

            // 右键飞行时 WASD/QE 属于视口导航，不触发工具切换。
            if (Viewport != null && Viewport.IsMouseOver && Mouse.RightButton == MouseButtonState.Pressed)
            {
                switch (e.Key)
                {
                    case Key.W:
                    case Key.A:
                    case Key.S:
                    case Key.D:
                    case Key.Q:
                    case Key.E:
                        return;
                }
            }

            switch (e.Key)
            {
                case Key.F:
                    FocusSelection();
                    e.Handled = true;
                    break;
                case Key.Delete:
                    DeleteSelection();
                    e.Handled = true;
                    break;
                case Key.Q:
                    SelectTool.IsChecked = true;
                    e.Handled = true;
                    break;
                case Key.W:
                    MoveTool.IsChecked = true;
                    e.Handled = true;
                    break;
                case Key.E:
                    RotateTool.IsChecked = true;
                    e.Handled = true;
                    break;
                case Key.R:
                    ScaleTool.IsChecked = true;
                    e.Handled = true;
                    break;
                case Key.X:
                    if (SpaceButton != null) SpaceButton.IsChecked = SpaceButton.IsChecked != true;
                    e.Handled = true;
                    break;
                case Key.C:
                    if (SnapButton != null) SnapButton.IsChecked = SnapButton.IsChecked != true;
                    e.Handled = true;
                    break;
                case Key.D1:
                case Key.NumPad1:
                    SelectViewPreset(0);
                    e.Handled = true;
                    break;
                case Key.D2:
                case Key.NumPad2:
                    SelectViewPreset(1);
                    e.Handled = true;
                    break;
                case Key.D3:
                case Key.NumPad3:
                    SelectViewPreset(2);
                    e.Handled = true;
                    break;
                case Key.F1:
                    HelpOverlay.Visibility = Visibility.Visible;
                    e.Handled = true;
                    break;
                case Key.OemQuestion:
                    HelpOverlay.Visibility = Visibility.Visible;
                    e.Handled = true;
                    break;
                case Key.Escape:
                    if (_gameView)
                    {
                        _gameView = false;
                        _suppressCenterTabs = true;
                        SceneTab.IsChecked = true;
                        _suppressCenterTabs = false;
                        ApplyGameView(false);
                        ShowToast(EditorText.T("editor.toast.backToScene"));
                    }
                    else if (!string.IsNullOrEmpty(_previewCameraId))
                    {
                        SelectPreviewCamera(null);
                        ShowToast(EditorText.T("editor.toast.backToFreeCamera"));
                    }
                    else
                    {
                        ChangeSelection(null, false);
                    }
                    e.Handled = true;
                    break;
            }
        }

        // =====================================================================
        //  settings (editor-ui.md sections 4.12 and 6)
        // =====================================================================

        private void Settings_Click(object sender, RoutedEventArgs e)
        {
            OpenSettings("editor");
        }

        private void OpenSettings(string tab)
        {
            _settingsTab = tab;
            LoadSettingsControls();
            SettingsOverlay.Visibility = Visibility.Visible;
            ClampSettingsPanel();
            ShowSettingsPanel(tab);
            if (SettingsCommonTab != null)
            {
                _settingsLoading = true;
                try
                {
                    SettingsCommonTab.IsChecked = tab == "common";
                    SettingsEditorTab.IsChecked = tab == "editor";
                }
                finally
                {
                    _settingsLoading = false;
                }
            }
            SettingsScroll.ScrollToTop();
        }

        private void SettingsTab_Checked(object sender, RoutedEventArgs e)
        {
            if (!_loaded || _settingsLoading) return;
            string tab = (sender as FrameworkElement)?.Tag as string;
            if (string.IsNullOrEmpty(tab)) return;
            _settingsTab = tab;
            ShowSettingsPanel(tab);
        }

        private void ShowSettingsPanel(string tab)
        {
            if (SettingsCommonPanel == null) return;
            SettingsCommonPanel.Visibility = tab == "editor" ? Visibility.Collapsed : Visibility.Visible;
            SettingsEditorPanel.Visibility = tab == "editor" ? Visibility.Visible : Visibility.Collapsed;
            SettingsScopeHint.Text = EditorText.T(tab == "editor" ? "settings.scopeEditor" : "settings.scopeCommon");
            SettingsScroll.ScrollToTop();
        }

        private void SettingsClose_Click(object sender, RoutedEventArgs e)
        {
            SettingsOverlay.Visibility = Visibility.Collapsed;
        }

        private void SettingsDone_Click(object sender, RoutedEventArgs e)
        {
            SettingsOverlay.Visibility = Visibility.Collapsed;
        }

        private void SettingsBackdrop_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (ReferenceEquals(e.OriginalSource, SettingsOverlay))
                SettingsOverlay.Visibility = Visibility.Collapsed;
        }

        private void SettingsReset_Click(object sender, RoutedEventArgs e)
        {
            if (_settingsTab == "editor")
            {
                // Editor preferences changed inside a project are written to the project overlay
                // (settings.md section 3.2). Restoring the page clears that overlay, so the app-level
                // defaults apply again instead of leaving this project permanently pinned.
                SaveProjectOverlay(null);
                _editorSettings = EditorSettings.Clone(_settings.Editor);
                ApplyEditorSettings();
            }
            else
            {
                _settings.Common = new CommonSettings();
                ThemeManager.Apply(_settings.Common.Theme);
                LocalizationManager.Instance.SetLanguage(_settings.Common.Language);
                ApplyCommonSettings(true);
                BuildTree();
                UpdateDocumentState();
                UpdateSelectionChrome();
                SaveSettings();
            }

            LoadSettingsControls();
            ShowSettingsPanel(_settingsTab);
            ShowToast(EditorText.T("toast.pageReset"));
        }

        private void SaveSettings()
        {
            if (!SettingsStore.Save(_paths, _settings))
                ShowToast(EditorText.T("toast.settingsSaveFailed"));
        }

        /// <summary>
        /// Persists editor preferences to this project's overlay. The app layer keeps its own values;
        /// the overlay wins per key when the project is opened again (settings.md section 3.2).
        /// </summary>
        private void SaveProjectOverlay(EditorSettings values)
        {
            if (string.IsNullOrEmpty(_projectDirectory)) return;
            var overlay = new EditorSettingsOverride();
            if (values != null)
            {
                overlay.GridVisible = values.GridVisible;
                overlay.GridSnap = values.GridSnap;
                overlay.GridSize = values.GridSize;
                overlay.AngleSnapDeg = values.AngleSnapDeg;
                overlay.ScaleSnap = values.ScaleSnap;
                overlay.AutosaveMinutes = values.AutosaveMinutes;
                overlay.UndoLimit = values.UndoLimit;
                overlay.ViewportCameraSpeed = values.ViewportCameraSpeed;
                overlay.ShowStats = values.ShowStats;
                overlay.ShowGizmos = values.ShowGizmos;
                overlay.ImportScale = values.ImportScale;
                overlay.ValidateOnSave = values.ValidateOnSave;
            }
            overlay.Normalize();
            var result = ProjectSettingsStore.Save(_projectDirectory, overlay);
            if (!result.Success) ShowToast(EditorText.T("toast.settingsSaveFailed"));
        }

        private void LoadSettingsControls()
        {
            _settingsLoading = true;
            try
            {
                SelectByTag(SettingsThemeCombo, _settings.Common.Theme);
                SettingsUiScaleSlider.Value = _settings.Common.UiScale;
                SettingsUiScaleValue.Text = _settings.Common.UiScale.ToString("0.00", CultureInfo.InvariantCulture) + "×";
                SettingsReduceMotionSwitch.IsChecked = _settings.Common.ReduceMotion;
                SelectByTag(SettingsStartPageCombo, _settings.Common.StartPage);
                SelectByTag(SettingsLanguageCombo, LocalizationManager.Instance.Language);

                SettingsGridSwitch.IsChecked = _editorSettings.GridVisible;
                SettingsSnapSwitch.IsChecked = _editorSettings.GridSnap;
                SelectByTag(SettingsGridSizeCombo, _editorSettings.GridSize.ToString("0.##", CultureInfo.InvariantCulture));
                SelectByTag(SettingsAngleCombo, _editorSettings.AngleSnapDeg.ToString("0.##", CultureInfo.InvariantCulture));
                SelectByTag(SettingsAutosaveCombo, _editorSettings.AutosaveMinutes.ToString("0.##", CultureInfo.InvariantCulture));
                SettingsCameraSlider.Value = _editorSettings.ViewportCameraSpeed;
                SettingsCameraValue.Text = _editorSettings.ViewportCameraSpeed.ToString("0.00", CultureInfo.InvariantCulture) + "×";
                SettingsStatsSwitch.IsChecked = _editorSettings.ShowStats;
            }
            finally
            {
                _settingsLoading = false;
            }
        }

        private static void SelectByTag(ComboBox combo, string value)
        {
            if (combo == null) return;
            foreach (ComboBoxItem item in combo.Items)
            {
                if (string.Equals(item.Tag as string, value, StringComparison.Ordinal))
                {
                    combo.SelectedItem = item;
                    return;
                }
            }
            if (combo.Items.Count > 0) combo.SelectedIndex = 0;
        }

        private static double TagDouble(ComboBox combo, double fallback)
        {
            string text = combo == null ? null : combo.SelectedValue as string;
            double value;
            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) ? value : fallback;
        }

        private void CommonSetting_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (!_loaded || _settingsLoading) return;
            _settings.Common.Theme = SettingsThemeCombo.SelectedValue as string ?? "dark";
            _settings.Common.StartPage = SettingsStartPageCombo.SelectedValue as string ?? "home";
            SaveSettings();
            ThemeManager.Apply(_settings.Common.Theme);
        }

        private void CommonSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (!_loaded || _settingsLoading) return;
            _settings.Common.UiScale = Math.Round(e.NewValue, 2);
            SettingsUiScaleValue.Text = _settings.Common.UiScale.ToString("0.00", CultureInfo.InvariantCulture) + "×";
            ApplyCommonSettings(true);
            SaveSettings();
        }

        private void CommonToggle_Changed(object sender, RoutedEventArgs e)
        {
            if (!_loaded || _settingsLoading) return;
            _settings.Common.ReduceMotion = SettingsReduceMotionSwitch.IsChecked == true;
            SaveSettings();
        }

        private void LanguageCombo_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (!_loaded || _settingsLoading) return;
            string code = SettingsLanguageCombo.SelectedValue as string;
            if (string.IsNullOrEmpty(code)) return;
            if (string.Equals(code, LocalizationManager.Instance.Language, StringComparison.Ordinal)) return;
            _settings.Common.Language = code;
            LocalizationManager.Instance.SetLanguage(code);
            // Loc bindings refresh themselves; code-generated labels are rebuilt here.
            BuildTree();
            ShowSettingsPanel(_settingsTab);
            UpdateDocumentState();
            UpdateSelectionChrome();
            UpdateViewportStats();
            SaveSettings();
        }

        private void EditorCombo_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (!_loaded || _settingsLoading) return;
            double grid = TagDouble(SettingsGridSizeCombo, _editorSettings.GridSize);
            double angle = TagDouble(SettingsAngleCombo, _editorSettings.AngleSnapDeg);
            double autosave = TagDouble(SettingsAutosaveCombo, _editorSettings.AutosaveMinutes);
            _editorSettings.GridSize = grid;
            _editorSettings.AngleSnapDeg = angle;
            _editorSettings.AutosaveMinutes = autosave;
            ApplyEditorSettings();
            SaveProjectOverlay(_editorSettings);
        }

        private void EditorToggle_Changed(object sender, RoutedEventArgs e)
        {
            if (!_loaded || _settingsLoading) return;
            _editorSettings.GridVisible = SettingsGridSwitch.IsChecked == true;
            _editorSettings.GridSnap = SettingsSnapSwitch.IsChecked == true;
            _editorSettings.ShowStats = SettingsStatsSwitch.IsChecked == true;
            ApplyEditorSettings();
            SaveProjectOverlay(_editorSettings);
        }

        private void EditorSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (!_loaded || _settingsLoading) return;
            _editorSettings.ViewportCameraSpeed = Math.Round(e.NewValue, 2);
            SettingsCameraValue.Text = _editorSettings.ViewportCameraSpeed.ToString("0.00", CultureInfo.InvariantCulture) + "×";
            Viewport.CameraSpeed = _editorSettings.ViewportCameraSpeed;
            SaveProjectOverlay(_editorSettings);
        }

        private void ApplyCommonSettings(bool resizeViewport)
        {
            double scale = Math.Max(0.75, Math.Min(2.0, _settings.Common.UiScale));
            if (WindowScale != null)
            {
                WindowScale.ScaleX = scale;
                WindowScale.ScaleY = scale;
            }
            ThemeManager.Apply(_settings.Common.Theme);
            ClampSettingsPanel();
            if (resizeViewport) SendViewportSize();
        }

        private void ApplyEditorSettings()
        {
            if (Viewport == null) return;
            Viewport.SetSnapSizes(_editorSettings.GridSize, _editorSettings.AngleSnapDeg, _editorSettings.ScaleSnap);
            Viewport.SetGridSize(_editorSettings.GridSize);
            Viewport.CameraSpeed = _editorSettings.ViewportCameraSpeed;
            _snap = _editorSettings.GridSnap;
            _showGrid = _editorSettings.GridVisible;
            _showOverlays = _editorSettings.ShowGizmos;
            Viewport.SetSnap(_snap);
            Viewport.SetShowGrid(_showGrid);
            Viewport.SetShowOverlays(_showOverlays);
            if (SnapButton != null) SnapButton.IsChecked = _snap;
            if (OverlayButton != null) OverlayButton.IsChecked = _showOverlays;
            if (_document != null) _document.UndoLimit = _editorSettings.UndoLimit;
            ApplyStatsVisibility();
            ApplyAutosave();
            SendViewportGrid();
            UpdateViewportStats();
            UpdateStatusTool();
        }

        private void ApplyStatsVisibility()
        {
            if (ViewportStats != null)
                ViewportStats.Visibility = _editorSettings.ShowStats ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ApplyAutosave()
        {
            if (_autosaveTimer == null) return;
            _autosaveTimer.Stop();
            if (_editorSettings.AutosaveMinutes <= 0) return;
            _autosaveTimer.Interval = TimeSpan.FromMinutes(_editorSettings.AutosaveMinutes);
            _autosaveTimer.Start();
        }

        private void AutosaveTimer_Tick(object sender, EventArgs e)
        {
            if (_closed || _document == null || !_document.IsDirty) return;
            if (IsTextEditing()) return;
            SaveDocument(true);
        }

        private void SettingsOverlay_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            ClampSettingsPanel();
        }

        private void ClampSettingsPanel()
        {
            if (SettingsOverlay == null || SettingsPanel == null) return;
            SettingsPanel.MaxWidth = Math.Max(360, SettingsOverlay.ActualWidth - 64);
            SettingsPanel.MaxHeight = Math.Max(300, SettingsOverlay.ActualHeight - 64);
        }

        private void Help_Click(object sender, RoutedEventArgs e)
        {
            HelpOverlay.Visibility = Visibility.Visible;
        }

        private void HelpClose_Click(object sender, RoutedEventArgs e)
        {
            HelpOverlay.Visibility = Visibility.Collapsed;
        }

        private void HelpBackdrop_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (ReferenceEquals(e.OriginalSource, HelpOverlay)) HelpOverlay.Visibility = Visibility.Collapsed;
        }

        private void CloseDialogBackdrop_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (ReferenceEquals(e.OriginalSource, CloseDialog)) CloseDialog.Visibility = Visibility.Collapsed;
        }

        private void CloseCancel_Click(object sender, RoutedEventArgs e)
        {
            CloseDialog.Visibility = Visibility.Collapsed;
        }

        private void CloseDiscard_Click(object sender, RoutedEventArgs e)
        {
            _allowClose = true;
            Close();
        }

        private void CloseSave_Click(object sender, RoutedEventArgs e)
        {
            if (!SaveDocument(false)) return;
            _allowClose = true;
            Close();
        }

        private void MessageClose_Click(object sender, RoutedEventArgs e)
        {
            MessageOverlay.Visibility = Visibility.Collapsed;
            if (_loadFailed) Close();
        }

        private void ShowMessage(string title, string message)
        {
            if (MessageTitle == null) return;
            MessageTitle.Text = title;
            MessageText.Text = message;
            MessageOverlay.Visibility = Visibility.Visible;
        }

        private void ShowToast(string message)
        {
            if (Toast == null || string.IsNullOrEmpty(message)) return;
            _toastTimer.Stop();
            ToastText.Text = message;
            Toast.Visibility = Visibility.Visible;
            _toastTimer.Stop();
            _toastTimer.Start();

            if (_settings.Common.ReduceMotion)
            {
                Toast.BeginAnimation(OpacityProperty, null);
                Toast.Opacity = 1;
                return;
            }

            Toast.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120)));
        }

        private void ToastTimer_Tick(object sender, EventArgs e)
        {
            _toastTimer.Stop();
            if (_settings.Common.ReduceMotion)
            {
                Toast.BeginAnimation(OpacityProperty, null);
                Toast.Opacity = 0;
                Toast.Visibility = Visibility.Collapsed;
                return;
            }

            var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(180));
            fade.Completed += (s, args) =>
            {
                Toast.Visibility = Visibility.Collapsed;
                Toast.Opacity = 0;
            };
            Toast.BeginAnimation(OpacityProperty, fade);
        }

        private void UpdateDocumentState()
        {
            if (SaveStatus == null) return;
            bool dirty = _document != null && _document.IsDirty;
            DirtyDot.Visibility = dirty ? Visibility.Visible : Visibility.Collapsed;
            string state = EditorText.T(dirty ? "editor.unsaved" : "editor.saved");
            SaveStatus.Text = state;
            if (StatusSave != null) StatusSave.Text = state;
            if (UndoButton != null) UndoButton.IsEnabled = _document != null && _document.CanUndo;
            if (RedoButton != null) RedoButton.IsEnabled = _document != null && _document.CanRedo;
            if (ProjectTitle != null && _project != null) ProjectTitle.Text = _project.Title;
            if (_project != null)
                Title = _project.Title + (dirty ? " *" : string.Empty) + " — " + EditorText.T("editor.windowTitle");
        }

        private void UpdateSelectionChrome()
        {
            if (ViewportSelection == null || StatusSelection == null) return;
            if (_selection == null)
            {
                ViewportSelection.Text = EditorText.T("editor.viewport.noSelection");
                StatusSelection.Text = ToolLabel(_tool) + " · " + EditorText.T("editor.viewport.noSelection");
                UpdateStatusTool();
                return;
            }

            string kind = SelectionKind(_selection);
            string title = SelectionTitle(_selection);
            ViewportSelection.Text = kind + " · " + title;
            StatusSelection.Text = ToolLabel(_tool) + " · " + kind + " · " + title;
            UpdateStatusTool();
        }

        private void UpdateStatusTool()
        {
            if (StatusTool == null) return;
            StatusTool.Text = ToolLabel(_tool) + " · "
                + EditorText.T(_localSpace ? "editor.tool.spaceLocal" : "editor.tool.spaceWorld")
                + (_snap ? " · " + EditorText.T("editor.viewport.snap") : string.Empty);
        }

        private static string ToolLabel(string tool)
        {
            if (tool == "move") return EditorText.T("editor.tool.move");
            if (tool == "rotate") return EditorText.T("editor.tool.rotate");
            if (tool == "scale") return EditorText.T("editor.tool.scale");
            return EditorText.T("editor.tool.select");
        }

        private static string SelectionKind(object selection)
        {
            if (selection is SceneInstance) return EditorText.T("editor.type.instance");
            if (selection is ObjectDef) return EditorText.T("editor.type.object");
            if (selection is EditorAnchorSelection) return EditorText.T("editor.type.anchor");
            if (selection is CameraDef) return EditorText.T("editor.type.camera");
            if (selection is PerformanceDef) return EditorText.T("editor.type.performance");
            if (selection is CueDef) return EditorText.T("editor.type.cue");
            if (selection is SceneLight) return EditorText.T("editor.type.light");
            if (selection is ZoneDef) return EditorText.T("editor.type.zone");
            if (selection is EditorSceneEnvironment) return EditorText.T("editor.type.environment");
            return EditorText.T("editor.type.generic");
        }

        private static string SelectionTitle(object selection)
        {
            var instance = selection as SceneInstance;
            if (instance != null) return EditorProject.DisplayName(instance);
            var obj = selection as ObjectDef;
            if (obj != null) return obj.Label ?? obj.Id;
            var anchor = selection as EditorAnchorSelection;
            if (anchor != null) return anchor.Anchor.Id;
            var camera = selection as CameraDef;
            if (camera != null) return camera.Label ?? camera.Id;
            var performance = selection as PerformanceDef;
            if (performance != null) return performance.Id;
            var cue = selection as CueDef;
            if (cue != null) return cue.Id;
            var light = selection as SceneLight;
            if (light != null) return light.Id;
            var zone = selection as ZoneDef;
            if (zone != null) return zone.Label ?? zone.Id;
            return EditorText.T("editor.tree.sceneEnvironment");
        }

        private static string LightTypeLabel(string type)
        {
            if (string.Equals(type, SceneLightTypes.Ambient, StringComparison.Ordinal))
                return EditorText.T("editor.light.ambient");
            if (string.Equals(type, SceneLightTypes.Directional, StringComparison.Ordinal))
                return EditorText.T("editor.light.directional");
            if (string.Equals(type, SceneLightTypes.Point, StringComparison.Ordinal))
                return EditorText.T("editor.light.point");
            if (string.Equals(type, SceneLightTypes.Spot, StringComparison.Ordinal))
                return EditorText.T("editor.light.spot");
            return type ?? EditorText.T("editor.light.fallback");
        }

        private static bool IsTextEditing()
        {
            DependencyObject focused = Keyboard.FocusedElement as DependencyObject;
            while (focused != null)
            {
                if (focused is TextBoxBase || focused is ComboBox) return true;
                focused = VisualTreeHelper.GetParent(focused);
            }
            return false;
        }

        private static bool IsInteractiveSource(DependencyObject source)
        {
            return FindAncestor<ButtonBase>(source) != null ||
                   FindAncestor<TextBoxBase>(source) != null ||
                   FindAncestor<ComboBox>(source) != null ||
                   FindAncestor<Slider>(source) != null;
        }

        private static T FindAncestor<T>(DependencyObject source) where T : DependencyObject
        {
            while (source != null)
            {
                var match = source as T;
                if (match != null) return match;
                if (source is Visual || source is System.Windows.Media.Media3D.Visual3D)
                    source = VisualTreeHelper.GetParent(source);
                else
                    source = LogicalTreeHelper.GetParent(source);
            }
            return null;
        }

        // =====================================================================
        //  tiny helpers
        // =====================================================================

        private static float[] Copy(float[] values, float fallback)
        {
            if (values != null && values.Length >= 3) return new[] { values[0], values[1], values[2] };
            return new[] { fallback, fallback, fallback };
        }

        private bool TryReadVector(TextBox[] boxes, string label, out float[] values)
        {
            values = null;
            if (boxes == null || boxes.Length < 3)
            {
                ShowToast(EditorText.F("editor.toast.missingInput", ("label", label)));
                return false;
            }

            var result = new float[3];
            for (int i = 0; i < 3; i++)
            {
                if (!float.TryParse(boxes[i].Text, NumberStyles.Float, CultureInfo.InvariantCulture, out result[i]))
                {
                    ShowToast(EditorText.F("editor.toast.needThreeNumbers", ("label", label)));
                    return false;
                }
            }
            values = result;
            return true;
        }

        private bool TryParseFloat(string text, string label, out float value)
        {
            if (!float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
            {
                ShowToast(EditorText.F("editor.toast.needNumber", ("label", label)));
                return false;
            }
            return true;
        }

        private bool TryParseOptionalDouble(string text, out double? value)
        {
            return TryParseOptionalNumber(text, "editor.toast.fovNeedNumber", out value);
        }

        private bool TryParseOptionalNumber(string text, string errorKey, out double? value)
        {
            value = null;
            if (string.IsNullOrWhiteSpace(text)) return true;
            double parsed;
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed))
            {
                ShowToast(EditorText.T(errorKey));
                return false;
            }
            value = parsed;
            return true;
        }

        private static string FormatNumber(float value)
        {
            return value.ToString("0.###", CultureInfo.InvariantCulture);
        }

        private static string FormatNumber(double value)
        {
            return value.ToString("0.###", CultureInfo.InvariantCulture);
        }

        private static string SafeFileName(string title)
        {
            string value = string.IsNullOrWhiteSpace(title) ? "airoom_project" : title.Trim();
            foreach (char c in Path.GetInvalidFileNameChars())
                value = value.Replace(c, '_');
            return value;
        }
    }
}
