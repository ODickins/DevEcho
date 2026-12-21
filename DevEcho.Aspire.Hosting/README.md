# DevEcho.Aspire.Hosting

.NET Aspire hosting integration for [DevEcho](https://github.com/ODickins/DevEcho): a mock HTTP server with an SMTP inbox and a debugging HTTP proxy, for development.

```csharp
var builder = DistributedApplication.CreateBuilder(args);

var devEcho = builder.AddDevEcho();

builder.Build().Run();
```

That runs the `ghcr.io/odickins/devecho` container (the tag matching this package's version) and links its admin UI from the Aspire dashboard.

## Install

```powershell
dotnet add package DevEcho.Aspire.Hosting
```

Works in .NET 10 and .NET 11 AppHosts (Aspire 17). Everything is in the `Aspire.Hosting` namespace, which AppHosts already import.

## Load mocks

### Ready-made templates

DevEcho ships mocks of common services (Stripe, Twilio, SendGrid, Slack, OpenAI and about 60 more), the same ones the **New from template** picker on the Flows page offers. `DevEchoTemplates` lists them, grouped the same way:

```csharp
var devEcho = builder.AddDevEcho()
    .WithTemplates(DevEchoTemplates.Email.SendGrid, DevEchoTemplates.Sms.Twilio)
    .WithTemplates(DevEchoTemplates.Payments.Stripe.All);   // every Stripe template
```

Every group has `All`, and `DevEchoTemplates.All` is every template. Each template carries its `Id`, `Name`, `Method`, `Path` and `Json`, and `DevEchoTemplateIds` has the ids as constants (`"payments/stripe/create-payment-intent"`), so `.WithTemplates("email/sendgrid")` works too.

The templates were written from each service's public documentation, not tested against the real services, so check they behave the way your client expects.

### Your own flows

Design flows in the admin UI, then on **Flows** press **Select**, pick them and **Export selected**. Save the file next to your AppHost:

```csharp
var devEcho = builder.AddDevEcho()
    .WithFlows("mocks/flows.json");          // relative to the AppHost project
```

The file is read each time the AppHost starts DevEcho. `WithFlowsJson(json)` takes the same format as text.

Templates and files are merged in the order you add them. A flow with the same method and path as an earlier one replaces it, so your file can override a template.

Secrets in an exported file are written as `{{ env.DEVECHO_<FLOW>_<FIELD> }}`. Set them from a secret parameter:

```csharp
var secret = builder.AddParameter("devecho-login-secret", secret: true);
devEcho.WithEnvironment("DEVECHO_LOGIN_SECRET", secret);
```

## Point your apps at DevEcho

`DevEchoResource` has every endpoint as a property:

| Property | What it is |
| --- | --- |
| `HttpEndpoint`, `BaseUrl` | Mocks and the admin UI, such as `http://localhost:5080` |
| `UrlFor("/v3/mail/send")` | A URL below the base URL |
| `AdminUrl`, `AdminApiUrl` | `.../admin` and `.../admin/api` |
| `SmtpEndpoint`, `SmtpHost`, `SmtpPort`, `SmtpUrl` | The SMTP inbox |
| `ProxyEndpoint`, `ProxyUrl` | The debugging HTTP proxy |

They resolve to the right host for whoever reads them: `localhost` for projects, the container name for other containers.

Helpers for the common cases:

```csharp
builder.AddDotnetProject("api", "../Shop.Api/Shop.Api.csproj")
    .WithDevEchoUrl(devEcho, "Stripe__BaseUrl")                 // base URL of a mocked service
    .WithDevEchoUrl(devEcho, "Sms__Endpoint", "/sms/json")      // or a full endpoint URL
    .WithDevEchoSmtp(devEcho)                                    // Smtp__Host and Smtp__Port
    .WithDevEchoProxy(devEcho)                                   // HTTP_PROXY, HTTPS_PROXY, NO_PROXY
    .WaitFor(devEcho);
```

- `WithDevEchoSmtp(devEcho, "Mail__Server", "Mail__Port")` uses your own setting names.
- `WithDevEchoProxy` sends the app's outgoing HTTP and HTTPS through DevEcho, so the calls show on the Traffic page. Calls to `localhost` skip it by default; pass `noProxy: ""` to capture everything. HTTPS passes through untouched unless you switch on decryption on the Traffic page.
- `WithReference(devEcho)` gives Aspire service discovery variables (`services__devecho__http__0`, and the same for `smtp` and `proxy`).

## Mock sign-in

DevEcho also runs pretend identity providers (Entra ID, Auth0, Okta, Keycloak, Google, Cognito, OpenID Connect and SAML). Set up people, groups and app registrations in the AppHost; when an app signs in, DevEcho's sign-in page lets you pick who to be, with no passwords.

```csharp
var web = builder.AddProject<Projects.Shop_Web>("web");

var devEcho = builder.AddDevEcho()
    .WithEntraId(entra => entra
        .WithUser("alex@contoso.onmicrosoft.com", "Alex Admin", u => u.WithGroupMembership("App Admins").WithRoles("Admin"))
        .WithUser("sam@contoso.onmicrosoft.com", "Sam Developer", u => u.WithGroupMembership("Developers").WithClaim("employee_id", "42"))
        .WithApp("web", app => app.WithRedirectUri(web))           // web's https endpoint + /signin-oidc
        .WithApp("api", app => app.WithScopes("access_as_user"))
        .WithApp("worker", app => app.WithAppRoles("Data.Read.All").WithClientSecret(builder.AddParameter("worker-secret", secret: true))));

web.WithDevEchoEntraId(devEcho, app: "web").WaitFor(devEcho);
builder.AddProject<Projects.Shop_Api>("api").WithDevEchoEntraId(devEcho, app: "api");
```

- One method per template: `WithEntraId`, `WithAuth0`, `WithOkta`, `WithKeycloak`, `WithGoogle`, `WithCognito`, `WithOidcProvider`, `WithSamlProvider`. Each is a shortcut for `WithIdentityProvider(template, configure, slug)`, which adds a provider at `/admin/idp/<slug>` (default slug `entra`, `okta`, `keycloak`...). A provider with no `WithUser` calls gets the template's sample people; `WithSampleUsers()` adds them beside yours.
- Groups named in `WithGroupMembership` (or `InGroups`) are created for you; `WithGroup("App Admins", id)` sets a specific id. Users: `WithRoles`, `WithClaim`, `WithEmail`, `WithJobTitle`, `WithId`, `Disabled()`.
- Apps: `WithClientId`, `WithClientSecret` (text or a secret parameter), `WithRedirectUri` (text or another resource's endpoint), `WithIdentifierUri`, `WithScopes`, `WithAppRoles`, `WithAccessTokenVersion(1)`, `WithSaml(entityId, acs)`.
- Provider settings: `WithTenant`, `WithDomain`, `WithTokenLifetime`, `WithGroupClaim("names")`, `WithStrictApps()` (unknown client ids and redirect URIs fail as they would for real), `WithRealIssuer()`, `WithPublicBaseUrl`.
- Tenant ids and client ids are made from the resource and app names, so they're the same on every run. The token issuer is DevEcho's address as the browser sees it, even for apps in containers.

`WithDevEchoEntraId(devEcho, app, provider: "entra", section: "AzureAd")` fills the section Microsoft.Identity.Web reads: `Instance`, `TenantId`, `Domain`, `ClientId`, `ClientSecret`, `RequireHttpsMetadata=false` and `TokenValidationParameters:ValidIssuers` (its own issuer check only reads metadata over HTTPS). APIs need nothing else. Web apps (`AddMicrosoftIdentityWebApp`) also need, in code:

```csharp
builder.Services.Configure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme,
    options => options.RequireHttpsMetadata = false);
```

`WithDevEchoIdentity(devEcho, "keycloak", "web", section: "Authentication")` does the same for any template: `Authority`, `MetadataAddress`, `ClientId`, `ClientSecret`, `Audience` and `RequireHttpsMetadata=false` (for SAML: `MetadataAddress`, `SingleSignOnUrl`, `EntityId`).

Providers can be changed on the Identity page while the AppHost runs; the AppHost's version comes back on the next start, unless `WithSeedMode(DevEchoSeedMode.Add)` and a data volume keep yours.

## Options

```csharp
builder.AddDevEcho(
    name: "devecho",          // other containers reach it by this name
    httpPort: 5080,           // fixed host ports; null (default) picks free ones
    smtpPort: 2525,
    proxyPort: 8888,
    adminPath: "/admin");
```

| Method | What it does |
| --- | --- |
| `WithDataVolume()` | Keeps the database (flows, history, inbox, traffic) in a volume. Without it, each run starts with only the flows you seed. |
| `WithDataBindMount("data")` | The same, in a folder. |
| `WithSeedMode(DevEchoSeedMode.Add)` | With a data volume: keep flows you edited in the UI instead of overwriting them from the seed (the default is `Replace`). |
| `WithFixtures("fixtures")` | Folder Static file steps serve files from. |
| `WithSetting("HistoryRetention", "1.00:00:00")` | Any DevEcho setting (`DevEcho__...`). |
| `WithImageTag("initial-development")` | Another image tag, from the standard Aspire container methods. |

To run DevEcho from source instead of the published image, use Aspire's `WithDockerfile("path/to/DevEcho", "DevEcho.Server/Dockerfile")`.

## Licence

MIT
