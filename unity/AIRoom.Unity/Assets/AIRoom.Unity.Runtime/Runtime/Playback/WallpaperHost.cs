using System;
#if UNITY_STANDALONE_WIN
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Threading;
#endif
using UnityEngine;

namespace AIRoom.Unity
{
    /// <summary>
    /// The Windows desktop wallpaper surface (ADR-0021, presentation-modes.md §5). The player window is
    /// reparented under Explorer's <c>WorkerW</c> so it renders behind the desktop icons, without a HUD.
    /// A tray icon and four global hotkeys are the only controls; Explorer restarts reattach it and a
    /// failed attach makes the caller fall back to the window surface.
    /// </summary>
    public sealed class WallpaperHost : IDisposable
    {
        public const int HotkeyPause = 1;
        public const int HotkeyWindow = 2;
        public const int HotkeyQuit = 3;
        public const int HotkeyWall = 4;

        /// <summary>True while the desktop shows the wallpaper; false when a fullscreen app covers it.</summary>
        public event Action<bool> VisibilityChanged;
        public event Action PauseToggleRequested;
        public event Action SwitchToWindowRequested;
        public event Action MonitorWallToggleRequested;
        public event Action QuitRequested;

        /// <summary>
        /// Raised when Explorer destroyed the host window underneath us (a restart tears down the
        /// WorkerW tree, and a child window dies with its parent). The player cannot reattach a dead
        /// window, so it has to be relaunched; the surface forwards this to the player.
        /// </summary>
        public event Action WindowLost;

        public bool IsAttached { get; private set; }

        /// <summary>Mirrors the player's pause state so the tray menu can label the toggle.</summary>
        public bool Paused { get; set; }

        /// <summary>Mirrors the monitor-wall state so the tray menu can show a check mark.</summary>
        public bool Wall { get; set; }

        private readonly IntPtr _window;
        private int _savedStyle;
        private int _savedExStyle;
        private bool _stylesSaved;
        private bool _visible = true;
        private float _nextVisibilityCheck;

#if UNITY_STANDALONE_WIN
        private readonly MessageWindow _messages = new MessageWindow();
        private bool _trayAdded;
        private bool _reattach;
        private float _nextReattachCheck;
#endif

        public WallpaperHost(IntPtr window)
        {
            _window = window;
        }

        /// <summary>Attaches the player window to the desktop. Returns false when no WorkerW is available.</summary>
        public bool TryAttach()
        {
#if UNITY_STANDALONE_WIN
            if (_window == IntPtr.Zero || !IsWindow(_window)) return false;
            IntPtr worker = FindWorkerWindow();
            if (worker == IntPtr.Zero)
            {
                // A player relaunched right after an Explorer restart can beat the new desktop to
                // existence. Wait for WorkerW behind a hidden window instead of flashing the old
                // window surface in the middle of the screen.
                ShowWindow(_window, SW_HIDE);
                for (int attempt = 0; attempt < 20 && worker == IntPtr.Zero; attempt++)
                {
                    Thread.Sleep(250);
                    worker = FindWorkerWindow();
                }
                if (worker == IntPtr.Zero)
                {
                    ShowWindow(_window, SW_SHOW);
                    return false;
                }
            }
            if (!_messages.Start()) return false;

            SaveStyles();
            SetParent(_window, worker);
            // A caption or thick frame would leave an 8 px border and a 31 px title bar of the old
            // wallpaper visible around the client area, so the child window carries no frame at all.
            int style = (GetWindowLong(_window, GWL_STYLE) | WS_CHILD | WS_VISIBLE) &
                        ~(WS_POPUP | WS_CAPTION | WS_THICKFRAME | WS_SYSMENU | WS_MINIMIZEBOX | WS_MAXIMIZEBOX);
            int exStyle = GetWindowLong(_window, GWL_EXSTYLE) & ~(WS_EX_TOPMOST | WS_EX_APPWINDOW | WS_EX_TOOLWINDOW);
            SetWindowLong(_window, GWL_STYLE, style);
            SetWindowLong(_window, GWL_EXSTYLE, exStyle);
            ResizeToDesktop();
            ShowWindow(_window, SW_SHOW);
            _trayAdded = _messages.TrayAdded;
            bool hotkeys = _messages.HotkeysAdded;
            if (!_trayAdded && !hotkeys)
            {
                // Without a tray icon or a hotkey there is no way out of the wallpaper; do not enter it.
                Debug.LogWarning("[AIRoom] wallpaper: no tray icon and no hotkey, falling back.");
                SetParent(_window, IntPtr.Zero);
                RestoreStyles();
                _messages.Dispose();
                return false;
            }
            IsAttached = true;
            _reattach = false;
            Debug.Log("[AIRoom] wallpaper: attached to WorkerW " + worker);
            return true;
#else
            return false;
#endif
        }

