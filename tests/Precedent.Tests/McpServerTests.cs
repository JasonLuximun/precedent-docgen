using System.Text.Json.Nodes;
using Precedent.Core.Generation;
using Precedent.Core.Storage;
using Precedent.Mcp;

namespace Precedent.Tests;

public class McpServerTests : IDisposable
{
    private readonly string _output = Path.Combine(Path.GetTempPath(), "precedent-mcp-" + Guid.NewGuid().ToString("N"));
    private readonly McpServer _server;

    public McpServerTests()
    {
        var store = new FileSystemDocumentStore(Repo.Root);
        var generator = Repo.Generator(store);
        var catalog = JsonTemplateCatalog.Parse(File.ReadAllBytes(Path.Combine(Repo.Root, "templates", "catalog.json")));
        _server = new McpServer(catalog, store, generator, _output);
    }

    public void Dispose()
    {
        if (Directory.Exists(_output)) Directory.Delete(_output, recursive: true);
    }

    private Task<JsonObject?> Send(string json) => _server.HandleAsync(JsonNode.Parse(json)!.AsObject());

    private static string ToolText(JsonObject response) =>
        response["result"]!["content"]![0]!["text"]!.GetValue<string>();

    [Fact]
    public async Task Initialize_negotiates_a_supported_protocol_version()
    {
        var response = await Send("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"test","version":"1"}}}""");

        Assert.Equal(1, response!["id"]!.GetValue<int>());
        Assert.Equal("2025-06-18", response["result"]!["protocolVersion"]!.GetValue<string>());
        Assert.NotNull(response["result"]!["capabilities"]!["tools"]);
    }

    [Fact]
    public async Task Notifications_get_no_reply()
    {
        Assert.Null(await Send("""{"jsonrpc":"2.0","method":"notifications/initialized"}"""));
    }

    [Fact]
    public async Task Lists_five_tools_with_json_schemas()
    {
        var response = await Send("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");

        var tools = response!["result"]!["tools"]!.AsArray();
        Assert.Equal(
            new[] { "list_templates", "describe_template", "check_costs_disclosure", "validate_matter", "generate_document" },
            tools.Select(t => t!["name"]!.GetValue<string>()));
        Assert.All(tools, t => Assert.Equal("object", t!["inputSchema"]!["type"]!.GetValue<string>()));
    }

    [Fact]
    public async Task Costs_disclosure_tool_applies_the_Uniform_Law_rule()
    {
        var response = await Send("""{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"check_costs_disclosure","arguments":{"estimated_professional_fees":4350}}}""");

        var result = JsonNode.Parse(ToolText(response!))!;
        Assert.Equal("Full", result["type"]!.GetValue<string>());
        Assert.False(response!["result"]!["isError"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Generate_tool_writes_the_docx()
    {
        var matter = File.ReadAllText(Path.Combine(Repo.Root, "samples", "nda-bluegum-acme.json"));
        var request = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = 4,
            ["method"] = "tools/call",
            ["params"] = new JsonObject
            {
                ["name"] = "generate_document",
                ["arguments"] = new JsonObject { ["template_id"] = "mutual-nda-cover-page", ["matter"] = JsonNode.Parse(matter) },
            },
        };

        var response = await _server.HandleAsync(request);

        var path = JsonNode.Parse(ToolText(response!))!["path"]!.GetValue<string>();
        Assert.True(File.Exists(path));
        Assert.Contains("Bluegum Robotics", Docx.AllText(File.ReadAllBytes(path)));
    }

    [Fact]
    public async Task Rule_failures_are_tool_errors_the_model_can_read()
    {
        var matter = File.ReadAllText(Path.Combine(Repo.Root, "samples", "nda-invalid-abn.json"));
        var request = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = 5,
            ["method"] = "tools/call",
            ["params"] = new JsonObject
            {
                ["name"] = "generate_document",
                ["arguments"] = new JsonObject { ["template_id"] = "mutual-nda-cover-page", ["matter"] = matter }, // as a JSON string
            },
        };

        var response = await _server.HandleAsync(request);

        Assert.True(response!["result"]!["isError"]!.GetValue<bool>());
        Assert.Contains("Party1.Abn", ToolText(response));
    }

    [Fact]
    public async Task Unknown_method_is_a_json_rpc_error()
    {
        var response = await Send("""{"jsonrpc":"2.0","id":6,"method":"resources/list"}""");

        Assert.Equal(-32601, response!["error"]!["code"]!.GetValue<int>());
    }
}
