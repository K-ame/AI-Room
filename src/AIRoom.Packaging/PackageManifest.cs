using System.Collections.Generic;

namespace AIRoom.Packaging
{
    public static class PackageKinds
    {
        public const string Room = "room";
        public const string Body = "body";
        public const string Bundle = "bundle";
    }

    /// <summary>manifest.airoom.json (docs/spec/package-format.md section 4). Pure data.</summary>
    public class PackageManifest
    {
        public string Schema { get; set; }
        public string Id { get; set; }
        public string Version { get; set; }
        public string Kind { get; set; }
        public string Title { get; set; }
        public string Description { get; set; }
        public AuthorInfo Author { get; set; }
        public LicenseInfo License { get; set; }
        public string Rating { get; set; }
        public List<string> Tags { get; set; } = new List<string>();
        public RequiresInfo Requires { get; set; }
        public EntryInfo Entry { get; set; }
        public List<PackageFile> Files { get; set; } = new List<PackageFile>();
        public List<ModelLicense> Models { get; set; } = new List<ModelLicense>();
        public string Created { get; set; }
        public string Generator { get; set; }
    }

    public class AuthorInfo
    {
        public string Name { get; set; }
        public string Url { get; set; }
    }

    public class LicenseInfo
    {
        /// <summary>An SPDX identifier, or "custom" (then Url is required).</summary>
        public string Id { get; set; }
        public string Url { get; set; }
    }

    public class RequiresInfo
    {
        public string Airoom { get; set; }
        public List<string> Schemas { get; set; } = new List<string>();
    }

    public class EntryInfo
    {
        public string Room { get; set; }
        public string Body { get; set; }
    }

    public class PackageFile
    {
        public string Path { get; set; }
        /// <summary>Lowercase hexadecimal SHA-256.</summary>
        public string Sha256 { get; set; }
        public long Size { get; set; }
    }

    /// <summary>License metadata copied from a VRM model (package-format.md section 7).</summary>
    public class ModelLicense
    {
        public string Path { get; set; }
        public string Name { get; set; }
        public List<string> Authors { get; set; }
        public string License { get; set; }
        public string AvatarPermission { get; set; }
        public string CommercialUsage { get; set; }
        public bool? AllowRedistribution { get; set; }
        public bool? AllowExcessivelyViolentUsage { get; set; }
        public bool? AllowExcessivelySexualUsage { get; set; }
        public string CreditNotation { get; set; }
    }
}
