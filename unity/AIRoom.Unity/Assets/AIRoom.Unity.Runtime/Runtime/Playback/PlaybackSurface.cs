using System;
#if UNITY_STANDALONE_WIN
using System.Runtime.InteropServices;
#endif
using UnityEngine;

namespace AIRoom.Unity
{
    /// <summary>Which window shell the player presents through (ADR-0021, presentation-modes.md).</summary>
    public enum PlaybackSurfaceKind
    {
        Window = 0,
        Pet = 1,
        Wallpaper = 2
    }

    /// <summary>
    /// Window shells for playback. One player, one scene and one world: switching a surface only changes
    /// the OS window and HUD (PRES-1..3). The pet surface is a fixed 3:2 borderless topmost window that
    /// can be dragged, remembers its position and expands back to the window surface on double-click.
    /// Window styling uses Win32 on the Windows standalone player; the editor and other platforms fall
    /// back to the window surface, which is always available.
    /// </summary>
    public sealed class PlaybackSurface : IDisposable
    {
        public const string SurfacePrefKey = "airoom.surface";
        private const string PetXKey = "airoom.pet.x";
        private const string PetYKey = "airoom.pet.y";
        public const int PetWidth = 420;
        public const int PetHeight = 280;
        private const int PetMargin = 24;
        private const int PetTaskbar = 56;
        private const int DefaultWindowWidth = 1280;
        private const int DefaultWindowHeight = 720;
        private const string DisplayWindowTitle = "AI Room Player";

        /// <summary>True while the pet window is visible (minimized reports false).</summary>
        public event Action<bool> VisibilityChanged;

        /// <summary>Raised when the pet window is double-clicked; the player switches to the window surface.</summary>
        public event Action ExpandRequested;

        /// <summary>Wallpaper controls that have no HUD of their own (tray icon, global hotkeys).</summary>
        public event Action PauseToggleRequested;
        public event Action SwitchToWindowRequested;
        public event Action MonitorWallToggleRequested;
        public event Action QuitRequested;

        /// <summary>Explorer destroyed the wallpaper window; the player must relaunch to recover.</summary>
        public event Action WindowLost;

        public PlaybackSurfaceKind Kind { get; private set; } = PlaybackSurfaceKind.Window;
        public bool IsPet { get { return Kind == PlaybackSurfaceKind.Pet; } }
        public bool IsWallpaper { get { return Kind == PlaybackSurfaceKind.Wallpaper; } }

        /// <summary>False while the current surface is minimized, cloaked or fully covered.</summary>
        public bool Visible { get { return _visible; } }

        /// <summary>
        /// Keeps the window hidden until the player has drawn its first loading frame. A newly created
        /// Unity window is white until Unity presents, so showing it immediately produces a white
        /// flash between the shell and the loading screen. The wallpaper surface is left alone: its
        /// window lives under Explorer and must not be shown or hidden by the player.
        /// </summary>
        public bool HideWindowForStartup()
        {
#if UNITY_STANDALONE_WIN
            // SupportsWindowShells is false in the editor: never hide the editor window.
            if (!SupportsWindowShells || Kind == PlaybackSurfaceKind.Wallpaper) return false;
            EnsureWindow();
            if (_window == IntPtr.Zero) return false;
            _startupWindowHidden = true;
            ShowWindow(_window, 0); // SW_HIDE
            return true;
#else
            return false;
#endif
        }

        /// <summary>Reveals the window after the loading overlay has been painted.</summary>
        public void ShowAfterStartup()
        {
#if UNITY_STANDALONE_WIN
            if (!_startupWindowHidden) return;
            _startupWindowHidden = false;
            ShowWindow(_window, 5); // SW_SHOW
            SetForegroundWindow(_window);
            if (!_visible)
            {
                _visible = true;
                if (VisibilityChanged != null) VisibilityChanged(true);
            }
#endif
        }

