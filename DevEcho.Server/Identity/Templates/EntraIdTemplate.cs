using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DevEcho.Server.Identity.Templates;

/// <summary>
/// Microsoft Entra ID (Azure AD): login.microsoftonline.com paths below our base address, v1.0 and v2.0 endpoints,
/// tokens shaped like Entra's (oid, tid, pairwise sub, scp, roles, groups as object ids, AADSTS errors), and SAML.
/// </summary>
public sealed class EntraIdTemplate : IdentityTemplate
{
    public const string TemplateId = "entra-id";

    /// <summary>Microsoft Graph's application id; access tokens for Graph carry it as aud.</summary>
    public const string GraphAppId = "00000003-0000-0000-c000-000000000000";

    private static readonly string[] TenantAliases = ["common", "organizations", "consumers"];

    public override string Id => TemplateId;
    public override string Name => "Microsoft Entra ID";
    public override string Description => "Azure AD / Entra ID: v1 and v2 endpoints, MSAL and Microsoft.Identity.Web, object ids for groups, app roles, SAML.";
    public override bool Featured => true;
    public override bool SupportsSaml => true;
    public override string DefaultSlug => "entra";
    public override string DefaultTenant => "00000000-0000-0000-0000-000000000000";
    public override string? TenantLabel => "Directory (tenant) ID";

    protected override IReadOnlyList<(Regex Pattern, IdentityEndpoint Endpoint, bool V1)> Routes { get; } =
    [
        (R("common/discovery/instance"), IdentityEndpoint.InstanceDiscovery, false),
        (R("oidc/userinfo"), IdentityEndpoint.UserInfo, false),
        (R("(?<t>[^/]+)/v2\\.0/\\.well-known/openid-configuration"), IdentityEndpoint.Discovery, false),
        (R("(?<t>[^/]+)/\\.well-known/openid-configuration"), IdentityEndpoint.Discovery, true),
        (R("(?<t>[^/]+)/oauth2/v2\\.0/authorize"), IdentityEndpoint.Authorize, false),
        (R("(?<t>[^/]+)/oauth2/authorize"), IdentityEndpoint.Authorize, true),
        (R("(?<t>[^/]+)/oauth2/v2\\.0/token"), IdentityEndpoint.Token, false),
        (R("(?<t>[^/]+)/oauth2/token"), IdentityEndpoint.Token, true),
        (R("(?<t>[^/]+)/discovery/v2\\.0/keys"), IdentityEndpoint.Jwks, false),
        (R("(?<t>[^/]+)/discovery/keys"), IdentityEndpoint.Jwks, true),
        (R("discovery/keys"), IdentityEndpoint.Jwks, true),
        (R("(?<t>[^/]+)/oauth2/v2\\.0/logout"), IdentityEndpoint.Logout, false),
        (R("(?<t>[^/]+)/oauth2/logout"), IdentityEndpoint.Logout, true),
        (R("(?<t>[^/]+)/federationmetadata/2007-06/federationmetadata\\.xml"), IdentityEndpoint.SamlMetadata, true),
        (R("federationmetadata/2007-06/federationmetadata\\.xml"), IdentityEndpoint.SamlMetadata, true),
        (R("(?<t>[^/]+)/saml2"), IdentityEndpoint.SamlSso, true),
    ];

    public override bool AcceptsTenant(ProviderContext provider, string? segment) =>
        segment is null
        || TenantAliases.Contains(segment, StringComparer.OrdinalIgnoreCase)
        || string.Equals(segment, provider.Tenant, StringComparison.OrdinalIgnoreCase)
        || (!string.IsNullOrWhiteSpace(provider.Settings.Domain) && string.Equals(segment, provider.Settings.Domain.Trim(), StringComparison.OrdinalIgnoreCase));

