using System;
using System.Collections.Generic;
using UnityEngine;

namespace AIRoom.Unity
{
    /// <summary>
    /// The monitor wall (ADR-0009, R-PERF-7/20): up to nine room cameras rendered into their own
    /// textures and tiled into one seamless grid. Every tile is the same scene instance and the same
    /// world state; only the viewpoints differ. The active camera remains the director/gaze camera,
    /// while the other tiles keep their fixed angles (performance-layer.md §4).
    ///
    /// Tiles go through RenderTextures rather than camera viewport rectangles so the same wall can be
    /// drawn on the window and wallpaper surfaces, and each camera renders at its cell's aspect so the
    /// image fills the tile. The total render area is capped at 3840x2160 (R-PERF-20).
    /// </summary>
    public sealed class MonitorWall : IDisposable
    {
        public const int MaxViews = RoomCameraRig.MaxWallViews;
        private const int MinTargetWidth = 128;
        private const int MaxTargetWidth = 3840;
        private const long AreaBudget = 3840L * 2160L;

        private readonly RoomCameraRig _rig;
        private readonly List<RenderTexture> _targets = new List<RenderTexture>();
        private readonly List<Rect> _feeds = new List<Rect>();
        private bool _shown;
        private int _screenWidth;
        private int _screenHeight;

        public MonitorWall(RoomCameraRig rig)
        {
            _rig = rig;
        }

        public bool Shown
        {
            get { return _shown; }
        }

        /// <summary>True once the grid has targets and can be drawn.</summary>
        public bool Ready
        {
            get { return _shown && _targets.Count > 0 && _rig != null && _targets.Count == _rig.WallIndices.Count; }
        }

        public int Count
        {
            get { return _targets.Count; }
        }

        public int ViewCount
        {
            get { return _rig == null ? 0 : _rig.WallIndices.Count; }
        }

        public int TileWidth
        {
            get { return _targets.Count > 0 && _targets[0] != null ? _targets[0].width : 0; }
        }

        public int TileHeight
        {
            get { return _targets.Count > 0 && _targets[0] != null ? _targets[0].height : 0; }
        }

        public string LayoutName
        {
            get
            {
                int n = ViewCount;
                if (n <= 1) return "1x1";
                if (n == 2) return "2x1";
                if (n == 3) return "3x1";
                if (n <= 4) return "2x2";
                if (n <= 6) return "3x2";
                if (n <= 8) return "4x2";
                return "3x3";
            }
        }

        /// <summary>Enables or disables the wall. Requires at least two cameras.</summary>
        public bool SetShown(bool shown)
        {
            if (_rig == null || _rig.Count < 2) shown = false;
            if (_shown == shown) return _shown;
            _shown = shown;
            if (shown)
            {
                _rig.SetWall(true);
                _screenWidth = 0;
                _screenHeight = 0;
                EnsureTargets();
                AssignTargets();
            }
            else
            {
                _rig.SetWall(false);
                _rig.ClearRenderTargets();
                ReleaseTargets();
            }
            return _shown;
        }

        /// <summary>Per-frame sync: follow window resizes and active-camera changes.</summary>
        public void Update()
        {
            if (!_shown) return;
            if (_rig == null || _rig.Count < 2)
            {
                SetShown(false);
                return;
            }
            if (Screen.width != _screenWidth || Screen.height != _screenHeight ||
                _targets.Count != _rig.WallIndices.Count)
                EnsureTargets();
            AssignTargets();
        }

        public Texture TextureAt(int view)
        {
            return view >= 0 && view < _targets.Count ? _targets[view] : null;
        }

        /// <summary>Feed rectangle in normalized GUI coordinates (origin top-left).</summary>
        public Rect FeedAt(int view)
        {
            return view >= 0 && view < _feeds.Count ? _feeds[view] : new Rect();
        }

        public int CameraIndexAt(int view)
        {
            if (_rig == null || view < 0 || view >= _rig.WallIndices.Count) return -1;
            return _rig.WallIndices[view];
        }

