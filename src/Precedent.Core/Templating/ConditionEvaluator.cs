using System.Globalization;
using System.Text.RegularExpressions;

namespace Precedent.Core.Templating;

/// <summary>
/// Evaluates block conditions. Supported forms:
/// <c>Path</c>, <c>!Path</c>, <c>Path == "text"</c>, <c>Path != "text"</c>, <c>Path == true</c>,
/// <c>Path &gt; 3000</c> (also &gt;=, &lt;, &lt;=), joined with <c>&amp;&amp;</c> and <c>||</c>
/// (&amp;&amp; binds tighter; no parentheses). A missing path is falsy, so optional clauses drop out.
/// </summary>
public static class ConditionEvaluator
{
    private static readonly Regex Atom = new(
        @"^(?<neg>!)?\s*(?<path>[A-Za-z0-9_.@]+)\s*(?:(?<op>==|!=|>=|<=|>|<)\s*(?<lit>.+))?$",
        RegexOptions.Compiled);

    public static bool Evaluate(string expression, ValueResolver resolver)
    {
        if (string.IsNullOrWhiteSpace(expression))
            throw new TemplateFormatException("Empty condition.");

        return expression
            .Split("||")
            .Any(orPart => orPart.Split("&&").All(andPart => EvaluateAtom(andPart.Trim(), resolver)));
    }

    private static bool EvaluateAtom(string atom, ValueResolver resolver)
    {
        var m = Atom.Match(atom);
        if (!m.Success) throw new TemplateFormatException($"Cannot parse condition '{atom}'.");

        resolver.TryResolve(m.Groups["path"].Value, out var node);
        var result = m.Groups["op"].Success
            ? Compare(node, m.Groups["op"].Value, m.Groups["lit"].Value.Trim(), atom)
            : ValueFormatter.IsTruthy(node);

        return m.Groups["neg"].Success ? !result : result;
    }

    private static bool Compare(System.Text.Json.Nodes.JsonNode? node, string op, string literal, string atom)
    {
        if (literal.Length >= 2 && literal[0] == '"' && literal[^1] == '"')
        {
            var equal = string.Equals(ValueFormatter.ToRawString(node), literal[1..^1], StringComparison.OrdinalIgnoreCase);
            return op switch
            {
                "==" => equal,
                "!=" => !equal,
                _ => throw new TemplateFormatException($"Operator '{op}' cannot compare text in '{atom}'."),
            };
        }

        if (bool.TryParse(literal, out var expected))
        {
            var actual = ValueFormatter.IsTruthy(node);
            return op switch
            {
                "==" => actual == expected,
                "!=" => actual != expected,
                _ => throw new TemplateFormatException($"Operator '{op}' cannot compare booleans in '{atom}'."),
            };
        }

        if (decimal.TryParse(literal, NumberStyles.Number, CultureInfo.InvariantCulture, out var number))
        {
            if (!ValueFormatter.TryGetDecimal(node, out var value)) return op == "!=";
            return op switch
            {
                "==" => value == number,
                "!=" => value != number,
                ">" => value > number,
                ">=" => value >= number,
                "<" => value < number,
                "<=" => value <= number,
                _ => throw new TemplateFormatException($"Unknown operator '{op}'."),
            };
        }

        throw new TemplateFormatException($"Cannot parse literal '{literal}' in '{atom}'. Quote text values.");
    }
}
