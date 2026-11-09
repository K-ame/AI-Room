using System;
using System.Collections.Generic;
using AIRoom.Presentation;
using UnityEngine;

namespace AIRoom.Unity
{
    /// <summary>
    /// UI strings for the player and the editor viewport, loaded from Resources/AIRoomStrings
    /// (copies of the shell catalogs, see tools/export-unity-strings.py and ADR-0010).
    /// Room content, package diagnostics and logs stay in the author's language / English.
    /// </summary>
    public static class PlayerText
    {
        private const string ResourceRoot = "AIRoomStrings";

        private static Dictionary<string, Dictionary<string, string>> _catalogs;
        private static UiLocalization _localization;

        public static string Language
        {
            get { return _localization == null ? "en" : _localization.Language; }
        }

        /// <summary>
        /// Loads all five catalogs once per process. An empty requested code follows the OS UI
        /// language; unsupported codes fall back to English, matching the desktop shell.
        /// </summary>
        public static void Initialize(string requested)
        {
            if (_catalogs != null) return;

            _catalogs = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
            var codec = new UnityJsonCodec();
            foreach (string language in UiLocalization.SupportedLanguages)
            {
                TextAsset asset = Resources.Load<TextAsset>(ResourceRoot + "/" + language);
                if (asset == null)
                {
                    Debug.LogWarning("[AIRoom] strings: missing catalog " + language);
                    continue;
                }
                try
                {
                    Dictionary<string, string> catalog = codec.Deserialize<Dictionary<string, string>>(asset.text);
                    if (catalog != null) _catalogs[language] = catalog;
                }
                catch (Exception ex)
                {
                    Debug.LogWarning("[AIRoom] strings: cannot read " + language + ": " + ex.Message);
                }
            }

            SetLanguage(requested);
        }

        /// <summary>
        /// Switches the UI language without restarting. The player's pause layer calls this from the
        /// settings page; null follows the OS language (settings.md section 4).
        /// </summary>
        public static void SetLanguage(string requested)
        {
            if (_catalogs == null) return;
            _localization = new UiLocalization(_catalogs,
                UiLocalization.Resolve(requested, SystemLanguageCode()),
                key => Debug.Log("[AIRoom] strings: missing key " + key));
            Debug.Log("[AIRoom] strings: language=" + _localization.Language +
                      (string.IsNullOrEmpty(requested) ? " (system)" : " (requested)"));
        }

        public static string T(string key)
        {
            return _localization == null ? key : _localization.Get(key);
        }

        public static string F(string key, params (string Name, object Value)[] values)
        {
            return _localization == null ? key : _localization.Format(key, values);
        }

        public static string N(string key, int count, params (string Name, object Value)[] values)
        {
            return _localization == null ? key : _localization.FormatCount(key, count, values);
        }

        private static string SystemLanguageCode()
        {
            switch (Application.systemLanguage.ToString())
            {
                case "ChineseSimplified": return "zh-CN";
                case "ChineseTraditional":
                case "ChineseTraditionalHongKong":
                case "ChineseTraditionalTaiwan": return "zh-TW";
                case "Japanese": return "ja";
                case "Korean": return "ko";
                default: return "en";
            }
        }
    }
}