    public override string PathOf(IdentityEndpoint endpoint, ProviderContext provider, bool v1 = false)
    {
        var t = provider.Tenant;
        return endpoint switch
        {
            IdentityEndpoint.Discovery => v1 ? $"{t}/.well-known/openid-configuration" : $"{t}/v2.0/.well-known/openid-configuration",
            IdentityEndpoint.Authorize => v1 ? $"{t}/oauth2/authorize" : $"{t}/oauth2/v2.0/authorize",
            IdentityEndpoint.Token => v1 ? $"{t}/oauth2/token" : $"{t}/oauth2/v2.0/token",
            IdentityEndpoint.Jwks => v1 ? $"{t}/discovery/keys" : $"{t}/discovery/v2.0/keys",
            IdentityEndpoint.Logout => v1 ? $"{t}/oauth2/logout" : $"{t}/oauth2/v2.0/logout",
            IdentityEndpoint.UserInfo => "oidc/userinfo",
            IdentityEndpoint.SamlMetadata => $"{t}/federationmetadata/2007-06/federationmetadata.xml",
            IdentityEndpoint.SamlSso => $"{t}/saml2",
            IdentityEndpoint.InstanceDiscovery => "common/discovery/instance",
            _ => throw new ArgumentOutOfRangeException(nameof(endpoint), endpoint, "Entra ID has no such endpoint."),
        };
    }

    public override string Issuer(ProviderContext provider, bool v1 = false) => IssuerFor(provider, provider.Tenant, v1);

    private static string IssuerFor(ProviderContext provider, string tenantId, bool v1) => provider.Settings.RealIssuer
        ? v1 ? $"https://sts.windows.net/{tenantId}/" : $"https://login.microsoftonline.com/{tenantId}/v2.0"
        : v1 ? $"{provider.PublicBase}/{tenantId}/" : $"{provider.PublicBase}/{tenantId}/v2.0";

    public override string Authority(ProviderContext provider) => $"{provider.PublicBase}/{provider.Tenant}/v2.0";

    public override JsonObject Discovery(ProviderContext provider, EndpointMatch match)
    {
        // "common" and "organizations" publish a template issuer, as Entra does; apps swap in the token's tid.
        var multiTenant = match.Tenant is not null && TenantAliases.Contains(match.Tenant, StringComparer.OrdinalIgnoreCase);
        var tenantInPaths = match.Tenant ?? provider.Tenant;
        var v1 = match.V1;
        string Front(string p) => provider.FrontChannel(p);
        string Back(string p) => provider.BackChannel(p);
        var oauth = v1 ? "oauth2" : "oauth2/v2.0";

        var doc = new JsonObject
        {
            ["token_endpoint"] = Back($"{tenantInPaths}/{oauth}/token"),
            ["token_endpoint_auth_methods_supported"] = new JsonArray("client_secret_post", "private_key_jwt", "client_secret_basic"),
            ["jwks_uri"] = Back(v1 ? $"{tenantInPaths}/discovery/keys" : $"{tenantInPaths}/discovery/v2.0/keys"),
            ["response_modes_supported"] = new JsonArray("query", "fragment", "form_post"),
            ["subject_types_supported"] = new JsonArray("pairwise"),
            ["id_token_signing_alg_values_supported"] = new JsonArray("RS256"),
            ["response_types_supported"] = new JsonArray("code", "id_token", "code id_token", "id_token token"),
            ["scopes_supported"] = new JsonArray("openid", "profile", "email", "offline_access"),
            ["issuer"] = multiTenant ? IssuerFor(provider, "{tenantid}", v1) : IssuerFor(provider, provider.Tenant, v1),
            ["request_uri_parameter_supported"] = false,
            ["userinfo_endpoint"] = Back("oidc/userinfo"),
            ["authorization_endpoint"] = Front($"{tenantInPaths}/{oauth}/authorize"),
            ["http_logout_supported"] = true,
            ["frontchannel_logout_supported"] = true,
            ["end_session_endpoint"] = Front($"{tenantInPaths}/{oauth}/logout"),
            ["claims_supported"] = new JsonArray("sub", "iss", "cloud_instance_name", "cloud_instance_host_name", "cloud_graph_host_name", "msgraph_host",
                "aud", "exp", "iat", "auth_time", "acr", "nonce", "preferred_username", "name", "tid", "ver", "at_hash", "c_hash", "email"),
            ["tenant_region_scope"] = "EU",
            ["cloud_instance_name"] = "microsoftonline.com",
            ["cloud_graph_host_name"] = "graph.windows.net",
            ["msgraph_host"] = "graph.microsoft.com",
            ["rbac_url"] = "https://pas.windows.net",
        };
        if (v1)
        {
            doc["microsoft_multi_refresh_token"] = true;
            doc["check_session_iframe"] = Front($"{tenantInPaths}/oauth2/checksession");
        }

        return doc;
    }

