using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DevEcho.Server.Identity.Templates;

/// <summary>
/// A provider whose endpoints sit at fixed paths below one issuer prefix. Subclasses list the paths and shape the claims.
/// </summary>
public abstract class PathMapTemplate : IdentityTemplate
{
    /// <summary>Path below the base address that the issuer and endpoints start with ("" or "realms/dev").</summary>
    protected virtual string Prefix(ProviderContext provider) => string.Empty;

    /// <summary>Endpoint paths below <see cref="Prefix"/>. The first path for each endpoint is the one we publish.</summary>
    protected abstract IReadOnlyList<(string Path, IdentityEndpoint Endpoint)> Paths { get; }

    /// <summary>Regex for the prefix, with a "t" group when it holds the tenant.</summary>
    protected virtual string PrefixPattern => string.Empty;

    private IReadOnlyList<(Regex, IdentityEndpoint, bool)>? _routes;

    protected override IReadOnlyList<(Regex Pattern, IdentityEndpoint Endpoint, bool V1)> Routes => _routes ??= Paths
        .Select(p => (R((PrefixPattern.Length > 0 ? PrefixPattern + "/" : string.Empty) + Regex.Escape(p.Path).Replace("\\{t}", "(?<t>[^/]+)")), p.Endpoint, false))
        .ToList();

    public override string PathOf(IdentityEndpoint endpoint, ProviderContext provider, bool v1 = false)
    {
        var path = Paths.FirstOrDefault(p => p.Endpoint == endpoint).Path
                   ?? throw new ArgumentOutOfRangeException(nameof(endpoint), endpoint, $"{Name} has no such endpoint.");
        var prefix = Prefix(provider);
        path = path.Replace("{t}", provider.Tenant, StringComparison.Ordinal);
        return prefix.Length == 0 ? path : prefix + "/" + path;
    }

    public override string Issuer(ProviderContext provider, bool v1 = false)
    {
        var prefix = Prefix(provider);
        return prefix.Length == 0 ? provider.PublicBase : provider.PublicBase + "/" + prefix;
    }

    public override IReadOnlyList<ConnectionValue> Connection(ProviderContext provider)
    {
        var list = new List<ConnectionValue>
        {
            new("Issuer / authority", Authority(provider), "Apps find everything else from here."),
            new("OpenID configuration", DiscoveryUrl(provider)),
            new("Authorize endpoint", provider.FrontChannel(PathOf(IdentityEndpoint.Authorize, provider))),
            new("Token endpoint", provider.FrontChannel(PathOf(IdentityEndpoint.Token, provider))),
            new("UserInfo endpoint", provider.FrontChannel(PathOf(IdentityEndpoint.UserInfo, provider))),
            new("Signing keys (JWKS)", provider.FrontChannel(PathOf(IdentityEndpoint.Jwks, provider))),
            new("Logout endpoint", provider.FrontChannel(PathOf(IdentityEndpoint.Logout, provider))),
        };
        if (SupportsSaml)
        {
            list.Add(new ConnectionValue("SAML metadata", provider.FrontChannel(PathOf(IdentityEndpoint.SamlMetadata, provider))));
            list.Add(new ConnectionValue("SAML single sign-on URL", provider.FrontChannel(PathOf(IdentityEndpoint.SamlSso, provider))));
            list.Add(new ConnectionValue("SAML entity ID", SamlIssuer(provider)));
        }

        return list;
    }

    /// <summary>Audience for access tokens when the app doesn't ask for one.</summary>
    protected virtual string? DefaultAudience(ClaimsRequest request) => request.ClientId;

    protected string? Audience(ClaimsRequest request) =>
        !string.IsNullOrWhiteSpace(request.Resource) ? request.Resource.Trim() : DefaultAudience(request);

    protected static string Scope(ClaimsRequest request) => string.Join(" ", request.Scopes);

