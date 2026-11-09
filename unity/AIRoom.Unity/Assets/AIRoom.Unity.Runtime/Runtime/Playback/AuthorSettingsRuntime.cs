using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;

namespace AIRoom.Unity
{
    /// <summary>One entry of the closed binding whitelist (settings.md section 7.4).</summary>
    internal sealed class PlaybackBinding
    {
        public string Id;
        public string Type;
        public string[] Choices;
        public double Min;
        public double Max;
        public object Fallback;
    }

    /// <summary>
    /// The binding whitelist, duplicated from <c>AIRoom.Settings.BindingCatalog</c> because the player
    /// only references AIRoom.Core/Presentation. Keep the two tables identical; §7.4 of settings.md is
    /// the authority for both.
    /// </summary>
    internal static class PlaybackBindingCatalog
    {
        public const string TypeToggle = "toggle";
        public const string TypeChoice = "choice";
        public const string TypeNumber = "number";

        public const string CameraAutoDirector = "camera.auto_director";
        public const string CameraUserSwitch = "camera.user_switch";
        public const string AudioAmbientEnabled = "audio.ambient.enabled";
        public const string AudioAmbientVolume = "audio.ambient.volume";
        public const string AudioEffectsEnabled = "audio.effects.enabled";
        public const string AudioEffectsVolume = "audio.effects.volume";
        public const string UiHints = "ui.hints";
        public const string UiHintStyle = "ui.hint_style";
        public const string ObserverVisible = "observer.visible";

        private static readonly PlaybackBinding[] Definitions =
        {
            Toggle(CameraAutoDirector, true),
            Toggle(CameraUserSwitch, true),
            Toggle(AudioAmbientEnabled, true),
            Number(AudioAmbientVolume, 0, 1, 1.0),
            Toggle(AudioEffectsEnabled, true),
            Number(AudioEffectsVolume, 0, 1, 1.0),
            Toggle(UiHints, true),
            Choice(UiHintStyle, new[] { "minimal", "detailed" }, "minimal"),
            Toggle(ObserverVisible, true)
        };

        public static PlaybackBinding Find(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            for (int i = 0; i < Definitions.Length; i++)
                if (string.Equals(Definitions[i].Id, id, StringComparison.Ordinal)) return Definitions[i];
            return null;
        }

        private static PlaybackBinding Toggle(string id, bool fallback)
        {
            return new PlaybackBinding { Id = id, Type = TypeToggle, Fallback = fallback };
        }

        private static PlaybackBinding Choice(string id, string[] choices, string fallback)
        {
            return new PlaybackBinding
            {
                Id = id, Type = TypeChoice, Choices = choices, Fallback = fallback
            };
        }

        private static PlaybackBinding Number(string id, double min, double max, double fallback)
        {
            return new PlaybackBinding
            {
                Id = id, Type = TypeNumber, Min = min, Max = max, Fallback = fallback
            };
        }
    }

    public enum AuthorSettingKind
    {
        Toggle,
        Choice,
        Number
    }

    /// <summary>A choice entry declared by the author; id and label are plain text.</summary>
    public sealed class AuthorChoice
    {
        public string Id;
        public string Label;

        public AuthorChoice(string id, string label)
        {
            Id = id;
            Label = label;
        }
    }

    /// <summary>Resolved view of one author feature (settings.md section 7.2).</summary>
    public sealed class AuthorFeatureView
    {
        public string Id;
        public string Label;
        public string Description;
        public string Group;
        public bool Enabled;
        public bool Available;
        /// <summary>Label of the first required feature that is off; null when available.</summary>
        public string BlockedBy;
        public bool Modified;
    }

    /// <summary>Resolved view of one author setting (settings.md section 7.3).</summary>
    public sealed class AuthorSettingView
    {
        public string Id;
        public string Label;
        public string Description;
        public string Group;
        public AuthorSettingKind Kind;
        public bool ToggleValue;
        public double NumberValue;
        public string ChoiceValue;
        public string Unit;
        public double Min;
        public double Max;
        public double Step;
        public List<AuthorChoice> Choices;
        public bool Available;
        public string BlockedBy;
        public bool Modified;
    }

