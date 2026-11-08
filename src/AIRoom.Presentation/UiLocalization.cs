using System;
using System.Collections.Generic;
using System.Globalization;

namespace AIRoom.Presentation
{
    /// <summary>
    /// Catalog lookup and language resolution shared by the Unity player and the editor viewport
    /// (ADR-0010). The desktop shell has its own copy over embedded resources because it targets
    /// net10.0; the rules are intentionally identical: exact match, then zh-* to zh-CN, then en.
    /// Missing keys return the key itself so a released build shows something readable.
    /// </summary>
    public sealed class UiLocalization
    {
        /// <summary>Languages with a maintained catalog, in switcher order.</summary>
        public static readonly string[] SupportedLanguages = { "en", "zh-CN", "zh-TW", "ja", "ko" };

        private readonly Dictionary<string, Dictionary<string, string>> _catalogs =
            new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _reportedMissing = new HashSet<string>(StringComparer.Ordinal);
        private readonly Action<string> _missing;
        private readonly string _language;

        public UiLocalization(IDictionary<string, Dictionary<string, string>> catalogs, string language,
            Action<string> missing = null)
        {
            if (catalogs != null)
            {
                foreach (var pair in catalogs)
                {
                    if (string.IsNullOrEmpty(pair.Key) || pair.Value == null) continue;
                    _catalogs[pair.Key] = new Dictionary<string, string>(pair.Value, StringComparer.Ordinal);
                }
            }
            _language = Resolve(language, null);
            _missing = missing;
        }

        public string Language
        {
            get { return _language; }
        }

        /// <summary>
        /// Resolves a stored selection, or the system language when the selection is empty.
        /// Traditional Chinese variants map to zh-TW, other zh-* to zh-CN, unsupported to en.
        /// </summary>
        public static string Resolve(string selected, string systemLanguage)
        {
            if (!string.IsNullOrEmpty(selected))
            {
                if (IsTraditionalChinese(selected)) return "zh-TW";
                if (selected.StartsWith("zh-Hans", StringComparison.OrdinalIgnoreCase)) return "zh-CN";
                foreach (string supported in SupportedLanguages)
                {
                    if (string.Equals(selected, supported, StringComparison.OrdinalIgnoreCase)) return supported;
                }
                return "en";
            }

            if (string.IsNullOrEmpty(systemLanguage)) return "en";
            if (IsTraditionalChinese(systemLanguage)) return "zh-TW";
            if (systemLanguage.StartsWith("zh", StringComparison.OrdinalIgnoreCase)) return "zh-CN";
            if (systemLanguage.StartsWith("ja", StringComparison.OrdinalIgnoreCase)) return "ja";
            if (systemLanguage.StartsWith("ko", StringComparison.OrdinalIgnoreCase)) return "ko";
            return "en";
        }

        public string Get(string key)
        {
            if (string.IsNullOrEmpty(key)) return string.Empty;

            Dictionary<string, string> catalog;
            if (_catalogs.TryGetValue(_language, out catalog) && catalog.TryGetValue(key, out string value))
                return value;

            if (_language.StartsWith("zh", StringComparison.OrdinalIgnoreCase) &&
                _catalogs.TryGetValue("zh-CN", out Dictionary<string, string> chinese) &&
                chinese.TryGetValue(key, out string zh))
                return zh;

            if (_catalogs.TryGetValue("en", out Dictionary<string, string> english) &&
                english.TryGetValue(key, out string en))
                return en;

            // ADR-0010: report each missing key once; the UI keeps showing the key itself.
            if (_missing != null && _reportedMissing.Add(key)) _missing(key);
            return key;
        }

        /// <summary>Replaces named placeholders such as {count}; unknown placeholders stay visible.</summary>
        public string Format(string key, params (string Name, object Value)[] values)
        {
            string text = Get(key);
            if (values == null) return text;
            foreach (var pair in values)
                text = text.Replace("{" + pair.Name + "}", Convert.ToString(pair.Value, CultureInfo.InvariantCulture));
            return text;
        }

        /// <summary>Uses the "key.one" variant when count is 1; Japanese, Korean and Chinese keep one form.</summary>
        public string FormatCount(string key, int count, params (string Name, object Value)[] values)
        {
            return Format(count == 1 ? key + ".one" : key, values);
        }

        private static bool IsTraditionalChinese(string code)
        {
            return string.Equals(code, "zh-TW", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(code, "zh-HK", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(code, "zh-MO", StringComparison.OrdinalIgnoreCase) ||
                   code.StartsWith("zh-Hant", StringComparison.OrdinalIgnoreCase);
        }
    }
}