    protected static IdentityConfig SimpleSample(string domain, Func<string, string> groupId, IdentitySettings settings, params MockApp[] apps)
    {
        MockGroup admins = new() { Id = groupId("admins"), Name = "admins" };
        MockGroup developers = new() { Id = groupId("developers"), Name = "developers" };
        MockGroup readers = new() { Id = groupId("readers"), Name = "readers" };
        return new IdentityConfig
        {
            Settings = settings,
            Groups = [admins, developers, readers],
            Users = SampleUsers(domain, admins, developers, readers),
            Apps = apps.ToList(),
        };
    }
}

/// <summary>Plain OpenID Connect with standard claims, groups and roles. Good default for any OIDC library.</summary>
public sealed class GenericOidcTemplate : PathMapTemplate
{
    public override string Id => "generic-oidc";
    public override string Name => "Generic OpenID Connect";
    public override string Description => "Standard OIDC and OAuth 2.0 at simple paths: /authorize, /token, /userinfo, /jwks. Standard claims plus groups and roles.";
    public override string DefaultSlug => "oidc";

    protected override IReadOnlyList<(string Path, IdentityEndpoint Endpoint)> Paths { get; } =
    [
        (".well-known/openid-configuration", IdentityEndpoint.Discovery),
        ("authorize", IdentityEndpoint.Authorize),
        ("token", IdentityEndpoint.Token),
        ("userinfo", IdentityEndpoint.UserInfo),
        ("jwks", IdentityEndpoint.Jwks),
        (".well-known/jwks.json", IdentityEndpoint.Jwks),
        ("logout", IdentityEndpoint.Logout),
        ("revoke", IdentityEndpoint.Revoke),
        ("introspect", IdentityEndpoint.Introspect),
    ];

    public override Dictionary<string, object> IdToken(ClaimsRequest request)
    {
        var user = request.User!;
        var claims = new Dictionary<string, object>
        {
            ["iss"] = Issuer(request.Provider),
            ["aud"] = request.ClientId,
            ["sub"] = Subject(request),
            ["auth_time"] = request.AuthTime.ToUnixTimeSeconds(),
            ["azp"] = request.ClientId,
            ["sid"] = request.SessionId,
        };
        Set(claims, "nonce", request.Nonce);
        AddProfile(claims, user, request.Scopes);
        Set(claims, "groups", request.Provider.GroupClaimValues(user));
        Set(claims, "roles", user.Roles.ToList());
        AddExtras(claims, user);
        return claims;
    }

    public override AccessTokenPlan AccessToken(ClaimsRequest request)
    {
        var claims = new Dictionary<string, object>
        {
            ["iss"] = Issuer(request.Provider),
            ["client_id"] = request.ClientId,
            ["scope"] = Scope(request),
            ["jti"] = RandomToken(16),
        };
        Set(claims, "aud", Audience(request));
        if (request.User is { } user)
        {
            claims["sub"] = Subject(request);
            Set(claims, "preferred_username", user.Username);
            Set(claims, "name", user.DisplayName);
            Set(claims, "email", user.Email);
            Set(claims, "groups", request.Provider.GroupClaimValues(user));
            Set(claims, "roles", user.Roles.ToList());
            AddExtras(claims, user);
        }
        else
        {
            claims["sub"] = request.ClientId;
            Set(claims, "roles", request.Client?.AppRoles.ToList());
        }

        return new AccessTokenPlan(Audience(request), claims, Scope(request));
    }

    public override Dictionary<string, object> UserInfo(ClaimsRequest request)
    {
        var claims = base.UserInfo(request);
        Set(claims, "groups", request.Provider.GroupClaimValues(request.User!));
        Set(claims, "roles", request.User!.Roles.ToList());
        return claims;
    }

    public override IdentityConfig Sample() => SimpleSample("example.com", n => n, new IdentitySettings { GroupClaim = GroupClaimKinds.Names },
        new MockApp { ClientId = "web-app", Name = "Web app" },
        new MockApp { ClientId = "api", Name = "API", Scopes = ["read", "write"] },
        new MockApp { ClientId = "worker", Name = "Background worker", AppRoles = ["data.read"] });
}

