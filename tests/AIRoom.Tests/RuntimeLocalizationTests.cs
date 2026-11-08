using System;
using System.Collections.Generic;
using AIRoom.Presentation;

namespace AIRoom.Tests
{
    /// <summary>
    /// X-I18N-01: the resolver shared by the Unity player and the editor viewport. Catalog
    /// consistency is covered by C-08, the generated player copies by X-I18N-02.
    /// </summary>
    public sealed class RuntimeLocalizationTests
    {
        private static Dictionary<string, Dictionary<string, string>> SampleCatalogs()
        {
            return new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase)
            {
                ["en"] = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["greet"] = "Hello {name}",
                    ["count"] = "items",
                    ["count.one"] = "item",
                    ["en.only"] = "English only",
                },
                ["zh-CN"] = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["greet"] = "你好 {name}",
                    ["zh.only"] = "仅中文",
                },
            };
        }

        [Spec("X-I18N-01", "UiLocalization resolves languages and falls back like the shell (ADR-0010)")]
        public void ResolverFollowsShellRules()
        {
            // No selection: follow the system UI language, accepting culture variants.
            Assert.Equal("zh-CN", UiLocalization.Resolve(null, "zh-Hans-CN"));
            Assert.Equal("zh-CN", UiLocalization.Resolve(null, "zh-CN"));
            Assert.Equal("zh-TW", UiLocalization.Resolve(null, "zh-Hant-TW"));
            Assert.Equal("zh-TW", UiLocalization.Resolve(null, "zh-HK"));
            Assert.Equal("ja", UiLocalization.Resolve(null, "ja-JP"));
            Assert.Equal("ko", UiLocalization.Resolve(null, "ko-KR"));
            Assert.Equal("en", UiLocalization.Resolve(null, "fr-FR"));
            Assert.Equal("en", UiLocalization.Resolve(null, null));

            // An explicit selection must be a supported code (the shell does not accept "ja-JP").
            Assert.Equal("ja", UiLocalization.Resolve("ja", "zh-CN"));
            Assert.Equal("zh-TW", UiLocalization.Resolve("zh-Hant", null));
            Assert.Equal("zh-CN", UiLocalization.Resolve("zh-Hans", null));
            Assert.Equal("en", UiLocalization.Resolve("ja-JP", null));
            Assert.Equal("en", UiLocalization.Resolve("de", null));
        }

        [Spec("X-I18N-01", "UiLocalization falls back zh-TW -> zh-CN -> en, formats placeholders and reports missing keys")]
        public void LookupFallsBackAndFormats()
        {
            var missing = new List<string>();
            var zhTw = new UiLocalization(SampleCatalogs(), "zh-TW", key => missing.Add(key));

            Assert.Equal("zh-TW", zhTw.Language);
            // A Traditional catalog is not present in this sample, so every lookup starts at zh-CN.
            Assert.Equal("你好 AIRoom", zhTw.Format("greet", ("name", "AIRoom")));
            Assert.Equal("仅中文", zhTw.Get("zh.only"));
            Assert.Equal("English only", zhTw.Get("en.only"));

            // An unknown key stays visible and is reported once per key, not on every lookup.
            Assert.Equal("missing.key", zhTw.Get("missing.key"));
            Assert.Equal(1, missing.Count, "missing-key callback count");
            Assert.Equal("missing.key", missing[0]);
            Assert.Equal("missing.key", zhTw.Get("missing.key"));
            Assert.Equal(1, missing.Count, "missing-key callback must not repeat");
            Assert.Equal("another.key", zhTw.Get("another.key"));
            Assert.Equal(2, missing.Count, "distinct missing keys are reported separately");

            var en = new UiLocalization(SampleCatalogs(), "en");
            Assert.Equal("item", en.FormatCount("count", 1));
            Assert.Equal("items", en.FormatCount("count", 2));
            Assert.Equal("items", en.FormatCount("count", 0));

            // Unknown placeholders are left intact instead of throwing.
            Assert.Equal("你好 {other}", zhTw.Format("greet", ("name", "{other}")));
        }
    }
}
