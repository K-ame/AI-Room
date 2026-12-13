using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Shapes;
using System.Windows.Threading;
using AIRoom.Core;
using AIRoom.Editing;
using AIRoom.Shell.Localization;

namespace AIRoom.Shell.Editor
{
    /// <summary>One completed viewport transform gesture. The window turns it into an undoable command.</summary>
    public sealed class TransformCommit
    {
        public object Target { get; set; }
        public float[] OldPosition { get; set; }
        public float[] NewPosition { get; set; }
        public float[] OldRotation { get; set; }
        public float[] NewRotation { get; set; }
        public float[] OldScale { get; set; }
        public float[] NewScale { get; set; }
        public float[] OldLookAt { get; set; }
        public float[] NewLookAt { get; set; }
    }

    /// <summary>
    /// WPF 3D scene view. Scene geometry, camera navigation and editing data are real; the sample glTF only
    /// contains node transforms, so readable proxy volumes stand in for imported meshes.
    /// </summary>
    public sealed class SceneViewport : Grid
    {
        private sealed class VisualEntry
        {
            public GeometryModel3D Model;
            public Material Base;
            public Material Selected;
            public Material Hover;
            public Material Hidden;
            public object Tag;
        }

        private sealed class GizmoHandle
        {
            public GizmoHandle(string mode, int axis) { Mode = mode; Axis = axis; }
            public string Mode { get; }
            public int Axis { get; }
        }

        private sealed class Ray
        {
            public Ray(Point3D origin, Vector3D direction) { Origin = origin; Direction = direction; }
            public Point3D Origin { get; }
            public Vector3D Direction { get; }
        }

        private readonly Viewport3D _viewport = new Viewport3D();
        private readonly Viewport3D _overlay = new Viewport3D();
        private readonly Image _frameImage = new Image
        {
            Stretch = Stretch.Fill,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
            SnapsToDevicePixels = true
        };
        private readonly ModelVisual3D _worldVisual = new ModelVisual3D();
        private readonly ModelVisual3D _overlayVisual = new ModelVisual3D();
        private readonly Model3DGroup _world = new Model3DGroup();
        private readonly Model3DGroup _overlayWorld = new Model3DGroup();
        private readonly PerspectiveCamera _camera = new PerspectiveCamera();
        private readonly PerspectiveCamera _overlayCamera = new PerspectiveCamera();
        private readonly Dictionary<GeometryModel3D, VisualEntry> _visuals = new Dictionary<GeometryModel3D, VisualEntry>();
        private readonly Dictionary<GeometryModel3D, object> _hitTags = new Dictionary<GeometryModel3D, object>();
        private readonly Dictionary<GeometryModel3D, GizmoHandle> _gizmoHits = new Dictionary<GeometryModel3D, GizmoHandle>();
        private readonly Dictionary<object, Rect3D> _bounds = new Dictionary<object, Rect3D>();
        private readonly Dictionary<object, Point3D> _focusPoints = new Dictionary<object, Point3D>();
        private readonly Dictionary<object, Point3D> _pivots = new Dictionary<object, Point3D>();
        private readonly Dictionary<ObjectDef, Point3D> _objectFocus = new Dictionary<ObjectDef, Point3D>();

        private readonly Canvas _axisWidget;
        private readonly Line[] _axisLines = new Line[3];
        private readonly TextBlock[] _axisLabels = new TextBlock[3];
        private readonly DispatcherTimer _flyTimer;

        private SceneDefinition _scene;
        private RoomDefinition _room;
        private object _selected;
        private object _hovered;
        private string _tool = "select";
        private bool _localSpace;
        private bool _snapEnabled;
        private double _snapPosition = 0.25;
        private double _snapAngleDeg = 15.0;
        private double _snapScale = 0.1;
        private double _gridSize = 0.5;
        private double _cameraSpeed = 1.0;
        private bool _showOverlays = true;
        private bool _showGrid = true;
        private bool _focused;
        private bool _suppressCameraEvent;
        private int _proxyCount;

        private Point _lastPoint;
        private bool _orbiting;
        private bool _panning;
        private bool _looking;

        private Point3D _pivot = new Point3D(2.0, 1.1, 1.8);
        private Point3D _eye;
        private double _yaw = 32.0;
        private double _pitch = 20.0;
        private double _distance = 8.8;
        private CameraDef _previewCamera;

        private bool _dragActive;
        private bool _dragMoved;
        private GizmoHandle _dragHandle;
        private object _dragTarget;
        private Point _dragStartMouse;
        private Point3D _dragStartPivot;
        private Vector3D _dragAxis;
        private double _dragAxisStart;
        private Point3D _dragPlaneStart;
        private double _dragStartAngle;
        private double _dragGizmoSize;
        private float[] _dragOldPos;
        private float[] _dragOldRot;
        private float[] _dragOldScale;
        private float[] _dragOldLookAt;

        private static readonly MeshGeometry3D UnitBox = CreateUnitBox();
        private static readonly MeshGeometry3D UnitCone = CreateCone();
        private static readonly MeshGeometry3D UnitTorus = CreateTorus();

        public SceneViewport()
        {
            ClipToBounds = true;
            Background = new LinearGradientBrush
            {
                StartPoint = new Point(0.5, 0),
                EndPoint = new Point(0.5, 1),
                GradientStops = new GradientStopCollection
                {
                    new GradientStop(Color.FromRgb(44, 48, 57), 0),
                    new GradientStop(Color.FromRgb(31, 34, 40), 0.55),
                    new GradientStop(Color.FromRgb(18, 20, 24), 1)
                }
            };

            _camera.FieldOfView = 60;
            _camera.NearPlaneDistance = 0.03;
            _camera.FarPlaneDistance = 500;
            _overlayCamera.FieldOfView = 60;
            _overlayCamera.NearPlaneDistance = 0.03;
            _overlayCamera.FarPlaneDistance = 500;
            _viewport.Camera = _camera;
            _overlay.Camera = _overlayCamera;

            _viewport.Children.Add(new ModelVisual3D
            {
                Content = new AmbientLight(Color.FromRgb(84, 90, 102))
            });
            _viewport.Children.Add(new ModelVisual3D
            {
                Content = new DirectionalLight(Color.FromRgb(255, 246, 228), new Vector3D(-0.6, -1.0, -0.45))
            });
            _viewport.Children.Add(new ModelVisual3D
            {
                Content = new DirectionalLight(Color.FromRgb(96, 116, 150), new Vector3D(0.65, -0.35, 0.7))
            });
            _viewport.Children.Add(new ModelVisual3D
            {
                Content = new DirectionalLight(Color.FromRgb(58, 62, 72), new Vector3D(0.2, 0.7, -1.0))
            });
            _viewport.Children.Add(_worldVisual);
            _worldVisual.Content = _world;
            _overlay.Children.Add(_overlayVisual);
            _overlayVisual.Content = _overlayWorld;

            Children.Add(_viewport);
            Children.Add(_frameImage);
            Children.Add(_overlay);
            RenderOptions.SetBitmapScalingMode(_frameImage, BitmapScalingMode.Linear);

            _axisWidget = CreateAxisWidget();
            Children.Add(_axisWidget);

            _eye = _pivot + OffsetFromAngles(_yaw, _pitch) * _distance;

            Focusable = true;
            MouseLeftButtonDown += OnViewportLeftDown;
            MouseRightButtonDown += OnViewportRightDown;
            MouseDown += OnViewportMiddleDown;
            MouseMove += OnViewportMouseMove;
            MouseUp += OnViewportMouseUp;
            MouseWheel += OnViewportMouseWheel;
            Loaded += (_, __) =>
            {
                if (!_focused)
                {
                    _focused = true;
                    UpdateCamera();
                }
            };

            _flyTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
            _flyTimer.Tick += FlyTimer_Tick;
            _flyTimer.Start();
        }

        public event Action<object> SelectionRequested;
        public event Action CameraChanged;
        public event Action<TransformCommit> TransformCommitted;

        public object Selected => _selected;
        public bool IsDragging => _dragActive;
        public bool LocalSpace => _localSpace;
        public bool SnapEnabled => _snapEnabled;
        /// <summary>The pose currently on screen: the preview camera while game view is active, else the orbit eye.</summary>
        public Point3D CameraPosition => _previewCamera != null ? _camera.Position : _eye;
        public Point3D CameraTarget => _previewCamera != null ? _camera.Position + _camera.LookDirection : _pivot;

        public string CameraSummary => _previewCamera == null
            ? LocalizationManager.Instance.Format("editor.viewport.cameraSummary",
                ("distance", _distance.ToString("0.0", CultureInfo.InvariantCulture)))
            : LocalizationManager.Instance.Format("editor.viewport.cameraPreview",
                ("name", string.IsNullOrEmpty(_previewCamera.Label) ? _previewCamera.Id : _previewCamera.Label));

        public string StatsSummary => LocalizationManager.Instance.Format("editor.viewport.stats",
            ("instances", _scene == null || _scene.Instances == null ? 0 : _scene.Instances.Count),
            ("meshes", _proxyCount));

        public double FieldOfView => _camera.FieldOfView;
        public bool HasRenderFrame => _frameImage.Source != null;

        /// <summary>Shows the latest Unity frame above the proxy world; the overlay still draws on top.</summary>
        public void SetRenderFrame(ImageSource frame)
        {
            if (frame == null)
            {
                ClearRenderFrame();
                return;
            }
            bool first = _frameImage.Source == null;
            _frameImage.Source = frame;
            _frameImage.Visibility = Visibility.Visible;
            // The real render fully covers the proxy world. Collapsing it keeps the WPF 3D
            // scene from compositing underneath the bitmap.
            _viewport.Visibility = Visibility.Collapsed;
            if (first) RebuildOverlay();
        }

        public void ClearRenderFrame()
        {
            bool had = _frameImage.Source != null;
            _frameImage.Source = null;
            _frameImage.Visibility = Visibility.Collapsed;
            _viewport.Visibility = Visibility.Visible;
            if (had) RebuildOverlay();
        }

        public void SetProject(ProjectDocument document)
        {
            if (document == null) throw new ArgumentNullException(nameof(document));
            _scene = document.Scene;
            _room = document.Room;
            Rebuild();
        }

        public void Refresh()
        {
            if (_scene == null) return;
            Rebuild();
        }

        public void SetSelection(object selection)
        {
            _selected = selection;
            ApplyMaterials();
            RebuildOverlay();
        }

        public void SetTool(string tool)
        {
            _tool = tool ?? "select";
            RebuildOverlay();
        }

        public void SetLocalSpace(bool local)
        {
            _localSpace = local;
            RebuildOverlay();
        }

        public void SetSnap(bool enabled)
        {
            _snapEnabled = enabled;
        }

        /// <summary>
        /// Applies editor.grid_size / angle_snap_deg / scale_snap (settings.md section 5). A zero angle
        /// or scale snap means "off" for that axis; position snap follows grid_size and is never zero.
        /// </summary>
        public void SetSnapSizes(double position, double angleDeg, double scale)
        {
            if (position > 0) _snapPosition = position;
            _snapAngleDeg = angleDeg > 0 ? angleDeg : 0;
            _snapScale = scale > 0 ? scale : 0;
        }