/// <summary>Auth0: /authorize, /oauth/token, /.well-known/jwks.json, /userinfo, /v2/logout; issuer ends with a slash.</summary>
public sealed class Auth0Template : PathMapTemplate
{
    public override string Id => "auth0";
    public override string Name => "Auth0";
    public override string Description => "Auth0 tenant paths (/oauth/token, /v2/logout), the audience parameter, auth0| subjects and a trailing-slash issuer.";

    protected override IReadOnlyList<(string Path, IdentityEndpoint Endpoint)> Paths { get; } =
    [
        (".well-known/openid-configuration", IdentityEndpoint.Discovery),
        ("authorize", IdentityEndpoint.Authorize),
        ("oauth/token", IdentityEndpoint.Token),
        ("userinfo", IdentityEndpoint.UserInfo),
        (".well-known/jwks.json", IdentityEndpoint.Jwks),
        ("v2/logout", IdentityEndpoint.Logout),
        ("oidc/logout", IdentityEndpoint.Logout),
        ("oauth/revoke", IdentityEndpoint.Revoke),
        ("samlp/metadata", IdentityEndpoint.SamlMetadata),
        ("samlp", IdentityEndpoint.SamlSso),
    ];

    public override bool SupportsSaml => true;

    public override string Issuer(ProviderContext provider, bool v1 = false) => provider.PublicBase + "/";

    public override string Authority(ProviderContext provider) => provider.PublicBase + "/";

    public override string SamlIssuer(ProviderContext provider) => "urn:" + new Uri(provider.PublicBase).Host + ":" + provider.Entity.Slug;

    public override string Subject(ClaimsRequest request) => "auth0|" + request.User!.Id.Replace("-", string.Empty, StringComparison.Ordinal)[..24];

    public override Dictionary<string, object> IdToken(ClaimsRequest request)
    {
        var user = request.User!;
        var claims = new Dictionary<string, object>
        {
            ["iss"] = Issuer(request.Provider),
            ["aud"] = request.ClientId,
            ["sub"] = Subject(request),
            ["sid"] = request.SessionId,
            ["auth_time"] = request.AuthTime.ToUnixTimeSeconds(),
        };
        Set(claims, "nonce", request.Nonce);
        Set(claims, "nickname", user.Username.Split('@')[0]);
        Set(claims, "name", user.DisplayName);
        Set(claims, "given_name", user.GivenName);
        Set(claims, "family_name", user.FamilyName);
        claims["picture"] = "https://s.gravatar.com/avatar/0?s=480&d=mp";
        claims["updated_at"] = request.AuthTime.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture);
        if (!string.IsNullOrWhiteSpace(user.Email))
        {
            claims["email"] = user.Email;
            claims["email_verified"] = true;
        }

        Set(claims, "groups", request.Provider.GroupClaimValues(user));
        Set(claims, "roles", user.Roles.ToList());
        AddExtras(claims, user);
        return claims;
    }

    protected override string? DefaultAudience(ClaimsRequest request) => null;

    public override AccessTokenPlan AccessToken(ClaimsRequest request)
    {
        var p = request.Provider;
        var audience = Audience(request);
        var claims = new Dictionary<string, object>
        {
            ["iss"] = Issuer(p),
            ["azp"] = request.ClientId,
            ["scope"] = Scope(request),
        };
        if (request.User is { } user)
        {
            claims["sub"] = Subject(request);
            // With an audience, Auth0 adds its userinfo endpoint as a second audience.
            claims["aud"] = audience is null
                ? p.FrontChannel("userinfo")
                : new List<string> { audience, p.FrontChannel("userinfo") };
            var permissions = ApiScopes(request.Scopes);
            Set(claims, "permissions", permissions);
            Set(claims, "groups", p.GroupClaimValues(user));
            Set(claims, "roles", user.Roles.ToList());
            AddExtras(claims, user);
        }
        else
        {
            claims["sub"] = request.ClientId + "@clients";
            claims["gty"] = "client-credentials";
            Set(claims, "aud", audience);
            Set(claims, "permissions", request.Client?.AppRoles.ToList());
        }

        return new AccessTokenPlan(null, claims, Scope(request));
    }

    public override IdentityConfig Sample() => SimpleSample("example.com", _ => "rol_" + RandomToken(12), new IdentitySettings { GroupClaim = GroupClaimKinds.Names },
        new MockApp { ClientId = RandomToken(24), Name = "Web app" },
        new MockApp { ClientId = RandomToken(24), Name = "API", IdentifierUri = "https://api.example.com", Scopes = ["read:items", "write:items"] },
        new MockApp { ClientId = RandomToken(24), Name = "Machine to machine", AppRoles = ["read:items"] });
}

