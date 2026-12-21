using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using DevEcho.Server.Calls;
using Scriban.Runtime;

namespace DevEcho.Server.Processing.Processors;

public sealed class WebhookSignatureSettings
{
    public string Style { get; set; } = "stripe";
    public string? Secret { get; set; }
    public string Payload { get; set; } = "{\n  \"type\": \"event.created\",\n  \"data\": {{ to_json request.json }}\n}";
    public string HeaderName { get; set; } = "X-Signature";
    public string Algorithm { get; set; } = "sha256";
    public string Encoding { get; set; } = "hex";
    public string? Prefix { get; set; }
    public string SaveAs { get; set; } = "signed";
}

/// <summary>Signs a webhook payload the way Stripe, GitHub or Standard Webhooks do, for a Webhook or Callback later step to send.</summary>
public sealed class WebhookSignatureProcessor(ScribanRenderer renderer, SecretProtector secrets, TimeProvider time) : Processor<WebhookSignatureSettings>
{
    public const string TypeName = "webhook-signature";

    public override string Type => TypeName;
    public override string Name => "Webhook signature";
    public override string Category => ProcessorCategories.Calls;
    public override string Description => "Signs a payload Stripe-, GitHub- or Standard Webhooks-style for a Webhook step to send. The pair to Verify signature.";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        Field.Select("style", "Style", [
            "stripe=Stripe (Stripe-Signature: t=<time>,v1=<hex>)",
            "github=GitHub (X-Hub-Signature-256: sha256=<hex>)",
            "standard=Standard Webhooks (webhook-id, webhook-timestamp, webhook-signature)",
            "custom=Custom header",
        ]),
        new ProcessorField("secret", "Shared secret", ProcessorFieldKinds.Password, null,
            "Stored encrypted. For Standard Webhooks, a whsec_ secret is base64-decoded as the spec says.", Required: true),
        Field.Template("payload", "Payload", "{\n  \"type\": \"event.created\",\n  \"data\": {{ to_json request.json }}\n}",
            "Scriban. Send exactly this: set the Webhook body to {{ vars.signed.payload }}, so the signed bytes and the sent bytes match.") with { Required = true },
        Field.Text("headerName", "Header", "X-Signature", visibleWhen: "style=custom") with { Required = true },
        Field.Select("algorithm", "Algorithm", ["sha256=HMAC SHA-256", "sha1=HMAC SHA-1", "sha512=HMAC SHA-512"], visibleWhen: "style=custom"),
        Field.Select("encoding", "Encoding", ["hex=Hex", "base64=Base64"], visibleWhen: "style=custom"),
        Field.Text("prefix", "Prefix", "", "Text before the signature, e.g. sha256=. Empty for none.", "style=custom"),
        Field.SaveAs("signed", "Later steps read vars.<name>.payload, .header (its name), .signature (its value), .timestamp and .headers (every header to add)."),
    ];

    protected override Task ExecuteAsync(ProcessorContext context, WebhookSignatureSettings settings, CancellationToken cancellationToken)
    {
        var secret = secrets.Unprotect(settings.Secret);
        if (string.IsNullOrEmpty(secret))
        {
            throw new ProcessorException("Shared secret is empty. Set the secret the receiver checks with.");
        }

        var payload = renderer.Render(settings.Payload, context);
        var timestamp = time.GetUtcNow().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var headers = new ScriptObject();
        string header;
        string signature;
        switch (settings.Style)
        {
            case "github":
                header = "X-Hub-Signature-256";
                signature = "sha256=" + Hex(HMACSHA256.HashData(Utf8(secret), Utf8(payload)));
                break;
            case "standard":
                var id = "msg_" + Guid.CreateVersion7().ToString("N");
                header = "webhook-signature";
                signature = "v1," + Convert.ToBase64String(HMACSHA256.HashData(StandardKey(secret), Utf8($"{id}.{timestamp}.{payload}")));
                headers["webhook-id"] = id;
                headers["webhook-timestamp"] = timestamp;
                break;
            case "custom":
                header = settings.HeaderName.Trim();
                var mac = settings.Algorithm switch
                {
                    "sha1" => HMACSHA1.HashData(Utf8(secret), Utf8(payload)),
                    "sha512" => HMACSHA512.HashData(Utf8(secret), Utf8(payload)),
                    _ => HMACSHA256.HashData(Utf8(secret), Utf8(payload)),
                };
                signature = (settings.Prefix?.Trim() ?? string.Empty) + (settings.Encoding == "base64" ? Convert.ToBase64String(mac) : Hex(mac));
                break;
            default:
                header = "Stripe-Signature";
                signature = $"t={timestamp},v1=" + Hex(HMACSHA256.HashData(Utf8(secret), Utf8($"{timestamp}.{payload}")));
                break;
        }

        headers[header] = signature;
        ProcessorResults.Save(context, settings.SaveAs, new ScriptObject
        {
            ["payload"] = payload, ["header"] = header, ["signature"] = signature, ["timestamp"] = timestamp, ["headers"] = headers,
        });
        context.StepNote = $"Signed {Utf8(payload).Length} bytes; add {header}: {{{{ vars.{settings.SaveAs?.Trim()}.signature }}}} to the Webhook";
        return Task.CompletedTask;
    }

    private static byte[] Utf8(string text) => System.Text.Encoding.UTF8.GetBytes(text);

    private static string Hex(byte[] bytes) => Convert.ToHexString(bytes).ToLowerInvariant();

    /// <summary>Standard Webhooks secrets look like whsec_&lt;base64&gt;; anything else is used as UTF-8 bytes.</summary>
    public static byte[] StandardKey(string secret)
    {
        var text = secret.StartsWith("whsec_", StringComparison.Ordinal) ? secret["whsec_".Length..] : secret;
        try
        {
            return Convert.FromBase64String(text);
        }
        catch (FormatException)
        {
            return Utf8(secret);
        }
    }
}