        /// <summary>Leaves the desktop and restores the ordinary player window.</summary>
        public void Detach()
        {
#if UNITY_STANDALONE_WIN
            if (!IsAttached) return;
            IsAttached = false;
            _messages.Dispose();
            SetParent(_window, IntPtr.Zero);
            RestoreStyles();
            ShowWindow(_window, SW_SHOW);
            SetWindowPos(_window, IntPtr.Zero, 0, 0, 0, 0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_FRAMECHANGED | SWP_SHOWWINDOW);
            Debug.Log("[AIRoom] wallpaper: detached");
#endif
        }

        /// <summary>Called from the player loop: visibility checks, Explorer restarts and queued tray commands.</summary>
        public void Update()
        {
#if UNITY_STANDALONE_WIN
            if (!IsAttached) return;

            // Explorer owns the WorkerW tree: when it restarts, the child window (ours) is destroyed
            // and SetParent on the dead handle silently fails. Detect that once, clean up the tray and
            // hotkeys on the message thread, and let the player relaunch itself.
            if (!IsWindow(_window))
            {
                IsAttached = false;
                _messages.Dispose();
                Debug.LogWarning("[AIRoom] wallpaper: the player window was destroyed; restarting the player.");
                if (WindowLost != null) WindowLost();
                return;
            }

            _messages.Paused = Paused;
            _messages.Wall = Wall;
            _messages.Drain(OnMessage);

            if (Time.unscaledTime >= _nextVisibilityCheck)
            {
                _nextVisibilityCheck = Time.unscaledTime + 0.5f;
                bool visible = !DesktopObscured();
                if (visible != _visible)
                {
                    _visible = visible;
                    if (VisibilityChanged != null) VisibilityChanged(visible);
                }
            }

            if (_reattach && Time.unscaledTime >= _nextReattachCheck)
            {
                _nextReattachCheck = Time.unscaledTime + 1f;
                _reattach = false;
                Reattach();
            }
#endif
        }

#if UNITY_STANDALONE_WIN
        private void SaveStyles()
        {
            if (_stylesSaved) return;
            _savedStyle = GetWindowLong(_window, GWL_STYLE);
            _savedExStyle = GetWindowLong(_window, GWL_EXSTYLE);
            _stylesSaved = _savedStyle != 0;
        }

        private void RestoreStyles()
        {
            if (!_stylesSaved) return;
            SetWindowLong(_window, GWL_STYLE, _savedStyle);
            SetWindowLong(_window, GWL_EXSTYLE, _savedExStyle);
            _stylesSaved = false;
        }

        private void ResizeToDesktop()
        {
            int width = Display.main.systemWidth;
            int height = Display.main.systemHeight;
            SetWindowPos(_window, IntPtr.Zero, 0, 0, width, height,
                SWP_NOZORDER | SWP_NOACTIVATE | SWP_SHOWWINDOW | SWP_FRAMECHANGED);
        }

