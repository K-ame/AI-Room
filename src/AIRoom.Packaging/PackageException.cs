using System;
using System.Collections.Generic;
using System.IO;

namespace AIRoom.Packaging
{
    /// <summary>A controlled failure while opening, installing or importing a package. Code is a PackageIssueCodes value.</summary>
    public class PackageException : Exception
    {
        public string Code { get; }
        public IReadOnlyList<PackageIssue> Issues { get; }

        public PackageException(string code, string message) : base(message)
        {
            Code = code;
            Issues = new List<PackageIssue>();
        }

        public PackageException(string code, string message, IReadOnlyList<PackageIssue> issues) : base(message)
        {
            Code = code;
            Issues = issues ?? new List<PackageIssue>();
        }

        public PackageException(string code, string message, Exception inner) : base(message, inner)
        {
            Code = code;
            Issues = new List<PackageIssue>();
        }
    }

    /// <summary>Export failed; Issues carries the validator findings that stopped it (empty for builder-only failures).</summary>
    public sealed class PackageBuildException : Exception
    {
        public IReadOnlyList<PackageIssue> Issues { get; }

        public PackageBuildException(string message, IReadOnlyList<PackageIssue> issues = null) : base(message)
        {
            Issues = issues ?? new List<PackageIssue>();
        }

        public PackageBuildException(string message, Exception inner) : base(message, inner)
        {
            Issues = new List<PackageIssue>();
        }
    }
}