    // JSON DTOs for credentials-free author data. UnityJsonCodec maps snake_case onto these fields.
    public sealed class AuthorSettingsFile
    {
        public string Schema;
        public List<AuthorFeatureDef> Features;
        public List<AuthorSettingDef> Settings;
    }

    public sealed class AuthorFeatureDef
    {
        public string Id;
        public string Label;
        public string Description;
        public bool Default;
        public string Binding;
        public List<string> Requires;
        public string Group;
        public int Order;
    }

    public sealed class AuthorSettingDef
    {
        public string Id;
        public string Label;
        public string Description;
        public string Type;
        public object Default;
        public string Binding;
        public List<string> Requires;
        public string Group;
        public int Order;
        public double? Min;
        public double? Max;
        public double? Step;
        public string Unit;
        public List<AuthorChoiceDef> Choices;
    }

    public sealed class AuthorChoiceDef
    {
        public string Id;
        public string Label;
    }

    /// <summary>
    /// Runtime side of the author declarations (settings.md sections 7.4-7.7). It validates what the
    /// UI shows, applies user overrides from <c>rooms.&lt;roomId&gt;</c>, and exposes resolved bindings to
    /// the player. The file is pure data: labels are shown as plain text and unknown bindings are
    /// hidden with a diagnostic instead of blocking playback.
    /// </summary>
    public sealed class AuthorSettingsRuntime
    {
        private sealed class Declaration
        {
            public string Id;
            public string Label;
            public string Description;
            public string Group;
            public string Binding;
            public bool IsFeature;
            public string Type;
            public List<string> Requires;
            public int Order;

            // Resolved author defaults, typed by declaration.
            public bool ToggleDefault;
            public string ChoiceDefault;
            public double NumberDefault;
            public double Min;
            public double Max;
            public double Step;
            public string Unit;
            public List<AuthorChoice> Choices;
        }

        private readonly List<Declaration> _features = new List<Declaration>();
        private readonly List<Declaration> _settings = new List<Declaration>();
        private readonly Dictionary<string, Declaration> _byId = new Dictionary<string, Declaration>(StringComparer.Ordinal);
        private readonly Dictionary<string, Declaration> _byBinding = new Dictionary<string, Declaration>(StringComparer.Ordinal);
        private readonly Dictionary<string, object> _overrides = new Dictionary<string, object>(StringComparer.Ordinal);
        private readonly HashSet<string> _logged = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>Raised with the binding id after a value or reset changed.</summary>
        public event Action<string> Changed;

        /// <summary>True when settings.airoom.json existed and was readable with a supported schema.</summary>
        public bool Present { get; private set; }

        public string RoomId { get; private set; }

        public bool HasContent
        {
            get { return _features.Count > 0 || _settings.Count > 0; }
        }

        public bool HasOverrides
        {
            get { return _overrides.Count > 0; }
        }

        /// <summary>Loads declarations and the user's overrides; never throws.</summary>
        public static AuthorSettingsRuntime Load(string packageDirectory, string settingsFile, string roomId)
        {
            var runtime = new AuthorSettingsRuntime { RoomId = roomId };
            runtime.LoadDefinitions(packageDirectory);
            runtime.LoadOverrides(settingsFile);
            return runtime;
        }

        // ------------------------------------------------------------------ loading

        private void LoadDefinitions(string packageDirectory)
        {
            if (string.IsNullOrEmpty(packageDirectory)) return;
            string path = Path.Combine(packageDirectory, "settings.airoom.json");
            if (!File.Exists(path)) return;

            AuthorSettingsFile file;
            try
            {
                file = new UnityJsonCodec().Deserialize<AuthorSettingsFile>(File.ReadAllText(path));
            }
            catch (Exception ex)
            {
                LogOnce("author settings: cannot read settings.airoom.json: " + ex.Message);
                return;
            }
            if (file == null)
            {
                LogOnce("author settings: the file is empty; using binding fallbacks.");
                return;
            }
            if (!string.Equals(file.Schema, "airoom.settings/0.1", StringComparison.Ordinal))
            {
                LogOnce("author settings: unsupported schema; using binding fallbacks.");
                return;
            }

            Present = true;
            int duplicates = 0;
            if (file.Features != null)
            {
                for (int i = 0; i < file.Features.Count; i++)
                {
                    AuthorFeatureDef definition = file.Features[i];
                    Declaration declaration = ReadFeature(definition, ref duplicates);
                    if (declaration != null) _features.Add(declaration);
                }
            }
            if (file.Settings != null)
            {
                for (int i = 0; i < file.Settings.Count; i++)
                {
                    AuthorSettingDef definition = file.Settings[i];
                    Declaration declaration = ReadSetting(definition, ref duplicates);
                    if (declaration != null) _settings.Add(declaration);
                }
            }
            if (duplicates > 0)
                LogOnce("author settings: hidden " + duplicates + " declaration(s) with invalid ids or bindings.");
        }

