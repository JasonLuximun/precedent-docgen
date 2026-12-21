using System.Text.Json.Nodes;
using Precedent.Core.Rules;
using Precedent.Core.Templating;

namespace Precedent.Tests;

public class AbnValidatorTests
{
    [Theory]
    [InlineData("51 824 753 556", true)]   // example ABN used in ABR documentation
    [InlineData("53004085616", true)]      // worked example of the modulus 89 check
    [InlineData("53-004-085-616", true)]
    [InlineData("11 223 493 504", false)]  // published example that fails the check
    [InlineData("01 824 753 556", false)]  // no ABN starts with 0
    [InlineData("5182475355", false)]      // 10 digits
    [InlineData("5182475355X", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Validates_with_the_ABR_modulus_89_rule(string? abn, bool expected) =>
        Assert.Equal(expected, AbnValidator.IsValid(abn));

    [Fact]
    public void Formats_in_ABR_display_groups() =>
        Assert.Equal("51 824 753 556", AbnValidator.Format("51824753556"));
}

public class CostsDisclosureRuleTests
{
    [Theory]
    [InlineData(0, DisclosureType.NotRequired)]
    [InlineData(750, DisclosureType.NotRequired)]   // "not likely to exceed $750"
    [InlineData(750.01, DisclosureType.Standard)]
    [InlineData(3000, DisclosureType.Standard)]     // "not likely to exceed $3,000"
    [InlineData(3000.01, DisclosureType.Full)]
    [InlineData(25000, DisclosureType.Full)]
    public void Uniform_Law_thresholds_are_inclusive(double fees, DisclosureType expected) =>
        Assert.Equal(expected, CostsDisclosureRule.Decide((decimal)fees, isCommercialOrGovernmentClient: false).Type);

    [Fact]
    public void Commercial_or_government_clients_are_exempt_whatever_the_estimate()
    {
        var decision = CostsDisclosureRule.Decide(50_000m, isCommercialOrGovernmentClient: true);
        Assert.Equal(DisclosureType.NotRequired, decision.Type);
        Assert.Contains("s 170", decision.Authority);
    }

    [Fact]
    public void Firm_policy_can_opt_into_full_disclosure_for_small_matters() =>
        Assert.Equal(DisclosureType.Full, CostsDisclosureRule.Decide(500m, false, firmAlwaysGivesFullDisclosure: true).Type);

    [Fact]
    public void Negative_estimate_is_rejected() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => CostsDisclosureRule.Decide(-1m, false));
}

public class EnricherTests
{
    [Fact]
    public void Costs_enricher_totals_stages_adds_gst_and_sets_disclosure_flags()
    {
        var matter = JsonNode.Parse("""
            {"Client":{"IsCommercialOrGovernment":false},
             "Costs":{"Stages":[{"EstimatedFees":1800},{"EstimatedFees":900},{"EstimatedFees":1650}],"EstimatedDisbursements":620.50}}
            """)!.AsObject();

        var errors = new CostsDisclosureEnricher().Enrich(matter);

        Assert.Empty(errors);
        Assert.True(ValueFormatter.TryGetDecimal(matter["Costs"]!["ProfessionalFees"], out var fees));
        Assert.Equal(4350m, fees);
        Assert.True(ValueFormatter.TryGetDecimal(matter["Costs"]!["Gst"], out var gst));
        Assert.Equal(435m, gst);
        Assert.True(ValueFormatter.TryGetDecimal(matter["Costs"]!["TotalEstimate"], out var total));
        Assert.Equal(5405.50m, total);
        Assert.Equal("Full", matter["Disclosure"]!["Type"]!.GetValue<string>());
        Assert.True(matter["Disclosure"]!["IsFull"]!.GetValue<bool>());
    }

    [Fact]
    public void Costs_enricher_reports_bad_stage_data_instead_of_guessing()
    {
        var matter = JsonNode.Parse("""{"Costs":{"Stages":[{"EstimatedFees":"lots"}]}}""")!.AsObject();

        var errors = new CostsDisclosureEnricher().Enrich(matter);

        Assert.Contains(errors, e => e.StartsWith("Costs.Stages.0.EstimatedFees"));
        Assert.Null(matter["Disclosure"]);
    }

    [Fact]
    public void Abn_enricher_finds_ABNs_anywhere_and_names_the_path()
    {
        var matter = JsonNode.Parse("""
            {"Party1":{"Abn":"91526018159"},"Parties":[{"Abn":"91526018158"}],"Firm":{"Abn":"60 186 091 390"}}
            """)!.AsObject();

        var errors = new AbnEnricher().Enrich(matter);

        var error = Assert.Single(errors);
        Assert.StartsWith("Parties.0.Abn", error);
    }
}

public class ConditionEvaluatorTests
{
    private static readonly ValueResolver Resolver = new(JsonNode.Parse("""
        {"Type":"Full","Fees":4350,"IsCommercial":false,"Name":"","Stages":[1],"Empty":[]}
        """));

    [Theory]
    [InlineData("Type == \"Full\"", true)]
    [InlineData("Type == \"full\"", true)]
    [InlineData("Type != \"Full\"", false)]
    [InlineData("Fees > 3000", true)]
    [InlineData("Fees <= 3000", false)]
    [InlineData("IsCommercial", false)]
    [InlineData("!IsCommercial", true)]
    [InlineData("IsCommercial == false", true)]
    [InlineData("Name", false)]
    [InlineData("Stages", true)]
    [InlineData("Empty", false)]
    [InlineData("Missing.Path", false)]
    [InlineData("Fees > 3000 && !IsCommercial", true)]
    [InlineData("IsCommercial || Type == \"Full\"", true)]
    public void Evaluates(string expression, bool expected) =>
        Assert.Equal(expected, ConditionEvaluator.Evaluate(expression, Resolver));

    [Fact]
    public void Unquoted_text_literal_is_a_template_error() =>
        Assert.Throws<TemplateFormatException>(() => ConditionEvaluator.Evaluate("Type == Full", Resolver));
}
