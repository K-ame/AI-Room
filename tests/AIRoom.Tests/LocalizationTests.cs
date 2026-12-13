using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AIRoom.Tests
{
    /// <summary>Executable parts of ADR-0010 / C-08: catalogs, fallbacks and hardcoded UI copy.</summary>
    public sealed class LocalizationTests
    {
        private static readonly string[] Languages = { "en", "zh-CN", "zh-TW", "ja", "ko" };

        private static readonly Regex NamedPlaceholder =
            new Regex(@"\{([A-Za-z_][A-Za-z0-9_]*)\}", RegexOptions.Compiled);

        private static readonly Regex CjkText = new Regex(
            @"[㐀-䶿一-鿿぀-ヿ가-힯]+", RegexOptions.Compiled);

        private static readonly Regex XamlLiteralAttribute = new Regex(
            @"(?<![\w.:])(Text|Content|Header|ToolTip|Title)\s*=\s*""([^""]*)""", RegexOptions.Compiled);

        // Content data, brand names, icon glyphs, units, shortcuts and decorative editor chrome.
        // Everything else in a UI file must come from the catalogs.
        private static readonly HashSet<string> AllowedLiterals = new HashSet<string>(StringComparer.Ordinal)
        {
            "AI Room", "AI Room Studio", "0", "0.1.0", "—", " ", "?", "+", "◈", "Ctrl K",
            "HIERARCHY", "GAME VIEW", "INSPECTOR", "— fps",
            "0.1 m", "0.25 m", "0.5 m", "30", "60", "90", "120", "144",
            // Graphics option scales are numbers and API names, identical in every language.
            "50%", "75%", "100%", "125%", "150%", "200%",
            "2×", "4×", "8×", "16×", "FXAA", "SMAA",
        };

        private static readonly HashSet<string> AllowedCjkLiterals = new HashSet<string>(StringComparer.Ordinal)
        {
            "小工作室", // seed project title: content data, never translated
        };

        [Spec("C-08", "UI string catalogs share one key set and placeholder set across en, zh-CN, zh-TW, ja and ko (ADR-0010)")]
        public void CatalogsAreConsistent()
        {
            var catalogs = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
            foreach (string language in Languages)
            {
                string relativePath = "src/AIRoom.Shell/Localization/" + language + "/Strings.json";
                var catalog = JsonSerializer.Deserialize<Dictionary<string, string>>(
                    Fx.ReadRepoFile("src", "AIRoom.Shell", "Localization", language, "Strings.json"));

                Assert.NotNull(catalog, relativePath + " did not parse as a flat JSON object");
                Assert.True(catalog.Count > 0, relativePath + " is empty");

                foreach (var entry in catalog)
                {
                    Assert.False(string.IsNullOrWhiteSpace(entry.Key), relativePath + " has a blank key");
                    Assert.False(string.IsNullOrWhiteSpace(entry.Value),
                        relativePath + " has a blank value for " + entry.Key);
                }
                catalogs[language] = catalog;
            }

            var reference = catalogs["en"];
            foreach (string language in Languages)
            {
                var catalog = catalogs[language];
                var missing = reference.Keys.Except(catalog.Keys, StringComparer.Ordinal)
                    .OrderBy(k => k, StringComparer.Ordinal).ToList();
                var extra = catalog.Keys.Except(reference.Keys, StringComparer.Ordinal)
                    .OrderBy(k => k, StringComparer.Ordinal).ToList();

                Assert.Equal(0, missing.Count,
                    language + " is missing keys: " + string.Join(", ", missing));
                Assert.Equal(0, extra.Count,
                    language + " has keys not present in en: " + string.Join(", ", extra));

                foreach (var entry in catalog)
                {
                    var expected = Placeholders(reference[entry.Key]);
                    var actual = Placeholders(entry.Value);
                    Assert.True(expected.SetEquals(actual),
                        language + " placeholder mismatch for " + entry.Key +
                        ": expected {" + string.Join(", ", expected.OrderBy(p => p, StringComparer.Ordinal)) +
                        "} but found {" + string.Join(", ", actual.OrderBy(p => p, StringComparer.Ordinal)) + "}");
                }
            }
        }

        [Spec("X-I18N-04", "Visible product branding uses the spaced AI Room name")]
        public void VisibleBrandUsesSpacedName()
        {
            string[] visibleBrandKeys =
            {
                "dialog.importTitle", "dialog.importFilter", "toast.returned", "editor.windowTitle",
                "editor.menu.aboutStudio", "editor.export.title", "editor.export.filter",
                "editor.dialog.aboutTitle", "editor.dialog.aboutBody", "player.error.noPackage",
                "player.wallpaper.tooltip",
            };

            foreach (string language in Languages)
            {
                var catalog = JsonSerializer.Deserialize<Dictionary<string, string>>(
                    Fx.ReadRepoFile("src", "AIRoom.Shell", "Localization", language, "Strings.json"));
                Assert.NotNull(catalog, "could not parse the shell catalog for " + language);

                foreach (string key in visibleBrandKeys)
                {
                    string value = catalog[key];
                    Assert.Contains(value, "AI Room", language + " " + key);
                    Assert.NotContains(value, "AIRoom", language + " " + key);
                    Assert.NotContains(value, "AI-Room", language + " " + key);
                }
            }
        }

        [Spec("X-I18N-02", "The Unity player ships generated copies of all five shell catalogs (ADR-0010)")]
        public void UnityCatalogsMirrorShellCatalogs()
        {
            foreach (string language in Languages)
            {
                string unityRelative = "unity/AIRoom.Unity/Assets/AIRoom.Unity.Runtime/Resources/AIRoomStrings/" +
                                       language + ".json";
                string unityPath = Path.Combine(Fx.RepoRoot, "unity", "AIRoom.Unity", "Assets",
                    "AIRoom.Unity.Runtime", "Resources", "AIRoomStrings", language + ".json");
                Assert.True(File.Exists(unityPath),
                    unityRelative + " is missing; run python -I tools/export-unity-strings.py");

                var shell = JsonSerializer.Deserialize<Dictionary<string, string>>(
                    Fx.ReadRepoFile("src", "AIRoom.Shell", "Localization", language, "Strings.json"));
                var unity = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(unityPath));
                Assert.NotNull(shell, "could not parse the shell catalog for " + language);
                Assert.NotNull(unity, "could not parse " + unityRelative);

                var missing = shell.Keys.Except(unity.Keys, StringComparer.Ordinal)
                    .OrderBy(k => k, StringComparer.Ordinal).ToList();
                var extra = unity.Keys.Except(shell.Keys, StringComparer.Ordinal)
                    .OrderBy(k => k, StringComparer.Ordinal).ToList();
                Assert.Equal(0, missing.Count,
                    unityRelative + " is stale, missing keys: " + string.Join(", ", missing));
                Assert.Equal(0, extra.Count,
                    unityRelative + " has keys not present in the shell catalog: " + string.Join(", ", extra));

                foreach (var entry in shell)
                    Assert.Equal(entry.Value, unity[entry.Key], unityRelative + " differs for " + entry.Key);
            }
        }

        [Spec("X-I18N-03", "Unity runtime code has no hardcoded CJK text; UI strings come from the catalogs")]
        public void UnityRuntimeCodeHasNoHardcodedCopy()
        {
            var offenders = new List<string>();
            string root = Path.Combine(Fx.RepoRoot, "unity", "AIRoom.Unity", "Assets", "AIRoom.Unity.Runtime");
            foreach (string file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(Fx.RepoRoot, file).Replace('\\', '/');
                string text = StripCSharpComments(File.ReadAllText(file));
                foreach (Match match in CjkText.Matches(text))
                    offenders.Add(relative + ":" + LineOf(text, match.Index) + ": " + match.Value);
            }

            Assert.Equal(0, offenders.Count,
                "Unity runtime code contains hardcoded text; use the Resources/AIRoomStrings catalogs:\n" +
                string.Join("\n", offenders.OrderBy(o => o, StringComparer.Ordinal)));
        }

        [Spec("C-08", "UI code carries no hardcoded text outside the catalogs (ADR-0010)")]
        public void UiCodeHasNoHardcodedCopy()
        {
            var offenders = new List<string>();
            foreach (string file in UiSourceFiles())
            {
                string text = File.ReadAllText(file);
                string relative = Path.GetRelativePath(Fx.RepoRoot, file).Replace('\\', '/');

                if (file.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase))
                {
                    text = StripXamlComments(text);
                    foreach (Match match in XamlLiteralAttribute.Matches(text))
                    {
                        string value = match.Groups[2].Value;
                        if (value.Length == 0) continue;
                        if (value[0] == '{' || value.StartsWith("&#x", StringComparison.OrdinalIgnoreCase)) continue;
                        if (AllowedLiterals.Contains(value)) continue;
                        offenders.Add(relative + ":" + LineOf(text, match.Index) +
                                      ": " + match.Groups[1].Value + "=\"" + value + "\"");
                    }
                }
                else
                {
                    text = StripCSharpComments(text);
                }

                foreach (Match match in CjkText.Matches(text))
                {
                    if (AllowedCjkLiterals.Contains(match.Value)) continue;
                    offenders.Add(relative + ":" + LineOf(text, match.Index) + ": " + match.Value);
                }
            }

            Assert.Equal(0, offenders.Count,
                "UI code contains hardcoded text; move it into Localization/*/Strings.json:\n" +
                string.Join("\n", offenders.OrderBy(o => o, StringComparer.Ordinal)));
        }

        private static IEnumerable<string> UiSourceFiles()
        {
            string root = Path.Combine(Fx.RepoRoot, "src", "AIRoom.Shell");
            foreach (string file in Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories))
            {
                if (!file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) &&
                    !file.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase))
                    continue;
                string relative = Path.GetRelativePath(root, file);
                string[] parts = relative.Split(Path.DirectorySeparatorChar, '/');
                if (parts.Any(p => string.Equals(p, "bin", StringComparison.OrdinalIgnoreCase) ||
                                   string.Equals(p, "obj", StringComparison.OrdinalIgnoreCase) ||
                                   string.Equals(p, "Localization", StringComparison.OrdinalIgnoreCase)))
                    continue;
                yield return file;
            }
        }

        private static int LineOf(string text, int index)
        {
            int line = 1;
            for (int i = 0; i < index && i < text.Length; i++)
                if (text[i] == '\n') line++;
            return line;
        }

        private static string StripXamlComments(string text)
        {
            return Regex.Replace(text, "<!--.*?-->",
                m => new string('\n', m.Value.Count(c => c == '\n')),
                RegexOptions.Singleline);
        }

        /// <summary>Removes comments but keeps string literals and line breaks, so line numbers stay valid.</summary>
        private static string StripCSharpComments(string text)
        {
            var output = new StringBuilder(text.Length);
            int i = 0;
            while (i < text.Length)
            {
                char c = text[i];

                if (c == '/' && i + 1 < text.Length && text[i + 1] == '/')
                {
                    while (i < text.Length && text[i] != '\n') i++;
                    continue;
                }
                if (c == '/' && i + 1 < text.Length && text[i + 1] == '*')
                {
                    i += 2;
                    while (i < text.Length && !(text[i] == '*' && i + 1 < text.Length && text[i + 1] == '/'))
                    {
                        if (text[i] == '\n') output.Append('\n');
                        i++;
                    }
                    i = Math.Min(text.Length, i + 2);
                    continue;
                }
                if (c == '@' && i + 1 < text.Length && text[i + 1] == '"')
                {
                    output.Append("@\"");
                    i = CopyVerbatim(output, text, i + 2);
                    continue;
                }
                if (c == '@' && i + 2 < text.Length && text[i + 1] == '$' && text[i + 2] == '"')
                {
                    output.Append("@$\"");
                    i = CopyVerbatim(output, text, i + 3);
                    continue;
                }
                if (c == '$' && i + 2 < text.Length && text[i + 1] == '@' && text[i + 2] == '"')
                {
                    output.Append("$@\"");
                    i = CopyVerbatim(output, text, i + 3);
                    continue;
                }
                if (c == '"' || (c == '$' && i + 1 < text.Length && text[i + 1] == '"'))
                {
                    output.Append(c);
                    i++;
                    if (text[i] == '"') { output.Append('"'); i++; }
                    i = CopyRegular(output, text, i);
                    continue;
                }
                if (c == '\'')
                {
                    output.Append(c);
                    i++;
                    i = CopyRegular(output, text, i, '\'');
                    continue;
                }

                output.Append(c);
                i++;
            }
            return output.ToString();
        }

        private static int CopyVerbatim(StringBuilder output, string text, int i)
        {
            while (i < text.Length)
            {
                char c = text[i];
                output.Append(c);
                i++;
                if (c != '"') continue;
                if (i < text.Length && text[i] == '"') { output.Append('"'); i++; continue; }
                return i;
            }
            return i;
        }

        private static int CopyRegular(StringBuilder output, string text, int i, char quote = '"')
        {
            while (i < text.Length)
            {
                char c = text[i];
                output.Append(c);
                i++;
                if (c == '\\' && i < text.Length)
                {
                    output.Append(text[i]);
                    i++;
                    continue;
                }
                if (c == quote) return i;
            }
            return i;
        }

        private static HashSet<string> Placeholders(string value)
        {
            var result = new HashSet<string>(StringComparer.Ordinal);
            foreach (Match match in NamedPlaceholder.Matches(value))
                result.Add(match.Groups[1].Value);
            return result;
        }
    }
}
