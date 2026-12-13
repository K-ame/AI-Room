using System;
using System.Collections.Generic;
using System.IO;

namespace AIRoom.Packaging
{
    /// <summary>Model header and usable node bindings. This is not a mesh or animation validation.</summary>
    public sealed class VrmInfo
    {
        public string Format { get; internal set; }
        public ModelLicense License { get; internal set; }
        public IReadOnlyDictionary<string, int> Bones { get; internal set; }
        public IReadOnlyList<string> MissingBodyBones { get; internal set; }
    }

    /// <summary>
    /// Reads the license metadata a VRM author attached to their model (package-format.md section 7).
    /// Only the glTF JSON chunk of the GLB is parsed; meshes, textures and animations are never loaded.
    /// VRM 1.0 (<c>VRMC_vrm</c>) is preferred; VRM 0.x (<c>VRM</c>) is mapped onto the same fields.
    /// </summary>
    public static class VrmLicenseReader
    {
        /// <summary>
        /// Returns the license of a VRM GLB, or <c>null</c> when the bytes are not a GLB, the JSON chunk is
        /// malformed, or the file carries no VRM meta. Never throws for bad input.
        /// </summary>
        public static ModelLicense TryRead(byte[] bytes)
        {
            if (bytes == null) return null;
            using (var stream = new MemoryStream(bytes, false))
                return TryRead(stream);
        }

        /// <summary>The stream remains open. Reading starts at its current position.</summary>
        public static ModelLicense TryRead(Stream stream) => Inspect(stream)?.License;