        /// <summary>Forwarded to the wallpaper tray menu so it can label the pause toggle.</summary>
        public bool Paused
        {
            set
            {
#if UNITY_STANDALONE_WIN
                if (_wallpaper != null) _wallpaper.Paused = value;
#endif
            }
        }

        /// <summary>Forwarded to the wallpaper tray menu so it can check the monitor-wall item.</summary>
        public bool Wall
        {
            set
            {
#if UNITY_STANDALONE_WIN
                if (_wallpaper != null) _wallpaper.Wall = value;
#endif
            }
        }

        /// <summary>The window surface is the only one guaranteed on every platform.</summary>
        public static bool SupportsWindowShells
        {
            get
            {
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
                return Application.platform == RuntimePlatform.WindowsPlayer;
#else
                return false;
#endif
            }
        }

        private string _displayMode;
        private readonly int _windowWidth;
        private readonly int _windowHeight;
        private IntPtr _window;
        private int _savedStyle;
        private int _savedExStyle;
        private bool _stylesSaved;
        private bool _visible = true;
        private bool _startupWindowHidden;
        private float _nextVisibilityCheck;
        private float _nextPositionSave;
        private Vector2 _pressPosition;
        private bool _dragCandidate;
        private bool _suppressClick;
        private float _lastClickTime = -1f;
        private Vector2 _lastClickPosition;
        private bool _pendingPetMove;
        private int _pendingFrame;
        private bool _pendingWindowRestore;
        private int _pendingWindowRestoreFrame;
        private Vector2Int _pendingWindowSize;
        private Vector2Int _windowPositionBeforePet;
        private Vector2Int _windowSizeBeforePet;
        private bool _windowRectSaved;
        private WallpaperHost _wallpaper;

        public PlaybackSurface(string displayMode, int windowWidth = 0, int windowHeight = 0)
        {
            _displayMode = NormalizeDisplayMode(displayMode);
            _windowWidth = windowWidth;
            _windowHeight = windowHeight;
        }

        /// <summary>
        /// Resolves the startup surface. A null request means "last used"; an unsupported or unknown
        /// request falls back to <c>window</c>. The wall paper surface is not implemented yet and also
        /// falls back to <c>window</c> (PRES-6).
        /// </summary>
        public PlaybackSurfaceKind Resolve(string requested)
        {
            if (string.IsNullOrEmpty(requested))
            {
                string saved = PlayerPrefs.GetString(SurfacePrefKey, "window");
                return Parse(saved, "window");
            }
            return Parse(requested, "window");
        }

        public static string NormalizeDisplayMode(string value)
        {
            if (string.Equals(value, "borderless", StringComparison.OrdinalIgnoreCase)) return "borderless";
            if (string.Equals(value, "fullscreen", StringComparison.OrdinalIgnoreCase)) return "fullscreen";
            return "windowed";
        }

        /// <summary>The startup display mode used by the window surface (settings.md section 6).</summary>
        public string DisplayMode
        {
            get { return _displayMode; }
        }

        /// <summary>
        /// Applies a display-mode change without restarting the player. The pet and wallpaper surfaces
        /// have their own window rules; for them the value is stored and used the next time the window
        /// surface is entered.
        /// </summary>
        public void SetDisplayMode(string mode)
        {
            string normalized = NormalizeDisplayMode(mode);
            if (string.Equals(_displayMode, normalized, StringComparison.Ordinal)) return;
            _displayMode = normalized;
            if (!SupportsWindowShells || Kind != PlaybackSurfaceKind.Window) return;
            EnsureWindow();
            if (_window == IntPtr.Zero) return;

#if UNITY_STANDALONE_WIN
            SaveStyles();
            ApplyBorderless(false);
            SetTopmost(false);
            Screen.fullScreenMode = ModeForDisplay(_displayMode);
            if (_displayMode == "windowed")
            {
                int width = _windowRectSaved
                    ? Mathf.Max(320, _windowSizeBeforePet.x)
                    : (_windowWidth > 0 ? _windowWidth : DefaultWindowWidth);
                int height = _windowRectSaved
                    ? Mathf.Max(200, _windowSizeBeforePet.y)
                    : (_windowHeight > 0 ? _windowHeight : DefaultWindowHeight);
                Screen.SetResolution(width, height, FullScreenMode.Windowed);
                ForceWindowSize(width, height);
            }
            else
            {
                // Setting only fullScreenMode keeps the current render buffer (for example the
                // 1280x720 startup size) and lets the compositor upscale it to the display, which
                // softens the whole room. Render at the display's native resolution instead.
                Screen.SetResolution(Display.main.systemWidth, Display.main.systemHeight,
                    ModeForDisplay(_displayMode));
            }
            SetForegroundWindow(_window);
            Debug.Log("[AIRoom] display-mode=" + _displayMode);
#endif
        }

