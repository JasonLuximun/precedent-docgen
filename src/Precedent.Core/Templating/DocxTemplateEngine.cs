using System.Text;
using System.Text.Json.Nodes;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;

namespace Precedent.Core.Templating;

public sealed record GenerationOptions(bool Strict = true, string MissingPlaceholder = "[MISSING: {0}]")
{
    public static GenerationOptions Default { get; } = new();
    public static GenerationOptions Lenient { get; } = new(Strict: false);
}

public sealed record GenerationResult(byte[] Content, IReadOnlyList<string> MissingFields);

public interface ITemplateEngine
{
    GenerationResult Generate(byte[] template, JsonNode data, GenerationOptions? options = null);
}

/// <summary>
/// Server-side .docx generation with the Open XML SDK. Three passes over the body, headers and footers:
/// <list type="number">
/// <item>Conditional blocks: paragraphs holding only <c>{{#if X}}</c> / <c>{{else}}</c> / <c>{{/if}}</c>.</item>
/// <item>Merge fields: <c>{{Path | filter}}</c>, even when Word has split the token across several runs.</item>
/// <item>Repeating table rows: a row containing <c>{{#each Path}}</c> is cloned once per array element.</item>
/// </list>
/// </summary>
public sealed class DocxTemplateEngine : ITemplateEngine
{
    public GenerationResult Generate(byte[] template, JsonNode data, GenerationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(data);
        options ??= GenerationOptions.Default;

        var missing = new SortedSet<string>(StringComparer.Ordinal);
        var resolver = new ValueResolver(data);

        using var stream = new MemoryStream();
        stream.Write(template, 0, template.Length);
        stream.Position = 0;

        using (var document = OpenTemplate(stream))
        {
            var main = document.MainDocumentPart
                       ?? throw new TemplateFormatException("The template has no main document part.");

            foreach (var root in EnumerateRoots(main))
            {
                ProcessBlocks(root, resolver);
                MergeFields(root, resolver, missing, options, itemScope: false);
                ProcessRepeatingRows(root, resolver, missing, options);
            }
        }

        if (options.Strict && missing.Count > 0)
            throw new TemplateValidationException(missing.ToList());

        return new GenerationResult(stream.ToArray(), missing.ToList());
    }

    private static WordprocessingDocument OpenTemplate(Stream stream)
    {
        try
        {
            return WordprocessingDocument.Open(stream, true);
        }
        catch (Exception ex) when (ex is OpenXmlPackageException or InvalidDataException or IOException or FormatException)
        {
            throw new TemplateFormatException($"The template is not a valid .docx file: {ex.Message}");
        }
    }

    internal static IEnumerable<OpenXmlCompositeElement> EnumerateRoots(MainDocumentPart main)
    {
        if (main.Document?.Body is { } body) yield return body;
        foreach (var part in main.HeaderParts)
            if (part.Header is { } header) yield return header;
        foreach (var part in main.FooterParts)
            if (part.Footer is { } footer) yield return footer;
    }

    internal static string GetText(OpenXmlElement element) =>
        string.Concat(element.Descendants<Text>().Select(t => t.Text));

    // ---------------------------------------------------------------- blocks

    private static void ProcessBlocks(OpenXmlCompositeElement root, ValueResolver resolver)
    {
        var containers = new List<OpenXmlElement> { root };
        containers.AddRange(root.Descendants<TableCell>());

        foreach (var container in containers)
        {
            while (ResolveInnermostBlock(container, resolver))
            {
            }

            if (container is TableCell cell && !cell.Elements<Paragraph>().Any())
                cell.AppendChild(new Paragraph()); // a cell must keep at least one paragraph
        }
    }

    /// <summary>Finds the first closing marker, pairs it with its opener, applies it. Returns false when none remain.</summary>
    private static bool ResolveInnermostBlock(OpenXmlElement container, ValueResolver resolver)
    {
        var children = container.ChildElements.ToList();
        var openers = new Stack<int>();
        var elseOf = new Dictionary<int, int>();

        for (var i = 0; i < children.Count; i++)
        {
            var marker = AsBlockMarker(children[i]);
            if (marker is null) continue;

            switch (marker.Kind)
            {
                case TokenKind.IfStart:
                case TokenKind.UnlessStart:
                    openers.Push(i);
                    break;

                case TokenKind.Else:
                    if (openers.Count == 0) throw new TemplateFormatException("{{else}} has no matching {{#if}}.");
                    if (!elseOf.TryAdd(openers.Peek(), i)) throw new TemplateFormatException("A block has more than one {{else}}.");
                    break;

                case TokenKind.BlockEnd:
                    if (openers.Count == 0) throw new TemplateFormatException($"{marker.Raw} has no matching {{{{#if}}}}.");
                    var start = openers.Pop();
                    ApplyBlock(children, start, elseOf.TryGetValue(start, out var e) ? e : -1, i, resolver);
                    return true;
            }
        }

        if (openers.Count > 0)
            throw new TemplateFormatException($"{AsBlockMarker(children[openers.Peek()])!.Raw} is never closed.");

        return false;
    }

