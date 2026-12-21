using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.IdentityModel.Tokens;

namespace DevEcho.Server.Identity;

public enum IdentityEndpoint
{
    Discovery,
    Authorize,
    Token,
    Jwks,
    UserInfo,
    Logout,
    SamlMetadata,
    SamlSso,
    InstanceDiscovery,
    Revoke,
    Introspect,
}

/// <param name="V1">Entra ID v1.0 endpoint (v1 tokens and issuer).</param>
/// <param name="Tenant">The tenant segment of the path, as the app wrote it ("common", a tenant id, a domain).</param>
public sealed record EndpointMatch(IdentityEndpoint Endpoint, bool V1, string? Tenant);

/// <summary>Who is signing in to which app, for building tokens, userinfo and SAML assertions.</summary>
public sealed class ClaimsRequest
{
    public required ProviderContext Provider { get; init; }

    /// <summary>Null for app-only (client credentials) tokens.</summary>
    public MockUser? User { get; init; }

    public required string ClientId { get; init; }
    public MockApp? Client { get; init; }
    public IReadOnlyList<string> Scopes { get; init; } = [];
    public string? Nonce { get; init; }
    public DateTimeOffset AuthTime { get; init; }
    public string SessionId { get; init; } = Guid.NewGuid().ToString();

    /// <summary>Entra ID v1.0 endpoint.</summary>
    public bool V1 { get; init; }

    /// <summary>RFC 8707 resource, Entra v1 resource, or Auth0 audience parameter.</summary>
    public string? Resource { get; init; }

    /// <summary>The client proved who it is with a secret or assertion.</summary>
    public bool ClientAuthenticated { get; init; }

    /// <summary>Tenant segment from the path, when the template has one.</summary>
    public string? TenantSegment { get; init; }
}

/// <summary>An access token's audience and claims.</summary>
public sealed record AccessTokenPlan(string? Audience, Dictionary<string, object> Claims, string Scope);

public sealed record SamlAttribute(string Name, IReadOnlyList<string> Values, string? FriendlyName = null);

/// <summary>A labelled value on the provider's "Connect your app" tab.</summary>
public sealed record ConnectionValue(string Label, string Value, string? Help = null);

public sealed record ConnectionSnippet(string Title, string Language, string Code);

/// <summary>Numbered steps for wiring an app to the provider over one protocol.</summary>
public sealed record ConnectionGuide(string Title, IReadOnlyList<string> Steps);

/// <summary>Thrown for a request the provider refuses; becomes an OAuth error answer.</summary>
public sealed class IdentityProtocolException(string error, string description, int status = 400, int? entraCode = null) : Exception(description)
{
    public string Error { get; } = error;
    public int Status { get; } = status;
    public int? EntraCode { get; } = entraCode;
}

/// <summary>
/// How one kind of identity provider looks from outside: its endpoint paths, issuer, and the claims in its tokens.
/// Add a provider by subclassing this and listing it in <see cref="IdentityTemplates.All"/>.
/// </summary>
public abstract class IdentityTemplate
{
    public static readonly string[] OidcScopes = ["openid", "profile", "email", "offline_access", "phone", "address"];

    public abstract string Id { get; }
    public abstract string Name { get; }
    public abstract string Description { get; }

    /// <summary>Shown first in the picker and marked as most used.</summary>
    public virtual bool Featured => false;

    public virtual bool SupportsOidc => true;
    public virtual bool SupportsSaml => false;

    /// <summary>Default tenant-like value (realm, authorization server), when the template has one.</summary>
    public virtual string DefaultTenant => string.Empty;

    /// <summary>What <see cref="IdentitySettings.Tenant"/> means for this template, or null when it isn't used.</summary>
    public virtual string? TenantLabel => null;

    public virtual string DefaultSlug => Id;

    protected abstract IReadOnlyList<(Regex Pattern, IdentityEndpoint Endpoint, bool V1)> Routes { get; }

    public EndpointMatch? Match(string rest)
    {
        foreach (var (pattern, endpoint, v1) in Routes)
        {
            var match = pattern.Match(rest);
            if (match.Success)
            {
                return new EndpointMatch(endpoint, v1, match.Groups["t"] is { Success: true } t ? Uri.UnescapeDataString(t.Value) : null);
            }
        }

        return null;
    }