        private Declaration ReadFeature(AuthorFeatureDef definition, ref int hidden)
        {
            if (definition == null || !IsUsableIdentity(definition.Id, definition.Label))
            {
                hidden++;
                return null;
            }
            PlaybackBinding binding = PlaybackBindingCatalog.Find(definition.Binding);
            if (binding == null || !string.Equals(binding.Type, PlaybackBindingCatalog.TypeToggle, StringComparison.Ordinal))
            {
                LogOnce("author settings: hiding " + definition.Id + " (unknown or mismatched binding).");
                hidden++;
                return null;
            }
            if (_byId.ContainsKey(definition.Id) || _byBinding.ContainsKey(binding.Id))
            {
                hidden++;
                return null;
            }

            var declaration = new Declaration
            {
                Id = definition.Id,
                Label = definition.Label,
                Description = definition.Description,
                Group = string.IsNullOrEmpty(definition.Group) ? null : definition.Group,
                Binding = binding.Id,
                IsFeature = true,
                Type = PlaybackBindingCatalog.TypeToggle,
                Requires = definition.Requires,
                Order = definition.Order,
                ToggleDefault = definition.Default
            };
            Register(declaration);
            return declaration;
        }

        private Declaration ReadSetting(AuthorSettingDef definition, ref int hidden)
        {
            if (definition == null || !IsUsableIdentity(definition.Id, definition.Label))
            {
                hidden++;
                return null;
            }
            PlaybackBinding binding = PlaybackBindingCatalog.Find(definition.Binding);
            if (binding == null || !string.Equals(binding.Type, definition.Type, StringComparison.Ordinal))
            {
                LogOnce("author settings: hiding " + definition.Id + " (unknown or mismatched binding).");
                hidden++;
                return null;
            }
            if (_byId.ContainsKey(definition.Id) || _byBinding.ContainsKey(binding.Id))
            {
                hidden++;
                return null;
            }

            var declaration = new Declaration
            {
                Id = definition.Id,
                Label = definition.Label,
                Description = definition.Description,
                Group = string.IsNullOrEmpty(definition.Group) ? null : definition.Group,
                Binding = binding.Id,
                IsFeature = false,
                Type = definition.Type,
                Requires = definition.Requires,
                Order = definition.Order
            };

            if (string.Equals(definition.Type, PlaybackBindingCatalog.TypeToggle, StringComparison.Ordinal))
            {
                if (!(definition.Default is bool))
                {
                    hidden++;
                    return null;
                }
                declaration.ToggleDefault = (bool)definition.Default;
            }
            else if (string.Equals(definition.Type, PlaybackBindingCatalog.TypeChoice, StringComparison.Ordinal))
            {
                declaration.Choices = new List<AuthorChoice>();
                if (definition.Choices != null)
                {
                    for (int i = 0; i < definition.Choices.Count; i++)
                    {
                        AuthorChoiceDef choice = definition.Choices[i];
                        if (choice == null || string.IsNullOrEmpty(choice.Id)) continue;
                        if (!Contains(binding.Choices, choice.Id)) continue;
                        declaration.Choices.Add(new AuthorChoice(choice.Id, string.IsNullOrEmpty(choice.Label) ? choice.Id : choice.Label));
                    }
                }
                string fallback = binding.Fallback as string;
                string selected = definition.Default as string;
                if (declaration.Choices.Count == 0 || !CanSelect(declaration.Choices, selected))
                {
                    if (!CanSelect(declaration.Choices, fallback))
                    {
                        hidden++;
                        return null;
                    }
                    selected = fallback;
                }
                declaration.ChoiceDefault = selected;
            }
            else if (string.Equals(definition.Type, PlaybackBindingCatalog.TypeNumber, StringComparison.Ordinal))
            {
                double value;
                if (!TryToDouble(definition.Default, out value)) { hidden++; return null; }
                double min = definition.Min.HasValue ? definition.Min.Value : binding.Min;
                double max = definition.Max.HasValue ? definition.Max.Value : binding.Max;
                double step = definition.Step.HasValue ? definition.Step.Value : 0.01;
                if (step <= 0 || min > max) { hidden++; return null; }
                // §7.4: the author range must stay inside the binding range; clamp instead of hiding
                // a package the strict validator would already have rejected.
                min = Math.Max(min, binding.Min);
                max = Math.Min(max, binding.Max);
                if (min > max) { hidden++; return null; }
                value = Math.Max(min, Math.Min(max, value));
                declaration.NumberDefault = value;
                declaration.Min = min;
                declaration.Max = max;
                declaration.Step = step;
                declaration.Unit = definition.Unit;
            }
            else
            {
                hidden++;
                return null;
            }

            Register(declaration);
            return declaration;
        }

