using AIRoom.Packaging;

namespace AIRoom.Workbench;

public sealed record SourceEntry(string Source, string Kind, long? Bytes, VrmInfo Header = null, string Issue = null);
public sealed record SourcePage(IReadOnlyList<SourceEntry> Entries, int? NextOffset);

/// <summary>Read-only, explicitly configured source library. Never expose general filesystem access to a tool.</summary>
public sealed class AssetSources
{
    private readonly string _root;
    private const int PageSize = 100;

    public AssetSources(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        _root = Path.GetFullPath(root);
        if (!Directory.Exists(_root)) throw new DirectoryNotFoundException("The source library does not exist.");
        CheckDirectory(_root);
    }

    public SourcePage Browse(string folder = null, int offset = 0)
    {
        if (offset < 0) throw new ArgumentException("Use a nonnegative offset.");
        string path = string.IsNullOrEmpty(folder) ? _root : ResolveChild(_root, folder);
        CheckDirectory(path);
        var entries = new List<SourceEntry>();
        foreach (var item in new DirectoryInfo(path).EnumerateFileSystemInfos())
        {
            if ((item.Attributes & (FileAttributes.Hidden | FileAttributes.ReparsePoint | FileAttributes.System)) != 0 ||
                !PlainName(item.Name) || item.Name.StartsWith('.')) continue;
            string source = string.IsNullOrEmpty(folder) ? item.Name : folder + "/" + item.Name;
            if (item is DirectoryInfo) entries.Add(new(source, "folder", null));
            else if (item is FileInfo file && Supported(item.Name)) entries.Add(new(source, Kind(item.Name), file.Length));
        }
        var page = entries.OrderBy(x => x.Kind != "folder").ThenBy(x => x.Source, StringComparer.Ordinal)
            .Skip(offset).Take(PageSize).ToList();
        return new SourcePage(page, entries.Count - offset > PageSize ? offset + PageSize : null);
    }

    public SourceEntry Describe(string source)
    {
        var file = FileFor(source);
        string kind = Kind(source);
        string issue = file.Length > Limit(source) ? "asset_too_large" : null;
        VrmInfo header = null;
        if (kind == "vrm" && issue == null)
        {
            using var stream = file.OpenRead();
            header = VrmLicenseReader.Inspect(stream);
            if (header == null) issue = "invalid_vrm";
        }
        return new(source, kind, file.Length, header, issue);
    }

    public StagedAsset Stage(string project, string source, string name = null)
    {
        var file = FileFor(source);
        name ??= file.Name;
        if (!PlainName(name) || Kind(name) != Kind(file.Name))
            throw new ArgumentException("Use a single destination file name with the same extension.");
        if (file.Length > Limit(source)) throw new InvalidDataException("The asset exceeds the project file limit.");
        if (!File.Exists(Path.Combine(project, "manifest.airoom.json")))
            throw new ArgumentException("Open or create the project first.");
        string folder = Path.GetFullPath(project);
        CheckDirectory(folder);
        foreach (string part in new[] { ".airoom-editor", "inbox" })
        {
            folder = Path.Combine(folder, part);
            Directory.CreateDirectory(folder);
            CheckDirectory(folder);
        }
        string path = Path.Combine(folder, Guid.NewGuid().ToString("N") + file.Extension);
        var stage = new StagedAsset(path, name);
        try
        {
            File.Copy(file.FullName, path, false);
            return stage;
        }
        catch { stage.Dispose(); throw; }
    }

    private FileInfo FileFor(string source)
    {
        if (string.IsNullOrWhiteSpace(source) || !Supported(source))
            throw new ArgumentException("Choose a supported relative model or audio path.");
        string path = ResolveChild(_root, source);
        var file = new FileInfo(path);
        if (!file.Exists || (file.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0)
            throw new ArgumentException("Choose a regular file from the source library.");
        return file;
    }

    internal static string ResolveChild(string root, string relative)
    {
        CheckDirectory(root);
        string path = root;
        foreach (string component in relative.Split('/'))
        {
            if (!PlainName(component)) throw new ArgumentException("Use a relative path without parent segments.");
            path = Path.Combine(path, component);
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new ArgumentException("Linked source paths are not supported.");
        }
        return path;
    }

    private static void CheckDirectory(string path)
    {
        if (!Directory.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new ArgumentException("Expected an unlinked directory.");
    }

    internal static bool PlainName(string name) => !string.IsNullOrWhiteSpace(name) &&
        !name.EndsWith('.') && !name.EndsWith(' ') && name.IndexOfAny(['/', '\\', ':']) < 0 &&
        name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
    private static string Kind(string path) => Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
    public static bool Supported(string path) => !string.IsNullOrWhiteSpace(path) &&
        Kind(path) is "glb" or "gltf" or "vrm" or "ogg" or "wav";
    private static long Limit(string path) => Kind(path) is "wav" or "ogg"
        ? new PackageLimits().MaxAudioFileBytes : new PackageLimits().MaxFileBytes;
}

public sealed class StagedAsset : IDisposable
{
    private readonly string _path;
    internal StagedAsset(string path, string name) { _path = path; Name = name; }
    public string Name { get; }
    public string Inbox => Path.GetFileName(_path);
    public void Dispose()
    {
        try { File.Delete(_path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
