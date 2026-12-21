using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace Precedent.Core.Generation;

/// <param name="Id">Stable identifier used by the API, jobs and MCP tools.</param>
/// <param name="File">Template file name under templates/ in the document store.</param>
/// <param name="Enrichers">Business rules to run before merge, by name.</param>
/// <param name="Source">Where the precedent text comes from, and its licence.</param>
/// <param name="OutputFileName">File name pattern; may contain merge fields.</param>
public sealed record TemplateDescriptor(
    string Id,
    string Name,
    string Description,
    string File,
    IReadOnlyList<string> Enrichers,
    string Source,
    string OutputFileName)
{
    public string StorageKey => $"templates/{File}";
}

public interface ITemplateCatalog
{
    IReadOnlyList<TemplateDescriptor> GetAll();
    bool TryGet(string id, [NotNullWhen(true)] out TemplateDescriptor? descriptor);
}

public sealed class JsonTemplateCatalog : ITemplateCatalog
{
    public const string StorageKey = "templates/catalog.json";

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    private readonly Dictionary<string, TemplateDescriptor> _byId;

    public JsonTemplateCatalog(IEnumerable<TemplateDescriptor> templates)
    {
        _byId = templates.ToDictionary(t => t.Id, StringComparer.OrdinalIgnoreCase);
    }

    public static JsonTemplateCatalog Parse(ReadOnlySpan<byte> utf8Json)
    {
        var templates = JsonSerializer.Deserialize<List<TemplateDescriptor>>(utf8Json, Options)
                        ?? throw new InvalidDataException("Template catalog is empty.");
        return new JsonTemplateCatalog(templates);
    }

    public IReadOnlyList<TemplateDescriptor> GetAll() => _byId.Values.OrderBy(t => t.Id, StringComparer.Ordinal).ToList();

    public bool TryGet(string id, [NotNullWhen(true)] out TemplateDescriptor? descriptor) =>
        _byId.TryGetValue(id, out descriptor);
}
