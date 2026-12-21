namespace Precedent.Core.Templating;

/// <summary>
/// Base for failures caused by the template or the matter data. Retrying will not fix these,
/// so queue consumers mark the job failed instead of retrying.
/// </summary>
public abstract class DocumentGenerationException : Exception
{
    protected DocumentGenerationException(string message, IReadOnlyList<string> errors) : base(message)
    {
        Errors = errors;
    }

    public IReadOnlyList<string> Errors { get; }
}

/// <summary>The template itself is malformed (unbalanced blocks, unknown filter, stray marker).</summary>
public sealed class TemplateFormatException : DocumentGenerationException
{
    public TemplateFormatException(string message) : base(message, [message]) { }
}

/// <summary>The matter data does not supply every field the template needs.</summary>
public sealed class TemplateValidationException : DocumentGenerationException
{
    public TemplateValidationException(IReadOnlyList<string> missingFields)
        : base($"Missing fields: {string.Join(", ", missingFields)}", missingFields.Select(f => $"Missing field: {f}").ToList())
    {
        MissingFields = missingFields;
    }

    public IReadOnlyList<string> MissingFields { get; }
}

/// <summary>Business-rule validation failed (for example an ABN fails its checksum).</summary>
public sealed class MatterValidationException : DocumentGenerationException
{
    public MatterValidationException(IReadOnlyList<string> errors)
        : base($"Matter data is invalid: {string.Join("; ", errors)}", errors) { }
}

public sealed class TemplateNotFoundException : DocumentGenerationException
{
    public TemplateNotFoundException(string templateId)
        : base($"Template '{templateId}' was not found.", [$"Unknown template: {templateId}"]) { }
}
