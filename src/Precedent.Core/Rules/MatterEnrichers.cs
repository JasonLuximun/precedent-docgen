using System.Text.Json.Nodes;
using Precedent.Core.Templating;

namespace Precedent.Core.Rules;

/// <summary>
/// Adds computed values to matter data before merge, and reports business-rule errors.
/// Templates opt in by name in the catalog, so each precedent only runs the rules it needs.
/// </summary>
public interface IMatterEnricher
{
    string Name { get; }

    /// <returns>Validation errors; empty when the matter is valid.</returns>
    IReadOnlyList<string> Enrich(JsonObject matter);
}

/// <summary>Checks every property called "Abn", anywhere in the matter, against the ABR checksum.</summary>
public sealed class AbnEnricher : IMatterEnricher
{
    public string Name => "abn";

    public IReadOnlyList<string> Enrich(JsonObject matter)
    {
        var errors = new List<string>();
        Walk(matter, "", errors);
        return errors;
    }

    private static void Walk(JsonNode? node, string path, List<string> errors)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var (key, value) in obj)
                {
                    var childPath = path.Length == 0 ? key : $"{path}.{key}";
                    if (key.Equals("Abn", StringComparison.OrdinalIgnoreCase) && value is JsonValue)
                    {
                        var abn = ValueFormatter.ToRawString(value);
                        if (!AbnValidator.IsValid(abn))
                            errors.Add($"{childPath}: '{abn}' is not a valid ABN (fails the ABR checksum).");
                    }
                    else
                    {
                        Walk(value, childPath, errors);
                    }
                }
                break;
            case JsonArray array:
                for (var i = 0; i < array.Count; i++) Walk(array[i], $"{path}.{i}", errors);
                break;
        }
    }
}

/// <summary>
/// Totals the costs estimate and decides which Uniform Law costs disclosure applies.
/// Writes Costs.ProfessionalFees, Costs.Gst, Costs.TotalEstimate and a Disclosure object that
/// templates branch on (Disclosure.IsFull, Disclosure.IsStandard, Disclosure.IsRequired).
/// </summary>
public sealed class CostsDisclosureEnricher : IMatterEnricher
{
    public const decimal GstRate = 0.10m;

    public string Name => "costs-disclosure";

    public IReadOnlyList<string> Enrich(JsonObject matter)
    {
        var errors = new List<string>();
        if (matter["Costs"] is not JsonObject costs)
        {
            errors.Add("Costs: a Costs section is required for this template.");
            return errors;
        }

        decimal fees = 0m;
        if (costs["Stages"] is JsonArray stages && stages.Count > 0)
        {
            for (var i = 0; i < stages.Count; i++)
            {
                if (stages[i] is JsonObject stage && ValueFormatter.TryGetDecimal(stage["EstimatedFees"], out var stageFees) && stageFees >= 0)
                    fees += stageFees;
                else
                    errors.Add($"Costs.Stages.{i}.EstimatedFees: a non-negative number is required.");
            }
        }
        else
        {
            errors.Add("Costs.Stages: at least one stage with EstimatedFees is required.");
        }

        ValueFormatter.TryGetDecimal(costs["EstimatedDisbursements"], out var disbursements);
        if (errors.Count > 0) return errors;

        var gst = decimal.Round(fees * GstRate, 2, MidpointRounding.AwayFromZero);
        costs["EstimatedDisbursements"] = disbursements;
        costs["ProfessionalFees"] = fees;
        costs["Gst"] = gst;
        costs["TotalEstimate"] = fees + gst + disbursements;

        var client = matter["Client"] as JsonObject;
        var firm = matter["Firm"] as JsonObject;
        var decision = CostsDisclosureRule.Decide(
            fees,
            ValueFormatter.IsTruthy(client?["IsCommercialOrGovernment"]),
            ValueFormatter.IsTruthy(firm?["AlwaysGiveFullDisclosure"]));

        matter["Disclosure"] = new JsonObject
        {
            ["Type"] = decision.Type.ToString(),
            ["Reason"] = decision.Reason,
            ["Authority"] = decision.Authority,
            ["IsRequired"] = decision.Type != DisclosureType.NotRequired,
            ["IsStandard"] = decision.Type == DisclosureType.Standard,
            ["IsFull"] = decision.Type == DisclosureType.Full,
        };

        return errors;
    }
}
