using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace AIRoom.Unity
{
    /// <summary>
    /// Pause-layer settings pages (editor-ui.md section 6.1): General, Runtime and Room. IMGUI keeps
    /// the player self-contained and dependency-free; the panel is only built while it is open, so
    /// nothing here runs during normal playback.
    /// </summary>
    internal sealed class PlaybackSettingsPanel : IDisposable
    {
        private readonly IPlaybackSettingsHost _host;
        private readonly List<Texture2D> _textures = new List<Texture2D>();
        private readonly Dictionary<Color, Texture2D> _textureCache = new Dictionary<Color, Texture2D>();
        private readonly Dictionary<string, string> _numberBuffers = new Dictionary<string, string>(StringComparer.Ordinal);
        private Font _font;
        private bool _stylesReady;
        private float _styleScale;
        private float _scale = 1f;
        private string _tab = "common";
        private string _query = string.Empty;
        private Vector2 _scroll;
        private float _contentWidth;

        private GUIStyle _overlay;
        private GUIStyle _panel;
        private GUIStyle _title;
        private GUIStyle _group;
        private GUIStyle _label;
        private GUIStyle _help;
        private GUIStyle _muted;
        private GUIStyle _warn;
        private GUIStyle _badge;
        private GUIStyle _button;
        private GUIStyle _buttonOn;
        private GUIStyle _small;
        private GUIStyle _field;
        private GUIStyle _slider;
        private GUIStyle _thumb;
        private GUIStyle _scrollbar;
        private GUIStyle _toastText;
        private Texture2D _dot;

        public PlaybackSettingsPanel(IPlaybackSettingsHost host, Font font)
        {
            _host = host;
            _font = font;
        }

        public bool Visible { get; private set; }

        public void Open()
        {
            Visible = true;
            _scroll = Vector2.zero;
            _numberBuffers.Clear();
        }

        public void Close()
        {
            Visible = false;
            _numberBuffers.Clear();
        }

        /// <summary>Diagnostics: opens a page directly; unknown ids fall back to the general page.</summary>
        public void SelectTab(string id)
        {
            if (string.Equals(id, "runtime", StringComparison.Ordinal)) _tab = "runtime";
            else if (string.Equals(id, "room", StringComparison.Ordinal)) _tab = "room";
            else _tab = "common";
            _scroll = Vector2.zero;
            _numberBuffers.Clear();
        }

        /// <summary>The language changed; recreate styles with a font that covers the new script.</summary>
        public void SetFont(Font font)
        {
            _font = font;
            _stylesReady = false;
        }

        // ------------------------------------------------------------------ layout

        public void Draw(float width, float height, float scale)
        {
            _scale = scale;
            EnsureStyles();
            GUI.Box(new Rect(0f, 0f, width, height), GUIContent.none, _overlay);

            float panelWidth = Mathf.Min(S(940f), width - S(48f));
            float panelHeight = Mathf.Min(S(660f), height - S(32f));
            var panel = new Rect((width - panelWidth) * 0.5f, (height - panelHeight) * 0.5f,
                panelWidth, panelHeight);
            GUI.Box(panel, GUIContent.none, _panel);
            GUI.Label(new Rect(panel.x + S(24f), panel.y + S(16f), S(320f), S(30f)),
                PlayerText.T("settings.title"), _title);
            if (GUI.Button(new Rect(panel.x + panelWidth - S(46f), panel.y + S(16f), S(28f), S(26f)), "×", _button))
            {
                Close();
                return;
            }

            Tab("common", PlayerText.T("settings.common"), panel.x + S(20f), panel.y + S(62f), S(150f));
            Tab("runtime", PlayerText.T("settings.runtime"), panel.x + S(20f), panel.y + S(106f), S(150f));
            Tab("room", PlayerText.T("settings.room"), panel.x + S(20f), panel.y + S(150f), S(150f));
            if (_tab == "room") GUI.Label(new Rect(panel.x + S(20f), panel.y + S(194f), S(150f), S(40f)),
                PlayerText.T("room.settingsBody"), _muted);

            float contentX = panel.x + S(190f);
            float contentWidth = panelWidth - S(214f);
            float contentY = panel.y + S(62f);
            float contentHeight = panelHeight - S(124f);
            if (_tab == "room")
            {
                Rect search = new Rect(contentX, contentY, contentWidth, S(28f));
                GUI.SetNextControlName("settings.room.search");
                string edited = GUI.TextField(search, _query, 80, _field);
                if (edited != _query) _query = edited;
                if (string.IsNullOrEmpty(_query) && GUI.GetNameOfFocusedControl() != "settings.room.search")
                    GUI.Label(new Rect(search.x + S(9f), search.y, search.width - S(18f), search.height),
                        PlayerText.T("room.filterPlaceholder"), _muted);
                contentY += S(38f);
                contentHeight -= S(38f);
            }

            _contentWidth = contentWidth - S(18f);
            GUILayout.BeginArea(new Rect(contentX, contentY, contentWidth, contentHeight));
            _scroll = GUILayout.BeginScrollView(_scroll, false, false,
                GUIStyle.none, _scrollbar, GUIStyle.none);
            GUILayout.BeginVertical(GUILayout.Width(_contentWidth));
            if (_tab == "runtime") DrawRuntime();
            else if (_tab == "room") DrawRoom();
            else DrawGeneral();
            GUILayout.Space(S(16f));
            GUILayout.EndVertical();
            GUILayout.EndScrollView();
            GUILayout.EndArea();

            if (GUI.Button(new Rect(panel.x + S(20f), panel.y + panelHeight - S(48f), S(180f), S(32f)),
                    PlayerText.T("settings.resetPage"), _button))
                ResetPage();
            if (GUI.Button(new Rect(panel.x + panelWidth - S(140f), panel.y + panelHeight - S(48f), S(120f), S(32f)),
                    PlayerText.T("settings.done"), _buttonOn))
                Close();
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

        private void Tab(string id, string label, float x, float y, float width)
        {
            if (!GUI.Button(new Rect(x, y, width, S(34f)), label, _tab == id ? _buttonOn : _button)) return;
            if (_tab == id) return;
            _tab = id;
            _scroll = Vector2.zero;
            _numberBuffers.Clear();
        }

        // ------------------------------------------------------------------ general

        private void DrawGeneral()
        {
            SectionHeader(PlayerText.T("settings.common"), PlayerText.T("settings.generalHint"));
            GUILayout.Space(S(4f));

            Row(PlayerText.T("settings.language"), PlayerText.T("settings.languageHint"), false, null, S(420f), () =>
            {
                string[] codes = { "en", "zh-CN", "zh-TW", "ja", "ko" };
                string[] labels =
                {
                    PlayerText.T("language.en"), PlayerText.T("language.zhCN"), PlayerText.T("language.zhTW"),
                    PlayerText.T("language.ja"), PlayerText.T("language.ko")
                };
                int current = 0;
                for (int i = 0; i < codes.Length; i++)
                    if (string.Equals(codes[i], _host.Language, StringComparison.Ordinal)) { current = i; break; }
                int picked = Segmented(current, labels, 5);
                if (picked != current) _host.SetLanguage(codes[picked]);
            });

            Row(PlayerText.T("settings.reduceMotion"), PlayerText.T("settings.reduceMotionHint"), false, null, S(84f), () =>
            {
                if (Toggle(_host.ReduceMotion)) _host.SetReduceMotion(!_host.ReduceMotion);
            });
        }

        // ------------------------------------------------------------------ runtime

        private void DrawRuntime()
        {
            SectionHeader(PlayerText.T("settings.runtime"), PlayerText.T("settings.runtimeHint"));
            GUILayout.Space(S(4f));

            Row(PlayerText.T("settings.displayMode"), PlayerText.T("settings.displayModeHint"), false, null, S(360f), () =>
            {
                string[] values = { "windowed", "borderless", "fullscreen" };
                string[] labels =
                {
                    PlayerText.T("settings.displayWindowed"), PlayerText.T("settings.displayBorderless"),
                    PlayerText.T("settings.displayFullscreen")
                };
                int current = IndexOf(values, _host.DisplayMode);
                int picked = Segmented(current, labels, 3);
                if (picked != current) _host.SetDisplayMode(values[picked]);
            });

            GUILayout.Space(S(10f));
            GUILayout.Label(PlayerText.T("settings.graphics"), _group);
            GUILayout.Label(PlayerText.T("settings.graphicsHint"), _help);
            GUILayout.Space(S(2f));

            Row(PlayerText.T("settings.quality"), PlayerText.T("settings.qualityHint"), false, null, S(420f), () =>
            {
                string[] values = { "low", "medium", "high", "ultra", "custom" };
                string[] labels =
                {
                    PlayerText.T("settings.qualityLow"), PlayerText.T("settings.qualityMedium"),
                    PlayerText.T("settings.qualityHigh"), PlayerText.T("settings.qualityUltra"),
                    PlayerText.T("settings.qualityCustom")
                };
                int current = IndexOf(values, _host.Quality);
                int picked = Segmented(current, labels, 3);
                if (picked != current) _host.SetQuality(values[picked]);
            });

            Row(PlayerText.T("settings.renderScale"), PlayerText.T("settings.renderScaleHint"), false, null, S(420f), () =>
            {
                int[] values = { 50, 75, 100, 125, 150, 200 };
                string[] labels = { "50%", "75%", "100%", "125%", "150%", "200%" };
                int current = 2;
                for (int i = 0; i < values.Length; i++)
                    if (values[i] == _host.RenderScale) { current = i; break; }
                int picked = Segmented(current, labels, 3);
                if (picked != current) _host.SetRenderScale(values[picked]);
            });

            Row(PlayerText.T("settings.msaa"), PlayerText.T("settings.msaaHint"), false, null, S(340f), () =>
            {
                int[] values = { 0, 2, 4, 8 };
                string[] labels = { PlayerText.T("settings.off"), "2×", "4×", "8×" };
                int current = 2;
                for (int i = 0; i < values.Length; i++)
                    if (values[i] == _host.Msaa) { current = i; break; }
                int picked = Segmented(current, labels, 4);
                if (picked != current) _host.SetMsaa(values[picked]);
            });

            Row(PlayerText.T("settings.postAa"), PlayerText.T("settings.postAaHint"), false, null, S(340f), () =>
            {
                string[] values = { "off", "fxaa", "smaa" };
                string[] labels = { PlayerText.T("settings.off"), "FXAA", "SMAA" };
                int current = IndexOf(values, _host.PostAa);
                int picked = Segmented(current, labels, 3);
                if (picked != current) _host.SetPostAa(values[picked]);
            });

            Row(PlayerText.T("settings.textureQuality"), PlayerText.T("settings.textureQualityHint"), false, null, S(360f), () =>
            {
                string[] values = { "full", "half", "quarter" };
                string[] labels =
                {
                    PlayerText.T("settings.textureFull"), PlayerText.T("settings.textureHalf"),
                    PlayerText.T("settings.textureQuarter")
                };
                int current = IndexOf(values, _host.TextureQuality);
                int picked = Segmented(current, labels, 3);
                if (picked != current) _host.SetTextureQuality(values[picked]);
            });

            Row(PlayerText.T("settings.anisotropic"), PlayerText.T("settings.anisotropicHint"), false, null, S(400f), () =>
            {
                int[] values = { 1, 2, 4, 8, 16 };
                string[] labels = { PlayerText.T("settings.off"), "2×", "4×", "8×", "16×" };
                int current = 2;
                for (int i = 0; i < values.Length; i++)
                    if (values[i] == _host.AnisotropicFiltering) { current = i; break; }
                int picked = Segmented(current, labels, 3);
                if (picked != current) _host.SetAnisotropicFiltering(values[picked]);
            });

            Row(PlayerText.T("settings.shadows"), PlayerText.T("settings.shadowsHint"), false, null, S(380f), () =>
            {
                string[] values = { "off", "low", "medium", "high" };
                string[] labels =
                {
                    PlayerText.T("settings.off"), PlayerText.T("settings.qualityLow"),
                    PlayerText.T("settings.qualityMedium"), PlayerText.T("settings.qualityHigh")
                };
                int current = IndexOf(values, _host.Shadows);
                int picked = Segmented(current, labels, 4);
                if (picked != current) _host.SetShadows(values[picked]);
            });

            GUILayout.Space(S(10f));
            Row(PlayerText.T("settings.vsync"), PlayerText.T("settings.vsyncHint"), false, null, S(84f), () =>
            {
                if (Toggle(_host.VSync)) _host.SetVSync(!_host.VSync);
            });

            Row(PlayerText.T("settings.fpsLimit"), PlayerText.T("settings.fpsLimitHint"), false, null, S(420f), () =>
            {
                int[] values = { 30, 60, 90, 120, 144, 0 };
                string[] labels =
                {
                    "30", "60", "90", "120", "144", PlayerText.T("settings.fpsUnlimited")
                };
                int current = 1;
                for (int i = 0; i < values.Length; i++)
                    if (values[i] == _host.FpsCap) { current = i; break; }
                int picked = Segmented(current, labels, 3);
                if (picked != current) _host.SetFpsCap(values[picked]);
            });

            Row(PlayerText.T("settings.pauseOnFocusLoss"), PlayerText.T("settings.pauseOnFocusLossHint"), false, null, S(84f), () =>
            {
                if (Toggle(_host.PauseOnFocusLoss)) _host.SetPauseOnFocusLoss(!_host.PauseOnFocusLoss);
            });

            Row(PlayerText.T("settings.cameraNavigation"), PlayerText.T("settings.cameraNavigationHint"), false, null, S(84f), () =>
            {
                if (Toggle(_host.CameraNavigation)) _host.SetCameraNavigation(!_host.CameraNavigation);
            });

            GUILayout.Space(S(10f));
            Row(PlayerText.T("settings.masterVolume"), PlayerText.T("settings.masterVolumeHint"), false, null, S(300f), () =>
            {
                GUILayout.BeginHorizontal();
                float value = GUI.HorizontalSlider(GUILayoutUtility.GetRect(S(216f), S(18f)),
                    _host.MasterVolume, 0f, 1f, _slider, _thumb);
                value = Mathf.Round(value * 100f) / 100f;
                if (Mathf.Abs(value - _host.MasterVolume) > 0.001f) _host.SetMasterVolume(value);
                GUILayout.Label(Mathf.RoundToInt(_host.MasterVolume * 100f) + "%", _label,
                    GUILayout.Width(S(46f)));
                GUILayout.EndHorizontal();
            });

            Row(PlayerText.T("settings.mute"), PlayerText.T("settings.muteHint"), false, null, S(84f), () =>
            {
                if (Toggle(_host.Muted)) _host.SetMuted(!_host.Muted);
            });
        }

        // ------------------------------------------------------------------ room

        private void DrawRoom()
        {
            AuthorSettingsRuntime room = _host.RoomSettings;
            if (room == null || !room.HasContent)
            {
                GUILayout.Space(S(8f));
                GUILayout.Label(PlayerText.T("room.emptyTitle"), _group);
                GUILayout.Label(room != null && room.Present
                        ? PlayerText.T("room.emptyBody")
                        : PlayerText.T("room.noSettings"), _help);
                return;
            }

            GUILayout.Space(S(4f));
            GUILayout.Label(PlayerText.T("room.authorProvided"), _badge);
            int modified = CountModified(room.Features()) + CountModified(room.Settings());
            if (modified > 0)
                GUILayout.Label(PlayerText.F("room.modifiedCount", ("count", modified)), _muted);

            List<AuthorFeatureView> features = room.Features();
            List<AuthorSettingView> settings = room.Settings();
            bool any = false;

            string group = null;
            for (int i = 0; i < features.Count; i++)
            {
                AuthorFeatureView view = features[i];
                if (!Matches(view.Label, view.Description, view.Group)) continue;
                any = true;
                if (!string.Equals(group, view.Group, StringComparison.Ordinal))
                {
                    group = view.Group;
                    GroupHeader(room, features, settings, group);
                }
                DrawFeature(room, view);
            }

            group = null;
            for (int i = 0; i < settings.Count; i++)
            {
                AuthorSettingView view = settings[i];
                if (!Matches(view.Label, view.Description, view.Group)) continue;
                any = true;
                if (!string.Equals(group, view.Group, StringComparison.Ordinal))
                {
                    group = view.Group;
                    GroupHeader(room, features, settings, group);
                }
                DrawSetting(room, view);
            }

            if (!any)
                GUILayout.Label(PlayerText.F("room.noMatch", ("query", _query)), _muted);
        }

        private void GroupHeader(AuthorSettingsRuntime room, List<AuthorFeatureView> features,
            List<AuthorSettingView> settings, string group)
        {
            int changed = 0;
            for (int i = 0; i < features.Count; i++)
                if (string.Equals(features[i].Group, group, StringComparison.Ordinal) && features[i].Modified) changed++;
            for (int i = 0; i < settings.Count; i++)
                if (string.Equals(settings[i].Group, group, StringComparison.Ordinal) && settings[i].Modified) changed++;

            GUILayout.Space(S(12f));
            GUILayout.BeginHorizontal();
            GUILayout.Label(group, _group);
            if (changed > 0)
            {
                GUILayout.Label(PlayerText.F("room.modifiedCount", ("count", changed)), _muted,
                    GUILayout.Width(S(120f)));
                if (GUILayout.Button(PlayerText.T("room.restoreGroup"), _small, GUILayout.Width(S(110f))))
                    room.RestoreGroup(group);
            }
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
        }

        private void DrawFeature(AuthorSettingsRuntime room, AuthorFeatureView view)
        {
            Row(view.Label, view.Description, view.Modified, () => room.Restore(view.Id), S(84f),
                () =>
                {
                    if (Toggle(view.Enabled)) room.SetFeature(view.Id, !view.Enabled);
                }, view.Available, view.BlockedBy);
        }

        private void DrawSetting(AuthorSettingsRuntime room, AuthorSettingView view)
        {
            float control = view.Kind == AuthorSettingKind.Number ? S(320f) :
                view.Kind == AuthorSettingKind.Choice
                    ? Mathf.Min(S(440f), S(90f) * (view.Choices != null ? view.Choices.Count : 1)) : S(84f);
            Row(view.Label, view.Description, view.Modified, () => room.Restore(view.Id), control,
                () =>
                {
                    if (view.Kind == AuthorSettingKind.Toggle)
                    {
                        if (Toggle(view.ToggleValue)) room.SetToggle(view.Id, !view.ToggleValue);
                    }
                    else if (view.Kind == AuthorSettingKind.Choice)
                    {
                        if (view.Choices == null || view.Choices.Count == 0) return;
                        var labels = new string[view.Choices.Count];
                        int current = 0;
                        for (int i = 0; i < view.Choices.Count; i++)
                        {
                            labels[i] = view.Choices[i].Label;
                            if (string.Equals(view.Choices[i].Id, view.ChoiceValue, StringComparison.Ordinal))
                                current = i;
                        }
                        int picked = Segmented(current, labels, Mathf.Min(4, view.Choices.Count));
                        if (picked != current) room.SetChoice(view.Id, view.Choices[picked].Id);
                    }
                    else
                    {
                        DrawNumber(room, view);
                    }
                }, view.Available, view.BlockedBy);
        }

        private void DrawNumber(AuthorSettingsRuntime room, AuthorSettingView view)
        {
            GUILayout.BeginHorizontal();
            double value = view.NumberValue;
            float slider = GUI.HorizontalSlider(GUILayoutUtility.GetRect(S(200f), S(18f)),
                (float)value, (float)view.Min, (float)view.Max, _slider, _thumb);
            if (Mathf.Abs(slider - (float)value) > 1e-4f)
                room.SetNumber(view.Id, Snap(slider, view.Min, view.Max, view.Step));

            string key = view.Id + "@number";
            string buffer = _numberBuffers.ContainsKey(key)
                ? _numberBuffers[key]
                : AuthorSettingsRuntime.FormatNumber(view.NumberValue, string.Empty);
            GUI.SetNextControlName(key);
            string edited = GUILayout.TextField(buffer, 8, _field, GUILayout.Width(S(58f)), GUILayout.Height(S(24f)));
            if (!string.Equals(edited, buffer, StringComparison.Ordinal))
            {
                _numberBuffers[key] = edited;
                double parsed;
                if (double.TryParse(edited, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed))
                    room.SetNumber(view.Id, parsed);
            }
            if (Event.current.type == EventType.Repaint && GUI.GetNameOfFocusedControl() != key)
                _numberBuffers.Remove(key);
            if (!string.IsNullOrEmpty(view.Unit))
                GUILayout.Label(view.Unit, _muted, GUILayout.Width(S(26f)));
            GUILayout.EndHorizontal();
        }

        // ------------------------------------------------------------------ rows and controls

        private void SectionHeader(string title, string hint)
        {
            GUILayout.Label(title, _group);
            if (!string.IsNullOrEmpty(hint)) GUILayout.Label(hint, _help);
        }

        private void Row(string label, string description, bool modified, Action restore, float controlWidth,
            Action control, bool available = true, string blockedBy = null)
        {
            GUILayout.BeginHorizontal();
            GUILayout.BeginVertical();
            GUILayout.BeginHorizontal();
            if (modified)
            {
                Rect dot = GUILayoutUtility.GetRect(S(10f), S(14f), GUILayout.Width(S(10f)), GUILayout.Height(S(14f)));
                GUI.DrawTexture(new Rect(dot.x, dot.y + S(4f), S(6f), S(6f)), _dot);
            }
            GUILayout.Label(label, _label);
            if (modified && restore != null &&
                GUILayout.Button(PlayerText.T("room.restore"), _small, GUILayout.Width(S(64f))))
                restore();
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            if (!string.IsNullOrEmpty(description))
                GUILayout.Label(description, _help);
            if (!available && !string.IsNullOrEmpty(blockedBy))
                GUILayout.Label(PlayerText.F("room.requiresOn", ("feature", blockedBy)), _warn);
            GUILayout.EndVertical();

            GUILayout.Space(S(12f));
            GUILayout.BeginVertical(GUILayout.Width(controlWidth));
            bool previous = GUI.enabled;
            GUI.enabled = previous && available;
            control();
            GUI.enabled = previous;
            GUILayout.EndVertical();
            GUILayout.EndHorizontal();
            GUILayout.Space(S(10f));
        }

        private bool Toggle(bool value)
        {
            return GUILayout.Button(value ? PlayerText.T("settings.on") : PlayerText.T("settings.off"),
                value ? _buttonOn : _button, GUILayout.Width(S(76f)), GUILayout.Height(S(26f)));
        }

        /// <summary>Segmented choice control; returns the clicked index (or the current one).</summary>
        private int Segmented(int current, string[] labels, int perRow)
        {
            int picked = current;
            if (labels == null || labels.Length == 0) return picked;
            int index = 0;
            while (index < labels.Length)
            {
                GUILayout.BeginHorizontal();
                int end = Mathf.Min(index + Mathf.Max(1, perRow), labels.Length);
                for (int i = index; i < end; i++)
                {
                    if (GUILayout.Button(labels[i], i == current ? _buttonOn : _button,
                            GUILayout.Height(S(26f))))
                        picked = i;
                }
                GUILayout.EndHorizontal();
                index = end;
            }
            return picked;
        }

        private static double Snap(double value, double min, double max, double step)
        {
            if (step <= 0) return Math.Max(min, Math.Min(max, value));
            double snapped = Math.Round((value - min) / step) * step + min;
            return Math.Max(min, Math.Min(max, snapped));
        }

        private static int IndexOf(string[] values, string value)
        {
            if (values == null) return 0;
            for (int i = 0; i < values.Length; i++)
                if (string.Equals(values[i], value, StringComparison.Ordinal)) return i;
            return 0;
        }

        private bool Matches(string label, string description, string group)
        {
            if (string.IsNullOrEmpty(_query)) return true;
            return Contains(label) || Contains(description) || Contains(group);
        }

        private bool Contains(string text)
        {
            return !string.IsNullOrEmpty(text) &&
                   text.IndexOf(_query, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static int CountModified(List<AuthorFeatureView> views)
        {
            int count = 0;
            for (int i = 0; i < views.Count; i++) if (views[i].Modified) count++;
            return count;
        }

        private static int CountModified(List<AuthorSettingView> views)
        {
            int count = 0;
            for (int i = 0; i < views.Count; i++) if (views[i].Modified) count++;
            return count;
        }

        // ------------------------------------------------------------------ page reset

        private void ResetPage()
        {
            if (_tab == "runtime")
            {
                _host.SetDisplayMode("windowed");
                _host.SetQuality("high");
                _host.SetVSync(true);
                _host.SetFpsCap(60);
                _host.SetPauseOnFocusLoss(true);
                _host.SetCameraNavigation(false);
                _host.SetMasterVolume(0.8f);
                _host.SetMuted(false);
            }
            else if (_tab == "room")
            {
                if (_host.RoomSettings != null) _host.RoomSettings.RestoreAll();
            }
            else
            {
                _host.SetLanguage(null);
                _host.SetReduceMotion(false);
            }
        }

        // ------------------------------------------------------------------ styles

        private void EnsureStyles()
        {
            if (_stylesReady && Mathf.Approximately(_styleScale, _scale)) return;
            _stylesReady = true;
            _styleScale = _scale;

            _overlay = new GUIStyle(GUI.skin.box);
            _overlay.normal.background = MakeTexture(new Color(0.02f, 0.025f, 0.035f, 0.8f));
            _panel = new GUIStyle(GUI.skin.box);
            _panel.normal.background = MakeTexture(new Color(0.055f, 0.065f, 0.082f, 0.98f));
            _panel.border = new RectOffset(1, 1, 1, 1);

            _title = Style(20, new Color(0.95f, 0.96f, 0.99f), FontStyle.Bold);
            _group = Style(15, new Color(0.9f, 0.93f, 0.97f), FontStyle.Bold);
            _group.margin = new RectOffset(0, 0, F(6), F(2));
            _label = Style(13, new Color(0.87f, 0.9f, 0.94f), FontStyle.Normal);
            _help = Style(11, new Color(0.56f, 0.61f, 0.68f), FontStyle.Normal);
            _help.wordWrap = true;
            _muted = Style(11, new Color(0.56f, 0.61f, 0.68f), FontStyle.Normal);
            _muted.wordWrap = true;
            _warn = Style(11, new Color(0.92f, 0.72f, 0.45f), FontStyle.Normal);
            _badge = Style(11, new Color(0.52f, 0.82f, 0.78f), FontStyle.Bold);
            _toastText = Style(13, new Color(0.92f, 0.95f, 0.99f), FontStyle.Normal);
            _toastText.alignment = TextAnchor.MiddleCenter;

            _button = ButtonStyle(new Color(0.16f, 0.19f, 0.24f, 0.98f), new Color(0.24f, 0.29f, 0.36f, 0.98f),
                new Color(0.9f, 0.92f, 0.96f));
            _buttonOn = ButtonStyle(new Color(0.26f, 0.47f, 0.52f, 0.98f), new Color(0.31f, 0.55f, 0.6f, 0.98f),
                Color.white);
            _small = ButtonStyle(new Color(0.13f, 0.16f, 0.2f, 0.95f), new Color(0.22f, 0.27f, 0.33f, 0.95f),
                new Color(0.78f, 0.82f, 0.88f));
            _small.fontSize = F(10);
            _small.padding = new RectOffset(F(4), F(4), F(2), F(2));

            _field = new GUIStyle(GUI.skin.textField);
            if (_font != null) _field.font = _font;
            _field.fontSize = F(12);
            _field.normal.textColor = new Color(0.9f, 0.92f, 0.96f);
            _field.normal.background = MakeTexture(new Color(0.1f, 0.12f, 0.15f, 1f));
            _field.border = new RectOffset(1, 1, 1, 1);

            _slider = new GUIStyle(GUI.skin.horizontalSlider);
            _slider.margin = new RectOffset(0, F(8), F(6), 0);

            _thumb = new GUIStyle(GUI.skin.horizontalSliderThumb);
            _thumb.fixedWidth = S(14f);
            _thumb.fixedHeight = S(18f);

            _scrollbar = new GUIStyle(GUI.skin.verticalScrollbar);
            _scrollbar.fixedWidth = S(16f);

            _dot = MakeTexture(new Color(0.31f, 0.55f, 0.6f, 1f));
        }

        private GUIStyle ButtonStyle(Color normal, Color hover, Color text)
        {
            var style = new GUIStyle(GUI.skin.button);
            if (_font != null) style.font = _font;
            style.fontSize = F(12);
            style.normal.textColor = text;
            style.hover.textColor = Color.white;
            style.normal.background = MakeTexture(normal);
            style.hover.background = MakeTexture(hover);
            style.active.background = MakeTexture(new Color(0.31f, 0.55f, 0.6f, 0.98f));
            style.border = new RectOffset(1, 1, 1, 1);
            return style;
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
            for (int i = 0; i < _textures.Count; i++)
                if (_textures[i] != null) UnityEngine.Object.Destroy(_textures[i]);
            _textures.Clear();
            _textureCache.Clear();
        }
    }
}