        /// <summary>
        /// Finds the window that paints the desktop wallpaper. Windows 10 keeps it as a top-level
        /// WorkerW sibling of the icon host; Windows 11 moved it to a WorkerW child of Progman, below
        /// SHELLDLL_DefView in the desktop Z-order. Both layouts are checked.
        /// </summary>
        private static IntPtr FindWorkerWindow()
        {
            IntPtr progman = FindWindow("Progman", null);
            IntPtr result;
            SendMessageTimeout(progman, 0x052C, IntPtr.Zero, IntPtr.Zero, 0, 1000, out result);

            IntPtr worker = IntPtr.Zero;
            EnumWindows((hwnd, lparam) =>
            {
                IntPtr view = FindWindowEx(hwnd, IntPtr.Zero, "SHELLDLL_DefView", null);
                if (view == IntPtr.Zero) return true;
                worker = FindWindowEx(IntPtr.Zero, hwnd, "WorkerW", null);
                return worker == IntPtr.Zero;
            }, IntPtr.Zero);

            if (worker != IntPtr.Zero) return worker;

            // Windows 11: Progman hosts both the icon view and the wallpaper WorkerW. Never attach to
            // Progman itself, though: a new child would cover the desktop icons.
            if (progman != IntPtr.Zero &&
                FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero)
            {
                IntPtr child = FindWindowEx(progman, IntPtr.Zero, "WorkerW", null);
                if (child != IntPtr.Zero) return child;
            }
            return IntPtr.Zero;
        }

        private static bool DesktopObscured()
        {
            IntPtr foreground = GetForegroundWindow();
            if (foreground == IntPtr.Zero) return false;
            if (foreground == FindWindow("Progman", null)) return false;
            if (foreground == FindWindow("Shell_TrayWnd", null)) return false;

            IntPtr monitor = MonitorFromWindow(foreground, MONITOR_DEFAULTTONEAREST);
            var info = new MONITORINFO { cbSize = Marshal.SizeOf(typeof(MONITORINFO)) };
            if (!GetMonitorInfo(monitor, ref info)) return false;
            RECT rect;
            if (!GetWindowRect(foreground, out rect)) return false;
            return rect.Left <= info.rcMonitor.Left && rect.Top <= info.rcMonitor.Top &&
                   rect.Right >= info.rcMonitor.Right && rect.Bottom >= info.rcMonitor.Bottom;
        }

        private void Reattach()
        {
            IntPtr worker = FindWorkerWindow();
            if (worker == IntPtr.Zero)
            {
                Debug.LogWarning("[AIRoom] wallpaper: no WorkerW after Explorer restart.");
                return;
            }
            SetParent(_window, worker);
            ResizeToDesktop();
            ShowWindow(_window, SW_SHOW);
            _messages.RequestTrayIcon();
            Debug.Log("[AIRoom] wallpaper: reattached after Explorer restart");
        }

        private void OnMessage(int command)
        {
            switch (command)
            {
                case MessageWindow.CommandPause:
                    if (PauseToggleRequested != null) PauseToggleRequested();
                    break;
                case MessageWindow.CommandWindow:
                    if (SwitchToWindowRequested != null) SwitchToWindowRequested();
                    break;
                case MessageWindow.CommandWall:
                    if (MonitorWallToggleRequested != null) MonitorWallToggleRequested();
                    break;
                case MessageWindow.CommandQuit:
                    if (QuitRequested != null) QuitRequested();
                    break;
                case MessageWindow.CommandTaskbarCreated:
                    _reattach = true;
                    break;
            }
        }

