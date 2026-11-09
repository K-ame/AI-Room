using System;
using System.Collections.Generic;
using UnityEngine;

namespace AIRoom.Unity
{
    /// <summary>Everything the playback overlay needs for one frame; the player owns and updates it.</summary>
    public sealed class PlaybackViewModel
    {
        public bool Paused;
        public bool Loading;
        public string LoadingText;
        public string Error;
        public int CameraCount;
        public string Surface = "window";
        public bool CanUsePet;
        public bool CanUseWallpaper;
        public bool Hovering = true;
        /// <summary>The monitor wall, when it is currently shown.</summary>
        public MonitorWall Wall;
        public bool WallShown;
        /// <summary>Wallpaper has no mouse focus, so its tiles are display-only.</summary>
        public bool WallInteractive;
        /// <summary>Camera buttons and hotkeys are allowed (camera.user_switch).</summary>
        public bool CameraSwitchEnabled = true;
        /// <summary>The player was launched from the editor; Home returns to the editor instead.</summary>
        public bool Playtest;
    }

    /// <summary>
    /// Minimal IMGUI overlay for the window surface. There is no persistent status panel: the room stays
    /// unobstructed, and only the pause, loading and error layers (plus the pet hover buttons) are drawn.
    /// </summary>
    public sealed class PlaybackOverlay : IDisposable
    {
        private readonly Action _resume;
        private readonly Action _quit;
        private readonly Action _nextCamera;
        private readonly Action _toPet;
        private readonly Action _toWallpaper;
        private readonly Action _expand;
        private readonly Action _toggleWall;
        private readonly Action<int> _selectCamera;
        private Font _font;
        private readonly PlaybackSettingsPanel _settingsPanel;
        private readonly List<Texture2D> _textures = new List<Texture2D>();
        private readonly Dictionary<Color, Texture2D> _textureCache = new Dictionary<Color, Texture2D>();
        private GUIStyle _panel;
        private GUIStyle _muted;
        private GUIStyle _error;
        private GUIStyle _button;
        private GUIStyle _overlay;
        private GUIStyle _centerTitle;
        private GUIStyle _centerBody;
        private GUIStyle _petButton;
        private GUIStyle _toastText;
        private Texture2D _wallBackdrop;
        private Texture2D _toastBackdrop;
        private bool _stylesReady;
        private float _styleScale;
        private float _scale = 1f;
        private string _toast;
        private float _toastUntil;

        public PlaybackOverlay(IPlaybackSettingsHost settings, Action resume, Action quit, Action nextCamera,
            Action toPet = null, Action toWallpaper = null, Action expand = null, Action toggleWall = null,
            Action<int> selectCamera = null)
        {
            _resume = resume;
            _quit = quit;
            _nextCamera = nextCamera;
            _toPet = toPet;
            _toWallpaper = toWallpaper;
            _expand = expand;
            _toggleWall = toggleWall;
            _selectCamera = selectCamera;
            _font = PickFont();
            if (settings != null) _settingsPanel = new PlaybackSettingsPanel(settings, _font);
        }

        /// <summary>True while the pause-layer settings pages are open.</summary>
        public bool SettingsOpen
        {
            get { return _settingsPanel != null && _settingsPanel.Visible; }
        }

        public void CloseSettings()
        {
            if (_settingsPanel != null) _settingsPanel.Close();
        }

        /// <summary>Diagnostics (--open-settings): opens a page without simulating input.</summary>
        public void OpenSettings(string tab)
        {
            if (_settingsPanel == null) return;
            _settingsPanel.Open();
            _settingsPanel.SelectTab(tab);
        }

        /// <summary>Short status line above the bottom edge (camera switches, hint style detailed).</summary>
        public void ShowHint(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            _toast = text;
            _toastUntil = Time.realtimeSinceStartup + 3f;
        }

        /// <summary>The UI language changed; rebuild every style with a font that covers the new script.</summary>
        public void RefreshFont()
        {
            _font = PickFont();
            _stylesReady = false;
            if (_settingsPanel != null) _settingsPanel.SetFont(_font);
        }