    private static void ApplyBlock(List<OpenXmlElement> children, int start, int elseIndex, int end, ValueResolver resolver)
    {
        var opener = AsBlockMarker(children[start])!;
        var condition = ConditionEvaluator.Evaluate(opener.Expression, resolver);
        if (opener.Kind == TokenKind.UnlessStart) condition = !condition;

        var remove = new List<OpenXmlElement> { children[start], children[end] };
        if (elseIndex >= 0)
        {
            remove.Add(children[elseIndex]);
            var (from, to) = condition ? (elseIndex + 1, end - 1) : (start + 1, elseIndex - 1);
            for (var i = from; i <= to; i++) remove.Add(children[i]);
        }
        else if (!condition)
        {
            for (var i = start + 1; i < end; i++) remove.Add(children[i]);
        }

        foreach (var element in remove) element.Remove();
    }

    /// <summary>A block marker must be the only text in its paragraph, so whole paragraphs can be kept or removed.</summary>
    private static TemplateToken? AsBlockMarker(OpenXmlElement element)
    {
        if (element is not Paragraph paragraph) return null;
        var text = GetText(paragraph).Trim();
        if (text.Length < 4) return null;

        var match = TokenParser.TokenRegex.Match(text);
        if (!match.Success || match.Index != 0 || match.Length != text.Length) return null;

        var token = TokenParser.Parse(match);
        return token.IsBlockMarker ? token : null;
    }

    // ---------------------------------------------------------------- fields

    private static void MergeFields(
        OpenXmlElement scope, ValueResolver resolver, ISet<string> missing, GenerationOptions options, bool itemScope)
    {
        foreach (var paragraph in scope.Descendants<Paragraph>().ToList())
        {
            ReplaceTokens(paragraph, token =>
            {
                switch (token.Kind)
                {
                    case TokenKind.EachStart:
                    case TokenKind.EachEnd:
                        return itemScope ? "" : null; // loop markers are consumed by the row pass
                    case TokenKind.IfStart:
                    case TokenKind.UnlessStart:
                    case TokenKind.Else:
                    case TokenKind.BlockEnd:
                        throw new TemplateFormatException(
                            $"{token.Raw} must be the only text in its own paragraph (inline conditions are not supported).");
                }

                if (!itemScope && TokenParser.IsItemScoped(token.Expression))
                    return null; // resolved later, per row

                if (resolver.TryResolve(token.Expression, out var node) || ValueFormatter.HasDefault(token.Filters))
                    return ValueFormatter.Format(node, token.Filters);

                missing.Add(token.Expression);
                return string.Format(options.MissingPlaceholder, token.Expression);
            });
        }
    }

    /// <summary>
    /// Word often splits "{{Client.Name}}" over several runs (spell-check, revision marks, formatting).
    /// This works on the paragraph's concatenated text, then writes the replacement into the run where the
    /// token starts (keeping that run's formatting) and trims the covered text out of the following runs.
    /// </summary>
    internal static void ReplaceTokens(Paragraph paragraph, Func<TemplateToken, string?> replacer)
    {
        var searchFrom = 0;
        while (true)
        {
            var texts = paragraph.Descendants<Text>().ToList();
            if (texts.Count == 0) return;

            var starts = new int[texts.Count];
            var builder = new StringBuilder();
            for (var i = 0; i < texts.Count; i++)
            {
                starts[i] = builder.Length;
                builder.Append(texts[i].Text);
            }

            var combined = builder.ToString();
            if (searchFrom >= combined.Length) return;

            var match = TokenParser.TokenRegex.Match(combined, searchFrom);
            if (!match.Success) return;

            var replacement = replacer(TokenParser.Parse(match));
            if (replacement is null)
            {
                searchFrom = match.Index + match.Length;
                continue;
            }

            ReplaceRange(texts, starts, match.Index, match.Length, replacement);
            searchFrom = match.Index + replacement.Length; // never re-scan inserted data
        }
    }

    private static void ReplaceRange(IReadOnlyList<Text> texts, int[] starts, int index, int length, string replacement)
    {
        var end = index + length;
        var inserted = false;

        for (var i = 0; i < texts.Count; i++)
        {
            var nodeStart = starts[i];
            var value = texts[i].Text;
            var nodeEnd = nodeStart + value.Length;

            if (nodeStart >= end) break;
            if (nodeEnd <= index) continue;

            var localStart = Math.Max(index, nodeStart) - nodeStart;
            var localEnd = Math.Min(end, nodeEnd) - nodeStart;
            var before = value[..localStart];
            var after = value[localEnd..];

            texts[i].Text = inserted ? before + after : before + replacement + after;
            texts[i].Space = SpaceProcessingModeValues.Preserve;
            inserted = true;
        }
    }

    // ---------------------------------------------------------------- repeating rows

    private static void ProcessRepeatingRows(
        OpenXmlCompositeElement root, ValueResolver resolver, ISet<string> missing, GenerationOptions options)
    {
        foreach (var row in root.Descendants<TableRow>().ToList())
        {
            var each = TokenParser.TokenRegex.Matches(GetText(row))
                .Select(m => TokenParser.Parse(m))
                .FirstOrDefault(t => t.Kind == TokenKind.EachStart);
            if (each is null) continue;

            if (resolver.TryResolve(each.Expression, out var node) && node is JsonArray items)
            {
                OpenXmlElement anchor = row;
                for (var i = 0; i < items.Count; i++)
                {
                    var clone = (TableRow)row.CloneNode(true);
                    MergeFields(clone, resolver.ForItem(items[i], i), missing, options, itemScope: true);
                    anchor = anchor.InsertAfterSelf(clone);
                }
            }
            else
            {
                missing.Add(each.Expression);
            }

            row.Remove();
        }
    }
}