        private void Register(Declaration declaration)
        {
            _byId[declaration.Id] = declaration;
            _byBinding[declaration.Binding] = declaration;
        }

        private static bool IsUsableIdentity(string id, string label)
        {
            return !string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(label);
        }

        private void LoadOverrides(string settingsFile)
        {
            if (string.IsNullOrEmpty(settingsFile) || string.IsNullOrEmpty(RoomId)) return;
            if (!File.Exists(settingsFile)) return;

            JsonValue root;
            try
            {
                root = JsonParser.Parse(File.ReadAllText(settingsFile));
            }
            catch (Exception ex)
            {
                LogOnce("settings: cannot read user overrides: " + ex.Message);
                return;
            }

            if (root == null || root.Kind != JsonKind.Object) return;
            JsonValue rooms;
            if (!root.Object.TryGetValue("rooms", out rooms) || rooms.Kind != JsonKind.Object) return;
            JsonValue room;
            if (!rooms.Object.TryGetValue(RoomId, out room) || room.Kind != JsonKind.Object) return;

            foreach (var pair in room.Object)
            {
                PlaybackBinding binding = PlaybackBindingCatalog.Find(pair.Key);
                Declaration declaration;
                if (binding == null || !_byBinding.TryGetValue(pair.Key, out declaration))
                {
                    // R-SET-5: an override for a binding this room no longer declares is ignored.
                    LogOnce("settings: ignoring override for undeclared binding " + pair.Key);
                    continue;
                }
                object value;
                if (!TryReadOverride(declaration, binding, pair.Value, out value))
                {
                    LogOnce("settings: ignoring invalid override for " + pair.Key);
                    continue;
                }
                _overrides[pair.Key] = value;
            }
        }

        private static bool TryReadOverride(Declaration declaration, PlaybackBinding binding, JsonValue node, out object value)
        {
            value = null;
            if (node == null) return false;
            if (string.Equals(declaration.Type, PlaybackBindingCatalog.TypeToggle, StringComparison.Ordinal))
            {
                if (node.Kind != JsonKind.Boolean) return false;
                value = node.Boolean;
                return true;
            }
            if (string.Equals(declaration.Type, PlaybackBindingCatalog.TypeChoice, StringComparison.Ordinal))
            {
                if (node.Kind != JsonKind.String || !CanSelect(declaration.Choices, node.String)) return false;
                value = node.String;
                return true;
            }
            if (string.Equals(declaration.Type, PlaybackBindingCatalog.TypeNumber, StringComparison.Ordinal))
            {
                if (node.Kind != JsonKind.Number) return false;
                double number;
                try { number = node.AsDouble(); }
                catch (Exception) { return false; }
                value = Math.Max(declaration.Min, Math.Min(declaration.Max, number));
                return true;
            }
            return false;
        }

        // ------------------------------------------------------------------ resolution

