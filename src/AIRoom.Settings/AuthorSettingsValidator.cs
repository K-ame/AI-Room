using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AIRoom.Settings
{
    public sealed class AuthorSettingsValidation
    {
        public AuthorSettingsDocument Document { get; set; } = new AuthorSettingsDocument();
        public List<SettingsIssue> Issues { get; set; } = new List<SettingsIssue>();

        public bool HasErrors { get { return SettingsIssueList.HasErrors(Issues); } }
        public bool HasWarnings { get { return SettingsIssueList.HasWarnings(Issues); } }
        public List<SettingsIssue> Errors { get { return SettingsIssueList.Visible(Issues, false); } }
        public List<SettingsIssue> Warnings { get { return SettingsIssueList.Visible(Issues, true); } }
    }

    /// <summary>
    /// Validates settings.airoom.json against spec/settings.md sections 7.2-7.5. Structural, type, default,
    /// range, requirement and binding errors block export/install; an unknown binding is only a warning and
    /// hides that item. Items with any error are omitted from the document so a permissive runtime can use
    /// the rest.
    /// </summary>
    public static class AuthorSettingsValidator
    {
        public const string FileName = "settings.airoom.json";

        private static readonly Regex IdPattern = new Regex("^[a-z][a-z0-9_-]{0,63}$", RegexOptions.CultureInvariant);
        private static readonly Regex ChoiceIdPattern = new Regex("^[a-z0-9_-]{1,64}$", RegexOptions.CultureInvariant);

        private static readonly string[] FeatureFields =
            { "id", "label", "description", "default", "binding", "requires", "group", "order" };

        private static readonly string[] SettingFields =
        {
            "id", "label", "description", "type", "default", "binding", "requires", "group", "order",
            "choices", "min", "max", "step", "unit"
        };

        public static AuthorSettingsValidation ReadFile(string path)
        {
            return ReadFile(path, true);
        }

        /// <summary>
        /// Reads and validates one file. <paramref name="strict"/> matches authoring/export/install rules
        /// (unknown fields are errors); runtime readers pass false so a newer file still plays
        /// (settings.md section 7.5).
        /// </summary>
        public static AuthorSettingsValidation ReadFile(string path, bool strict)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                return new AuthorSettingsValidation();
            string text;
            try { text = File.ReadAllText(path); }
            catch (Exception ex)
            {
                var unreadable = new AuthorSettingsValidation();
                unreadable.Issues.Add(Error(SettingsIssueCodes.Invalid, string.Empty,
                    "settings.airoom.json could not be read: " + ex.Message));
                SortIssues(unreadable);
                return unreadable;
            }
            return Validate(text, strict);
        }

        public static AuthorSettingsValidation Validate(string json)
        {
            return Validate(json, true);
        }

        public static AuthorSettingsValidation Validate(string json, bool strict)
        {
            var result = new AuthorSettingsValidation();
            if (string.IsNullOrWhiteSpace(json))
            {
                result.Issues.Add(Error(SettingsIssueCodes.Invalid, string.Empty, "the settings file is empty."));
                return result;
            }

            JsonNode node;
            try { node = SettingsJson.Parse(json); }
            catch (Exception ex)
            {
                result.Issues.Add(Error(SettingsIssueCodes.Invalid, string.Empty,
                    "settings.airoom.json is not valid JSON: " + ex.Message));
                return result;
            }

            var root = node as JsonObject;
            if (root == null)
            {
                result.Issues.Add(Error(SettingsIssueCodes.Invalid, string.Empty,
                    "the settings root must be an object."));
                return result;
            }

            string schema = SettingsJson.StringOrNull(root["schema"]);
            if (!string.Equals(schema, AuthorSettingsDocument.SchemaId, StringComparison.Ordinal))
                result.Issues.Add(Error(SettingsIssueCodes.Invalid, "schema",
                    "schema must be " + AuthorSettingsDocument.SchemaId + "."));

            if (strict) RejectUnknown(root, new[] { "schema", "features", "settings" }, string.Empty, result.Issues);

            var featureNodes = ReadArray(root, "features", result.Issues);
            var settingNodes = ReadArray(root, "settings", result.Issues);
            if (featureNodes.Count > 64)
                result.Issues.Add(Error(SettingsIssueCodes.TooMany, "features",
                    "at most 64 features are allowed."));
            if (settingNodes.Count > 128)
                result.Issues.Add(Error(SettingsIssueCodes.TooMany, "settings",
                    "at most 128 settings are allowed."));

            var declaredIds = new HashSet<string>(StringComparer.Ordinal);
            var duplicateIds = new HashSet<string>(StringComparer.Ordinal);
            var featureIds = new HashSet<string>(StringComparer.Ordinal);
            CollectIds(featureNodes, "features", declaredIds, duplicateIds, featureIds, result.Issues);
            CollectIds(settingNodes, "settings", declaredIds, duplicateIds, null, result.Issues);

            var usedBindings = new HashSet<string>(StringComparer.Ordinal);
            var features = new List<AuthorFeature>();
            for (int i = 0; i < featureNodes.Count; i++)
            {
                var feature = ReadFeature(featureNodes[i], i, duplicateIds, featureIds, usedBindings, strict, result.Issues);
                if (feature != null && i < 64) features.Add(feature);
            }

            var settings = new List<AuthorSetting>();
            for (int i = 0; i < settingNodes.Count; i++)
            {
                var setting = ReadSetting(settingNodes[i], i, duplicateIds, featureIds, usedBindings, strict, result.Issues);
                if (setting != null && i < 128) settings.Add(setting);
            }

            DetectCycles(features, result.Issues);

            result.Document.Features = features;
            result.Document.Settings = settings;
            foreach (var issue in result.Issues)
                if (issue.IsWarning) result.Document.Warnings.Add(issue.Message);
            SortIssues(result);
            return result;
        }

        private static AuthorFeature ReadFeature(JsonObject item, int index, HashSet<string> duplicateIds,
            HashSet<string> featureIds, HashSet<string> usedBindings, bool strict, List<SettingsIssue> issues)
        {
            string path = "features[" + index + "]";
            if (item == null)
            {
                issues.Add(Error(SettingsIssueCodes.Invalid, path, "a feature must be an object."));
                return null;
            }

            bool hide = false;
            string id = ReadId(item, duplicateIds, ref hide);
            string label = ReadLabel(item, path, issues, ref hide);
            ReadText(item, "description", 200, path, issues, ref hide);
            string group = ReadGroup(item, path, "功能", issues, ref hide);
            int order = ReadOrder(item, path, issues, ref hide);
            if (strict) RejectUnknown(item, FeatureFields, path, issues, ref hide);

            if (!SettingsJson.TryGetBool(item["default"], out bool defaultValue))
            {
                issues.Add(Error(SettingsIssueCodes.DefaultInvalid, path + ".default",
                    "a feature default must be a boolean."));
                hide = true;
            }

            string binding = ReadBinding(item, path, issues, ref hide);
            if (binding == null)
            {
                // settings.md section 7.2 / the schema mark binding as required: a feature with no
                // runtime behavior cannot be honored, so it is a structural error rather than a warning.
                issues.Add(Error(SettingsIssueCodes.Invalid, path + ".binding",
                    "a feature requires a binding."));
                hide = true;
            }
            else
            {
                var definition = BindingCatalog.Find(binding);
                if (definition == null)
                {
                    AddWarning(issues, SettingsIssueCodes.BindingUnknown, path + ".binding",
                        "unknown binding '" + binding + "'; the feature is hidden.");
                    hide = true;
                }
                else if (!definition.IsToggle)
                {
                    issues.Add(Error(SettingsIssueCodes.BindingTypeMismatch, path + ".binding",
                        "binding '" + binding + "' is not a toggle."));
                    hide = true;
                }
                else if (!usedBindings.Add(binding))
                {
                    issues.Add(Error(SettingsIssueCodes.BindingDuplicate, path + ".binding",
                        "binding '" + binding + "' is declared more than once."));
                    hide = true;
                }
            }

            var requires = ReadRequires(item, path, issues, ref hide);
            foreach (string required in requires)
            {
                if (!featureIds.Contains(required))
                {
                    issues.Add(Error(SettingsIssueCodes.RequirementUnknown, path + ".requires",
                        "requires unknown feature '" + required + "'."));
                    hide = true;
                }
            }

            if (hide) return null;
            return new AuthorFeature
            {
                Id = id,
                Label = label,
                Description = SettingsJson.StringOrNull(item["description"]),
                Default = defaultValue,
                Binding = binding,
                Requires = requires,
                Group = group,
                Order = order
            };
        }

        private static AuthorSetting ReadSetting(JsonObject item, int index, HashSet<string> duplicateIds,
            HashSet<string> featureIds, HashSet<string> usedBindings, bool strict, List<SettingsIssue> issues)
        {
            string path = "settings[" + index + "]";
            if (item == null)
            {
                issues.Add(Error(SettingsIssueCodes.Invalid, path, "a setting must be an object."));
                return null;
            }

            bool hide = false;
            string id = ReadId(item, duplicateIds, ref hide);
            string label = ReadLabel(item, path, issues, ref hide);
            ReadText(item, "description", 200, path, issues, ref hide);
            string group = ReadGroup(item, path, "设置", issues, ref hide);
            int order = ReadOrder(item, path, issues, ref hide);
            if (strict) RejectUnknown(item, SettingFields, path, issues, ref hide);

            string type = SettingsJson.StringOrNull(item["type"]);
            if (type != BindingTypes.Toggle && type != BindingTypes.Choice && type != BindingTypes.Number)
            {
                issues.Add(Error(SettingsIssueCodes.TypeInvalid, path + ".type",
                    "type must be toggle, choice or number."));
                return null;
            }

            string binding = ReadBinding(item, path, issues, ref hide);
            BindingDefinition definition = null;
            if (binding == null)
            {
                issues.Add(Error(SettingsIssueCodes.Invalid, path + ".binding",
                    "a setting requires a binding."));
                hide = true;
            }
            else
            {
                definition = BindingCatalog.Find(binding);
                if (definition == null)
                {
                    AddWarning(issues, SettingsIssueCodes.BindingUnknown, path + ".binding",
                        "unknown binding '" + binding + "'; the setting is hidden.");
                    hide = true;
                }
                else if (!string.Equals(definition.Type, type, StringComparison.Ordinal))
                {
                    issues.Add(Error(SettingsIssueCodes.BindingTypeMismatch, path + ".binding",
                        "binding '" + binding + "' expects " + definition.Type + ", not " + type + "."));
                    hide = true;
                }
                else if (!usedBindings.Add(binding))
                {
                    issues.Add(Error(SettingsIssueCodes.BindingDuplicate, path + ".binding",
                        "binding '" + binding + "' is declared more than once."));
                    hide = true;
                }
            }

            var requires = ReadRequires(item, path, issues, ref hide);
            foreach (string required in requires)
            {
                if (!featureIds.Contains(required))
                {
                    issues.Add(Error(SettingsIssueCodes.RequirementUnknown, path + ".requires",
                        "requires unknown feature '" + required + "'."));
                    hide = true;
                }
            }

            var setting = new AuthorSetting
            {
                Id = id,
                Label = label,
                Description = SettingsJson.StringOrNull(item["description"]),
                Type = type,
                Binding = binding,
                Requires = requires,
                Group = group,
                Order = order
            };

            switch (type)
            {
                case BindingTypes.Toggle:
                    if (HasAny(item, "choices", "min", "max", "step", "unit"))
                    {
                        issues.Add(Error(SettingsIssueCodes.TypeInvalid, path,
                            "a toggle does not accept choices, min, max, step or unit."));
                        hide = true;
                    }
                    if (!SettingsJson.TryGetBool(item["default"], out bool toggleDefault))
                    {
                        issues.Add(Error(SettingsIssueCodes.DefaultInvalid, path + ".default",
                            "a toggle default must be a boolean."));
                        hide = true;
                    }
                    else
                    {
                        setting.Default = JsonValue.Create(toggleDefault);
                    }
                    break;

                case BindingTypes.Choice:
                    if (HasAny(item, "min", "max", "step", "unit"))
                    {
                        issues.Add(Error(SettingsIssueCodes.TypeInvalid, path,
                            "a choice does not accept min, max, step or unit."));
                        hide = true;
                    }
                    ReadChoices(item, path, definition, setting, strict, issues, ref hide);
                    break;

                case BindingTypes.Number:
                    if (item["choices"] != null)
                    {
                        issues.Add(Error(SettingsIssueCodes.TypeInvalid, path + ".choices",
                            "a number does not accept choices."));
                        hide = true;
                    }
                    ReadNumber(item, path, definition, setting, issues, ref hide);
                    break;
            }

            if (hide) return null;
            return setting;
        }

        private static void ReadChoices(JsonObject item, string path, BindingDefinition definition,
            AuthorSetting setting, bool strict, List<SettingsIssue> issues, ref bool hide)
        {
            var choicesNode = item["choices"] as JsonArray;
            if (choicesNode == null)
            {
                issues.Add(Error(SettingsIssueCodes.TypeInvalid, path + ".choices",
                    "a choice setting requires a choices array."));
                hide = true;
                return;
            }
            if (choicesNode.Count < 2 || choicesNode.Count > 16)
            {
                issues.Add(Error(SettingsIssueCodes.ChoiceInvalid, path + ".choices",
                    "choices must contain 2 to 16 entries."));
                hide = true;
            }

            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var node in choicesNode)
            {
                var choice = node as JsonObject;
                if (choice == null)
                {
                    issues.Add(Error(SettingsIssueCodes.ChoiceInvalid, path + ".choices",
                        "each choice must be an object."));
                    hide = true;
                    continue;
                }
                if (strict) RejectUnknown(choice, new[] { "id", "label" }, path + ".choices", issues, ref hide);

                string id = SettingsJson.StringOrNull(choice["id"]);
                if (id == null || !ChoiceIdPattern.IsMatch(id) || !ids.Add(id))
                {
                    issues.Add(Error(SettingsIssueCodes.ChoiceInvalid, path + ".choices",
                        "choice ids must match a-z0-9_- and be unique."));
                    hide = true;
                }
                else if (definition != null && definition.Choices != null && !Contains(definition.Choices, id))
                {
                    issues.Add(Error(SettingsIssueCodes.ChoiceInvalid, path + ".choices",
                        "choice id '" + id + "' is not supported by binding '" + definition.Id + "'."));
                    hide = true;
                }

                string label = SettingsJson.StringOrNull(choice["label"]);
                if (label == null || label.Length < 1 || label.Length > 40)
                {
                    issues.Add(Error(SettingsIssueCodes.LabelInvalid, path + ".choices",
                        "choice labels must be 1 to 40 characters."));
                    hide = true;
                }
                if (id != null && label != null)
                    setting.Choices.Add(new AuthorChoice { Id = id, Label = label });
            }

            string defaultValue = SettingsJson.StringOrNull(item["default"]);
            if (defaultValue == null || !ids.Contains(defaultValue))
            {
                issues.Add(Error(SettingsIssueCodes.DefaultInvalid, path + ".default",
                    "the default must be one of the declared choices."));
                hide = true;
            }
            else
            {
                setting.Default = JsonValue.Create(defaultValue);
            }
        }

        private static void ReadNumber(JsonObject item, string path, BindingDefinition definition,
            AuthorSetting setting, List<SettingsIssue> issues, ref bool hide)
        {
            if (!TryGetFinite(item["min"], out double min) || !TryGetFinite(item["max"], out double max)
                || !TryGetFinite(item["step"], out double step))
            {
                issues.Add(Error(SettingsIssueCodes.TypeInvalid, path,
                    "a number setting requires finite min, max and step."));
                hide = true;
                return;
            }
            if (min >= max || step <= 0)
            {
                issues.Add(Error(SettingsIssueCodes.RangeInvalid, path,
                    "min must be less than max and step must be positive."));
                hide = true;
            }

            if (definition != null
                && ((definition.Min.HasValue && min < definition.Min.Value)
                    || (definition.Max.HasValue && max > definition.Max.Value)))
            {
                issues.Add(Error(SettingsIssueCodes.RangeInvalid, path,
                    "the range must stay inside the binding range for '" + definition.Id + "'."));
                hide = true;
            }

            if (!TryGetFinite(item["default"], out double defaultValue) || defaultValue < min || defaultValue > max)
            {
                issues.Add(Error(SettingsIssueCodes.DefaultInvalid, path + ".default",
                    "the number default must be inside min..max."));
                hide = true;
            }
            else
            {
                setting.Default = JsonValue.Create(defaultValue);
            }

            if (item["unit"] != null)
            {
                string unit = SettingsJson.StringOrNull(item["unit"]);
                if (unit == null || unit.Length < 1 || unit.Length > 8)
                {
                    issues.Add(Error(SettingsIssueCodes.LabelInvalid, path + ".unit",
                        "unit must be 1 to 8 characters."));
                    hide = true;
                }
                else
                {
                    setting.Unit = unit;
                }
            }

            setting.Min = min;
            setting.Max = max;
            setting.Step = step;
        }

        private static void DetectCycles(List<AuthorFeature> features, List<SettingsIssue> issues)
        {
            var byId = new Dictionary<string, AuthorFeature>(StringComparer.Ordinal);
            foreach (var feature in features) byId[feature.Id] = feature;

            var state = new Dictionary<string, int>(StringComparer.Ordinal); // 0 unseen, 1 visiting, 2 done
            foreach (var feature in features)
            {
                int value;
                state.TryGetValue(feature.Id, out value);
                if (value == 0) Visit(feature, byId, state, issues);
            }
        }

        private static void Visit(AuthorFeature feature, Dictionary<string, AuthorFeature> byId,
            Dictionary<string, int> state, List<SettingsIssue> issues)
        {
            state[feature.Id] = 1;
            foreach (string required in feature.Requires)
            {
                AuthorFeature next;
                if (!byId.TryGetValue(required, out next)) continue;
                int value;
                state.TryGetValue(next.Id, out value);
                if (value == 1)
                {
                    issues.Add(Error(SettingsIssueCodes.RequirementCycle,
                        "features." + feature.Id + ".requires",
                        "feature requirements form a cycle through '" + next.Id + "'."));
                    continue;
                }
                if (value == 0) Visit(next, byId, state, issues);
            }
            state[feature.Id] = 2;
        }

        // ---------------------------------------------------------------- shared item helpers

        private static void CollectIds(List<JsonObject> items, string section, HashSet<string> declaredIds,
            HashSet<string> duplicateIds, HashSet<string> featureIds, List<SettingsIssue> issues)
        {
            for (int i = 0; i < items.Count; i++)
            {
                string path = section + "[" + i + "].id";
                var item = items[i];
                if (item == null) continue;

                string id = SettingsJson.StringOrNull(item["id"]);
                if (id == null)
                {
                    issues.Add(Error(SettingsIssueCodes.IdInvalid, path, "id is required."));
                    continue;
                }
                if (!IdPattern.IsMatch(id))
                {
                    issues.Add(Error(SettingsIssueCodes.IdInvalid, path,
                        "id must start with a-z and contain only a-z, 0-9, '_' or '-'."));
                    continue;
                }
                if (!declaredIds.Add(id))
                {
                    duplicateIds.Add(id);
                    issues.Add(Error(SettingsIssueCodes.IdInvalid, path,
                        "id '" + id + "' is declared more than once."));
                    continue;
                }
                if (featureIds != null) featureIds.Add(id);
            }
        }

        private static string ReadId(JsonObject item, HashSet<string> duplicateIds, ref bool hide)
        {
            string id = SettingsJson.StringOrNull(item["id"]);
            if (id == null || !IdPattern.IsMatch(id) || duplicateIds.Contains(id))
            {
                hide = true;
                return id;
            }
            return id;
        }

        private static string ReadLabel(JsonObject item, string path, List<SettingsIssue> issues, ref bool hide)
        {
            string label = SettingsJson.StringOrNull(item["label"]);
            if (label == null || label.Length < 1 || label.Length > 60)
            {
                issues.Add(Error(SettingsIssueCodes.LabelInvalid, path + ".label",
                    "label must be 1 to 60 characters."));
                hide = true;
                return null;
            }
            return label;
        }

        private static void ReadText(JsonObject item, string name, int max, string path,
            List<SettingsIssue> issues, ref bool hide)
        {
            if (item[name] == null) return;
            string value = SettingsJson.StringOrNull(item[name]);
            if (value == null || value.Length > max)
            {
                issues.Add(Error(SettingsIssueCodes.LabelInvalid, path + "." + name,
                    name + " must be at most " + max + " characters."));
                hide = true;
            }
        }

        private static string ReadGroup(JsonObject item, string path, string fallback,
            List<SettingsIssue> issues, ref bool hide)
        {
            if (item["group"] == null) return fallback;
            string group = SettingsJson.StringOrNull(item["group"]);
            if (group == null || group.Length < 1 || group.Length > 40)
            {
                issues.Add(Error(SettingsIssueCodes.LabelInvalid, path + ".group",
                    "group must be 1 to 40 characters."));
                hide = true;
                return fallback;
            }
            return group;
        }

        private static int ReadOrder(JsonObject item, string path, List<SettingsIssue> issues, ref bool hide)
        {
            if (item["order"] == null) return 0;
            if (!SettingsJson.TryGetDouble(item["order"], out double value)
                || value != Math.Floor(value) || value < 0 || value > 9999)
            {
                issues.Add(Error(SettingsIssueCodes.TypeInvalid, path + ".order",
                    "order must be an integer between 0 and 9999."));
                hide = true;
                return 0;
            }
            return (int)value;
        }

        private static string ReadBinding(JsonObject item, string path, List<SettingsIssue> issues, ref bool hide)
        {
            string binding = SettingsJson.StringOrNull(item["binding"]);
            if (binding == null)
            {
                issues.Add(Error(SettingsIssueCodes.TypeInvalid, path + ".binding",
                    "binding is required."));
                hide = true;
            }
            return binding;
        }

        private static List<string> ReadRequires(JsonObject item, string path,
            List<SettingsIssue> issues, ref bool hide)
        {
            var requires = new List<string>();
            if (item["requires"] == null) return requires;
            var array = item["requires"] as JsonArray;
            if (array == null)
            {
                issues.Add(Error(SettingsIssueCodes.TypeInvalid, path + ".requires",
                    "requires must be an array of feature ids."));
                hide = true;
                return requires;
            }
            if (array.Count > 8)
            {
                issues.Add(Error(SettingsIssueCodes.TypeInvalid, path + ".requires",
                    "requires accepts at most 8 feature ids."));
                hide = true;
            }
            foreach (var node in array)
            {
                string id = SettingsJson.StringOrNull(node);
                if (id == null)
                {
                    issues.Add(Error(SettingsIssueCodes.RequirementUnknown, path + ".requires",
                        "requires entries must be feature ids."));
                    hide = true;
                    continue;
                }
                requires.Add(id);
            }
            return requires;
        }

        private static List<JsonObject> ReadArray(JsonObject root, string name, List<SettingsIssue> issues)
        {
            var list = new List<JsonObject>();
            if (root[name] == null) return list;
            var array = root[name] as JsonArray;
            if (array == null)
            {
                issues.Add(Error(SettingsIssueCodes.Invalid, name, name + " must be an array."));
                return list;
            }
            foreach (var node in array) list.Add(node as JsonObject);
            return list;
        }

        private static void RejectUnknown(JsonObject item, string[] allowed, string path,
            List<SettingsIssue> issues, ref bool hide)
        {
            foreach (var pair in item)
            {
                if (Contains(allowed, pair.Key)) continue;
                issues.Add(Error(SettingsIssueCodes.Invalid,
                    string.IsNullOrEmpty(path) ? pair.Key : path + "." + pair.Key,
                    "unknown field '" + pair.Key + "'."));
                hide = true;
            }
        }

        private static void RejectUnknown(JsonObject item, string[] allowed, string path,
            List<SettingsIssue> issues)
        {
            bool ignored = false;
            RejectUnknown(item, allowed, path, issues, ref ignored);
        }

        private static bool TryGetFinite(JsonNode node, out double value)
        {
            if (!SettingsJson.TryGetDouble(node, out value)) return false;
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }

        private static bool HasAny(JsonObject item, params string[] names)
        {
            foreach (string name in names)
                if (item[name] != null) return true;
            return false;
        }

        private static bool Contains(string[] names, string name)
        {
            foreach (string candidate in names)
                if (string.Equals(candidate, name, StringComparison.Ordinal)) return true;
            return false;
        }

        private static SettingsIssue Error(string code, string path, string message)
        {
            return new SettingsIssue { Code = code, Path = path, Message = message, IsWarning = false };
        }

        private static void AddWarning(List<SettingsIssue> issues, string code, string path, string message)
        {
            issues.Add(new SettingsIssue { Code = code, Path = path, Message = message, IsWarning = true });
        }

        private static void SortIssues(AuthorSettingsValidation validation)
        {
            validation.Issues.Sort(delegate(SettingsIssue a, SettingsIssue b)
            {
                int result = string.CompareOrdinal(a.Code, b.Code);
                if (result != 0) return result;
                result = string.CompareOrdinal(a.Path ?? string.Empty, b.Path ?? string.Empty);
                if (result != 0) return result;
                return string.CompareOrdinal(a.Message ?? string.Empty, b.Message ?? string.Empty);
            });
        }
    }
}
