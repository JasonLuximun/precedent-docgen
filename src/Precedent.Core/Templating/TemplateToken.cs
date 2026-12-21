using System.Text.RegularExpressions;

namespace Precedent.Core.Templating;

public enum TokenKind
{
    Field,
    IfStart,
    UnlessStart,
    Else,
    BlockEnd,
    EachStart,
    EachEnd,
}

/// <summary>A parsed <c>{{ ... }}</c> token from a template.</summary>
public sealed record TemplateToken(TokenKind Kind, string Expression, IReadOnlyList<string> Filters, string Raw)
{
    public bool IsBlockMarker => Kind is TokenKind.IfStart or TokenKind.UnlessStart or TokenKind.Else or TokenKind.BlockEnd;
}

public static class TokenParser
{
    /// <summary>Matches <c>{{ body }}</c>. The body cannot contain braces.</summary>
    public static readonly Regex TokenRegex = new(@"\{\{(?<body>[^{}]+)\}\}", RegexOptions.Compiled);

    public static TemplateToken Parse(Match match) => Parse(match.Value, match.Groups["body"].Value);

    public static TemplateToken Parse(string raw, string body)
    {
        body = body.Trim();

        if (body.StartsWith("#if ", StringComparison.Ordinal))
            return new TemplateToken(TokenKind.IfStart, body[4..].Trim(), [], raw);
        if (body.StartsWith("#unless ", StringComparison.Ordinal))
            return new TemplateToken(TokenKind.UnlessStart, body[8..].Trim(), [], raw);
        if (body == "else")
            return new TemplateToken(TokenKind.Else, "", [], raw);
        if (body is "/if" or "/unless")
            return new TemplateToken(TokenKind.BlockEnd, "", [], raw);
        if (body.StartsWith("#each ", StringComparison.Ordinal))
            return new TemplateToken(TokenKind.EachStart, body[6..].Trim(), [], raw);
        if (body == "/each")
            return new TemplateToken(TokenKind.EachEnd, "", [], raw);

        var parts = body.Split('|');
        var expression = parts[0].Trim();
        var filters = parts.Skip(1).Select(p => p.Trim()).Where(p => p.Length > 0).ToArray();
        return new TemplateToken(TokenKind.Field, expression, filters, raw);
    }

    public static bool IsItemScoped(string expression) =>
        expression == "item" || expression == "@index" || expression.StartsWith("item.", StringComparison.Ordinal);
}
