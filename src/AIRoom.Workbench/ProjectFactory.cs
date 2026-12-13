using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using AIRoom.Core;
using AIRoom.Packaging;

namespace AIRoom.Workbench;

/// <summary>Creates an empty editable project without inheriting a sample's identity or license.</summary>
public static class ProjectFactory
{
    private static readonly JsonSerializerOptions Format = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
        NewLine = "\n"
    };

    public static string Create(string directory, string id, string title, string author = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        if (id == null || !Regex.IsMatch(id, @"\A[a-z0-9](?:[a-z0-9._-]{0,62}[a-z0-9])?\z"))
            throw new ArgumentException("Use a package id of 1–64 lowercase letters, numbers, dots, underscores or hyphens with alphanumeric ends.");
        if (string.IsNullOrWhiteSpace(title) || title.Length > 80 || title.Any(char.IsControl))
            throw new ArgumentException("Provide a single-line title of 1–80 characters.");

        string target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        if (Directory.Exists(target) || File.Exists(target)) throw new IOException("The project path already exists.");
        string parent = Path.GetDirectoryName(target) ?? throw new ArgumentException("Invalid project directory.");
        string staging = Path.Combine(parent, ".airoom-new-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            Directory.CreateDirectory(Path.Combine(staging, "assets"));
            Write("manifest.airoom.json", new PackageManifest
            {
                Schema = "airoom.package/0.1", Id = id, Title = title, Version = "1.0.0",
                Kind = PackageKinds.Room, Rating = "everyone",
                Author = string.IsNullOrWhiteSpace(author) ? null : new AuthorInfo { Name = author },
                License = new LicenseInfo { Id = "NOASSERTION" },
                Entry = new EntryInfo { Room = "room.airoom.json" },
                Requires = new RequiresInfo { Airoom = ">=0.1.0", Schemas = { SceneSchemas.RoomV2, SceneSchemas.Scene } }
            });
            Write("room.airoom.json", new RoomDefinition
            {
                Schema = SceneSchemas.RoomV2, Id = id, Name = title,
                Cameras = { new CameraDef { Id = "main", Primary = true, FovDeg = 55,
                    Pos = new[] { 2f, 1.5f, 4f }, LookAt = new[] { 2f, 1f, 1f } } }
            });
            Write("scene.airoom.json", new SceneDefinition
            {
                Schema = SceneSchemas.Scene,
                Environment = new SceneEnvironment { AmbientColor = "#30394b", AmbientIntensity = .6f, Exposure = 1f }
            });
            Directory.Move(staging, target);
            return target;
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, true);
        }

        void Write<T>(string name, T data) => File.WriteAllText(Path.Combine(staging, name),
            JsonSerializer.Serialize(data, Format) + "\n");
    }
}