    /// <summary>Path of an endpoint below the provider's base address, for discovery documents and the UI.</summary>
    public abstract string PathOf(IdentityEndpoint endpoint, ProviderContext provider, bool v1 = false);

    public abstract string Issuer(ProviderContext provider, bool v1 = false);

    /// <summary>The tenant segment is one this provider answers to.</summary>
    public virtual bool AcceptsTenant(ProviderContext provider, string? segment) =>
        segment is null || string.Equals(segment, provider.Tenant, StringComparison.OrdinalIgnoreCase);

    public virtual JsonObject Discovery(ProviderContext provider, EndpointMatch match)
    {
        var scopes = new JsonArray("openid", "profile", "email", "offline_access");
        string? Url(IdentityEndpoint endpoint, bool front)
        {
            try
            {
                var path = PathOf(endpoint, provider, match.V1);
                return front ? provider.FrontChannel(path) : provider.BackChannel(path);
            }
            catch (ArgumentOutOfRangeException)
            {
                return null;
            }
        }

        var doc = new JsonObject
        {
            ["issuer"] = Issuer(provider, match.V1),
            ["authorization_endpoint"] = Url(IdentityEndpoint.Authorize, true),
            ["token_endpoint"] = Url(IdentityEndpoint.Token, false),
            ["userinfo_endpoint"] = Url(IdentityEndpoint.UserInfo, false),
            ["jwks_uri"] = Url(IdentityEndpoint.Jwks, false),
            ["end_session_endpoint"] = Url(IdentityEndpoint.Logout, true),
            ["revocation_endpoint"] = Url(IdentityEndpoint.Revoke, false),
            ["introspection_endpoint"] = Url(IdentityEndpoint.Introspect, false),
            ["response_types_supported"] = new JsonArray("code", "id_token", "code id_token", "id_token token", "token", "code token", "code id_token token"),
            ["response_modes_supported"] = new JsonArray("query", "fragment", "form_post"),
            ["grant_types_supported"] = new JsonArray("authorization_code", "refresh_token", "client_credentials", "password"),
            ["subject_types_supported"] = new JsonArray("public"),
            ["id_token_signing_alg_values_supported"] = new JsonArray("RS256"),
            ["token_endpoint_auth_methods_supported"] = new JsonArray("client_secret_post", "client_secret_basic", "private_key_jwt", "none"),
            ["code_challenge_methods_supported"] = new JsonArray("S256", "plain"),
            ["scopes_supported"] = scopes,
            ["claims_supported"] = new JsonArray("sub", "iss", "aud", "exp", "iat", "name", "given_name", "family_name", "email", "preferred_username", "groups", "roles", "nonce"),
            ["request_uri_parameter_supported"] = false,
            ["frontchannel_logout_supported"] = true,
        };
        foreach (var empty in doc.Where(e => e.Value is null).Select(e => e.Key).ToList())
        {
            doc.Remove(empty);
        }

        return doc;
    }

    public abstract Dictionary<string, object> IdToken(ClaimsRequest request);

    public abstract AccessTokenPlan AccessToken(ClaimsRequest request);

    public virtual Dictionary<string, object> UserInfo(ClaimsRequest request)
    {
        var user = request.User!;
        var claims = new Dictionary<string, object> { ["sub"] = Subject(request) };
        AddProfile(claims, user, request.Scopes);
        AddExtras(claims, user);
        return claims;
    }

    /// <summary>The subject claim for a user.</summary>
    public virtual string Subject(ClaimsRequest request) => request.User!.Id;

    public virtual string SamlIssuer(ProviderContext provider) => provider.PublicBase + "/saml/metadata";

    public virtual IReadOnlyList<SamlAttribute> SamlAttributes(ClaimsRequest request)
    {
        var user = request.User!;
        var p = request.Provider;
        var list = new List<SamlAttribute>
        {
            new("uid", [user.Id]),
            new("username", [user.Username]),
            new("displayName", [user.DisplayName]),
        };
        Add(list, "givenName", user.GivenName);
        Add(list, "surname", user.FamilyName);
        Add(list, "email", user.Email);
        Add(list, "title", user.JobTitle);
        if (p.GroupClaimValues(user) is { } groups)
        {
            list.Add(new SamlAttribute("groups", groups));
        }

        if (user.Roles.Count > 0)
        {
            list.Add(new SamlAttribute("roles", user.Roles));
        }

        foreach (var extra in user.Claims.Where(c => !string.IsNullOrWhiteSpace(c.Name)))
        {
            list.Add(new SamlAttribute(extra.Name.Trim(), [extra.Value]));
        }

        return list;
    }

