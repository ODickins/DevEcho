using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DevEcho.Server.Processing;
using DevEcho.Server.Processing.Processors;

namespace DevEcho.Tests;

/// <summary>
/// The email templates pass attachments, Cc, Bcc and Reply-to on to the message that lands in our Inbox, using the
/// Send email step's Attachments field.
/// </summary>
public sealed class EmailTemplateAttachmentTests(FlowTemplateTests.Host host) : IClassFixture<FlowTemplateTests.Host>
{
    private const string Html = "PCFET0NUWVBFIGh0bWw+PGh0bWw+PC9odG1sPgo="; // "<!DOCTYPE html><html></html>\n"

    /// <summary>SendGrid's own full example from its Mail Send docs (several personalizations, cc, bcc, an attachment).</summary>
    private const string SendGridExample = """
        {"personalizations": [{"to": [{"email": "alex@example.com", "name": "Alex"}, {"email": "bola@example.com", "name": "Bola"}], "cc": [{"email": "charlie@example.com", "name": "Charlie"}], "bcc": [{"email": "dana@example.com", "name": "Dana"}]}, {"from": {"email": "sales@example.com", "name": "Example Sales Team"}, "to": [{"email": "ira@example.com", "name": "Ira"}], "bcc": [{"email": "lee@example.com", "name": "Lee"}]}],
         "from": {"email": "orders@example.com", "name": "Example Order Confirmation"}, "reply_to": {"email": "customer_service@example.com", "name": "Example Customer Service Team"},
         "subject": "Your Example Order Confirmation",
         "content": [{"type": "text/html", "value": "<p>Hello from Twilio SendGrid!</p><p>%open-track%</p>"}],
         "attachments": [{"content": "PCFET0NUWVBFIGh0bWw+PGh0bWw+PC9odG1sPgo=", "filename": "index.html", "type": "text/html", "disposition": "attachment"}],
         "categories": ["cake", "pie", "baking"], "send_at": 1617260400,
         "asm": {"group_id": 12345, "groups_to_display": [12345]}, "ip_pool_name": "transactional email",
         "mail_settings": {"bypass_list_management": {"enable": false}, "footer": {"enable": false}, "sandbox_mode": {"enable": false}},
         "tracking_settings": {"click_tracking": {"enable": true, "enable_text": false}, "open_tracking": {"enable": true, "substitution_tag": "%open-track%"}, "subscription_tracking": {"enable": false}}}
        """;