        public void SetGridSize(double size)
        {
            if (size > 0) _gridSize = size;
        }

        /// <summary>editor.viewport_camera_speed (settings.md section 5): multiplies every navigation gesture.</summary>
        public double CameraSpeed
        {
            get => _cameraSpeed;
            set => _cameraSpeed = value > 0 ? value : 1.0;
        }

        public void SetShowGrid(bool show)
        {
            _showGrid = show;
            Rebuild();
        }

        public void SetShowOverlays(bool show)
        {
            _showOverlays = show;
            _overlay.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            _axisWidget.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (_scene != null) Rebuild();
        }

        public void FocusSelection()
        {
            Point3D point;
            if (_selected != null && _focusPoints.TryGetValue(_selected, out point))
            {
                FocusPoint(point);
                return;
            }

            var obj = _selected as ObjectDef;
            if (obj != null && _objectFocus.TryGetValue(obj, out point))
                FocusPoint(point);
        }

        private void FocusPoint(Point3D point)
        {
            _pivot = point;
            _distance = Math.Max(2.2, Math.Min(_distance, 5.5));
            _eye = _pivot + OffsetFromAngles(_yaw, _pitch) * _distance;
            UpdateCamera();
        }

        public void ApplyViewPreset(string preset)
        {
            if (_previewCamera != null) PreviewCamera(null);
            if (preset == "top")
            {
                _yaw = 0;
                _pitch = 88;
                _distance = 10;
                _pivot = new Point3D(2.0, 0.0, 1.8);
            }
            else if (preset == "front")
            {
                _yaw = 0;
                _pitch = 2;
                _distance = 9;
                _pivot = new Point3D(2.0, 1.2, 1.8);
            }
            else if (preset == "left")
            {
                _yaw = -90;
                _pitch = 4;
                _distance = 9;
                _pivot = new Point3D(2.0, 1.2, 1.8);
            }
            else
            {
                _yaw = 32;
                _pitch = 20;
                _distance = 8.8;
                _pivot = new Point3D(2.0, 1.1, 1.8);
            }
            _eye = _pivot + OffsetFromAngles(_yaw, _pitch) * _distance;
            UpdateCamera();
        }

        public void PreviewCamera(CameraDef camera)
        {
            if (camera != null && (!ToPoint(camera.Pos, out _) || !ToPoint(camera.LookAt, out _)))
                camera = null;
            if (!ReferenceEquals(_previewCamera, camera))
            {
                // The base layer contains helper meshes too. Never put the camera inside its own icon.
                _previewCamera = camera;
                Rebuild();
                return;
            }
            if (camera == null) { UpdateCamera(); return; }
            ToPoint(camera.Pos, out var position);
            ToPoint(camera.LookAt, out var lookAt);

            _suppressCameraEvent = true;
            try
            {
                SetCameras(position, lookAt - position,
                    camera.FovDeg.HasValue ? Math.Max(10, Math.Min(120, camera.FovDeg.Value)) : 60);
            }
            finally
            {
                _suppressCameraEvent = false;
            }
            // Camera preview shows the shot itself. The overlay helpers (camera/light/anchor
            // markers) would otherwise draw on top of the live frame at close range and wash it out.
            RebuildOverlay();
            UpdateAxisWidget();
            CameraChanged?.Invoke();
        }

        public void CancelDrag()
        {
            if (!_dragActive) return;
            RestoreDragValues();
            _dragActive = false;
            _dragMoved = false;
            _dragHandle = null;
            ReleaseMouseCapture();
            Cursor = Cursors.Arrow;
            Rebuild();
        }

        // =====================================================================
        //  scene construction
        // =====================================================================

        private void Rebuild()
        {
            _world.Children.Clear();
            _visuals.Clear();
            _hitTags.Clear();
            _gizmoHits.Clear();
            _bounds.Clear();
            _focusPoints.Clear();
            _pivots.Clear();
            _objectFocus.Clear();
            _hovered = null;
            _proxyCount = 0;

            AddGround();
            BuildInstances();
            if (_previewCamera == null && _showOverlays)
            {
                BuildAnchors();
                BuildCameras();
                BuildLights();
            }

            MapObjectFocus();
            ApplyMaterials();
            RebuildOverlay();

            if (_previewCamera != null) PreviewCamera(_previewCamera);
            else UpdateCamera();
        }

        private void AddGround()
        {
            AddPlane(_world, new Point3D(2.0, -0.035, 1.8), 70, 70, GroundMaterial(), null, false);

            if (_showGrid && _previewCamera == null)
            {
                Color minor = Color.FromRgb(43, 46, 54);
                Color major = Color.FromRgb(57, 61, 71);
                double step = Math.Max(0.1, _gridSize);
                for (double x = -4.0; x <= 10.001; x += step)
                {
                    Color color = Math.Abs(x - Math.Round(x)) < 0.001 ? major : minor;
                    AddLine(_world, new Point3D(x, 0.004, -4.0), new Point3D(x, 0.004, 10.0), 0.008, color, null);
                }
                for (double z = -4.0; z <= 10.001; z += step)
                {
                    Color color = Math.Abs(z - Math.Round(z)) < 0.001 ? major : minor;
                    AddLine(_world, new Point3D(-4.0, 0.004, z), new Point3D(10.0, 0.004, z), 0.008, color, null);
                }

                AddLine(_world, new Point3D(0, 0.012, 0), new Point3D(1.1, 0.012, 0), 0.022,
                    Color.FromRgb(214, 92, 104), null);
                AddLine(_world, new Point3D(0, 0.012, 0), new Point3D(0, 1.1, 0), 0.022,
                    Color.FromRgb(105, 193, 129), null);
                AddLine(_world, new Point3D(0, 0.012, 0), new Point3D(0, 0.012, 1.1), 0.022,
                    Color.FromRgb(92, 143, 214), null);
            }
        }

        private void BuildInstances()
        {
            if (_scene == null || _scene.Instances == null) return;

            var transforms = new Dictionary<string, Transform3D>(StringComparer.Ordinal);
            var visiting = new HashSet<string>(StringComparer.Ordinal);
            var objects = new Dictionary<string, ObjectDef>(StringComparer.Ordinal);
            foreach (var obj in _room == null ? new List<ObjectDef>() : _room.Objects ?? new List<ObjectDef>())
            {
                if (obj == null) continue;
                string key = string.IsNullOrEmpty(obj.Node) ? obj.Id : obj.Node;
                if (!string.IsNullOrEmpty(key)) objects[key] = obj;
            }

            foreach (var instance in _scene.Instances)
            {
                if (instance == null) continue;
                if (_previewCamera != null && (instance.Id == _previewCamera.Node || !VisibleInShot(instance)))
                    continue;
                Transform3D transform = BuildTransform(instance, transforms, visiting);
                if (string.Equals(instance.Id, "room_shell", StringComparison.Ordinal))
                {
                    BuildRoomShell(instance, transform);
                    continue;
                }

                ProxySpec spec = ProxyFor(instance);
                ObjectDef owner;
                objects.TryGetValue(instance.Id, out owner);
                Point3D center = new Point3D(0, spec.CenterAnchored ? 0 : spec.Size.Y / 2.0, 0);
                AddBox(_world, transform, center, spec.Size, spec.Color, instance, false);
                _proxyCount++;
                _pivots[instance] = transform.Transform(new Point3D(0, 0, 0));
                if (instance.Visible)
                {
                    AddContactShadow(transform, center, spec.Size);
                }
            }
        }

        private bool VisibleInShot(SceneInstance instance)
        {
            for (int depth = 0; instance != null && depth < _scene.Instances.Count; depth++)
            {
                if (!instance.Visible) return false;
                if (string.IsNullOrEmpty(instance.Parent)) return true;
                instance = FindInstance(instance.Parent);
            }
            return false;
        }

        private void MapObjectFocus()
        {
            if (_room == null || _room.Objects == null || _scene == null || _scene.Instances == null) return;
            var byId = new Dictionary<string, SceneInstance>(StringComparer.Ordinal);
            foreach (var instance in _scene.Instances)
                if (instance != null && !string.IsNullOrEmpty(instance.Id)) byId[instance.Id] = instance;

            foreach (var obj in _room.Objects)
            {
                if (obj == null) continue;
                string id = string.IsNullOrEmpty(obj.Node) ? obj.Id : obj.Node;
                SceneInstance instance;
                Rect3D bounds;
                if (byId.TryGetValue(id, out instance) && _bounds.TryGetValue(instance, out bounds))
                    _objectFocus[obj] = new Point3D(
                        bounds.X + bounds.SizeX / 2.0,
                        bounds.Y + bounds.SizeY / 2.0,
                        bounds.Z + bounds.SizeZ / 2.0);
            }
        }

        private void BuildRoomShell(SceneInstance instance, Transform3D transform)
        {
            Color floor = Color.FromRgb(45, 39, 34);
            Color wall = Color.FromRgb(56, 58, 64);
            AddBox(_world, transform, new Point3D(2.0, -0.02, 1.8), new Size3D(5.8, 0.08, 4.6), floor, instance, false);
            AddBox(_world, transform, new Point3D(2.0, 1.5, -0.2), new Size3D(5.8, 3.0, 0.12), wall, instance, false);
            AddBox(_world, transform, new Point3D(-0.92, 1.5, 1.8), new Size3D(0.12, 3.0, 4.6), wall, instance, false);
            _proxyCount += 3;
            _pivots[instance] = transform.Transform(new Point3D(2.0, 0, 1.8));
        }

        private Transform3D BuildTransform(SceneInstance instance, Dictionary<string, Transform3D> cache, HashSet<string> visiting)
        {
            if (instance == null) return Transform3D.Identity;
            Transform3D cached;
            if (!string.IsNullOrEmpty(instance.Id) && cache.TryGetValue(instance.Id, out cached)) return cached;
            if (!string.IsNullOrEmpty(instance.Id) && !visiting.Add(instance.Id)) return Transform3D.Identity;

            var group = new Transform3DGroup();
            float[] scale = Normalize(instance.Scale, 1f);
            float[] rotation = Normalize(instance.RotEulerDeg, 0f);
            float[] position = Normalize(instance.Pos, 0f);

            group.Children.Add(new ScaleTransform3D(scale[0], scale[1], scale[2]));
            group.Children.Add(Rotate(new Vector3D(0, 1, 0), rotation[1]));
            group.Children.Add(Rotate(new Vector3D(1, 0, 0), rotation[0]));
            group.Children.Add(Rotate(new Vector3D(0, 0, 1), rotation[2]));
            group.Children.Add(new TranslateTransform3D(position[0], position[1], position[2]));

            if (!string.IsNullOrEmpty(instance.Parent))
            {
                SceneInstance parent = FindInstance(instance.Parent);
                if (parent != null)
                    group.Children.Add(BuildTransform(parent, cache, visiting));
            }

            if (!string.IsNullOrEmpty(instance.Id))
            {
                cache[instance.Id] = group;
                visiting.Remove(instance.Id);
            }
            return group;
        }

        private SceneInstance FindInstance(string id)
        {
            if (_scene == null || _scene.Instances == null || string.IsNullOrEmpty(id)) return null;
            foreach (var candidate in _scene.Instances)
                if (candidate != null && string.Equals(candidate.Id, id, StringComparison.Ordinal)) return candidate;
            return null;
        }

