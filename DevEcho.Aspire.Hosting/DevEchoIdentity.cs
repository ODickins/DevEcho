using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aspire.Hosting.ApplicationModel;

namespace Aspire.Hosting;

/// <summary>
/// A kind of mock identity provider DevEcho can run, the same list as the New provider dialog on the Identity page.
/// </summary>
public sealed class DevEchoIdentityTemplate
{
    private DevEchoIdentityTemplate(string id, string name, string defaultSlug, string? defaultTenant, string defaultDomain, string groupClaim, bool saml)
    {
        Id = id;
        Name = name;
        DefaultSlug = defaultSlug;
        DefaultTenant = defaultTenant;
        DefaultDomain = defaultDomain;
        GroupClaim = groupClaim;
        IsSaml = saml;
    }

    /// <summary>Microsoft Entra ID (Azure AD): v1 and v2 endpoints, tenant ids, object ids, group ids and app roles.</summary>
    public static DevEchoIdentityTemplate EntraId { get; } = new("entra-id", "Microsoft Entra ID", "entra", null, "contoso.onmicrosoft.com", "ids", false);

    /// <summary>Auth0: audience-bound access tokens, permissions and auth0| subjects.</summary>
    public static DevEchoIdentityTemplate Auth0 { get; } = new("auth0", "Auth0", "auth0", null, "example.com", "names", false);

    /// <summary>Okta: a custom authorization server under /oauth2/{id} (default "default").</summary>
    public static DevEchoIdentityTemplate Okta { get; } = new("okta", "Okta", "okta", "default", "example.com", "names", false);

    /// <summary>Keycloak: a realm (default "dev") with realm_access and resource_access roles. Speaks SAML too.</summary>
    public static DevEchoIdentityTemplate Keycloak { get; } = new("keycloak", "Keycloak", "keycloak", "dev", "example.com", "names", false);

    /// <summary>Google: numeric subjects and the hd claim, no groups.</summary>
    public static DevEchoIdentityTemplate Google { get; } = new("google", "Google", "google", null, "example.com", "none", false);

    /// <summary>Amazon Cognito: a user pool (default eu-west-2_DevEcho01) with cognito:groups.</summary>
    public static DevEchoIdentityTemplate Cognito { get; } = new("cognito", "Amazon Cognito", "cognito", "eu-west-2_DevEcho01", "example.com", "names", false);

    /// <summary>A plain OpenID Connect provider with the standard endpoints.</summary>
    public static DevEchoIdentityTemplate GenericOidc { get; } = new("generic-oidc", "OpenID Connect", "oidc", null, "example.com", "names", false);

    /// <summary>A plain SAML 2.0 identity provider.</summary>
    public static DevEchoIdentityTemplate GenericSaml { get; } = new("generic-saml", "SAML 2.0", "saml", null, "example.com", "names", true);

    /// <summary>Every template.</summary>
    public static IReadOnlyList<DevEchoIdentityTemplate> All { get; } = [EntraId, Auth0, Okta, Keycloak, Google, Cognito, GenericOidc, GenericSaml];

    /// <summary>The template id DevEcho knows it by, e.g. "entra-id".</summary>
    public string Id { get; }

    /// <summary>Display name, e.g. "Microsoft Entra ID".</summary>
    public string Name { get; }

    /// <summary>The provider's URL segment when none is given: {admin}/idp/{slug}.</summary>
    public string DefaultSlug { get; }

    internal string? DefaultTenant { get; }

    internal string DefaultDomain { get; }

    internal string GroupClaim { get; }

    internal bool IsSaml { get; }

    /// <summary>The path below {admin}/idp/{slug} that apps use as their authority (or, for SAML, the metadata).</summary>
    internal string AuthorityPath(string tenant) => Id switch
    {
        "entra-id" => $"/{tenant}/v2.0",
        "auth0" => "/",
        "okta" => $"/oauth2/{tenant}",
        "keycloak" => $"/realms/{tenant}",
        "cognito" => $"/{tenant}",
        "generic-saml" => "/saml/metadata",
        _ => string.Empty,
    };