    /// <summary>MSAL's instance discovery: tells MSAL our host is a valid Entra cloud.</summary>
    public static JsonObject InstanceDiscovery(ProviderContext provider, HttpRequest request)
    {
        var host = new Uri(provider.PublicBase).Authority;
        return new JsonObject
        {
            ["tenant_discovery_endpoint"] = provider.FrontChannel($"{provider.Tenant}/v2.0/.well-known/openid-configuration"),
            ["api-version"] = "1.1",
            ["metadata"] = new JsonArray(new JsonObject
            {
                ["preferred_network"] = host,
                ["preferred_cache"] = host,
                ["aliases"] = new JsonArray(host),
            }),
        };
    }

    private static string PairwiseSubject(ProviderContext provider, string objectId, string appId) =>
        StableHash($"{provider.Tenant}|{objectId}|{appId.ToLowerInvariant()}", 43);

    private static string ServicePrincipalId(ProviderContext provider, string appId) => StableGuid($"sp|{provider.Tenant}|{appId.ToLowerInvariant()}");

    private static string Rh() => "0." + RandomToken(30);

    public override string Subject(ClaimsRequest request) => PairwiseSubject(request.Provider, request.User!.Id, request.ClientId);

    public override Dictionary<string, object> IdToken(ClaimsRequest request)
    {
        var p = request.Provider;
        var user = request.User!;
        var claims = new Dictionary<string, object>
        {
            ["aud"] = request.ClientId,
            ["iss"] = Issuer(p, request.V1),
        };
        if (request.V1)
        {
            claims["amr"] = new List<string> { "pwd" };
            Set(claims, "family_name", user.FamilyName);
            Set(claims, "given_name", user.GivenName);
            claims["ipaddr"] = "127.0.0.1";
            claims["name"] = user.DisplayName;
            Set(claims, "nonce", request.Nonce);
            claims["oid"] = user.Id;
            claims["rh"] = Rh();
            Set(claims, "roles", user.Roles.ToList());
            Set(claims, "groups", p.GroupClaimValues(user));
            claims["sub"] = Subject(request);
            claims["tid"] = p.Tenant;
            claims["unique_name"] = user.Username;
            claims["upn"] = user.Username;
            claims["uti"] = RandomToken(16);
            claims["ver"] = "1.0";
        }
        else
        {
            claims["aio"] = RandomToken(40);
            if (request.Scopes.Contains("email"))
            {
                Set(claims, "email", user.Email);
            }

            Set(claims, "groups", p.GroupClaimValues(user));
            claims["login_hint"] = RandomToken(32);
            claims["name"] = user.DisplayName;
            Set(claims, "nonce", request.Nonce);
            claims["oid"] = user.Id;
            claims["preferred_username"] = user.Username;
            claims["rh"] = Rh();
            Set(claims, "roles", user.Roles.ToList());
            claims["sid"] = request.SessionId;
            claims["sub"] = Subject(request);
            claims["tid"] = p.Tenant;
            claims["uti"] = RandomToken(16);
            claims["ver"] = "2.0";
        }

        AddExtras(claims, user);
        return claims;
    }

    /// <summary>Which API the token is for, and the scope names asked of it.</summary>
    private sealed record Target(string Audience, string ResourceId, MockApp? App, int Version, List<string> ScopeNames, bool IsGraph);