        private static Transform3D Rotate(Vector3D axis, double degrees)
        {
            if (Math.Abs(degrees) < 0.0001) return Transform3D.Identity;
            return new RotateTransform3D(new AxisAngleRotation3D(axis, degrees));
        }

        private void BuildAnchors()
        {
            if (_room == null || _room.Objects == null) return;
            foreach (var obj in _room.Objects)
            {
                if (obj == null || obj.Anchors == null) continue;
                foreach (var anchor in obj.Anchors)
                {
                    if (anchor == null) continue;
                    Point3D position;
                    if (!ToPoint(anchor.Pos, out position)) continue;
                    var selection = new EditorAnchorSelection(obj, anchor);
                    AddBox(_world, null, position, new Size3D(0.16, 0.16, 0.16),
                        Color.FromRgb(232, 198, 105), selection, true);
                    AddLine(_world, new Point3D(position.X, 0.0, position.Z), position, 0.011,
                        Color.FromRgb(142, 120, 66), null, false);
                    _pivots[selection] = position;
                }
            }
        }

        private void BuildCameras()
        {
            if (_room == null || _room.Cameras == null) return;
            foreach (var camera in _room.Cameras)
            {
                if (camera == null) continue;
                Point3D position;
                if (!ToPoint(camera.Pos, out position)) continue;
                AddBox(_world, null, position, new Size3D(0.2, 0.2, 0.2),
                    Color.FromRgb(86, 194, 232), camera, true);
                Point3D lookAt;
                if (ToPoint(camera.LookAt, out lookAt))
                {
                    AddLine(_world, position, lookAt, 0.011, Color.FromRgb(64, 142, 174), null, false);
                    AddCameraCoverage(camera, position, true, lookAt);
                }
                else if (!string.IsNullOrEmpty(camera.Node))
                {
                    AddLine(_world, position, position + new Vector3D(0, 0, -1.2), 0.011,
                        Color.FromRgb(64, 142, 174), null, false);
                    AddCameraCoverage(camera, position, false, position);
                }
                _pivots[camera] = position;
            }
        }

        /// <summary>
        /// Plan-view footprint of a camera: two rays spread by the horizontal field of view (16:9 reference)
        /// and the far edge between them, so the top view shows what a shot covers (performance-layer.md 8.4).
        /// </summary>
        private void AddCameraCoverage(CameraDef camera, Point3D position, bool hasLookAt, Point3D lookAt)
        {
            Vector3D forward = hasLookAt ? lookAt - position : new Vector3D(0, 0, -1);
            forward.Y = 0;
            if (forward.Length < 0.001) forward = new Vector3D(0, 0, -1);
            forward.Normalize();

            double fov = camera.FovDeg.HasValue ? Math.Max(10, Math.Min(120, camera.FovDeg.Value)) : 60;
            double half = Math.Atan(Math.Tan(fov * Math.PI / 360.0) * 16.0 / 9.0);
            const double distance = 5.0;

            var apex = new Point3D(position.X, 0.02, position.Z);
            Point3D left = apex + RotateY(forward, half) * distance;
            Point3D right = apex + RotateY(forward, -half) * distance;

            Color color = CoverageColor(camera.Role);
            AddLine(_world, apex, left, 0.008, color, null, false);
            AddLine(_world, apex, right, 0.008, color, null, false);
            AddLine(_world, left, right, 0.008, color, null, false);
        }

        private static Vector3D RotateY(Vector3D vector, double radians)
        {
            double cos = Math.Cos(radians);
            double sin = Math.Sin(radians);
            return new Vector3D(
                vector.X * cos - vector.Z * sin,
                0,
                vector.X * sin + vector.Z * cos);
        }

        private static Color CoverageColor(string role)
        {
            if (string.Equals(role, CameraRoles.Closeup, StringComparison.Ordinal)) return Color.FromRgb(176, 120, 84);
            if (string.Equals(role, CameraRoles.Insert, StringComparison.Ordinal)) return Color.FromRgb(132, 104, 168);
            if (string.Equals(role, CameraRoles.Medium, StringComparison.Ordinal)) return Color.FromRgb(72, 140, 148);
            return Color.FromRgb(58, 110, 134);
        }

        private void BuildLights()
        {
            if (_scene == null || _scene.Lights == null) return;
            foreach (var light in _scene.Lights)
            {
                if (light == null || light.Type == SceneLightTypes.Ambient) continue;
                Point3D position;
                if (!ToPoint(light.Pos, out position)) continue;
                Color color = ParseColor(light.ColorSrgb, Color.FromRgb(255, 224, 168));
                AddBox(_world, null, position, new Size3D(0.15, 0.15, 0.15), color, light, true);
                Point3D lookAt;
                if (ToPoint(light.LookAt, out lookAt))
                    AddLine(_world, position, lookAt, 0.009, color, null, false);
                _pivots[light] = position;
            }
        }

        private ProxySpec ProxyFor(SceneInstance instance)
        {
            string node = (instance.Node ?? instance.Id ?? string.Empty).ToLowerInvariant();
            if (node.Contains("room") && node.Contains("shell"))
                return Spec(5.8, 0.08, 4.6, Color.FromRgb(45, 39, 34), true);
            if (node.Contains("deskchair") || node.Contains("chair"))
                return Spec(0.62, 0.95, 0.62, Color.FromRgb(78, 92, 110));
            if (node.Contains("deskpc") || node.Contains("computer"))
                return Spec(0.72, 0.46, 0.08, Color.FromRgb(48, 62, 80));
            if (node.Contains("pckeyboard"))
                return Spec(0.45, 0.035, 0.16, Color.FromRgb(60, 68, 80));
            if (node.Contains("mouse"))
                return Spec(0.08, 0.035, 0.12, Color.FromRgb(72, 80, 92));
            if (node.Contains("pencup") || node.Contains("cup"))
                return Spec(0.12, 0.16, 0.12, Color.FromRgb(190, 124, 96));
            if (node.Contains("headphone"))
                return Spec(0.2, 0.18, 0.12, Color.FromRgb(64, 72, 84));
            if (node.Contains("floorlamp"))
                return Spec(0.3, 1.7, 0.3, Color.FromRgb(181, 140, 90));
            if (node.Contains("desklamp") || node.Contains("lamp"))
                return Spec(0.28, 0.6, 0.28, Color.FromRgb(189, 141, 88));
            if (node.Contains("tray"))
                return Spec(0.4, 0.03, 0.26, Color.FromRgb(84, 74, 62));
            if (node.Contains("bookshelf"))
                return Spec(1.5, 2.0, 0.4, Color.FromRgb(110, 76, 52));
            if (node.Contains("book"))
                return Spec(0.08, 0.22, 0.16, Color.FromRgb(127, 84, 76));
            if (node.Contains("plantsmall"))
                return Spec(0.45, 0.8, 0.45, Color.FromRgb(81, 125, 88));
            if (node.Contains("plantlarge") || node.Contains("plant"))
                return Spec(0.7, 1.5, 0.7, Color.FromRgb(66, 107, 74));
            if (node.Contains("sofa"))
                return Spec(2.4, 0.8, 0.95, Color.FromRgb(126, 92, 77));
            if (node.Contains("cushion"))
                return Spec(0.45, 0.4, 0.2, Color.FromRgb(164, 114, 102));
            if (node.Contains("window"))
                return Spec(1.8, 1.3, 0.08, Color.FromRgb(82, 130, 172), true);
            if (node.Contains("curtain"))
                return Spec(0.7, 2.4, 0.08, Color.FromRgb(90, 99, 115), true);
            if (node.Contains("rug"))
                return Spec(3.0, 0.02, 2.4, Color.FromRgb(93, 76, 108));
            if (node.Contains("keyboardinstrument") || node.Contains("piano"))
                return Spec(1.4, 0.75, 0.45, Color.FromRgb(74, 84, 99));
            if (node.Contains("bench"))
                return Spec(1.4, 0.45, 0.45, Color.FromRgb(110, 92, 70));
            if (node.Contains("sheetmusic"))
                return Spec(0.4, 0.02, 0.3, Color.FromRgb(208, 205, 194));
            if (node.Contains("pictureframe") || node.Contains("picture"))
                return Spec(0.6, 0.8, 0.06, Color.FromRgb(121, 100, 78), true);
            if (node.Contains("camerarig"))
                return Spec(0.3, 0.3, 0.3, Color.FromRgb(86, 194, 232), true);
            if (node.Contains("desk") || node.Contains("table"))
                return Spec(1.8, 0.74, 0.9, Color.FromRgb(125, 86, 58));
            return Spec(0.5, 0.5, 0.5, Color.FromRgb(88, 98, 111));
        }

        private static ProxySpec Spec(double width, double height, double depth, Color color, bool centerAnchored = false)
        {
            return new ProxySpec
            {
                Size = new Size3D(width, height, depth),
                Color = color,
                CenterAnchored = centerAnchored
            };
        }

        private sealed class ProxySpec
        {
            public Size3D Size;
            public Color Color;
            public bool CenterAnchored;
        }

        private void AddBox(Model3DGroup group, Transform3D transform, Point3D center, Size3D size,
            Color color, object tag, bool unlit = false)
        {
            Material baseMaterial = unlit ? UnlitMaterial(color) : LitMaterial(color);
            var model = new GeometryModel3D(UnitBox, baseMaterial) { BackMaterial = baseMaterial };

            var layout = new Transform3DGroup();
            layout.Children.Add(new ScaleTransform3D(size.X, size.Y, size.Z));
            layout.Children.Add(new TranslateTransform3D(center.X, center.Y, center.Z));
            if (transform != null) layout.Children.Add(transform.Clone());
            model.Transform = layout;

            group.Children.Add(model);
            _visuals[model] = new VisualEntry
            {
                Model = model,
                Base = baseMaterial,
                Selected = SelectedMaterial(),
                Hover = HoverMaterial(color, unlit),
                Hidden = HiddenMaterial(),
                Tag = tag
            };

            if (tag != null)
            {
                _hitTags[model] = tag;
                ExpandBounds(tag, layout, center, size);
                if (!_focusPoints.ContainsKey(tag))
                    _focusPoints[tag] = transform == null ? center : transform.Transform(center);
            }
        }

        private void ExpandBounds(object tag, Transform3D transform, Point3D center, Size3D size)
        {
            if (tag == null) return;
            var rect = Rect3D.Empty;
            double hx = size.X / 2.0;
            double hy = size.Y / 2.0;
            double hz = size.Z / 2.0;
            for (int i = 0; i < 8; i++)
            {
                var point = new Point3D(
                    center.X + ((i & 1) == 0 ? -hx : hx),
                    center.Y + ((i & 2) == 0 ? -hy : hy),
                    center.Z + ((i & 4) == 0 ? -hz : hz));
                rect.Union(transform.Transform(point));
            }

            Rect3D existing;
            _bounds[tag] = _bounds.TryGetValue(tag, out existing) ? Rect3D.Union(existing, rect) : rect;
        }

