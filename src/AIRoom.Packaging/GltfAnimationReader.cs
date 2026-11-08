using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace AIRoom.Packaging
{
    /// <summary>
    /// One animation found in a glTF/GLB/VRM file: the editor-facing metadata used by the clip library
    /// (performance-layer.md section 8.1). Duration comes from the sampler input accessors' <c>max</c>,
    /// which the glTF 2.0 specification requires for animation inputs, so the binary chunk is never read.
    /// </summary>
    public sealed class GltfAnimationInfo
    {
        public string Name { get; set; }
        public double DurationS { get; set; }
        /// <summary>Target node names of translation/rotation/scale channels, in first-seen order.</summary>
        public List<string> Nodes { get; set; } = new List<string>();
        /// <summary>A specific, node/track-level reason the animation cannot be imported; null when usable.</summary>
        public string Error { get; set; }
    }

    /// <summary>Result of scanning one file. A file-level <see cref="Error"/> means the bytes are not glTF at all.</summary>
    public sealed class GltfAnimationScan
    {
        public string Error { get; set; }
        public List<GltfAnimationInfo> Animations { get; set; } = new List<GltfAnimationInfo>();
    }

    /// <summary>
    /// Reads animation metadata from the JSON document of a glTF 2.0 file (plain <c>.gltf</c>, or the JSON
    /// chunk of <c>.glb</c>/<c>.vrm</c>). Never loads meshes or buffers; never throws for bad input.
    /// A malformed animation is reported with its channel and node so import failures are never silent.
    /// </summary>
    public static class GltfAnimationReader
    {
        private static readonly HashSet<string> BonePaths = new HashSet<string>(StringComparer.Ordinal)
        {
            "translation", "rotation", "scale"
        };

        public static GltfAnimationScan TryRead(byte[] bytes)
        {
            var scan = new GltfAnimationScan();
            if (bytes == null || bytes.Length == 0)
            {
                scan.Error = "文件为空";
                return scan;
            }

            string json;
            if (GlbJson.HasGlbMagic(bytes))
            {
                if (!GlbJson.TryExtract(bytes, out json))
                {
                    scan.Error = "GLB 结构无效（缺少 glTF 2.0 JSON 块）";
                    return scan;
                }
            }
            else
            {
                json = Encoding.UTF8.GetString(bytes);
            }
            return TryReadJson(json);
        }

        public static GltfAnimationScan TryReadJson(string json)
        {
            var scan = new GltfAnimationScan();
            if (string.IsNullOrEmpty(json))
            {
                scan.Error = "文件为空";
                return scan;
            }
            if (json[0] == '﻿') json = json.Substring(1);

            Dictionary<string, object> root;
            try
            {
                root = JsonLite.Parse(json) as Dictionary<string, object>;
            }
            catch (FormatException ex)
            {
                scan.Error = "glTF JSON 解析失败：" + ex.Message;
                return scan;
            }
            if (root == null)
            {
                scan.Error = "glTF 根值不是对象";
                return scan;
            }

            var nodes = List(root, "nodes");
            var accessors = List(root, "accessors");
            var animations = List(root, "animations");
            if (animations == null) return scan; // a model without animations is not an error

            for (int index = 0; index < animations.Count; index++)
            {
                var animation = animations[index] as Dictionary<string, object>;
                string fallback = "animation_" + index.ToString(CultureInfo.InvariantCulture);
                if (animation == null)
                {
                    scan.Animations.Add(new GltfAnimationInfo
                    {
                        Name = fallback,
                        Error = "动画 " + fallback + " 不是对象"
                    });
                    continue;
                }

                string name = StringValue(animation, "name");
                if (string.IsNullOrWhiteSpace(name)) name = fallback;
                scan.Animations.Add(ReadAnimation(name, animation, nodes, accessors));
            }
            return scan;
        }

        private static GltfAnimationInfo ReadAnimation(string name, Dictionary<string, object> animation,
            List<object> nodes, List<object> accessors)
        {
            var info = new GltfAnimationInfo { Name = name };
            var channels = List(animation, "channels");
            var samplers = List(animation, "samplers");
            if (channels == null || channels.Count == 0)
            {
                info.Error = "动画 \"" + name + "\" 没有 channels";
                return info;
            }

            var nodesSeen = new HashSet<string>(StringComparer.Ordinal);
            var otherNodesSeen = new HashSet<string>(StringComparer.Ordinal);
            var otherNodes = new List<string>();
            var errors = new List<string>();
            double duration = 0;
            bool hasDuration = false;

            for (int i = 0; i < channels.Count; i++)
            {
                string where = "动画 \"" + name + "\" 的第 " + i.ToString(CultureInfo.InvariantCulture) + " 个通道";
                var channel = channels[i] as Dictionary<string, object>;
                if (channel == null)
                {
                    errors.Add(where + "不是对象");
                    continue;
                }

                var target = Dict(channel, "target");
                if (target == null)
                {
                    errors.Add(where + "没有 target");
                    continue;
                }

                int nodeIndex = IntValue(target, "node", -1);
                if (nodeIndex < 0)
                {
                    errors.Add(where + "没有 target.node");
                    continue;
                }
                if (nodes == null || nodeIndex >= nodes.Count)
                {
                    errors.Add(where + "引用的节点 " + nodeIndex.ToString(CultureInfo.InvariantCulture) + " 不存在");
                    continue;
                }

                string nodeName = NodeName(nodes, nodeIndex);
                where += "（节点 \"" + nodeName + "\"）";
                string path = StringValue(target, "path");
                if (path != null && BonePaths.Contains(path))
                {
                    if (nodesSeen.Add(nodeName)) info.Nodes.Add(nodeName);
                }
                else if (otherNodesSeen.Add(nodeName))
                {
                    otherNodes.Add(nodeName);
                }

                int samplerIndex = IntValue(channel, "sampler", -1);
                if (samplerIndex < 0 || samplers == null || samplerIndex >= samplers.Count)
                {
                    errors.Add(where + "引用的 sampler " + samplerIndex.ToString(CultureInfo.InvariantCulture) + " 不存在");
                    continue;
                }

                var sampler = Dict(samplers[samplerIndex]);
                int input = sampler == null ? -1 : IntValue(sampler, "input", -1);
                if (input < 0 || accessors == null || input >= accessors.Count)
                {
                    errors.Add(where + "的 sampler " + samplerIndex.ToString(CultureInfo.InvariantCulture) +
                               " 没有有效 input（accessor " + input.ToString(CultureInfo.InvariantCulture) + " 不存在）");
                    continue;
                }

                var accessor = Dict(accessors[input]);
                var max = accessor == null ? null : List(accessor, "max");
                double? time = max != null && max.Count > 0 ? max[0] as double? : null;
                if (!time.HasValue)
                {
                    errors.Add(where + "的输入 accessor " + input.ToString(CultureInfo.InvariantCulture) +
                               " 没有 max，无法计算时长");
                    continue;
                }

                if (!hasDuration || time.Value > duration) duration = time.Value;
                hasDuration = true;
            }

            // A morph-weight-only animation targets mesh nodes, not bones; still show what it touches.
            if (info.Nodes.Count == 0) info.Nodes.AddRange(otherNodes);
            info.DurationS = hasDuration ? Math.Max(0, duration) : 0;
            if (errors.Count > 0) info.Error = string.Join("；", errors);
            return info;
        }

        private static string NodeName(List<object> nodes, int index)
        {
            var node = nodes[index] as Dictionary<string, object>;
            string name = node == null ? null : StringValue(node, "name");
            return string.IsNullOrWhiteSpace(name)
                ? "node_" + index.ToString(CultureInfo.InvariantCulture)
                : name;
        }

        private static Dictionary<string, object> Dict(Dictionary<string, object> map, string key)
        {
            object value;
            return map != null && map.TryGetValue(key, out value) ? value as Dictionary<string, object> : null;
        }

        private static Dictionary<string, object> Dict(object value)
        {
            return value as Dictionary<string, object>;
        }

        private static List<object> List(Dictionary<string, object> map, string key)
        {
            object value;
            return map != null && map.TryGetValue(key, out value) ? value as List<object> : null;
        }

        private static string StringValue(Dictionary<string, object> map, string key)
        {
            object value;
            return map != null && map.TryGetValue(key, out value) ? value as string : null;
        }

        private static int IntValue(Dictionary<string, object> map, string key, int fallback)
        {
            object value;
            if (map == null || !map.TryGetValue(key, out value) || !(value is double)) return fallback;
            double number = (double)value;
            if (double.IsNaN(number) || double.IsInfinity(number) || number < int.MinValue || number > int.MaxValue)
                return fallback;
            return (int)number;
        }
    }
}