    private static Target ResolveTarget(ClaimsRequest request)
    {
        var p = request.Provider;
        string? resource;
        var names = new List<string>();
        if (request.V1 && !string.IsNullOrWhiteSpace(request.Resource))
        {
            resource = request.Resource.Trim();
        }
        else
        {
            var scopes = ApiScopes(request.Scopes);
            var resources = new List<string>();
            foreach (var scope in scopes)
            {
                var slash = scope.LastIndexOf('/');
                if (slash > 0)
                {
                    resources.Add(scope[..slash]);
                    names.Add(scope[(slash + 1)..]);
                }
                else
                {
                    resources.Add("https://graph.microsoft.com");
                    names.Add(scope);
                }
            }

            var distinct = resources.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (distinct.Count > 1)
            {
                throw new IdentityProtocolException("invalid_scope",
                    $"AADSTS28000: Provided value for the input parameter scope is not valid because it contains more than one resource. Scope {string.Join(" ", request.Scopes)} is not valid.",
                    entraCode: 28000);
            }

            resource = distinct.FirstOrDefault();
            if (resource is null)
            {
                // Only OIDC scopes: Entra issues a Microsoft Graph token.
                resource = "https://graph.microsoft.com";
                names.Add("User.Read");
            }

            names.AddRange(request.Scopes.Where(s => s is "openid" or "profile" or "email"));
        }

        if (resource.Equals("https://graph.microsoft.com", StringComparison.OrdinalIgnoreCase)
            || resource.Equals(GraphAppId, StringComparison.OrdinalIgnoreCase)
            || resource.Equals("00000003-0000-0000-c000-000000000000", StringComparison.OrdinalIgnoreCase))
        {
            return new Target(GraphAppId, resource, null, 1, names, true);
        }

        // Only Graph tokens list the OIDC scopes in scp.
        names.RemoveAll(n => n is "openid" or "profile" or "email");
        var app = p.Config.Apps.FirstOrDefault(a =>
            string.Equals(a.IdentifierUri?.TrimEnd('/'), resource.TrimEnd('/'), StringComparison.OrdinalIgnoreCase)
            || string.Equals(a.ClientId, resource, StringComparison.OrdinalIgnoreCase)
            || string.Equals("api://" + a.ClientId, resource.TrimEnd('/'), StringComparison.OrdinalIgnoreCase));
        if (app is null)
        {
            if (!p.Settings.AcceptUnknownApps)
            {
                throw new IdentityProtocolException("invalid_resource",
                    $"AADSTS500011: The resource principal named {resource} was not found in the tenant named {p.Tenant}. This can happen if the application has not been installed by the administrator of the tenant.",
                    entraCode: 500011);
            }

            return new Target(resource, resource, null, 2, names, false);
        }

        var version = app.AccessTokenVersion == 1 ? 1 : 2;
        var audience = version == 2 ? app.ClientId : resource;
        return new Target(audience, resource, app, version, names, false);
    }