        private void AddLine(Model3DGroup group, Point3D from, Point3D to, double thickness,
            Color color, object tag, bool register = true)
        {
            Vector3D direction = to - from;
            double length = direction.Length;
            if (length < 0.0001) return;
            direction.Normalize();

            double horizontal = Math.Sqrt(direction.X * direction.X + direction.Y * direction.Y);
            double yaw = Math.Atan2(-direction.Z, horizontal) * 180.0 / Math.PI;
            double pitch = Math.Atan2(direction.Y, direction.X) * 180.0 / Math.PI;
            var transform = new Transform3DGroup();
            transform.Children.Add(Rotate(new Vector3D(0, 1, 0), yaw));
            transform.Children.Add(Rotate(new Vector3D(0, 0, 1), pitch));
            transform.Children.Add(new TranslateTransform3D(
                (from.X + to.X) / 2.0,
                (from.Y + to.Y) / 2.0,
                (from.Z + to.Z) / 2.0));

            if (register)
                AddBox(group, transform, new Point3D(0, 0, 0), new Size3D(length, thickness, thickness), color, tag, true);
            else
                AddUnregisteredBox(group, transform, new Point3D(0, 0, 0), new Size3D(length, thickness, thickness), color);
        }

        private void AddUnregisteredBox(Model3DGroup group, Transform3D transform, Point3D center,
            Size3D size, Color color)
        {
            var model = new GeometryModel3D(UnitBox, UnlitMaterial(color)) { BackMaterial = UnlitMaterial(color) };
            var layout = new Transform3DGroup();
            layout.Children.Add(new ScaleTransform3D(size.X, size.Y, size.Z));
            layout.Children.Add(new TranslateTransform3D(center.X, center.Y, center.Z));
            if (transform != null) layout.Children.Add(transform.Clone());
            model.Transform = layout;
            group.Children.Add(model);
        }

        private void AddPlane(Model3DGroup group, Point3D center, double width, double depth,
            Material material, object tag, bool register)
        {
            var model = new GeometryModel3D(CreatePlaneMesh(), material) { BackMaterial = material };
            var layout = new Transform3DGroup();
            layout.Children.Add(new ScaleTransform3D(width, 1, depth));
            layout.Children.Add(new TranslateTransform3D(center.X, center.Y, center.Z));
            model.Transform = layout;
            group.Children.Add(model);
            if (register && tag != null)
            {
                _hitTags[model] = tag;
                ExpandBounds(tag, layout, center, new Size3D(width, 0.01, depth));
            }
        }

        private void AddContactShadow(Transform3D transform, Point3D localCenter, Size3D size)
        {
            if (size.Y < 0.05 || size.X < 0.08 || size.Z < 0.08) return;
            Point3D world = transform.Transform(new Point3D(0, 0, 0));
            double width = Math.Max(size.X, size.Z) * 1.8;
            double depth = Math.Max(0.5, Math.Max(size.X, size.Z) * 1.8);
            var brush = new RadialGradientBrush
            {
                GradientStops = new GradientStopCollection
                {
                    new GradientStop(Color.FromArgb(96, 0, 0, 0), 0),
                    new GradientStop(Color.FromArgb(48, 0, 0, 0), 0.55),
                    new GradientStop(Color.FromArgb(0, 0, 0, 0), 1)
                }
            };
            brush.Freeze();
            var material = new DiffuseMaterial(brush);
            material.Freeze();
            AddPlane(_world, new Point3D(world.X, world.Y + 0.003, world.Z), width, depth, material, null, false);
        }

        private static Material GroundMaterial()
        {
            var brush = new RadialGradientBrush
            {
                GradientStops = new GradientStopCollection
                {
                    new GradientStop(Color.FromRgb(35, 38, 45), 0),
                    new GradientStop(Color.FromRgb(27, 29, 35), 0.65),
                    new GradientStop(Color.FromRgb(21, 23, 28), 1)
                }
            };
            brush.Freeze();
            var material = new DiffuseMaterial(brush);
            material.Freeze();
            return material;
        }

        // =====================================================================
        //  selection / overlay / gizmo
        // =====================================================================

        private void ApplyMaterials()
        {
            foreach (var entry in _visuals.Values)
            {
                Material material = entry.Base;
                var instance = entry.Tag as SceneInstance;
                if (instance != null && !instance.Visible) material = entry.Hidden;
                if (_previewCamera == null && entry.Tag != null && ReferenceEquals(entry.Tag, _hovered) && !IsSelected(entry.Tag))
                    material = entry.Hover;
                if (_previewCamera == null && IsSelected(entry.Tag)) material = entry.Selected;
                entry.Model.Material = material;
                entry.Model.BackMaterial = material;
            }
        }

        private bool IsSelected(object tag)
        {
            if (tag == null || _selected == null) return false;
            if (ReferenceEquals(tag, _selected)) return true;

            var selectedAnchor = _selected as EditorAnchorSelection;
            var anchor = tag as EditorAnchorSelection;
            if (selectedAnchor != null && anchor != null)
                return ReferenceEquals(selectedAnchor.Owner, anchor.Owner) && ReferenceEquals(selectedAnchor.Anchor, anchor.Anchor);

            var selectedObject = _selected as ObjectDef;
            var instanceTag = tag as SceneInstance;
            if (selectedObject != null && instanceTag != null)
                return string.Equals(instanceTag.Id, string.IsNullOrEmpty(selectedObject.Node) ? selectedObject.Id : selectedObject.Node, StringComparison.Ordinal);

            var selectedCamera = _selected as CameraDef;
            var camera = tag as CameraDef;
            if (selectedCamera != null && camera != null)
                return string.Equals(selectedCamera.Id, camera.Id, StringComparison.Ordinal);

            var selectedLight = _selected as SceneLight;
            var light = tag as SceneLight;
            if (selectedLight != null && light != null)
                return string.Equals(selectedLight.Id, light.Id, StringComparison.Ordinal);

            return false;
        }

        private void RebuildOverlay()
        {
            _overlayWorld.Children.Clear();
            _gizmoHits.Clear();
            if (!_showOverlays || _previewCamera != null) return;

            if (_frameImage.Source != null) AddRenderHelpers();

            object target = ResolvePivotTarget(_selected);
            Rect3D bounds;
            if (_selected != null && TryGetBounds(_selected, out bounds) && !bounds.IsEmpty)
                AddWireBox(bounds, Color.FromRgb(110, 168, 254));

            if (target == null) return;
            Point3D pivot;
            if (!_pivots.TryGetValue(target, out pivot)) return;

            AddOverlayBox(pivot, new Size3D(GizmoDotSize, GizmoDotSize, GizmoDotSize), null,
                Color.FromRgb(236, 238, 243), null);

            if (_tool == "select") return;
            if (_tool == "scale" && !(target is SceneInstance)) return;
            if (_tool == "rotate" && !CanRotate(target)) return;

            double size = GizmoSize(pivot);
            _dragGizmoSize = size;
            Vector3D[] axes = GetAxes(target);

            if (_tool == "rotate")
            {
                for (int axis = 0; axis < 3; axis++)
                    AddRotationRing(pivot, axes[axis], size, axis, HandleColor(axis));
                return;
            }

            for (int axis = 0; axis < 3; axis++)
            {
                Vector3D direction = axes[axis];
                Point3D start = pivot + direction * (size * 0.12);
                Point3D end = pivot + direction * (size * 0.72);
                AddOverlayLine(start, end, size * 0.018, HandleColor(axis), new GizmoHandle(_tool, axis));

                if (axis == 1) end = pivot + direction * (size * 0.74);
                if (_tool == "move")
                {
                    AddCone(end, direction, size * 0.3, size * 0.085, HandleColor(axis),
                        new GizmoHandle("move", axis));
                }
                else
                {
                    AddOverlayBox(pivot + direction * (size * 0.82),
                        new Size3D(size * 0.075, size * 0.075, size * 0.075), null,
                        HandleColor(axis), new GizmoHandle("scale", axis));
                }
            }

            if (_tool == "move")
                AddOverlayBox(pivot, new Size3D(size * 0.07, size * 0.07, size * 0.07), null,
                    Color.FromRgb(230, 232, 238), new GizmoHandle("move", -1));
        }

        /// <summary>
        /// The real render covers the proxy helper boxes, so anchors, cameras and lights are
        /// repeated in the overlay while a Unity frame is visible (editor-ui.md section 4.4).
        /// Picking still uses the underlying proxy geometry.
        /// </summary>
        private void AddRenderHelpers()
        {
            if (_room != null && _room.Objects != null)
            {
                foreach (var obj in _room.Objects)
                {
                    if (obj == null || obj.Anchors == null) continue;
                    foreach (var anchor in obj.Anchors)
                    {
                        if (anchor == null) continue;
                        Point3D position;
                        if (!ToPoint(anchor.Pos, out position)) continue;
                        AddOverlayBox(position, new Size3D(0.16, 0.16, 0.16), null,
                            Color.FromRgb(232, 198, 105), null);
                        if (position.Y > 0.01)
                            AddOverlayLine(new Point3D(position.X, 0.0, position.Z), position, 0.011,
                                Color.FromRgb(142, 120, 66), null);
                    }
                }
            }

            if (_room != null && _room.Cameras != null)
            {
                foreach (var camera in _room.Cameras)
                {
                    if (camera == null) continue;
                    Point3D position;
                    if (!ToPoint(camera.Pos, out position)) continue;
                    AddOverlayBox(position, new Size3D(0.2, 0.2, 0.2), null,
                        Color.FromRgb(86, 194, 232), null);
                    Point3D lookAt;
                    if (ToPoint(camera.LookAt, out lookAt))
                        AddOverlayLine(position, lookAt, 0.011, Color.FromRgb(64, 142, 174), null);
                }
            }

            if (_scene != null && _scene.Lights != null)
            {
                foreach (var light in _scene.Lights)
                {
                    if (light == null || light.Type == SceneLightTypes.Ambient) continue;
                    Point3D position;
                    if (!ToPoint(light.Pos, out position)) continue;
                    Color color = ParseColor(light.ColorSrgb, Color.FromRgb(255, 224, 168));
                    AddOverlayBox(position, new Size3D(0.15, 0.15, 0.15), null, color, null);
                    Point3D lookAt;
                    if (ToPoint(light.LookAt, out lookAt))
                        AddOverlayLine(position, lookAt, 0.009, color, null);
                }
            }
        }

        private bool TryGetBounds(object selection, out Rect3D bounds)
        {
            if (_bounds.TryGetValue(selection, out bounds)) return true;
            var obj = selection as ObjectDef;
            if (obj != null)
            {
                string id = string.IsNullOrEmpty(obj.Node) ? obj.Id : obj.Node;
                var instance = FindInstance(id);
                if (instance != null && _bounds.TryGetValue(instance, out bounds)) return true;
            }
            bounds = Rect3D.Empty;
            return false;
        }

        private object ResolvePivotTarget(object selection)
        {
            if (selection == null) return null;
            if (_pivots.ContainsKey(selection)) return selection;
            var obj = selection as ObjectDef;
            if (obj != null)
            {
                var instance = FindInstance(string.IsNullOrEmpty(obj.Node) ? obj.Id : obj.Node);
                if (instance != null) return instance;
            }
            return null;
        }

