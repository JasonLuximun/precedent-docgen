using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Precedent.Core.Generation;
using Precedent.Core.Jobs;
using Precedent.Core.Storage;
using Precedent.Infrastructure.Http;

namespace Precedent.Infrastructure.MicrosoftGraph;

/// <summary>
/// Thin Microsoft Graph v1.0 client over HttpClient (base address https://graph.microsoft.com/v1.0/),
/// covering the two calls a document-automation product needs: save to OneDrive and draft an Outlook email.
/// Delegated permissions required: Files.ReadWrite and Mail.ReadWrite.
/// </summary>
public sealed class MicrosoftGraphClient(HttpClient http, IAccessTokenProvider tokens)
{
    public const string BaseAddress = "https://graph.microsoft.com/v1.0/";

    /// <summary>
    /// Simple upload (PUT .../content). Graph replaces an existing file at the same path by default, which
    /// keeps retries idempotent. Very large files would need an upload session instead.
    /// </summary>
    public async Task<DriveItemRef> UploadToOneDriveAsync(string folderPath, string fileName, byte[] content, CancellationToken ct = default)
    {
        var path = string.Join('/', folderPath.Split('/', StringSplitOptions.RemoveEmptyEntries).Append(fileName).Select(s => Uri.EscapeDataString(s)));
        using var request = new HttpRequestMessage(HttpMethod.Put, $"me/drive/root:/{path}:/content")
        {
            Content = new ByteArrayContent(content),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue(ContentTypes.Docx);
        request.Bearer(await tokens.GetAccessTokenAsync(TokenProviders.Microsoft, ct));

        using var response = await http.SendAsync(request, ct);
        var item = JsonNode.Parse(await response.ReadSuccessAsync("Microsoft Graph (OneDrive)", ct));
        return new DriveItemRef(item?["id"]?.GetValue<string>() ?? "", item?["webUrl"]?.GetValue<string>() ?? "");
    }

    /// <summary>
    /// Creates a draft in the signed-in user's mailbox with the document attached, so the lawyer reviews and
    /// sends it. Inline attachments in this call must be small (Graph's limit is a few MB).
    /// </summary>
    public async Task<string> CreateOutlookDraftAsync(string to, string subject, string htmlBody, string attachmentName,
        byte[] attachment, CancellationToken ct = default)
    {
        var message = new JsonObject
        {
            ["subject"] = subject,
            ["body"] = new JsonObject { ["contentType"] = "HTML", ["content"] = htmlBody },
            ["toRecipients"] = new JsonArray(new JsonObject
            {
                ["emailAddress"] = new JsonObject { ["address"] = to },
            }),
            ["attachments"] = new JsonArray(new JsonObject
            {
                ["@odata.type"] = "#microsoft.graph.fileAttachment",
                ["name"] = attachmentName,
                ["contentType"] = ContentTypes.Docx,
                ["contentBytes"] = Convert.ToBase64String(attachment),
            }),
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, "me/messages")
        {
            Content = new StringContent(message.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Bearer(await tokens.GetAccessTokenAsync(TokenProviders.Microsoft, ct));

        using var response = await http.SendAsync(request, ct);
        var created = JsonNode.Parse(await response.ReadSuccessAsync("Microsoft Graph (Outlook)", ct));
        return created?["id"]?.GetValue<string>() ?? "";
    }
}

public sealed record DriveItemRef(string Id, string WebUrl);

public sealed class OneDriveDelivery(MicrosoftGraphClient graph) : IDocumentDelivery
{
    public string Channel => "onedrive";

    public bool AppliesTo(DeliveryOptions options) => !string.IsNullOrWhiteSpace(options.OneDriveFolder);

    public async Task<DeliveryReceipt> DeliverAsync(GeneratedDocument document, DeliveryOptions options, CancellationToken ct = default)
    {
        var item = await graph.UploadToOneDriveAsync(options.OneDriveFolder!, document.FileName, document.Content, ct);
        return new DeliveryReceipt(Channel, string.IsNullOrEmpty(item.WebUrl) ? item.Id : item.WebUrl);
    }
}

public sealed class OutlookDraftDelivery(MicrosoftGraphClient graph) : IDocumentDelivery
{
    public string Channel => "outlook";

    public bool AppliesTo(DeliveryOptions options) => !string.IsNullOrWhiteSpace(options.OutlookDraftTo);

    public async Task<DeliveryReceipt> DeliverAsync(GeneratedDocument document, DeliveryOptions options, CancellationToken ct = default)
    {
        var subject = options.EmailSubject ?? Path.GetFileNameWithoutExtension(document.FileName);
        var id = await graph.CreateOutlookDraftAsync(options.OutlookDraftTo!, subject,
            "<p>Please find the document attached for review.</p>", document.FileName, document.Content, ct);
        return new DeliveryReceipt(Channel, id);
    }
}
