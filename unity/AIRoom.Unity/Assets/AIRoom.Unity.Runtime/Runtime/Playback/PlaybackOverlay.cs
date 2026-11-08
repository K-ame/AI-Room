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
        private readonly Font _font;
        private readonly List<Texture2D> _textures = new List<Texture2D>();
        private GUIStyle _panel;
        private GUIStyle _muted;
        private GUIStyle _error;
        private GUIStyle _button;
        private GUIStyle _overlay;
        private GUIStyle _centerTitle;
        private GUIStyle _centerBody;
        private GUIStyle _petButton;
        private Texture2D _wallBackdrop;
        private bool _stylesReady;

        public PlaybackOverlay(Action resume, Action quit, Action nextCamera, Action toPet = null,
            Action toWallpaper = null, Action expand = null, Action toggleWall = null,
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
        }

        public void Draw(PlaybackViewModel view)
        {
            if (view == null) return;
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

            float scale = Mathf.Clamp(Screen.height / 720f, 0.8f, 2.2f);
            Matrix4x4 previous = GUI.matrix;
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(scale, scale, 1f));
            float width = Screen.width / scale;
            float height = Screen.height / scale;

            if (view.Loading)
            {
                DrawCenterCard(width, height, PlayerText.T("player.loading.title"),
                    string.IsNullOrEmpty(view.LoadingText) ? PlayerText.T("player.loading.package") : view.LoadingText, null);
                GUI.matrix = previous;
                return;
            }

            if (!string.IsNullOrEmpty(view.Error))
            {
                DrawError(width, height, view);
                GUI.matrix = previous;
                return;
            }

            if (view.Paused) DrawPause(width, height, view);

            GUI.matrix = previous;
        }

        /// <summary>
        /// Draws the monitor wall: the feeds tile the screen edge to edge with no margins or labels.
        /// In the window surface a click focuses that camera full-screen.
        /// </summary>
        private void DrawWall(PlaybackViewModel view)
        {
            float scale = Mathf.Clamp(Screen.height / 720f, 0.8f, 2.2f);
            Matrix4x4 previous = GUI.matrix;
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(scale, scale, 1f));
            float width = Screen.width / scale;
            float height = Screen.height / scale;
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
                    float left = Mathf.Round(feed.x * Screen.width) / scale;
                    float top = Mathf.Round(feed.y * Screen.height) / scale;
                    float right = Mathf.Round((feed.x + feed.width) * Screen.width) / scale;
                    float bottom = Mathf.Round((feed.y + feed.height) * Screen.height) / scale;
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

            GUI.matrix = previous;
        }

        private void DrawPause(float width, float height, PlaybackViewModel view)
        {
            GUI.Box(new Rect(0f, 0f, width, height), GUIContent.none, _overlay);
            float cardWidth = 420f;
            var card = new Rect((width - cardWidth) * 0.5f, height * 0.5f - 135f, cardWidth, 270f);
            GUI.Box(card, GUIContent.none, _panel);
            GUI.Label(new Rect(card.x + 24f, card.y + 22f, card.width - 48f, 32f), PlayerText.T("player.pause.title"), _centerTitle);
            GUI.Label(new Rect(card.x + 24f, card.y + 62f, card.width - 48f, 60f),
                PlayerText.T("player.pause.body"), _centerBody);

            if (GUI.Button(new Rect(card.x + 24f, card.y + 140f, 180f, 38f), PlayerText.T("player.pause.resume"), _button)) _resume();
            if (GUI.Button(new Rect(card.x + card.width - 204f, card.y + 140f, 180f, 38f), PlayerText.T("player.home"), _button)) _quit();
            if (view.CameraCount > 1)
            {
                if (GUI.Button(new Rect(card.x + 24f, card.y + 188f, 180f, 30f),
                        PlayerText.T("player.pause.nextCamera"), _button) && _nextCamera != null)
                    _nextCamera();
                if (_toggleWall != null && GUI.Button(new Rect(card.x + 216f, card.y + 188f, 180f, 30f),
                        PlayerText.T(view.WallShown ? "player.pause.wallExit" : "player.pause.wall"), _button))
                    _toggleWall();
            }

            bool pet = view.CanUsePet && _toPet != null;
            bool wallpaper = view.CanUseWallpaper && _toWallpaper != null;
            string petLabel = PlayerText.T("player.pause.pet");
            string wallpaperLabel = PlayerText.T("player.pause.wallpaper");
            if (pet && wallpaper)
            {
                if (GUI.Button(new Rect(card.x + 24f, card.y + 226f, 180f, 30f), petLabel, _button)) _toPet();
                if (GUI.Button(new Rect(card.x + 216f, card.y + 226f, 180f, 30f), wallpaperLabel, _button)) _toWallpaper();
            }
            else if (pet && GUI.Button(new Rect(card.x + 24f, card.y + 226f, 372f, 30f), petLabel, _button))
            {
                _toPet();
            }
            else if (wallpaper && GUI.Button(new Rect(card.x + 24f, card.y + 226f, 372f, 30f), wallpaperLabel, _button))
            {
                _toWallpaper();
            }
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
            float cardWidth = Mathf.Clamp(width - 48f, 240f, 420f);
            const float cardHeight = 190f;
            var card = new Rect((width - cardWidth) * 0.5f, (height - cardHeight) * 0.5f, cardWidth, cardHeight);
            GUI.Box(card, GUIContent.none, _panel);
            GUI.Label(new Rect(card.x + 20f, card.y + 18f, card.width - 40f, 30f), title, _centerTitle);
            GUI.Label(new Rect(card.x + 20f, card.y + 56f, card.width - 40f, 74f), body, _error);
            if (!string.IsNullOrEmpty(action) && onClick != null &&
                GUI.Button(new Rect(card.x + card.width * 0.5f - 80f, card.y + 138f, 160f, 34f), action, _button))
                onClick();
        }

        private void DrawError(float width, float height, PlaybackViewModel view)
        {
            GUI.Box(new Rect(0f, 0f, width, height), GUIContent.none, _overlay);
            float cardWidth = Mathf.Min(620f, width - 60f);
            var card = new Rect((width - cardWidth) * 0.5f, height * 0.5f - 150f, cardWidth, 300f);
            GUI.Box(card, GUIContent.none, _panel);
            GUI.Label(new Rect(card.x + 24f, card.y + 22f, card.width - 48f, 32f), PlayerText.T("player.error.title"), _centerTitle);
            GUI.Label(new Rect(card.x + 24f, card.y + 70f, card.width - 48f, 150f), view.Error, _error);
            if (GUI.Button(new Rect(card.x + card.width * 0.5f - 90f, card.y + 230f, 180f, 38f), PlayerText.T("player.home"), _button)) _quit();
        }

        private void DrawCenterCard(float width, float height, string title, string body, string hint)
        {
            GUI.Box(new Rect(0f, 0f, width, height), GUIContent.none, _overlay);
            var card = new Rect((width - 460f) * 0.5f, height * 0.5f - 100f, 460f, 190f);
            GUI.Box(card, GUIContent.none, _panel);
            GUI.Label(new Rect(card.x + 24f, card.y + 24f, card.width - 48f, 30f), title, _centerTitle);
            GUI.Label(new Rect(card.x + 24f, card.y + 66f, card.width - 48f, 80f), body, _centerBody);
            if (!string.IsNullOrEmpty(hint))
                GUI.Label(new Rect(card.x + 24f, card.y + 148f, card.width - 48f, 24f), hint, _muted);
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
            if (_stylesReady) return;
            _stylesReady = true;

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
            _button.fontSize = 14;
            _button.normal.textColor = new Color(0.9f, 0.92f, 0.96f);
            _button.hover.textColor = Color.white;
            _button.normal.background = MakeTexture(new Color(0.16f, 0.19f, 0.24f, 0.98f));
            _button.hover.background = MakeTexture(new Color(0.24f, 0.29f, 0.36f, 0.98f));
            _button.active.background = MakeTexture(new Color(0.31f, 0.55f, 0.6f, 0.98f));
            _button.border = new RectOffset(1, 1, 1, 1);

            _petButton = new GUIStyle(GUI.skin.button);
            if (_font != null) _petButton.font = _font;
            _petButton.fontSize = 14;
            _petButton.alignment = TextAnchor.MiddleCenter;
            _petButton.normal.textColor = new Color(0.92f, 0.94f, 0.97f, 0.9f);
            _petButton.hover.textColor = Color.white;
            _petButton.normal.background = MakeTexture(new Color(0.07f, 0.08f, 0.1f, 0.72f));
            _petButton.hover.background = MakeTexture(new Color(0.2f, 0.24f, 0.3f, 0.95f));
            _petButton.active.background = MakeTexture(new Color(0.31f, 0.55f, 0.6f, 0.95f));
            _petButton.border = new RectOffset(1, 1, 1, 1);

            _wallBackdrop = MakeTexture(new Color(0.012f, 0.014f, 0.018f, 1f));
        }

        private GUIStyle Style(int size, Color color, FontStyle fontStyle)
        {
            var style = new GUIStyle(GUI.skin.label);
            if (_font != null) style.font = _font;
            style.fontSize = size;
            style.fontStyle = fontStyle;
            style.normal.textColor = color;
            style.richText = false;
            return style;
        }

        private Texture2D MakeTexture(Color color)
        {
            var texture = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            texture.SetPixel(0, 0, color);
            texture.Apply();
            _textures.Add(texture);
            return texture;
        }

        public void Dispose()
        {
            foreach (var texture in _textures)
                if (texture != null) UnityEngine.Object.Destroy(texture);
            _textures.Clear();
        }
    }

    /// <summary>
    /// Geometry of the two hover buttons on the pet surface. Shared by the overlay and the player so a
    /// press that starts on a button never also starts a window drag.
    /// </summary>
    public static class PetButtons
    {
        public const float Size = 26f;
        public const float Margin = 8f;
        public const float Gap = 6f;

        public static Rect Expand(float width)
        {
            return new Rect(width - Margin - Size * 2f - Gap, Margin, Size, Size);
        }

        public static Rect Close(float width)
        {
            return new Rect(width - Margin - Size, Margin, Size, Size);
        }

        public static bool Hits(Vector2 guiPoint, float width)
        {
            return Expand(width).Contains(guiPoint) || Close(width).Contains(guiPoint);
        }
    }
}
