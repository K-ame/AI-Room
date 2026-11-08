using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using AIRoom.Shell.Data;

namespace AIRoom.Shell.Localization
{
    /// <summary>
    /// Resolves application UI strings from embedded per-language JSON files (ADR-0010).
    /// Author-provided room text never goes through this catalog.
    /// </summary>
    public sealed class LocalizationManager : INotifyPropertyChanged
    {
        /// <summary>Languages with a maintained catalog, in switcher order.</summary>
        public static readonly string[] SupportedLanguages = { "en", "zh-CN", "zh-TW", "ja", "ko" };

        // Declared after SupportedLanguages: static field initializers run in source order.
        public static LocalizationManager Instance { get; } = new LocalizationManager();

        private readonly Dictionary<string, Dictionary<string, string>> _catalogs =
            new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);

        private string _language = "en";

        private LocalizationManager()
        {
            foreach (string code in SupportedLanguages)
                _catalogs[code] = LoadEmbedded(code);
        }

        public string Language
        {
            get { return _language; }
        }

        public event PropertyChangedEventHandler PropertyChanged;

        /// <summary>Indexer used by XAML bindings: {Binding [nav.home], Source={x:Static ...}}.</summary>
        public string this[string key]
        {
            get { return Get(key); }
        }

        /// <summary>Replaces named placeholders such as {count} in a catalog string.</summary>
        public string Format(string key, params (string Name, object Value)[] values)
        {
            string text = Get(key);
            foreach (var pair in values)
                text = text.Replace("{" + pair.Name + "}", Convert.ToString(pair.Value, CultureInfo.InvariantCulture));
            return text;
        }

        /// <summary>
        /// Uses the "<paramref name="key"/>.one" variant when count is exactly 1; English needs it,
        /// Chinese and Japanese keep the same wording in both keys.
        /// </summary>
        public string FormatCount(string key, int count, params (string Name, object Value)[] values)
        {
            return Format(count == 1 ? key + ".one" : key, values);
        }

        public string Get(string key)
        {
            if (string.IsNullOrEmpty(key)) return string.Empty;
            if (_catalogs.TryGetValue(_language, out Dictionary<string, string> current) &&
                current.TryGetValue(key, out string value))
                return value;
            if (_language.StartsWith("zh", StringComparison.OrdinalIgnoreCase) &&
                _catalogs.TryGetValue("zh-CN", out Dictionary<string, string> chinese) &&
                chinese.TryGetValue(key, out string zh))
                return zh;
            if (_catalogs.TryGetValue("en", out Dictionary<string, string> english) &&
                english.TryGetValue(key, out string en))
                return en;
            ShellLog.Info("missing UI string: " + key);
            return key;
        }

        public void SetLanguage(string code)
        {
            string resolved = ResolveLanguage(code);
            if (string.Equals(resolved, _language, StringComparison.Ordinal)) return;
            _language = resolved;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Language)));
        }

        /// <summary>
        /// Null or empty means "follow the system UI language". zh-Hant variants resolve to the converted
        /// Traditional catalog; unsupported languages fall back to English.
        /// </summary>
        public static string ResolveLanguage(string selected)
        {
            if (!string.IsNullOrEmpty(selected))
            {
                if (IsTraditionalChinese(selected)) return "zh-TW";
                if (selected.StartsWith("zh-Hans", StringComparison.OrdinalIgnoreCase)) return "zh-CN";
                return SupportedLanguages.Contains(selected, StringComparer.OrdinalIgnoreCase) ? selected : "en";
            }

            string ui = CultureInfo.CurrentUICulture.Name;
            if (IsTraditionalChinese(ui)) return "zh-TW";
            if (ui.StartsWith("zh", StringComparison.OrdinalIgnoreCase)) return "zh-CN";
            if (ui.StartsWith("ja", StringComparison.OrdinalIgnoreCase)) return "ja";
            if (ui.StartsWith("ko", StringComparison.OrdinalIgnoreCase)) return "ko";
            return "en";
        }

        private static bool IsTraditionalChinese(string culture)
        {
            return string.Equals(culture, "zh-TW", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(culture, "zh-HK", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(culture, "zh-MO", StringComparison.OrdinalIgnoreCase) ||
                   culture.StartsWith("zh-Hant", StringComparison.OrdinalIgnoreCase);
        }

        private static Dictionary<string, string> LoadEmbedded(string language)
        {
            Assembly assembly = typeof(LocalizationManager).Assembly;
            // MSBuild normalizes dashes in manifest names: zh-CN becomes zh_CN.
            string suffix = "." + language.Replace('-', '_') + ".Strings.json";
            string resource = assembly.GetManifestResourceNames()
                .FirstOrDefault(name => name.EndsWith(suffix, StringComparison.Ordinal));
            if (resource == null)
            {
                ShellLog.Info("missing UI string catalog: " + language);
                return new Dictionary<string, string>(StringComparer.Ordinal);
            }

            using (Stream stream = assembly.GetManifestResourceStream(resource))
            using (var reader = new StreamReader(stream))
            {
                Dictionary<string, string> map =
                    JsonSerializer.Deserialize<Dictionary<string, string>>(reader.ReadToEnd());
                return map == null
                    ? new Dictionary<string, string>(StringComparer.Ordinal)
                    : new Dictionary<string, string>(map, StringComparer.Ordinal);
            }
        }
    }
}
