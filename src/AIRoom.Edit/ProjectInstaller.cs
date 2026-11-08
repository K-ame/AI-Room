using System;
using System.Collections.Generic;
using System.IO;
using AIRoom.Packaging;

namespace AIRoom.Edit
{
    /// <summary>The outcome of one install, shaped for the CLI's JSON output.</summary>
    public sealed class ProjectInstallResult
    {
        public const string SchemaId = "airoom.edit-install/0.1";

        public string Schema { get; set; } = SchemaId;
        public bool Ok { get; set; }
        public string Error { get; set; }
        public string Message { get; set; }
        public string Id { get; set; }
        public string Version { get; set; }
        public string Title { get; set; }
        /// <summary>Installed directory: {library}/{id}/{version}/.</summary>
        public string Path { get; set; }
        public List<PackageIssue> Issues { get; set; } = new List<PackageIssue>();
    }

    /// <summary>
    /// Installs one .airoom into the local library through <see cref="PackageLibrary.Install"/>.
    /// The same validation the shell uses runs first; a failed install leaves no partial package.
    /// </summary>
    public static class ProjectInstaller
    {
        public static ProjectInstallResult Install(string packagePath, string libraryRoot = null)
        {
            if (string.IsNullOrWhiteSpace(packagePath))
                return Failure("package_missing", "a package path is required");

            string full;
            try
            {
                full = Path.GetFullPath(packagePath);
            }
            catch (Exception ex)
            {
                return Failure("package_missing", ex.Message);
            }
            if (!File.Exists(full))
                return Failure("package_missing", "package does not exist: " + packagePath);

            string root = string.IsNullOrWhiteSpace(libraryRoot) ? EditPaths.LibraryRoot : Path.GetFullPath(libraryRoot);
            try
            {
                var library = new PackageLibrary(root, new EditJsonCodec());
                LibraryEntry entry = library.Install(full);
                return new ProjectInstallResult
                {
                    Ok = true,
                    Id = entry.Id,
                    Version = entry.Version,
                    Title = entry.Title,
                    Path = Path.Combine(root, entry.Id, entry.Version)
                };
            }
            catch (PackageException ex)
            {
                var result = Failure(ex.Code, ex.Message);
                result.Issues = new List<PackageIssue>(ex.Issues);
                return result;
            }
            catch (Exception ex)
            {
                return Failure("install_failed", "could not install the package: " + ex.Message);
            }
        }

        private static ProjectInstallResult Failure(string error, string message)
        {
            return new ProjectInstallResult { Ok = false, Error = error, Message = message };
        }
    }
}
