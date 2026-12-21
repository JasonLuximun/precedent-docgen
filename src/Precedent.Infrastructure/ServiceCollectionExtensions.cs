using Amazon.S3;
using Amazon.SQS;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Precedent.Core.Generation;
using Precedent.Core.Jobs;
using Precedent.Core.Rules;
using Precedent.Core.Storage;
using Precedent.Core.Templating;
using Precedent.Infrastructure.Aws;
using Precedent.Infrastructure.GoogleWorkspace;
using Precedent.Infrastructure.Http;
using Precedent.Infrastructure.MicrosoftGraph;
using Precedent.Infrastructure.MySql;

namespace Precedent.Infrastructure;

/// <summary>
/// One registration shared by the API, the Lambda worker and the MCP server. Every external dependency has a
/// local stand-in chosen by configuration, so the whole pipeline runs on a laptop with no AWS account:
/// <code>
/// Storage:Mode = FileSystem | S3     (Storage:Root, Storage:Bucket)
/// Queue:Mode   = InProcess  | Sqs    (Queue:QueueUrl)
/// Jobs:Mode    = InMemory   | MySql  (Jobs:ConnectionString)
/// Tokens:Microsoft, Tokens:Google    (development access tokens)
/// </code>
/// </summary>
public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddPrecedent(this IServiceCollection services, IConfiguration config)
    {
        var storage = config.GetSection("Storage");
        if (Is(storage, "S3"))
        {
            services.AddSingleton<IAmazonS3>(_ => new AmazonS3Client());
            services.AddSingleton<IDocumentStore>(sp => new S3DocumentStore(sp.GetRequiredService<IAmazonS3>(), Required(storage, "Bucket")));
        }
        else
        {
            services.AddSingleton<IDocumentStore>(_ => new FileSystemDocumentStore(storage["Root"] ?? RepoLocator.FindRoot()));
        }

        services.AddSingleton<ITemplateCatalog>(sp =>
            JsonTemplateCatalog.Parse(sp.GetRequiredService<IDocumentStore>().GetAsync(JsonTemplateCatalog.StorageKey).GetAwaiter().GetResult()));
        services.AddSingleton<ITemplateEngine, DocxTemplateEngine>();
        services.AddSingleton<IMatterEnricher, AbnEnricher>();
        services.AddSingleton<IMatterEnricher, CostsDisclosureEnricher>();
        services.AddSingleton<DocumentGenerationService>();

        var jobs = config.GetSection("Jobs");
        if (Is(jobs, "MySql"))
            services.AddSingleton<IJobStore>(_ => new MySqlJobStore(Required(jobs, "ConnectionString")));
        else
            services.AddSingleton<IJobStore, InMemoryJobStore>();

        services.AddTransient<JobProcessor>();

        var queue = config.GetSection("Queue");
        if (Is(queue, "Sqs"))
        {
            services.AddSingleton<IAmazonSQS>(_ => new AmazonSQSClient());
            services.AddSingleton<IJobQueue>(sp => new SqsJobQueue(sp.GetRequiredService<IAmazonSQS>(), Required(queue, "QueueUrl")));
        }
        else
        {
            services.AddTransient<IJobQueue, InProcessJobQueue>();
        }

        var tokens = config.GetSection("Tokens");
        services.AddSingleton<IAccessTokenProvider>(_ => new StaticAccessTokenProvider(new Dictionary<string, string>
        {
            [TokenProviders.Microsoft] = tokens["Microsoft"] ?? "",
            [TokenProviders.Google] = tokens["Google"] ?? "",
        }));

        services.AddHttpClient<MicrosoftGraphClient>(c => c.BaseAddress = new Uri(MicrosoftGraphClient.BaseAddress))
            .AddHttpMessageHandler(() => new RetryAfterHandler());
        services.AddHttpClient<GmailClient>(c => c.BaseAddress = new Uri(GmailClient.BaseAddress))
            .AddHttpMessageHandler(() => new RetryAfterHandler());

        services.AddTransient<IDocumentDelivery, OneDriveDelivery>();
        services.AddTransient<IDocumentDelivery, OutlookDraftDelivery>();
        services.AddTransient<IDocumentDelivery, GmailDraftDelivery>();

        return services;
    }

    private static bool Is(IConfigurationSection section, string mode) =>
        string.Equals(section["Mode"], mode, StringComparison.OrdinalIgnoreCase);

    private static string Required(IConfigurationSection section, string key) =>
        section[key] is { Length: > 0 } value
            ? value
            : throw new InvalidOperationException($"Configuration value {section.Path}:{key} is required.");
}
