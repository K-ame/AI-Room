using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;

namespace AIRoom.Settings
{
    /// <summary>
    /// Resolves effective author-setting values for one room: user override first, then the author default,
    /// then the binding fallback when the room declares nothing (settings.md sections 2 and 7.6). The input
    /// document is expected to come from <see cref="AuthorSettingsValidator"/>; the resolver is defensive
    /// against unknown ids and requirement cycles.
    /// </summary>
    public sealed class AuthorSettingsResolver
    {
        private readonly Dictionary<string, AuthorFeature> _featureById =
            new Dictionary<string, AuthorFeature>(StringComparer.Ordinal);
        private readonly Dictionary<string, AuthorSetting> _settingById =
            new Dictionary<string, AuthorSetting>(StringComparer.Ordinal);
        private readonly Dictionary<string, JsonNode> _overrides;
        private readonly Dictionary<string, bool> _featureOn = new Dictionary<string, bool>(StringComparer.Ordinal);
        private readonly Dictionary<string, bool> _featureAvailable = new Dictionary<string, bool>(StringComparer.Ordinal);
        private readonly Dictionary<string, JsonNode> _values = new Dictionary<string, JsonNode>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _bindingOwner = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly HashSet<string> _visiting = new HashSet<string>(StringComparer.Ordinal);
        private readonly List<SettingsIssue> _issues = new List<SettingsIssue>();

        public AuthorSettingsResolver(AuthorSettingsDocument document, IDictionary<string, JsonNode> userOverrides)
        {
            Document = document ?? new AuthorSettingsDocument();
            _overrides = new Dictionary<string, JsonNode>(StringComparer.Ordinal);
            if (userOverrides != null)
                foreach (var pair in userOverrides)
                    if (pair.Value != null) _overrides[pair.Key] = pair.Value;

            foreach (var feature in Document.Features)
                if (feature != null && feature.Id != null) _featureById[feature.Id] = feature;
            foreach (var setting in Document.Settings)
                if (setting != null && setting.Id != null) _settingById[setting.Id] = setting;

            foreach (var feature in Document.Features)
                if (feature != null && feature.Id != null) EvaluateFeature(feature.Id);
            foreach (var setting in Document.Settings)
                if (setting != null && setting.Id != null) EvaluateSetting(setting);

            // settings.md R-SET-5: overrides are keyed by binding id; a package update can remove a
            // binding, and its stored value is then ignored (and logged) instead of failing the room.
            foreach (var pair in _overrides)
            {
                if (!_bindingOwner.ContainsKey(pair.Key))
                    _issues.Add(Issue(SettingsIssueCodes.OverrideInvalid, OverridePath(pair.Key),
                        "the stored override refers to a binding this room does not declare; it is ignored."));
            }

            _issues.Sort(delegate(SettingsIssue a, SettingsIssue b)
            {
                int result = string.CompareOrdinal(a.Code, b.Code);
                if (result != 0) return result;
                result = string.CompareOrdinal(a.Path ?? string.Empty, b.Path ?? string.Empty);
                if (result != 0) return result;
                return string.CompareOrdinal(a.Message ?? string.Empty, b.Message ?? string.Empty);
            });
        }

        public AuthorSettingsDocument Document { get; private set; }

        public IReadOnlyList<SettingsIssue> Issues { get { return _issues; } }

        public bool HasErrors { get { return SettingsIssueList.HasErrors(_issues); } }

        // ------------------------------------------------------------------ queries

        public bool IsFeatureOn(string id)
        {
            bool value;
            return id != null && _featureOn.TryGetValue(id, out value) && value;
        }

        /// <summary>True when every required feature is on. The item itself may still be off.</summary>
        public bool IsAvailable(string id)
        {
            bool value;
            return id != null && _featureAvailable.TryGetValue(id, out value) && value;
        }

        public bool IsModified(string id)
        {
            AuthorFeature feature;
            if (id != null && _featureById.TryGetValue(id, out feature))
                return IsFeatureModified(feature);

            AuthorSetting setting;
            if (id != null && _settingById.TryGetValue(id, out setting))
                return IsSettingModified(setting);
            return false;
        }

        public JsonNode GetValue(string id)
        {
            JsonNode value;
            if (id != null && _values.TryGetValue(id, out value)) return value;
            return null;
        }