    /// <summary>Finds a template by its id ("entra-id", "okta" ...), or null.</summary>
    public static DevEchoIdentityTemplate? Find(string id) =>
        All.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <inheritdoc />
    public override string ToString() => Id;
}

/// <summary>
/// A mock identity provider DevEcho loads at startup: its people, groups and app registrations. Made by
/// <see cref="DevEchoIdentityExtensions.WithIdentityProvider"/>; nobody types a password, people pick who to sign in as.
/// </summary>
public sealed class DevEchoIdentityProvider
{
    private readonly string _resourceName;

    internal DevEchoIdentityProvider(string resourceName, DevEchoIdentityTemplate template, string slug)
    {
        _resourceName = resourceName;
        Template = template;
        Slug = slug;
        Name = template.Name;
        Tenant = template.DefaultTenant ?? (template == DevEchoIdentityTemplate.EntraId ? DevEchoIdentityIds.Guid($"{resourceName}/{slug}/tenant") : null);
    }

    /// <summary>Which kind of provider this is.</summary>
    public DevEchoIdentityTemplate Template { get; }

    /// <summary>The URL segment: the provider answers at {admin}/idp/{slug}.</summary>
    public string Slug { get; }

    /// <summary>Name shown on the Identity page and the sign-in page.</summary>
    public string Name { get; private set; }

    /// <summary>Tenant id, realm, authorization server or user pool, depending on the template. Entra ID gets a fixed GUID.</summary>
    public string? Tenant { get; private set; }

    /// <summary>Primary domain (Entra ID: the tenant's onmicrosoft.com name). Null keeps the template's.</summary>
    public string? Domain { get; private set; }

    internal bool Enabled { get; private set; } = true;

    internal bool SampleUsers { get; private set; }

    internal int? TokenLifetimeMinutes { get; private set; }

    internal string? GroupClaim { get; private set; }

    internal bool? RememberLastUser { get; private set; }

    internal bool? AcceptUnknownApps { get; private set; }

    internal bool RealIssuer { get; private set; }

    internal string? PublicBaseUrl { get; private set; }

    internal bool AutomaticPublicBaseUrl { get; private set; } = true;

    internal List<(string Name, string? Id)> Groups { get; } = [];

    internal List<DevEchoIdentityUser> Users { get; } = [];

    internal List<DevEchoIdentityApp> Apps { get; } = [];

