using System;
using System.Collections.Generic;
using UnityEngine;

namespace AIRoom.Unity
{
    /// <summary>
    /// Drives an avatar's named blend shapes directly when its VRM asset declares no expression
    /// groups.
    ///
    /// Some legacy VRM rips carry a complete TDA-style morph set as glTF target names
    /// (まばたき, あ, 笑い …) but leave blendShapeMaster empty. UniVRM then builds an expression
    /// proxy with zero clips, so every preset call is a silent no-op: the avatar never blinks,
    /// never speaks and never emotes, and nothing in the log says why. This rig binds the
    /// canonical AIRoom channels to those morph names. It is only built when the declared
    /// controller has nothing to drive, so avatars with a proper expression set keep using it.
    ///
    /// One channel can drive several shapes. The authored smiles on these models are mild on
    /// their own (笑い barely lifts the mouth), while the model also carries stronger shapes
    /// (にっこり, 口角上げ). Blending them makes a preset read at normal viewing distance.
    /// Repeated shapes are merged per frame by maximum, so an expression that opens the mouth
    /// and a speaking mouth never fight over the same shape.
    /// </summary>
    internal sealed class RawFaceRig
    {
        private struct Slot
        {
            public SkinnedMeshRenderer Renderer;
            public int Index;
            public float Applied;
        }

        private readonly struct Target
        {
            public readonly int Id;
            public readonly float Scale;

            public Target(int id, float scale)
            {
                Id = id;
                Scale = scale;
            }
        }

        // Channel name -> authored shapes and how much of the channel weight each receives.
        private readonly Dictionary<string, Target[]> _channels =
            new Dictionary<string, Target[]>(StringComparer.OrdinalIgnoreCase);

        // Every bound shape, keyed by a rig-local id.
        private readonly Dictionary<int, Slot> _slots = new Dictionary<int, Slot>();

        // Channel weights requested this frame, merged per shape by maximum.
        private readonly Dictionary<int, float> _frame = new Dictionary<int, float>(64);

        // Shape spellings in priority order: the authored Japanese TDA name first, then the
        // VRM/English spelling, so a model that ships both picks the artist's original. The
        // Japanese names are written as escapes because runtime code may not carry hardcoded
        // CJK text (X-I18N-03); they are asset identifiers, not user-visible copy.
        private static readonly Dictionary<string, (string Name, float Scale)[]> Aliases =
            new Dictionary<string, (string Name, float Scale)[]>(StringComparer.OrdinalIgnoreCase)
            {
                { "blink", new[] { ("\u307E\u3070\u305F\u304D", 1f), ("blink", 1f) } },
                { "a", new[] { ("\u3042", 1f), ("aa", 1f), ("a", 1f) } },
                { "o", new[] { ("\u304A", 1f), ("oh", 1f), ("o", 1f) } },
                { "happy", new[] { ("\u7B11\u3044", 1f), ("\u306B\u3063\u3053\u308A", 0.55f),
                                   ("\u306B\u3053\u308A", 0.4f), ("smile", 1f), ("joy", 1f) } },
                { "angry", new[] { ("\u6012\u308A", 1f), ("\u53E3\u89D2\u4E0B\u3052", 0.35f),
                                   ("angry", 1f) } },
                { "sad", new[] { ("\u56F0\u308B", 1f), ("\u60B2\u3057\u307F", 1f),
                                 ("sad", 1f), ("sorrow", 1f) } },
                { "relaxed", new[] { ("\u306A\u3054\u307F", 1f), ("\u306B\u3053\u308A", 0.45f),
                                     ("relaxed", 1f), ("fun", 1f) } },
                { "surprised", new[] { ("\u3073\u3063\u304F\u308A", 1f), ("\u3042", 0.5f),
                                       ("surprised", 1f) } },
                { "neutral", null }
            };

