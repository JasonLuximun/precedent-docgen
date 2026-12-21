using Precedent.Core.Generation;
using Precedent.Core.Storage;
using Precedent.Core.Templating;

namespace Precedent.Tests;

/// <summary>End-to-end over the real precedents in templates/ and the matters in samples/.</summary>
public class PrecedentTemplateTests
{
    private readonly DocumentGenerationService _generator = Repo.Generator();

    [Fact]
    public async Task Nda_cover_page_merges_every_field_including_split_runs_and_footer()
    {
        var document = await _generator.GenerateAsync("mutual-nda-cover-page", Repo.Sample("nda-bluegum-acme.json"));

        var text = Docx.AllText(document.Content);
        Assert.DoesNotContain("{{", text);
        Assert.Contains("Matter reference: HL-2026-0418", text);   // token split across two bold runs
        Assert.Contains("16 November 2026", text);
        Assert.Contains("Expires 1 year(s) from the Effective Date.", text);
        Assert.DoesNotContain("In perpetuity", text);
        Assert.Contains("91 526 018 159", text);
        Assert.Contains("None.", text);                              // default filter
        Assert.Contains("CC BY 4.0", text);                          // licence attribution kept
        Assert.Equal("Mutual NDA - Bluegum Robotics Pty Ltd and Acme Analytics Pty Ltd.docx", document.FileName);
    }

    [Fact]
    public async Task Engagement_letter_over_3000_gives_full_disclosure_and_client_rights()
    {
        var document = await _generator.GenerateAsync("engagement-letter-costs-disclosure-nsw", Repo.Sample("engagement-full-disclosure.json"));

        var text = Docx.AllText(document.Content);
        Assert.Contains("Dear Ms Citizen,", text);
        Assert.Contains("Your rights", text);
        Assert.Contains("Office of the Legal Services Commissioner", text);
        Assert.DoesNotContain("uniform standard costs disclosure form", text);
        Assert.Contains("1 Demo Lane", text);                        // header

        var rows = Docx.TableRows(document.Content).Select(r => string.Join(" | ", r)).ToList();
        Assert.Contains("1. Contract review and advice | $1,800.00", rows);
        Assert.Contains("3. Exchange and settlement | $1,650.00", rows);
        Assert.Contains("Total professional fees | $4,350.00", rows);
        Assert.Contains("GST (10%) | $435.00", rows);
        Assert.Contains("Total estimate (including GST and disbursements) | $5,405.50", rows);
    }

    [Fact]
    public async Task Engagement_letter_under_3000_uses_the_standard_form_section()
    {
        var document = await _generator.GenerateAsync("engagement-letter-costs-disclosure-nsw", Repo.Sample("engagement-standard-disclosure.json"));

        var text = Docx.AllText(document.Content);
        Assert.Contains("uniform standard costs disclosure form", text);
        Assert.DoesNotContain("Your rights", text);
        Assert.DoesNotContain("Formal costs disclosure is not required", text);
    }

    [Fact]
    public async Task Commercial_client_gets_the_exemption_paragraph_only()
    {
        var document = await _generator.GenerateAsync("engagement-letter-costs-disclosure-nsw", Repo.Sample("engagement-commercial-client.json"));

        var text = Docx.AllText(document.Content);
        Assert.Contains("Formal costs disclosure is not required for this matter (Legal Profession Uniform Law s 170)", text);
        Assert.DoesNotContain("Your rights", text);
    }

    [Fact]
    public async Task Invalid_ABN_stops_generation_with_a_precise_error()
    {
        var ex = await Assert.ThrowsAsync<MatterValidationException>(() =>
            _generator.GenerateAsync("mutual-nda-cover-page", Repo.Sample("nda-invalid-abn.json")));

        Assert.Contains(ex.Errors, e => e.StartsWith("Party1.Abn"));
    }

    [Fact]
    public async Task Validate_reports_missing_fields_without_throwing()
    {
        var matter = Repo.Sample("nda-bluegum-acme.json");
        matter["Party2"]!.AsObject().Remove("SignatoryName");

        var report = await _generator.ValidateAsync("mutual-nda-cover-page", matter);

        Assert.False(report.IsValid);
        Assert.Equal(new[] { "Party2.SignatoryName" }, report.MissingFields);
    }

    [Fact]
    public async Task Camel_case_input_is_accepted()
    {
        var matter = DocumentGenerationService.ParseMatter(
            Repo.Sample("nda-bluegum-acme.json").ToJsonString().Replace("\"Party1\"", "\"party1\""));

        var document = await _generator.GenerateAsync("mutual-nda-cover-page", matter);

        Assert.Contains("Priya Raman", Docx.AllText(document.Content));
    }

    [Fact]
    public async Task Unknown_template_is_reported()
    {
        await Assert.ThrowsAsync<TemplateNotFoundException>(() =>
            _generator.GenerateAsync("no-such-template", Repo.Sample("nda-bluegum-acme.json")));
    }

    [Fact]
    public async Task Every_catalog_template_inspects_cleanly()
    {
        var store = new FileSystemDocumentStore(Repo.Root);
        foreach (var descriptor in JsonTemplateCatalog.Parse(File.ReadAllBytes(Path.Combine(Repo.Root, "templates", "catalog.json"))).GetAll())
        {
            var schema = TemplateInspector.Inspect(await store.GetAsync(descriptor.StorageKey));
            Assert.NotEmpty(schema.Fields);
        }
    }
}