        private bool CanRotate(object target)
        {
            if (target is SceneInstance) return true;
            var camera = target as CameraDef;
            if (camera != null) return camera.Pos != null && camera.LookAt != null;
            var light = target as SceneLight;
            if (light != null)
                return light.Pos != null && (light.LookAt != null || light.RotEulerDeg != null);
            return false;
        }

        private double GizmoDotSize => 0.045;

        private double GizmoSize(Point3D pivot)
        {
            double distance = (_eye - pivot).Length;
            double height = Math.Max(240, ActualHeight);
            double fov = _camera.FieldOfView * Math.PI / 180.0;
            double size = distance * Math.Tan(fov / 2.0) * 2.0 * (92.0 / height);
            return Math.Max(0.32, Math.Min(4.5, size));
        }

        private Vector3D[] GetAxes(object target)
        {
            var axes = new[] { new Vector3D(1, 0, 0), new Vector3D(0, 1, 0), new Vector3D(0, 0, 1) };
            if (!_localSpace) return axes;
            var instance = target as SceneInstance;
            if (instance == null) return axes;

            float[] rotation = Normalize(instance.RotEulerDeg, 0f);
            var transform = new Transform3DGroup();
            transform.Children.Add(Rotate(new Vector3D(0, 1, 0), rotation[1]));
            transform.Children.Add(Rotate(new Vector3D(1, 0, 0), rotation[0]));
            transform.Children.Add(Rotate(new Vector3D(0, 0, 1), rotation[2]));
            axes[0] = transform.Transform(axes[0]);
            axes[1] = transform.Transform(axes[1]);
            axes[2] = transform.Transform(axes[2]);
            axes[0].Normalize();
            axes[1].Normalize();
            axes[2].Normalize();
            return axes;
        }

        private static Color HandleColor(int axis)
        {
            if (axis == 0) return Color.FromRgb(226, 102, 110);
            if (axis == 1) return Color.FromRgb(148, 205, 128);
            return Color.FromRgb(94, 168, 236);
        }

        private void AddWireBox(Rect3D bounds, Color color)
        {
            double x0 = bounds.X, y0 = bounds.Y, z0 = bounds.Z;
            double x1 = bounds.X + bounds.SizeX, y1 = bounds.Y + bounds.SizeY, z1 = bounds.Z + bounds.SizeZ;
            AddOverlayLine(new Point3D(x0, y0, z0), new Point3D(x1, y0, z0), 0.012, color, null);
            AddOverlayLine(new Point3D(x1, y0, z0), new Point3D(x1, y0, z1), 0.012, color, null);
            AddOverlayLine(new Point3D(x1, y0, z1), new Point3D(x0, y0, z1), 0.012, color, null);
            AddOverlayLine(new Point3D(x0, y0, z1), new Point3D(x0, y0, z0), 0.012, color, null);
            AddOverlayLine(new Point3D(x0, y1, z0), new Point3D(x1, y1, z0), 0.012, color, null);
            AddOverlayLine(new Point3D(x1, y1, z0), new Point3D(x1, y1, z1), 0.012, color, null);
            AddOverlayLine(new Point3D(x1, y1, z1), new Point3D(x0, y1, z1), 0.012, color, null);
            AddOverlayLine(new Point3D(x0, y1, z1), new Point3D(x0, y1, z0), 0.012, color, null);
            AddOverlayLine(new Point3D(x0, y0, z0), new Point3D(x0, y1, z0), 0.012, color, null);
            AddOverlayLine(new Point3D(x1, y0, z0), new Point3D(x1, y1, z0), 0.012, color, null);
            AddOverlayLine(new Point3D(x1, y0, z1), new Point3D(x1, y1, z1), 0.012, color, null);
            AddOverlayLine(new Point3D(x0, y0, z1), new Point3D(x0, y1, z1), 0.012, color, null);
        }

        private void AddOverlayLine(Point3D from, Point3D to, double thickness, Color color, object tag)
        {
            Vector3D direction = to - from;
            double length = direction.Length;
            if (length < 0.0001) return;
            direction.Normalize();

            double horizontal = Math.Sqrt(direction.X * direction.X + direction.Y * direction.Y);
            double yaw = Math.Atan2(-direction.Z, horizontal) * 180.0 / Math.PI;
            double pitch = Math.Atan2(direction.Y, direction.X) * 180.0 / Math.PI;
            var transform = new Transform3DGroup();
            transform.Children.Add(Rotate(new Vector3D(0, 1, 0), yaw));
            transform.Children.Add(Rotate(new Vector3D(0, 0, 1), pitch));
            transform.Children.Add(new TranslateTransform3D(
                (from.X + to.X) / 2.0, (from.Y + to.Y) / 2.0, (from.Z + to.Z) / 2.0));
            AddOverlayBoxCore(transform, new Size3D(length, thickness, thickness), color, tag);
        }

        private void AddOverlayBox(Point3D center, Size3D size, Transform3D transform, Color color, object tag)
        {
            var layout = new Transform3DGroup();
            layout.Children.Add(new ScaleTransform3D(size.X, size.Y, size.Z));
            layout.Children.Add(new TranslateTransform3D(center.X, center.Y, center.Z));
            if (transform != null) layout.Children.Add(transform);
            AddOverlayBoxCore(layout, new Size3D(1, 1, 1), color, tag);
        }

        private void AddOverlayBoxCore(Transform3D layout, Size3D size, Color color, object tag)
        {
            var mesh = UnitBox;
            var model = new GeometryModel3D(mesh, UnlitMaterial(color)) { BackMaterial = UnlitMaterial(color) };
            var transform = new Transform3DGroup();
            transform.Children.Add(new ScaleTransform3D(size.X, size.Y, size.Z));
            transform.Children.Add(layout);
            model.Transform = transform;
            _overlayWorld.Children.Add(model);
            if (tag is GizmoHandle handle) _gizmoHits[model] = handle;
        }

        private void AddCone(Point3D basePoint, Vector3D direction, double length, double radius,
            Color color, object tag)
        {
            var layout = new Transform3DGroup();
            layout.Children.Add(new ScaleTransform3D(length, radius, radius));
            layout.Children.Add(RotationFromX(direction));
            layout.Children.Add(new TranslateTransform3D(basePoint.X, basePoint.Y, basePoint.Z));
            var model = new GeometryModel3D(UnitCone, UnlitMaterial(color)) { BackMaterial = UnlitMaterial(color) };
            model.Transform = layout;
            _overlayWorld.Children.Add(model);
            if (tag is GizmoHandle handle) _gizmoHits[model] = handle;
        }

        private void AddRotationRing(Point3D pivot, Vector3D axis, double size, int axisIndex, Color color)
        {
            double radius = size * 0.82;
            var layout = new Transform3DGroup();
            layout.Children.Add(new ScaleTransform3D(radius, radius, radius));
            layout.Children.Add(RotationFromY(axis));
            layout.Children.Add(new TranslateTransform3D(pivot.X, pivot.Y, pivot.Z));
            var model = new GeometryModel3D(UnitTorus, UnlitMaterial(color)) { BackMaterial = UnlitMaterial(color) };
            model.Transform = layout;
            _overlayWorld.Children.Add(model);
            _gizmoHits[model] = new GizmoHandle("rotate", axisIndex);
        }

        private static Transform3D RotationFromX(Vector3D axis)
        {
            axis.Normalize();
            var x = new Vector3D(1, 0, 0);
            double dot = Math.Max(-1.0, Math.Min(1.0, Vector3D.DotProduct(x, axis)));
            if (dot > 0.99999) return Transform3D.Identity;
            Vector3D cross = Vector3D.CrossProduct(x, axis);
            if (cross.LengthSquared < 0.000001) cross = new Vector3D(0, 1, 0);
            cross.Normalize();
            return new RotateTransform3D(new AxisAngleRotation3D(cross, Math.Acos(dot) * 180.0 / Math.PI));
        }

        private static Transform3D RotationFromY(Vector3D axis)
        {
            axis.Normalize();
            var y = new Vector3D(0, 1, 0);
            double dot = Math.Max(-1.0, Math.Min(1.0, Vector3D.DotProduct(y, axis)));
            if (dot > 0.99999) return Transform3D.Identity;
            Vector3D cross = Vector3D.CrossProduct(y, axis);
            if (cross.LengthSquared < 0.000001) cross = new Vector3D(1, 0, 0);
            cross.Normalize();
            return new RotateTransform3D(new AxisAngleRotation3D(cross, Math.Acos(dot) * 180.0 / Math.PI));
        }

        // =====================================================================
        //  camera navigation
        // =====================================================================

        private static Vector3D OffsetFromAngles(double yawDeg, double pitchDeg)
        {
            double yaw = yawDeg * Math.PI / 180.0;
            double pitch = pitchDeg * Math.PI / 180.0;
            return new Vector3D(
                Math.Sin(yaw) * Math.Cos(pitch),
                Math.Sin(pitch),
                Math.Cos(yaw) * Math.Cos(pitch));
        }

        private Vector3D ViewDirection => -OffsetFromAngles(_yaw, _pitch);

        private void UpdateCamera()
        {
            if (_previewCamera != null) return;
            _distance = Math.Max(0.6, (_eye - _pivot).Length);
            SetCameras(_eye, ViewDirection, 60);
            UpdateAxisWidget();
            if (!_suppressCameraEvent) CameraChanged?.Invoke();
        }

        private void SetCameras(Point3D position, Vector3D direction, double fov)
        {
            if (direction.LengthSquared < 0.000001) direction = new Vector3D(0, 0, -1);
            direction.Normalize();
            _camera.Position = position;
            _camera.LookDirection = direction;
            _camera.UpDirection = new Vector3D(0, 1, 0);
            _camera.FieldOfView = fov;
            _overlayCamera.Position = position;
            _overlayCamera.LookDirection = direction;
            _overlayCamera.UpDirection = new Vector3D(0, 1, 0);
            _overlayCamera.FieldOfView = fov;
        }

        private void Orbit(double dx, double dy)
        {
            Vector3D offset = _eye - _pivot;
            double radius = Math.Max(0.6, offset.Length);
            double yaw = Math.Atan2(offset.X, offset.Z) * 180.0 / Math.PI;
            double pitch = Math.Asin(Math.Max(-1.0, Math.Min(1.0, offset.Y / radius))) * 180.0 / Math.PI;
            yaw -= dx * 0.32 * _cameraSpeed;
            pitch = Math.Max(-89, Math.Min(89, pitch + dy * 0.28 * _cameraSpeed));
            _yaw = yaw;
            _pitch = pitch;
            _eye = _pivot + OffsetFromAngles(yaw, pitch) * radius;
            UpdateCamera();
        }

        private void Look(double dx, double dy)
        {
            _yaw -= dx * 0.3 * _cameraSpeed;
            _pitch = Math.Max(-88, Math.Min(88, _pitch + dy * 0.26 * _cameraSpeed));
            UpdateCamera();
        }