        public void Draw(PlaybackViewModel view)
        {
            if (view == null) return;
            // The overlay follows the screen size, but it must not scale with GUI.matrix: an IMGUI
            // font is rasterized at its style font size and then matrix-scaled, which turns 2x text
            // into a blurry bitmap. Everything below is laid out in real pixels, with S() mapping
            // the 1280x720 design units.
            _scale = Mathf.Clamp(Screen.height / 720f, 0.8f, 2.2f);
            EnsureStyles();
            if (view.WallShown && !view.Loading && string.IsNullOrEmpty(view.Error))
                DrawWall(view);
            if (string.Equals(view.Surface, "wallpaper", StringComparison.Ordinal))
            {
                DrawPet(view, false);
                return;
            }
            if (string.Equals(view.Surface, "pet", StringComparison.Ordinal))
            {
                DrawPet(view, true);
                return;
            }

            float width = Screen.width;
            float height = Screen.height;

            if (view.Loading)
            {
                DrawCenterCard(width, height, PlayerText.T("player.loading.title"),
                    string.IsNullOrEmpty(view.LoadingText) ? PlayerText.T("player.loading.package") : view.LoadingText, null);
                return;
            }

            if (!string.IsNullOrEmpty(view.Error))
            {
                DrawError(width, height, view);
                return;
            }

            if (_settingsPanel != null && _settingsPanel.Visible)
            {
                _settingsPanel.Draw(width, height, _scale);
            }
            else if (view.Paused)
            {
                DrawPause(width, height, view);
            }
            else
            {
                DrawToast(width, height);
            }
        }

        /// <summary>Maps 1280x720 design units to real pixels.</summary>
        private float S(float value)
        {
            return value * _scale;
        }

        /// <summary>A font size that stays crisp because it is rasterized at the real pixel size.</summary>
        private int F(int size)
        {
            return Mathf.Max(1, Mathf.RoundToInt(size * _scale));
        }

        /// <summary>Camera hints are drawn only while the room is being watched, never over a layer.</summary>
        private void DrawToast(float width, float height)
        {
            if (string.IsNullOrEmpty(_toast)) return;
            if (Time.realtimeSinceStartup >= _toastUntil)
            {
                _toast = null;
                return;
            }

            float textWidth = _toastText.CalcSize(new GUIContent(_toast)).x;
            float boxWidth = Mathf.Min(width - S(40f), textWidth + S(32f));
            var rect = new Rect((width - boxWidth) * 0.5f, height - S(72f), boxWidth, S(32f));
            GUI.DrawTexture(rect, _toastBackdrop, ScaleMode.StretchToFill);
            GUI.Label(rect, _toast, _toastText);
        }

        /// <summary>
        /// Draws the monitor wall: the feeds tile the screen edge to edge with no margins or labels.
        /// In the window surface a click focuses that camera full-screen.
        /// </summary>
        private void DrawWall(PlaybackViewModel view)
        {
            float width = Screen.width;
            float height = Screen.height;
            GUI.DrawTexture(new Rect(0f, 0f, width, height), _wallBackdrop);

            MonitorWall wall = view.Wall;
            if (wall != null && wall.Ready)
            {
                Event current = Event.current;
                for (int i = 0; i < wall.Count; i++)
                {
                    Rect feed = wall.FeedAt(i);
                    // Snap tile edges to whole screen pixels so neighbouring feeds share a boundary
                    // exactly; otherwise fractional GUI coordinates leave hairline seams.
                    float left = Mathf.Round(feed.x * Screen.width);
                    float top = Mathf.Round(feed.y * Screen.height);
                    float right = Mathf.Round((feed.x + feed.width) * Screen.width);
                    float bottom = Mathf.Round((feed.y + feed.height) * Screen.height);
                    var rect = new Rect(left, top, right - left, bottom - top);
                    Texture texture = wall.TextureAt(i);
                    if (texture != null)
                        GUI.DrawTexture(rect, texture, ScaleMode.StretchToFill, false);

                    if (view.WallInteractive && current != null && current.type == EventType.MouseDown &&
                        current.button == 0 && rect.Contains(current.mousePosition))
                    {
                        current.Use();
                        if (_selectCamera != null) _selectCamera(wall.CameraIndexAt(i));
                        break;
                    }
                }
            }
        }

