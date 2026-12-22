using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DevEcho.Server.Mail;
using DevEcho.Tests;
using Microsoft.Extensions.DependencyInjection;
using MimeKit;

namespace DevEcho.Testing.Tests;

/// <summary>A real DevEcho server in memory, and a client for it.</summary>
public sealed class Server : IDisposable
{
    private readonly DevEchoFactory _factory;

    public Server(string adminPath = "/admin")
    {
        _factory = new DevEchoFactory { AdminPath = adminPath };
        Http = _factory.CreateClient();
        Client = new DevEchoClient(Http, adminPath);
    }

    public HttpClient Http { get; }

    public DevEchoClient Client { get; }

    public static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>A flow with a Response setup and these steps in its Catch-all.</summary>
    public static JsonObject Flow(string method, string path, params (string Type, object Settings)[] steps) => new()
    {
        ["name"] = $"{method} {path}",
        ["method"] = method,
        ["pathTemplate"] = path,
        ["enabled"] = true,
        ["branches"] = new JsonArray(new JsonObject
        {
            ["name"] = "Catch-all",
            ["enabled"] = true,
            ["isCatchAll"] = true,
            ["processors"] = new JsonArray([.. steps.Prepend(("response-setup", new { statusCode = 200 })).Select(s => (JsonNode)new JsonObject
            {
                ["type"] = s.Item1,
                ["enabled"] = true,
                ["settings"] = System.Text.Json.JsonSerializer.SerializeToNode(s.Item2),
            })]),
        }),
    };

    public Task<DevEchoImportResult> AddAsync(params JsonObject[] flows) =>
        Client.ImportFlowsAsync(new JsonArray([.. flows]).ToJsonString(), cancellationToken: Token);

    public async Task<HttpResponseMessage> PostAsync(string path, object body) => await Http.PostAsJsonAsync(path, body, Token);

    public Task MailAsync(string to, string subject, string text, string? html = null, byte[]? attachment = null)
    {
        var body = new BodyBuilder { TextBody = text, HtmlBody = html };
        if (attachment is not null)
        {
            body.Attachments.Add("data.bin", attachment);
        }

        var message = new MimeMessage { Subject = subject, Body = body.ToMessageBody() };
        message.From.Add(MailboxAddress.Parse("shop@example.com"));
        message.To.Add(MailboxAddress.Parse(to));
        return _factory.Services.GetRequiredService<MailInbox>().SaveAsync(message, "test", Token);
    }

    public void Dispose()
    {
        Client.Dispose();
        Http.Dispose();
        _factory.Dispose();
    }
}
