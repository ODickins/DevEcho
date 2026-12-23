---
title: Mock sign-in (Identity)
group: Getting started
---
# Mock sign-in (Identity)

The **Identity** page runs pretend identity providers: Microsoft Entra ID, Auth0, Okta, Keycloak, Google, Amazon Cognito, a plain OpenID Connect provider and a plain SAML 2.0 provider. Your app signs in through one exactly as it would through the real thing, but nobody types a password: our sign-in page lists the people you set up, you pick one, see the groups, roles and claims we'll hand back, and press **Sign in**.

> Like the flow templates, the providers were written from the public documentation of each service. They behave like the real ones as far as we know, but we can't check them against the live services, so treat them as a development aid, not a certification.

## Add a provider

On **Identity**, press **New provider** and pick a template. Leave **Start with sample users** on to get four people to try straight away (Alex Admin, Sam Developer, Riley Reader and Casey Blocked, who is disabled so you can see a refused sign-in), their groups and a few app registrations.

Each provider answers at `/admin/idp/<slug>`, for example `/admin/idp/entra`. The **Connect your app** tab lists every value your app needs (authority, tenant, client ids, metadata URLs) with copy buttons and ready-made snippets.

## People, groups and apps

- **Users**: username (an email or UPN), display name, job title, groups, app roles and any extra claims. Values that look like JSON (numbers, `true`, arrays) go into tokens as JSON.
- **Groups**: a name and an id. Entra ID sends group ids in the `groups` claim by default, the others send names; **Settings** changes that.
- **Apps**: one per app registration. A client id, an optional secret (without one we accept any secret, or none), redirect URIs (without any we accept every redirect), and for APIs an identifier URI, scopes and app roles. SAML apps have an entity id and an ACS URL.

With **Accept unknown apps** on (the default), any client id signs in, so apps work before you add them. Switch it off to get the real provider's errors for unknown clients and redirect URIs.

## Signing in

When your app sends someone to the provider, we show the sign-in page: pick a person from the list, check the preview tabs (ID token, access token, user info, or the SAML attributes), and press **Sign in** (or Enter). **Remember who I picked** makes silent sign-in (`prompt=none`) pick the same person next time, so token renewal works the way it does for real.

**Try sign-in** on a provider's page runs the whole round trip in DevEcho, as any of its apps, and shows the tokens we issued. The **Activity** tab lists every sign-in, token and error.

## Protect a mock with a sign-in

Your flows can demand a token from one of these providers: add an **Identity check** step (Checks) to a branch, pick the provider and click the groups, roles or scopes the caller must have. Callers without a token get 401, callers without the right group or role get 403, as a real API behind Entra ID would answer. The Checks guide has the details.

## Microsoft Entra ID

The Entra ID template covers what apps built on Microsoft.Identity.Web, MSAL and plain OpenID Connect rely on:

- v2 and v1 endpoints under `/{tenant}/`, where the tenant is the tenant id, its domain, `common`, `organizations` or `consumers`.
- `oid`, `tid`, pairwise `sub`, `preferred_username`, `groups` (ids), `roles`, `scp`, `azp`, `ver`, `uti`, `aio`, `rh` and `sid` claims. v1 tokens carry `appid`, `upn` and `unique_name`.
- Authorization code (with PKCE), refresh token, client credentials (`/.default` scopes, app roles in `roles`), on-behalf-of, and password grants (the password is ignored). Graph scopes give Graph-shaped tokens.
- Errors in Entra's shape, with `AADSTS` codes, so error handling can be tested.

We run over plain HTTP, so apps need two settings. Microsoft.Identity.Web reads both from the `AzureAd` section for APIs:

```json
{
  "AzureAd": {
    "Instance": "http://localhost:5080/admin/idp/entra/",
    "TenantId": "<tenant id from Connect your app>",
    "ClientId": "<app's client id>",
    "RequireHttpsMetadata": false,
    "TokenValidationParameters": {
      "ValidIssuers": [
        "http://localhost:5080/admin/idp/entra/<tenant id>/v2.0",
        "http://localhost:5080/admin/idp/entra/<tenant id>/"
      ]
    }
  }
}
```

`ValidIssuers` matters: Microsoft.Identity.Web checks the issuer against Entra's metadata, which it only fetches over HTTPS, but an issuer listed here passes first. A web app (`AddMicrosoftIdentityWebApp`) doesn't take `RequireHttpsMetadata` from the section, so also set it in code:

```csharp
builder.Services.Configure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme,
    options => options.RequireHttpsMetadata = false);
```

Don't set `Audience` for an API: Microsoft.Identity.Web then accepts both the client id (v2 tokens) and `api://<client id>` (v1 tokens), as with the real Entra ID.

MSAL insists on HTTPS authorities. For MSAL clients, put DevEcho behind HTTPS, or switch on **Use the real Entra issuer** in Settings for libraries that only accept `login.microsoftonline.com` issuers.

## SAML

SAML providers (Entra ID, Keycloak and the plain SAML template) publish metadata at `.../saml/metadata` (Entra ID: `.../federationmetadata/2007-06/federationmetadata.xml`), take AuthnRequests by HTTP-Redirect or POST, and post a signed response to the app's ACS URL. The signing certificate is on **Connect your app**. Logout requests sign the person out and forget the remembered user.

## Docker and other hosts

Tokens carry the address the browser used as their issuer. When apps call DevEcho by another name (another container calling `http://devecho:8080`), set **Public address** in Settings to the browser's address, for example `http://localhost:5080`, so issuers match. Token, key and user info calls still work on any host.

## Export and import

On the Identity page, choose **Select**, pick providers (or **Select all**) and choose **Export selected**. To export one, right-click its row, or use **Export** at the bottom of its Settings tab. **Import** reads the file back, here or on another server. An imported provider is always a new one: if its address name is taken, it gets a number, such as `entra-2`.

The file holds everything about the providers, with two things to know:

- **Client secrets are in it as plain text**, so that apps keep working against a copy. Check the file before you share or commit it.
- **Signing keys are not in it.** A copy makes its own, so tokens signed by the original don't validate against it.

Scripts can use `POST /admin/api/identity/providers/export` with `{ "ids": [...] }` (`{}` for all of them), and post the result to `/admin/api/identity/providers/import`.

## Load providers at startup

Export providers from the Identity page (or write the file by hand) and point `DevEcho__IdentitySeedFile` at it. `DevEcho__SeedMode` works as for flows: `replace` loads the file's version on every start (keeping each provider's signing key, so old tokens still validate), `add` only adds providers that aren't there yet.

```json
[
  {
    "name": "Contoso",
    "slug": "entra",
    "template": "entra-id",
    "config": {
      "settings": { "tenant": "11111111-2222-3333-4444-555555555555", "domain": "contoso.onmicrosoft.com" },
      "users": [
        { "username": "alex@contoso.onmicrosoft.com", "displayName": "Alex Admin", "groups": ["App Admins"], "roles": ["Admin"] }
      ],
      "groups": [ { "name": "App Admins" } ],
      "apps": [ { "clientId": "22222222-0000-0000-0000-000000000001", "name": "Web" } ]
    }
  }
]
```

People and groups may use names instead of ids; ids we fill in are made from the slug and name, so they're the same on every start. `"sampleUsers": true` adds the template's sample people as well.

## From a .NET Aspire AppHost

The `DevEcho.Aspire.Hosting` package sets up providers in code and points your apps at them:

```csharp
var web = builder.AddProject<Projects.Shop_Web>("web");

var devEcho = builder.AddDevEcho()
    .WithEntraId(entra => entra
        .WithUser("alex@contoso.onmicrosoft.com", "Alex Admin", u => u.WithGroupMembership("App Admins").WithRoles("Admin"))
        .WithUser("sam@contoso.onmicrosoft.com", "Sam Developer", u => u.WithGroupMembership("Developers"))
        .WithApp("web", app => app.WithRedirectUri(web))           // https endpoint + /signin-oidc
        .WithApp("api", app => app.WithScopes("access_as_user")));

web.WithDevEchoEntraId(devEcho, app: "web").WaitFor(devEcho);
builder.AddProject<Projects.Shop_Api>("api").WithDevEchoEntraId(devEcho, app: "api");
```

`WithDevEchoEntraId` fills the `AzureAd` section (Instance, TenantId, Domain, ClientId, ClientSecret, RequireHttpsMetadata and ValidIssuers). For the other templates, `WithDevEchoIdentity(devEcho, "keycloak", "web")` fills an `Authentication` section (Authority, MetadataAddress, ClientId, ClientSecret, Audience, RequireHttpsMetadata) to bind to `OpenIdConnectOptions` or `JwtBearerOptions`. Tenant ids and client ids are made from the names, so they stay the same between runs.