        private void DrawPause(float width, float height, PlaybackViewModel view)
        {
            GUI.Box(new Rect(0f, 0f, width, height), GUIContent.none, _overlay);
            float cardWidth = S(420f);
            float cardHeight = S(330f);
            var card = new Rect((width - cardWidth) * 0.5f, height * 0.5f - cardHeight * 0.5f, cardWidth, cardHeight);
            GUI.Box(card, GUIContent.none, _panel);
            GUI.Label(new Rect(card.x + S(24f), card.y + S(22f), card.width - S(48f), S(32f)),
                PlayerText.T("player.pause.title"), _centerTitle);
            GUI.Label(new Rect(card.x + S(24f), card.y + S(62f), card.width - S(48f), S(60f)),
                PlayerText.T("player.pause.body"), _centerBody);

            if (GUI.Button(new Rect(card.x + S(24f), card.y + S(132f), S(180f), S(38f)),
                    PlayerText.T("player.pause.resume"), _button)) _resume();
            if (GUI.Button(new Rect(card.x + card.width - S(204f), card.y + S(132f), S(180f), S(38f)),
                    PlayerText.T(view.Playtest ? "player.pause.backToEditor" : "player.home"), _button)) _quit();
            if (view.CameraSwitchEnabled && view.CameraCount > 1)
            {
                if (GUI.Button(new Rect(card.x + S(24f), card.y + S(180f), S(180f), S(30f)),
                        PlayerText.T("player.pause.nextCamera"), _button) && _nextCamera != null)
                    _nextCamera();
                if (_toggleWall != null && GUI.Button(new Rect(card.x + S(216f), card.y + S(180f), S(180f), S(30f)),
                        PlayerText.T(view.WallShown ? "player.pause.wallExit" : "player.pause.wall"), _button))
                    _toggleWall();
            }

            bool pet = view.CanUsePet && _toPet != null;
            bool wallpaper = view.CanUseWallpaper && _toWallpaper != null;
            string petLabel = PlayerText.T("player.pause.pet");
            string wallpaperLabel = PlayerText.T("player.pause.wallpaper");
            if (pet && wallpaper)
            {
                if (GUI.Button(new Rect(card.x + S(24f), card.y + S(218f), S(180f), S(30f)), petLabel, _button)) _toPet();
                if (GUI.Button(new Rect(card.x + S(216f), card.y + S(218f), S(180f), S(30f)), wallpaperLabel, _button)) _toWallpaper();
            }
            else if (pet && GUI.Button(new Rect(card.x + S(24f), card.y + S(218f), S(372f), S(30f)), petLabel, _button))
            {
                _toPet();
            }
            else if (wallpaper && GUI.Button(new Rect(card.x + S(24f), card.y + S(218f), S(372f), S(30f)), wallpaperLabel, _button))
            {
                _toWallpaper();
            }

            if (_settingsPanel != null &&
                GUI.Button(new Rect(card.x + S(24f), card.y + S(262f), S(372f), S(34f)),
                    PlayerText.T("player.pause.settings"), _button))
                _settingsPanel.Open();
        }

        /// <summary>
        /// Pet and wallpaper surfaces: no status panel and no pause layer. Only the loading and error
        /// cards remain. The pet surface also shows two small buttons while the cursor is over it.
        /// </summary>
        private void DrawPet(PlaybackViewModel view, bool showButtons)
        {
            float width = Screen.width;
            float height = Screen.height;
            if (view.Loading)
            {
                DrawPetCard(width, height, PlayerText.T("player.loading.title"),
                    string.IsNullOrEmpty(view.LoadingText) ? PlayerText.T("player.loading.package") : view.LoadingText, null, null);
                return;
            }
            if (!string.IsNullOrEmpty(view.Error))
            {
                DrawPetCard(width, height, PlayerText.T("player.error.title"), view.Error,
                    _quit == null ? null : PlayerText.T("player.home"), _quit);
                return;
            }
            if (!showButtons || !view.Hovering) return;

            var expand = PetButtons.Expand(width);
            var close = PetButtons.Close(width);
            if (GUI.Button(expand, "□", _petButton) && _expand != null) _expand();
            if (GUI.Button(close, "×", _petButton) && _quit != null) _quit();
        }

