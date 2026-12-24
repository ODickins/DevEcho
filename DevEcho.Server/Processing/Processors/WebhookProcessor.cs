using System.Diagnostics;
using DevEcho.Server.Calls;
using Scriban.Runtime;

namespace DevEcho.Server.Processing.Processors;

public sealed class WebhookSettings
{
    public string Method { get; set; } = "POST";
    public string Url { get; set; } = string.Empty;
    public List<HeaderSetting> Headers { get; set; } = [];
    public string? Body { get; set; }
    public List<SecretValueSetting> Secrets { get; set; } = [];
    public string? SaveAs { get; set; } = "webhook";
    public int TimeoutMs { get; set; } = 10_000;
    public string OnFailure { get; set; } = "continue";
    public bool WaitForResponse { get; set; } = true;
}

/// <summary>Calls another system while the request is handled, and keeps its reply in vars for later steps.</summary>
public sealed class WebhookProcessor(ScribanRenderer renderer, SecretProtector protector, IHttpClientFactory clients, ILogger<WebhookProcessor> logger)
    : Processor<WebhookSettings>
{
    public const string TypeName = "webhook";

    public override string Type => TypeName;
    public override string Name => "Webhook";
    public override string Category => ProcessorCategories.Calls;
    public override string Description => "Calls an upstream system; its reply is saved for later steps.";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        Field.Select("method", "Method", [.. Field.HttpMethods], value: "POST"),
        Field.ScribanLine("url", "URL", "", "Scriban allowed, e.g. https://crm.internal/contacts/{{ request.route.id }}") with { Required = true },
        Field.SentHeaders("headers", "Headers", "Values are templates. A secret one is used as written and never shown again.", ("Content-Type", "application/json")),
        Field.Template("body", "Body", "{\n  \"received\": {{ to_json request.json }}\n}"),
        Field.Secrets("the URL, a header or the body"),
        Field.SaveAs("webhook", "Later steps read the reply as vars.<name>: status_code, headers, body and json. Each call in a branch needs its own name."),
        Field.Number("timeoutMs", "Timeout (ms)", 10_000, 1, 600000),
        Field.OnFailure(),
        Field.Switch("waitForResponse", "Wait for response", true, "Turn off to fire and forget."),
    ];

    protected override string SecretDestination(WebhookSettings settings) => OutgoingSecrets.UrlDestination(settings.Url);

    protected override async Task ExecuteAsync(ProcessorContext context, WebhookSettings settings, CancellationToken cancellationToken)
    {
        var method = string.IsNullOrWhiteSpace(settings.Method) ? "POST" : settings.Method;
        var secrets = new OutgoingSecrets(protector, SecretDestination(settings), settings.Secrets, pretend: context.FakeOutsideCalls);
        var url = renderer.Render(settings.Url, context, secrets.Globals).Trim();
        var headers = secrets.Headers(settings.Headers, renderer, context);
        var body = settings.Body is null ? null : renderer.Render(settings.Body, context, secrets.Globals);
        // Everything but the request itself uses this: notes, errors and logs.
        var shownUrl = secrets.Mask(url);

        if (context.FakeOutsideCalls)
        {
            ProcessorResults.Save(context, settings.SaveAs, new ScriptObject
            {
                ["status_code"] = 200, ["headers"] = new ScriptObject(), ["body"] = "", ["json"] = null, ["faked"] = true,
            });
            context.StepNote = $"Faked {method} {shownUrl} (no real request made)";
            return;
        }

        HttpRequestMessage message;
        try
        {
            message = OutboundHttp.Build(method, url, headers, body, secrets);
        }
        catch (ProcessorException ex)
        {
            Fail(context, settings, secrets.Clean(ex.Message));
            return;
        }

        var client = OutboundHttp.Client(clients, secretUrl: secrets.In(url));
        var timeout = TimeSpan.FromMilliseconds(Math.Clamp(settings.TimeoutMs, 100, 300_000));

        if (!settings.WaitForResponse)
        {
            _ = Task.Run(async () =>
            {
                using (message)
                using (var cts = new CancellationTokenSource(timeout))
                {
                    try
                    {
                        (await client.SendAsync(message, cts.Token)).Dispose();
                    }
                    catch (Exception ex)
                    {
                        logger.LogInformation("Fire-and-forget webhook {Url} failed: {Error}", shownUrl, secrets.Clean(ex.Message));
                    }
                }
            }, CancellationToken.None);
            ProcessorResults.Save(context, settings.SaveAs, new ScriptObject { ["sent"] = true, ["waited"] = false });
            context.StepNote = $"Sent {method} {shownUrl} without waiting";
            return;
        }

        var stopwatch = Stopwatch.StartNew();
        try
        {
            using (message)
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                cts.CancelAfter(timeout);
                using var response = await client.SendAsync(message, cts.Token);
                var text = secrets.CleanReply(await response.Content.ReadAsStringAsync(cts.Token));
                var status = (int)response.StatusCode;
                ProcessorResults.Save(context, settings.SaveAs, new ScriptObject
                {
                    ["status_code"] = status,
                    ["headers"] = ProcessorResults.Headers(secrets.CleanReply(OutboundHttp.Headers(response))),
                    ["body"] = text,
                    ["json"] = ScribanRenderer.ParseJson(text),
                    ["duration_ms"] = Math.Round(stopwatch.Elapsed.TotalMilliseconds, 1),
                });
                context.StepNote = $"{method} {secrets.Clean(message.RequestUri!.Host)} → {status}" + SavedAs(settings);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            Fail(context, settings, $"No reply within {timeout.TotalMilliseconds:0} ms");
        }
        catch (HttpRequestException ex)
        {
            Fail(context, settings, secrets.Clean(ex.Message));
        }
    }

    private static string SavedAs(WebhookSettings settings) =>
        string.IsNullOrWhiteSpace(settings.SaveAs) ? "" : $", saved as vars.{settings.SaveAs.Trim()}";

    private void Fail(ProcessorContext context, WebhookSettings settings, string error)
    {
        if (settings.OnFailure == "stop")
        {
            ProcessorResults.StopWith502(context, Name, error);
            return;
        }

        ProcessorResults.Save(context, settings.SaveAs, new ScriptObject { ["status_code"] = 0, ["error"] = error, ["body"] = null, ["json"] = null });
        context.StepNote = $"Failed: {error}" + SavedAs(settings);
    }
}
