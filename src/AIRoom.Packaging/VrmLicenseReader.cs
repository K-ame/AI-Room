using System;
using System.Collections.Generic;
using System.IO;

namespace AIRoom.Packaging
{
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
            try
            {
                string json;
                return GlbJson.TryExtract(bytes, out json) ? ReadMetadata(json) : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>Reads the license from a stream; the stream is not disposed and is read from its current position.</summary>
        public static ModelLicense TryRead(Stream stream)
        {
            if (stream == null) return null;
            try
            {
                using (var buffer = new MemoryStream())
                {
                    stream.CopyTo(buffer);
                    return TryRead(buffer.ToArray());
                }
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static ModelLicense ReadMetadata(string json)
        {
            var root = JsonLite.Parse(json) as Dictionary<string, object>;
            var extensions = Child(root, "extensions") as Dictionary<string, object>;
            if (extensions == null) return null;

            Dictionary<string, object> vrm1 = Child(Child(extensions, "VRMC_vrm"), "meta") as Dictionary<string, object>;
            Dictionary<string, object> vrm0 = Child(Child(extensions, "VRM"), "meta") as Dictionary<string, object>;
            Dictionary<string, object> meta = vrm1 ?? vrm0;
            if (meta == null) return null;

            return vrm1 != null ? ReadVrm1(meta) : ReadVrm0(meta);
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