        private void DrawPetCard(float width, float height, string title, string body, string action, Action onClick)
        {
            float cardWidth = Mathf.Clamp(width - S(48f), S(240f), S(420f));
            float cardHeight = S(190f);
            var card = new Rect((width - cardWidth) * 0.5f, (height - cardHeight) * 0.5f, cardWidth, cardHeight);
            GUI.Box(card, GUIContent.none, _panel);
            GUI.Label(new Rect(card.x + S(20f), card.y + S(18f), card.width - S(40f), S(30f)), title, _centerTitle);
            GUI.Label(new Rect(card.x + S(20f), card.y + S(56f), card.width - S(40f), S(74f)), body, _error);
            if (!string.IsNullOrEmpty(action) && onClick != null &&
                GUI.Button(new Rect(card.x + card.width * 0.5f - S(80f), card.y + S(138f), S(160f), S(34f)), action, _button))
                onClick();
        }

        private void DrawError(float width, float height, PlaybackViewModel view)
        {
            GUI.Box(new Rect(0f, 0f, width, height), GUIContent.none, _overlay);
            float cardWidth = Mathf.Min(S(620f), width - S(60f));
            var card = new Rect((width - cardWidth) * 0.5f, height * 0.5f - S(150f), cardWidth, S(300f));
            GUI.Box(card, GUIContent.none, _panel);
            GUI.Label(new Rect(card.x + S(24f), card.y + S(22f), card.width - S(48f), S(32f)), PlayerText.T("player.error.title"), _centerTitle);
            GUI.Label(new Rect(card.x + S(24f), card.y + S(70f), card.width - S(48f), S(150f)), view.Error, _error);
            if (GUI.Button(new Rect(card.x + card.width * 0.5f - S(90f), card.y + S(230f), S(180f), S(38f)),
                    PlayerText.T("player.home"), _button)) _quit();
        }

        private void DrawCenterCard(float width, float height, string title, string body, string hint)
        {
            GUI.Box(new Rect(0f, 0f, width, height), GUIContent.none, _overlay);
            var card = new Rect((width - S(460f)) * 0.5f, height * 0.5f - S(100f), S(460f), S(190f));
            GUI.Box(card, GUIContent.none, _panel);
            GUI.Label(new Rect(card.x + S(24f), card.y + S(24f), card.width - S(48f), S(30f)), title, _centerTitle);
            GUI.Label(new Rect(card.x + S(24f), card.y + S(66f), card.width - S(48f), S(80f)), body, _centerBody);
            if (!string.IsNullOrEmpty(hint))
                GUI.Label(new Rect(card.x + S(24f), card.y + S(148f), card.width - S(48f), S(24f)), hint, _muted);
        }

        /// <summary>
        /// Language-specific font with Latin and CJK fallbacks (ADR-0010 section 6). The array
        /// overload keeps a fallback chain, so author text in another script still finds glyphs.
        /// </summary>
        private static Font PickFont()
        {
            try
            {
                string[] wanted;
                switch (PlayerText.Language)
                {
                    case "ja":
                        wanted = new[] { "Yu Gothic UI", "Meiryo UI", "Microsoft YaHei UI", "Segoe UI", "Arial Unicode MS" };
                        break;
                    case "ko":
                        wanted = new[] { "Malgun Gothic", "Microsoft YaHei UI", "Segoe UI", "Arial Unicode MS" };
                        break;
                    case "zh-TW":
                        wanted = new[] { "Microsoft JhengHei UI", "Microsoft YaHei UI", "Segoe UI", "Arial Unicode MS" };
                        break;
                    case "zh-CN":
                        wanted = new[] { "Microsoft YaHei UI", "Microsoft JhengHei UI", "Segoe UI", "Arial Unicode MS" };
                        break;
                    default:
                        wanted = new[] { "Segoe UI", "Microsoft YaHei UI", "Yu Gothic UI", "Malgun Gothic", "Arial Unicode MS" };
                        break;
                }
                return Font.CreateDynamicFontFromOSFont(wanted, 15);
            }
            catch (Exception)
            {
            }
            return null;
        }

