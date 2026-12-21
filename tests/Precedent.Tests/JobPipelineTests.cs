using System.Text;
using System.Text.Json;
using Amazon.Lambda.SQSEvents;
using Amazon.Lambda.TestUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Precedent.Core.Generation;
using Precedent.Core.Jobs;
using Precedent.Core.Storage;
using Precedent.Worker;

namespace Precedent.Tests;

/// <summary>Store that reads templates from the repo and keeps writes in memory; can be told to fail.</summary>
internal sealed class TestStore : IDocumentStore
{
    private readonly FileSystemDocumentStore _repo = new(Repo.Root);
    public Dictionary<string, byte[]> Written { get; } = new();
    public int FailPutsRemaining { get; set; }

    public Task<byte[]> GetAsync(string key, CancellationToken ct = default) =>
        Written.TryGetValue(key, out var bytes) ? Task.FromResult(bytes) : _repo.GetAsync(key, ct);

    public Task PutAsync(string key, byte[] content, string contentType, CancellationToken ct = default)
    {
        if (FailPutsRemaining-- > 0) throw new IOException("Simulated S3 throttling");
        Written[key] = content;
        return Task.CompletedTask;
    }

    public Task<bool> ExistsAsync(string key, CancellationToken ct = default) =>
        Task.FromResult(Written.ContainsKey(key));
}

internal sealed class RecordingDelivery(string channel) : IDocumentDelivery
{
    public int Calls { get; private set; }
    public bool FailNext { get; set; }
    public string Channel => channel;
    public bool AppliesTo(DeliveryOptions options) => true;

    public Task<DeliveryReceipt> DeliverAsync(GeneratedDocument document, DeliveryOptions options, CancellationToken ct = default)
    {
        Calls++;
        if (FailNext)
        {
            FailNext = false;
            throw new HttpRequestException("Simulated 503 from Graph");
        }
        return Task.FromResult(new DeliveryReceipt(Channel, $"{channel}-ref-{Calls}"));
    }
}

public class JobProcessorTests
{
    private readonly TestStore _store = new();
    private readonly InMemoryJobStore _jobs = new();

    private JobProcessor Processor(params IDocumentDelivery[] deliveries) =>
        new(_jobs, _store, Repo.Generator(_store), deliveries, NullLogger<JobProcessor>.Instance);

    private async Task<GenerationJob> Enqueue(string templateId, string sample, DeliveryOptions? delivery = null)
    {
        var job = GenerationJob.New(templateId, delivery);
        var json = File.ReadAllBytes(Path.Combine(Repo.Root, "samples", sample));
        await _store.PutAsync(job.InputKey, json, ContentTypes.Json);
        await _jobs.CreateAsync(job);
        return job;
    }

    [Fact]
    public async Task Completes_job_and_stores_the_document_under_the_job_prefix()
    {
        var job = await Enqueue("engagement-letter-costs-disclosure-nsw", "engagement-full-disclosure.json");

        var outcome = await Processor().ProcessAsync(job.Id);

        var saved = await _jobs.GetAsync(job.Id);
        Assert.Equal(JobOutcome.Completed, outcome);
        Assert.Equal(JobStatus.Completed, saved!.Status);
        Assert.StartsWith($"jobs/{job.Id}/Engagement letter - Ms Jane Citizen", saved.OutputKey);
        Assert.True(_store.Written.ContainsKey(saved.OutputKey!));
    }

    [Fact]
    public async Task Bad_data_fails_permanently_without_throwing_so_SQS_does_not_retry()
    {
        var job = await Enqueue("mutual-nda-cover-page", "nda-invalid-abn.json");

        var outcome = await Processor().ProcessAsync(job.Id);

        var saved = await _jobs.GetAsync(job.Id);
        Assert.Equal(JobOutcome.FailedPermanently, outcome);
        Assert.Equal(JobStatus.Failed, saved!.Status);
        Assert.Contains(saved.Errors, e => e.Contains("Party1.Abn"));
    }

    [Fact]
    public async Task Transient_failure_is_recorded_and_rethrown_then_succeeds_on_redelivery()
    {
        var job = await Enqueue("mutual-nda-cover-page", "nda-bluegum-acme.json");
        _store.FailPutsRemaining = 1;
        var processor = Processor();

        await Assert.ThrowsAsync<IOException>(() => processor.ProcessAsync(job.Id));
        Assert.Equal(JobStatus.Pending, (await _jobs.GetAsync(job.Id))!.Status);

        Assert.Equal(JobOutcome.Completed, await processor.ProcessAsync(job.Id));
        Assert.Equal(2, (await _jobs.GetAsync(job.Id))!.Attempts);
    }

    [Fact]
    public async Task Duplicate_message_for_a_completed_job_is_skipped()
    {
        var job = await Enqueue("mutual-nda-cover-page", "nda-bluegum-acme.json");
        var processor = Processor();
        await processor.ProcessAsync(job.Id);

        Assert.Equal(JobOutcome.Skipped, await processor.ProcessAsync(job.Id));
    }

    [Fact]
    public async Task Retry_after_partial_delivery_does_not_create_duplicate_drafts()
    {
        var job = await Enqueue("mutual-nda-cover-page", "nda-bluegum-acme.json", new DeliveryOptions(OutlookDraftTo: "lawyer@example.com"));
        var onedrive = new RecordingDelivery("onedrive");
        var outlook = new RecordingDelivery("outlook") { FailNext = true };
        var processor = Processor(onedrive, outlook);

        await Assert.ThrowsAsync<HttpRequestException>(() => processor.ProcessAsync(job.Id));
        await processor.ProcessAsync(job.Id);

        var saved = await _jobs.GetAsync(job.Id);
        Assert.Equal(1, onedrive.Calls);  // succeeded first time, skipped on retry
        Assert.Equal(2, outlook.Calls);   // failed, then succeeded
        Assert.Equal(new[] { "onedrive", "outlook" }, saved!.Deliveries.Select(d => d.Channel));
    }
}

public class WorkerFunctionTests
{
    [Fact]
    public async Task Returns_only_the_failed_message_ids_as_batch_item_failures()
    {
        var store = new TestStore();
        var jobs = new InMemoryJobStore();
        var services = new ServiceCollection()
            .AddLogging()
            .AddSingleton<IJobStore>(jobs)
            .AddSingleton<IDocumentStore>(store)
            .AddSingleton(Repo.Generator(store))
            .AddTransient<JobProcessor>()
            .BuildServiceProvider();

        var good = GenerationJob.New("mutual-nda-cover-page", null);
        await store.PutAsync(good.InputKey, File.ReadAllBytes(Path.Combine(Repo.Root, "samples", "nda-bluegum-acme.json")), ContentTypes.Json);
        await jobs.CreateAsync(good);

        var sqsEvent = new SQSEvent
        {
            Records =
            [
                new SQSEvent.SQSMessage { MessageId = "m-good", Body = JsonSerializer.Serialize(new GenerationJobMessage(good.Id), new JsonSerializerOptions(JsonSerializerDefaults.Web)) },
                new SQSEvent.SQSMessage { MessageId = "m-poison", Body = "not json" },
            ],
        };

        var response = await new Function(services).FunctionHandler(sqsEvent, new TestLambdaContext { RemainingTime = TimeSpan.FromSeconds(30) });

        var failure = Assert.Single(response.BatchItemFailures);
        Assert.Equal("m-poison", failure.ItemIdentifier);
        Assert.Equal(JobStatus.Completed, (await jobs.GetAsync(good.Id))!.Status);
    }
}
