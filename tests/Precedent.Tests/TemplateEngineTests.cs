using System.Text.Json.Nodes;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Precedent.Core.Templating;

namespace Precedent.Tests;

public class TemplateEngineTests
{
    private readonly DocxTemplateEngine _engine = new();

    private static JsonNode Data(string json) => JsonNode.Parse(json)!;

    [Fact]
    public void Merges_a_token_that_Word_split_across_three_runs()
    {
        var template = Docx.Build(b => b.AppendChild(Docx.P("Dear {{Client.", "Saluta", "tion}}, welcome.")));

        var result = _engine.Generate(template, Data("""{"Client":{"Salutation":"Ms Citizen"}}"""));

        Assert.Equal("Dear Ms Citizen, welcome.", Docx.Paragraphs(result.Content).Single());
    }

    [Fact]
    public void Replacement_keeps_the_formatting_of_the_run_where_the_token_starts()
    {
        var template = Docx.Build(b => b.AppendChild(Docx.BoldThenPlain("{{Firm.", "Name}} acts for you")));

        var result = _engine.Generate(template, Data("""{"Firm":{"Name":"Harbourside Legal"}}"""));

        using var stream = new MemoryStream(result.Content);
        using var doc = WordprocessingDocument.Open(stream, false);
        var runs = doc.MainDocumentPart!.Document!.Body!.Descendants<Run>().ToList();
        Assert.Equal("Harbourside Legal", runs[0].InnerText);
        Assert.NotNull(runs[0].RunProperties?.Bold);
        Assert.Equal(" acts for you", runs[1].InnerText);
    }

    [Fact]
    public void Several_tokens_in_one_paragraph_and_inserted_data_is_never_reparsed()
    {
        var template = Docx.Build(b => b.AppendChild(Docx.P("{{A}} and {{B}}")));

        var result = _engine.Generate(template, Data("""{"A":"{{B}}","B":"two"}"""));

        Assert.Equal("{{B}} and two", Docx.Paragraphs(result.Content).Single());
    }

    [Fact]
    public void Strict_mode_rejects_missing_fields_and_lists_every_one()
    {
        var template = Docx.Build(b =>
        {
            b.AppendChild(Docx.P("{{Party1.Name}}"));
            b.AppendChild(Docx.P("{{Party2.Name}} {{Party2.Abn}}"));
        });

        var ex = Assert.Throws<TemplateValidationException>(() =>
            _engine.Generate(template, Data("""{"Party1":{"Name":"Bluegum"}}""")));

        Assert.Equal(new[] { "Party2.Abn", "Party2.Name" }, ex.MissingFields);
    }

    [Fact]
    public void Lenient_mode_leaves_a_visible_placeholder()
    {
        var template = Docx.Build(b => b.AppendChild(Docx.P("Client: {{Client.Name}}")));

        var result = _engine.Generate(template, Data("{}"), GenerationOptions.Lenient);

        Assert.Equal("Client: [MISSING: Client.Name]", Docx.Paragraphs(result.Content).Single());
        Assert.Equal(new[] { "Client.Name" }, result.MissingFields);
    }

    [Theory]
    [InlineData(true, "Full disclosure follows.")]
    [InlineData(false, "Standard form enclosed.")]
    public void If_else_keeps_exactly_one_branch(bool isFull, string expected)
    {
        var template = Docx.Build(b =>
        {
            b.AppendChild(Docx.P("Before"));
            b.AppendChild(Docx.P("{{#if Disclosure.IsFull}}"));
            b.AppendChild(Docx.P("Full disclosure follows."));
            b.AppendChild(Docx.P("{{else}}"));
            b.AppendChild(Docx.P("Standard form enclosed."));
            b.AppendChild(Docx.P("{{/if}}"));
            b.AppendChild(Docx.P("After"));
        });

        var result = _engine.Generate(template, Data("{\"Disclosure\":{\"IsFull\":" + (isFull ? "true" : "false") + "}}"));

        Assert.Equal(new[] { "Before", expected, "After" }, Docx.Paragraphs(result.Content));
    }

    [Fact]
    public void Nested_blocks_and_unless_resolve_inside_out()
    {
        var template = Docx.Build(b =>
        {
            b.AppendChild(Docx.P("{{#if Costs.Total > 3000}}"));
            b.AppendChild(Docx.P("Over threshold."));
            b.AppendChild(Docx.P("{{#unless Client.IsCommercial}}"));
            b.AppendChild(Docx.P("Consumer rights apply."));
            b.AppendChild(Docx.P("{{/unless}}"));
            b.AppendChild(Docx.P("{{/if}}"));
        });

        var consumer = _engine.Generate(template, Data("""{"Costs":{"Total":4350},"Client":{"IsCommercial":false}}"""));
        var commercial = _engine.Generate(template, Data("""{"Costs":{"Total":4350},"Client":{"IsCommercial":true}}"""));
        var small = _engine.Generate(template, Data("""{"Costs":{"Total":1800}}"""));

        Assert.Equal(new[] { "Over threshold.", "Consumer rights apply." }, Docx.Paragraphs(consumer.Content));
        Assert.Equal(new[] { "Over threshold." }, Docx.Paragraphs(commercial.Content));
        Assert.Empty(Docx.Paragraphs(small.Content));
    }

    [Fact]
    public void Fields_inside_a_removed_block_are_not_reported_missing()
    {
        var template = Docx.Build(b =>
        {
            b.AppendChild(Docx.P("{{#if Nda.HasChanges}}"));
            b.AppendChild(Docx.P("{{Nda.Changes}}"));
            b.AppendChild(Docx.P("{{/if}}"));
        });

        var result = _engine.Generate(template, Data("""{"Nda":{"HasChanges":false}}"""));

        Assert.Empty(result.MissingFields);
    }