        private void EnsureStyles()
        {
            if (_stylesReady && Mathf.Approximately(_styleScale, _scale)) return;
            _stylesReady = true;
            _styleScale = _scale;

            _panel = new GUIStyle(GUI.skin.box);
            _panel.normal.background = MakeTexture(new Color(0.055f, 0.065f, 0.082f, 0.91f));
            _panel.border = new RectOffset(1, 1, 1, 1);
            _overlay = new GUIStyle(GUI.skin.box);
            _overlay.normal.background = MakeTexture(new Color(0.02f, 0.025f, 0.035f, 0.72f));

            _centerTitle = Style(22, new Color(0.95f, 0.96f, 0.99f), FontStyle.Bold);
            _centerTitle.alignment = TextAnchor.MiddleLeft;
            _muted = Style(12, new Color(0.58f, 0.62f, 0.7f), FontStyle.Normal);
            _error = Style(13, new Color(0.95f, 0.66f, 0.62f), FontStyle.Normal);
            _error.wordWrap = true;
            _centerBody = Style(13, new Color(0.72f, 0.77f, 0.85f), FontStyle.Normal);
            _centerBody.wordWrap = true;

            _button = new GUIStyle(GUI.skin.button);
            if (_font != null) _button.font = _font;
            _button.fontSize = F(14);
            _button.normal.textColor = new Color(0.9f, 0.92f, 0.96f);
            _button.hover.textColor = Color.white;
            _button.normal.background = MakeTexture(new Color(0.16f, 0.19f, 0.24f, 0.98f));
            _button.hover.background = MakeTexture(new Color(0.24f, 0.29f, 0.36f, 0.98f));
            _button.active.background = MakeTexture(new Color(0.31f, 0.55f, 0.6f, 0.98f));
            _button.border = new RectOffset(1, 1, 1, 1);

            _petButton = new GUIStyle(GUI.skin.button);
            if (_font != null) _petButton.font = _font;
            _petButton.fontSize = F(14);
            _petButton.alignment = TextAnchor.MiddleCenter;
            _petButton.normal.textColor = new Color(0.92f, 0.94f, 0.97f, 0.9f);
            _petButton.hover.textColor = Color.white;
            _petButton.normal.background = MakeTexture(new Color(0.07f, 0.08f, 0.1f, 0.72f));
            _petButton.hover.background = MakeTexture(new Color(0.2f, 0.24f, 0.3f, 0.95f));
            _petButton.active.background = MakeTexture(new Color(0.31f, 0.55f, 0.6f, 0.95f));
            _petButton.border = new RectOffset(1, 1, 1, 1);

            _toastText = Style(13, new Color(0.92f, 0.95f, 0.99f), FontStyle.Normal);
            _toastText.alignment = TextAnchor.MiddleCenter;

            _wallBackdrop = MakeTexture(new Color(0.012f, 0.014f, 0.018f, 1f));
            _toastBackdrop = MakeTexture(new Color(0.04f, 0.05f, 0.065f, 0.86f));
        }

        private GUIStyle Style(int size, Color color, FontStyle fontStyle)
        {
            var style = new GUIStyle(GUI.skin.label);
            if (_font != null) style.font = _font;
            style.fontSize = F(size);
            style.fontStyle = fontStyle;
            style.normal.textColor = color;
            style.richText = false;
            return style;
        }

        private Texture2D MakeTexture(Color color)
        {
            Texture2D cached;
            if (_textureCache.TryGetValue(color, out cached) && cached != null) return cached;
            var texture = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            texture.SetPixel(0, 0, color);
            texture.Apply();
            _textureCache[color] = texture;
            _textures.Add(texture);
            return texture;
        }

        public void Dispose()
        {
            foreach (var texture in _textures)
                if (texture != null) UnityEngine.Object.Destroy(texture);
            _textures.Clear();
            _textureCache.Clear();
        }
    }

    /// <summary>
    /// Geometry of the two hover buttons on the pet surface. Shared by the overlay and the player so a
    /// press that starts on a button never also starts a window drag. Sizes are 1280x720 design units
    /// scaled to the real screen, matching the overlay's S() mapping.
    /// </summary>
    public static class PetButtons
    {
        public const float Size = 26f;
        public const float Margin = 8f;
        public const float Gap = 6f;

        private static float Scale
        {
            get { return Mathf.Clamp(Screen.height / 720f, 0.8f, 2.2f); }
        }

        public static Rect Expand(float width)
        {
            float s = Scale;
            float size = Size * s;
            return new Rect(width - (Margin + Size * 2f + Gap) * s, Margin * s, size, size);
        }

        public static Rect Close(float width)
        {
            float s = Scale;
            float size = Size * s;
            return new Rect(width - (Margin + Size) * s, Margin * s, size, size);
        }

        public static bool Hits(Vector2 guiPoint, float width)
        {
            return Expand(width).Contains(guiPoint) || Close(width).Contains(guiPoint);
        }
    }
}
