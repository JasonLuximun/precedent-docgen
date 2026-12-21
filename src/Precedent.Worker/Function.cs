using System.Text.Json;
using Amazon.Lambda.Core;
using Amazon.Lambda.Serialization.SystemTextJson;
using Amazon.Lambda.SQSEvents;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Precedent.Core.Jobs;
using Precedent.Infrastructure;

[assembly: LambdaSerializer(typeof(DefaultLambdaJsonSerializer))]

namespace Precedent.Worker;

/// <summary>
/// SQS-triggered Lambda. Handler: Precedent.Worker::Precedent.Worker.Function::FunctionHandler
/// Uses partial batch responses (ReportBatchItemFailures): only the messages that failed are returned to the
/// queue, so one bad job does not force the whole batch to be reprocessed.
/// </summary>
public sealed class Function
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly IServiceProvider _services;
    private readonly ILogger<Function> _logger;

    /// <summary>Used by the Lambda runtime. Built once per execution environment and reused across invocations.</summary>
    public Function() : this(BuildServices()) { }

    public Function(IServiceProvider services)
    {
        _services = services;
        _logger = services.GetRequiredService<ILogger<Function>>();
    }

    public static IServiceProvider BuildServices()
    {
        var config = new ConfigurationBuilder().AddEnvironmentVariables().Build();
        var services = new ServiceCollection();
        services.AddLogging(logging => logging.AddConsole());
        services.AddPrecedent(config);
        return services.BuildServiceProvider();
    }

    public async Task<SQSBatchResponse> FunctionHandler(SQSEvent sqsEvent, ILambdaContext context)
    {
        var failures = new List<SQSBatchResponse.BatchItemFailure>();
        var processor = _services.GetRequiredService<JobProcessor>();

        foreach (var record in sqsEvent.Records)
        {
            try
            {
                var message = JsonSerializer.Deserialize<GenerationJobMessage>(record.Body, Json)
                              ?? throw new JsonException("Empty message body.");

                // Stop before Lambda's hard timeout so the job is recorded as a transient error, not lost mid-write.
                var budget = context.RemainingTime - TimeSpan.FromSeconds(5);
                using var cts = new CancellationTokenSource(budget > TimeSpan.FromSeconds(1) ? budget : TimeSpan.FromSeconds(1));

                var outcome = await processor.ProcessAsync(message.JobId, cts.Token);
                _logger.LogInformation("Message {MessageId} for job {JobId}: {Outcome}", record.MessageId, message.JobId, outcome);
            }
            catch (Exception ex)
            {
                // Transient failures and malformed messages go back to the queue; after maxReceiveCount
                // SQS moves them to the dead-letter queue for inspection.
                _logger.LogWarning(ex, "Message {MessageId} failed and will be retried", record.MessageId);
                failures.Add(new SQSBatchResponse.BatchItemFailure { ItemIdentifier = record.MessageId });
            }
        }

        return new SQSBatchResponse { BatchItemFailures = failures };
    }
}