        private void Pan(double dx, double dy)
        {
            Vector3D forward = ViewDirection;
            Vector3D right = Vector3D.CrossProduct(forward, new Vector3D(0, 1, 0));
            if (right.LengthSquared < 0.0001) right = new Vector3D(1, 0, 0);
            right.Normalize();
            Vector3D up = Vector3D.CrossProduct(right, forward);
            up.Normalize();
            double scale = Math.Max(0.6, (_eye - _pivot).Length) * 0.0018 * _cameraSpeed;
            Vector3D delta = right * (-dx * scale) + up * (dy * scale);
            _eye += delta;
            _pivot += delta;
            UpdateCamera();
        }

        private void Zoom(double delta)
        {
            double factor = Math.Exp(-delta * 0.0012 * _cameraSpeed);
            Vector3D forward = ViewDirection;
            double step = Math.Max(0.6, (_eye - _pivot).Length) * (1.0 - factor);
            _eye += forward * step;
            _pivot += forward * step;
            if ((_eye - _pivot).Length < 0.5)
            {
                _eye = _pivot + (_eye - _pivot) * (0.5 / Math.Max(0.0001, (_eye - _pivot).Length));
            }
            if ((_eye - _pivot).Length > 60)
            {
                _eye = _pivot + (_eye - _pivot) * (60.0 / (_eye - _pivot).Length);
            }
            UpdateCamera();
        }

        private void FlyTimer_Tick(object sender, EventArgs e)
        {
            if (!_looking || _previewCamera != null || !IsKeyboardFocusWithin) return;
            Vector3D forward = ViewDirection;
            Vector3D right = Vector3D.CrossProduct(forward, new Vector3D(0, 1, 0));
            if (right.LengthSquared < 0.0001) right = new Vector3D(1, 0, 0);
            right.Normalize();
            Vector3D delta = new Vector3D();
            double speed = ((Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift ? 0.16 : 0.06) * _cameraSpeed;
            if (Keyboard.IsKeyDown(Key.W)) delta += forward * speed;
            if (Keyboard.IsKeyDown(Key.S)) delta -= forward * speed;
            if (Keyboard.IsKeyDown(Key.D)) delta += right * speed;
            if (Keyboard.IsKeyDown(Key.A)) delta -= right * speed;
            if (Keyboard.IsKeyDown(Key.E)) delta += new Vector3D(0, speed, 0);
            if (Keyboard.IsKeyDown(Key.Q)) delta -= new Vector3D(0, speed, 0);
            if (delta.LengthSquared < 0.000001) return;
            _eye += delta;
            _pivot += delta;
            UpdateCamera();
        }

        private void UpdateAxisWidget()
        {
            if (_axisWidget == null) return;
            Vector3D forward = _camera.LookDirection;
            if (forward.LengthSquared < 0.000001) return;
            forward.Normalize();
            Vector3D right = Vector3D.CrossProduct(forward, _camera.UpDirection);
            if (right.LengthSquared < 0.0001) right = new Vector3D(1, 0, 0);
            right.Normalize();
            Vector3D up = Vector3D.CrossProduct(right, forward);
            up.Normalize();

            Point center = new Point(37, 37);
            double radius = 23;
            Vector3D[] axes =
            {
                new Vector3D(1, 0, 0),
                new Vector3D(0, 1, 0),
                new Vector3D(0, 0, 1)
            };
            string[] labels = { "X", "Y", "Z" };
            for (int i = 0; i < 3; i++)
            {
                double sx = Vector3D.DotProduct(axes[i], right);
                double sy = -Vector3D.DotProduct(axes[i], up);
                double depth = Vector3D.DotProduct(axes[i], forward);
                _axisLines[i].X1 = center.X;
                _axisLines[i].Y1 = center.Y;
                _axisLines[i].X2 = center.X + sx * radius;
                _axisLines[i].Y2 = center.Y + sy * radius;
                _axisLines[i].Opacity = depth > 0.15 ? 0.35 : 1.0;
                Canvas.SetLeft(_axisLabels[i], center.X + sx * (radius + 6) - 4);
                Canvas.SetTop(_axisLabels[i], center.Y + sy * (radius + 6) - 7);
                _axisLabels[i].Opacity = depth > 0.15 ? 0.35 : 1.0;
                _axisLabels[i].Text = labels[i];
            }
        }

        private Canvas CreateAxisWidget()
        {
            var canvas = new Canvas
            {
                Width = 74,
                Height = 74,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 12, 12, 0),
                IsHitTestVisible = false
            };

            Color[] colors =
            {
                Color.FromRgb(224, 108, 117),
                Color.FromRgb(152, 195, 121),
                Color.FromRgb(97, 175, 239)
            };
            string[] labels = { "X", "Y", "Z" };
            for (int i = 0; i < 3; i++)
            {
                var line = new Line
                {
                    Stroke = new SolidColorBrush(colors[i]),
                    StrokeThickness = 1.6,
                    StrokeEndLineCap = PenLineCap.Round
                };
                _axisLines[i] = line;
                canvas.Children.Add(line);

                var text = new TextBlock
                {
                    Text = labels[i],
                    FontFamily = new FontFamily("Segoe UI"),
                    FontSize = 9,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(colors[i])
                };
                _axisLabels[i] = text;
                canvas.Children.Add(text);
            }

            var dot = new Ellipse
            {
                Width = 3,
                Height = 3,
                Fill = new SolidColorBrush(Color.FromRgb(210, 213, 220))
            };
            Canvas.SetLeft(dot, 35.5);
            Canvas.SetTop(dot, 35.5);
            canvas.Children.Add(dot);
            return canvas;
        }

        // =====================================================================
        //  input
        // =====================================================================

        private void OnViewportLeftDown(object sender, MouseButtonEventArgs e)
        {
            Focus();
            if (_previewCamera != null)
            {
                e.Handled = true;
                return;
            }

            if ((Keyboard.Modifiers & ModifierKeys.Alt) == ModifierKeys.Alt)
            {
                BeginOrbit(e.GetPosition(this));
                e.Handled = true;
                return;
            }

            Point point = e.GetPosition(this);
            if (_selected != null && _tool != "select")
            {
                var handle = HitTestGizmo(point);
                if (handle != null)
                {
                    BeginDrag(handle, point);
                    e.Handled = true;
                    return;
                }
            }

            object hit = HitTestScene(point);
            SelectionRequested?.Invoke(hit);
            if (hit != null && e.ClickCount == 2) FocusSelection();
            e.Handled = true;
        }

        private void OnViewportRightDown(object sender, MouseButtonEventArgs e)
        {
            if (_previewCamera != null) return;
            _looking = true;
            _lastPoint = e.GetPosition(this);
            CaptureMouse();
            Cursor = Cursors.SizeAll;
            Focus();
            e.Handled = true;
        }