/// <summary>Okta custom authorization server: /oauth2/{server}/v1/... with groups and scp as an array.</summary>
public sealed class OktaTemplate : PathMapTemplate
{
    public override string Id => "okta";
    public override string Name => "Okta";
    public override string Description => "Okta custom authorization server (/oauth2/default/v1/...), 00u user ids, groups claim and scp as a list.";
    public override string DefaultTenant => "default";
    public override string? TenantLabel => "Authorization server ID";

    protected override string Prefix(ProviderContext provider) => "oauth2/" + provider.Tenant;

    protected override string PrefixPattern => "oauth2/(?<t>[^/]+)";

    protected override IReadOnlyList<(string Path, IdentityEndpoint Endpoint)> Paths { get; } =
    [
        (".well-known/openid-configuration", IdentityEndpoint.Discovery),
        (".well-known/oauth-authorization-server", IdentityEndpoint.Discovery),
        ("v1/authorize", IdentityEndpoint.Authorize),
        ("v1/token", IdentityEndpoint.Token),
        ("v1/userinfo", IdentityEndpoint.UserInfo),
        ("v1/keys", IdentityEndpoint.Jwks),
        ("v1/logout", IdentityEndpoint.Logout),
        ("v1/revoke", IdentityEndpoint.Revoke),
        ("v1/introspect", IdentityEndpoint.Introspect),
    ];

    public override string Subject(ClaimsRequest request) => "00u" + request.User!.Id.Replace("-", string.Empty, StringComparison.Ordinal)[..17];

    public override Dictionary<string, object> IdToken(ClaimsRequest request)
    {
        var user = request.User!;
        var claims = new Dictionary<string, object>
        {
            ["sub"] = Subject(request),
            ["ver"] = 1,
            ["iss"] = Issuer(request.Provider),
            ["aud"] = request.ClientId,
            ["jti"] = "ID." + RandomToken(32),
            ["amr"] = new List<string> { "pwd" },
            ["idp"] = "00o" + StableHash(request.Provider.Entity.Slug, 17),
            ["auth_time"] = request.AuthTime.ToUnixTimeSeconds(),
        };
        Set(claims, "nonce", request.Nonce);
        AddProfile(claims, user, request.Scopes);
        Set(claims, "groups", request.Provider.GroupClaimValues(user));
        AddExtras(claims, user);
        return claims;
    }

    protected override string DefaultAudience(ClaimsRequest request) => "api://" + request.Provider.Tenant;

    public override AccessTokenPlan AccessToken(ClaimsRequest request)
    {
        var claims = new Dictionary<string, object>
        {
            ["ver"] = 1,
            ["jti"] = "AT." + RandomToken(32),
            ["iss"] = Issuer(request.Provider),
            ["aud"] = Audience(request)!,
            ["cid"] = request.ClientId,
            ["scp"] = request.Scopes.ToList(),
        };
        if (request.User is { } user)
        {
            claims["uid"] = Subject(request);
            claims["sub"] = user.Email ?? user.Username;
            claims["auth_time"] = request.AuthTime.ToUnixTimeSeconds();
            Set(claims, "groups", request.Provider.GroupClaimValues(user));
            AddExtras(claims, user);
        }
        else
        {
            claims["sub"] = request.ClientId;
        }

        return new AccessTokenPlan(Audience(request), claims, Scope(request));
    }

