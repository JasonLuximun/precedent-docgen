using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Precedent.Infrastructure.GoogleWorkspace;
using Precedent.Infrastructure.Http;
using Precedent.Infrastructure.MicrosoftGraph;

namespace Precedent.Tests;

public class IntegrationClientTests
{
    private static readonly IAccessTokenProvider Tokens = new StaticAccessTokenProvider(new Dictionary<string, string>
    {
        [TokenProviders.Microsoft] = "ms-token",
        [TokenProviders.Google] = "google-token",
    });

    private static readonly byte[] Document = "fake docx bytes"u8.ToArray();

    [Fact]
    public async Task OneDrive_upload_escapes_each_path_segment_and_sends_bearer_token()
    {
        var handler = new FakeHttpHandler().Reply(HttpStatusCode.Created, """{"id":"item-1","webUrl":"https://contoso-my.sharepoint.com/x"}""");
        var graph = new MicrosoftGraphClient(new HttpClient(handler) { BaseAddress = new Uri(MicrosoftGraphClient.BaseAddress) }, Tokens);

        var item = await graph.UploadToOneDriveAsync("/Matters/HL-2026-0418/", "Mutual NDA - A & B.docx", Document);

        var (request, _) = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Put, request.Method);
        Assert.Equal(
            "https://graph.microsoft.com/v1.0/me/drive/root:/Matters/HL-2026-0418/Mutual%20NDA%20-%20A%20%26%20B.docx:/content",
            request.RequestUri!.AbsoluteUri);
        Assert.Equal(new AuthenticationHeaderValue("Bearer", "ms-token"), request.Headers.Authorization);
        Assert.Equal("https://contoso-my.sharepoint.com/x", item.WebUrl);
    }

    [Fact]
    public async Task Outlook_draft_carries_the_document_as_a_base64_file_attachment()
    {
        var handler = new FakeHttpHandler().Reply(HttpStatusCode.Created, """{"id":"msg-1"}""");
        var graph = new MicrosoftGraphClient(new HttpClient(handler) { BaseAddress = new Uri(MicrosoftGraphClient.BaseAddress) }, Tokens);

        var id = await graph.CreateOutlookDraftAsync("client@example.com", "Your NDA", "<p>Hi</p>", "NDA.docx", Document);

        var (request, body) = Assert.Single(handler.Requests);
        Assert.Equal("msg-1", id);
        Assert.EndsWith("/v1.0/me/messages", request.RequestUri!.AbsolutePath);
        var json = JsonNode.Parse(body)!;
        Assert.Equal("client@example.com", json["toRecipients"]![0]!["emailAddress"]!["address"]!.GetValue<string>());
        var attachment = json["attachments"]![0]!;
        Assert.Equal("#microsoft.graph.fileAttachment", attachment["@odata.type"]!.GetValue<string>());
        Assert.Equal(Convert.ToBase64String(Document), attachment["contentBytes"]!.GetValue<string>());
    }

    [Fact]
    public async Task Graph_error_surfaces_status_code()
    {
        var handler = new FakeHttpHandler().Reply(HttpStatusCode.Forbidden, """{"error":{"code":"accessDenied"}}""");
        var graph = new MicrosoftGraphClient(new HttpClient(handler) { BaseAddress = new Uri(MicrosoftGraphClient.BaseAddress) }, Tokens);

        var ex = await Assert.ThrowsAsync<WorkspaceApiException>(() => graph.UploadToOneDriveAsync("Matters", "a.docx", Document));
        Assert.Equal(HttpStatusCode.Forbidden, ex.StatusCode);
    }

    [Fact]
    public async Task Gmail_draft_is_base64url_MIME_with_the_attachment()
    {
        var handler = new FakeHttpHandler().Reply(HttpStatusCode.OK, """{"id":"r-123","message":{"id":"m-1"}}""");
        var gmail = new GmailClient(new HttpClient(handler) { BaseAddress = new Uri(GmailClient.BaseAddress) }, Tokens);

        var id = await gmail.CreateDraftAsync("client@example.com", "Engagement letter", "Attached.", "Letter.docx", Document);

        var (request, body) = Assert.Single(handler.Requests);
        Assert.Equal("r-123", id);
        Assert.Equal("https://gmail.googleapis.com/gmail/v1/users/me/drafts", request.RequestUri!.AbsoluteUri);
        Assert.Equal("google-token", request.Headers.Authorization!.Parameter);

        var raw = JsonNode.Parse(body)!["message"]!["raw"]!.GetValue<string>();
        Assert.DoesNotContain('+', raw);
        Assert.DoesNotContain('/', raw);
        Assert.DoesNotContain('=', raw);
        var mime = Encoding.ASCII.GetString(FromBase64Url(raw));
        Assert.Contains("To: client@example.com", mime);
        Assert.Contains("Content-Disposition: attachment; filename=\"Letter.docx\"", mime);
        Assert.Contains(Convert.ToBase64String(Document), mime);
    }

    [Fact]
    public async Task Retry_handler_waits_for_Retry_After_then_succeeds()
    {
        var waits = new List<TimeSpan>();
        var fake = new FakeHttpHandler()
            .Reply(HttpStatusCode.TooManyRequests, configure: r => r.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(2)))
            .Reply(HttpStatusCode.ServiceUnavailable)
            .Reply(HttpStatusCode.OK, """{"id":"ok"}""");
        var retry = new RetryAfterHandler(maxRetries: 3, delay: (wait, _) => { waits.Add(wait); return Task.CompletedTask; })
        {
            InnerHandler = fake,
        };
        var client = new HttpClient(retry) { BaseAddress = new Uri("https://example.test/") };

        var response = await client.GetAsync("resource");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(3, fake.Requests.Count);
        Assert.Equal(TimeSpan.FromSeconds(2), waits[0]);       // honoured the server's Retry-After
        Assert.Equal(TimeSpan.FromSeconds(1), waits[1]);       // exponential fallback: 500ms * 2^1
    }

    [Fact]
    public async Task Retry_handler_gives_up_after_max_retries()
    {
        var fake = new FakeHttpHandler().Reply(HttpStatusCode.ServiceUnavailable).Reply(HttpStatusCode.ServiceUnavailable);
        var retry = new RetryAfterHandler(maxRetries: 1, delay: (_, _) => Task.CompletedTask) { InnerHandler = fake };

        var response = await new HttpClient(retry).GetAsync("https://example.test/");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(2, fake.Requests.Count);
    }

    private static byte[] FromBase64Url(string s)
    {
        var padded = s.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(padded.PadRight(padded.Length + (4 - padded.Length % 4) % 4, '='));
    }
}