    /// <summary>Sets the name shown on the Identity page and the sign-in page.</summary>
    public DevEchoIdentityProvider WithName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name.Trim();
        return this;
    }

    /// <summary>Sets the tenant id (Entra ID), authorization server (Okta), realm (Keycloak) or user pool (Cognito).</summary>
    public DevEchoIdentityProvider WithTenant(string tenant)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenant);
        Tenant = tenant.Trim();
        return this;
    }

    /// <summary>Sets the primary domain, e.g. contoso.onmicrosoft.com.</summary>
    public DevEchoIdentityProvider WithDomain(string domain)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(domain);
        Domain = domain.Trim();
        return this;
    }

    /// <summary>
    /// Adds the template's sample people (Alex Admin, Sam Developer, Riley Reader and the disabled Casey Blocked) and
    /// their groups, beside any added with <see cref="WithUser"/>. A provider with no people at all gets them anyway.
    /// </summary>
    public DevEchoIdentityProvider WithSampleUsers(bool include = true)
    {
        SampleUsers = include;
        return this;
    }

    /// <summary>Adds a group. Groups named in <see cref="DevEchoIdentityUser.InGroups"/> are added for you; this sets an id.</summary>
    /// <param name="name">Display name, e.g. "App Admins".</param>
    /// <param name="id">The group's id (Entra ID: object id). Leave out for a fixed one made from the name.</param>
    public DevEchoIdentityProvider WithGroup(string name, string? id = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Groups.RemoveAll(g => string.Equals(g.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));
        Groups.Add((name.Trim(), string.IsNullOrWhiteSpace(id) ? null : id.Trim()));
        return this;
    }

    /// <summary>Adds a person to pick on the sign-in page.</summary>
    /// <param name="username">Sign-in name, usually an email (Entra ID: the UPN, e.g. alex@contoso.onmicrosoft.com).</param>
    /// <param name="displayName">Full name. Leave out to make one from the username.</param>
    /// <param name="configure">Sets groups, roles, extra claims and the rest.</param>
    public DevEchoIdentityProvider WithUser(string username, string? displayName = null, Action<DevEchoIdentityUser>? configure = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(username);
        var user = new DevEchoIdentityUser(username.Trim(), displayName);
        configure?.Invoke(user);
        Users.RemoveAll(u => string.Equals(u.Username, user.Username, StringComparison.OrdinalIgnoreCase));
        Users.Add(user);
        return this;
    }

    /// <summary>Adds an app registration (client). Its client id is a fixed GUID made from the name unless you set one.</summary>
    /// <param name="name">The app's name, also how <c>WithDevEchoEntraId</c> and <c>WithDevEchoIdentity</c> find it.</param>
    /// <param name="configure">Sets the client id, secret, redirect URIs, scopes and app roles.</param>
    public DevEchoIdentityProvider WithApp(string name, Action<DevEchoIdentityApp>? configure = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        // Client ids shaped like the real provider's: a GUID in Entra ID, the client's name in Keycloak, a random-looking token elsewhere.
        var seed = $"{_resourceName}/{Slug}/app/{name.Trim().ToLowerInvariant()}";
        var clientId = Template == DevEchoIdentityTemplate.EntraId ? DevEchoIdentityIds.Guid(seed)
            : Template == DevEchoIdentityTemplate.Keycloak ? DevEchoIdentityIds.Slug(name)
            : DevEchoIdentityIds.Token(seed);
        var app = new DevEchoIdentityApp(name.Trim(), clientId);
        configure?.Invoke(app);
        Apps.RemoveAll(a => string.Equals(a.Name, app.Name, StringComparison.OrdinalIgnoreCase));
        Apps.Add(app);
        return this;
    }

    /// <summary>How long access and ID tokens last. Default one hour.</summary>
    public DevEchoIdentityProvider WithTokenLifetime(TimeSpan lifetime)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(lifetime, TimeSpan.FromMinutes(1));
        TokenLifetimeMinutes = (int)Math.Ceiling(lifetime.TotalMinutes);
        return this;
    }

    /// <summary>What the groups claim holds: "ids", "names" or "none". Defaults to what the real provider sends.</summary>
    public DevEchoIdentityProvider WithGroupClaim(string kind)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        GroupClaim = kind.Trim().ToLowerInvariant() switch
        {
            "ids" or "names" or "none" => kind.Trim().ToLowerInvariant(),
            _ => throw new ArgumentException("The groups claim can hold \"ids\", \"names\" or \"none\".", nameof(kind)),
        };
        return this;
    }

    /// <summary>
    /// Whether a sign-in with prompt=none (silent sign-in) quietly signs in the last person picked. On by default.
    /// </summary>
    public DevEchoIdentityProvider WithRememberLastUser(bool remember = true)
    {
        RememberLastUser = remember;
        return this;
    }

    /// <summary>
    /// Whether client ids we don't know still sign in (on by default, so apps work before they're added). Off makes
    /// unknown client ids and redirect URIs outside an app's list fail the way the real provider does.
    /// </summary>
    public DevEchoIdentityProvider WithStrictApps(bool strict = true)
    {
        AcceptUnknownApps = !strict;
        return this;
    }

    /// <summary>Entra ID only: issue tokens with the real issuer (login.microsoftonline.com / sts.windows.net) for libraries that insist on it.</summary>
    public DevEchoIdentityProvider WithRealIssuer(bool real = true)
    {
        RealIssuer = real;
        return this;
    }

    /// <summary>
    /// The address browsers use for DevEcho, which becomes the token issuer. By default it is DevEcho's HTTP endpoint as
    /// the host sees it, so apps in containers (which call DevEcho by its resource name) still get the browser's issuer.
    /// Pass null to use whatever host each request came in on.
    /// </summary>
    public DevEchoIdentityProvider WithPublicBaseUrl(string? url)
    {
        AutomaticPublicBaseUrl = false;
        PublicBaseUrl = string.IsNullOrWhiteSpace(url) ? null : url.Trim().TrimEnd('/');
        return this;
    }

    /// <summary>Starts the provider switched off.</summary>
    public DevEchoIdentityProvider Disabled()
    {
        Enabled = false;
        return this;
    }

    internal DevEchoIdentityApp FindApp(string nameOrClientId) =>
        Apps.FirstOrDefault(a => string.Equals(a.Name, nameOrClientId, StringComparison.OrdinalIgnoreCase))
        ?? Apps.FirstOrDefault(a => string.Equals(a.ClientId, nameOrClientId, StringComparison.OrdinalIgnoreCase))
        ?? throw new DistributedApplicationException(
            $"DevEcho's identity provider '{Slug}' has no app called '{nameOrClientId}'. Add it with WithApp(\"{nameOrClientId}\"), or use one of: {(Apps.Count == 0 ? "(none yet)" : string.Join(", ", Apps.Select(a => a.Name)))}.");

    internal async Task<JsonObject> ToJsonAsync(string? hostBaseUrl, CancellationToken cancellationToken)
    {
        var groups = new List<(string Name, string? Id)>(Groups);
        foreach (var name in Users.SelectMany(u => u.Groups))
        {
            if (!groups.Any(g => string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase) || string.Equals(g.Id, name, StringComparison.OrdinalIgnoreCase)))
            {
                groups.Add((name, null));
            }
        }

        var apps = new JsonArray();
        foreach (var app in Apps)
        {
            apps.Add(await app.ToJsonAsync(cancellationToken).ConfigureAwait(false));
        }

        var settings = new JsonObject
        {
            ["tenant"] = Tenant,
            ["domain"] = Domain,
            ["publicBaseUrl"] = AutomaticPublicBaseUrl ? hostBaseUrl : PublicBaseUrl,
            ["groupClaim"] = GroupClaim ?? Template.GroupClaim,
            ["realIssuer"] = RealIssuer,
        };
        if (TokenLifetimeMinutes is { } minutes)
        {
            settings["tokenLifetimeMinutes"] = minutes;
        }

        if (RememberLastUser is { } remember)
        {
            settings["rememberLastUser"] = remember;
        }

        if (AcceptUnknownApps is { } accept)
        {
            settings["acceptUnknownApps"] = accept;
        }

        return new JsonObject
        {
            ["name"] = Name,
            ["slug"] = Slug,
            ["template"] = Template.Id,
            ["enabled"] = Enabled,
            ["sampleUsers"] = SampleUsers || Users.Count == 0,
            ["config"] = new JsonObject
            {
                ["settings"] = settings,
                ["groups"] = new JsonArray([.. groups.Select(g => (JsonNode)new JsonObject { ["id"] = g.Id ?? string.Empty, ["name"] = g.Name })]),
                ["users"] = new JsonArray([.. Users.Select(u => (JsonNode)u.ToJson())]),
                ["apps"] = apps,
            },
        };
    }
}

