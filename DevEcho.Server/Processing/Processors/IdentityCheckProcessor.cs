using System.Text.Json;
using DevEcho.Server.Identity;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Scriban.Runtime;

namespace DevEcho.Server.Processing.Processors;

public sealed class IdentityClaimSetting
{
    public string Name { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
}

public sealed class IdentityCheckSettings
{
    public string Provider { get; set; } = string.Empty;
    public string? Audience { get; set; }
    public string? Groups { get; set; }
    public string? Roles { get; set; }
    public string? Scopes { get; set; }
    public string Match { get; set; } = "any";
    public List<IdentityClaimSetting> Claims { get; set; } = [];
    public string OnFailure { get; set; } = "stop";
}

/// <summary>
/// Checks the Bearer token was issued by one of our mock identity providers (Identity page), and that the person has the
/// groups, roles, scopes and claims the flow asks for. 401 for a missing or bad token, 403 when something is missing.
/// </summary>
public sealed class IdentityCheckProcessor(IdentityStore store, IdentityKeys keys, TimeProvider time) : Processor<IdentityCheckSettings>
{
    public const string TypeName = "identity-check";

    public override string Type => TypeName;
    public override string Name => "Identity check";
    public override string Category => ProcessorCategories.Checks;
    public override string Description =>
        "Accepts only Bearer tokens from one of our mock identity providers, and can require groups, roles, scopes or claims (401 or 403 otherwise).";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        Field.Text("provider", "Identity provider", "", "The provider's slug from the Identity page, e.g. entra. Pick one below.") with { Required = true },
        Field.Text("audience", "Audience (aud)", "", "Empty accepts tokens for any app. Use the client ID or the API's identifier URI."),
        Field.Text("groups", "Groups", "", "Comma separated group names or ids. Empty: no group needed."),
        Field.Text("roles", "Roles", "", "Comma separated app roles (roles claim; Keycloak realm and client roles too). Empty: no role needed."),
        Field.Text("scopes", "Scopes", "", "Comma separated scopes (scp, scope or permissions). Empty: no scope needed."),
        Field.Select("match", "Match", ["any=At least one from each list", "all=Every one in each list"]),
        new("claims", "Claims", ProcessorFieldKinds.Rows, null,
            "Claims that must have a value, e.g. tid. Leave the value empty to only require the claim. Lists pass when they contain the value.",
            Columns: [Field.Text("name", "Claim", ""), Field.Text("value", "Value", "")]),
        Field.Select("onFailure", "When it fails", ["stop=Stop, return 401 or 403", "continue=Carry on, save the result in vars.identity"]),
    ];

    protected override async Task ExecuteAsync(ProcessorContext context, IdentityCheckSettings settings, CancellationToken cancellationToken)
    {
        var result = await CheckAsync(context, settings, cancellationToken);
        context.Variables["identity"] = result.ToScript();

        if (result.Ok)
        {
            context.StepNote = $"Signed in as {result.Name ?? result.Subject ?? "(no subject)"} via {settings.Provider.Trim()}";
            return;
        }

        if (settings.OnFailure == "continue")
        {
            context.StepNote = $"Identity check failed: {result.Error}; saved in vars.identity";
            return;
        }

        context.Response.StatusCode = result.Status;
        if (result.Status == StatusCodes.Status401Unauthorized)
        {
            context.Response.Headers["WWW-Authenticate"] = "Bearer error=\"invalid_token\"";
        }

        context.Response.ContentType = "application/json; charset=utf-8";
        context.Response.SetBody(ScribanRenderer.ToJson(new ScriptObject
        {
            ["error"] = result.Status == StatusCodes.Status401Unauthorized ? "Unauthorized" : "Forbidden",
            ["detail"] = result.Error,
        }));
        context.Stop($"Identity check failed: {result.Error}");
    }