        /// <summary>Features and toggle settings share this accessor; unknown ids return false.</summary>
        public bool GetToggle(string id)
        {
            AuthorFeature feature;
            if (id != null && _featureById.TryGetValue(id, out feature)) return IsFeatureOn(id);

            AuthorSetting setting;
            if (id != null && _settingById.TryGetValue(id, out setting)
                && string.Equals(setting.Type, BindingTypes.Toggle, StringComparison.Ordinal))
            {
                if (!IsAvailable(id)) return setting.DefaultBool;
                JsonNode value;
                if (_values.TryGetValue(id, out value) && SettingsJson.TryGetBool(value, out bool result))
                    return result;
                return setting.DefaultBool;
            }
            return false;
        }

        public double GetNumber(string id)
        {
            AuthorSetting setting;
            if (id == null || !_settingById.TryGetValue(id, out setting)) return 0;
            if (!string.Equals(setting.Type, BindingTypes.Number, StringComparison.Ordinal)) return 0;
            JsonNode value;
            if (!_values.TryGetValue(id, out value) || value == null) return setting.DefaultNumber;
            double number;
            return SettingsJson.TryGetDouble(value, out number) ? number : setting.DefaultNumber;
        }

        public string GetChoice(string id)
        {
            AuthorSetting setting;
            if (id == null || !_settingById.TryGetValue(id, out setting)) return null;
            if (!string.Equals(setting.Type, BindingTypes.Choice, StringComparison.Ordinal)) return null;
            JsonNode value;
            if (!_values.TryGetValue(id, out value) || value == null) return setting.DefaultString;
            return SettingsJson.StringOrNull(value) ?? setting.DefaultString;
        }

        /// <summary>
        /// Effective value for a runtime binding. Declared items win (user override or author default); a
        /// binding the room does not declare uses the whitelist fallback from settings.md section 7.4.
        /// </summary>
        public JsonNode GetBindingValue(string bindingId)
        {
            string owner;
            if (!string.IsNullOrEmpty(bindingId) && _bindingOwner.TryGetValue(bindingId, out owner))
            {
                AuthorFeature feature;
                if (_featureById.TryGetValue(owner, out feature)) return JsonValue.Create(IsFeatureOn(owner));
                JsonNode value;
                if (_values.TryGetValue(owner, out value) && value != null) return value;
            }

            var definition = BindingCatalog.Find(bindingId);
            return definition == null || definition.Fallback == null ? null : definition.Fallback.DeepClone();
        }

        public string GetUnavailableReason(string id)
        {
            IEnumerable<string> requires = null;
            AuthorFeature feature;
            if (id != null && _featureById.TryGetValue(id, out feature)) requires = feature.Requires;
            else
            {
                AuthorSetting setting;
                if (id != null && _settingById.TryGetValue(id, out setting)) requires = setting.Requires;
            }
            if (requires == null) return string.Empty;

            foreach (string required in requires)
            {
                bool on;
                if (_featureOn.TryGetValue(required, out on) && on) continue;
                AuthorFeature dependency;
                string label = _featureById.TryGetValue(required, out dependency) && dependency.Label != null
                    ? dependency.Label : required;
                return "需要先开启「" + label + "」";
            }
            return string.Empty;
        }

        // ------------------------------------------------------------------ display order

        /// <summary>Features grouped by group name in first-appearance order, ascending order then label.</summary>
        public List<AuthorFeature> VisibleFeatures()
        {
            var groups = new List<string>();
            var byGroup = new Dictionary<string, List<AuthorFeature>>(StringComparer.Ordinal);
            foreach (var feature in Document.Features)
            {
                if (feature == null) continue;
                string group = feature.Group ?? string.Empty;
                List<AuthorFeature> list;
                if (!byGroup.TryGetValue(group, out list))
                {
                    list = new List<AuthorFeature>();
                    byGroup[group] = list;
                    groups.Add(group);
                }
                list.Add(feature);
            }

            var result = new List<AuthorFeature>();
            foreach (string group in groups)
            {
                var list = byGroup[group];
                list.Sort(delegate(AuthorFeature a, AuthorFeature b)
                {
                    int compare = a.Order.CompareTo(b.Order);
                    return compare != 0 ? compare : string.CompareOrdinal(a.Label, b.Label);
                });
                result.AddRange(list);
            }
            return result;
        }