        /// <summary>
        /// Binds the avatar's morph names. Returns null when the avatar has no usable named
        /// shapes, so the caller can keep the old "facial motion disabled" path.
        /// </summary>
        public static RawFaceRig Build(GameObject avatar)
        {
            if (avatar == null) return null;

            // One slot per authored name. A name carried by several submeshes binds the first
            // renderer that ships it; merged imports expose everything on a single renderer.
            Dictionary<string, int> byName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            List<Slot> slots = new List<Slot>();
            foreach (SkinnedMeshRenderer renderer in avatar.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                Mesh mesh = renderer.sharedMesh;
                if (mesh == null) continue;
                for (int index = 0; index < mesh.blendShapeCount; index++)
                {
                    string name = mesh.GetBlendShapeName(index);
                    if (string.IsNullOrEmpty(name) || byName.ContainsKey(name)) continue;
                    byName[name] = slots.Count;
                    slots.Add(new Slot { Renderer = renderer, Index = index, Applied = 0f });
                }
            }
            if (byName.Count == 0)
            {
                Debug.Log("[AIRoom] raw face rig: the avatar declares no expressions and has no " +
                          "named blend shapes; facial motion stays off.");
                return null;
            }

            RawFaceRig rig = new RawFaceRig();
            for (int slot = 0; slot < slots.Count; slot++) rig._slots[slot] = slots[slot];

            foreach (KeyValuePair<string, (string Name, float Scale)[]> channel in Aliases)
            {
                if (channel.Value == null) continue; // neutral drives nothing
                List<Target> targets = new List<Target>(channel.Value.Length);
                foreach ((string name, float scale) in channel.Value)
                {
                    int id;
                    if (byName.TryGetValue(name, out id))
                        targets.Add(new Target(id, scale));
                }
                if (targets.Count > 0) rig._channels[channel.Key] = targets.ToArray();
            }

            // Custom expression names declared by a package (anything outside the presets) bind
            // by their authored morph name when the avatar happens to carry it.
            foreach (KeyValuePair<string, int> shape in byName)
                if (!rig._channels.ContainsKey(shape.Key))
                    rig._channels[shape.Key] = new[] { new Target(shape.Value, 1f) };

            Debug.Log("[AIRoom] raw face morphs: " + rig.Describe() +
                      " (" + byName.Count + " shapes on the avatar)");
            return rig;
        }

        /// <summary>Starts a frame; shapes not requested before <see cref="EndFrame"/> go back to 0.</summary>
        public void BeginFrame()
        {
            _frame.Clear();
        }

        public void Set(string channel, float weight01)
        {
            if (string.IsNullOrEmpty(channel)) return;
            Target[] targets;
            if (!_channels.TryGetValue(channel, out targets)) return;
            float weight = Mathf.Clamp01(weight01);
            foreach (Target target in targets)
            {
                float scaled = weight * target.Scale;
                float current;
                if (!_frame.TryGetValue(target.Id, out current) || scaled > current)
                    _frame[target.Id] = scaled;
            }
        }

        /// <summary>
        /// Writes this frame's weights and zeroes every shape that carried weight before but was
        /// not requested now, so an ended emote relaxes instead of sticking.
        /// </summary>
        public void EndFrame()
        {
            foreach (KeyValuePair<int, float> pair in _frame)
            {
                Slot slot = _slots[pair.Key];
                float weight = pair.Value * 100f;
                if (Mathf.Approximately(slot.Applied, weight)) continue;
                slot.Renderer.SetBlendShapeWeight(slot.Index, weight);
                slot.Applied = weight;
                _slots[pair.Key] = slot;
            }
            foreach (int id in new List<int>(_slots.Keys))
            {
                if (_frame.ContainsKey(id)) continue;
                Slot slot = _slots[id];
                if (slot.Applied <= 0.0001f) continue;
                slot.Renderer.SetBlendShapeWeight(slot.Index, 0f);
                slot.Applied = 0f;
                _slots[id] = slot;
            }
            _frame.Clear();
        }

        private string Describe()
        {
            string text = string.Empty;
            foreach (string channel in new[] { "blink", "a", "o", "happy", "angry", "sad", "relaxed", "surprised" })
            {
                Target[] targets;
                if (!_channels.TryGetValue(channel, out targets)) continue;
                string shapes = string.Empty;
                foreach (Target target in targets)
                {
                    Slot slot = _slots[target.Id];
                    Mesh mesh = slot.Renderer.sharedMesh;
                    string name = mesh != null ? mesh.GetBlendShapeName(slot.Index) : "?";
                    shapes += (shapes.Length > 0 ? "+" : "") + name +
                              (target.Scale < 0.999f ? "*" + target.Scale.ToString("0.00") : "");
                }
                text += (text.Length > 0 ? ", " : "") + channel + "=" + shapes;
            }
            return text.Length > 0 ? text : "none";
        }
    }
}