    public override IdentityConfig Sample() => SimpleSample("example.com", _ => "00g" + RandomToken(13), new IdentitySettings { Tenant = "default", GroupClaim = GroupClaimKinds.Names },
        new MockApp { ClientId = "0oa" + RandomToken(13), Name = "Web app" },
        new MockApp { ClientId = "0oa" + RandomToken(13), Name = "Service app", AppRoles = ["items.read"] });
}

/// <summary>Keycloak realm: /realms/{realm}/protocol/openid-connect/..., realm_access and resource_access roles, SAML.</summary>
public sealed class KeycloakTemplate : PathMapTemplate
{
    public override string Id => "keycloak";
    public override string Name => "Keycloak";
    public override string Description => "Keycloak realm paths, realm_access / resource_access roles, group paths like /admins, and SAML.";
    public override string DefaultTenant => "dev";
    public override string? TenantLabel => "Realm";
    public override bool SupportsSaml => true;

    protected override string Prefix(ProviderContext provider) => "realms/" + provider.Tenant;

    protected override string PrefixPattern => "realms/(?<t>[^/]+)";

    protected override IReadOnlyList<(string Path, IdentityEndpoint Endpoint)> Paths { get; } =
    [
        (".well-known/openid-configuration", IdentityEndpoint.Discovery),
        ("protocol/openid-connect/auth", IdentityEndpoint.Authorize),
        ("protocol/openid-connect/token", IdentityEndpoint.Token),
        ("protocol/openid-connect/userinfo", IdentityEndpoint.UserInfo),
        ("protocol/openid-connect/certs", IdentityEndpoint.Jwks),
        ("protocol/openid-connect/logout", IdentityEndpoint.Logout),
        ("protocol/openid-connect/revoke", IdentityEndpoint.Revoke),
        ("protocol/openid-connect/token/introspect", IdentityEndpoint.Introspect),
        ("protocol/saml/descriptor", IdentityEndpoint.SamlMetadata),
        ("protocol/saml", IdentityEndpoint.SamlSso),
    ];

    public override string SamlIssuer(ProviderContext provider) => Issuer(provider);

    private static List<string> GroupPaths(ProviderContext p, MockUser user) =>
        p.GroupClaimValues(user, g => "/" + g.Name.TrimStart('/')) ?? [];

    private static void AddRoles(Dictionary<string, object> claims, ClaimsRequest request, MockUser user)
    {
        claims["realm_access"] = new Dictionary<string, object>
        {
            ["roles"] = user.Roles.Concat(["offline_access", "uma_authorization", "default-roles-" + request.Provider.Tenant]).ToList(),
        };
        claims["resource_access"] = new Dictionary<string, object>
        {
            [request.ClientId] = new Dictionary<string, object> { ["roles"] = user.Roles.ToList() },
            ["account"] = new Dictionary<string, object> { ["roles"] = new List<string> { "manage-account", "view-profile" } },
        };
    }

    public override Dictionary<string, object> IdToken(ClaimsRequest request)
    {
        var user = request.User!;
        var claims = new Dictionary<string, object>
        {
            ["jti"] = Guid.NewGuid().ToString(),
            ["iss"] = Issuer(request.Provider),
            ["aud"] = request.ClientId,
            ["sub"] = user.Id,
            ["typ"] = "ID",
            ["azp"] = request.ClientId,
            ["sid"] = request.SessionId,
            ["auth_time"] = request.AuthTime.ToUnixTimeSeconds(),
            ["acr"] = "1",
        };
        Set(claims, "nonce", request.Nonce);
        AddProfile(claims, user, request.Scopes);
        Set(claims, "groups", GroupPaths(request.Provider, user));
        AddExtras(claims, user);
        return claims;
    }

    protected override string DefaultAudience(ClaimsRequest request) => "account";