        /// <summary>Settings grouped the same way as features; features are always shown before settings.</summary>
        public List<AuthorSetting> VisibleSettings()
        {
            var groups = new List<string>();
            var byGroup = new Dictionary<string, List<AuthorSetting>>(StringComparer.Ordinal);
            foreach (var setting in Document.Settings)
            {
                if (setting == null) continue;
                string group = setting.Group ?? string.Empty;
                List<AuthorSetting> list;
                if (!byGroup.TryGetValue(group, out list))
                {
                    list = new List<AuthorSetting>();
                    byGroup[group] = list;
                    groups.Add(group);
                }
                list.Add(setting);
            }

            var result = new List<AuthorSetting>();
            foreach (string group in groups)
            {
                var list = byGroup[group];
                list.Sort(delegate(AuthorSetting a, AuthorSetting b)
                {
                    int compare = a.Order.CompareTo(b.Order);
                    return compare != 0 ? compare : string.CompareOrdinal(a.Label, b.Label);
                });
                result.AddRange(list);
            }
            return result;
        }

        public int ModifiedCount()
        {
            int count = 0;
            foreach (var feature in Document.Features)
                if (feature != null && IsFeatureModified(feature)) count++;
            foreach (var setting in Document.Settings)
                if (setting != null && IsSettingModified(setting)) count++;
            return count;
        }

        // ------------------------------------------------------------------ evaluation

        private bool EvaluateFeature(string id)
        {
            bool cached;
            if (_featureOn.TryGetValue(id, out cached)) return cached;

            AuthorFeature feature;
            if (!_featureById.TryGetValue(id, out feature))
            {
                _featureOn[id] = false;
                return false;
            }

            if (!_visiting.Add(id))
            {
                _issues.Add(Issue(SettingsIssueCodes.RequirementCycle, "features." + id + ".requires",
                    "feature requirements form a cycle through '" + id + "'."));
                _featureOn[id] = false;
                _featureAvailable[id] = false;
                return false;
            }

            bool available = true;
            foreach (string required in feature.Requires)
                if (!EvaluateFeature(required)) available = false;

            bool value = false;
            if (available)
            {
                JsonNode node;
                if (!string.IsNullOrEmpty(feature.Binding) && _overrides.TryGetValue(feature.Binding, out node))
                {
                    bool parsed;
                    if (SettingsJson.TryGetBool(node, out parsed)) value = parsed;
                    else
                    {
                        _issues.Add(Issue(SettingsIssueCodes.OverrideInvalid, OverridePath(feature.Binding),
                            "the stored override must be a boolean; the author default is used."));
                        value = feature.Default;
                    }
                }
                else
                {
                    value = feature.Default;
                }
            }

            _visiting.Remove(id);
            _featureAvailable[id] = available;
            _featureOn[id] = value;
            if (!string.IsNullOrEmpty(feature.Binding) && !_bindingOwner.ContainsKey(feature.Binding))
                _bindingOwner[feature.Binding] = id;
            return value;
        }

        private void EvaluateSetting(AuthorSetting setting)
        {
            bool available = true;
            foreach (string required in setting.Requires)
            {
                bool on;
                if (!_featureOn.TryGetValue(required, out on) || !on)
                {
                    available = false;
                    break;
                }
            }

            JsonNode value = setting.Default == null ? null : setting.Default.DeepClone();
            if (available)
            {
                JsonNode node;
                if (!string.IsNullOrEmpty(setting.Binding) && _overrides.TryGetValue(setting.Binding, out node))
                    value = ApplyOverride(setting, node);
            }

            _featureAvailable[setting.Id] = available;
            _values[setting.Id] = value;
            if (!string.IsNullOrEmpty(setting.Binding) && !_bindingOwner.ContainsKey(setting.Binding))
                _bindingOwner[setting.Binding] = setting.Id;
        }

