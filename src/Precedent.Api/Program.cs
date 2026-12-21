using Amazon.Lambda.AspNetCoreServer.Hosting;
using System.Text;
using System.Text.Json.Nodes;
using Precedent.Core.Generation;
using Precedent.Core.Jobs;
using Precedent.Core.Storage;
using Precedent.Core.Templating;
using Precedent.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddPrecedent(builder.Configuration);
builder.Services.AddProblemDetails();
// Runs unchanged behind API Gateway on Lambda; no effect when hosted locally with Kestrel.
builder.Services.AddAWSLambdaHosting(LambdaEventSource.HttpApi);

var app = builder.Build();
app.UseExceptionHandler();

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

var api = app.MapGroup("/api/v1");

api.MapGet("/templates", (ITemplateCatalog catalog) => Results.Ok(catalog.GetAll()));

api.MapGet("/templates/{id}/schema", async (string id, ITemplateCatalog catalog, IDocumentStore store, CancellationToken ct) =>
{
    if (!catalog.TryGet(id, out var descriptor)) return Results.NotFound();
    var schema = TemplateInspector.Inspect(await store.GetAsync(descriptor.StorageKey, ct));
    return Results.Ok(new { template = descriptor, schema });
});

// Synchronous generation: small documents, returned in the response body.
api.MapPost("/documents", async (GenerateRequest request, DocumentGenerationService generator, CancellationToken ct) =>
{
    try
    {
        var document = await generator.GenerateAsync(request.TemplateId, request.Matter, ct);
        return Results.File(document.Content, ContentTypes.Docx, document.FileName);
    }
    catch (DocumentGenerationException ex)
    {
        return Problem(ex);
    }
});

// Dry run: which fields are missing and which rules fail, without generating anything.
api.MapPost("/documents/validate", async (GenerateRequest request, DocumentGenerationService generator, CancellationToken ct) =>
{
    try
    {
        return Results.Ok(await generator.ValidateAsync(request.TemplateId, request.Matter, ct));
    }
    catch (DocumentGenerationException ex)
    {
        return Problem(ex);
    }
});

// Asynchronous generation: matter stored in S3, job id queued on SQS, worker Lambda does the rest.
api.MapPost("/jobs", async (CreateJobRequest request, ITemplateCatalog catalog, IDocumentStore store, IJobStore jobs,
    IJobQueue queue, CancellationToken ct) =>
{
    if (!catalog.TryGet(request.TemplateId, out var descriptor))
        return Problem(new TemplateNotFoundException(request.TemplateId));

    var job = GenerationJob.New(descriptor.Id, request.Delivery);
    await store.PutAsync(job.InputKey, Encoding.UTF8.GetBytes(request.Matter.ToJsonString()), ContentTypes.Json, ct);
    await jobs.CreateAsync(job, ct);
    await queue.SendAsync(new GenerationJobMessage(job.Id), ct);

    var current = await jobs.GetAsync(job.Id, ct) ?? job;
    return Results.Accepted($"/api/v1/jobs/{job.Id}", JobView.From(current));
});

api.MapGet("/jobs/{id:guid}", async (Guid id, IJobStore jobs, CancellationToken ct) =>
    await jobs.GetAsync(id, ct) is { } job ? Results.Ok(JobView.From(job)) : Results.NotFound());

api.MapGet("/jobs/{id:guid}/document", async (Guid id, IJobStore jobs, IDocumentStore store, CancellationToken ct) =>
{
    var job = await jobs.GetAsync(id, ct);
    if (job is null) return Results.NotFound();
    if (job.Status != JobStatus.Completed || job.OutputKey is null)
        return Results.Conflict(new { message = $"Job is {job.Status}.", status = job.Status.ToString() });
    return Results.File(await store.GetAsync(job.OutputKey, ct), ContentTypes.Docx, job.OutputFileName);
});

app.Run();

static IResult Problem(DocumentGenerationException ex) => ex switch
{
    TemplateNotFoundException => Results.Problem(ex.Message, statusCode: StatusCodes.Status404NotFound),
    TemplateFormatException => Results.Problem(ex.Message, statusCode: StatusCodes.Status500InternalServerError, title: "Template error"),
    _ => Results.ValidationProblem(new Dictionary<string, string[]> { ["matter"] = ex.Errors.ToArray() }),
};

public sealed record GenerateRequest(string TemplateId, JsonObject Matter);

public sealed record CreateJobRequest(string TemplateId, JsonObject Matter, DeliveryOptions? Delivery);

public sealed record JobView(Guid Id, string TemplateId, string Status, int Attempts, string? FileName,
    IReadOnlyList<string> Errors, IReadOnlyList<DeliveryReceipt> Deliveries, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt)
{
    public static JobView From(GenerationJob job) => new(job.Id, job.TemplateId, job.Status.ToString(), job.Attempts,
        job.OutputFileName, job.Errors, job.Deliveries, job.CreatedAt, job.UpdatedAt);
}

public partial class Program
{
}