    public override AccessTokenPlan AccessToken(ClaimsRequest request)
    {
        var p = request.Provider;
        var target = ResolveTarget(request);
        var appOnly = request.User is null;
        var v1 = target.Version == 1;
        var claims = new Dictionary<string, object>
        {
            ["aud"] = target.Audience,
            ["iss"] = Issuer(p, v1),
        };

        string scope;
        if (appOnly)
        {
            // Client credentials: the scope must be {resource}/.default; roles are the client's application permissions.
            if (target.ScopeNames.Count == 0 || target.ScopeNames.Any(n => n != ".default"))
            {
                throw new IdentityProtocolException("invalid_scope",
                    $"AADSTS1002012: The provided value for scope {string.Join(" ", request.Scopes)} is not valid. Client credential flows must have a scope value with /.default suffixed to the resource identifier (application ID URI).",
                    entraCode: 1002012);
            }

            var spId = ServicePrincipalId(p, request.ClientId);
            claims["aio"] = RandomToken(40);
            if (v1)
            {
                claims["appid"] = request.ClientId;
                claims["appidacr"] = request.ClientAuthenticated ? "1" : "0";
                claims["idp"] = Issuer(p, true);
            }
            else
            {
                claims["azp"] = request.ClientId;
                claims["azpacr"] = request.ClientAuthenticated ? "1" : "0";
            }

            claims["idtyp"] = "app";
            claims["oid"] = spId;
            claims["rh"] = Rh();
            Set(claims, "roles", request.Client?.AppRoles.ToList());
            claims["sub"] = spId;
            claims["tid"] = p.Tenant;
            claims["uti"] = RandomToken(16);
            claims["ver"] = v1 ? "1.0" : "2.0";
            scope = $"{target.ResourceId}/.default";
            return new AccessTokenPlan(target.Audience, claims, scope);
        }

        var user = request.User!;
        var scopeNames = target.ScopeNames.Where(n => n != ".default").ToList();
        if (target.ScopeNames.Contains(".default"))
        {
            scopeNames.InsertRange(0, target.App is { Scopes.Count: > 0 } a ? a.Scopes : ["user_impersonation"]);
        }

        if (target.App is { Scopes.Count: > 0 } api)
        {
            var unknown = scopeNames.Where(n => n is not ("openid" or "profile" or "email") && !api.Scopes.Contains(n, StringComparer.Ordinal)).ToList();
            if (unknown.Count > 0)
            {
                throw new IdentityProtocolException("invalid_scope",
                    $"AADSTS65005: The application '{api.Name}' asked for scope '{unknown[0]}' that doesn't exist on the resource '{api.ClientId}'. Add it under the app's exposed scopes in DevEcho.",
                    entraCode: 65005);
            }
        }

        if (scopeNames.Count == 0 && request.V1)
        {
            scopeNames.Add("user_impersonation");
        }

        var scp = string.Join(" ", scopeNames.Distinct(StringComparer.Ordinal));
        var subject = PairwiseSubject(p, user.Id, target.App?.ClientId ?? target.Audience);
        if (v1)
        {
            claims["acr"] = "1";
            claims["aio"] = RandomToken(40);
            claims["amr"] = new List<string> { "pwd" };
            claims["appid"] = request.ClientId;
            claims["appidacr"] = request.ClientAuthenticated ? "1" : "0";
            Set(claims, "family_name", user.FamilyName);
            Set(claims, "given_name", user.GivenName);
            Set(claims, "groups", p.GroupClaimValues(user));
            claims["ipaddr"] = "127.0.0.1";
            claims["name"] = user.DisplayName;
            claims["oid"] = user.Id;
            claims["rh"] = Rh();
            if (!target.IsGraph)
            {
                Set(claims, "roles", user.Roles.ToList());
            }

            claims["scp"] = scp;
            claims["sid"] = request.SessionId;
            claims["sub"] = subject;
            claims["tid"] = p.Tenant;
            claims["unique_name"] = user.Username;
            claims["upn"] = user.Username;
            claims["uti"] = RandomToken(16);
            claims["ver"] = "1.0";
        }
        else
        {
            claims["aio"] = RandomToken(40);
            claims["azp"] = request.ClientId;
            claims["azpacr"] = request.ClientAuthenticated ? "1" : "0";
            Set(claims, "groups", p.GroupClaimValues(user));
            claims["name"] = user.DisplayName;
            claims["oid"] = user.Id;
            claims["preferred_username"] = user.Username;
            claims["rh"] = Rh();
            Set(claims, "roles", user.Roles.ToList());
            claims["scp"] = scp;
            claims["sid"] = request.SessionId;
            claims["sub"] = subject;
            claims["tid"] = p.Tenant;
            claims["uti"] = RandomToken(16);
            claims["ver"] = "2.0";
        }

        AddExtras(claims, user);
        var granted = target.IsGraph
            ? string.Join(" ", scopeNames.Select(n => n is "openid" or "profile" or "email" ? n : "https://graph.microsoft.com/" + n))
            : string.Join(" ", scopeNames.Select(n => n is "openid" or "profile" or "email" ? n : $"{target.ResourceId}/{n}"));
        return new AccessTokenPlan(target.Audience, claims, granted);
    }

    public override Dictionary<string, object> UserInfo(ClaimsRequest request)
    {
        var user = request.User!;
        var claims = new Dictionary<string, object> { ["sub"] = Subject(request) };
        Set(claims, "name", user.DisplayName);
        Set(claims, "family_name", user.FamilyName);
        Set(claims, "given_name", user.GivenName);
        Set(claims, "email", user.Email);
        return claims;
    }

    public override string SamlIssuer(ProviderContext provider) => Issuer(provider, v1: true);