        private JsonNode ApplyOverride(AuthorSetting setting, JsonNode node)
        {
            if (string.Equals(setting.Type, BindingTypes.Toggle, StringComparison.Ordinal))
            {
                bool value;
                if (SettingsJson.TryGetBool(node, out value)) return JsonValue.Create(value);
                return InvalidOverride(setting, "must be a boolean");
            }

            if (string.Equals(setting.Type, BindingTypes.Choice, StringComparison.Ordinal))
            {
                string value = SettingsJson.StringOrNull(node);
                if (value != null && ContainsChoice(setting, value)) return JsonValue.Create(value);
                return InvalidOverride(setting, "must be one of the declared choices");
            }

            if (string.Equals(setting.Type, BindingTypes.Number, StringComparison.Ordinal))
            {
                double value;
                if (!SettingsJson.TryGetDouble(node, out value) || double.IsNaN(value) || double.IsInfinity(value))
                    return InvalidOverride(setting, "must be a finite number");

                double min = setting.Min ?? double.NegativeInfinity;
                double max = setting.Max ?? double.PositiveInfinity;
                var binding = BindingCatalog.Find(setting.Binding);
                if (binding != null)
                {
                    if (binding.Min.HasValue && binding.Min.Value > min) min = binding.Min.Value;
                    if (binding.Max.HasValue && binding.Max.Value < max) max = binding.Max.Value;
                }
                if (min > max)
                {
                    min = setting.Min ?? min;
                    max = setting.Max ?? max;
                }

                if (value < min || value > max)
                {
                    double clamped = value < min ? min : max;
                    if (double.IsInfinity(clamped)) return InvalidOverride(setting, "is outside the allowed range");
                    _issues.Add(Issue(SettingsIssueCodes.OverrideInvalid, OverridePath(setting.Binding),
                        "the stored override is outside the allowed range; clamped to " + clamped + "."));
                    return JsonValue.Create(clamped);
                }
                return JsonValue.Create(value);
            }

            return setting.Default == null ? null : setting.Default.DeepClone();
        }

        private JsonNode InvalidOverride(AuthorSetting setting, string expectation)
        {
            _issues.Add(Issue(SettingsIssueCodes.OverrideInvalid, OverridePath(setting.Binding),
                "the stored override " + expectation + "; the author default is used."));
            return setting.Default == null ? null : setting.Default.DeepClone();
        }

        private bool IsFeatureModified(AuthorFeature feature)
        {
            JsonNode node;
            if (string.IsNullOrEmpty(feature.Binding) || !_overrides.TryGetValue(feature.Binding, out node))
                return false;
            bool value;
            if (!SettingsJson.TryGetBool(node, out value)) return true;
            return value != feature.Default;
        }

        private bool IsSettingModified(AuthorSetting setting)
        {
            JsonNode node;
            if (string.IsNullOrEmpty(setting.Binding) || !_overrides.TryGetValue(setting.Binding, out node))
                return false;

            if (string.Equals(setting.Type, BindingTypes.Toggle, StringComparison.Ordinal))
            {
                bool value;
                if (!SettingsJson.TryGetBool(node, out value)) return true;
                return value != setting.DefaultBool;
            }
            if (string.Equals(setting.Type, BindingTypes.Choice, StringComparison.Ordinal))
            {
                string value = SettingsJson.StringOrNull(node);
                return value == null || !string.Equals(value, setting.DefaultString, StringComparison.Ordinal);
            }
            if (string.Equals(setting.Type, BindingTypes.Number, StringComparison.Ordinal))
            {
                double value;
                if (!SettingsJson.TryGetDouble(node, out value)) return true;
                double min = setting.Min ?? double.NegativeInfinity;
                double max = setting.Max ?? double.PositiveInfinity;
                if (value < min) value = min;
                if (value > max) value = max;
                return Math.Abs(value - setting.DefaultNumber) > 1e-9;
            }
            return true;
        }

        private static bool ContainsChoice(AuthorSetting setting, string id)
        {
            if (setting.Choices == null) return false;
            foreach (var choice in setting.Choices)
                if (choice != null && string.Equals(choice.Id, id, StringComparison.Ordinal)) return true;
            return false;
        }

        private static string OverridePath(string binding)
        {
            return "overrides." + binding;
        }

        private static SettingsIssue Issue(string code, string path, string message)
        {
            return new SettingsIssue { Code = code, Path = path, Message = message, IsWarning = true };
        }
    }
}
