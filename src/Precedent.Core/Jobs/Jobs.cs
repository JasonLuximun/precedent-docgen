using System.Collections.Concurrent;
using Precedent.Core.Generation;

namespace Precedent.Core.Jobs;

public enum JobStatus
{
    Pending,
    Processing,
    Completed,
    Failed,
}

/// <summary>Where to send the finished document, in addition to storing it.</summary>
public sealed record DeliveryOptions(
    string? OneDriveFolder = null,
    string? OutlookDraftTo = null,
    string? GmailDraftTo = null,
    string? EmailSubject = null);

public sealed record DeliveryReceipt(string Channel, string Reference);

/// <summary>The SQS message body. Deliberately tiny (claim check): the matter JSON lives in S3, state lives in the job store.</summary>
public sealed record GenerationJobMessage(Guid JobId);

public sealed class GenerationJob
{
    public required Guid Id { get; init; }
    public required string TemplateId { get; init; }
    public required string InputKey { get; init; }
    public DeliveryOptions? Delivery { get; init; }
    public JobStatus Status { get; set; } = JobStatus.Pending;
    public int Attempts { get; set; }
    public string? OutputKey { get; set; }
    public string? OutputFileName { get; set; }
    public List<string> Errors { get; set; } = [];
    public List<DeliveryReceipt> Deliveries { get; set; } = [];
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    public static GenerationJob New(string templateId, DeliveryOptions? delivery)
    {
        var id = Guid.NewGuid();
        return new GenerationJob { Id = id, TemplateId = templateId, InputKey = $"jobs/{id}/input.json", Delivery = delivery };
    }

    public GenerationJob Snapshot() => new()
    {
        Id = Id,
        TemplateId = TemplateId,
        InputKey = InputKey,
        Delivery = Delivery,
        Status = Status,
        Attempts = Attempts,
        OutputKey = OutputKey,
        OutputFileName = OutputFileName,
        Errors = [.. Errors],
        Deliveries = [.. Deliveries],
        CreatedAt = CreatedAt,
        UpdatedAt = UpdatedAt,
    };
}

public interface IJobStore
{
    Task CreateAsync(GenerationJob job, CancellationToken ct = default);
    Task<GenerationJob?> GetAsync(Guid id, CancellationToken ct = default);

    /// <summary>
    /// Claims a job for processing. Returns null when the job is unknown or already finished, which makes
    /// SQS at-least-once delivery safe: a duplicate message for a completed job is a no-op.
    /// A job left in Processing (worker crashed or timed out) can be claimed again.
    /// </summary>
    Task<GenerationJob?> TryBeginProcessingAsync(Guid id, CancellationToken ct = default);

    Task AddDeliveryAsync(Guid id, DeliveryReceipt receipt, CancellationToken ct = default);
    Task CompleteAsync(Guid id, string outputKey, string fileName, CancellationToken ct = default);
    Task FailAsync(Guid id, IReadOnlyList<string> errors, CancellationToken ct = default);
    Task RecordTransientErrorAsync(Guid id, string error, CancellationToken ct = default);
}

public interface IJobQueue
{
    Task SendAsync(GenerationJobMessage message, CancellationToken ct = default);
}

public interface IDocumentDelivery
{
    string Channel { get; }
    bool AppliesTo(DeliveryOptions options);
    Task<DeliveryReceipt> DeliverAsync(GeneratedDocument document, DeliveryOptions options, CancellationToken ct = default);
}

public sealed class InMemoryJobStore : IJobStore
{
    private readonly ConcurrentDictionary<Guid, GenerationJob> _jobs = new();
    private readonly Lock _gate = new();

    public Task CreateAsync(GenerationJob job, CancellationToken ct = default)
    {
        if (!_jobs.TryAdd(job.Id, job.Snapshot())) throw new InvalidOperationException($"Job {job.Id} already exists.");
        return Task.CompletedTask;
    }

    public Task<GenerationJob?> GetAsync(Guid id, CancellationToken ct = default)
    {
        lock (_gate) return Task.FromResult(_jobs.TryGetValue(id, out var job) ? job.Snapshot() : null);
    }

    public Task<GenerationJob?> TryBeginProcessingAsync(Guid id, CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (!_jobs.TryGetValue(id, out var job) || job.Status is JobStatus.Completed or JobStatus.Failed)
                return Task.FromResult<GenerationJob?>(null);
            job.Status = JobStatus.Processing;
            job.Attempts++;
            job.UpdatedAt = DateTimeOffset.UtcNow;
            return Task.FromResult<GenerationJob?>(job.Snapshot());
        }
    }

    public Task AddDeliveryAsync(Guid id, DeliveryReceipt receipt, CancellationToken ct = default) =>
        Update(id, job => job.Deliveries.Add(receipt));

    public Task CompleteAsync(Guid id, string outputKey, string fileName, CancellationToken ct = default) =>
        Update(id, job =>
        {
            job.Status = JobStatus.Completed;
            job.OutputKey = outputKey;
            job.OutputFileName = fileName;
        });

    public Task FailAsync(Guid id, IReadOnlyList<string> errors, CancellationToken ct = default) =>
        Update(id, job =>
        {
            job.Status = JobStatus.Failed;
            job.Errors.AddRange(errors);
        });

    public Task RecordTransientErrorAsync(Guid id, string error, CancellationToken ct = default) =>
        Update(id, job =>
        {
            job.Status = JobStatus.Pending;
            job.Errors.Add(error);
        });

    private Task Update(Guid id, Action<GenerationJob> change)
    {
        lock (_gate)
        {
            if (!_jobs.TryGetValue(id, out var job)) throw new KeyNotFoundException($"Job {id} not found.");
            change(job);
            job.UpdatedAt = DateTimeOffset.UtcNow;
        }
        return Task.CompletedTask;
    }
}