    /// <summary>The value SAML sends as NameID.</summary>
    public virtual string SamlNameId(ClaimsRequest request) => request.Provider.Settings.SamlNameIdFormat switch
    {
        SamlNameIdFormats.Persistent => request.User!.Id,
        SamlNameIdFormats.Transient => "_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant(),
        _ => request.User!.Email ?? request.User.Username,
    };

    public abstract IdentityConfig Sample();

    public abstract IReadOnlyList<ConnectionValue> Connection(ProviderContext provider);

    /// <summary>Step-by-step wiring for each protocol the provider speaks, shown at the top of Connect your app.</summary>
    public virtual IReadOnlyList<ConnectionGuide> Guides(ProviderContext provider)
    {
        var guides = new List<ConnectionGuide>();
        if (SupportsOidc)
        {
            guides.Add(new ConnectionGuide("OpenID Connect / OAuth", OidcSteps(provider)));
        }

        if (SupportsSaml)
        {
            guides.Add(new ConnectionGuide("SAML", SamlSteps(provider)));
        }

        return guides;
    }

    protected virtual IReadOnlyList<string> OidcSteps(ProviderContext provider) =>
    [
        "Under Apps, add your app (or use one of ours) and copy its client ID. With Accept unknown apps on, any client ID works, so this is optional.",
        "If you want redirects checked, add your app's callback (for example https://localhost:5001/signin-oidc) to the app's redirect URIs.",
        $"In your app, set the authority to {Authority(provider)} and the client ID. Any client secret is accepted unless the app has one.",
        "We answer over plain http: switch off your library's HTTPS metadata check (RequireHttpsMetadata = false in ASP.NET Core).",
        "Run your app and sign in. You land on our sign-in page: pick a person and press Sign in. The Activity tab shows every sign-in and error.",
    ];

    protected virtual IReadOnlyList<string> SamlSteps(ProviderContext provider) =>
    [
        "Under Apps, add a SAML app: its entity ID is your app's (service provider) entity ID, and the reply URL (ACS) is where your app receives the SAML response.",
        $"In your app, point the identity provider at our metadata, {provider.FrontChannel(PathOf(IdentityEndpoint.SamlMetadata, provider))}. Most libraries read our entity ID, sign-on URL and signing certificate from it.",
        $"If your library wants them by hand: entity ID {SamlIssuer(provider)}, sign-on URL {provider.FrontChannel(PathOf(IdentityEndpoint.SamlSso, provider))}, and the signing certificate from Download (.pem) below.",
        "Nothing to send back: we don't check signed AuthnRequests or encrypt assertions, so your app's own certificate isn't needed.",
        "Sign in from your app, pick a person, and we post a signed response to the reply URL. Try sign-in, SAML, shows the same response and checks its signature.",
    ];

    public virtual IReadOnlyList<ConnectionSnippet> Snippets(ProviderContext provider) =>
    [
        new("ASP.NET Core (OpenID Connect)", "csharp",
            $$"""
            builder.Services.AddAuthentication(options =>
                {
                    options.DefaultScheme = CookieAuthenticationDefaults.AuthenticationScheme;
                    options.DefaultChallengeScheme = OpenIdConnectDefaults.AuthenticationScheme;
                })
                .AddCookie()
                .AddOpenIdConnect(options =>
                {
                    options.Authority = "{{Authority(provider)}}";
                    options.ClientId = "{{FirstClientId(provider)}}";
                    options.ResponseType = "code";
                    options.RequireHttpsMetadata = false; // we answer over http
                    options.MapInboundClaims = false;
                    options.TokenValidationParameters.RoleClaimType = "roles";
                });
            """),
    ];

    /// <summary>The address apps use as authority / issuer to find the discovery document.</summary>
    public virtual string Authority(ProviderContext provider) => Issuer(provider);

    public virtual string DiscoveryUrl(ProviderContext provider) => provider.FrontChannel(PathOf(IdentityEndpoint.Discovery, provider));

    protected static string FirstClientId(ProviderContext provider) =>
        provider.Config.Apps.FirstOrDefault(a => a.SamlEntityId is null)?.ClientId ?? "your-client-id";

