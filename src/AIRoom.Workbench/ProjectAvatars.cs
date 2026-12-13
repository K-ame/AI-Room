using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using AIRoom.Packaging;

namespace AIRoom.Workbench;

public sealed record AvatarEntry(string Asset, ModelLicense License, VrmInfo Header, IReadOnlyList<PackageIssue> Issues)
{
    public bool Available => Header != null;
    public string Name => string.IsNullOrWhiteSpace(License.Name) ? Path.GetFileNameWithoutExtension(Asset) : License.Name;
}

public sealed record AvatarInventory(string Active, IReadOnlyList<AvatarEntry> Models)
{
    public bool HasIssues => Models.Any(model => model.Issues.Count != 0);
    public AvatarEntry Get(string asset) => Models.FirstOrDefault(m => !string.IsNullOrWhiteSpace(asset) && m.Asset == asset)
        ?? throw new ArgumentException("Choose a VRM path listed in the project.");
}

/// <summary>One library per editor session. The player loads the first present VRM in manifest order.</summary>
public sealed class ProjectAvatars(string directory)
{
    private const string Fallback = "assets/avatar.vrm";
    private readonly string _manifest = Path.Combine(directory, "manifest.airoom.json");
    private readonly string _credits = Path.Combine(directory, "CREDITS.md");
    private readonly Dictionary<string, (long Size, DateTime Stamp, VrmInfo Info)> _headers = new();
    private static readonly JsonSerializerOptions Format = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        AllowDuplicateProperties = false, WriteIndented = true, NewLine = "\n"
    };

    public AvatarInventory Inspect()
    {
        var entries = new List<AvatarEntry>();
        var models = File.Exists(_manifest) ? OpenManifest().Models : new JsonArray();
        string active = null;
        string credits = models.Count == 0 || !File.Exists(_credits) ? null : ReadText(_credits);
        foreach (var item in models)
        {
            var license = item?.Deserialize<ModelLicense>(Format);
            if (license == null) continue;
            var issues = PackageBuilder.ModelIssues(new[] { license }, credits).ToList();
            string path = Resolve(license.Path);
            VrmInfo header = null;
            if (path == null || !File.Exists(path))
                issues.Add(Issue(PackageIssueCodes.ModelNotListed, license.Path, "Missing or invalid VRM path."));
            else
            {
                active ??= license.Path;
                header = InspectFile(path);
                if (header == null) issues.Add(Issue("invalid_vrm", license.Path, "Unrecognized VRM header."));
            }
            entries.Add(new AvatarEntry(license.Path, license, header, issues));
        }

        string fallback = Resolve(Fallback);
        if (active == null && fallback != null && File.Exists(fallback))
        {
            active = Fallback;
            var info = InspectFile(fallback);
            entries.Add(new AvatarEntry(Fallback, info?.License ?? new ModelLicense(), info,
                new[] { Issue(PackageIssueCodes.ModelNotListed, Fallback, "Select the legacy avatar to record its metadata.") }));
        }
        return new AvatarInventory(active, entries);
    }

    public byte[] ReadThumbnail(string asset)
    {
        string path = Resolve(asset);
        if (path == null || !File.Exists(path)) return null;
        var header = InspectFile(path);
        if (header?.HasThumbnail != true) return null;
        using var input = File.OpenRead(path);
        return header.ReadThumbnail(input);
    }

    public bool Select(string asset)
    {
        var entry = Inspect().Get(asset);
        if (entry.Header == null) throw new InvalidDataException("A readable VRM header is required.");
        var (root, models) = OpenManifest();
        int index = Index(models, asset);
        if (index == 0) return false;
        JsonNode model;
        if (index >= 0)
        {
            model = models[index];
            models.RemoveAt(index);
        }
        else model = Encode(entry.Header, asset);
        models.Insert(0, model);
        Write(_manifest, root.ToJsonString(Format) + "\n");
        return true;
    }

    /// <summary>Append only the recorded name and authors. Existing attribution and license flags stay intact.</summary>
    public bool Credit(string asset)
    {
        var model = Inspect().Get(asset);
        if (!model.Issues.Any(issue => issue.Code == PackageIssueCodes.CreditsMissing)) return false;
        var names = new[] { model.License.Name }.Concat(model.License.Authors ?? new())
            .Where(name => !string.IsNullOrWhiteSpace(name)).Distinct().ToList();
        if (names.Count == 0 || names.Any(name => name.Any(char.IsControl)))
            throw new InvalidDataException("The model does not supply a usable name or author.");
        string text = File.Exists(_credits) ? ReadText(_credits) : "# Credits\n";
        // An indented Markdown code block treats markup supplied by a model as plain text.
        Write(_credits, text + "\n\n    " + string.Join(" · ", names) + "\n");
        return true;
    }

    public void Import(string source, string asset, bool overwrite)
    {
        string target = Resolve(asset) ?? throw new ArgumentException("Choose a project-relative .vrm file under assets/.");
        if (!asset.StartsWith("assets/", StringComparison.Ordinal))
            throw new ArgumentException("Choose a project-relative .vrm file under assets/.");
        bool same = string.Equals(Path.GetFullPath(source), Path.GetFullPath(target),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        bool replace = File.Exists(target) && !same;
        if (replace && !overwrite) throw new IOException("Asset already exists: " + asset);
        if (new FileInfo(source).Length > new PackageLimits().MaxFileBytes)
            throw new InvalidDataException("The model exceeds the package file limit.");
        var (root, models) = OpenManifest();
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        string temp = target + ".tmp-" + Guid.NewGuid().ToString("N");
        string backup = temp + ".bak";
        try
        {
            if (!same) File.Copy(source, temp, false);
            var header = ReadHeader(same ? source : temp) ?? throw new InvalidDataException("Invalid or missing VRM metadata.");
            int index = Index(models, asset);
            if (index < 0) models.Add(Encode(header, asset));
            else models[index] = Encode(header, asset);
            string manifest = root.ToJsonString(Format) + "\n";

            if (replace) File.Replace(temp, target, backup);
            else if (!same) File.Move(temp, target);
            try { Write(_manifest, manifest); }
            catch
            {
                if (replace) File.Move(backup, target, true);
                else if (!same) File.Delete(target);
                throw;
            }
            _headers.Remove(target);
            if (replace) Cleanup(backup);
        }
        finally { Cleanup(temp); }
    }

    private (JsonObject Root, JsonArray Models) OpenManifest()
    {
        var root = JsonNode.Parse(ReadText(_manifest)) as JsonObject
            ?? throw new InvalidDataException("Expected a project manifest.");
        root["models"] ??= new JsonArray();
        var models = root["models"] as JsonArray ?? throw new InvalidDataException("Expected a list of models.");
        return (root, models);
    }

    private static JsonNode Encode(VrmInfo header, string asset)
    {
        var entry = JsonSerializer.SerializeToNode(header.License, Format)!;
        entry["path"] = asset;
        return entry;
    }

    private static int Index(JsonArray models, string asset)
    {
        for (int i = 0; i < models.Count; i++)
            if (string.Equals(models[i]?["path"]?.GetValue<string>(), asset,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) return i;
        return -1;
    }

    private static PackageIssue Issue(string code, string path, string message) =>
        new() { Code = code, Path = path, Message = message };

    private VrmInfo InspectFile(string path)
    {
        var file = new FileInfo(path);
        if (_headers.TryGetValue(path, out var cached) && cached.Size == file.Length && cached.Stamp == file.LastWriteTimeUtc)
            return cached.Info;
        var info = ReadHeader(path);
        _headers[path] = (file.Length, file.LastWriteTimeUtc, info);
        return info;
    }

    private static VrmInfo ReadHeader(string path)
    {
        using var stream = File.OpenRead(path);
        return VrmLicenseReader.Inspect(stream);
    }

    private string Resolve(string asset)
    {
        if (string.IsNullOrEmpty(asset) || !asset.EndsWith(".vrm", StringComparison.OrdinalIgnoreCase) ||
            asset.Contains('\\') || asset.Contains(':')) return null;
        string path = directory;
        foreach (string part in asset.Split('/'))
        {
            if (part is "" or "." or ".." || part.EndsWith(' ') || part.EndsWith('.') ||
                part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return null;
            path = Path.Combine(path, part);
            if ((File.Exists(path) || Directory.Exists(path)) &&
                (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return null;
        }
        return path;
    }

    private static string ReadText(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Linked project metadata is not supported.");
        return File.ReadAllText(path, new UTF8Encoding(false, true));
    }

    private static void Write(string path, string text)
    {
        string temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temp, text);
            File.Move(temp, path, true);
        }
        finally { Cleanup(temp); }
    }

    private static void Cleanup(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
