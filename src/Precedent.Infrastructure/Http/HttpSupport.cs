using System.Net;
using System.Net.Http.Headers;

namespace Precedent.Infrastructure.Http;

/// <summary>
/// Supplies OAuth access tokens for the workspace APIs. In production this wraps the user's delegated
/// tokens (MSAL for Microsoft, Google OAuth for Gmail) stored after consent; here it is an interface so the
/// integrations can be tested without a tenant.
/// </summary>
public interface IAccessTokenProvider
{
    Task<string> GetAccessTokenAsync(string provider, CancellationToken ct = default);
}

public static class TokenProviders
{
    public const string Microsoft = "microsoft";
    public const string Google = "google";
}

/// <summary>Development provider: reads tokens from configuration (for example a token pasted from Graph Explorer).</summary>
public sealed class StaticAccessTokenProvider(IReadOnlyDictionary<string, string> tokens) : IAccessTokenProvider
{
    public Task<string> GetAccessTokenAsync(string provider, CancellationToken ct = default) =>
        tokens.TryGetValue(provider, out var token) && !string.IsNullOrWhiteSpace(token)
            ? Task.FromResult(token)
            : throw new InvalidOperationException($"No access token configured for '{provider}'.");
}

/// <summary>
/// Retries throttled or unavailable responses (429, 503, 504), honouring the Retry-After header that both
/// Microsoft Graph and Google APIs send when throttling. Other failures pass straight through.
/// </summary>
public sealed class RetryAfterHandler : DelegatingHandler
{
    private readonly int _maxRetries;
    private readonly TimeSpan _maxDelay;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    public RetryAfterHandler(int maxRetries = 3, TimeSpan? maxDelay = null, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _maxRetries = maxRetries;
        _maxDelay = maxDelay ?? TimeSpan.FromSeconds(30);
        _delay = delay ?? ((wait, token) => Task.Delay(wait, token));
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            var response = await base.SendAsync(request, ct);
            if (!IsRetryable(response.StatusCode) || attempt >= _maxRetries) return response;

            var wait = RetryDelay(response.Headers.RetryAfter, attempt);
            response.Dispose();
            await _delay(wait, ct);
        }
    }

    private static bool IsRetryable(HttpStatusCode status) =>
        status is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout;

    private TimeSpan RetryDelay(RetryConditionHeaderValue? retryAfter, int attempt)
    {
        TimeSpan wait;
        if (retryAfter?.Delta is { } delta) wait = delta;
        else if (retryAfter?.Date is { } date) wait = date - DateTimeOffset.UtcNow;
        else wait = TimeSpan.FromMilliseconds(500 * Math.Pow(2, attempt)); // exponential backoff fallback

        if (wait < TimeSpan.Zero) wait = TimeSpan.Zero;
        return wait > _maxDelay ? _maxDelay : wait;
    }
}

public sealed class WorkspaceApiException(string api, HttpStatusCode status, string body)
    : Exception($"{api} returned {(int)status} {status}: {Truncate(body)}")
{
    public HttpStatusCode StatusCode { get; } = status;

    private static string Truncate(string s) => s.Length > 500 ? s[..500] + "..." : s;
}

internal static class HttpExtensions
{
    public static async Task<string> ReadSuccessAsync(this HttpResponseMessage response, string api, CancellationToken ct)
    {
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode) throw new WorkspaceApiException(api, response.StatusCode, body);
        return body;
    }

    public static void Bearer(this HttpRequestMessage request, string token) =>
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
}