/// <summary>A person on a mock identity provider's sign-in page.</summary>
public sealed class DevEchoIdentityUser
{
    internal DevEchoIdentityUser(string username, string? displayName)
    {
        Username = username;
        DisplayName = string.IsNullOrWhiteSpace(displayName) ? NameFrom(username) : displayName.Trim();
        var parts = DisplayName.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        GivenName = parts.Length > 0 ? parts[0] : null;
        FamilyName = parts.Length > 1 ? parts[1] : null;
        Email = username.Contains('@', StringComparison.Ordinal) ? username : null;
    }

    /// <summary>Sign-in name (Entra ID: the UPN).</summary>
    public string Username { get; }

    /// <summary>Full name.</summary>
    public string DisplayName { get; }

    internal string? Id { get; private set; }

    internal string? GivenName { get; private set; }

    internal string? FamilyName { get; private set; }

    internal string? Email { get; private set; }

    internal string? JobTitle { get; private set; }

    internal bool IsDisabled { get; private set; }

    internal List<string> Groups { get; } = [];

    internal List<string> Roles { get; } = [];

    internal List<KeyValuePair<string, string>> Claims { get; } = [];

    /// <summary>Puts the person in groups, by name (added to the provider if new) or id.</summary>
    public DevEchoIdentityUser InGroups(params string[] groups)
    {
        ArgumentNullException.ThrowIfNull(groups);
        Groups.AddRange(groups.Where(g => !string.IsNullOrWhiteSpace(g)).Select(g => g.Trim()));
        return this;
    }

