namespace Precedent.Core.Rules;

public enum DisclosureType
{
    NotRequired,
    Standard,
    Full,
}

public sealed record CostsDisclosureDecision(DisclosureType Type, string Reason, string Authority);

/// <summary>
/// Costs disclosure thresholds under the Legal Profession Uniform Law (NSW, Vic, WA).
/// Both thresholds are measured on total legal costs excluding GST and disbursements.
/// <list type="bullet">
/// <item>Commercial or government clients: disclosure obligations do not apply (s 170).</item>
/// <item>Not likely to exceed $750: no disclosure required (s 174(2)).</item>
/// <item>Not likely to exceed $3,000: the uniform standard disclosure form may be used
/// (Legal Profession Uniform General Rules 2015, Sch 1, Form 1).</item>
/// <item>Otherwise: full written disclosure (s 174(1)).</item>
/// </list>
/// The obligation is ongoing, so callers re-run this when the estimate is revised.
/// This encodes thresholds for a software demonstration; it is not legal advice.
/// </summary>
public static class CostsDisclosureRule
{
    public const decimal LowerThreshold = 750m;
    public const decimal HigherThreshold = 3000m;

    public static CostsDisclosureDecision Decide(
        decimal estimatedLegalCostsExGstAndDisbursements,
        bool isCommercialOrGovernmentClient,
        bool firmAlwaysGivesFullDisclosure = false)
    {
        if (estimatedLegalCostsExGstAndDisbursements < 0)
            throw new ArgumentOutOfRangeException(nameof(estimatedLegalCostsExGstAndDisbursements), "Estimate cannot be negative.");

        if (isCommercialOrGovernmentClient)
            return new(DisclosureType.NotRequired,
                "The client is a commercial or government client, so the costs disclosure obligations do not apply.",
                "Legal Profession Uniform Law s 170");

        if (firmAlwaysGivesFullDisclosure)
            return new(DisclosureType.Full,
                "Firm policy is to give full written disclosure regardless of the estimate.",
                "Legal Profession Uniform Law s 174(1)");

        if (estimatedLegalCostsExGstAndDisbursements <= LowerThreshold)
            return new(DisclosureType.NotRequired,
                "Total legal costs are not likely to exceed $750 (excluding GST and disbursements).",
                "Legal Profession Uniform Law s 174(2)");

        if (estimatedLegalCostsExGstAndDisbursements <= HigherThreshold)
            return new(DisclosureType.Standard,
                "Total legal costs are not likely to exceed $3,000 (excluding GST and disbursements), so the uniform standard disclosure form may be used.",
                "Legal Profession Uniform General Rules 2015, Sch 1, Form 1");

        return new(DisclosureType.Full,
            "Total legal costs are likely to exceed $3,000 (excluding GST and disbursements), so full written disclosure is required.",
            "Legal Profession Uniform Law s 174(1)");
    }
}
