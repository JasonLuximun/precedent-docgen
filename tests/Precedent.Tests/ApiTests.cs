using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Precedent.Core.Storage;

namespace Precedent.Tests;

/// <summary>Runs the real API in memory: file-system storage, in-memory job store, in-process queue.</summary>
public class ApiTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly HttpClient _client = factory
        .WithWebHostBuilder(b => b.UseSetting("Storage:Root", Repo.Root))
        .CreateClient();

    private static JsonObject Body(string templateId, string sample) => new()
    {
        ["templateId"] = templateId,
        ["matter"] = JsonNode.Parse(File.ReadAllText(Path.Combine(Repo.Root, "samples", sample))),
    };

    [Fact]
    public async Task Lists_templates()
    {
        var templates = await _client.GetFromJsonAsync<JsonArray>("/api/v1/templates");
        Assert.Equal(2, templates!.Count);
    }

    [Fact]
    public async Task Generates_a_docx_synchronously()
    {
        var response = await _client.PostAsJsonAsync("/api/v1/documents", Body("mutual-nda-cover-page", "nda-bluegum-acme.json"));

        response.EnsureSuccessStatusCode();
        Assert.Equal(ContentTypes.Docx, response.Content.Headers.ContentType!.MediaType);
        Assert.Contains("Acme Analytics", Docx.AllText(await response.Content.ReadAsByteArrayAsync()));
    }

    [Fact]
    public async Task Invalid_ABN_is_a_400_validation_problem()
    {
        var response = await _client.PostAsJsonAsync("/api/v1/documents", Body("mutual-nda-cover-page", "nda-invalid-abn.json"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Party1.Abn", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Async_job_is_accepted_then_completed_and_downloadable()
    {
        var accepted = await _client.PostAsJsonAsync("/api/v1/jobs", Body("engagement-letter-costs-disclosure-nsw", "engagement-standard-disclosure.json"));
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);

        var job = await accepted.Content.ReadFromJsonAsync<JsonObject>();
        var location = accepted.Headers.Location!.ToString();
        Assert.Equal($"/api/v1/jobs/{job!["id"]}", location);

        var status = await _client.GetFromJsonAsync<JsonObject>(location);
        Assert.Equal("Completed", status!["status"]!.GetValue<string>());

        var document = await _client.GetByteArrayAsync(location + "/document");
        Assert.Contains("uniform standard costs disclosure form", Docx.AllText(document));
    }

    [Fact]
    public async Task Unknown_template_is_404()
    {
        var response = await _client.PostAsJsonAsync("/api/v1/documents", Body("nope", "nda-bluegum-acme.json"));
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