    /// <summary>Same as <see cref="InGroups"/>: puts the person in groups, by name (added to the provider if new) or id.</summary>
    public DevEchoIdentityUser WithGroupMembership(params string[] groups) => InGroups(groups);

    /// <summary>Gives the person app roles (the roles claim), e.g. "Admin".</summary>
    public DevEchoIdentityUser WithRoles(params string[] roles)
    {
        ArgumentNullException.ThrowIfNull(roles);
        Roles.AddRange(roles.Where(r => !string.IsNullOrWhiteSpace(r)).Select(r => r.Trim()));
        return this;
    }

    /// <summary>Adds a claim to the person's tokens. Values that look like JSON (numbers, true, arrays) go in as JSON.</summary>
    public DevEchoIdentityUser WithClaim(string name, string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(value);
        Claims.Add(new(name.Trim(), value));
        return this;
    }

    /// <summary>Sets the email claim (defaults to the username when it is an email).</summary>
    public DevEchoIdentityUser WithEmail(string email)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(email);
        Email = email.Trim();
        return this;
    }

    /// <summary>Sets given and family names (made from the display name otherwise).</summary>
    public DevEchoIdentityUser WithNames(string? givenName, string? familyName)
    {
        GivenName = givenName;
        FamilyName = familyName;
        return this;
    }

    /// <summary>Sets the job title.</summary>
    public DevEchoIdentityUser WithJobTitle(string jobTitle)
    {
        JobTitle = jobTitle;
        return this;
    }

    /// <summary>Sets the person's id (Entra ID: object id). Leave out for a fixed GUID made from the username.</summary>
    public DevEchoIdentityUser WithId(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        Id = id.Trim();
        return this;
    }

    /// <summary>Shows the person but refuses their sign-in, the way a blocked account does.</summary>
    public DevEchoIdentityUser Disabled()
    {
        IsDisabled = true;
        return this;
    }

    internal JsonObject ToJson() => new()
    {
        ["id"] = Id ?? string.Empty,
        ["username"] = Username,
        ["displayName"] = DisplayName,
        ["givenName"] = GivenName,
        ["familyName"] = FamilyName,
        ["email"] = Email,
        ["jobTitle"] = JobTitle,
        ["groups"] = new JsonArray([.. Groups.Select(g => (JsonNode)JsonValue.Create(g))]),
        ["roles"] = new JsonArray([.. Roles.Select(r => (JsonNode)JsonValue.Create(r))]),
        ["claims"] = new JsonArray([.. Claims.Select(c => (JsonNode)new JsonObject { ["name"] = c.Key, ["value"] = c.Value })]),
        ["disabled"] = IsDisabled,
    };

    private static string NameFrom(string username)
    {
        var local = username.Split('@')[0];
        var words = local.Split(['.', '_', '-'], StringSplitOptions.RemoveEmptyEntries)
            .Select(w => char.ToUpperInvariant(w[0]) + w[1..]);
        var name = string.Join(' ', words);
        return name.Length == 0 ? username : name;
    }
}

/// <summary>An app registration (client) on a mock identity provider.</summary>
public sealed class DevEchoIdentityApp
{
    private readonly List<object> _redirectUris = [];

    internal DevEchoIdentityApp(string name, string clientId)
    {
        Name = name;
        ClientId = clientId;
    }

    /// <summary>The app's name.</summary>
    public string Name { get; }

    /// <summary>The client id. A fixed GUID made from the name, unless set with <see cref="WithClientId"/>.</summary>
    public string ClientId { get; private set; }

    internal object? ClientSecret { get; private set; }