    private async Task<IdentityResult> CheckAsync(ProcessorContext context, IdentityCheckSettings settings, CancellationToken cancellationToken)
    {
        var slug = settings.Provider.Trim().ToLowerInvariant();
        var found = slug.Length == 0 ? null : await store.FindBySlugAsync(slug, cancellationToken);
        if (found is not { } provider)
        {
            return IdentityResult.Fail(StatusCodes.Status401Unauthorized, $"There's no identity provider '{settings.Provider}'. Add it on the Identity page.");
        }

        if (!context.Request.Headers.TryGetValue("authorization", out var header) || !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return IdentityResult.Fail(StatusCodes.Status401Unauthorized, "Missing Bearer token");
        }

        var audience = settings.Audience?.Trim();
        var validation = await new JsonWebTokenHandler().ValidateTokenAsync(header[7..].Trim(), new TokenValidationParameters
        {
            IssuerSigningKey = keys.Load(provider.Entity.SigningCertificate).ValidationKey,
            // The issuer carries whichever host the browser used; the provider's own key proves where it came from.
            ValidateIssuer = false,
            // Checked below, after the signature, so a token from elsewhere is reported as that rather than as the audience.
            ValidateAudience = false,
            ValidateLifetime = true,
            RequireExpirationTime = true,
            ClockSkew = TimeSpan.FromMinutes(1),
            LifetimeValidator = (notBefore, expires, _, _) =>
            {
                var now = time.GetUtcNow().UtcDateTime;
                return (notBefore is null || notBefore <= now.AddMinutes(1)) && expires > now.AddMinutes(-1);
            },
        });
        if (!validation.IsValid || validation.SecurityToken is not JsonWebToken token)
        {
            var reason = validation.Exception switch
            {
                SecurityTokenSignatureKeyNotFoundException or SecurityTokenInvalidSignatureException => $"The token wasn't issued by {provider.Entity.Name} ({slug})",
                SecurityTokenExpiredException => "The token has expired",
                { } ex => ex.Message.Split('\n')[0],
                null => "Invalid token",
            };
            return IdentityResult.Fail(StatusCodes.Status401Unauthorized, reason);
        }

        if (!string.IsNullOrEmpty(audience) && !token.Audiences.Contains(audience, StringComparer.Ordinal))
        {
            return IdentityResult.Fail(StatusCodes.Status401Unauthorized, $"The token is for {string.Join(", ", token.Audiences)}, not {audience}");
        }

        var payload = JsonDocument.Parse(Base64UrlEncoder.Decode(token.EncodedPayload)).RootElement;
        var config = provider.Config;
        var groups = Strings(payload, "groups").Concat(Strings(payload, "cognito:groups")).ToList();
        var roles = Strings(payload, "roles").ToList();
        if (payload.TryGetProperty("realm_access", out var realm))
        {
            roles.AddRange(Strings(realm, "roles"));
        }

        if (payload.TryGetProperty("resource_access", out var resources) && resources.ValueKind == JsonValueKind.Object)
        {
            foreach (var client in resources.EnumerateObject())
            {
                roles.AddRange(Strings(client.Value, "roles"));
            }
        }

        var scopes = Strings(payload, "scp").Concat(Strings(payload, "scope")).Concat(Strings(payload, "permissions"))
            .SelectMany(s => s.Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToList();

        // Group names for people reading vars.identity, whether the token carries ids, names or Keycloak paths.
        var groupNames = groups.Select(g => config.Groups.FirstOrDefault(x => string.Equals(x.Id, g, StringComparison.OrdinalIgnoreCase))?.Name ?? g.TrimStart('/')).ToList();
        var result = new IdentityResult
        {
            Ok = true,
            Status = StatusCodes.Status200OK,
            Subject = Text(payload, "sub"),
            ObjectId = Text(payload, "oid"),
            Name = Text(payload, "name"),
            Username = Text(payload, "preferred_username") ?? Text(payload, "upn") ?? Text(payload, "email") ?? Text(payload, "cognito:username"),
            Groups = groupNames,
            Roles = roles,
            Scopes = scopes,
            Claims = payload,
            Provider = slug,
        };

        var all = settings.Match == "all";
        bool HasGroup(string wanted)
        {
            var id = config.Groups.FirstOrDefault(g => string.Equals(g.Name, wanted, StringComparison.OrdinalIgnoreCase))?.Id;
            return groups.Any(g => string.Equals(g, wanted, StringComparison.OrdinalIgnoreCase)
                                   || string.Equals(g.TrimStart('/'), wanted.TrimStart('/'), StringComparison.OrdinalIgnoreCase)
                                   || (id is not null && string.Equals(g, id, StringComparison.OrdinalIgnoreCase)));
        }

        var problem = Missing("group", List(settings.Groups), HasGroup, all)
                      ?? Missing("role", List(settings.Roles), r => roles.Contains(r, StringComparer.Ordinal), all)
                      ?? Missing("scope", List(settings.Scopes), s => scopes.Contains(s, StringComparer.Ordinal), all)
                      ?? MissingClaim(payload, settings.Claims);
        return problem is null ? result : result with { Ok = false, Status = StatusCodes.Status403Forbidden, Error = problem };
    }

    private static string? Missing(string kind, List<string> wanted, Func<string, bool> has, bool all)
    {
        if (wanted.Count == 0)
        {
            return null;
        }

        var missing = wanted.Where(w => !has(w)).ToList();
        if (all ? missing.Count == 0 : missing.Count < wanted.Count)
        {
            return null;
        }

        return all
            ? $"Missing {kind}{(missing.Count == 1 ? "" : "s")}: {string.Join(", ", missing)}"
            : $"Needs one of the {kind}s: {string.Join(", ", wanted)}";
    }

    private static string? MissingClaim(JsonElement payload, List<IdentityClaimSetting> claims)
    {
        foreach (var claim in claims.Where(c => !string.IsNullOrWhiteSpace(c.Name)))
        {
            var name = claim.Name.Trim();
            if (!payload.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
            {
                return $"Missing claim {name}";
            }

            var wanted = claim.Value.Trim();
            if (wanted.Length == 0)
            {
                continue;
            }

            var values = value.ValueKind == JsonValueKind.Array
                ? value.EnumerateArray().Select(Raw).ToList()
                : [Raw(value)];
            if (!values.Contains(wanted, StringComparer.Ordinal))
            {
                return $"Claim {name} is {(value.ValueKind == JsonValueKind.Array ? value.GetRawText() : Raw(value))}, not {wanted}";
            }
        }

        return null;
    }

    private static string Raw(JsonElement value) => value.ValueKind == JsonValueKind.String ? value.GetString()! : value.GetRawText();

    private static List<string> List(string? text) =>
        (text ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    private static IEnumerable<string> Strings(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value))
        {
            return [];
        }

        return value.ValueKind switch
        {
            JsonValueKind.Array => value.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!).ToList(),
            JsonValueKind.String => [value.GetString()!],
            _ => [],
        };
    }

