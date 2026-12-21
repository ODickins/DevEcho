namespace DevEcho.Server.Identity;

/// <summary>
/// A mock sign-in provider as stored: which template it copies (Entra ID, Auth0, Keycloak ...), its settings,
/// and the people, groups and apps it knows. The whole <see cref="IdentityConfig"/> is kept as one JSON column.
/// </summary>
public sealed class IdentityProviderEntity
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;

    /// <summary>URL segment: endpoints live at {AdminPath}/idp/{Slug}/...</summary>
    public string Slug { get; set; } = string.Empty;

    /// <summary>Template id, e.g. "entra-id". Decides endpoint paths, issuer and token claims.</summary>
    public string Template { get; set; } = string.Empty;

    public bool Enabled { get; set; } = true;
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    /// <summary><see cref="IdentityConfig"/> as JSON. Client secrets inside are encrypted ("enc:").</summary>
    public string Config { get; set; } = "{}";

    /// <summary>Signing certificate and its private key: PKCS#12, base64, encrypted with the server's data protection keys.</summary>
    public string SigningCertificate { get; set; } = string.Empty;
}

/// <summary>Everything a provider knows, edited as one document in the admin UI.</summary>
public sealed class IdentityConfig
{
    public IdentitySettings Settings { get; set; } = new();
    public List<MockUser> Users { get; set; } = [];
    public List<MockGroup> Groups { get; set; } = [];
    public List<MockApp> Apps { get; set; } = [];
}

public sealed class IdentitySettings
{
    /// <summary>
    /// The template's tenant-like value: Entra directory (tenant) id, Keycloak realm, Okta authorization server id,
    /// Cognito user pool id. Other templates ignore it.
    /// </summary>
    public string? Tenant { get; set; }

    /// <summary>The organisation's domain, e.g. contoso.onmicrosoft.com. Used for new users' sign-in names.</summary>
    public string? Domain { get; set; }

    /// <summary>
    /// Address browsers use to reach us, e.g. http://localhost:5080, when apps call us by another name
    /// (a Docker service name). Issuer and browser-facing endpoints use it; empty works it out from each request.
    /// </summary>
    public string? PublicBaseUrl { get; set; }

    public int TokenLifetimeMinutes { get; set; } = 60;

    /// <summary>Apps (client ids) we haven't been told about still sign in, with any redirect address.</summary>
    public bool AcceptUnknownApps { get; set; } = true;

    /// <summary>Remember who signed in last (a cookie), pre-select them, and answer prompt=none silently.</summary>
    public bool RememberLastUser { get; set; } = true;

    /// <summary>What the groups claim holds: "ids", "names" or "none".</summary>
    public string GroupClaim { get; set; } = GroupClaimKinds.Ids;

    /// <summary>
    /// Entra ID only: put the real issuer strings in tokens (https://login.microsoftonline.com/{tenant}/v2.0 and
    /// https://sts.windows.net/{tenant}/) for apps that check the issuer against a fixed value.
    /// </summary>
    public bool RealIssuer { get; set; }

    /// <summary>SAML NameID format: "email", "persistent", "transient" or "unspecified".</summary>
    public string SamlNameIdFormat { get; set; } = SamlNameIdFormats.Email;

    /// <summary>Sign the whole SAML Response as well as the assertion.</summary>
    public bool SignSamlResponse { get; set; } = true;
}

public static class GroupClaimKinds
{
    public const string Ids = "ids";
    public const string Names = "names";
    public const string None = "none";
    public static readonly string[] All = [Ids, Names, None];
}

public static class SamlNameIdFormats
{
    public const string Email = "email";
    public const string Persistent = "persistent";
    public const string Transient = "transient";
    public const string Unspecified = "unspecified";
    public static readonly string[] All = [Email, Persistent, Transient, Unspecified];

    public static string Urn(string format) => format switch
    {
        Persistent => "urn:oasis:names:tc:SAML:2.0:nameid-format:persistent",
        Transient => "urn:oasis:names:tc:SAML:2.0:nameid-format:transient",
        Unspecified => "urn:oasis:names:tc:SAML:1.1:nameid-format:unspecified",
        _ => "urn:oasis:names:tc:SAML:1.1:nameid-format:emailAddress",
    };
}

/// <summary>A person you can sign in as. No password: you pick them on the sign-in page.</summary>
public sealed class MockUser
{
    /// <summary>Stable id (Entra object id). A UUID.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Sign-in name: UPN, preferred_username, login hint.</summary>
    public string Username { get; set; } = string.Empty;

    public string DisplayName { get; set; } = string.Empty;
    public string? GivenName { get; set; }
    public string? FamilyName { get; set; }
    public string? Email { get; set; }
    public string? JobTitle { get; set; }

    /// <summary>Ids of the <see cref="MockGroup"/>s they belong to.</summary>
    public List<string> Groups { get; set; } = [];

    /// <summary>App roles, sent in the roles claim.</summary>
    public List<string> Roles { get; set; } = [];

    /// <summary>Extra claims added to every token. A value that parses as JSON (number, true, array) is sent as that.</summary>
    public List<MockClaim> Claims { get; set; } = [];

    /// <summary>Shown on the sign-in page, but signing in fails as a blocked account would.</summary>
    public bool Disabled { get; set; }
}

public sealed class MockClaim
{
    public string Name { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
}

public sealed class MockGroup
{
    /// <summary>Entra: the group's object id. Other templates: any id.</summary>
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
}

/// <summary>An app registration (OIDC client or SAML service provider).</summary>
public sealed class MockApp
{
    /// <summary>OIDC client id (Entra application id). For SAML apps, any id.</summary>
    public string ClientId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;

    /// <summary>Empty: any secret (or none) is accepted.</summary>
    public string? ClientSecret { get; set; }

    /// <summary>Allowed redirect addresses. Empty: any address.</summary>
    public List<string> RedirectUris { get; set; } = [];

    /// <summary>Entra "Application ID URI", e.g. api://{clientId}. Scopes such as api://x/read ask for a token for this app.</summary>
    public string? IdentifierUri { get; set; }

    /// <summary>Scopes this app exposes as an API (delegated permissions), e.g. access_as_user.</summary>
    public List<string> Scopes { get; set; } = [];

    /// <summary>Application permissions this app gets in client credentials tokens (the roles claim).</summary>
    public List<string> AppRoles { get; set; } = [];

    /// <summary>Entra: version of access tokens issued for this app as an API (1 or 2).</summary>
    public int AccessTokenVersion { get; set; } = 2;

    /// <summary>SAML: the service provider's entity id (Issuer of its AuthnRequest).</summary>
    public string? SamlEntityId { get; set; }

    /// <summary>SAML: where the response is posted (Assertion Consumer Service) when the request doesn't say.</summary>
    public string? SamlAcsUrl { get; set; }
}