    // ---- shared helpers ----

    protected static Regex R(string pattern) => new("^" + pattern + "/?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    protected static void Add(List<SamlAttribute> list, string name, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            list.Add(new SamlAttribute(name, [value]));
        }
    }

    protected static void Set(Dictionary<string, object> claims, string name, object? value)
    {
        switch (value)
        {
            case null:
            case string s when string.IsNullOrWhiteSpace(s):
            case System.Collections.ICollection { Count: 0 }:
                return;
            default:
                claims[name] = value;
                break;
        }
    }

    /// <summary>OIDC standard profile claims allowed by the scopes (all of them when no OIDC scopes were asked for).</summary>
    protected static void AddProfile(Dictionary<string, object> claims, MockUser user, IReadOnlyList<string> scopes)
    {
        var all = !scopes.Any(s => s is "profile" or "email");
        if (all || scopes.Contains("profile"))
        {
            Set(claims, "name", user.DisplayName);
            Set(claims, "given_name", user.GivenName);
            Set(claims, "family_name", user.FamilyName);
            Set(claims, "preferred_username", user.Username);
        }

        if ((all || scopes.Contains("email")) && !string.IsNullOrWhiteSpace(user.Email))
        {
            claims["email"] = user.Email;
            claims["email_verified"] = true;
        }
    }

    /// <summary>The user's extra claims, last so they win. Values that read as JSON are sent as JSON.</summary>
    public static void AddExtras(Dictionary<string, object> claims, MockUser user)
    {
        foreach (var extra in user.Claims)
        {
            var name = extra.Name.Trim();
            if (name.Length > 0)
            {
                claims[name] = ParseValue(extra.Value);
            }
        }
    }

    public static object ParseValue(string value)
    {
        var trimmed = value.Trim();
        if (trimmed.Length > 0 && (trimmed[0] is '[' or '{' or '"' or '-' || char.IsDigit(trimmed[0]) || trimmed is "true" or "false"))
        {
            try
            {
                return JsonSerializer.Deserialize<JsonElement>(trimmed);
            }
            catch (JsonException)
            {
                // Not JSON after all: a plain string.
            }
        }

        return value;
    }

    /// <summary>A stable id derived from text, formatted as a GUID (service principal ids, pairwise subjects).</summary>
    public static string StableGuid(string text)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return new Guid(hash.AsSpan(0, 16)).ToString();
    }

    public static string StableHash(string text, int length) =>
        Base64UrlEncoder.Encode(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..length];

    protected static string RandomToken(int bytes = 24) => Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(bytes));

    /// <summary>Scopes that aren't OIDC's own.</summary>
    protected static List<string> ApiScopes(IReadOnlyList<string> scopes) =>
        scopes.Where(s => !OidcScopes.Contains(s, StringComparer.OrdinalIgnoreCase)).ToList();

    protected static List<MockUser> SampleUsers(string domain, MockGroup admins, MockGroup developers, MockGroup readers) =>
    [
        new()
        {
            Id = Guid.CreateVersion7().ToString(), Username = $"alex.admin@{domain}", DisplayName = "Alex Admin", GivenName = "Alex", FamilyName = "Admin",
            Email = $"alex.admin@{domain}", JobTitle = "Platform lead", Groups = [admins.Id, developers.Id], Roles = ["Admin"],
        },
        new()
        {
            Id = Guid.CreateVersion7().ToString(), Username = $"sam.developer@{domain}", DisplayName = "Sam Developer", GivenName = "Sam", FamilyName = "Developer",
            Email = $"sam.developer@{domain}", JobTitle = "Software engineer", Groups = [developers.Id], Roles = ["Writer"],
        },
        new()
        {
            Id = Guid.CreateVersion7().ToString(), Username = $"riley.reader@{domain}", DisplayName = "Riley Reader", GivenName = "Riley", FamilyName = "Reader",
            Email = $"riley.reader@{domain}", JobTitle = "Analyst", Groups = [readers.Id], Roles = ["Reader"],
        },
        new()
        {
            Id = Guid.CreateVersion7().ToString(), Username = $"casey.blocked@{domain}", DisplayName = "Casey Blocked", GivenName = "Casey", FamilyName = "Blocked",
            Email = $"casey.blocked@{domain}", Disabled = true,
        },
    ];
}