        public static PlaybackSurfaceKind Parse(string value, string fallback)
        {
            if (string.Equals(value, "pet", StringComparison.OrdinalIgnoreCase)) return PlaybackSurfaceKind.Pet;
            if (string.Equals(value, "wallpaper", StringComparison.OrdinalIgnoreCase)) return PlaybackSurfaceKind.Wallpaper;
            if (string.Equals(value, "window", StringComparison.OrdinalIgnoreCase)) return PlaybackSurfaceKind.Window;
            if (string.Equals(fallback, "pet", StringComparison.OrdinalIgnoreCase)) return PlaybackSurfaceKind.Pet;
            return PlaybackSurfaceKind.Window;
        }

        /// <summary>
        /// Applies a surface. Returns false when the wallpaper could not be attached and the player
        /// fell back to the window surface (PRES-6).
        /// </summary>
        public bool Apply(PlaybackSurfaceKind kind)
        {
            _pendingWindowRestore = false;
            if (kind == PlaybackSurfaceKind.Wallpaper)
            {
                // The wallpaper fills the desktop; remember the window the user comes back to.
                if (Kind == PlaybackSurfaceKind.Window) SaveWindowRect();
                if (TryEnterWallpaper())
                {
                    Kind = PlaybackSurfaceKind.Wallpaper;
                    PlayerPrefs.SetString(SurfacePrefKey, "wallpaper");
                    PlayerPrefs.Save();
                    return true;
                }
                DisposeWallpaper();
                Enter(PlaybackSurfaceKind.Window);
                Kind = PlaybackSurfaceKind.Window;
                PlayerPrefs.SetString(SurfacePrefKey, "window");
                PlayerPrefs.Save();
                return false;
            }

            if (kind == PlaybackSurfaceKind.Pet && !SupportsWindowShells)
                kind = PlaybackSurfaceKind.Window;
            if (Kind == PlaybackSurfaceKind.Wallpaper) DisposeWallpaper();
            if (kind == Kind && kind == PlaybackSurfaceKind.Window && _stylesSaved) return true;

            Kind = kind;
            Enter(kind);
            return true;
        }

        private bool TryEnterWallpaper()
        {
#if UNITY_STANDALONE_WIN
            if (!SupportsWindowShells) return false;
            EnsureWindow();
            if (_window == IntPtr.Zero) return false;
            if (_wallpaper == null)
            {
                _wallpaper = new WallpaperHost(_window);
                _wallpaper.VisibilityChanged += OnWallpaperVisibility;
                _wallpaper.PauseToggleRequested += OnWallpaperPauseToggle;
                _wallpaper.SwitchToWindowRequested += OnWallpaperSwitchToWindow;
                _wallpaper.MonitorWallToggleRequested += OnWallpaperWallToggle;
                _wallpaper.QuitRequested += OnWallpaperQuit;
                _wallpaper.WindowLost += OnWallpaperWindowLost;
            }
            return _wallpaper.TryAttach();
#else
            return false;
#endif
        }

        private void DisposeWallpaper()
        {
            if (_wallpaper == null) return;
            _wallpaper.Dispose();
            _wallpaper = null;
        }

