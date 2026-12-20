using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using DevEcho.Server.Calls;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Scriban.Runtime;

namespace DevEcho.Server.Processing.Processors;

public sealed class AuthUserSetting
{
    public string Username { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
}

public sealed class AuthCheckSettings
{
    public string Mode { get; set; } = "jwt";
    public string Signing { get; set; } = "hs256";
    public string? Secret { get; set; }
    public string? PublicKey { get; set; }
    public string? Issuer { get; set; }
    public string? Audience { get; set; }
    public bool RequireExpiry { get; set; } = true;
    public List<AuthUserSetting> Users { get; set; } = [];
    public string HeaderName { get; set; } = "X-ApiKey";
    public string? ApiKeys { get; set; }
    public string OnFailure { get; set; } = "401";
}

/// <summary>Checks a Bearer JWT, Basic credentials or an API key, and answers 401 when they're missing or wrong.</summary>
public sealed class AuthCheckProcessor(SecretProtector secrets) : Processor<AuthCheckSettings>
{
    public const string TypeName = "auth-check";

    public override string Type => TypeName;
    public override string Name => "Auth check";
    public override string Category => ProcessorCategories.Checks;
    public override string Description => "Validates a Bearer JWT, Basic auth or an API key, and returns 401 if it fails.";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        Field.Select("mode", "Check", ["jwt=Bearer JWT", "basic=Basic auth", "apiKey=API key header"]),
        Field.Select("signing", "Signature", ["hs256=HMAC shared secret (HS256/384/512)", "rs256=RSA public key (RS256/384/512)", "none=Don't check the signature, only read the token"], visibleWhen: "mode=jwt"),
        new("secret", "Shared secret", ProcessorFieldKinds.Password, null, "Stored encrypted.", VisibleWhen: "signing=hs256", Required: true),
        Field.Code("publicKey", "Public key (PEM)", "", "-----BEGIN PUBLIC KEY----- ...", "signing=rs256") with { Required = true },
        Field.Text("issuer", "Issuer (iss)", "", "Empty accepts any issuer.", "mode=jwt"),
        Field.Text("audience", "Audience (aud)", "", "Empty accepts any audience.", "mode=jwt"),
        Field.Switch("requireExpiry", "Token must have an unexpired exp", true, visibleWhen: "mode=jwt"),
        new("users", "Users", ProcessorFieldKinds.Rows, new JsonArray(new JsonObject { ["username"] = "dev", ["password"] = "dev" }),
            "Test credentials. Passwords are stored encrypted.", VisibleWhen: "mode=basic",
            Columns: [Field.Text("username", "Username", ""), new("password", "Password", ProcessorFieldKinds.Password, null)]),
        Field.Text("headerName", "Header", "X-ApiKey", visibleWhen: "mode=apiKey") with { Required = true },
        Field.Text("apiKeys", "Accepted keys", "123", "Comma separated.", "mode=apiKey") with { Required = true },
        Field.Select("onFailure", "When it fails", ["401=Stop, return 401", "continue=Carry on, save the result in vars.auth"]),
    ];

    protected override async Task ExecuteAsync(ProcessorContext context, AuthCheckSettings settings, CancellationToken cancellationToken)
    {
        var (ok, scheme, subject, claims, error) = settings.Mode switch
        {
            "basic" => CheckBasic(context, settings),
            "apiKey" => CheckApiKey(context, settings),
            _ => await CheckJwtAsync(context, settings),
        };

        context.Variables["auth"] = new ScriptObject
        {
            ["ok"] = ok, ["scheme"] = scheme, ["subject"] = subject, ["claims"] = claims ?? new ScriptObject(), ["error"] = error,
        };

        if (ok)
        {
            context.StepNote = $"Signed in as {subject ?? "(no subject)"} ({scheme})";
            return;
        }

        if (settings.OnFailure == "continue")
        {
            context.StepNote = $"Not signed in: {error}; saved in vars.auth";
            return;
        }

        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        context.Response.Headers["WWW-Authenticate"] = settings.Mode switch
        {
            "basic" => "Basic realm=\"DevEcho\"",
            "apiKey" => "ApiKey",
            _ => "Bearer error=\"invalid_token\"",
        };
        context.Response.ContentType = "application/json; charset=utf-8";
        context.Response.SetBody(ScribanRenderer.ToJson(new ScriptObject { ["error"] = "Unauthorized", ["detail"] = error }));
        context.Stop($"Auth failed: {error}");
    }

