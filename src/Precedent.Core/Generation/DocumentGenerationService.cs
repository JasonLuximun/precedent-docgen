using System.Text.Json;
using System.Text.Json.Nodes;
using Precedent.Core.Rules;
using Precedent.Core.Storage;
using Precedent.Core.Templating;

namespace Precedent.Core.Generation;

public sealed record GeneratedDocument(string TemplateId, string FileName, byte[] Content);

public sealed record ValidationReport(string TemplateId, IReadOnlyList<string> RuleErrors, IReadOnlyList<string> MissingFields)
{
    public bool IsValid => RuleErrors.Count == 0 && MissingFields.Count == 0;
}

/// <summary>
/// One entry point for every caller (sync API, SQS worker, MCP tool):
/// look up template -> copy matter -> run the template's rules -> merge -> name the file.
/// </summary>
public sealed class DocumentGenerationService(
    ITemplateCatalog catalog,
    IDocumentStore store,
    ITemplateEngine engine,
    IEnumerable<IMatterEnricher> enrichers)
{
    public static readonly JsonNodeOptions NodeOptions = new() { PropertyNameCaseInsensitive = true };

    private readonly Dictionary<string, IMatterEnricher> _enrichers =
        enrichers.ToDictionary(e => e.Name, StringComparer.OrdinalIgnoreCase);

    public static JsonObject ParseMatter(string json) =>
        JsonNode.Parse(json, NodeOptions) as JsonObject
        ?? throw new MatterValidationException(["The matter must be a JSON object."]);

    public async Task<GeneratedDocument> GenerateAsync(string templateId, JsonObject matter, CancellationToken ct = default)
    {
        var descriptor = Describe(templateId);
        var data = Normalise(matter);

        var ruleErrors = RunEnrichers(descriptor, data);
        if (ruleErrors.Count > 0) throw new MatterValidationException(ruleErrors);

        var template = await store.GetAsync(descriptor.StorageKey, ct);
        var result = engine.Generate(template, data, GenerationOptions.Default);
        return new GeneratedDocument(descriptor.Id, BuildFileName(descriptor, data), result.Content);
    }

    /// <summary>Dry run: reports rule errors and missing fields without throwing or storing anything.</summary>
    public async Task<ValidationReport> ValidateAsync(string templateId, JsonObject matter, CancellationToken ct = default)
    {
        var descriptor = Describe(templateId);
        var data = Normalise(matter);
        var ruleErrors = RunEnrichers(descriptor, data);
        var template = await store.GetAsync(descriptor.StorageKey, ct);

        IReadOnlyList<string> missing;
        try
        {
            missing = engine.Generate(template, data, GenerationOptions.Lenient).MissingFields;
        }
        catch (TemplateFormatException ex)
        {
            return new ValidationReport(descriptor.Id, [.. ruleErrors, .. ex.Errors], []);
        }

        return new ValidationReport(descriptor.Id, ruleErrors, missing);
    }

    public TemplateDescriptor Describe(string templateId) =>
        catalog.TryGet(templateId, out var descriptor) ? descriptor : throw new TemplateNotFoundException(templateId);

    /// <summary>Deep-copies the input through a case-insensitive parse, so callers can send camelCase or PascalCase.</summary>
    private static JsonObject Normalise(JsonObject matter) => ParseMatter(matter.ToJsonString());

    private List<string> RunEnrichers(TemplateDescriptor descriptor, JsonObject data)
    {
        var errors = new List<string>();
        foreach (var name in descriptor.Enrichers)
        {
            if (!_enrichers.TryGetValue(name, out var enricher))
                throw new InvalidOperationException($"Template '{descriptor.Id}' uses unknown rule '{name}'.");
            errors.AddRange(enricher.Enrich(data));
        }
        return errors;
    }

    private static string BuildFileName(TemplateDescriptor descriptor, JsonObject data)
    {
        var resolver = new ValueResolver(data);
        var name = TokenParser.TokenRegex.Replace(descriptor.OutputFileName, m =>
        {
            var token = TokenParser.Parse(m);
            return resolver.TryResolve(token.Expression, out var node) ? ValueFormatter.Format(node, token.Filters) : "";
        });

        var invalid = Path.GetInvalidFileNameChars().Concat(new[] { '/', '\\', ':', '*', '?', '"', '<', '>', '|' }).ToHashSet();
        var safe = new string(name.Select(c => invalid.Contains(c) ? '-' : c).ToArray()).Trim();
        if (safe.Length == 0) safe = descriptor.Id;
        if (!safe.EndsWith(".docx", StringComparison.OrdinalIgnoreCase)) safe += ".docx";
        return safe.Length > 150 ? safe[..145] + ".docx" : safe;
    }
}
