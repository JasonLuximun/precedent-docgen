namespace Precedent.Core.Rules;

/// <summary>
/// Australian Business Number checksum, as published by the Australian Business Register:
/// subtract 1 from the first digit, weight the 11 digits by 10, 1, 3, 5, 7, 9, 11, 13, 15, 17, 19,
/// sum, and the ABN is valid when the sum is divisible by 89.
/// A passing checksum shows the number is well formed, not that it is registered (use ABN Lookup for that).
/// </summary>
public static class AbnValidator
{
    private static readonly int[] Weights = [10, 1, 3, 5, 7, 9, 11, 13, 15, 17, 19];

    public static string Normalise(string? abn) =>
        new((abn ?? "").Where(c => c is not (' ' or '-' or '.')).ToArray());

    public static bool IsValid(string? abn)
    {
        var digits = Normalise(abn);
        if (digits.Length != 11 || !digits.All(char.IsAsciiDigit) || digits[0] == '0') return false;

        var sum = 0;
        for (var i = 0; i < 11; i++)
        {
            var digit = digits[i] - '0';
            if (i == 0) digit -= 1;
            sum += digit * Weights[i];
        }
        return sum % 89 == 0;
    }

    /// <summary>Formats as "51 824 753 556". Leaves anything that is not 11 digits unchanged.</summary>
    public static string Format(string? abn)
    {
        var digits = Normalise(abn);
        if (digits.Length != 11 || !digits.All(char.IsAsciiDigit)) return abn ?? "";
        return $"{digits[..2]} {digits[2..5]} {digits[5..8]} {digits[8..]}";
    }
}
