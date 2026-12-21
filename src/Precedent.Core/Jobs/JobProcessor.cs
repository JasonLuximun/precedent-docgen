using System.Text;
using Microsoft.Extensions.Logging;
using Precedent.Core.Generation;
using Precedent.Core.Storage;
using Precedent.Core.Templating;

namespace Precedent.Core.Jobs;

public enum JobOutcome
{
    Completed,
    FailedPermanently,
    Skipped,
}

/// <summary>
/// Processes one generation job. Shared by the SQS Lambda worker and the in-process queue used locally.
/// Failure policy:
/// <list type="bullet">
/// <item>Template or data problems (DocumentGenerationException): job marked Failed, no retry. Retrying cannot fix them.</item>
/// <item>Anything else (S3 throttling, Graph 5xx, timeouts): recorded, then rethrown so SQS redelivers it;
/// after maxReceiveCount the message lands in the dead-letter queue.</item>
/// </list>
/// </summary>
public sealed class JobProcessor(
    IJobStore jobs,
    IDocumentStore store,
    DocumentGenerationService generator,
    IEnumerable<IDocumentDelivery> deliveries,
    ILogger<JobProcessor> logger)
{
    public async Task<JobOutcome> ProcessAsync(Guid jobId, CancellationToken ct = default)
    {
        var job = await jobs.TryBeginProcessingAsync(jobId, ct);
        if (job is null)
        {
            logger.LogInformation("Job {JobId} is unknown or already finished; skipping duplicate delivery", jobId);
            return JobOutcome.Skipped;
        }

        try
        {
            var input = await store.GetAsync(job.InputKey, ct);
            var matter = DocumentGenerationService.ParseMatter(Encoding.UTF8.GetString(input));
            var document = await generator.GenerateAsync(job.TemplateId, matter, ct);

            var outputKey = $"jobs/{job.Id}/{document.FileName}";
            await store.PutAsync(outputKey, document.Content, ContentTypes.Docx, ct);

            if (job.Delivery is { } options)
            {
                foreach (var delivery in deliveries.Where(d => d.AppliesTo(options)))
                {
                    // A retry after a partial failure skips channels that already succeeded (no duplicate drafts).
                    if (job.Deliveries.Any(r => r.Channel == delivery.Channel)) continue;
                    var receipt = await delivery.DeliverAsync(document, options, ct);
                    await jobs.AddDeliveryAsync(job.Id, receipt, ct);
                }
            }

            await jobs.CompleteAsync(job.Id, outputKey, document.FileName, ct);
            logger.LogInformation("Job {JobId} completed: {Template} -> {OutputKey}", job.Id, job.TemplateId, outputKey);
            return JobOutcome.Completed;
        }
        catch (DocumentGenerationException ex)
        {
            logger.LogWarning("Job {JobId} failed permanently: {Errors}", job.Id, string.Join("; ", ex.Errors));
            await jobs.FailAsync(job.Id, ex.Errors, ct);
            return JobOutcome.FailedPermanently;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Job {JobId} hit a transient error on attempt {Attempt}; it will be retried", job.Id, job.Attempts);
            await jobs.RecordTransientErrorAsync(job.Id, ex.Message, CancellationToken.None);
            throw;
        }
    }
}

/// <summary>Local-development queue: runs the job immediately instead of going through SQS.</summary>
public sealed class InProcessJobQueue(JobProcessor processor) : IJobQueue
{
    public async Task SendAsync(GenerationJobMessage message, CancellationToken ct = default)
    {
        try
        {
            await processor.ProcessAsync(message.JobId, ct);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // Already recorded on the job by the processor; the caller polls job status.
        }
    }
}