        /// <summary>Read a VRM header without buffering textures or loading any external references.</summary>
        public static VrmInfo Inspect(Stream stream)
        {
            try
            {
                return GlbJson.TryExtract(stream, out string json) ? ReadMetadata(json) : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        // Common points used by body, reach and seating diagnostics in the editor.
        private static readonly string[] BodyBones =
        {
            "hips", "spine", "head",
            "leftUpperArm", "leftLowerArm", "leftHand", "rightUpperArm", "rightLowerArm", "rightHand",
            "leftUpperLeg", "leftLowerLeg", "leftFoot", "rightUpperLeg", "rightLowerLeg", "rightFoot"
        };

        private static readonly HashSet<string> KnownBones = BuildBoneNames();
        private static HashSet<string> BuildBoneNames()
        {
            var names = new HashSet<string>(BodyBones, StringComparer.Ordinal) { "chest", "upperChest", "neck", "jaw" };
            foreach (string side in new[] { "left", "right" })
            {
                foreach (string joint in new[] { "Eye", "Shoulder", "Toes", "ThumbMetacarpal" }) names.Add(side + joint);
                foreach (string finger in new[] { "Thumb", "Index", "Middle", "Ring", "Little" })
                    foreach (string part in new[] { "Proximal", "Intermediate", "Distal" })
                        names.Add(side + finger + part);
            }
            return names;
        }

        private static VrmInfo ReadMetadata(string json)
        {
            var root = JsonLite.Parse(json) as Dictionary<string, object>;
            var extensions = Child(root, "extensions") as Dictionary<string, object>;
            if (extensions == null) return null;

            Dictionary<string, object> vrm1 = Child(Child(extensions, "VRMC_vrm"), "meta") as Dictionary<string, object>;
            Dictionary<string, object> vrm0 = Child(Child(extensions, "VRM"), "meta") as Dictionary<string, object>;
            Dictionary<string, object> meta = vrm1 ?? vrm0;
            if (meta == null) return null;

            var vrm = Child(extensions, vrm1 != null ? "VRMC_vrm" : "VRM");
            var bindings = Child(Child(vrm, "humanoid"), "humanBones");
            int count = (Child(root, "nodes") as List<object>)?.Count ?? 0;
            var bones = new Dictionary<string, int>(StringComparer.Ordinal);
            var used = new HashSet<int>();
            void Bind(string name, object binding)
            {
                if (name == null || !KnownBones.Contains(name) || bones.ContainsKey(name)) return;
                if (Child(binding, "node") is double node && node >= 0 && node < count && node == (int)node &&
                    used.Add((int)node)) bones.Add(name, (int)node);
            }

            if (vrm1 != null && bindings is Dictionary<string, object> table)
                foreach (var entry in table) Bind(entry.Key, entry.Value);
            if (vrm0 != null && vrm1 == null && bindings is List<object> list)
                foreach (object item in list) Bind(Child(item, "bone") as string, item);
            var missing = new List<string>();
            foreach (string bone in BodyBones)
                if (!bones.ContainsKey(bone)) missing.Add(bone);
            return new VrmInfo
            {
                Format = vrm1 != null ? "1.0" : "0.x",
                License = vrm1 != null ? ReadVrm1(meta) : ReadVrm0(meta),
                Bones = bones,
                MissingBodyBones = missing
            };
        }

        /// <summary>VRM 1.0: fields map one-to-one onto <see cref="ModelLicense"/>.</summary>
        private static ModelLicense ReadVrm1(Dictionary<string, object> meta)
        {
            return new ModelLicense
            {
                Name = StringValue(meta, "name"),
                Authors = StringList(meta, "authors"),
                License = StringValue(meta, "licenseUrl"),
                AvatarPermission = StringValue(meta, "avatarPermission"),
                CommercialUsage = StringValue(meta, "commercialUsage"),
                AllowRedistribution = BoolValue(meta, "allowRedistribution"),
                AllowExcessivelyViolentUsage = BoolValue(meta, "allowExcessivelyViolentUsage"),
                AllowExcessivelySexualUsage = BoolValue(meta, "allowExcessivelySexualUsage"),
                CreditNotation = StringValue(meta, "creditNotation")
            };
        }

        /// <summary>
        /// VRM 0.x: title/author/licenseName and the Ussage (sic) enums are translated to the 1.0 vocabulary.
        /// 0.x has no redistribution flag, so <see cref="ModelLicense.AllowRedistribution"/> stays null and a
        /// distribution build refuses the model until the author edits the manifest.
        /// </summary>
        private static ModelLicense ReadVrm0(Dictionary<string, object> meta)
        {
            string author = StringValue(meta, "author");
            return new ModelLicense
            {
                Name = StringValue(meta, "title"),
                Authors = string.IsNullOrEmpty(author) ? null : new List<string> { author },
                License = StringValue(meta, "licenseName"),
                AvatarPermission = MapAllowedUser(StringValue(meta, "allowedUserName")),
                CommercialUsage = MapCommercialUsage(StringValue(meta, "commercialUssageName")),
                AllowRedistribution = null,
                AllowExcessivelyViolentUsage = MapAllow(StringValue(meta, "violentUssageName")),
                AllowExcessivelySexualUsage = MapAllow(StringValue(meta, "sexualUssageName")),
                CreditNotation = null
            };
        }

        private static string MapAllowedUser(string value)
        {
            if (string.Equals(value, "Everyone", StringComparison.OrdinalIgnoreCase)) return "everyone";
            if (string.Equals(value, "OnlyAuthor", StringComparison.OrdinalIgnoreCase)) return "onlyAuthor";
            if (string.Equals(value, "OnlyLicensed", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(value, "OnlySeparatelyLicensedPerson", StringComparison.OrdinalIgnoreCase))
                return "onlySeparatelyLicensedPerson";
            return value;
        }

        private static string MapCommercialUsage(string value)
        {
            if (string.Equals(value, "Allow", StringComparison.OrdinalIgnoreCase)) return "personalProfit";
            if (string.Equals(value, "Disallow", StringComparison.OrdinalIgnoreCase)) return "personalNonProfit";
            return value;
        }

        private static bool? MapAllow(string value)
        {
            if (string.Equals(value, "Allow", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(value, "Disallow", StringComparison.OrdinalIgnoreCase)) return false;
            return null;
        }

        private static object Child(object parent, string key)
        {
            var map = parent as Dictionary<string, object>;
            if (map == null) return null;
            object value;
            return map.TryGetValue(key, out value) ? value : null;
        }

        private static string StringValue(Dictionary<string, object> map, string key)
        {
            object value;
            return map.TryGetValue(key, out value) ? value as string : null;
        }

        private static bool? BoolValue(Dictionary<string, object> map, string key)
        {
            object value;
            if (!map.TryGetValue(key, out value)) return null;
            return value is bool ? (bool)value : (bool?)null;
        }

        private static List<string> StringList(Dictionary<string, object> map, string key)
        {
            var list = Child(map, key) as List<object>;
            if (list == null) return null;
            var result = new List<string>();
            foreach (object item in list)
            {
                var text = item as string;
                if (!string.IsNullOrEmpty(text)) result.Add(text);
            }
            return result.Count == 0 ? null : result;
        }

    }
}
