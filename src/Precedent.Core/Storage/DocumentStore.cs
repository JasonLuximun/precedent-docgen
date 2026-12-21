namespace Precedent.Core.Storage;

/// <summary>Blob storage for templates, job inputs and generated documents (S3 in AWS, a folder locally).</summary>
public interface IDocumentStore
{
    Task<byte[]> GetAsync(string key, CancellationToken ct = default);
    Task PutAsync(string key, byte[] content, string contentType, CancellationToken ct = default);
    Task<bool> ExistsAsync(string key, CancellationToken ct = default);
}

public sealed class DocumentNotFoundException(string key) : Exception($"No document stored at '{key}'.")
{
    public string Key { get; } = key;
}

public static class ContentTypes
{
    public const string Docx = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
    public const string Json = "application/json";
}

/// <summary>Local-disk store for development, tests and the MCP server. Keys are '/'-separated relative paths.</summary>
public sealed class FileSystemDocumentStore : IDocumentStore
{
    private readonly string _root;

    public FileSystemDocumentStore(string root)
    {
        _root = Path.GetFullPath(root);
    }

    public async Task<byte[]> GetAsync(string key, CancellationToken ct = default)
    {
        var path = Resolve(key);
        if (!File.Exists(path)) throw new DocumentNotFoundException(key);
        return await File.ReadAllBytesAsync(path, ct);
    }

    public async Task PutAsync(string key, byte[] content, string contentType, CancellationToken ct = default)
    {
        var path = Resolve(key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, content, ct);
    }

    public Task<bool> ExistsAsync(string key, CancellationToken ct = default) => Task.FromResult(File.Exists(Resolve(key)));

    private string Resolve(string key)
    {
        var full = Path.GetFullPath(Path.Combine(_root, key.Replace('/', Path.DirectorySeparatorChar)));
        var rootWithSeparator = _root.EndsWith(Path.DirectorySeparatorChar) ? _root : _root + Path.DirectorySeparatorChar;
        if (!full.StartsWith(rootWithSeparator, StringComparison.Ordinal))
            throw new ArgumentException($"Key '{key}' escapes the storage root.", nameof(key));
        return full;
    }
}

/// <summary>Finds the repository root (the folder holding templates/catalog.json) for local runs.</summary>
public static class RepoLocator
{
    public static string FindRoot(string? start = null)
    {
        var dir = new DirectoryInfo(start ?? AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "templates", "catalog.json"))) return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not find templates/catalog.json above " + (start ?? AppContext.BaseDirectory));
    }
}