    private static (bool, string, string?, ScriptObject?, string?) CheckApiKey(ProcessorContext context, AuthCheckSettings settings)
    {
        var header = settings.HeaderName.Trim().ToLowerInvariant();
        if (!context.Request.Headers.TryGetValue(header, out var key) || string.IsNullOrWhiteSpace(key))
        {
            return (false, "apiKey", null, null, $"Missing {settings.HeaderName} header");
        }

        var accepted = (settings.ApiKeys ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return accepted.Any(a => FixedEquals(a, key))
            ? (true, "apiKey", key, null, null)
            : (false, "apiKey", null, null, $"Unknown key in {settings.HeaderName}");
    }

    private (bool, string, string?, ScriptObject?, string?) CheckBasic(ProcessorContext context, AuthCheckSettings settings)
    {
        if (!context.Request.Headers.TryGetValue("authorization", out var header) || !header.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
        {
            return (false, "basic", null, null, "Missing Basic credentials");
        }

        string decoded;
        try
        {
            decoded = Encoding.UTF8.GetString(Convert.FromBase64String(header[6..].Trim()));
        }
        catch (FormatException)
        {
            return (false, "basic", null, null, "Credentials are not valid base64");
        }

        var colon = decoded.IndexOf(':');
        var user = colon < 0 ? decoded : decoded[..colon];
        var password = colon < 0 ? "" : decoded[(colon + 1)..];
        return settings.Users.Any(u => u.Username == user && FixedEquals(secrets.Unprotect(u.Password) ?? string.Empty, password))
            ? (true, "basic", user, null, null)
            : (false, "basic", null, null, "Wrong username or password");
    }

    private async Task<(bool, string, string?, ScriptObject?, string?)> CheckJwtAsync(ProcessorContext context, AuthCheckSettings settings)
    {
        if (!context.Request.Headers.TryGetValue("authorization", out var header) || !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return (false, "jwt", null, null, "Missing Bearer token");
        }

        var token = header[7..].Trim();
        var parameters = new TokenValidationParameters
        {
            ValidateIssuer = !string.IsNullOrWhiteSpace(settings.Issuer),
            ValidIssuer = settings.Issuer?.Trim(),
            ValidateAudience = !string.IsNullOrWhiteSpace(settings.Audience),
            ValidAudience = settings.Audience?.Trim(),
            ValidateLifetime = settings.RequireExpiry,
            RequireExpirationTime = settings.RequireExpiry,
            ClockSkew = TimeSpan.FromSeconds(30),
        };

        // Disposed when we're done: one RSA key per checked request would otherwise wait for the finalizer.
        using var rsa = settings.Signing == "rs256" && !string.IsNullOrWhiteSpace(settings.PublicKey) ? RSA.Create() : null;
        switch (settings.Signing)
        {
            case "none":
                parameters.ValidateIssuerSigningKey = false;
                parameters.RequireSignedTokens = false;
                parameters.SignatureValidator = (t, _) => new JsonWebToken(t);
                break;
            case "rs256":
                // rsa is only made when a public key is set.
                if (rsa is null || string.IsNullOrWhiteSpace(settings.PublicKey))
                {
                    return (false, "jwt", null, null, "No public key is set up");
                }

                rsa.ImportFromPem(settings.PublicKey);
                parameters.IssuerSigningKey = new RsaSecurityKey(rsa);
                break;
            default:
                var secret = secrets.Unprotect(settings.Secret);
                if (string.IsNullOrEmpty(secret))
                {
                    return (false, "jwt", null, null, "No shared secret is set up");
                }

                // Short test secrets are padded with zeros, the same way Issue token pads them. A secret padded for
                // HS384/HS512 is also accepted, so tokens from Issue token pass whichever HMAC size it used.
                parameters.IssuerSigningKeys =
                [
                    new SymmetricSecurityKey(IssueTokenProcessor.HmacKey(secret, "HS256")),
                    new SymmetricSecurityKey(IssueTokenProcessor.HmacKey(secret, "HS384")),
                    new SymmetricSecurityKey(IssueTokenProcessor.HmacKey(secret, "HS512")),
                ];
                break;
        }

        var result = await new JsonWebTokenHandler().ValidateTokenAsync(token, parameters);
        if (!result.IsValid)
        {
            return (false, "jwt", null, null, result.Exception?.Message.Split('\n')[0] ?? "Invalid token");
        }

        var claims = new ScriptObject();
        foreach (var (name, value) in result.Claims)
        {
            claims[name] = value is string ? value : value is IEnumerable<object> list ? new ScriptArray(list) : value;
        }

        var subject = result.Claims.TryGetValue("sub", out var sub) ? sub?.ToString() : null;
        return (true, "jwt", subject, claims, null);
    }

    private static bool FixedEquals(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));
}