        private void OnViewportMiddleDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Middle || _previewCamera != null) return;
            _panning = true;
            _lastPoint = e.GetPosition(this);
            CaptureMouse();
            Cursor = Cursors.Hand;
            Focus();
            e.Handled = true;
        }

        private void BeginOrbit(Point point)
        {
            _orbiting = true;
            _lastPoint = point;
            CaptureMouse();
            Cursor = Cursors.SizeAll;
        }

        private void OnViewportMouseMove(object sender, MouseEventArgs e)
        {
            Point point = e.GetPosition(this);

            if (_dragActive)
            {
                UpdateDrag(point);
                return;
            }

            if (_orbiting || _panning || _looking)
            {
                double dx = point.X - _lastPoint.X;
                double dy = point.Y - _lastPoint.Y;
                _lastPoint = point;
                if (_orbiting) Orbit(dx, dy);
                else if (_panning) Pan(dx, dy);
                else Look(dx, dy);
                return;
            }

            if (_previewCamera != null) return;

            GizmoHandle handle = _selected != null && _tool != "select" ? HitTestGizmo(point) : null;
            if (handle != null)
            {
                Cursor = Cursors.Hand;
                return;
            }

            Cursor = Cursors.Arrow;
            object hit = HitTestScene(point);
            if (!ReferenceEquals(hit, _hovered))
            {
                _hovered = hit;
                ApplyMaterials();
            }
        }

        private void OnViewportMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (_dragActive && e.ChangedButton == MouseButton.Left)
            {
                EndDrag(true);
                e.Handled = true;
                return;
            }

            if (!_orbiting && !_panning && !_looking) return;
            _orbiting = false;
            _panning = false;
            _looking = false;
            ReleaseMouseCapture();
            Cursor = Cursors.Arrow;
        }

        private void OnViewportMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (_previewCamera != null) return;
            Zoom(e.Delta);
            e.Handled = true;
        }

        private object HitTestScene(Point point)
        {
            object found = null;
            VisualTreeHelper.HitTest(
                _viewport,
                null,
                result =>
                {
                    var ray = result as RayMeshGeometry3DHitTestResult;
                    if (ray != null)
                    {
                        var model = ray.ModelHit as GeometryModel3D;
                        if (model != null)
                        {
                            object tag;
                            if (_hitTags.TryGetValue(model, out tag) && tag != null)
                            {
                                found = tag;
                                return HitTestResultBehavior.Stop;
                            }
                        }
                    }
                    return HitTestResultBehavior.Continue;
                },
                new PointHitTestParameters(point));
            return found;
        }

        private GizmoHandle HitTestGizmo(Point point)
        {
            GizmoHandle found = null;
            VisualTreeHelper.HitTest(
                _overlay,
                null,
                result =>
                {
                    var ray = result as RayMeshGeometry3DHitTestResult;
                    if (ray != null)
                    {
                        var model = ray.ModelHit as GeometryModel3D;
                        if (model != null)
                        {
                            GizmoHandle handle;
                            if (_gizmoHits.TryGetValue(model, out handle))
                            {
                                found = handle;
                                return HitTestResultBehavior.Stop;
                            }
                        }
                    }
                    return HitTestResultBehavior.Continue;
                },
                new PointHitTestParameters(point));
            return found;
        }

        // =====================================================================
        //  gizmo dragging
        // =====================================================================

        private void BeginDrag(GizmoHandle handle, Point point)
        {
            object target = ResolvePivotTarget(_selected);
            Point3D pivot;
            if (target == null || !_pivots.TryGetValue(target, out pivot)) return;

            _dragActive = true;
            _dragMoved = false;
            _dragHandle = handle;
            _dragTarget = target;
            _dragStartMouse = point;
            _dragStartPivot = pivot;
            _dragAxis = handle.Axis >= 0 ? GetAxes(target)[handle.Axis] : ViewDirection;
            _dragOldPos = ReadPosition(target);
            _dragOldRot = ReadRotation(target);
            _dragOldScale = ReadScale(target);
            _dragOldLookAt = ReadLookAt(target);
            _dragGizmoSize = GizmoSize(pivot);

            Ray ray = RayFromScreen(point);
            if (_tool == "rotate")
            {
                _dragStartAngle = ScreenAngle(pivot, point);
            }
            else if (_tool == "move" && handle.Axis < 0)
            {
                _dragPlaneStart = IntersectViewPlane(ray, pivot);
            }
            else if (handle.Axis >= 0)
            {
                double t;
                if (!TryClosestAxis(ray, pivot, _dragAxis, out t)) t = 0;
                _dragAxisStart = t;
            }

            CaptureMouse();
            Cursor = Cursors.SizeAll;
        }

        private void UpdateDrag(Point point)
        {
            if (_dragTarget == null || _dragHandle == null) return;
            double dx = point.X - _dragStartMouse.X;
            double dy = point.Y - _dragStartMouse.Y;
            if (Math.Abs(dx) + Math.Abs(dy) > 1.5) _dragMoved = true;
            if (!_dragMoved) return;

            bool snap = _snapEnabled || (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
            Ray ray = RayFromScreen(point);

            if (_tool == "move")
            {
                Vector3D delta;
                if (_dragHandle.Axis < 0)
                {
                    Point3D hit = IntersectViewPlane(ray, _dragStartPivot);
                    delta = hit - _dragPlaneStart;
                    if (snap)
                    {
                        delta = new Vector3D(
                            Math.Round(delta.X / _snapPosition) * _snapPosition,
                            Math.Round(delta.Y / _snapPosition) * _snapPosition,
                            Math.Round(delta.Z / _snapPosition) * _snapPosition);
                    }
                }
                else
                {
                    double t;
                    if (!TryClosestAxis(ray, _dragStartPivot, _dragAxis, out t)) return;
                    double amount = t - _dragAxisStart;
                    if (snap) amount = Math.Round(amount / _snapPosition) * _snapPosition;
                    delta = _dragAxis * amount;
                }
                ApplyTranslation(delta);
            }
            else if (_tool == "rotate")
            {
                double angle = ScreenAngle(_dragStartPivot, point);
                double degrees = (angle - _dragStartAngle) * 180.0 / Math.PI;
                while (degrees > 180) degrees -= 360;
                while (degrees < -180) degrees += 360;
                if (Vector3D.DotProduct(_dragAxis, _camera.LookDirection) > 0) degrees = -degrees;
                if (snap && _snapAngleDeg > 0) degrees = Math.Round(degrees / _snapAngleDeg) * _snapAngleDeg;
                ApplyRotation(degrees);
            }
            else if (_tool == "scale")
            {
                double factor;
                if (_dragHandle.Axis < 0)
                {
                    factor = 1.0 + (-dy) * 0.012;
                }
                else
                {
                    double t;
                    if (!TryClosestAxis(ray, _dragStartPivot, _dragAxis, out t)) return;
                    factor = 1.0 + (t - _dragAxisStart) / Math.Max(0.15, _dragGizmoSize);
                }
                if (snap && _snapScale > 0) factor = Math.Round(factor / _snapScale) * _snapScale;
                factor = Math.Max(0.05, Math.Min(50.0, factor));
                ApplyScale(factor);
            }

            Rebuild();
        }

        private void EndDrag(bool commit)
        {
            if (!_dragActive) return;
            bool moved = _dragMoved;
            object target = _dragTarget;
            var handle = _dragHandle;
            _dragActive = false;
            _dragMoved = false;
            _dragHandle = null;
            _dragTarget = null;
            ReleaseMouseCapture();
            Cursor = Cursors.Arrow;

            if (commit && moved && target != null && handle != null)
            {
                var commitEvent = new TransformCommit
                {
                    Target = target,
                    OldPosition = _dragOldPos,
                    NewPosition = ReadPosition(target),
                    OldRotation = _dragOldRot,
                    NewRotation = ReadRotation(target),
                    OldScale = _dragOldScale,
                    NewScale = ReadScale(target),
                    OldLookAt = _dragOldLookAt,
                    NewLookAt = ReadLookAt(target)
                };
                TransformCommitted?.Invoke(commitEvent);
            }
            else if (!commit || !moved)
            {
                RestoreDragValues();
            }
            Rebuild();
        }

        private void RestoreDragValues()
        {
            if (_dragTarget == null) return;
            var instance = _dragTarget as SceneInstance;
            if (instance != null)
            {
                instance.Pos = _dragOldPos;
                instance.RotEulerDeg = _dragOldRot;
                instance.Scale = _dragOldScale;
                return;
            }
            var camera = _dragTarget as CameraDef;
            if (camera != null)
            {
                camera.Pos = _dragOldPos;
                camera.LookAt = _dragOldLookAt;
                return;
            }
            var light = _dragTarget as SceneLight;
            if (light != null)
            {
                light.Pos = _dragOldPos;
                light.LookAt = _dragOldLookAt;
                light.RotEulerDeg = _dragOldRot;
                return;
            }
            var anchor = _dragTarget as EditorAnchorSelection;
            if (anchor != null) anchor.Anchor.Pos = _dragOldPos;
        }

        private void ApplyTranslation(Vector3D worldDelta)
        {
            var instance = _dragTarget as SceneInstance;
            if (instance != null)
            {
                Vector3D localDelta = worldDelta;
                if (!string.IsNullOrEmpty(instance.Parent))
                {
                    var parent = FindInstance(instance.Parent);
                    if (parent != null)
                    {
                        Matrix3D matrix = BuildTransform(parent, new Dictionary<string, Transform3D>(StringComparer.Ordinal),
                            new HashSet<string>(StringComparer.Ordinal)).Value;
                        if (matrix.HasInverse)
                        {
                            matrix.Invert();
                            localDelta = matrix.Transform(worldDelta);
                        }
                    }
                }
                float[] pos = Copy(instance.Pos, 0f);
                instance.Pos = new[]
                {
                    pos[0] + (float)localDelta.X,
                    pos[1] + (float)localDelta.Y,
                    pos[2] + (float)localDelta.Z
                };
                return;
            }

            var camera = _dragTarget as CameraDef;
            if (camera != null)
            {
                float[] pos = Copy(camera.Pos, 0f);
                camera.Pos = Offset(pos, worldDelta);
                if (camera.LookAt != null)
                    camera.LookAt = Offset(Copy(camera.LookAt, 0f), worldDelta);
                return;
            }

            var light = _dragTarget as SceneLight;
            if (light != null)
            {
                light.Pos = Offset(Copy(light.Pos, 0f), worldDelta);
                if (light.LookAt != null)
                    light.LookAt = Offset(Copy(light.LookAt, 0f), worldDelta);
                return;
            }

            var anchor = _dragTarget as EditorAnchorSelection;
            if (anchor != null) anchor.Anchor.Pos = Offset(Copy(anchor.Anchor.Pos, 0f), worldDelta);
        }

        private void ApplyRotation(double degrees)
        {
            var instance = _dragTarget as SceneInstance;
            if (instance != null)
            {
                float[] rot = Copy(instance.RotEulerDeg, 0f);
                rot[_dragHandle.Axis] += (float)degrees;
                instance.RotEulerDeg = rot;
                return;
            }

            var camera = _dragTarget as CameraDef;
            if (camera != null && camera.Pos != null && camera.LookAt != null)
            {
                Point3D pivot = ToPoint(camera.Pos);
                Vector3D direction = ToPoint(camera.LookAt) - pivot;
                Vector3D rotated = RotateVector(direction, _dragAxis, degrees);
                camera.LookAt = ToArray(pivot + rotated);
                return;
            }

            var light = _dragTarget as SceneLight;
            if (light != null && light.Pos != null)
            {
                if (light.LookAt != null)
                {
                    Point3D pivot = ToPoint(light.Pos);
                    Vector3D rotated = RotateVector(ToPoint(light.LookAt) - pivot, _dragAxis, degrees);
                    light.LookAt = ToArray(pivot + rotated);
                }
                else if (light.RotEulerDeg != null)
                {
                    float[] rot = Copy(light.RotEulerDeg, 0f);
                    rot[_dragHandle.Axis] += (float)degrees;
                    light.RotEulerDeg = rot;
                }
            }
        }

        private void ApplyScale(double factor)
        {
            var instance = _dragTarget as SceneInstance;
            if (instance == null) return;
            float[] scale = Copy(instance.Scale, 1f);
            if (_dragHandle.Axis < 0)
            {
                scale[0] *= (float)factor;
                scale[1] *= (float)factor;
                scale[2] *= (float)factor;
            }
            else
            {
                scale[_dragHandle.Axis] *= (float)factor;
            }
            instance.Scale = scale;
        }

        private float[] ReadPosition(object target)
        {
            var instance = target as SceneInstance;
            if (instance != null) return Copy(instance.Pos, 0f);
            var camera = target as CameraDef;
            if (camera != null) return Copy(camera.Pos, 0f);
            var light = target as SceneLight;
            if (light != null) return Copy(light.Pos, 0f);
            var anchor = target as EditorAnchorSelection;
            if (anchor != null) return Copy(anchor.Anchor.Pos, 0f);
            return null;
        }

        private float[] ReadRotation(object target)
        {
            var instance = target as SceneInstance;
            if (instance != null) return Copy(instance.RotEulerDeg, 0f);
            var light = target as SceneLight;
            if (light != null) return Copy(light.RotEulerDeg, 0f);
            return null;
        }

        private float[] ReadScale(object target)
        {
            var instance = target as SceneInstance;
            return instance == null ? null : Copy(instance.Scale, 1f);
        }

        private float[] ReadLookAt(object target)
        {
            var camera = target as CameraDef;
            if (camera != null) return Copy(camera.LookAt, 0f);
            var light = target as SceneLight;
            if (light != null) return Copy(light.LookAt, 0f);
            return null;
        }

        private Ray RayFromScreen(Point point)
        {
            double width = Math.Max(1, ActualWidth);
            double height = Math.Max(1, ActualHeight);
            Vector3D forward = _camera.LookDirection;
            forward.Normalize();
            Vector3D right = Vector3D.CrossProduct(forward, _camera.UpDirection);
            right.Normalize();
            Vector3D up = Vector3D.CrossProduct(right, forward);
            double fov = _camera.FieldOfView * Math.PI / 180.0;
            double half = Math.Tan(fov / 2.0);
            double aspect = width / height;
            double ndcX = (2.0 * point.X / width - 1.0) * half * aspect;
            double ndcY = (1.0 - 2.0 * point.Y / height) * half;
            Vector3D direction = forward + right * ndcX + up * ndcY;
            direction.Normalize();
            return new Ray(_camera.Position, direction);
        }

        private static bool TryClosestAxis(Ray ray, Point3D origin, Vector3D axis, out double t)
        {
            Vector3D w0 = origin - ray.Origin;
            double b = Vector3D.DotProduct(axis, ray.Direction);
            double d = Vector3D.DotProduct(axis, w0);
            double e = Vector3D.DotProduct(ray.Direction, w0);
            double denom = 1.0 - b * b;
            if (Math.Abs(denom) < 0.0001)
            {
                t = 0;
                return false;
            }
            t = (b * e - d) / denom;
            return true;
        }

        private Point3D IntersectViewPlane(Ray ray, Point3D origin)
        {
            Vector3D normal = ViewDirection;
            double denominator = Vector3D.DotProduct(ray.Direction, normal);
            if (Math.Abs(denominator) < 0.0001) return origin;
            double t = Vector3D.DotProduct(origin - ray.Origin, normal) / denominator;
            return ray.Origin + ray.Direction * t;
        }

        private Point ScreenProject(Point3D point)
        {
            double width = Math.Max(1, ActualWidth);
            double height = Math.Max(1, ActualHeight);
            Vector3D forward = _camera.LookDirection;
            forward.Normalize();
            Vector3D right = Vector3D.CrossProduct(forward, _camera.UpDirection);
            right.Normalize();
            Vector3D up = Vector3D.CrossProduct(right, forward);
            Vector3D relative = point - _camera.Position;
            double depth = Vector3D.DotProduct(relative, forward);
            if (Math.Abs(depth) < 0.001) return new Point(width / 2, height / 2);
            double fov = _camera.FieldOfView * Math.PI / 180.0;
            double half = Math.Tan(fov / 2.0);
            double aspect = width / height;
            double ndcX = Vector3D.DotProduct(relative, right) / (depth * half * aspect);
            double ndcY = Vector3D.DotProduct(relative, up) / (depth * half);
            return new Point((ndcX + 1.0) / 2.0 * width, (1.0 - ndcY) / 2.0 * height);
        }

        private double ScreenAngle(Point3D pivot, Point mouse)
        {
            Point screen = ScreenProject(pivot);
            return Math.Atan2(mouse.Y - screen.Y, mouse.X - screen.X);
        }

        private static Vector3D RotateVector(Vector3D vector, Vector3D axis, double degrees)
        {
            var transform = new RotateTransform3D(new AxisAngleRotation3D(axis, degrees));
            return transform.Transform(vector);
        }

        // =====================================================================
        //  materials / mesh helpers
        // =====================================================================

        private static Material LitMaterial(Color color)
        {
            var diffuse = new SolidColorBrush(color);
            diffuse.Freeze();
            var emissive = new SolidColorBrush(Color.FromRgb(
                (byte)(color.R / 10),
                (byte)(color.G / 10),
                (byte)(color.B / 10)));
            emissive.Freeze();
            var group = new MaterialGroup();
            group.Children.Add(new DiffuseMaterial(diffuse));
            group.Children.Add(new EmissiveMaterial(emissive));
            group.Freeze();
            return group;
        }

        private static Material HoverMaterial(Color color, bool unlit)
        {
            if (unlit) return UnlitMaterial(Lighten(color, 1.25));
            return LitMaterial(Lighten(color, 1.25));
        }

        private static Material HiddenMaterial()
        {
            var brush = new SolidColorBrush(Color.FromArgb(56, 180, 186, 198));
            brush.Freeze();
            var material = new DiffuseMaterial(brush);
            material.Freeze();
            return material;
        }

        private static Material UnlitMaterial(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            var material = new EmissiveMaterial(brush);
            material.Freeze();
            return material;
        }

        private static Material SelectedMaterial()
        {
            Color accent = Color.FromRgb(104, 164, 255);
            var brush = new SolidColorBrush(accent);
            brush.Freeze();
            var emissive = new SolidColorBrush(Color.FromRgb(36, 70, 120));
            emissive.Freeze();
            var group = new MaterialGroup();
            group.Children.Add(new DiffuseMaterial(brush));
            group.Children.Add(new EmissiveMaterial(emissive));
            group.Freeze();
            return group;
        }

        private static Color Lighten(Color color, double factor)
        {
            return Color.FromRgb(
                (byte)Math.Min(255, color.R * factor),
                (byte)Math.Min(255, color.G * factor),
                (byte)Math.Min(255, color.B * factor));
        }

        private static MeshGeometry3D CreateUnitBox()
        {
            var mesh = new MeshGeometry3D();
            AddFace(mesh,
                new Point3D(-0.5, -0.5, -0.5), new Point3D(-0.5, -0.5, 0.5),
                new Point3D(-0.5, 0.5, 0.5), new Point3D(-0.5, 0.5, -0.5),
                new Vector3D(-1, 0, 0));
            AddFace(mesh,
                new Point3D(0.5, -0.5, 0.5), new Point3D(0.5, -0.5, -0.5),
                new Point3D(0.5, 0.5, -0.5), new Point3D(0.5, 0.5, 0.5),
                new Vector3D(1, 0, 0));
            AddFace(mesh,
                new Point3D(-0.5, 0.5, 0.5), new Point3D(0.5, 0.5, 0.5),
                new Point3D(0.5, 0.5, -0.5), new Point3D(-0.5, 0.5, -0.5),
                new Vector3D(0, 1, 0));
            AddFace(mesh,
                new Point3D(-0.5, -0.5, -0.5), new Point3D(0.5, -0.5, -0.5),
                new Point3D(0.5, -0.5, 0.5), new Point3D(-0.5, -0.5, 0.5),
                new Vector3D(0, -1, 0));
            AddFace(mesh,
                new Point3D(-0.5, -0.5, 0.5), new Point3D(0.5, -0.5, 0.5),
                new Point3D(0.5, 0.5, 0.5), new Point3D(-0.5, 0.5, 0.5),
                new Vector3D(0, 0, 1));
            AddFace(mesh,
                new Point3D(0.5, -0.5, -0.5), new Point3D(-0.5, -0.5, -0.5),
                new Point3D(-0.5, 0.5, -0.5), new Point3D(0.5, 0.5, -0.5),
                new Vector3D(0, 0, -1));
            mesh.Freeze();
            return mesh;
        }

        private static void AddFace(MeshGeometry3D mesh, Point3D a, Point3D b, Point3D c, Point3D d, Vector3D normal)
        {
            int index = mesh.Positions.Count;
            mesh.Positions.Add(a);
            mesh.Positions.Add(b);
            mesh.Positions.Add(c);
            mesh.Positions.Add(d);
            mesh.Normals.Add(normal);
            mesh.Normals.Add(normal);
            mesh.Normals.Add(normal);
            mesh.Normals.Add(normal);
            mesh.TriangleIndices.Add(index);
            mesh.TriangleIndices.Add(index + 1);
            mesh.TriangleIndices.Add(index + 2);
            mesh.TriangleIndices.Add(index);
            mesh.TriangleIndices.Add(index + 2);
            mesh.TriangleIndices.Add(index + 3);
        }

        private static MeshGeometry3D CreatePlaneMesh()
        {
            var mesh = new MeshGeometry3D();
            mesh.Positions.Add(new Point3D(-0.5, 0, -0.5));
            mesh.Positions.Add(new Point3D(0.5, 0, -0.5));
            mesh.Positions.Add(new Point3D(0.5, 0, 0.5));
            mesh.Positions.Add(new Point3D(-0.5, 0, 0.5));
            mesh.TextureCoordinates.Add(new Point(0, 1));
            mesh.TextureCoordinates.Add(new Point(1, 1));
            mesh.TextureCoordinates.Add(new Point(1, 0));
            mesh.TextureCoordinates.Add(new Point(0, 0));
            var normal = new Vector3D(0, 1, 0);
            for (int i = 0; i < 4; i++) mesh.Normals.Add(normal);
            mesh.TriangleIndices.Add(0);
            mesh.TriangleIndices.Add(1);
            mesh.TriangleIndices.Add(2);
            mesh.TriangleIndices.Add(0);
            mesh.TriangleIndices.Add(2);
            mesh.TriangleIndices.Add(3);
            mesh.Freeze();
            return mesh;
        }

        private static MeshGeometry3D CreateCone()
        {
            const int segments = 20;
            var mesh = new MeshGeometry3D();
            mesh.Positions.Add(new Point3D(1, 0, 0));
            mesh.Normals.Add(new Vector3D(1, 0, 0));
            int baseStart = mesh.Positions.Count;
            for (int i = 0; i < segments; i++)
            {
                double angle = 2 * Math.PI * i / segments;
                mesh.Positions.Add(new Point3D(0, Math.Cos(angle), Math.Sin(angle)));
                mesh.Normals.Add(new Vector3D(0, Math.Cos(angle), Math.Sin(angle)));
            }
            for (int i = 0; i < segments; i++)
            {
                int next = (i + 1) % segments;
                mesh.TriangleIndices.Add(0);
                mesh.TriangleIndices.Add(baseStart + i);
                mesh.TriangleIndices.Add(baseStart + next);
            }
            for (int i = 1; i < segments - 1; i++)
            {
                mesh.TriangleIndices.Add(baseStart);
                mesh.TriangleIndices.Add(baseStart + i);
                mesh.TriangleIndices.Add(baseStart + i + 1);
            }
            mesh.Freeze();
            return mesh;
        }

        private static MeshGeometry3D CreateTorus()
        {
            const int segments = 40;
            const int sides = 8;
            const double tube = 0.025;
            var mesh = new MeshGeometry3D();
            for (int i = 0; i <= segments; i++)
            {
                double theta = 2 * Math.PI * i / segments;
                double cosTheta = Math.Cos(theta);
                double sinTheta = Math.Sin(theta);
                for (int j = 0; j <= sides; j++)
                {
                    double phi = 2 * Math.PI * j / sides;
                    double cosPhi = Math.Cos(phi);
                    double sinPhi = Math.Sin(phi);
                    double radius = 1.0 + tube * cosPhi;
                    mesh.Positions.Add(new Point3D(radius * cosTheta, tube * sinPhi, radius * sinTheta));
                    mesh.Normals.Add(new Vector3D(cosPhi * cosTheta, sinPhi, cosPhi * sinTheta));
                }
            }
            int row = sides + 1;
            for (int i = 0; i < segments; i++)
            {
                for (int j = 0; j < sides; j++)
                {
                    int a = i * row + j;
                    int b = a + row;
                    mesh.TriangleIndices.Add(a);
                    mesh.TriangleIndices.Add(b);
                    mesh.TriangleIndices.Add(a + 1);
                    mesh.TriangleIndices.Add(a + 1);
                    mesh.TriangleIndices.Add(b);
                    mesh.TriangleIndices.Add(b + 1);
                }
            }
            mesh.Freeze();
            return mesh;
        }

        // =====================================================================
        //  data helpers
        // =====================================================================

        private static bool ToPoint(float[] values, out Point3D point)
        {
            if (values == null || values.Length < 3)
            {
                point = default(Point3D);
                return false;
            }
            point = new Point3D(values[0], values[1], values[2]);
            return true;
        }

        private static Point3D ToPoint(float[] values)
        {
            return new Point3D(values[0], values[1], values[2]);
        }

        private static float[] ToArray(Point3D point)
        {
            return new[] { (float)point.X, (float)point.Y, (float)point.Z };
        }

        private static float[] Offset(float[] values, Vector3D delta)
        {
            return new[]
            {
                values[0] + (float)delta.X,
                values[1] + (float)delta.Y,
                values[2] + (float)delta.Z
            };
        }

        private static float[] Normalize(float[] values, float fallback)
        {
            if (values != null && values.Length >= 3) return values;
            return new[] { fallback, fallback, fallback };
        }

        private static float[] Copy(float[] values, float fallback)
        {
            if (values != null && values.Length >= 3) return new[] { values[0], values[1], values[2] };
            return new[] { fallback, fallback, fallback };
        }

        private static Color ParseColor(string text, Color fallback)
        {
            if (string.IsNullOrEmpty(text)) return fallback;
            string value = text.Trim();
            if (value.StartsWith("#", StringComparison.Ordinal)) value = value.Substring(1);
            if (value.Length != 6) return fallback;
            byte r, g, b;
            if (!byte.TryParse(value.Substring(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out r)) return fallback;
            if (!byte.TryParse(value.Substring(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out g)) return fallback;
            if (!byte.TryParse(value.Substring(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out b)) return fallback;
            return Color.FromRgb(r, g, b);
        }
    }
}
