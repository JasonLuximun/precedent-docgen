using System.Globalization;
using System.Text.Json.Nodes;
using Precedent.Core.Rules;

namespace Precedent.Core.Templating;

/// <summary>Turns JSON values into document text and applies template filters.</summary>
public static class ValueFormatter
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    public static string Format(JsonNode? node, IReadOnlyList<string> filters)
    {
        var text = ToDisplayString(node);
        foreach (var raw in filters)
        {
            var (name, arg) = SplitFilter(raw);
            text = name switch
            {
                "currency" => FormatCurrency(node, text),
                "date" => FormatDate(text, arg),
                "upper" => text.ToUpperInvariant(),
                "lower" => text.ToLowerInvariant(),
                "abn" => AbnValidator.Format(text),
                "default" => string.IsNullOrWhiteSpace(text) ? arg ?? "" : text,
                _ => throw new TemplateFormatException($"Unknown filter '{name}'."),
            };
        }
        return text;
    }

    public static bool HasDefault(IReadOnlyList<string> filters) =>
        filters.Any(f => SplitFilter(f).Name == "default");

    /// <summary>Text shown in a document. Booleans read as Yes/No.</summary>
    public static string ToDisplayString(JsonNode? node)
    {
        switch (node)
        {
            case null:
                return "";
            case JsonValue value:
                if (value.TryGetValue(out string? s)) return s ?? "";
                if (value.TryGetValue(out bool b)) return b ? "Yes" : "No";
                if (TryGetDecimal(value, out var d)) return d.ToString(Invariant);
                return value.ToJsonString();
            case JsonArray array:
                return string.Join(", ", array.Select(ToDisplayString));
            default:
                return node.ToJsonString();
        }
    }

    /// <summary>Text used for comparisons in conditions. Booleans read as true/false.</summary>
    public static string ToRawString(JsonNode? node)
    {
        if (node is JsonValue value && value.TryGetValue(out bool b)) return b ? "true" : "false";
        return ToDisplayString(node);
    }

    public static bool TryGetDecimal(JsonNode? node, out decimal result)
    {
        result = 0m;
        if (node is not JsonValue value) return false;
        if (value.TryGetValue(out decimal dec)) { result = dec; return true; }
        if (value.TryGetValue(out int i)) { result = i; return true; }
        if (value.TryGetValue(out long l)) { result = l; return true; }
        if (value.TryGetValue(out double dbl)) { result = (decimal)dbl; return true; }
        if (value.TryGetValue(out string? s) &&
            decimal.TryParse(s, NumberStyles.Number, Invariant, out var parsed))
        {
            result = parsed;
            return true;
        }
        return false;
    }

    public static bool IsTruthy(JsonNode? node)
    {
        switch (node)
        {
            case null:
                return false;
            case JsonArray array:
                return array.Count > 0;
            case JsonObject:
                return true;
            case JsonValue value:
                if (value.TryGetValue(out bool b)) return b;
                if (value.TryGetValue(out string? s))
                    return !string.IsNullOrWhiteSpace(s) && !s.Equals("false", StringComparison.OrdinalIgnoreCase);
                if (TryGetDecimal(value, out var d)) return d != 0m;
                return true;
            default:
                return true;
        }
    }

    public static string FormatCurrency(decimal amount)
    {
        var rounded = decimal.Round(amount, 2, MidpointRounding.AwayFromZero);
        var sign = rounded < 0 ? "-" : "";
        return sign + "$" + Math.Abs(rounded).ToString("#,##0.00", Invariant);
    }

    private static string FormatCurrency(JsonNode? node, string fallback) =>
        TryGetDecimal(node, out var amount) ? FormatCurrency(amount) : fallback;

    private static string FormatDate(string text, string? format)
    {
        if (!DateTime.TryParse(text, Invariant, DateTimeStyles.None, out var date)) return text;
        return date.ToString(string.IsNullOrWhiteSpace(format) ? "d MMMM yyyy" : format, Invariant);
    }

    private static (string Name, string? Arg) SplitFilter(string raw)
    {
        var colon = raw.IndexOf(':');
        if (colon < 0) return (raw.Trim(), null);
        var name = raw[..colon].Trim();
        var arg = raw[(colon + 1)..].Trim();
        if (arg.Length >= 2 && arg[0] == '"' && arg[^1] == '"') arg = arg[1..^1];
        return (name, arg);
    }
}
