using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using DevEcho.Server.Calls;
using Scriban.Runtime;

namespace DevEcho.Server.Processing.Processors;

public sealed class VerifySignatureSettings
{
    public string Style { get; set; } = "github";
    public string? Secret { get; set; }
    public string HeaderName { get; set; } = "X-Signature";
    public string Algorithm { get; set; } = "sha256";
    public string Encoding { get; set; } = "hex";
    public string? Prefix { get; set; }
    public int ToleranceSeconds { get; set; } = 300;
    public string OnFailure { get; set; } = "stop";
    public int? FailureStatus { get; set; } = 401;
}

/// <summary>Checks an HMAC signature header over the raw body, the way GitHub and Stripe sign webhooks.</summary>
public sealed class VerifySignatureProcessor(SecretProtector secrets, TimeProvider time) : Processor<VerifySignatureSettings>
{
    public const string TypeName = "verify-signature";

    public override string Type => TypeName;
    public override string Name => "Verify signature";
    public override string Category => ProcessorCategories.Checks;
    public override string Description => "Checks an HMAC signature header over the body, like GitHub or Stripe webhooks, and fails with the status you choose.";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        Field.Select("style", "Style", [
            "github=GitHub (X-Hub-Signature-256: sha256=<hex>)",
            "stripe=Stripe (Stripe-Signature: t=<time>,v1=<hex>)",
            "custom=Custom header",
        ]),
        new("secret", "Shared secret", ProcessorFieldKinds.Password, null, "Stored encrypted. The same secret the sender signs with.", Required: true),
        Field.Text("headerName", "Header", "X-Signature", visibleWhen: "style=custom") with { Required = true },
        Field.Select("algorithm", "Algorithm", ["sha256=HMAC SHA-256", "sha1=HMAC SHA-1", "sha512=HMAC SHA-512"], visibleWhen: "style=custom"),
        Field.Select("encoding", "Encoding", ["hex=Hex", "base64=Base64"], visibleWhen: "style=custom"),
        Field.Text("prefix", "Prefix", "", "Text before the signature in the header, e.g. sha256=. Empty for none.", "style=custom"),
        Field.Number("toleranceSeconds", "Reject if older than (seconds)", 300, 0, 86400, "0 accepts any age.", "style=stripe"),
        Field.Select("onFailure", "When it fails", ["stop=Stop and answer with an error", "continue=Carry on, save the result in vars.signature"]),
        Field.Number("failureStatus", "Failure status code", 401, 400, 599, visibleWhen: "onFailure=stop"),
    ];

    protected override Task ExecuteAsync(ProcessorContext context, VerifySignatureSettings settings, CancellationToken cancellationToken)
    {
        var secret = secrets.Unprotect(settings.Secret);
        if (string.IsNullOrEmpty(secret))
        {
            throw new ProcessorException("Shared secret is empty. Set the secret the sender signs with.");
        }

        var (header, error) = settings.Style switch
        {
            "stripe" => ("Stripe-Signature", CheckStripe(context, secret, settings.ToleranceSeconds)),
            "custom" => (settings.HeaderName.Trim(), CheckCustom(context, secret, settings)),
            _ => ("X-Hub-Signature-256", CheckCustom(context, secret, new VerifySignatureSettings
            {
                HeaderName = "X-Hub-Signature-256", Algorithm = "sha256", Encoding = "hex", Prefix = "sha256=",
            })),
        };

        context.Variables["signature"] = new ScriptObject { ["ok"] = error is null, ["header"] = header, ["error"] = error };
        if (error is null)
        {
            context.StepNote = $"{header} is valid";
            return Task.CompletedTask;
        }

        if (settings.OnFailure == "continue")
        {
            context.StepNote = $"{error}; saved in vars.signature";
            return Task.CompletedTask;
        }

        context.Response.StatusCode = settings.FailureStatus is >= 400 and <= 599 ? settings.FailureStatus.Value : 401;
        context.Response.ContentType = "application/json; charset=utf-8";
        context.Response.SetBody(ScribanRenderer.ToJson(new ScriptObject { ["error"] = "Invalid signature", ["detail"] = error }));
        context.Stop($"Signature check failed: {error}");
        return Task.CompletedTask;
    }

    private static string? CheckCustom(ProcessorContext context, string secret, VerifySignatureSettings settings)
    {
        if (!context.Request.Headers.TryGetValue(settings.HeaderName.Trim().ToLowerInvariant(), out var value) || string.IsNullOrWhiteSpace(value))
        {
            return $"Missing {settings.HeaderName.Trim()} header";
        }

        var prefix = settings.Prefix?.Trim() ?? string.Empty;
        value = value.Trim();
        if (prefix.Length > 0)
        {
            if (!value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return $"{settings.HeaderName.Trim()} should start with {prefix}";
            }

            value = value[prefix.Length..];
        }

        var expected = Hmac(settings.Algorithm, secret, context.Request.BodyBytes);
        var given = Decode(value, settings.Encoding);
        return given is not null && CryptographicOperations.FixedTimeEquals(given, expected)
            ? null
            : $"{settings.HeaderName.Trim()} does not match the body";
    }

    private string? CheckStripe(ProcessorContext context, string secret, int toleranceSeconds)
    {
        if (!context.Request.Headers.TryGetValue("stripe-signature", out var value) || string.IsNullOrWhiteSpace(value))
        {
            return "Missing Stripe-Signature header";
        }

        var parts = value.Split(',', StringSplitOptions.TrimEntries)
            .Select(p => p.Split('=', 2))
            .Where(p => p.Length == 2)
            .ToList();
        var timestamp = parts.FirstOrDefault(p => p[0] == "t")?[1];
        if (!long.TryParse(timestamp, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds))
        {
            return "Stripe-Signature has no t=<timestamp>";
        }

        if (toleranceSeconds > 0 && Math.Abs(time.GetUtcNow().ToUnixTimeSeconds() - seconds) > toleranceSeconds)
        {
            return $"Stripe-Signature timestamp is more than {toleranceSeconds} seconds away from now";
        }

        var signed = Encoding.UTF8.GetBytes(timestamp + ".").Concat(context.Request.BodyBytes).ToArray();
        var expected = Hmac("sha256", secret, signed);
        return parts.Where(p => p[0] == "v1").Any(p => Decode(p[1], "hex") is { } given && CryptographicOperations.FixedTimeEquals(given, expected))
            ? null
            : "No v1 signature in Stripe-Signature matches the body";
    }

    /// <summary>Signs content the way this processor checks it; tests and the guide use it to make valid headers.</summary>
    public static byte[] Hmac(string algorithm, string secret, byte[] content)
    {
        var key = Encoding.UTF8.GetBytes(secret);
        return algorithm switch
        {
            "sha1" => HMACSHA1.HashData(key, content),
            "sha512" => HMACSHA512.HashData(key, content),
            _ => HMACSHA256.HashData(key, content),
        };
    }

    private static byte[]? Decode(string value, string encoding)
    {
        try
        {
            return encoding == "base64" ? Convert.FromBase64String(value.Trim()) : Convert.FromHexString(value.Trim());
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
