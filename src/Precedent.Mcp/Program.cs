using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Precedent.Core.Generation;
using Precedent.Core.Storage;
using Precedent.Infrastructure;

namespace Precedent.Mcp;

/// <summary>
/// stdio entry point. stdout carries protocol messages only; diagnostics go to stderr.
/// Environment: PRECEDENT_Storage__Root (repo root, auto-detected), PRECEDENT_OutputDirectory (default ./output).
/// </summary>
public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        var config = new ConfigurationBuilder().AddEnvironmentVariables("PRECEDENT_").Build();
        var services = new ServiceCollection();
        services.AddLogging(); // no providers: nothing may write to stdout
        services.AddPrecedent(config);
        using var provider = services.BuildServiceProvider();

        var outputDirectory = config["OutputDirectory"] ?? Path.Combine(Environment.CurrentDirectory, "output");
        var server = new McpServer(
            provider.GetRequiredService<ITemplateCatalog>(),
            provider.GetRequiredService<IDocumentStore>(),
            provider.GetRequiredService<DocumentGenerationService>(),
            outputDirectory);

        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        using var input = new StreamReader(Console.OpenStandardInput(), utf8);
        await using var output = new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true };
        await Console.Error.WriteLineAsync($"{McpServer.ServerName} ready (output: {outputDirectory})");

        while (await input.ReadLineAsync() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;

            JsonObject? response;
            try
            {
                response = JsonNode.Parse(line) is JsonObject request
                    ? await server.HandleAsync(request)
                    : McpServer.Error(null, -32600, "Invalid request: expected a JSON object.");
            }
            catch (JsonException)
            {
                response = McpServer.Error(null, -32700, "Parse error.");
            }
            catch (Exception ex)
            {
                await Console.Error.WriteLineAsync(ex.ToString());
                response = McpServer.Error(null, -32603, "Internal error: " + ex.Message);
            }

            if (response is not null) await output.WriteLineAsync(response.ToJsonString());
        }

        return 0;
    }
}
