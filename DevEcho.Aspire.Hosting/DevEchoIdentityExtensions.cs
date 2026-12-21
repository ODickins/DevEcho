using Aspire.Hosting.ApplicationModel;

namespace Aspire.Hosting;

/// <summary>
/// Mock identity providers (Entra ID, Auth0, Okta, Keycloak, Google, Cognito, OpenID Connect, SAML) on DevEcho, and
/// helpers that point other resources at them.
/// </summary>
public static class DevEchoIdentityExtensions
{
    /// <summary>
    /// Adds a mock identity provider that DevEcho loads at startup. Apps sign in through it like the real one, and the
    /// sign-in page lets you pick who to be: no passwords. It shows on the Identity page, where you can change it while
    /// the AppHost runs (the AppHost's version comes back on the next start unless <c>WithSeedMode(Add)</c> is used).
    /// </summary>
    /// <example>
    /// <code>
    /// var devEcho = builder.AddDevEcho()
    ///     .WithEntraId(entra => entra
    ///         .WithUser("alex@contoso.onmicrosoft.com", "Alex Admin", u => u.WithGroupMembership("App Admins").WithRoles("Admin"))
    ///         .WithUser("sam@contoso.onmicrosoft.com", "Sam Developer", u => u.WithGroupMembership("Developers"))
    ///         .WithApp("web", app => app.WithRedirectUri(web))
    ///         .WithApp("api", app => app.WithScopes("access_as_user")));
    ///
    /// web.WithDevEchoEntraId(devEcho, app: "web");
    /// </code>
    /// </example>
    /// <param name="builder">The DevEcho resource.</param>
    /// <param name="template">Which provider to mock.</param>
    /// <param name="configure">Adds people, groups and apps. With no people, the template's sample people are added.</param>
    /// <param name="slug">The provider's URL segment ({admin}/idp/{slug}). Defaults to the template's, e.g. "entra".</param>
    public static IResourceBuilder<DevEchoResource> WithIdentityProvider(
        this IResourceBuilder<DevEchoResource> builder,
        DevEchoIdentityTemplate template,
        Action<DevEchoIdentityProvider>? configure = null,
        string? slug = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(template);

        var wanted = (string.IsNullOrWhiteSpace(slug) ? template.DefaultSlug : slug.Trim()).ToLowerInvariant();
        if (wanted.Length > 63 || !wanted.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-') || wanted[0] == '-')
        {
            throw new ArgumentException($"'{wanted}' can't be a provider slug: use lowercase letters, digits and dashes, starting with a letter or digit.", nameof(slug));
        }

        var identity = Identity(builder);
        if (identity.Providers.Any(p => p.Slug == wanted))
        {
            throw new ArgumentException($"DevEcho already has an identity provider at '{wanted}'. Pass another slug.", nameof(slug));
        }

        var provider = new DevEchoIdentityProvider(builder.Resource.Name, template, wanted);
        configure?.Invoke(provider);
        identity.Providers.Add(provider);
        return builder;
    }

    /// <summary>Adds a mock Microsoft Entra ID (Azure AD) provider at {admin}/idp/entra (or <paramref name="slug"/>). Shortcut for <see cref="WithIdentityProvider"/>.</summary>
    public static IResourceBuilder<DevEchoResource> WithEntraId(
        this IResourceBuilder<DevEchoResource> builder, Action<DevEchoIdentityProvider>? configure = null, string? slug = null) =>
        builder.WithIdentityProvider(DevEchoIdentityTemplate.EntraId, configure, slug);

    /// <summary>Adds a mock Auth0 provider at {admin}/idp/auth0 (or <paramref name="slug"/>). Shortcut for <see cref="WithIdentityProvider"/>.</summary>
    public static IResourceBuilder<DevEchoResource> WithAuth0(
        this IResourceBuilder<DevEchoResource> builder, Action<DevEchoIdentityProvider>? configure = null, string? slug = null) =>
        builder.WithIdentityProvider(DevEchoIdentityTemplate.Auth0, configure, slug);

    /// <summary>Adds a mock Okta provider at {admin}/idp/okta (or <paramref name="slug"/>). Shortcut for <see cref="WithIdentityProvider"/>.</summary>
    public static IResourceBuilder<DevEchoResource> WithOkta(
        this IResourceBuilder<DevEchoResource> builder, Action<DevEchoIdentityProvider>? configure = null, string? slug = null) =>
        builder.WithIdentityProvider(DevEchoIdentityTemplate.Okta, configure, slug);

    /// <summary>Adds a mock Keycloak provider at {admin}/idp/keycloak (or <paramref name="slug"/>). Shortcut for <see cref="WithIdentityProvider"/>.</summary>
    public static IResourceBuilder<DevEchoResource> WithKeycloak(
        this IResourceBuilder<DevEchoResource> builder, Action<DevEchoIdentityProvider>? configure = null, string? slug = null) =>
        builder.WithIdentityProvider(DevEchoIdentityTemplate.Keycloak, configure, slug);

    /// <summary>Adds a mock Google provider at {admin}/idp/google (or <paramref name="slug"/>). Shortcut for <see cref="WithIdentityProvider"/>.</summary>
    public static IResourceBuilder<DevEchoResource> WithGoogle(
        this IResourceBuilder<DevEchoResource> builder, Action<DevEchoIdentityProvider>? configure = null, string? slug = null) =>
        builder.WithIdentityProvider(DevEchoIdentityTemplate.Google, configure, slug);

    /// <summary>Adds a mock Amazon Cognito provider at {admin}/idp/cognito (or <paramref name="slug"/>). Shortcut for <see cref="WithIdentityProvider"/>.</summary>
    public static IResourceBuilder<DevEchoResource> WithCognito(
        this IResourceBuilder<DevEchoResource> builder, Action<DevEchoIdentityProvider>? configure = null, string? slug = null) =>
        builder.WithIdentityProvider(DevEchoIdentityTemplate.Cognito, configure, slug);

    /// <summary>Adds a mock a plain OpenID Connect provider at {admin}/idp/oidc (or <paramref name="slug"/>). Shortcut for <see cref="WithIdentityProvider"/>.</summary>
    public static IResourceBuilder<DevEchoResource> WithOidcProvider(
        this IResourceBuilder<DevEchoResource> builder, Action<DevEchoIdentityProvider>? configure = null, string? slug = null) =>
        builder.WithIdentityProvider(DevEchoIdentityTemplate.GenericOidc, configure, slug);

    /// <summary>Adds a mock a plain SAML 2.0 provider at {admin}/idp/saml (or <paramref name="slug"/>). Shortcut for <see cref="WithIdentityProvider"/>.</summary>
    public static IResourceBuilder<DevEchoResource> WithSamlProvider(
        this IResourceBuilder<DevEchoResource> builder, Action<DevEchoIdentityProvider>? configure = null, string? slug = null) =>
        builder.WithIdentityProvider(DevEchoIdentityTemplate.GenericSaml, configure, slug);

    /// <summary>
    /// Points a resource that uses Microsoft.Identity.Web at a mock Entra ID provider, through its "AzureAd" section:
    /// Instance, TenantId, Domain, ClientId, ClientSecret (when the app has one), RequireHttpsMetadata=false (DevEcho runs
    /// on plain HTTP) and TokenValidationParameters:ValidIssuers (Microsoft.Identity.Web's own issuer check only reads
    /// metadata over https). Audience is left out: Microsoft.Identity.Web accepts the client id and api://{client id}.
    /// A web app (AddMicrosoftIdentityWebApp) also needs RequireHttpsMetadata=false set on OpenIdConnectOptions in code,
    /// because it isn't read from this section.
    /// </summary>
    /// <param name="builder">The app that signs people in or validates tokens.</param>
    /// <param name="devEcho">The DevEcho resource.</param>
    /// <param name="app">The app registration's name (or client id) from <see cref="DevEchoIdentityProvider.WithApp"/>.</param>
    /// <param name="provider">The provider's slug. Default "entra".</param>
    /// <param name="section">Configuration section. Default "AzureAd".</param>
    public static IResourceBuilder<T> WithDevEchoEntraId<T>(
        this IResourceBuilder<T> builder,
        IResourceBuilder<DevEchoResource> devEcho,
        string app,
        string provider = "entra",
        string section = "AzureAd")
        where T : IResourceWithEnvironment
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(devEcho);
        ArgumentException.ThrowIfNullOrWhiteSpace(app);
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(section);

        return builder
            .WithEnvironment(context =>
            {
                var idp = Identity(devEcho).Find(provider);
                if (idp.Template != DevEchoIdentityTemplate.EntraId)
                {
                    throw new DistributedApplicationException(
                        $"DevEcho's identity provider '{idp.Slug}' is {idp.Template.Name}, not Entra ID. Use WithDevEchoIdentity for it.");
                }

                var registration = idp.FindApp(app);
                var prefix = section.Replace(":", "__", StringComparison.Ordinal) + "__";
                var variables = context.EnvironmentVariables;
                variables[prefix + "Instance"] = devEcho.Resource.UrlFor($"{devEcho.Resource.AdminPath}/idp/{idp.Slug}/");
                variables[prefix + "TenantId"] = idp.Tenant!;
                variables[prefix + "Domain"] = idp.Domain ?? idp.Template.DefaultDomain;
                variables[prefix + "ClientId"] = registration.ClientId;
                variables[prefix + "RequireHttpsMetadata"] = "false";

                // Microsoft.Identity.Web checks the issuer against Entra ID's metadata, which it only fetches over
                // https. An issuer listed in ValidIssuers passes before that check, so list the two ours can have.
                var issuers = idp.RealIssuer
                    ? new object[] { $"https://login.microsoftonline.com/{idp.Tenant}/v2.0", $"https://sts.windows.net/{idp.Tenant}/" }
                    : [IssuerBase(devEcho, idp, $"/{idp.Tenant}/v2.0"), IssuerBase(devEcho, idp, $"/{idp.Tenant}/")];
                for (var i = 0; i < issuers.Length; i++)
                {
                    variables[$"{prefix}TokenValidationParameters__ValidIssuers__{i}"] = issuers[i];
                }

                if (registration.ClientSecret is { } secret)
                {
                    variables[prefix + "ClientSecret"] = secret;
                }

                // No Audience: Microsoft.Identity.Web then accepts the client id (v2 tokens) and api://{client id}
                // (v1 tokens) on its own, while a set Audience would refuse v2 tokens, just as with the real Entra ID.
            })
            .WithReferenceRelationship(devEcho.Resource);
    }