        private void OnWallpaperVisibility(bool visible)
        {
            _visible = visible;
            if (VisibilityChanged != null) VisibilityChanged(visible);
        }

        private void OnWallpaperPauseToggle()
        {
            if (PauseToggleRequested != null) PauseToggleRequested();
        }

        private void OnWallpaperSwitchToWindow()
        {
            if (SwitchToWindowRequested != null) SwitchToWindowRequested();
        }

        private void OnWallpaperWallToggle()
        {
            if (MonitorWallToggleRequested != null) MonitorWallToggleRequested();
        }

        private void OnWallpaperQuit()
        {
            if (QuitRequested != null) QuitRequested();
        }

        private void OnWallpaperWindowLost()
        {
            if (WindowLost != null) WindowLost();
        }

        private void Enter(PlaybackSurfaceKind kind)
        {
            if (!SupportsWindowShells) return;
            EnsureWindow();
            if (_window == IntPtr.Zero) return;
            _nextVisibilityCheck = 0f;
            // The surface just became the visible one (window shown, pet shown and focused);
            // report it now instead of waiting for the next poll.
            if (!_visible)
            {
                _visible = true;
                if (VisibilityChanged != null) VisibilityChanged(true);
            }

#if UNITY_STANDALONE_WIN
            SaveStyles();
            if (kind == PlaybackSurfaceKind.Pet)
            {
                if (Screen.fullScreenMode != FullScreenMode.Windowed) Screen.fullScreenMode = FullScreenMode.Windowed;
                SaveWindowRect();
                ApplyBorderless(true);
                Screen.SetResolution(PetWidth, PetHeight, FullScreenMode.Windowed);
                MovePetToSavedPosition();
                SetTopmost(true);
                ShowWindow(_window, 5); // SW_SHOW
                SetForegroundWindow(_window);
            }
            else
            {
                ApplyBorderless(false);
                SetTopmost(false);
                Screen.fullScreenMode = ModeForDisplay(_displayMode);
                if (_displayMode == "windowed")
                {
                    int width = _windowRectSaved
                        ? Mathf.Max(320, _windowSizeBeforePet.x)
                        : (_windowWidth > 0 ? _windowWidth : DefaultWindowWidth);
                    int height = _windowRectSaved
                        ? Mathf.Max(200, _windowSizeBeforePet.y)
                        : (_windowHeight > 0 ? _windowHeight : DefaultWindowHeight);
                    Screen.SetResolution(width, height, FullScreenMode.Windowed);
                    // Restoring the frame style can leave Screen.SetResolution a no-op inside the
                    // same frame, so size the window through Win32 as well (the engine follows WM_SIZE).
                    ForceWindowSize(width, height);
                    // Leaving the wallpaper leaves the window at desktop size; the engine applies its
                    // own window management at the end of the frame, so re-apply the size once after.
                    ScheduleWindowRestore(width, height);
                }
                else
                {
                    // Borderless and exclusive fullscreen render at the display's native resolution;
                    // fullScreenMode alone would keep a smaller buffer and upscale it.
                    Screen.SetResolution(Display.main.systemWidth, Display.main.systemHeight,
                        ModeForDisplay(_displayMode));
                }
                SetForegroundWindow(_window);
            }
#endif
            PlayerPrefs.SetString(SurfacePrefKey, kind == PlaybackSurfaceKind.Pet ? "pet" : "window");
            PlayerPrefs.Save();
        }

        /// <summary>
        /// True while the OS cursor is over the player window. The pet surface uses it to show its
        /// two hover buttons; Unity alone cannot tell when the cursor has left a borderless window.
        /// </summary>
        public bool CursorInside()
        {
#if UNITY_STANDALONE_WIN
            if (!SupportsWindowShells) return true;
            EnsureWindow();
            if (_window == IntPtr.Zero) return true;
            POINT point;
            if (!GetCursorPos(out point)) return true;
            RECT rect;
            if (!GetWindowRect(_window, out rect)) return true;
            return point.X >= rect.Left && point.X < rect.Right && point.Y >= rect.Top && point.Y < rect.Bottom;
#else
            return true;
#endif
        }