    internal string? IdentifierUri { get; private set; }

    internal List<string> Scopes { get; } = [];

    internal List<string> AppRoles { get; } = [];

    internal int AccessTokenVersion { get; private set; } = 2;

    internal string? SamlEntityId { get; private set; }

    internal object? SamlAcsUrl { get; private set; }

    /// <summary>Sets the client id.</summary>
    public DevEchoIdentityApp WithClientId(string clientId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientId);
        ClientId = clientId.Trim();
        return this;
    }

    /// <summary>Sets a client secret. Without one, the token endpoint accepts any secret, or none.</summary>
    public DevEchoIdentityApp WithClientSecret(string secret)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(secret);
        ClientSecret = secret;
        return this;
    }

    /// <summary>Sets the client secret from an Aspire parameter (e.g. builder.AddParameter("client-secret", secret: true)).</summary>
    public DevEchoIdentityApp WithClientSecret(IResourceBuilder<ParameterResource> secret)
    {
        ArgumentNullException.ThrowIfNull(secret);
        ClientSecret = secret.Resource;
        return this;
    }

    /// <summary>Adds a redirect URI. Without any, every redirect URI is accepted.</summary>
    public DevEchoIdentityApp WithRedirectUri(string uri)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(uri);
        _redirectUris.Add(uri.Trim());
        return this;
    }

    /// <summary>
    /// Adds a redirect URI on another resource's endpoint, e.g. the web app's https endpoint + "/signin-oidc". The
    /// address is the one the browser uses, filled in when the AppHost starts.
    /// </summary>
    public DevEchoIdentityApp WithRedirectUri(IResourceBuilder<IResourceWithEndpoints> resource, string path = "/signin-oidc", string? endpointName = null)
    {
        ArgumentNullException.ThrowIfNull(resource);
        ArgumentNullException.ThrowIfNull(path);
        var endpoint = endpointName is not null
            ? resource.GetEndpoint(endpointName)
            : resource.Resource.Annotations.OfType<EndpointAnnotation>().Any(e => e.Name == "https") ? resource.GetEndpoint("https") : resource.GetEndpoint("http");
        _redirectUris.Add(ReferenceExpression.Create($"{endpoint.Property(EndpointProperty.Url)}{(path.StartsWith('/') || path.Length == 0 ? path : "/" + path)}"));
        return this;
    }

    /// <summary>The application ID URI (Entra ID audience for access tokens), e.g. api://{client id}. Use {clientId} as a placeholder.</summary>
    public DevEchoIdentityApp WithIdentifierUri(string uri = "api://{clientId}")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(uri);
        IdentifierUri = uri.Trim();
        return this;
    }

    /// <summary>Scopes the app exposes, e.g. "access_as_user". Gives it an identifier URI if it has none.</summary>
    public DevEchoIdentityApp WithScopes(params string[] scopes)
    {
        ArgumentNullException.ThrowIfNull(scopes);
        Scopes.AddRange(scopes.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()));
        IdentifierUri ??= "api://{clientId}";
        return this;
    }

    /// <summary>App roles the app's own token carries in client credentials calls (Entra ID), e.g. "Data.Read.All".</summary>
    public DevEchoIdentityApp WithAppRoles(params string[] roles)
    {
        ArgumentNullException.ThrowIfNull(roles);
        AppRoles.AddRange(roles.Where(r => !string.IsNullOrWhiteSpace(r)).Select(r => r.Trim()));
        return this;
    }

    /// <summary>Entra ID: the access token version this API asks for (1 or 2). Default 2.</summary>
    public DevEchoIdentityApp WithAccessTokenVersion(int version)
    {
        if (version is not (1 or 2))
        {
            throw new ArgumentOutOfRangeException(nameof(version), version, "Entra ID access tokens are version 1 or 2.");
        }

        AccessTokenVersion = version;
        return this;
    }

    /// <summary>Makes it a SAML app: its entity id (the audience) and, optionally, where we post the response.</summary>
    public DevEchoIdentityApp WithSaml(string entityId, string? acsUrl = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entityId);
        SamlEntityId = entityId.Trim();
        SamlAcsUrl = acsUrl;
        return this;
    }

    /// <summary>Makes it a SAML app whose assertion consumer service is on another resource's endpoint.</summary>
    public DevEchoIdentityApp WithSaml(string entityId, IResourceBuilder<IResourceWithEndpoints> resource, string path = "/Saml2/Acs", string endpointName = "https")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entityId);
        ArgumentNullException.ThrowIfNull(resource);
        SamlEntityId = entityId.Trim();
        SamlAcsUrl = ReferenceExpression.Create($"{resource.GetEndpoint(endpointName).Property(EndpointProperty.Url)}{(path.StartsWith('/') ? path : "/" + path)}");
        return this;
    }

    internal string? ResolvedIdentifierUri => IdentifierUri?.Replace("{clientId}", ClientId, StringComparison.OrdinalIgnoreCase);

    internal async Task<JsonObject> ToJsonAsync(CancellationToken cancellationToken)
    {
        var redirects = new JsonArray();
        foreach (var uri in _redirectUris)
        {
            redirects.Add(await ResolveAsync(uri, cancellationToken).ConfigureAwait(false));
        }

        return new JsonObject
        {
            ["clientId"] = ClientId,
            ["name"] = Name,
            ["clientSecret"] = ClientSecret is null ? null : await ResolveAsync(ClientSecret, cancellationToken).ConfigureAwait(false),
            ["redirectUris"] = redirects,
            ["identifierUri"] = ResolvedIdentifierUri,
            ["scopes"] = new JsonArray([.. Scopes.Select(s => (JsonNode)JsonValue.Create(s))]),
            ["appRoles"] = new JsonArray([.. AppRoles.Select(r => (JsonNode)JsonValue.Create(r))]),
            ["accessTokenVersion"] = AccessTokenVersion,
            ["samlEntityId"] = SamlEntityId,
            ["samlAcsUrl"] = SamlAcsUrl is null ? null : await ResolveAsync(SamlAcsUrl, cancellationToken).ConfigureAwait(false),
        };
    }

    internal static async Task<string?> ResolveAsync(object value, CancellationToken cancellationToken) => value switch
    {
        string text => text,
        IValueProvider provider => await provider.GetValueAsync(cancellationToken).ConfigureAwait(false),
        _ => value.ToString(),
    };
}