    public override string SamlNameId(ClaimsRequest request) => request.Provider.Settings.SamlNameIdFormat switch
    {
        SamlNameIdFormats.Persistent => StableHash($"{request.Provider.Tenant}|{request.User!.Id}|{request.ClientId}", 43),
        SamlNameIdFormats.Transient => base.SamlNameId(request),
        _ => request.User!.Username,
    };

    public override IReadOnlyList<SamlAttribute> SamlAttributes(ClaimsRequest request)
    {
        var user = request.User!;
        var p = request.Provider;
        const string ms = "http://schemas.microsoft.com/identity/claims/";
        const string ws = "http://schemas.xmlsoap.org/ws/2005/05/identity/claims/";
        var list = new List<SamlAttribute>
        {
            new(ms + "tenantid", [p.Tenant]),
            new(ms + "objectidentifier", [user.Id]),
            new(ms + "displayname", [user.DisplayName]),
            new(ms + "identityprovider", [Issuer(p, true)]),
            new("http://schemas.microsoft.com/claims/authnmethodsreferences", ["http://schemas.microsoft.com/ws/2008/06/identity/authenticationmethod/password"]),
        };
        if (p.GroupClaimValues(user) is { } groups)
        {
            list.Add(new SamlAttribute("http://schemas.microsoft.com/ws/2008/06/identity/claims/groups", groups));
        }

        if (user.Roles.Count > 0)
        {
            list.Add(new SamlAttribute("http://schemas.microsoft.com/ws/2008/06/identity/claims/role", user.Roles));
        }

        Add(list, ws + "givenname", user.GivenName);
        Add(list, ws + "surname", user.FamilyName);
        Add(list, ws + "emailaddress", user.Email);
        list.Add(new SamlAttribute(ws + "name", [user.Username]));
        foreach (var extra in user.Claims.Where(c => !string.IsNullOrWhiteSpace(c.Name)))
        {
            list.Add(new SamlAttribute(extra.Name.Trim(), [extra.Value]));
        }

        return list;
    }

    public override IdentityConfig Sample()
    {
        const string domain = "contoso.onmicrosoft.com";
        MockGroup admins = new() { Id = Guid.NewGuid().ToString(), Name = "App Admins" };
        MockGroup developers = new() { Id = Guid.NewGuid().ToString(), Name = "Developers" };
        MockGroup readers = new() { Id = Guid.NewGuid().ToString(), Name = "Readers" };
        var webAppId = Guid.NewGuid().ToString();
        var apiId = Guid.NewGuid().ToString();
        var workerId = Guid.NewGuid().ToString();
        return new IdentityConfig
        {
            Settings = new IdentitySettings { Tenant = Guid.NewGuid().ToString(), Domain = domain, GroupClaim = GroupClaimKinds.Ids },
            Groups = [admins, developers, readers],
            Users = SampleUsers(domain, admins, developers, readers),
            Apps =
            [
                new() { ClientId = webAppId, Name = "Web app" },
                new()
                {
                    ClientId = apiId, Name = "API", IdentifierUri = $"api://{apiId}", Scopes = ["access_as_user"],
                },
                new() { ClientId = workerId, Name = "Background worker", AppRoles = ["Data.Read.All"] },
                new() { ClientId = Guid.NewGuid().ToString(), Name = "SAML app", SamlEntityId = "urn:example:saml-app" },
            ],
        };
    }

    public override IReadOnlyList<ConnectionValue> Connection(ProviderContext provider) =>
    [
        new("Instance", provider.PublicBase + "/", "AzureAd:Instance for Microsoft.Identity.Web."),
        new("Tenant ID", provider.Tenant, "AzureAd:TenantId. \"common\" and \"organizations\" work too."),
        new("Domain", provider.Settings.Domain ?? string.Empty),
        new("Authority (v2.0)", Authority(provider), "For MSAL and plain OpenID Connect."),
        new("OpenID configuration (v2.0)", DiscoveryUrl(provider)),
        new("OpenID configuration (v1.0)", provider.FrontChannel(PathOf(IdentityEndpoint.Discovery, provider, true))),
        new("Authorize endpoint", provider.FrontChannel(PathOf(IdentityEndpoint.Authorize, provider))),
        new("Token endpoint", provider.FrontChannel(PathOf(IdentityEndpoint.Token, provider))),
        new("Signing keys (JWKS)", provider.FrontChannel(PathOf(IdentityEndpoint.Jwks, provider))),
        new("SAML login URL", provider.FrontChannel(PathOf(IdentityEndpoint.SamlSso, provider)), "Also the logout URL."),
        new("SAML identifier (entity ID)", SamlIssuer(provider)),
        new("SAML federation metadata", provider.FrontChannel(PathOf(IdentityEndpoint.SamlMetadata, provider))),
    ];