    public override AccessTokenPlan AccessToken(ClaimsRequest request)
    {
        var claims = new Dictionary<string, object>
        {
            ["jti"] = Guid.NewGuid().ToString(),
            ["iss"] = Issuer(request.Provider),
            ["aud"] = Audience(request)!,
            ["typ"] = "Bearer",
            ["azp"] = request.ClientId,
            ["acr"] = "1",
            ["scope"] = Scope(request),
        };
        if (request.User is { } user)
        {
            claims["sub"] = user.Id;
            claims["sid"] = request.SessionId;
            AddRoles(claims, request, user);
            AddProfile(claims, user, request.Scopes);
            Set(claims, "groups", GroupPaths(request.Provider, user));
            AddExtras(claims, user);
        }
        else
        {
            claims["sub"] = StableGuid("service-account|" + request.ClientId);
            claims["preferred_username"] = "service-account-" + request.ClientId;
            claims["clientId"] = request.ClientId;
            claims["realm_access"] = new Dictionary<string, object> { ["roles"] = request.Client?.AppRoles.ToList() ?? [] };
        }

        return new AccessTokenPlan(Audience(request), claims, Scope(request));
    }

    public override Dictionary<string, object> UserInfo(ClaimsRequest request)
    {
        var claims = base.UserInfo(request);
        Set(claims, "groups", GroupPaths(request.Provider, request.User!));
        return claims;
    }

    public override IdentityConfig Sample() => SimpleSample("example.com", _ => Guid.NewGuid().ToString(), new IdentitySettings { Tenant = "dev", GroupClaim = GroupClaimKinds.Names },
        new MockApp { ClientId = "web-app", Name = "Web app" },
        new MockApp { ClientId = "api", Name = "API" },
        new MockApp { ClientId = "worker", Name = "Service account", AppRoles = ["data-reader"] },
        new MockApp { ClientId = "saml-app", Name = "SAML app", SamlEntityId = "urn:example:saml-app" });
}

/// <summary>Google: accounts.google.com paths, numeric subjects, hd for Workspace domains. Google sends no groups or roles.</summary>
public sealed class GoogleTemplate : PathMapTemplate
{
    public override string Id => "google";
    public override string Name => "Google";
    public override string Description => "Google sign-in (accounts.google.com paths), numeric subjects, hd for a Workspace domain. No groups, like Google.";

    protected override IReadOnlyList<(string Path, IdentityEndpoint Endpoint)> Paths { get; } =
    [
        (".well-known/openid-configuration", IdentityEndpoint.Discovery),
        ("o/oauth2/v2/auth", IdentityEndpoint.Authorize),
        ("token", IdentityEndpoint.Token),
        ("v1/userinfo", IdentityEndpoint.UserInfo),
        ("oauth2/v3/certs", IdentityEndpoint.Jwks),
        ("logout", IdentityEndpoint.Logout),
        ("revoke", IdentityEndpoint.Revoke),
    ];

    public override string Subject(ClaimsRequest request)
    {
        var digits = new string(StableGuid(request.User!.Id).Where(char.IsDigit).ToArray()) + "000000000000000000000";
        return "1" + digits[..20];
    }

    public override Dictionary<string, object> IdToken(ClaimsRequest request)
    {
        var user = request.User!;
        var claims = new Dictionary<string, object>
        {
            ["iss"] = Issuer(request.Provider),
            ["azp"] = request.ClientId,
            ["aud"] = request.ClientId,
            ["sub"] = Subject(request),
            ["at_hash"] = RandomToken(16),
        };
        Set(claims, "hd", request.Provider.Settings.Domain);
        Set(claims, "nonce", request.Nonce);
        if (!string.IsNullOrWhiteSpace(user.Email))
        {
            claims["email"] = user.Email;
            claims["email_verified"] = true;
        }

        Set(claims, "name", user.DisplayName);
        Set(claims, "given_name", user.GivenName);
        Set(claims, "family_name", user.FamilyName);
        claims["picture"] = "https://lh3.googleusercontent.com/a/default-user=s96-c";
        AddExtras(claims, user);
        return claims;
    }

