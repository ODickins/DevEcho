using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using DevEcho.Server.Calls;
using Scriban.Runtime;

namespace DevEcho.Server.Processing.Processors;

public sealed class OAuthClientSetting
{
    public string ClientId { get; set; } = string.Empty;
    public string? RedirectUris { get; set; }
}

public sealed class OAuthServerSettings
{
    public string IssuerPath { get; set; } = "/oauth";
    public string? IssuerUrl { get; set; }
    public List<OAuthClientSetting> Clients { get; set; } = [];
    public string? ClientSecret { get; set; }
    public string Subject { get; set; } = "test-user";
    public string Scopes { get; set; } = "openid profile email offline_access";
    public string? Audience { get; set; }
    public int AccessTokenMinutes { get; set; } = 60;
    public List<TokenClaimSetting> Claims { get; set; } = [];
}

/// <summary>
/// A pretend OAuth 2.0 / OpenID Connect provider: discovery, JWKS, authorize (auto-approves), token, userinfo,
/// introspect, revoke and logout, all under one path. Tokens are RS256 JWTs.
/// </summary>
public sealed class OAuthServerProcessor(
    ScribanRenderer renderer,
    OAuthSigningKey signingKey,
    OAuthGrants grants,
    SecretProtector secrets,
    TimeProvider time) : Processor<OAuthServerSettings>
{
    public const string TypeName = "oauth-server";
    private static readonly string[] BlockedSchemes = ["javascript", "data", "vbscript", "file"];
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public override string Type => TypeName;
    public override string Name => "OAuth / OIDC server";
    public override string Category => ProcessorCategories.Protocols;
    public override bool IsBodyWriter => true;
    public override string Description =>
        "A pretend sign-in provider: discovery, JWKS, authorize, token, userinfo and more, so apps can sign in against us. Use a flow path like /oauth/{**endpoint}.";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        Field.Text("issuerPath", "Base path", "/oauth",
            "The flow's path without the {**endpoint} part. Endpoints live under it: /.well-known/openid-configuration, /authorize, /token, /jwks, /userinfo, /introspect, /revoke, /logout.") with { Required = true },
        Field.Text("issuerUrl", "Issuer URL", "",
            "Optional. Empty: worked out from the request, e.g. http://localhost:5080/oauth. Set it when apps reach us by another name, such as a Docker service name."),
        new ProcessorField("clients", "Clients", ProcessorFieldKinds.Rows, new JsonArray(),
            "Empty accepts any client id and redirect URI. With rows, only these clients can sign in; redirect URIs are comma separated (empty allows any).",
            Columns: [Field.Text("clientId", "Client id", ""), Field.Text("redirectUris", "Redirect URIs", "")]),
        new ProcessorField("clientSecret", "Client secret", ProcessorFieldKinds.Password, null, "Optional, stored encrypted. When set, the token endpoint checks it (Basic auth or client_secret)."),
        Field.Text("subject", "Signs in as", "test-user",
            "Scriban. Who authorize signs in (it approves at once, no sign-in page). The password grant uses the username sent instead.") with { Required = true },
        Field.Text("scopes", "Scopes offered", "openid profile email offline_access", "Space separated. Listed in discovery; requests can ask for any."),
        Field.Text("audience", "Audience (aud)", "", "Optional. Empty uses the client id."),
        Field.Number("accessTokenMinutes", "Token lifetime (minutes)", 60, 1, 10080),
        new ProcessorField("claims", "Claims", ProcessorFieldKinds.Rows,
            new JsonArray(
                new JsonObject { ["name"] = "name", ["value"] = "Test User" },
                new JsonObject { ["name"] = "email", ["value"] = "{{ oauth.subject }}@example.com" }),
            "Added to tokens and userinfo. Scriban values see oauth.subject, oauth.client_id, oauth.scope and oauth.grant_type.",
            Columns: [Field.Text("name", "Claim", ""), Field.Text("value", "Value (Scriban)", "")]),
    ];

    protected override async Task ExecuteAsync(ProcessorContext context, OAuthServerSettings settings, CancellationToken cancellationToken)
    {
        var basePath = "/" + settings.IssuerPath.Trim().Trim('/');
        var path = context.Request.Path;
        if (!path.StartsWith(basePath, StringComparison.OrdinalIgnoreCase) || (path.Length > basePath.Length && path[basePath.Length] != '/'))
        {
            Error(context, 404, "not_found", $"This step serves paths under {basePath}. Set the flow's path to {basePath}/{{**endpoint}}.");
            return;
        }

        var endpoint = path[basePath.Length..].TrimEnd('/').ToLowerInvariant();
        var issuer = Issuer(context, settings, basePath);
        context.StepNote = endpoint.Length == 0 ? "(base path)" : endpoint;
        switch (endpoint)
        {
            case "/.well-known/openid-configuration" or "/.well-known/oauth-authorization-server":
                Discovery(context, settings, issuer);
                break;
            case "/jwks":
                Write(context, 200, new JsonObject { ["keys"] = new JsonArray(JsonSerializer.SerializeToNode(signingKey.Jwk())) });
                break;
            case "/public-key.pem":
                context.Response.ContentType = "application/x-pem-file";
                context.Response.SetBody(signingKey.PublicKeyPem);
                break;
            case "/authorize":
                Authorize(context, settings, issuer);
                break;
            case "/token":
                Token(context, settings, issuer);
                break;
            case "/userinfo":
                await UserInfoAsync(context, issuer);
                break;
            case "/introspect":
                await IntrospectAsync(context, issuer);
                break;
            case "/revoke":
                context.Response.StatusCode = 200;
                context.Response.SetBody(string.Empty);
                break;
            case "/logout":
                Logout(context);
                break;
            default:
                Error(context, 404, "not_found", $"There's no {endpoint} endpoint. Try {basePath}/.well-known/openid-configuration.");
                break;
        }
    }

    private static string Issuer(ProcessorContext context, OAuthServerSettings settings, string basePath)
    {
        if (!string.IsNullOrWhiteSpace(settings.IssuerUrl))
        {
            return settings.IssuerUrl.Trim().TrimEnd('/');
        }

        var headers = context.Request.Headers;
        var scheme = headers.GetValueOrDefault("x-forwarded-proto")?.Split(',')[0].Trim() is { Length: > 0 } proto ? proto : "http";
        var host = headers.GetValueOrDefault("x-forwarded-host")?.Split(',')[0].Trim() is { Length: > 0 } forwarded
            ? forwarded
            : headers.GetValueOrDefault("host") ?? "localhost";
        return $"{scheme}://{host}{basePath}";
    }

    private static void Discovery(ProcessorContext context, OAuthServerSettings settings, string issuer)
    {
        var scopes = settings.Scopes.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Write(context, 200, new JsonObject
        {
            ["issuer"] = issuer,
            ["authorization_endpoint"] = issuer + "/authorize",
            ["token_endpoint"] = issuer + "/token",
            ["userinfo_endpoint"] = issuer + "/userinfo",
            ["jwks_uri"] = issuer + "/jwks",
            ["introspection_endpoint"] = issuer + "/introspect",
            ["revocation_endpoint"] = issuer + "/revoke",
            ["end_session_endpoint"] = issuer + "/logout",
            ["scopes_supported"] = new JsonArray(scopes.Select(s => (JsonNode)s).ToArray()),
            ["response_types_supported"] = new JsonArray("code"),
            ["response_modes_supported"] = new JsonArray("query"),
            ["grant_types_supported"] = new JsonArray("authorization_code", "client_credentials", "password", "refresh_token"),
            ["subject_types_supported"] = new JsonArray("public"),
            ["id_token_signing_alg_values_supported"] = new JsonArray("RS256"),
            ["token_endpoint_auth_methods_supported"] = new JsonArray("client_secret_basic", "client_secret_post", "none"),
            ["code_challenge_methods_supported"] = new JsonArray("S256", "plain"),
            ["claims_supported"] = new JsonArray(new[] { "sub", "iss", "aud", "exp", "iat", "nonce" }
                .Concat(settings.Claims.Select(c => c.Name.Trim()).Where(n => n.Length > 0)).Distinct().Select(n => (JsonNode)n).ToArray()),
        });
    }

    private void Authorize(ProcessorContext context, OAuthServerSettings settings, string issuer)
    {
        string? Q(string name) => Param(context, name);
        var clientId = Q("client_id");
        var redirectUri = Q("redirect_uri");
        if (string.IsNullOrEmpty(clientId))
        {
            Error(context, 400, "invalid_request", "client_id is missing.");
            return;
        }

        if (settings.Clients.Count > 0 && FindClient(settings, clientId) is null)
        {
            Error(context, 400, "unauthorized_client", $"We don't know client {clientId}. Add it to the Clients list.");
            return;
        }

        if (string.IsNullOrEmpty(redirectUri) || !Uri.TryCreate(redirectUri, UriKind.Absolute, out var redirect)
            || BlockedSchemes.Contains(redirect.Scheme, StringComparer.OrdinalIgnoreCase))
        {
            Error(context, 400, "invalid_request", "redirect_uri is missing or isn't an absolute URL.");
            return;
        }

        if (FindClient(settings, clientId) is { } client && Split(client.RedirectUris) is { Count: > 0 } allowed && !allowed.Contains(redirectUri, StringComparer.Ordinal))
        {
            Error(context, 400, "invalid_request", $"redirect_uri {redirectUri} isn't one of client {clientId}'s redirect URIs.");
            return;
        }

        var state = Q("state");
        if (Q("response_type") != "code")
        {
            Redirect(context, redirectUri, new() { ["error"] = "unsupported_response_type", ["error_description"] = "Only response_type=code is supported.", ["state"] = state });
            return;
        }

        var method = Q("code_challenge_method") ?? (Q("code_challenge") is null ? null : "plain");
        if (method is not null and not "S256" and not "plain")
        {
            Redirect(context, redirectUri, new() { ["error"] = "invalid_request", ["error_description"] = "code_challenge_method must be S256 or plain.", ["state"] = state });
            return;
        }

        var scope = Q("scope") ?? "openid";
        var subject = renderer.Render(settings.Subject, context).Trim();
        var code = grants.AddCode(new OAuthGrant(context.Flow.Id, clientId, subject.Length > 0 ? subject : "test-user", scope,
            redirectUri, Q("nonce"), Q("code_challenge"), method));
        Redirect(context, redirectUri, new() { ["code"] = code, ["state"] = state, ["iss"] = issuer });
        context.StepNote = $"/authorize: signed in {subject} for {clientId}, sent a code to {redirect.GetLeftPart(UriPartial.Path)}";
    }

    private void Token(ProcessorContext context, OAuthServerSettings settings, string issuer)
    {
        if (context.Request.Method != "POST")
        {
            Error(context, 405, "invalid_request", "The token endpoint takes POST with a form body.");
            return;
        }

        var (clientId, clientSecret) = ClientCredentials(context);
        if (string.IsNullOrEmpty(clientId))
        {
            Error(context, 401, "invalid_client", "Send client_id (in the form, or with Basic auth).");
            return;
        }

        if (settings.Clients.Count > 0 && FindClient(settings, clientId) is null)
        {
            Error(context, 401, "invalid_client", $"We don't know client {clientId}.");
            return;
        }

        var expected = secrets.Unprotect(settings.ClientSecret);
        if (!string.IsNullOrEmpty(expected) && !FixedEquals(expected, clientSecret ?? string.Empty))
        {
            Error(context, 401, "invalid_client", "The client secret is wrong.");
            return;
        }

        var grantType = Param(context, "grant_type");
        OAuthGrant grant;
        switch (grantType)
        {
            case "authorization_code":
                var code = Param(context, "code");
                if (code is null || grants.TakeCode(code) is not { } byCode || byCode.FlowId != context.Flow.Id)
                {
                    Error(context, 400, "invalid_grant", "The code is unknown, used already or expired (codes last 5 minutes and work once).");
                    return;
                }

                if (byCode.ClientId != clientId || (byCode.RedirectUri is not null && Param(context, "redirect_uri") is { } uri && uri != byCode.RedirectUri))
                {
                    Error(context, 400, "invalid_grant", "The code was issued to another client or redirect_uri.");
                    return;
                }

                if (byCode.CodeChallenge is not null)
                {
                    var verifier = Param(context, "code_verifier") ?? string.Empty;
                    var computed = byCode.CodeChallengeMethod == "S256" ? OAuthGrant.S256(verifier) : verifier;
                    if (!FixedEquals(computed, byCode.CodeChallenge))
                    {
                        Error(context, 400, "invalid_grant", "code_verifier doesn't match the code_challenge (PKCE).");
                        return;
                    }
                }

                grant = byCode;
                break;
            case "refresh_token":
                var refresh = Param(context, "refresh_token");
                if (refresh is null || grants.TakeRefreshToken(refresh) is not { } byRefresh || byRefresh.FlowId != context.Flow.Id || byRefresh.ClientId != clientId)
                {
                    Error(context, 400, "invalid_grant", "The refresh token is unknown, used already or expired.");
                    return;
                }

                grant = byRefresh with { Nonce = null };
                break;
            case "client_credentials":
                grant = new OAuthGrant(context.Flow.Id, clientId, clientId, Param(context, "scope") ?? string.Empty);
                break;
            case "password":
                var username = Param(context, "username");
                if (string.IsNullOrEmpty(username))
                {
                    Error(context, 400, "invalid_request", "username is missing.");
                    return;
                }

                grant = new OAuthGrant(context.Flow.Id, clientId, username, Param(context, "scope") ?? "openid");
                break;
            default:
                Error(context, 400, "unsupported_grant_type", $"grant_type {grantType ?? "(missing)"} isn't supported. Use authorization_code, client_credentials, password or refresh_token.");
                return;
        }

        var scopes = grant.Scope.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var lifetime = TimeSpan.FromMinutes(Math.Clamp(settings.AccessTokenMinutes, 1, 10080));
        var extra = ExtraClaims(context, settings, grant, grantType!);
        var now = time.GetUtcNow().UtcDateTime;
        var accessClaims = new Dictionary<string, object>(extra)
        {
            ["sub"] = grant.Subject,
            ["client_id"] = clientId,
            ["jti"] = Guid.CreateVersion7().ToString(),
        };
        if (scopes.Length > 0)
        {
            accessClaims["scope"] = grant.Scope;
        }

        var answer = new JsonObject
        {
            ["access_token"] = Sign(issuer, string.IsNullOrWhiteSpace(settings.Audience) ? clientId : settings.Audience.Trim(), accessClaims, now, lifetime),
            ["token_type"] = "Bearer",
            ["expires_in"] = (long)lifetime.TotalSeconds,
            ["scope"] = grant.Scope,
        };

        if (scopes.Contains("openid") && grantType != "client_credentials")
        {
            var idClaims = new Dictionary<string, object>(extra) { ["sub"] = grant.Subject, ["auth_time"] = new DateTimeOffset(now).ToUnixTimeSeconds() };
            if (grant.Nonce is not null)
            {
                idClaims["nonce"] = grant.Nonce;
            }

            answer["id_token"] = Sign(issuer, clientId, idClaims, now, lifetime);
        }

        if (grantType != "client_credentials")
        {
            answer["refresh_token"] = grants.AddRefreshToken(grant with { Nonce = null, CodeChallenge = null, ExpiresAt = default });
        }

        context.Response.Headers["Cache-Control"] = "no-store";
        Write(context, 200, answer);
        context.StepNote = $"/token: {grantType} for {grant.Subject} ({clientId})";
    }

    private async Task UserInfoAsync(ProcessorContext context, string issuer)
    {
        var token = context.Request.Headers.GetValueOrDefault("authorization") is { } auth && auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
            ? auth["Bearer ".Length..].Trim()
            : Param(context, "access_token");
        var result = await ValidateAsync(token, issuer);
        if (result is null)
        {
            context.Response.Headers["WWW-Authenticate"] = "Bearer error=\"invalid_token\"";
            Error(context, 401, "invalid_token", "Send a valid access token from this server as a Bearer token.");
            return;
        }

        var info = new JsonObject();
        foreach (var (name, value) in result.Claims)
        {
            if (name is "iss" or "aud" or "exp" or "iat" or "nbf" or "jti" or "client_id" or "scope")
            {
                continue;
            }

            info[name] = JsonSerializer.SerializeToNode(value);
        }

        Write(context, 200, info);
    }

    private async Task IntrospectAsync(ProcessorContext context, string issuer)
    {
        var result = await ValidateAsync(Param(context, "token"), issuer);
        if (result is null)
        {
            Write(context, 200, new JsonObject { ["active"] = false });
            return;
        }

        var answer = new JsonObject { ["active"] = true };
        foreach (var (name, value) in result.Claims)
        {
            answer[name] = JsonSerializer.SerializeToNode(value);
        }

        Write(context, 200, answer);
    }

    private static void Logout(ProcessorContext context)
    {
        var target = Param(context, "post_logout_redirect_uri");
        if (target is not null && Uri.TryCreate(target, UriKind.Absolute, out var uri) && !BlockedSchemes.Contains(uri.Scheme, StringComparer.OrdinalIgnoreCase))
        {
            Redirect(context, target, new() { ["state"] = Param(context, "state") });
            return;
        }

        Write(context, 200, new JsonObject { ["message"] = "Signed out." });
    }

    private async Task<TokenValidationResult?> ValidateAsync(string? token, string issuer)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return null;
        }

        var result = await new JsonWebTokenHandler().ValidateTokenAsync(token, new TokenValidationParameters
        {
            ValidIssuer = issuer,
            ValidateAudience = false,
            IssuerSigningKey = signingKey.Key,
            ClockSkew = TimeSpan.FromSeconds(30),
        });
        return result.IsValid ? result : null;
    }

    private string Sign(string issuer, string audience, Dictionary<string, object> claims, DateTime now, TimeSpan lifetime) =>
        new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false }.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            Claims = claims,
            IssuedAt = now,
            NotBefore = now,
            Expires = now + lifetime,
            SigningCredentials = new SigningCredentials(signingKey.Key, SecurityAlgorithms.RsaSha256),
        });

    private Dictionary<string, object> ExtraClaims(ProcessorContext context, OAuthServerSettings settings, OAuthGrant grant, string grantType)
    {
        var globals = new Dictionary<string, object?>
        {
            ["oauth"] = new ScriptObject { ["subject"] = grant.Subject, ["client_id"] = grant.ClientId, ["scope"] = grant.Scope, ["grant_type"] = grantType },
        };
        var claims = new Dictionary<string, object>();
        foreach (var claim in settings.Claims)
        {
            var name = claim.Name.Trim();
            if (name.Length == 0 || name is "iss" or "sub" or "aud" or "exp" or "iat" or "nbf")
            {
                continue;
            }

            var value = renderer.Render(claim.Value ?? string.Empty, context, globals).Trim();
            claims[name] = value switch
            {
                "true" => true,
                "false" => false,
                _ when long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) => number,
                _ => value,
            };
        }

        return claims;
    }

    private static OAuthClientSetting? FindClient(OAuthServerSettings settings, string clientId) =>
        settings.Clients.FirstOrDefault(c => string.Equals(c.ClientId.Trim(), clientId, StringComparison.Ordinal));

    private static List<string> Split(string? list) =>
        (list ?? string.Empty).Split([',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    private static (string? Id, string? Secret) ClientCredentials(ProcessorContext context)
    {
        if (context.Request.Headers.GetValueOrDefault("authorization") is { } auth && auth.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(auth["Basic ".Length..].Trim()));
                var colon = decoded.IndexOf(':');
                if (colon > 0)
                {
                    return (Uri.UnescapeDataString(decoded[..colon]), Uri.UnescapeDataString(decoded[(colon + 1)..]));
                }
            }
            catch (FormatException)
            {
            }
        }

        return (Param(context, "client_id"), Param(context, "client_secret"));
    }

    /// <summary>A form field, or a query parameter when there's no form field of that name.</summary>
    private static string? Param(ProcessorContext context, string name)
    {
        var value = context.Request.Form?.GetValueOrDefault(name)?.FirstOrDefault()
            ?? context.Request.Query.GetValueOrDefault(name)?.FirstOrDefault();
        return string.IsNullOrEmpty(value) ? null : value;
    }

    private static bool FixedEquals(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));

    private static void Redirect(ProcessorContext context, string target, Dictionary<string, string?> query)
    {
        context.Response.StatusCode = StatusCodes.Status302Found;
        context.Response.Headers["Location"] = QueryHelpers.AddQueryString(target, query.Where(q => q.Value is not null)!);
        context.Response.Headers["Cache-Control"] = "no-store";
        context.Response.SetBody(string.Empty);
    }

    private static void Error(ProcessorContext context, int status, string error, string description)
    {
        Write(context, status, new JsonObject { ["error"] = error, ["error_description"] = description, ["errorMessage"] = description });
        context.StepNote = $"{status} {error}: {description}";
    }

    private static void Write(ProcessorContext context, int status, JsonObject body)
    {
        context.Response.StatusCode = status;
        context.Response.ContentType = "application/json; charset=utf-8";
        context.Response.SetBody(body.ToJsonString(Json));
    }
}