        /// <summary>Resolved toggle: user override, then the author default, then the binding fallback.</summary>
        public bool GetToggle(string binding)
        {
            object value;
            if (_overrides.TryGetValue(binding, out value) && value is bool) return (bool)value;

            Declaration declaration;
            if (_byBinding.TryGetValue(binding, out declaration) &&
                string.Equals(declaration.Type, PlaybackBindingCatalog.TypeToggle, StringComparison.Ordinal))
                return declaration.ToggleDefault;

            PlaybackBinding definition = PlaybackBindingCatalog.Find(binding);
            return definition != null && definition.Fallback is bool ? (bool)definition.Fallback : true;
        }

        /// <summary>Resolved number, clamped to the author range intersected with the binding range.</summary>
        public double GetNumber(string binding)
        {
            PlaybackBinding definition = PlaybackBindingCatalog.Find(binding);
            double min = definition == null ? 0 : definition.Min;
            double max = definition == null ? 1 : definition.Max;
            double value = FallbackNumber(definition);

            Declaration declaration;
            if (_byBinding.TryGetValue(binding, out declaration) &&
                string.Equals(declaration.Type, PlaybackBindingCatalog.TypeNumber, StringComparison.Ordinal))
            {
                value = declaration.NumberDefault;
                min = Math.Max(min, declaration.Min);
                max = Math.Min(max, declaration.Max);
            }

            object overridden;
            if (_overrides.TryGetValue(binding, out overridden) && overridden is double)
                value = (double)overridden;

            return Math.Max(min, Math.Min(max, value));
        }

        public string GetChoice(string binding)
        {
            PlaybackBinding definition = PlaybackBindingCatalog.Find(binding);
            string fallback = definition == null || !(definition.Fallback is string)
                ? "minimal"
                : (string)definition.Fallback;

            Declaration declaration;
            if (!_byBinding.TryGetValue(binding, out declaration) ||
                !string.Equals(declaration.Type, PlaybackBindingCatalog.TypeChoice, StringComparison.Ordinal))
                return fallback;

            object overridden;
            if (_overrides.TryGetValue(binding, out overridden) && overridden is string &&
                CanSelect(declaration.Choices, (string)overridden))
                return (string)overridden;
            return declaration.ChoiceDefault ?? fallback;
        }

        private static double FallbackNumber(PlaybackBinding definition)
        {
            if (definition == null) return 1.0;
            return definition.Fallback is double ? (double)definition.Fallback : 1.0;
        }

        // ------------------------------------------------------------------ views

        public List<AuthorFeatureView> Features()
        {
            List<Declaration> ordered = Ordered(_features, PlayerText.T("room.groupFeatures"));
            var views = new List<AuthorFeatureView>(ordered.Count);
            for (int i = 0; i < ordered.Count; i++)
            {
                Declaration declaration = ordered[i];
                string blockedBy;
                bool available = IsAvailable(declaration, out blockedBy);
                views.Add(new AuthorFeatureView
                {
                    Id = declaration.Id,
                    Label = declaration.Label,
                    Description = declaration.Description,
                    Group = GroupLabel(declaration, PlayerText.T("room.groupFeatures")),
                    Enabled = GetToggle(declaration.Binding),
                    Available = available,
                    BlockedBy = blockedBy,
                    Modified = IsModified(declaration)
                });
            }
            return views;
        }

        public List<AuthorSettingView> Settings()
        {
            List<Declaration> ordered = Ordered(_settings, PlayerText.T("room.groupSettings"));
            var views = new List<AuthorSettingView>(ordered.Count);
            for (int i = 0; i < ordered.Count; i++)
            {
                Declaration declaration = ordered[i];
                string blockedBy;
                bool available = IsAvailable(declaration, out blockedBy);
                var view = new AuthorSettingView
                {
                    Id = declaration.Id,
                    Label = declaration.Label,
                    Description = declaration.Description,
                    Group = GroupLabel(declaration, PlayerText.T("room.groupSettings")),
                    Available = available,
                    BlockedBy = blockedBy,
                    Modified = IsModified(declaration),
                    Unit = declaration.Unit,
                    Min = declaration.Min,
                    Max = declaration.Max,
                    Step = declaration.Step,
                    Choices = declaration.Choices
                };
                if (string.Equals(declaration.Type, PlaybackBindingCatalog.TypeToggle, StringComparison.Ordinal))
                {
                    view.Kind = AuthorSettingKind.Toggle;
                    view.ToggleValue = GetToggle(declaration.Binding);
                }
                else if (string.Equals(declaration.Type, PlaybackBindingCatalog.TypeChoice, StringComparison.Ordinal))
                {
                    view.Kind = AuthorSettingKind.Choice;
                    view.ChoiceValue = GetChoice(declaration.Binding);
                }
                else
                {
                    view.Kind = AuthorSettingKind.Number;
                    view.NumberValue = GetNumber(declaration.Binding);
                }
                views.Add(view);
            }
            return views;
        }