    public override AccessTokenPlan AccessToken(ClaimsRequest request)
    {
        var claims = new Dictionary<string, object>
        {
            ["iss"] = Issuer(request.Provider),
            ["azp"] = request.ClientId,
            ["aud"] = request.ClientId,
            ["scope"] = Scope(request),
        };
        if (request.User is { } user)
        {
            claims["sub"] = Subject(request);
            Set(claims, "email", user.Email);
        }
        else
        {
            claims["sub"] = request.ClientId;
        }

        return new AccessTokenPlan(request.ClientId, claims, Scope(request));
    }

    public override Dictionary<string, object> UserInfo(ClaimsRequest request)
    {
        var claims = base.UserInfo(request);
        claims["picture"] = "https://lh3.googleusercontent.com/a/default-user=s96-c";
        Set(claims, "hd", request.Provider.Settings.Domain);
        return claims;
    }

    public override IdentityConfig Sample() => SimpleSample("example.com", n => n, new IdentitySettings { Domain = "example.com", GroupClaim = GroupClaimKinds.None },
        new MockApp { ClientId = "1234567890-" + RandomToken(20).ToLowerInvariant().Replace("_", "a", StringComparison.Ordinal).Replace("-", "b", StringComparison.Ordinal) + ".apps.googleusercontent.com", Name = "Web app" });
}

/// <summary>Amazon Cognito user pool: issuer ends in the pool id, cognito:groups, token_use, hosted UI paths.</summary>
public sealed class CognitoTemplate : PathMapTemplate
{
    public override string Id => "cognito";
    public override string Name => "Amazon Cognito";
    public override string Description => "Cognito user pool: hosted UI paths (/oauth2/authorize), cognito:groups and cognito:username, token_use, client_id in access tokens.";
    public override string DefaultTenant => "eu-west-2_DevEcho01";
    public override string? TenantLabel => "User pool ID";

    // Hosted UI endpoints sit at the root; the issuer, discovery and keys under the pool id.
    protected override IReadOnlyList<(string Path, IdentityEndpoint Endpoint)> Paths { get; } =
    [
        ("{t}/.well-known/openid-configuration", IdentityEndpoint.Discovery),
        ("oauth2/authorize", IdentityEndpoint.Authorize),
        ("oauth2/token", IdentityEndpoint.Token),
        ("oauth2/userInfo", IdentityEndpoint.UserInfo),
        ("{t}/.well-known/jwks.json", IdentityEndpoint.Jwks),
        ("logout", IdentityEndpoint.Logout),
        ("oauth2/revoke", IdentityEndpoint.Revoke),
    ];

    public override string Issuer(ProviderContext provider, bool v1 = false) => provider.PublicBase + "/" + provider.Tenant;

    public override bool AcceptsTenant(ProviderContext provider, string? segment) => true;

    private static List<string>? Groups(ProviderContext p, MockUser user) => p.GroupClaimValues(user, g => g.Name);

    public override Dictionary<string, object> IdToken(ClaimsRequest request)
    {
        var user = request.User!;
        var claims = new Dictionary<string, object>
        {
            ["sub"] = user.Id,
            ["iss"] = Issuer(request.Provider),
            ["cognito:username"] = user.Username,
            ["origin_jti"] = Guid.NewGuid().ToString(),
            ["aud"] = request.ClientId,
            ["event_id"] = Guid.NewGuid().ToString(),
            ["token_use"] = "id",
            ["auth_time"] = request.AuthTime.ToUnixTimeSeconds(),
            ["jti"] = Guid.NewGuid().ToString(),
        };
        Set(claims, "nonce", request.Nonce);
        Set(claims, "cognito:groups", Groups(request.Provider, user));
        Set(claims, "name", user.DisplayName);
        Set(claims, "given_name", user.GivenName);
        Set(claims, "family_name", user.FamilyName);
        if (!string.IsNullOrWhiteSpace(user.Email))
        {
            claims["email"] = user.Email;
            claims["email_verified"] = true;
        }

        AddExtras(claims, user);
        return claims;
    }