/// <summary>Fixed ids made from names, so a provider loaded again on every start keeps its tenant and client ids.</summary>
internal static class DevEchoIdentityIds
{
    public static string Guid(string text) => new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(text)).AsSpan(0, 16)).ToString();

    public static string Slug(string name)
    {
        var builder = new StringBuilder();
        foreach (var c in name.Trim().ToLowerInvariant())
        {
            builder.Append(char.IsAsciiLetterOrDigit(c) ? c : '-');
        }

        var slug = builder.ToString().Trim('-');
        return slug.Length == 0 ? "app" : slug;
    }

    public static string Token(string text) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)).AsSpan(0, 12));
}

internal sealed class DevEchoIdentityAnnotation : IResourceAnnotation
{
    public const string FileName = "identity.json";

    public const string ContainerPath = DevEchoSeedFile.ContainerFolder + "/" + FileName;

    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };

    public List<DevEchoIdentityProvider> Providers { get; } = [];

    public DevEchoIdentityProvider Find(string slug) =>
        Providers.FirstOrDefault(p => string.Equals(p.Slug, slug, StringComparison.OrdinalIgnoreCase))
        ?? throw new DistributedApplicationException(
            $"DevEcho has no identity provider '{slug}'. Add it with WithIdentityProvider, or use one of: {(Providers.Count == 0 ? "(none yet)" : string.Join(", ", Providers.Select(p => p.Slug)))}.");

    public async Task<string> BuildAsync(string? hostBaseUrl, CancellationToken cancellationToken)
    {
        var array = new JsonArray();
        foreach (var provider in Providers)
        {
            array.Add(await provider.ToJsonAsync(hostBaseUrl, cancellationToken).ConfigureAwait(false));
        }

        return array.ToJsonString(WriteOptions);
    }
}
