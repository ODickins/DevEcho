using System.Security.Claims;
using System.Text;
using System.Text.Json.Nodes;
using DevEcho.Server.Calls;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Scriban.Runtime;

namespace DevEcho.Server.Processing.Processors;

public sealed class TokenClaimSetting
{
    public string Name { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
}

public sealed class IssueTokenSettings
{
    public string Algorithm { get; set; } = "HS256";
    public string? Secret { get; set; }
    public string? Subject { get; set; }
    public string? Issuer { get; set; }
    public string? Audience { get; set; }
    public int ExpiresInSeconds { get; set; } = 3600;
    public List<TokenClaimSetting> Claims { get; set; } = [];
    public string SaveAs { get; set; } = "token";
}

/// <summary>Signs a JWT with the claims you set, so a flow can mock a login. Auth check with the same secret accepts it.</summary>
public sealed class IssueTokenProcessor(ScribanRenderer renderer, SecretProtector secrets, TimeProvider time) : Processor<IssueTokenSettings>
{
    public const string TypeName = "issue-token";

    public override string Type => TypeName;
    public override string Name => "Issue token";
    public override string Category => ProcessorCategories.Data;
    public override string Description => "Signs a JWT with the claims you set and saves it in vars, to mock a login. Auth check with the same secret accepts it.";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        Field.Select("algorithm", "Signature", ["HS256=HS256 (HMAC SHA-256)", "HS384=HS384 (HMAC SHA-384)", "HS512=HS512 (HMAC SHA-512)"]),
        new("secret", "Shared secret", ProcessorFieldKinds.Password, null,
            "Stored encrypted. Use the same secret in Auth check. Secrets shorter than 32 bytes are padded the same way on both sides.", Required: true),
        Field.ScribanLine("subject", "Subject (sub)", "{{ request.json.username }}", "Scriban. Who the token is for."),
        Field.ScribanLine("issuer", "Issuer (iss)", "", "Optional."),
        Field.ScribanLine("audience", "Audience (aud)", "", "Optional."),
        Field.Number("expiresInSeconds", "Expires in (seconds)", 3600, 1, 31536000),
        new("claims", "Extra claims", ProcessorFieldKinds.Rows, new JsonArray(new JsonObject { ["name"] = "role", ["value"] = "admin" }),
            "Scriban values. Numbers, true/false, lists and objects are added as JSON.",
            Columns: [Field.Text("name", "Claim", ""), Field.ScribanLine("value", "Value (Scriban)", "")]),
        Field.SaveAs("token", "Read it as vars.<name>: access_token, token_type, expires_in, expires_at, claims. "
            + "Reply with e.g. { \"access_token\": \"{{ vars.token.access_token }}\", \"token_type\": \"Bearer\", \"expires_in\": {{ vars.token.expires_in }} }."),
    ];

    protected override Task ExecuteAsync(ProcessorContext context, IssueTokenSettings settings, CancellationToken cancellationToken)
    {
        var secret = secrets.Unprotect(settings.Secret);
        if (string.IsNullOrEmpty(secret))
        {
            throw new ProcessorException("Shared secret is empty. Set one, and use the same secret in Auth check.");
        }

        var now = time.GetUtcNow().UtcDateTime;
        var lifetime = TimeSpan.FromSeconds(Math.Clamp(settings.ExpiresInSeconds, 1, 31536000));
        var claims = new Dictionary<string, object>();
        var subject = string.IsNullOrWhiteSpace(settings.Subject) ? null : renderer.Render(settings.Subject, context).Trim();
        if (!string.IsNullOrEmpty(subject))
        {
            claims["sub"] = subject;
        }

        foreach (var claim in settings.Claims)
        {
            var name = claim.Name.Trim();
            if (name.Length == 0)
            {
                continue;
            }

            var value = renderer.Render(claim.Value ?? string.Empty, context);
            claims[name] = ClaimValue(value);
        }

        var algorithm = settings.Algorithm switch
        {
            "HS384" => SecurityAlgorithms.HmacSha384,
            "HS512" => SecurityAlgorithms.HmacSha512,
            _ => SecurityAlgorithms.HmacSha256,
        };
        var descriptor = new SecurityTokenDescriptor
        {
            Claims = claims,
            Issuer = string.IsNullOrWhiteSpace(settings.Issuer) ? null : renderer.Render(settings.Issuer, context).Trim(),
            Audience = string.IsNullOrWhiteSpace(settings.Audience) ? null : renderer.Render(settings.Audience, context).Trim(),
            IssuedAt = now,
            NotBefore = now,
            Expires = now + lifetime,
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(HmacKey(secret, settings.Algorithm)), algorithm),
        };
        var token = new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false }.CreateToken(descriptor);

        var claimObject = new ScriptObject();
        foreach (var (name, value) in claims)
        {
            claimObject[name] = value is JsonNode node ? ScribanRenderer.FromJsonNode(node) : value;
        }

        ProcessorResults.Save(context, settings.SaveAs, new ScriptObject
        {
            ["access_token"] = token,
            ["token_type"] = "Bearer",
            ["expires_in"] = (long)lifetime.TotalSeconds,
            ["expires_at"] = (now + lifetime).ToString("O"),
            ["claims"] = claimObject,
        });
        context.StepNote = $"Signed a {settings.Algorithm} token for {subject ?? "(no subject)"}, valid {lifetime.TotalSeconds:0} s";
        return Task.CompletedTask;
    }

    /// <summary>
    /// The HMAC key for a shared secret. HS256 needs at least 256 bits (HS384/512 more), so short test secrets are
    /// padded with zeros. Auth check does the same, so a token from here passes there.
    /// </summary>
    public static byte[] HmacKey(string secret, string algorithm = "HS256")
    {
        var bytes = Encoding.UTF8.GetBytes(secret);
        var minimum = algorithm switch { "HS384" => 48, "HS512" => 64, _ => 32 };
        if (bytes.Length < minimum)
        {
            Array.Resize(ref bytes, minimum);
        }

        return bytes;
    }

    /// <summary>Numbers, true/false, lists and objects become JSON claims; everything else stays text.</summary>
    private static object ClaimValue(string value)
    {
        var trimmed = value.Trim();
        if (trimmed is "true" or "false")
        {
            return trimmed == "true";
        }

        if (long.TryParse(trimmed, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var number))
        {
            return number;
        }

        if (trimmed.StartsWith('[') || trimmed.StartsWith('{'))
        {
            try
            {
                var node = JsonNode.Parse(trimmed);
                if (node is JsonArray array)
                {
                    return array.Select(i => i is JsonValue v && v.TryGetValue<string>(out var s) ? (object)s : i?.ToJsonString() ?? "").ToList();
                }

                return System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(trimmed);
            }
            catch (System.Text.Json.JsonException)
            {
            }
        }

        return value;
    }
}