    public override AccessTokenPlan AccessToken(ClaimsRequest request)
    {
        var claims = new Dictionary<string, object>
        {
            ["iss"] = Issuer(request.Provider),
            ["client_id"] = request.ClientId,
            ["origin_jti"] = Guid.NewGuid().ToString(),
            ["event_id"] = Guid.NewGuid().ToString(),
            ["token_use"] = "access",
            ["scope"] = Scope(request),
            ["jti"] = Guid.NewGuid().ToString(),
        };
        if (request.User is { } user)
        {
            claims["sub"] = user.Id;
            claims["username"] = user.Username;
            claims["auth_time"] = request.AuthTime.ToUnixTimeSeconds();
            Set(claims, "cognito:groups", Groups(request.Provider, user));
            AddExtras(claims, user);
        }
        else
        {
            claims["sub"] = request.ClientId;
        }

        // Cognito access tokens have no aud.
        return new AccessTokenPlan(null, claims, Scope(request));
    }

    public override IdentityConfig Sample() => SimpleSample("example.com", n => n, new IdentitySettings { Tenant = "eu-west-2_DevEcho01", GroupClaim = GroupClaimKinds.Names },
        new MockApp { ClientId = RandomToken(19).ToLowerInvariant().Replace("_", "a", StringComparison.Ordinal).Replace("-", "b", StringComparison.Ordinal), Name = "Web app" });
}

/// <summary>A SAML 2.0 identity provider for apps that sign in with SAML only.</summary>
public sealed class GenericSamlTemplate : PathMapTemplate
{
    public override string Id => "generic-saml";
    public override string Name => "Generic SAML 2.0";
    public override string Description => "SAML 2.0 identity provider: metadata, HTTP-Redirect and HTTP-POST bindings, signed assertions, simple attribute names.";
    public override bool SupportsOidc => false;
    public override bool SupportsSaml => true;
    public override string DefaultSlug => "saml";

    protected override IReadOnlyList<(string Path, IdentityEndpoint Endpoint)> Paths { get; } =
    [
        ("saml/metadata", IdentityEndpoint.SamlMetadata),
        ("saml/sso", IdentityEndpoint.SamlSso),
        ("saml/slo", IdentityEndpoint.SamlSso),
    ];

    public override string SamlIssuer(ProviderContext provider) => provider.FrontChannel("saml/metadata");

    public override IReadOnlyList<ConnectionValue> Connection(ProviderContext provider) =>
    [
        new("Metadata URL", provider.FrontChannel("saml/metadata"), "Most service providers only need this."),
        new("Entity ID (issuer)", SamlIssuer(provider)),
        new("Single sign-on URL", provider.FrontChannel("saml/sso"), "HTTP-Redirect or HTTP-POST."),
        new("Single logout URL", provider.FrontChannel("saml/slo")),
    ];

    public override IReadOnlyList<ConnectionSnippet> Snippets(ProviderContext provider) => [];

    public override Dictionary<string, object> IdToken(ClaimsRequest request) =>
        throw new IdentityProtocolException("unsupported_response_type", "This provider only speaks SAML.");

    public override AccessTokenPlan AccessToken(ClaimsRequest request) =>
        throw new IdentityProtocolException("unsupported_grant_type", "This provider only speaks SAML.");

    public override JsonObject Discovery(ProviderContext provider, EndpointMatch match) =>
        throw new IdentityProtocolException("not_found", "This provider only speaks SAML.", 404);

    public override IdentityConfig Sample() => SimpleSample("example.com", n => n, new IdentitySettings { GroupClaim = GroupClaimKinds.Names },
        new MockApp { ClientId = "saml-app", Name = "SAML app", SamlEntityId = "urn:example:saml-app" });
}