        private static string GroupLabel(Declaration declaration, string defaultGroup)
        {
            return string.IsNullOrEmpty(declaration.Group) ? defaultGroup : declaration.Group;
        }

        private List<Declaration> Ordered(List<Declaration> definitions, string defaultGroup)
        {
            var sorted = new List<Declaration>(definitions);
            var groupOrder = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < sorted.Count; i++)
            {
                string group = GroupLabel(sorted[i], defaultGroup);
                int order;
                if (!groupOrder.TryGetValue(group, out order) || sorted[i].Order < order)
                    groupOrder[group] = sorted[i].Order;
            }
            sorted.Sort((left, right) =>
            {
                string leftGroup = GroupLabel(left, defaultGroup);
                string rightGroup = GroupLabel(right, defaultGroup);
                int result = groupOrder[leftGroup].CompareTo(groupOrder[rightGroup]);
                if (result != 0) return result;
                result = string.CompareOrdinal(leftGroup, rightGroup);
                if (result != 0) return result;
                result = left.Order.CompareTo(right.Order);
                if (result != 0) return result;
                result = string.CompareOrdinal(left.Label, right.Label);
                if (result != 0) return result;
                return string.CompareOrdinal(left.Id, right.Id);
            });
            return sorted;
        }

        private bool IsAvailable(Declaration declaration, out string blockedBy)
        {
            blockedBy = null;
            if (declaration.Requires == null || declaration.Requires.Count == 0) return true;
            for (int i = 0; i < declaration.Requires.Count; i++)
            {
                Declaration dependency;
                if (!_byId.TryGetValue(declaration.Requires[i], out dependency) || !dependency.IsFeature)
                    continue; // A dependency the validator would reject; keep the rest usable.
                if (GetToggle(dependency.Binding)) continue;
                blockedBy = dependency.Label;
                return false;
            }
            return true;
        }

        private bool IsModified(Declaration declaration)
        {
            object value;
            if (!_overrides.TryGetValue(declaration.Binding, out value)) return false;
            if (string.Equals(declaration.Type, PlaybackBindingCatalog.TypeToggle, StringComparison.Ordinal))
                return value is bool && (bool)value != declaration.ToggleDefault;
            if (string.Equals(declaration.Type, PlaybackBindingCatalog.TypeChoice, StringComparison.Ordinal))
                return value is string &&
                       !string.Equals((string)value, declaration.ChoiceDefault, StringComparison.Ordinal);
            double number;
            return TryToDouble(value, out number) && Math.Abs(number - declaration.NumberDefault) > 1e-9;
        }

        // ------------------------------------------------------------------ mutation

        public void SetFeature(string id, bool value)
        {
            SetToggle(id, value);
        }

        public void SetToggle(string id, bool value)
        {
            Declaration declaration;
            if (!_byId.TryGetValue(id, out declaration)) return;
            if (GetToggle(declaration.Binding) == value) return;
            if (value == declaration.ToggleDefault) _overrides.Remove(declaration.Binding);
            else _overrides[declaration.Binding] = value;
            Raise(declaration.Binding);
        }