    [Fact]
    public void Repeating_row_is_cloned_per_item_with_row_numbers()
    {
        var template = Docx.Build(b => b.AppendChild(new Table(
            Docx.Row("Stage", "Fees"),
            Docx.Row("{{#each Costs.Stages}}{{@index}}. {{item.Name}}", "{{item.EstimatedFees | currency}}{{/each}}"),
            Docx.Row("Total", "{{Costs.Total | currency}}"))));

        var result = _engine.Generate(template, Data("""
            {"Costs":{"Total":2700,"Stages":[{"Name":"Advice","EstimatedFees":1800},{"Name":"Searches","EstimatedFees":900}]}}
            """));

        Assert.Equal(
            new[] { "Stage | Fees", "1. Advice | $1,800.00", "2. Searches | $900.00", "Total | $2,700.00" },
            Docx.TableRows(result.Content).Select(r => string.Join(" | ", r)));
    }

    [Fact]
    public void Conditional_block_inside_a_table_cell()
    {
        var cell = new TableCell(
            Docx.P("{{#if Nda.ConfidentialityPerpetual}}"), Docx.P("In perpetuity."),
            Docx.P("{{else}}"), Docx.P("{{Nda.ConfidentialityYears}} year(s)."), Docx.P("{{/if}}"));
        var template = Docx.Build(b => b.AppendChild(new Table(new TableRow(new TableCell(Docx.P("Term")), cell))));

        var result = _engine.Generate(template, Data("""{"Nda":{"ConfidentialityPerpetual":false,"ConfidentialityYears":2}}"""));

        Assert.Equal(new[] { "Term | 2 year(s)." }, Docx.TableRows(result.Content).Select(r => string.Join(" | ", r)));
    }

    [Theory]
    [InlineData("{{Amount | currency}}", """{"Amount":1234.5}""", "$1,234.50")]
    [InlineData("{{Amount | currency}}", """{"Amount":-0.005}""", "-$0.01")]
    [InlineData("{{Date | date}}", """{"Date":"2026-11-16"}""", "16 November 2026")]
    [InlineData("{{Date | date:\"dd/MM/yyyy\"}}", """{"Date":"2026-11-16"}""", "16/11/2026")]
    [InlineData("{{Abn | abn}}", """{"Abn":"51824753556"}""", "51 824 753 556")]
    [InlineData("{{Name | upper}}", """{"Name":"bluegum"}""", "BLUEGUM")]
    [InlineData("{{Changes | default:\"None.\"}}", "{}", "None.")]
    [InlineData("{{Flag}}", """{"Flag":true}""", "Yes")]
    [InlineData("{{Parties.1.Name}}", """{"Parties":[{"Name":"A"},{"Name":"B"}]}""", "B")]
    public void Filters_and_paths(string token, string json, string expected)
    {
        var template = Docx.Build(b => b.AppendChild(Docx.P(token)));

        var result = _engine.Generate(template, Data(json));

        Assert.Equal(expected, Docx.Paragraphs(result.Content).Single());
    }

    [Fact]
    public void Headers_and_footers_are_merged()
    {
        var template = Docx.Build(b => b.AppendChild(Docx.P("Body")), header: "{{Firm.Name}}", footer: "Ref {{Matter.Reference}}");

        var result = _engine.Generate(template, Data("""{"Firm":{"Name":"Harbourside"},"Matter":{"Reference":"HL-1"}}"""));

        var text = Docx.AllText(result.Content);
        Assert.Contains("Harbourside", text);
        Assert.Contains("Ref HL-1", text);
    }

    [Fact]
    public void Inline_condition_is_a_template_error()
    {
        var template = Docx.Build(b => b.AppendChild(Docx.P("Text {{#if X}} more {{/if}}")));

        Assert.Throws<TemplateFormatException>(() => _engine.Generate(template, Data("{}")));
    }

    [Fact]
    public void Unclosed_block_is_a_template_error()
    {
        var template = Docx.Build(b => b.AppendChild(Docx.P("{{#if X}}")));

        var ex = Assert.Throws<TemplateFormatException>(() => _engine.Generate(template, Data("{}")));
        Assert.Contains("never closed", ex.Message);
    }

    [Fact]
    public void Not_a_docx_is_a_template_error()
    {
        Assert.Throws<TemplateFormatException>(() => _engine.Generate("not a zip"u8.ToArray(), Data("{}")));
    }

    [Fact]
    public void Inspector_reports_fields_conditions_and_loops()
    {
        var template = Docx.Build(b =>
        {
            b.AppendChild(Docx.P("{{Client.Name}} {{Changes | default:\"None\"}}"));
            b.AppendChild(Docx.P("{{#if Disclosure.IsFull}}"));
            b.AppendChild(Docx.P("{{/if}}"));
            b.AppendChild(new Table(Docx.Row("{{#each Costs.Stages}}{{item.Name}}", "{{item.EstimatedFees}}{{/each}}")));
        });

        var schema = TemplateInspector.Inspect(template);

        Assert.Equal(new[] { "Client.Name" }, schema.Fields);
        Assert.Equal(new[] { "Changes" }, schema.OptionalFields);
        Assert.Equal(new[] { "Disclosure.IsFull" }, schema.Conditions);
        var loop = Assert.Single(schema.Loops);
        Assert.Equal("Costs.Stages", loop.Path);
        Assert.Equal(new[] { "Name", "EstimatedFees" }, loop.ItemFields);
    }
}