        /// <summary>Called every frame while the player runs; handles visibility, pet dragging and double-clicks.</summary>
        public void Update(bool overHudButtons)
        {
            if (IsWallpaper)
            {
                if (_wallpaper != null) _wallpaper.Update();
                return;
            }
            if (!SupportsWindowShells) return;
            EnsureWindow();
            if (_window == IntPtr.Zero) return;

#if UNITY_STANDALONE_WIN
            // The engine may show the window again while the first frame is being prepared; keep it
            // hidden until OnGUI reports that the loading layer has been painted.
            if (_startupWindowHidden)
            {
                ShowWindow(_window, 0); // SW_HIDE
                return;
            }

            // A player that is minimized, on another virtual desktop or behind a window that covers
            // it completely has no observer (PRES-8, R-PERF-9). Partial occlusion still counts as
            // visible: the user can see part of the room.
            if (Time.unscaledTime >= _nextVisibilityCheck)
            {
                _nextVisibilityCheck = Time.unscaledTime + 0.4f;
                bool visible = !IsIconic(_window) && !IsCloaked(_window) && !FullyObscured(_window);
                if (visible != _visible)
                {
                    _visible = visible;
                    Debug.Log("[AIRoom] window visibility=" + (visible ? "visible" : "hidden"));
                    if (VisibilityChanged != null) VisibilityChanged(visible);
                }
            }

            if (!IsPet)
            {
                ApplyPendingWindowRestore();
                return;
            }

            if (_pendingPetMove && Time.frameCount > _pendingFrame)
            {
                _pendingPetMove = false;
                // Screen.SetResolution makes the engine reapply its own window style at the end of
                // the frame; restore the borderless style once the resolution has settled.
                ApplyBorderless(true);
                MovePetToSavedPosition(false);
            }

            if (Input.GetMouseButtonDown(0))
            {
                _pressPosition = Input.mousePosition;
                _dragCandidate = !overHudButtons;
                _suppressClick = false;
            }

            if (_dragCandidate && Input.GetMouseButton(0))
            {
                Vector2 delta = (Vector2)Input.mousePosition - _pressPosition;
                if (delta.sqrMagnitude > 25f)
                {
                    _dragCandidate = false;
                    _suppressClick = true;
                    BeginDrag();
                }
            }

            if (Input.GetMouseButtonUp(0))
            {
                bool click = !_suppressClick && !overHudButtons;
                _suppressClick = false;
                if (click) RegisterClick();
            }

            if (Time.unscaledTime >= _nextPositionSave)
            {
                _nextPositionSave = Time.unscaledTime + 1f;
                EnsurePetBounds();
                SavePetPosition();
            }
#endif
        }

#if UNITY_STANDALONE_WIN
        private void RegisterClick()
        {
            Vector2 position = Input.mousePosition;
            float now = Time.realtimeSinceStartup;
            if (_lastClickTime >= 0f && now - _lastClickTime <= 0.35f &&
                (position - _lastClickPosition).sqrMagnitude <= 36f)
            {
                _lastClickTime = -1f;
                if (ExpandRequested != null) ExpandRequested();
                return;
            }
            _lastClickTime = now;
            _lastClickPosition = position;
        }

