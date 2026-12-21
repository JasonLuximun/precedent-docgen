using System.Text.Json;
using System.Text.Json.Nodes;
using Precedent.Core.Generation;
using Precedent.Core.Rules;
using Precedent.Core.Storage;
using Precedent.Core.Templating;

namespace Precedent.Mcp;

public sealed class McpException(int code, string message) : Exception(message)
{
    public int Code { get; } = code;
}

/// <summary>
/// Model Context Protocol server (JSON-RPC 2.0 over stdio, one message per line), written against the spec
/// directly rather than an SDK so the protocol surface is explicit: initialize, ping, tools/list, tools/call.
/// It lets an assistant such as Claude list precedents, inspect what a template needs, check the costs
/// disclosure rule, validate a matter, and generate the .docx, all through the same service the API uses.
/// </summary>
public sealed class McpServer(ITemplateCatalog catalog, IDocumentStore store, DocumentGenerationService generator, string outputDirectory)
{
    public const string ServerName = "precedent-docgen";
    public static readonly string[] SupportedProtocolVersions = ["2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05"];

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public async Task<JsonObject?> HandleAsync(JsonObject request, CancellationToken ct = default)
    {
        var isNotification = !request.ContainsKey("id");
        var id = request["id"]?.DeepClone();
        var method = request["method"] is JsonValue m && m.TryGetValue(out string? name) ? name : null;
        var parameters = request["params"] as JsonObject;

        try
        {
            JsonNode? result = method switch
            {
                "initialize" => Initialize(parameters),
                "ping" => new JsonObject(),
                "tools/list" => new JsonObject { ["tools"] = ToolDefinitions() },
                "tools/call" => await CallToolAsync(parameters, ct),
                _ when isNotification => null, // e.g. notifications/initialized: no reply
                _ => throw new McpException(-32601, $"Method not found: {method}"),
            };

            return isNotification ? null : new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result };
        }
        catch (McpException ex)
        {
            return isNotification ? null : Error(id, ex.Code, ex.Message);
        }
    }

    public static JsonObject Error(JsonNode? id, int code, string message) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id,
        ["error"] = new JsonObject { ["code"] = code, ["message"] = message },
    };

    private static JsonObject Initialize(JsonObject? parameters)
    {
        var requested = parameters?["protocolVersion"] is JsonValue v && v.TryGetValue(out string? s) ? s : null;
        var version = requested is not null && SupportedProtocolVersions.Contains(requested) ? requested : SupportedProtocolVersions[0];
        return new JsonObject
        {
            ["protocolVersion"] = version,
            ["capabilities"] = new JsonObject { ["tools"] = new JsonObject { ["listChanged"] = false } },
            ["serverInfo"] = new JsonObject { ["name"] = ServerName, ["version"] = "1.0.0" },
            ["instructions"] =
                "Legal document automation. Call describe_template before generate_document, and validate_matter " +
                "to find missing fields. Generated documents are drafts for a lawyer to review.",
        };
    }

    private static JsonArray ToolDefinitions() => new(
        Tool("list_templates", "List the available legal precedents (templates) with their source and licence.",
            new JsonObject()),
        Tool("describe_template", "Show the merge fields, optional fields, conditions and repeating rows a template uses.",
            new JsonObject { ["template_id"] = Str("Template id from list_templates") }, "template_id"),
        Tool("check_costs_disclosure",
            "Decide which costs disclosure the Legal Profession Uniform Law (NSW, Vic, WA) requires for an estimate.",
            new JsonObject
            {
                ["estimated_professional_fees"] = new JsonObject { ["type"] = "number", ["description"] = "Total legal costs excluding GST and disbursements, AUD" },
                ["commercial_or_government_client"] = new JsonObject { ["type"] = "boolean" },
                ["firm_always_gives_full_disclosure"] = new JsonObject { ["type"] = "boolean" },
            }, "estimated_professional_fees"),
        Tool("validate_matter", "Dry-run a matter against a template: rule errors (e.g. invalid ABN) and missing fields.",
            new JsonObject { ["template_id"] = Str("Template id"), ["matter"] = Obj("Matter data") }, "template_id", "matter"),
        Tool("generate_document", "Generate the .docx for a matter and save it to the output folder. Returns the file path.",
            new JsonObject { ["template_id"] = Str("Template id"), ["matter"] = Obj("Matter data") }, "template_id", "matter"));

    private async Task<JsonObject> CallToolAsync(JsonObject? parameters, CancellationToken ct)
    {
        var tool = Text(parameters, "name") ?? throw new McpException(-32602, "tools/call needs a tool name.");
        var args = parameters?["arguments"] as JsonObject ?? new JsonObject();

        try
        {
            object payload = tool switch
            {
                "list_templates" => catalog.GetAll(),
                "describe_template" => await DescribeAsync(RequiredText(args, "template_id"), ct),
                "check_costs_disclosure" => CheckDisclosure(args),
                "validate_matter" => await generator.ValidateAsync(RequiredText(args, "template_id"), MatterArg(args), ct),
                "generate_document" => await GenerateAsync(RequiredText(args, "template_id"), MatterArg(args), ct),
                _ => throw new McpException(-32602, $"Unknown tool: {tool}"),
            };
            return ToolResult(JsonSerializer.Serialize(payload, Json), isError: false);
        }
        catch (DocumentGenerationException ex)
        {
            // Tool-level failure: reported in the result so the model can read it and correct the input.
            return ToolResult(string.Join("\n", ex.Errors), isError: true);
        }
        catch (ArgumentException ex)
        {
            return ToolResult(ex.Message, isError: true);
        }
    }

    private async Task<object> DescribeAsync(string templateId, CancellationToken ct)
    {
        var descriptor = generator.Describe(templateId);
        var schema = TemplateInspector.Inspect(await store.GetAsync(descriptor.StorageKey, ct));
        return new { template = descriptor, schema };
    }

    private static object CheckDisclosure(JsonObject args)
    {
        if (!ValueFormatter.TryGetDecimal(args["estimated_professional_fees"], out var fees))
            throw new ArgumentException("estimated_professional_fees must be a number.");
        var decision = CostsDisclosureRule.Decide(fees,
            ValueFormatter.IsTruthy(args["commercial_or_government_client"]),
            ValueFormatter.IsTruthy(args["firm_always_gives_full_disclosure"]));
        return new { type = decision.Type.ToString(), decision.Reason, decision.Authority };
    }

    private async Task<object> GenerateAsync(string templateId, JsonObject matter, CancellationToken ct)
    {
        var document = await generator.GenerateAsync(templateId, matter, ct);
        Directory.CreateDirectory(outputDirectory);
        var path = Path.Combine(outputDirectory, document.FileName);
        await File.WriteAllBytesAsync(path, document.Content, ct);
        return new { path, fileName = document.FileName, bytes = document.Content.Length };
    }

    private static JsonObject MatterArg(JsonObject args) => args["matter"] switch
    {
        JsonObject obj => obj,
        JsonValue value when value.TryGetValue(out string? s) => DocumentGenerationService.ParseMatter(s!),
        _ => throw new ArgumentException("matter must be a JSON object."),
    };

    private static string RequiredText(JsonObject args, string key) =>
        Text(args, key) ?? throw new ArgumentException($"{key} is required.");

    private static string? Text(JsonObject? obj, string key) =>
        obj?[key] is JsonValue v && v.TryGetValue(out string? s) && !string.IsNullOrWhiteSpace(s) ? s : null;

    private static JsonObject ToolResult(string text, bool isError) => new()
    {
        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
        ["isError"] = isError,
    };

    private static JsonObject Tool(string name, string description, JsonObject properties, params string[] required) => new()
    {
        ["name"] = name,
        ["description"] = description,
        ["inputSchema"] = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = properties,
            ["required"] = new JsonArray(required.Select(r => (JsonNode?)JsonValue.Create(r)).ToArray()),
        },
    };

    private static JsonObject Str(string description) => new() { ["type"] = "string", ["description"] = description };

    private static JsonObject Obj(string description) => new() { ["type"] = "object", ["description"] = description };
}
