using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;

namespace Precedent.Core.Templating;

public sealed record LoopSchema(string Path, IReadOnlyList<string> ItemFields);

/// <summary>What a template needs from the matter data. Used by the API, the MCP server and pre-flight checks.</summary>
public sealed record TemplateSchema(
    IReadOnlyList<string> Fields,
    IReadOnlyList<string> OptionalFields,
    IReadOnlyList<string> Conditions,
    IReadOnlyList<LoopSchema> Loops);

public static class TemplateInspector
{
    public static TemplateSchema Inspect(byte[] template)
    {
        using var stream = new MemoryStream(template, writable: false);
        using var document = WordprocessingDocument.Open(stream, false);
        var main = document.MainDocumentPart
                   ?? throw new TemplateFormatException("The template has no main document part.");

        var fields = new SortedSet<string>(StringComparer.Ordinal);
        var optional = new SortedSet<string>(StringComparer.Ordinal);
        var conditions = new SortedSet<string>(StringComparer.Ordinal);
        var loops = new List<LoopSchema>();

        foreach (var root in DocxTemplateEngine.EnumerateRoots(main))
        {
            foreach (var row in root.Descendants<TableRow>())
            {
                var tokens = Tokens(DocxTemplateEngine.GetText(row)).ToList();
                var each = tokens.FirstOrDefault(t => t.Kind == TokenKind.EachStart);
                if (each is null) continue;
                var itemFields = tokens
                    .Where(t => t.Kind == TokenKind.Field && t.Expression.StartsWith("item.", StringComparison.Ordinal))
                    .Select(t => t.Expression[5..])
                    .Distinct()
                    .ToList();
                loops.Add(new LoopSchema(each.Expression, itemFields));
            }

            foreach (var paragraph in root.Descendants<Paragraph>())
            {
                foreach (var token in Tokens(DocxTemplateEngine.GetText(paragraph)))
                {
                    switch (token.Kind)
                    {
                        case TokenKind.IfStart:
                        case TokenKind.UnlessStart:
                            conditions.Add(token.Expression);
                            break;
                        case TokenKind.Field when !TokenParser.IsItemScoped(token.Expression):
                            (ValueFormatter.HasDefault(token.Filters) ? optional : fields).Add(token.Expression);
                            break;
                    }
                }
            }
        }

        optional.ExceptWith(fields);
        return new TemplateSchema(fields.ToList(), optional.ToList(), conditions.ToList(), loops);
    }

    private static IEnumerable<TemplateToken> Tokens(string text) =>
        TokenParser.TokenRegex.Matches(text).Select(m => TokenParser.Parse(m));
}