        private void BeginDrag()
        {
            ReleaseCapture();
            SendMessage(_window, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
            SavePetPosition();
        }

        private void SavePetPosition()
        {
            if (IsIconic(_window)) return;
            RECT rect;
            if (!GetWindowRect(_window, out rect)) return;
            if (rect.Left <= -30000 || rect.Top <= -30000) return;
            PlayerPrefs.SetInt(PetXKey, rect.Left);
            PlayerPrefs.SetInt(PetYKey, rect.Top);
        }

        /// <summary>
        /// Remembers the ordinary window before it is replaced by the pet or wallpaper surface.
        /// Sizes are client sizes: Screen.SetResolution and ForceWindowSize work in client units, and
        /// the outer frame of a bordered window is larger than the pet's 420×280 by the caption and
        /// border, so comparing outer sizes would miss a player that started straight into the pet.
        /// </summary>
        private void SaveWindowRect()
        {
            if (_window == IntPtr.Zero) return;
            // The engine persists the last Screen.SetResolution, so a player started straight into
            // the pet surface already renders at the pet size. Saving it would make "expand" reopen
            // the small window; fall back to the configured window size instead.
            if (Screen.width == PetWidth && Screen.height == PetHeight) return;
            RECT client;
            if (!GetClientRect(_window, out client)) return;
            int width = client.Right - client.Left;
            int height = client.Bottom - client.Top;
            if (width <= 0 || height <= 0) return;
            RECT frame;
            if (!GetWindowRect(_window, out frame)) return;
            _windowPositionBeforePet = new Vector2Int(frame.Left, frame.Top);
            _windowSizeBeforePet = new Vector2Int(width, height);
            _windowRectSaved = true;
        }

        private void ScheduleWindowRestore(int width, int height)
        {
            _pendingWindowRestore = true;
            _pendingWindowRestoreFrame = Time.frameCount + 2;
            _pendingWindowSize = new Vector2Int(width, height);
        }

        private void ApplyPendingWindowRestore()
        {
            if (!_pendingWindowRestore || Time.frameCount <= _pendingWindowRestoreFrame) return;
            _pendingWindowRestore = false;
            ApplyBorderless(false);
            ForceWindowSize(_pendingWindowSize.x, _pendingWindowSize.y);
        }

        private void MovePetToSavedPosition(bool scheduleFollowUp = true)
        {
            int x = PlayerPrefs.GetInt(PetXKey, int.MinValue);
            int y = PlayerPrefs.GetInt(PetYKey, int.MinValue);
            if (x == int.MinValue || y == int.MinValue || !OnAnyDisplay(x, y))
            {
                int displayWidth = Display.main.systemWidth;
                int displayHeight = Display.main.systemHeight;
                x = Mathf.Max(0, displayWidth - PetWidth - PetMargin);
                y = Mathf.Max(0, displayHeight - PetHeight - PetMargin - PetTaskbar);
            }
            SetWindowPos(_window, HWND_TOPMOST, x, y, PetWidth, PetHeight, SWP_SHOWWINDOW);
            if (!scheduleFollowUp) return;
            // Screen.SetResolution finishes at the end of the frame and may re-centre the window;
            // reapply the saved position and style once the engine has settled.
            _pendingPetMove = true;
            _pendingFrame = Time.frameCount + 2;
        }

        /// <summary>
        /// The engine may resize the borderless window using the frame size it cached before the
        /// style change (420×280 grows by the old border). Keep the pet at its fixed 3:2 size.
        /// </summary>
        private void EnsurePetBounds()
        {
            if (IsIconic(_window)) return;
            RECT rect;
            if (!GetWindowRect(_window, out rect)) return;
            if (rect.Right - rect.Left == PetWidth && rect.Bottom - rect.Top == PetHeight) return;
            SetWindowPos(_window, HWND_TOPMOST, rect.Left, rect.Top, PetWidth, PetHeight, SWP_NOACTIVATE);
        }

        /// <summary>
        /// A saved pet position is reused only while some display still shows a useful part of it;
        /// positions saved with most of the window off-screen fall back to the default corner.
        /// </summary>
        private static bool OnAnyDisplay(int x, int y)
        {
            const int visible = 80;
            int left = GetSystemMetrics(SM_XVIRTUALSCREEN);
            int top = GetSystemMetrics(SM_YVIRTUALSCREEN);
            int width = GetSystemMetrics(SM_CXVIRTUALSCREEN);
            int height = GetSystemMetrics(SM_CYVIRTUALSCREEN);
            return x + PetWidth > left + visible && x < left + width - visible &&
                   y + PetHeight > top + visible && y < top + height - visible;
        }

        private void EnsureWindow()
        {
            if (!SupportsWindowShells) return;
            if (_window != IntPtr.Zero && IsWindow(_window)) return;

            _window = FindCurrentProcessWindow(GetActiveWindow());
            if (_window == IntPtr.Zero)
                _window = FindCurrentProcessWindow(FindWindow(null, DisplayWindowTitle));
            if (_window == IntPtr.Zero)
                _window = FindCurrentProcessWindow(FindWindow(null, Application.productName));
            if (_window != IntPtr.Zero) SetWindowText(_window, DisplayWindowTitle);
        }

        private static IntPtr FindCurrentProcessWindow(IntPtr window)
        {
            return IsCurrentProcessWindow(window) ? window : IntPtr.Zero;
        }

        private static bool IsCurrentProcessWindow(IntPtr window)
        {
            if (window == IntPtr.Zero || !IsWindow(window)) return false;
            uint processId;
            GetWindowThreadProcessId(window, out processId);
            return processId == GetCurrentProcessId();
        }

        /// <summary>
        /// True when a foreground window's rectangle contains the whole player window. The desktop
        /// and the taskbar never count: the room is still on screen behind them (they are excluded
        /// for the same reason as in <see cref="WallpaperHost"/>).
        /// </summary>
        private static bool FullyObscured(IntPtr window)
        {
            if (!IsWindowVisible(window)) return true;
            IntPtr foreground = GetForegroundWindow();
            if (foreground == IntPtr.Zero || foreground == window) return false;
            if (foreground == FindWindow("Progman", null)) return false;
            if (foreground == FindWindow("Shell_TrayWnd", null)) return false;

            RECT windowRect;
            if (!GetWindowRect(window, out windowRect)) return false;
            RECT foregroundRect;
            if (!GetWindowRect(foreground, out foregroundRect)) return false;
            return foregroundRect.Left <= windowRect.Left && foregroundRect.Top <= windowRect.Top &&
                   foregroundRect.Right >= windowRect.Right && foregroundRect.Bottom >= windowRect.Bottom;
        }

        /// <summary>
        /// Windows on another virtual desktop are still "visible" to user32 but are cloaked by DWM.
        /// A system without DWM reports an error; treat that as not cloaked.
        /// </summary>
        private static bool IsCloaked(IntPtr window)
        {
            int cloaked;
            return DwmGetWindowAttribute(window, DWMWA_CLOAKED, out cloaked, sizeof(int)) == 0 && cloaked != 0;
        }

        private void SaveStyles()
        {
            if (_stylesSaved || _window == IntPtr.Zero) return;
            _savedStyle = GetWindowLong(_window, GWL_STYLE);
            _savedExStyle = GetWindowLong(_window, GWL_EXSTYLE);
            _stylesSaved = _savedStyle != 0;
        }

        private void ApplyBorderless(bool borderless)
        {
            if (!_stylesSaved) return;
            int style;
            int exStyle;
            if (borderless)
            {
                style = WS_POPUP | WS_VISIBLE;
                exStyle = (_savedExStyle | WS_EX_TOOLWINDOW) & ~WS_EX_APPWINDOW;
            }
            else
            {
                style = _savedStyle;
                exStyle = _savedExStyle;
            }
            SetWindowLong(_window, GWL_STYLE, style);
            SetWindowLong(_window, GWL_EXSTYLE, exStyle);
            SetWindowPos(_window, IntPtr.Zero, 0, 0, 0, 0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_FRAMECHANGED);
        }

        private void SetTopmost(bool topmost)
        {
            SetWindowPos(_window, topmost ? HWND_TOPMOST : HWND_NOTOPMOST, 0, 0, 0, 0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }

        private FullScreenMode ModeForDisplay(string mode)
        {
            if (mode == "fullscreen") return FullScreenMode.ExclusiveFullScreen;
            if (mode == "borderless") return FullScreenMode.FullScreenWindow;
            return FullScreenMode.Windowed;
        }

        /// <summary>Sizes the client area to width×height, centred on first use or at the saved spot.</summary>
        private void ForceWindowSize(int width, int height)
        {
            int style = GetWindowLong(_window, GWL_STYLE);
            int exStyle = GetWindowLong(_window, GWL_EXSTYLE);
            var rect = new RECT { Left = 0, Top = 0, Right = width, Bottom = height };
            if (!AdjustWindowRectEx(ref rect, style, false, exStyle)) return;
            int outerWidth = rect.Right - rect.Left;
            int outerHeight = rect.Bottom - rect.Top;

            int x;
            int y;
            if (_windowRectSaved)
            {
                x = _windowPositionBeforePet.x;
                y = _windowPositionBeforePet.y;
            }
            else
            {
                x = (Display.main.systemWidth - outerWidth) / 2;
                y = (Display.main.systemHeight - outerHeight) / 2;
            }
            ClampToVirtualScreen(ref x, ref y, outerWidth, outerHeight);
            SetWindowPos(_window, IntPtr.Zero, x, y, outerWidth, outerHeight,
                SWP_NOZORDER | SWP_NOACTIVATE | SWP_SHOWWINDOW);
        }

        private static void ClampToVirtualScreen(ref int x, ref int y, int width, int height)
        {
            int left = GetSystemMetrics(SM_XVIRTUALSCREEN);
            int top = GetSystemMetrics(SM_YVIRTUALSCREEN);
            int screenWidth = GetSystemMetrics(SM_CXVIRTUALSCREEN);
            int screenHeight = GetSystemMetrics(SM_CYVIRTUALSCREEN);
            x = Mathf.Clamp(x, left, Mathf.Max(left, left + screenWidth - width));
            y = Mathf.Clamp(y, top, Mathf.Max(top, top + screenHeight - height));
        }

        private const int GWL_STYLE = -16;
        private const int GWL_EXSTYLE = -20;
        private const int DWMWA_CLOAKED = 14;
        private const int WS_POPUP = unchecked((int)0x80000000);
        private const int WS_VISIBLE = 0x10000000;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_APPWINDOW = 0x00040000;
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_FRAMECHANGED = 0x0020;
        private const uint SWP_SHOWWINDOW = 0x0040;
        private const uint WM_NCLBUTTONDOWN = 0x00A1;
        private const int HTCAPTION = 2;
        private const int SM_XVIRTUALSCREEN = 76;
        private const int SM_YVIRTUALSCREEN = 77;
        private const int SM_CXVIRTUALSCREEN = 78;
        private const int SM_CYVIRTUALSCREEN = 79;
        private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        private static readonly IntPtr HWND_NOTOPMOST = new IntPtr(-2);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetActiveWindow();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindow(string className, string windowName);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetWindowText(IntPtr window, string text);
        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentProcessId();
        [DllImport("user32.dll")]
        private static extern bool IsWindow(IntPtr hWnd);
        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();
        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hWnd, int attribute, out int value, int size);
        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);
        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y,
            int cx, int cy, uint flags);
        [DllImport("user32.dll")]
        private static extern bool AdjustWindowRectEx(ref RECT rect, int style, bool menu, int exStyle);
        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
        [DllImport("user32.dll")]
        private static extern bool GetClientRect(IntPtr hWnd, out RECT rect);
        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();
        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int command);
        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int index);
        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out POINT point);
#endif

        public void Dispose()
        {
#if UNITY_STANDALONE_WIN
            DisposeWallpaper();
            if (_stylesSaved && _window != IntPtr.Zero && IsWindow(_window))
            {
                SavePetPosition();
                SetTopmost(false);
                SetWindowLong(_window, GWL_STYLE, _savedStyle);
                SetWindowLong(_window, GWL_EXSTYLE, _savedExStyle);
                SetWindowPos(_window, IntPtr.Zero, 0, 0, 0, 0,
                    SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_FRAMECHANGED);
            }
            _stylesSaved = false;
#endif
        }
    }
}