        private void EnsureTargets()
        {
            _screenWidth = Screen.width;
            _screenHeight = Screen.height;
            _feeds.Clear();
            if (_rig == null) return;
            int count = _rig.WallIndices.Count;
            if (count == 0)
            {
                ReleaseTargets();
                return;
            }

            int columns;
            int rows;
            if (count <= 1) { columns = 1; rows = 1; }
            else if (count == 2) { columns = 2; rows = 1; }
            else if (count == 3) { columns = 3; rows = 1; }
            else if (count <= 4) { columns = 2; rows = 2; }
            else if (count <= 6) { columns = 3; rows = 2; }
            else if (count <= 8) { columns = 4; rows = 2; }
            else { columns = 3; rows = 3; }

            float width = Mathf.Max(1f, _screenWidth);
            float height = Mathf.Max(1f, _screenHeight);
            // Tiles partition the screen with no margins or seams. Each camera renders at its cell's
            // aspect, so the image fills the tile instead of being letterboxed.
            float cellWidth = width / columns;
            float cellHeight = height / rows;

            for (int i = 0; i < count; i++)
            {
                int column = i % columns;
                int row = i / columns;
                _feeds.Add(new Rect(column * cellWidth / width, row * cellHeight / height,
                    cellWidth / width, cellHeight / height));
            }

            int targetWidth = Mathf.Clamp(Mathf.RoundToInt(cellWidth), MinTargetWidth, MaxTargetWidth) & ~1;
            int targetHeight = Mathf.Max(2, Mathf.RoundToInt(cellHeight)) & ~1;
            long area = (long)targetWidth * targetHeight * count;
            if (area > AreaBudget)
            {
                float scale = Mathf.Sqrt(AreaBudget / (float)area);
                targetWidth = Mathf.Max(MinTargetWidth, Mathf.FloorToInt(targetWidth * scale)) & ~1;
                targetHeight = Mathf.Max(2, Mathf.FloorToInt(targetHeight * scale)) & ~1;
            }

            bool reuse = _targets.Count == count;
            if (reuse)
            {
                for (int i = 0; i < _targets.Count; i++)
                {
                    if (_targets[i] == null || _targets[i].width != targetWidth ||
                        _targets[i].height != targetHeight)
                    {
                        reuse = false;
                        break;
                    }
                }
            }
            if (reuse) return;

            ReleaseTargets();
            for (int i = 0; i < count; i++)
            {
                var target = new RenderTexture(targetWidth, targetHeight, 24,
                    RenderTextureFormat.Default, RenderTextureReadWrite.Default);
                target.name = "AIRoomWall" + i;
                target.filterMode = FilterMode.Bilinear;
                target.wrapMode = TextureWrapMode.Clamp;
                target.antiAliasing = 1;
                target.useMipMap = false;
                target.autoGenerateMips = false;
                target.Create();
                _targets.Add(target);
            }
        }

        private void AssignTargets()
        {
            if (_rig == null) return;
            for (int i = 0; i < _targets.Count && i < _rig.WallIndices.Count; i++)
            {
                Camera camera = _rig.CameraAt(_rig.WallIndices[i]);
                if (camera == null) continue;
                camera.targetTexture = _targets[i];
                camera.rect = new Rect(0f, 0f, 1f, 1f);
            }
        }

        private void ReleaseTargets()
        {
            for (int i = 0; i < _targets.Count; i++)
            {
                if (_targets[i] == null) continue;
                _targets[i].Release();
                UnityEngine.Object.Destroy(_targets[i]);
            }
            _targets.Clear();
        }

        public void Dispose()
        {
            if (_shown)
            {
                _shown = false;
                if (_rig != null)
                {
                    _rig.SetWall(false);
                    _rig.ClearRenderTargets();
                }
            }
            ReleaseTargets();
            _feeds.Clear();
        }
    }
}