    /// <summary>
    /// Points a resource at a mock identity provider through a plain configuration section (default "Authentication"):
    /// Authority, MetadataAddress, ClientId, ClientSecret (when the app has one), Audience (when it has an identifier URI)
    /// and RequireHttpsMetadata=false. Bind it to OpenIdConnectOptions or JwtBearerOptions. For a SAML provider it sets
    /// MetadataAddress, SingleSignOnUrl and EntityId (the app's own entity id).
    /// </summary>
    /// <param name="builder">The app that signs people in or validates tokens.</param>
    /// <param name="devEcho">The DevEcho resource.</param>
    /// <param name="provider">The provider's slug, e.g. "keycloak".</param>
    /// <param name="app">The app registration's name (or client id) from <see cref="DevEchoIdentityProvider.WithApp"/>.</param>
    /// <param name="section">Configuration section. Default "Authentication".</param>
    public static IResourceBuilder<T> WithDevEchoIdentity<T>(
        this IResourceBuilder<T> builder,
        IResourceBuilder<DevEchoResource> devEcho,
        string provider,
        string app,
        string section = "Authentication")
        where T : IResourceWithEnvironment
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(devEcho);
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(app);
        ArgumentException.ThrowIfNullOrWhiteSpace(section);

        return builder
            .WithEnvironment(context =>
            {
                var idp = Identity(devEcho).Find(provider);
                var registration = idp.FindApp(app);
                var prefix = section.Replace(":", "__", StringComparison.Ordinal) + "__";
                var variables = context.EnvironmentVariables;
                var basePath = $"{devEcho.Resource.AdminPath}/idp/{idp.Slug}";
                if (idp.Template.IsSaml)
                {
                    variables[prefix + "MetadataAddress"] = devEcho.Resource.UrlFor(basePath + "/saml/metadata");
                    variables[prefix + "SingleSignOnUrl"] = devEcho.Resource.UrlFor(basePath + "/saml/sso");
                    variables[prefix + "EntityId"] = registration.SamlEntityId ?? registration.ClientId;
                    return;
                }

                var authority = basePath + idp.Template.AuthorityPath(idp.Tenant ?? string.Empty);
                variables[prefix + "Authority"] = devEcho.Resource.UrlFor(authority);
                variables[prefix + "MetadataAddress"] = devEcho.Resource.UrlFor(authority.TrimEnd('/') + "/.well-known/openid-configuration");
                variables[prefix + "ClientId"] = registration.ClientId;
                variables[prefix + "RequireHttpsMetadata"] = "false";
                if (registration.ClientSecret is { } secret)
                {
                    variables[prefix + "ClientSecret"] = secret;
                }

                if (registration.ResolvedIdentifierUri is { } audience)
                {
                    variables[prefix + "Audience"] = audience;
                }
            })
            .WithReferenceRelationship(devEcho.Resource);
    }

    /// <summary>
    /// The issuer DevEcho puts in tokens: its address as browsers see it (what the seed sets as the public base URL),
    /// even for an app in a container that calls DevEcho by its resource name.
    /// </summary>
    private static object IssuerBase(IResourceBuilder<DevEchoResource> devEcho, DevEchoIdentityProvider idp, string suffix)
    {
        var path = $"{devEcho.Resource.AdminPath}/idp/{idp.Slug}{suffix}";
        if (!idp.AutomaticPublicBaseUrl)
        {
            return idp.PublicBaseUrl is null ? devEcho.Resource.UrlFor(path) : idp.PublicBaseUrl + path;
        }

        return new DevEchoHostUrl(devEcho.Resource, path);
    }

    private static DevEchoIdentityAnnotation Identity(IResourceBuilder<DevEchoResource> builder)
    {
        var identity = builder.Resource.Annotations.OfType<DevEchoIdentityAnnotation>().FirstOrDefault();
        if (identity is null)
        {
            identity = new DevEchoIdentityAnnotation();
            builder.WithAnnotation(identity);
        }

        return identity;
    }
}

/// <summary>DevEcho's HTTP address as the host (and so the browser) sees it, plus a path.</summary>
internal sealed class DevEchoHostUrl(DevEchoResource resource, string path) : IValueProvider, IManifestExpressionProvider
{
    public string ValueExpression => $"{resource.HttpEndpoint.Property(EndpointProperty.Url).ValueExpression}{path}";

    public async ValueTask<string?> GetValueAsync(CancellationToken cancellationToken = default)
    {
        var url = await resource.HttpEndpoint.GetValueAsync(cancellationToken).ConfigureAwait(false);
        return url?.TrimEnd('/') + path;
    }
}