    [Fact]
    public async Task SendGrid_docs_example_lands_in_the_inbox_with_its_attachment_and_every_recipient()
    {
        await host.CreateAllAsync();
        var message = await SendAndFindAsync("/v3/mail/send", ("Authorization", "Bearer SG.test"), JsonNode.Parse(SendGridExample)!, "Your Example Order Confirmation");

        var recipients = message["recipients"]!.GetValue<string>();
        foreach (var address in new[] { "alex@example.com", "bola@example.com", "ira@example.com", "charlie@example.com", "dana@example.com", "lee@example.com" })
        {
            Assert.Contains(address, recipients, StringComparison.Ordinal);
        }

        Assert.Contains("charlie@example.com", message["cc"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Contains(message["headers"]!.AsArray(), h => h!["name"]!.GetValue<string>() == "Reply-To"
            && h["value"]!.GetValue<string>().Contains("customer_service@example.com", StringComparison.Ordinal));
        var attachment = Assert.Single(message["attachments"]!.AsArray());
        Assert.Equal("index.html", attachment!["fileName"]!.GetValue<string>());
        Assert.Equal("text/html", attachment["contentType"]!.GetValue<string>());
    }

    public static TheoryData<string, string, string, string, string> Services() => new()
    {
        // template path, auth header, auth value, body (with {subject}), attachment file name
        { "/email", "X-Postmark-Server-Token", "server-token",
            """{"From": "app@example.test", "To": "dev@example.test", "Bcc": "audit@example.test", "Subject": "{subject}", "TextBody": "Hello", "Attachments": [{"Name": "a.html", "Content": "{html}", "ContentType": "text/html"}]}""", "a.html" },
        { "/emails", "Authorization", "Bearer re_test",
            """{"from": "app@example.test", "to": ["dev@example.test"], "bcc": "audit@example.test", "subject": "{subject}", "html": "<p>Hi</p>", "attachments": [{"filename": "a.html", "content": "{html}"}]}""", "a.html" },
        { "/v3/smtp/email", "api-key", "xkeysib-test",
            """{"sender": {"email": "app@example.test"}, "to": [{"email": "dev@example.test"}], "bcc": [{"email": "audit@example.test"}], "subject": "{subject}", "textContent": "Hello", "attachment": [{"name": "a.html", "content": "{html}"}]}""", "a.html" },
        { "/v2/email/outbound-emails", "Authorization", "AWS4-HMAC-SHA256 Credential=AKIDEXAMPLE/20261220/eu-west-2/ses/aws4_request, SignedHeaders=host, Signature=abc",
            """{"FromEmailAddress": "app@example.test", "Destination": {"ToAddresses": ["dev@example.test"], "BccAddresses": ["audit@example.test"]}, "Content": {"Simple": {"Subject": {"Data": "{subject}"}, "Body": {"Text": {"Data": "Hello"}}, "Attachments": [{"FileName": "a.html", "RawContent": "{html}", "ContentType": "text/html"}]}}}""", "a.html" },
    };

    [Theory]
    [MemberData(nameof(Services))]
    public async Task Email_templates_pass_attachments_and_bcc_on(string path, string header, string value, string body, string fileName)
    {
        await host.CreateAllAsync();
        var subject = "Attachment test " + Guid.NewGuid().ToString("N");
        var json = JsonNode.Parse(body.Replace("{subject}", subject, StringComparison.Ordinal).Replace("{html}", Html, StringComparison.Ordinal))!;
        var message = await SendAndFindAsync(path, (header, value), json, subject);

        Assert.Contains("audit@example.test", message["recipients"]!.GetValue<string>(), StringComparison.Ordinal);
        var attachment = Assert.Single(message["attachments"]!.AsArray());
        Assert.Equal(fileName, attachment!["fileName"]!.GetValue<string>());
    }

    [Fact]
    public void Attachment_lists_from_each_service_are_read_alike()
    {
        var files = EmailAttachments.Parse($$"""
            [{"filename": "a.txt", "content": "{{Html}}", "type": "text/plain"},
             {"Name": "b.png", "Content": "{{Html}}", "ContentID": "cid:logo", "Disposition": "inline"},
             {"FileName": "c.pdf", "RawContent": "{{Html}}", "ContentDisposition": "ATTACHMENT"},
             {"name": "d.html", "content": "{{Html}}", "content_type": "text/html"}]
            """);

        Assert.Equal(["a.txt", "b.png", "c.pdf", "d.html"], files.Select(f => f.FileName));
        Assert.Equal("text/plain", files[0].ContentType.MimeType);
        Assert.True(files[1].Inline);
        Assert.Equal("cid:logo", files[1].ContentId);
        Assert.Equal("application/pdf", files[2].ContentType.MimeType); // From the file name.
        Assert.Equal("text/html", files[3].ContentType.MimeType);
        Assert.Empty(EmailAttachments.Parse("null"));
        Assert.Empty(EmailAttachments.Parse("  "));
    }

    [Theory]
    [InlineData("""{"filename": "a.txt"}""", "JSON array")]
    [InlineData("""[{"content": "aGk="}]""", "no file name")]
    [InlineData("""[{"filename": "a.txt", "content": "not base64!"}]""", "isn't base64")]
    [InlineData("""[1]""", "not an object")]
    [InlineData("""[{""", "JSON array")]
    public void Bad_attachment_lists_say_what_is_wrong(string rendered, string message)
    {
        var error = Assert.Throws<ProcessorException>(() => EmailAttachments.Parse(rendered));
        Assert.Contains(message, error.Message, StringComparison.Ordinal);
    }

    private async Task<JsonObject> SendAndFindAsync(string path, (string Name, string Value) auth, JsonNode body, string subject)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.TryAddWithoutValidation(auth.Name, auth.Value);
        using var response = await host.Client.SendAsync(request, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True(response.IsSuccessStatusCode, $"{path} answered {(int)response.StatusCode}: {text}");

        var page = await host.Client.GetFromJsonAsync<JsonObject>($"/admin/api/mail?search={Uri.EscapeDataString(subject)}", TestContext.Current.CancellationToken);
        var summary = Assert.Single(page!["items"]!.AsArray(), m => m!["subject"]!.GetValue<string>() == subject);
        var id = summary!["id"]!.GetValue<string>();
        return (await host.Client.GetFromJsonAsync<JsonObject>($"/admin/api/mail/{id}", TestContext.Current.CancellationToken))!;
    }
}