        private const int GWL_STYLE = -16;
        private const int GWL_EXSTYLE = -20;
        private const int WS_CHILD = 0x40000000;
        private const int WS_VISIBLE = 0x10000000;
        private const int WS_POPUP = unchecked((int)0x80000000);
        private const int WS_CAPTION = 0x00C00000;
        private const int WS_THICKFRAME = 0x00040000;
        private const int WS_SYSMENU = 0x00080000;
        private const int WS_MINIMIZEBOX = 0x00020000;
        private const int WS_MAXIMIZEBOX = 0x00010000;
        private const int WS_EX_TOPMOST = 0x00000008;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_APPWINDOW = 0x00040000;
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_FRAMECHANGED = 0x0020;
        private const uint SWP_SHOWWINDOW = 0x0040;
        private const int SW_HIDE = 0;
        private const int SW_SHOW = 5;
        private const uint MONITOR_DEFAULTTONEAREST = 2;

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindow(string className, string windowName);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string windowName);
        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lparam);
        private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lparam);
        [DllImport("user32.dll")]
        private static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam,
            uint flags, uint timeout, out IntPtr result);
        [DllImport("user32.dll")]
        private static extern IntPtr SetParent(IntPtr child, IntPtr newParent);
        [DllImport("user32.dll")]
        private static extern bool IsWindow(IntPtr hwnd);
        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hwnd, int command);
        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
        [DllImport("user32.dll")]
        private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);

        /// <summary>
        /// A hidden window on its own thread with a normal message pump: tray callbacks, global hotkeys
        /// and the TaskbarCreated broadcast arrive there and are queued for the Unity main thread.
        /// </summary>
        private sealed class MessageWindow : IDisposable
        {
            public const int CommandPause = 1;
            public const int CommandWindow = 2;
            public const int CommandQuit = 3;
            public const int CommandTaskbarCreated = 4;
            public const int CommandWall = 5;

            private const string ClassName = "AIRoomWallpaperTray";
            private const uint WM_DESTROY = 0x0002;
            private const uint WM_CLOSE = 0x0010;
            private const uint WM_COMMAND = 0x0111;
            private const uint WM_HOTKEY = 0x0312;
            private const uint WM_LBUTTONUP = 0x0202;
            private const uint WM_RBUTTONUP = 0x0205;
            private const uint WM_LBUTTONDBLCLK = 0x0203;
            private const uint WM_NULL = 0x0000;
            private const uint WM_USER = 0x0400;
            private const uint TrayMessage = WM_USER + 1;
            private const uint ReAddTrayMessage = WM_USER + 2;
            private const uint NIM_ADD = 0;
            private const uint NIM_MODIFY = 1;
            private const uint NIM_DELETE = 2;
            private const uint NIF_MESSAGE = 0x0001;
            private const uint NIF_ICON = 0x0002;
            private const uint NIF_TIP = 0x0004;
            private const uint MF_STRING = 0x0000;
            private const uint MF_CHECKED = 0x0008;
            private const uint MF_SEPARATOR = 0x0800;
            private const uint TPM_RIGHTBUTTON = 0x0002;
            private const uint TPM_BOTTOMALIGN = 0x0020;
            private const uint MOD_ALT = 0x0001;
            private const uint MOD_CONTROL = 0x0002;
            private const uint IDI_APPLICATION = 32512;
            private const uint IDC_ARROW = 32512;

            private static readonly ConcurrentQueue<int> Commands = new ConcurrentQueue<int>();
            private static WndProc _windowProc;
            private static uint _taskbarCreated;
            private static IntPtr _icon;

            private readonly Thread _thread;
            private readonly ManualResetEventSlim _ready = new ManualResetEventSlim(false);
            private IntPtr _hwnd;
            private bool _trayAdded;
            private bool _hotkeysAdded;

            /// <summary>Mirrored from the host each frame; read by the tray menu thread.</summary>
            public volatile bool Paused;
            public volatile bool Wall;

            public MessageWindow()
            {
                _thread = new Thread(Run) { IsBackground = true, Name = "AIRoomWallpaperTray" };
            }

            public bool IsReady
            {
                get { return _hwnd != IntPtr.Zero; }
            }

            /// <summary>Set on the message thread before <see cref="Start"/> returns.</summary>
            public bool TrayAdded
            {
                get { return _trayAdded; }
            }

            /// <summary>Set on the message thread before <see cref="Start"/> returns.</summary>
            public bool HotkeysAdded
            {
                get { return _hotkeysAdded; }
            }

            public bool Start()
            {
                _thread.Start();
                _ready.Wait(2000);
                return IsReady;
            }

            public bool AddTrayIcon()
            {
                if (_hwnd == IntPtr.Zero) return false;
                var data = new NOTIFYICONDATA
                {
                    cbSize = Marshal.SizeOf(typeof(NOTIFYICONDATA)),
                    hWnd = _hwnd,
                    uID = 1,
                    uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
                    uCallbackMessage = TrayMessage,
                    hIcon = _icon,
                    szTip = PlayerText.T("player.wallpaper.tooltip")
                };
                bool added = Shell_NotifyIcon(NIM_ADD, ref data);
                // After a simulated (or partial) shell restart the icon may already be present; in that
                // case update it instead of failing the whole reattach path.
                if (!added) added = Shell_NotifyIcon(NIM_MODIFY, ref data);
                if (!added) Debug.LogWarning("[AIRoom] wallpaper: tray icon failed (" + Marshal.GetLastWin32Error() + ").");
                return added;
            }

            /// <summary>Re-adds the tray icon after an Explorer restart; must run on the message thread.</summary>
            public void RequestTrayIcon()
            {
                if (_hwnd == IntPtr.Zero) return;
                NativePostMessage(_hwnd, ReAddTrayMessage, IntPtr.Zero, IntPtr.Zero);
            }

            public bool RegisterHotkeys()
            {
                if (_hwnd == IntPtr.Zero) return false;
                bool pause = RegisterHotKey(_hwnd, HotkeyPause, MOD_CONTROL | MOD_ALT, (uint)'P');
                if (!pause) Debug.LogWarning("[AIRoom] wallpaper: Ctrl+Alt+P is taken (" + Marshal.GetLastWin32Error() + ").");
                bool window = RegisterHotKey(_hwnd, HotkeyWindow, MOD_CONTROL | MOD_ALT, (uint)'W');
                if (!window) Debug.LogWarning("[AIRoom] wallpaper: Ctrl+Alt+W is taken (" + Marshal.GetLastWin32Error() + ").");
                bool quit = RegisterHotKey(_hwnd, HotkeyQuit, MOD_CONTROL | MOD_ALT, (uint)'Q');
                if (!quit) Debug.LogWarning("[AIRoom] wallpaper: Ctrl+Alt+Q is taken (" + Marshal.GetLastWin32Error() + ").");
                bool wall = RegisterHotKey(_hwnd, HotkeyWall, MOD_CONTROL | MOD_ALT, (uint)'V');
                if (!wall) Debug.LogWarning("[AIRoom] wallpaper: Ctrl+Alt+V is taken (" + Marshal.GetLastWin32Error() + ").");
                return pause || window || quit || wall;
            }

            private void Run()
            {
                _windowProc = WindowProc;
                _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
                IntPtr instance = GetModuleHandle(null);
                _icon = LoadIcon(IntPtr.Zero, (IntPtr)IDI_APPLICATION);
                var windowClass = new WNDCLASSEX
                {
                    cbSize = (uint)Marshal.SizeOf(typeof(WNDCLASSEX)),
                    lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_windowProc),
                    hInstance = instance,
                    hIcon = _icon,
                    hCursor = LoadCursor(IntPtr.Zero, (IntPtr)IDC_ARROW),
                    lpszClassName = ClassName
                };
                if (RegisterClassEx(ref windowClass) == 0)
                {
                    _ready.Set();
                    return;
                }
                _hwnd = CreateWindowEx(0, ClassName, "AIRoom Wallpaper", 0, 0, 0, 0, 0,
                    IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
                if (_hwnd != IntPtr.Zero)
                {
                    // RegisterHotKey only succeeds on the thread that created the window, so both the
                    // tray icon and the hotkeys are installed here instead of from the Unity thread.
                    _trayAdded = AddTrayIcon();
                    _hotkeysAdded = RegisterHotkeys();
                }
                _ready.Set();
                if (_hwnd == IntPtr.Zero) return;

                MSG message;
                while (GetMessage(out message, IntPtr.Zero, 0, 0) > 0)
                {
                    TranslateMessage(ref message);
                    DispatchMessage(ref message);
                }
                UnregisterClass(ClassName, instance);
            }

            private IntPtr WindowProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam)
            {
                if (message == _taskbarCreated)
                {
                    Commands.Enqueue(CommandTaskbarCreated);
                    return IntPtr.Zero;
                }
                switch (message)
                {
                    case TrayMessage:
                        uint mouse = (uint)(lParam.ToInt64() & 0xFFFF);
                        if (mouse == WM_LBUTTONUP || mouse == WM_LBUTTONDBLCLK) Commands.Enqueue(CommandWindow);
                        else if (mouse == WM_RBUTTONUP) ShowMenu(hwnd);
                        return IntPtr.Zero;
                    case WM_COMMAND:
                        int id = (int)(wParam.ToInt64() & 0xFFFF);
                        if (id == CommandPause) Commands.Enqueue(CommandPause);
                        else if (id == CommandWindow) Commands.Enqueue(CommandWindow);
                        else if (id == CommandWall) Commands.Enqueue(CommandWall);
                        else if (id == CommandQuit) Commands.Enqueue(CommandQuit);
                        return IntPtr.Zero;
                    case ReAddTrayMessage:
                        AddTrayIcon();
                        return IntPtr.Zero;
                    case WM_HOTKEY:
                        int hotkey = (int)wParam.ToInt64();
                        if (hotkey == HotkeyPause) Commands.Enqueue(CommandPause);
                        else if (hotkey == HotkeyWindow) Commands.Enqueue(CommandWindow);
                        else if (hotkey == HotkeyWall) Commands.Enqueue(CommandWall);
                        else if (hotkey == HotkeyQuit) Commands.Enqueue(CommandQuit);
                        return IntPtr.Zero;
                    case WM_CLOSE:
                        var data = new NOTIFYICONDATA
                        {
                            cbSize = Marshal.SizeOf(typeof(NOTIFYICONDATA)),
                            hWnd = hwnd,
                            uID = 1
                        };
                        Shell_NotifyIcon(NIM_DELETE, ref data);
                        UnregisterHotKey(hwnd, HotkeyPause);
                        UnregisterHotKey(hwnd, HotkeyWindow);
                        UnregisterHotKey(hwnd, HotkeyWall);
                        UnregisterHotKey(hwnd, HotkeyQuit);
                        DestroyWindow(hwnd);
                        return IntPtr.Zero;
                    case WM_DESTROY:
                        PostQuitMessage(0);
                        return IntPtr.Zero;
                }
                return DefWindowProc(hwnd, message, wParam, lParam);
            }

            private void ShowMenu(IntPtr hwnd)
            {
                IntPtr menu = CreatePopupMenu();
                if (menu == IntPtr.Zero) return;
                AppendMenu(menu, MF_STRING, CommandPause,
                    Paused ? PlayerText.T("player.pause.resume") : PlayerText.T("player.wallpaper.pause"));
                AppendMenu(menu, MF_STRING | (Wall ? MF_CHECKED : 0u), CommandWall,
                    PlayerText.T("player.wallpaper.wall"));
                AppendMenu(menu, MF_STRING, CommandWindow, PlayerText.T("player.wallpaper.window"));
                AppendMenu(menu, MF_SEPARATOR, 0, null);
                AppendMenu(menu, MF_STRING, CommandQuit, PlayerText.T("player.wallpaper.quit"));
                POINT point;
                GetCursorPos(out point);
                SetForegroundWindow(hwnd);
                TrackPopupMenu(menu, TPM_RIGHTBUTTON | TPM_BOTTOMALIGN, point.X, point.Y, 0, hwnd, IntPtr.Zero);
                NativePostMessage(hwnd, WM_NULL, IntPtr.Zero, IntPtr.Zero);
                DestroyMenu(menu);
            }

            public void Drain(Action<int> sink)
            {
                int command;
                while (Commands.TryDequeue(out command))
                    sink(command);
            }

            public void Dispose()
            {
                if (_hwnd != IntPtr.Zero) NativePostMessage(_hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                if (_thread.IsAlive) _thread.Join(2000);
                _hwnd = IntPtr.Zero;
            }

            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
            private struct WNDCLASSEX
            {
                public uint cbSize;
                public uint style;
                public IntPtr lpfnWndProc;
                public int cbClsExtra;
                public int cbWndExtra;
                public IntPtr hInstance;
                public IntPtr hIcon;
                public IntPtr hCursor;
                public IntPtr hbrBackground;
                public string lpszMenuName;
                public string lpszClassName;
                public IntPtr hIconSm;
            }

            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
            private struct NOTIFYICONDATA
            {
                public int cbSize;
                public IntPtr hWnd;
                public uint uID;
                public uint uFlags;
                public uint uCallbackMessage;
                public IntPtr hIcon;
                [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
                public uint dwState;
                public uint dwStateMask;
                [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
                public uint uTimeoutOrVersion;
                [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
                public uint dwInfoFlags;
                public Guid guidItem;
                public IntPtr hBalloonIcon;
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct POINT
            {
                public int X;
                public int Y;
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct MSG
            {
                public IntPtr hwnd;
                public uint message;
                public IntPtr wParam;
                public IntPtr lParam;
                public uint time;
                public POINT pt;
            }

            private delegate IntPtr WndProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

            [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
            private static extern IntPtr GetModuleHandle(string name);
            [DllImport("user32.dll", CharSet = CharSet.Unicode)]
            private static extern ushort RegisterClassEx(ref WNDCLASSEX windowClass);
            [DllImport("user32.dll", CharSet = CharSet.Unicode)]
            private static extern bool UnregisterClass(string className, IntPtr instance);
            [DllImport("user32.dll", CharSet = CharSet.Unicode)]
            private static extern IntPtr CreateWindowEx(uint exStyle, string className, string title, uint style,
                int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
            [DllImport("user32.dll")]
            private static extern IntPtr DefWindowProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
            [DllImport("user32.dll")]
            private static extern bool DestroyWindow(IntPtr hwnd);
            [DllImport("user32.dll")]
            private static extern void PostQuitMessage(int code);
            [DllImport("user32.dll")]
            private static extern int GetMessage(out MSG message, IntPtr hwnd, uint min, uint max);
            [DllImport("user32.dll")]
            private static extern bool TranslateMessage(ref MSG message);
            [DllImport("user32.dll")]
            private static extern IntPtr DispatchMessage(ref MSG message);
            [DllImport("user32.dll", EntryPoint = "PostMessageW")]
            private static extern bool NativePostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
            [DllImport("user32.dll")]
            private static extern uint RegisterWindowMessage(string name);
            [DllImport("user32.dll", SetLastError = true)]
            private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);
            [DllImport("user32.dll", SetLastError = true)]
            private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
            [DllImport("user32.dll", CharSet = CharSet.Unicode)]
            private static extern IntPtr LoadIcon(IntPtr instance, IntPtr name);
            [DllImport("user32.dll", CharSet = CharSet.Unicode)]
            private static extern IntPtr LoadCursor(IntPtr instance, IntPtr name);
            [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            private static extern bool Shell_NotifyIcon(uint message, ref NOTIFYICONDATA data);
            [DllImport("user32.dll")]
            private static extern IntPtr CreatePopupMenu();
            [DllImport("user32.dll", CharSet = CharSet.Unicode)]
            private static extern bool AppendMenu(IntPtr menu, uint flags, int id, string text);
            [DllImport("user32.dll")]
            private static extern bool DestroyMenu(IntPtr menu);
            [DllImport("user32.dll")]
            private static extern bool TrackPopupMenu(IntPtr menu, uint flags, int x, int y, int reserved,
                IntPtr hwnd, IntPtr rect);
            [DllImport("user32.dll")]
            private static extern bool SetForegroundWindow(IntPtr hwnd);
            [DllImport("user32.dll")]
            private static extern bool GetCursorPos(out POINT point);
        }
#endif

        public void Dispose()
        {
            Detach();
        }
    }
}