    protected override IReadOnlyList<string> OidcSteps(ProviderContext provider) =>
    [
        "Under Apps, pick the app registration your code uses (Web app for sign-in, API for an API) or add one, and copy its client ID.",
        "Paste the appsettings.json snippet below into your app. It sets the AzureAd section, including RequireHttpsMetadata = false and ValidIssuers, which Microsoft.Identity.Web needs because we answer over plain http.",
        "Web apps (AddMicrosoftIdentityWebApp): also add the Program.cs line below that switches off the HTTPS metadata check. APIs (AddMicrosoftIdentityWebApi) need nothing more; leave Audience out.",
        "Run your app and sign in. You land on our sign-in page: pick a person and press Sign in. Callers of an API ask for api://{client id}/.default or its scopes, as with the real Entra ID.",
        "With .NET Aspire, WithIdentityProvider and WithDevEchoEntraId in the AppHost do steps 1 and 2 for you.",
    ];

    public override IReadOnlyList<ConnectionSnippet> Snippets(ProviderContext provider)
    {
        var web = provider.Config.Apps.FirstOrDefault(a => a.IdentifierUri is null && a.SamlEntityId is null && a.AppRoles.Count == 0)?.ClientId ?? "your-client-id";
        var api = provider.Config.Apps.FirstOrDefault(a => a.IdentifierUri is not null);
        return
        [
            new("appsettings.json (Microsoft.Identity.Web)", "json",
                $$"""
                {
                  "AzureAd": {
                    "Instance": "{{provider.PublicBase}}/",
                    "TenantId": "{{provider.Tenant}}",
                    "Domain": "{{provider.Settings.Domain}}",
                    "ClientId": "{{web}}",
                    "CallbackPath": "/signin-oidc",
                    "RequireHttpsMetadata": false,
                    "TokenValidationParameters": {
                      "ValidIssuers": [ "{{Issuer(provider)}}", "{{Issuer(provider, v1: true)}}" ]
                    }
                  }
                }
                """),
            new("Program.cs: web app sign-in", "csharp",
                """
                builder.Services.AddAuthentication(OpenIdConnectDefaults.AuthenticationScheme)
                    .AddMicrosoftIdentityWebApp(builder.Configuration.GetSection("AzureAd"));

                // We answer over plain http in development. ValidIssuers (appsettings.json) lets our issuer past
                // Microsoft.Identity.Web's own issuer check, which only reads metadata over https.
                builder.Services.Configure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme,
                    options => options.RequireHttpsMetadata = false);
                """),
            new("Program.cs: protect an API", "csharp",
                $$"""
                // appsettings.json: AzureAd:ClientId = "{{api?.ClientId ?? "your-api-client-id"}}"
                builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
                    .AddMicrosoftIdentityWebApi(builder.Configuration.GetSection("AzureAd"));

                builder.Services.Configure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme,
                    options => options.RequireHttpsMetadata = false);
                """),
            new("Get a token from a script (client credentials)", "bash",
                $$"""
                curl -s {{provider.FrontChannel(PathOf(IdentityEndpoint.Token, provider))}} \
                  -d grant_type=client_credentials \
                  -d client_id={{provider.Config.Apps.FirstOrDefault(a => a.AppRoles.Count > 0)?.ClientId ?? "your-client-id"}} \
                  -d client_secret=anything \
                  -d scope={{api?.IdentifierUri ?? "api://your-api"}}/.default
                """),
        ];
    }
}
