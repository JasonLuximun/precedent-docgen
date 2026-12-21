using System.Text;
using System.Text.Json.Nodes;
using Precedent.Core.Generation;
using Precedent.Core.Jobs;
using Precedent.Core.Storage;
using Precedent.Infrastructure.Http;

namespace Precedent.Infrastructure.GoogleWorkspace;

/// <summary>
/// Gmail API v1 drafts.create (base address https://gmail.googleapis.com/). Gmail takes the whole email as a
/// base64url-encoded RFC 2822 message, so the attachment is built as MIME here. Scope: gmail.compose.
/// </summary>
public sealed class GmailClient(HttpClient http, IAccessTokenProvider tokens)
{
    public const string BaseAddress = "https://gmail.googleapis.com/";

    public async Task<string> CreateDraftAsync(string to, string subject, string textBody, string attachmentName,
        byte[] attachment, CancellationToken ct = default)
    {
        var mime = MimeMessageBuilder.Build(to, subject, textBody, attachmentName, ContentTypes.Docx, attachment);
        var payload = new JsonObject { ["message"] = new JsonObject { ["raw"] = MimeMessageBuilder.Base64Url(mime) } };

        using var request = new HttpRequestMessage(HttpMethod.Post, "gmail/v1/users/me/drafts")
        {
            Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Bearer(await tokens.GetAccessTokenAsync(TokenProviders.Google, ct));

        using var response = await http.SendAsync(request, ct);
        var draft = JsonNode.Parse(await response.ReadSuccessAsync("Gmail API", ct));
        return draft?["id"]?.GetValue<string>() ?? "";
    }
}

public static class MimeMessageBuilder
{
    public static byte[] Build(string to, string subject, string textBody, string attachmentName, string attachmentType, byte[] attachment)
    {
        var boundary = "precedent-" + Guid.NewGuid().ToString("N");
        var sb = new StringBuilder();
        sb.Append("To: ").Append(to).Append("\r\n");
        sb.Append("Subject: ").Append(EncodeHeader(subject)).Append("\r\n");
        sb.Append("MIME-Version: 1.0\r\n");
        sb.Append("Content-Type: multipart/mixed; boundary=\"").Append(boundary).Append("\"\r\n\r\n");

        sb.Append("--").Append(boundary).Append("\r\n");
        sb.Append("Content-Type: text/plain; charset=\"UTF-8\"\r\n");
        sb.Append("Content-Transfer-Encoding: base64\r\n\r\n");
        AppendWrapped(sb, Convert.ToBase64String(Encoding.UTF8.GetBytes(textBody)));

        sb.Append("--").Append(boundary).Append("\r\n");
        sb.Append("Content-Type: ").Append(attachmentType).Append("; name=\"").Append(EncodeHeader(attachmentName)).Append("\"\r\n");
        sb.Append("Content-Disposition: attachment; filename=\"").Append(EncodeHeader(attachmentName)).Append("\"\r\n");
        sb.Append("Content-Transfer-Encoding: base64\r\n\r\n");
        AppendWrapped(sb, Convert.ToBase64String(attachment));

        sb.Append("--").Append(boundary).Append("--\r\n");
        return Encoding.ASCII.GetBytes(sb.ToString());
    }

    public static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>RFC 2047 encoded-word for non-ASCII header values.</summary>
    private static string EncodeHeader(string value) =>
        value.All(c => c < 128) ? value : $"=?UTF-8?B?{Convert.ToBase64String(Encoding.UTF8.GetBytes(value))}?=";

    private static void AppendWrapped(StringBuilder sb, string base64)
    {
        for (var i = 0; i < base64.Length; i += 76)
            sb.Append(base64, i, Math.Min(76, base64.Length - i)).Append("\r\n");
    }
}

public sealed class GmailDraftDelivery(GmailClient gmail) : IDocumentDelivery
{
    public string Channel => "gmail";

    public bool AppliesTo(DeliveryOptions options) => !string.IsNullOrWhiteSpace(options.GmailDraftTo);

    public async Task<DeliveryReceipt> DeliverAsync(GeneratedDocument document, DeliveryOptions options, CancellationToken ct = default)
    {
        var subject = options.EmailSubject ?? Path.GetFileNameWithoutExtension(document.FileName);
        var id = await gmail.CreateDraftAsync(options.GmailDraftTo!, subject,
            "Please find the document attached for review.", document.FileName, document.Content, ct);
        return new DeliveryReceipt(Channel, id);
    }
}
