using System.Net;
using System.Text.Json.Nodes;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Precedent.Core.Generation;
using Precedent.Core.Rules;
using Precedent.Core.Storage;
using Precedent.Core.Templating;

namespace Precedent.Tests;

/// <summary>Builds small .docx files in memory so each engine test states exactly what Word would contain.</summary>
internal static class Docx
{
    public static byte[] Build(Action<Body> build, string? header = null, string? footer = null)
    {
        using var stream = new MemoryStream();
        using (var document = WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
        {
            var main = document.AddMainDocumentPart();
            main.Document = new Document(new Body());
            var body = main.Document.Body!;
            build(body);

            var section = new SectionProperties();
            if (header is not null)
            {
                var part = main.AddNewPart<HeaderPart>();
                part.Header = new Header(P(header));
                section.AppendChild(new HeaderReference { Type = HeaderFooterValues.Default, Id = main.GetIdOfPart(part) });
            }
            if (footer is not null)
            {
                var part = main.AddNewPart<FooterPart>();
                part.Footer = new Footer(P(footer));
                section.AppendChild(new FooterReference { Type = HeaderFooterValues.Default, Id = main.GetIdOfPart(part) });
            }
            body.AppendChild(section);
        }
        return stream.ToArray();
    }

    /// <summary>One paragraph; each string becomes its own run, mimicking how Word splits text.</summary>
    public static Paragraph P(params string[] runs) =>
        new(runs.Select(r => new Run(new Text(r) { Space = SpaceProcessingModeValues.Preserve })));

    public static Paragraph BoldThenPlain(string bold, string plain) => new(
        new Run(new RunProperties(new Bold()), new Text(bold) { Space = SpaceProcessingModeValues.Preserve }),
        new Run(new Text(plain) { Space = SpaceProcessingModeValues.Preserve }));

    public static TableRow Row(params string[] cells) => new(cells.Select(c => new TableCell(P(c))));

    /// <summary>Body paragraphs (including those in tables), in document order.</summary>
    public static List<string> Paragraphs(byte[] docx)
    {
        using var stream = new MemoryStream(docx);
        using var document = WordprocessingDocument.Open(stream, false);
        return document.MainDocumentPart!.Document!.Body!.Descendants<Paragraph>()
            .Select(p => string.Concat(p.Descendants<Text>().Select(t => t.Text)))
            .ToList();
    }

    public static string AllText(byte[] docx)
    {
        using var stream = new MemoryStream(docx);
        using var document = WordprocessingDocument.Open(stream, false);
        var main = document.MainDocumentPart!;
        var parts = new List<OpenXmlElement> { main.Document!.Body! };
        parts.AddRange(main.HeaderParts.Select(h => (OpenXmlElement)h.Header!));
        parts.AddRange(main.FooterParts.Select(f => (OpenXmlElement)f.Footer!));
        return string.Join("\n", parts.SelectMany(e => e.Descendants<Paragraph>())
            .Select(p => string.Concat(p.Descendants<Text>().Select(t => t.Text))));
    }

    public static List<List<string>> TableRows(byte[] docx)
    {
        using var stream = new MemoryStream(docx);
        using var document = WordprocessingDocument.Open(stream, false);
        return document.MainDocumentPart!.Document!.Body!.Descendants<TableRow>()
            .Select(r => r.Elements<TableCell>().Select(c => string.Concat(c.Descendants<Text>().Select(t => t.Text))).ToList())
            .ToList();
    }
}

internal static class Repo
{
    public static string Root { get; } = RepoLocator.FindRoot();

    public static JsonObject Sample(string name) =>
        DocumentGenerationService.ParseMatter(File.ReadAllText(Path.Combine(Root, "samples", name)));

    public static DocumentGenerationService Generator(IDocumentStore? store = null)
    {
        store ??= new FileSystemDocumentStore(Root);
        var catalog = JsonTemplateCatalog.Parse(File.ReadAllBytes(Path.Combine(Root, "templates", "catalog.json")));
        return new DocumentGenerationService(catalog, store, new DocxTemplateEngine(),
            [new AbnEnricher(), new CostsDisclosureEnricher()]);
    }
}

/// <summary>Records outgoing requests and replies with queued responses.</summary>
internal sealed class FakeHttpHandler : HttpMessageHandler
{
    private readonly Queue<Func<HttpRequestMessage, HttpResponseMessage>> _responses = new();

    public List<(HttpRequestMessage Request, string Body)> Requests { get; } = [];

    public FakeHttpHandler Reply(HttpStatusCode status, string body = "{}", Action<HttpResponseMessage>? configure = null)
    {
        _responses.Enqueue(_ =>
        {
            var response = new HttpResponseMessage(status) { Content = new StringContent(body) };
            configure?.Invoke(response);
            return response;
        });
        return this;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
        Requests.Add((request, body));
        if (_responses.Count == 0) throw new InvalidOperationException("No response queued.");
        return _responses.Dequeue()(request);
    }
}
