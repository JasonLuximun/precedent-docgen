using System.Text.Json.Nodes;

namespace Precedent.Core.Templating;

/// <summary>
/// Resolves dotted paths such as <c>Party1.Name</c> or <c>Costs.Stages.0.Name</c> against matter data.
/// Inside a repeating row, <c>item.X</c> resolves against the current array element and <c>@index</c>
/// is the 1-based row number.
/// </summary>
public sealed class ValueResolver
{
    private readonly JsonNode? _root;
    private readonly JsonNode? _item;
    private readonly int _index;

    public ValueResolver(JsonNode? root) : this(root, null, -1) { }

    private ValueResolver(JsonNode? root, JsonNode? item, int index)
    {
        _root = root;
        _item = item;
        _index = index;
    }

    public ValueResolver ForItem(JsonNode? item, int index) => new(_root, item, index);

    public bool TryResolve(string path, out JsonNode? node)
    {
        node = null;
        if (string.IsNullOrWhiteSpace(path)) return false;

        if (path == "@index")
        {
            if (_index < 0) return false;
            node = JsonValue.Create(_index + 1);
            return true;
        }

        JsonNode? current;
        string rest;
        if (path == "item")
        {
            node = _item;
            return node is not null;
        }
        if (path.StartsWith("item.", StringComparison.Ordinal))
        {
            current = _item;
            rest = path[5..];
        }
        else
        {
            current = _root;
            rest = path;
        }

        foreach (var segment in rest.Split('.'))
        {
            switch (current)
            {
                case JsonObject obj:
                    if (!obj.TryGetPropertyValue(segment, out var next)) return false;
                    current = next;
                    break;
                case JsonArray array when int.TryParse(segment, out var i):
                    if (i < 0 || i >= array.Count) return false;
                    current = array[i];
                    break;
                default:
                    return false;
            }
        }

        node = current;
        return current is not null;
    }
}