    private static string? Text(JsonElement payload, string name) =>
        payload.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private sealed record IdentityResult
    {
        public bool Ok { get; init; }
        public int Status { get; init; }
        public string? Error { get; init; }
        public string? Provider { get; init; }
        public string? Subject { get; init; }
        public string? ObjectId { get; init; }
        public string? Name { get; init; }
        public string? Username { get; init; }
        public List<string> Groups { get; init; } = [];
        public List<string> Roles { get; init; } = [];
        public List<string> Scopes { get; init; } = [];
        public JsonElement? Claims { get; init; }

        public static IdentityResult Fail(int status, string error) => new() { Ok = false, Status = status, Error = error };

        public ScriptObject ToScript()
        {
            var claims = new ScriptObject();
            if (Claims is { ValueKind: JsonValueKind.Object } payload)
            {
                foreach (var property in payload.EnumerateObject())
                {
                    claims[property.Name] = ScribanRenderer.ParseJson(property.Value.GetRawText());
                }
            }

            return new ScriptObject
            {
                ["ok"] = Ok, ["status"] = Status, ["error"] = Error, ["provider"] = Provider,
                ["subject"] = Subject, ["object_id"] = ObjectId, ["name"] = Name, ["username"] = Username,
                ["groups"] = new ScriptArray(Groups), ["roles"] = new ScriptArray(Roles), ["scopes"] = new ScriptArray(Scopes),
                ["claims"] = claims,
            };
        }
    }
}