        public void SetNumber(string id, double value)
        {
            Declaration declaration;
            if (!_byId.TryGetValue(id, out declaration)) return;
            double clamped = Math.Max(declaration.Min, Math.Min(declaration.Max, value));
            // The slider and the text field hand us float-precision doubles; writing
            // 0.15000000596046448 into settings.json helps nobody.
            clamped = Math.Round(clamped, 4);
            if (Math.Abs(GetNumber(declaration.Binding) - clamped) <= 1e-9) return;
            if (Math.Abs(clamped - declaration.NumberDefault) <= 1e-9) _overrides.Remove(declaration.Binding);
            else _overrides[declaration.Binding] = clamped;
            Raise(declaration.Binding);
        }

        public void SetChoice(string id, string value)
        {
            Declaration declaration;
            if (!_byId.TryGetValue(id, out declaration) || !CanSelect(declaration.Choices, value)) return;
            if (string.Equals(GetChoice(declaration.Binding), value, StringComparison.Ordinal)) return;
            if (string.Equals(value, declaration.ChoiceDefault, StringComparison.Ordinal))
                _overrides.Remove(declaration.Binding);
            else
                _overrides[declaration.Binding] = value;
            Raise(declaration.Binding);
        }

        /// <summary>Removes this item's user override; the author default applies again.</summary>
        public void Restore(string id)
        {
            Declaration declaration;
            if (!_byId.TryGetValue(id, out declaration)) return;
            if (_overrides.Remove(declaration.Binding)) Raise(declaration.Binding);
        }

        public int RestoreGroup(string group)
        {
            var bindings = new List<string>();
            CollectRestore(_features, group, PlayerText.T("room.groupFeatures"), bindings);
            CollectRestore(_settings, group, PlayerText.T("room.groupSettings"), bindings);
            for (int i = 0; i < bindings.Count; i++) Raise(bindings[i]);
            return bindings.Count;
        }

        /// <summary>Restores every declared item; returns how many overrides were removed.</summary>
        public int RestoreAll()
        {
            var bindings = new List<string>(_overrides.Keys);
            _overrides.Clear();
            for (int i = 0; i < bindings.Count; i++) Raise(bindings[i]);
            return bindings.Count;
        }

        private void CollectRestore(List<Declaration> definitions, string group, string defaultGroup, List<string> bindings)
        {
            for (int i = 0; i < definitions.Count; i++)
            {
                Declaration declaration = definitions[i];
                if (!string.Equals(GroupLabel(declaration, defaultGroup), group, StringComparison.Ordinal)) continue;
                if (_overrides.Remove(declaration.Binding)) bindings.Add(declaration.Binding);
            }
        }

        private void Raise(string binding)
        {
            if (Changed != null) Changed(binding);
        }

        /// <summary>Snapshot for the pending settings file; values are bool, double or string.</summary>
        public Dictionary<string, object> Overrides()
        {
            return new Dictionary<string, object>(_overrides, StringComparer.Ordinal);
        }

        // ------------------------------------------------------------------ helpers

        private static bool CanSelect(List<AuthorChoice> choices, string value)
        {
            if (string.IsNullOrEmpty(value) || choices == null) return false;
            for (int i = 0; i < choices.Count; i++)
                if (string.Equals(choices[i].Id, value, StringComparison.Ordinal)) return true;
            return false;
        }

        private static bool Contains(string[] values, string candidate)
        {
            if (values == null || string.IsNullOrEmpty(candidate)) return false;
            for (int i = 0; i < values.Length; i++)
                if (string.Equals(values[i], candidate, StringComparison.Ordinal)) return true;
            return false;
        }

        private static bool TryToDouble(object value, out double result)
        {
            result = 0;
            if (value is double) { result = (double)value; return true; }
            if (value is float) { result = (float)value; return true; }
            if (value is long) { result = (long)value; return true; }
            if (value is int) { result = (int)value; return true; }
            if (value is decimal) { result = (double)(decimal)value; return true; }
            return false;
        }

        private void LogOnce(string message)
        {
            if (!_logged.Add(message)) return;
            Debug.LogWarning("[AIRoom] " + message);
        }

        /// <summary>Formats a number for the settings UI without trailing zeros.</summary>
        public static string FormatNumber(double value, string unit)
        {
            string text = value.ToString("0.##", CultureInfo.InvariantCulture);
            return string.IsNullOrEmpty(unit) ? text : text + unit;
        }
    }
}
