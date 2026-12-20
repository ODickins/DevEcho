# DevEcho

A mock HTTP server for development environments. It answers any request on any path, using **flows** you define in the web UI.

- `DevEcho.Server`: ASP.NET Core (.NET 11). Serves the mocks on every path. Everything DevEcho serves for itself lives under the admin path (default `/admin`): the web UI at `/admin/`, its assets, and the admin API at `/admin/api`. Stores flows and history in SQLite via EF Core.
- `DevEcho.Web`: management UI (React, TypeScript, Vite, Radix Themes). `npm run build` writes it to `DevEcho.Server/wwwroot`, which the server serves under the admin path.

No flow can use a path under the admin path. With `RedirectRootToAdmin` on, `/` redirects to the admin UI and no flow can use `/` either.
- `DevEcho.Tests`: xUnit integration tests against the real server in memory.
- `DevEcho.Aspire.Hosting`: the .NET Aspire integration (NuGet package), with its build-time template generator and tests. `samples/` has an example AppHost.

## Run it

With Docker:

```powershell
docker compose up --build
```

- Mocks: http://localhost:5080/your/path
- Admin UI: http://localhost:5080/admin/

Locally:

```powershell
cd DevEcho.Web; npm install; npm run build; cd ..   # builds the UI into DevEcho.Server/wwwroot
dotnet run --project DevEcho.Server                 # mocks on http://localhost:5080, UI on /admin/
dotnet test DevEcho.slnx
```

While working on the UI, `npm run dev` in `DevEcho.Web` gives hot reload on http://localhost:5173 and proxies `/api` to the server's admin API.

## How a request is handled

1. **Flows** match on HTTP method (including `QUERY`, or `ANY`) and a path template such as `/api/sms/{provider}/send` or `/files/{**rest}`. Higher priority flows are tried first.
2. Each flow has **branches**, checked top to bottom. A branch runs when all its **conditions** pass (header, query, route value, JSON body path, form field, raw body, or a Scriban template that renders `true`).
3. Every flow ends with a permanent **Catch-all** branch for everything else. Switch it off to let unmatched requests fall through to the next flow.
4. The branch runs its **processors** in order. The first is always **Response Setup** (status code and headers), which cannot be removed. After that you can add:

   | Group | Processors |
   | --- | --- |
   | Body writer (one per branch) | Scriban body, File download, Proxy to real upstream (can record replies as draft branches), Sequence, Static file (from `FixturesPath`) |
   | Calls | Webhook (reply saved as `vars.<saveAs>`), Send email (SMTP), Callback later (after the response, shown in History linked to its request) |
   | Checks | Validate request (JSON schema / OpenAPI), Auth check (JWT / Basic / API key), Rate limit, CORS, Fault injection |
   | Data | Set variables, Fake data, Stateful store (`store.<name>[key].<field>`, persisted in SQLite), Store transaction |
   | Timing | Delay (with random margin %) |

   A **Store transaction** step with *Begin* locks the stores and reads them fresh; changes are held until a *Commit* or *Rollback* step, or the default chosen at *Begin* when the request ends. No other request can change a store while a transaction holds it, so read-then-increment is safe.
5. If nothing matches, DevEcho returns 404 with the request echoed back as JSON.

Secrets (SMTP passwords, JWT secrets) are encrypted with ASP.NET Data Protection when saved; the keys live in a `keys` folder next to the database.

The flow editor's **Debug** button steps through the branch one processor at a time (`{AdminPath}/api/debug`), shows `vars`, `response`, `request`, `steps` and `store` between steps, lets you edit the state and set breakpoints, and can fake outside calls.

The **Dashboard** reads `{AdminPath}/api/stats?range=1h|24h|7d&flowId=`. The **Guides** are the Markdown files in `docs/guides`, bundled into the UI at build time; add a file with `title` and `group` front matter to add a page.

The flow editor's **Test** button opens an API-client dialog that runs the flow as it is in the editor (unsaved changes included) against a request you build, via `POST {AdminPath}/api/flows/test`. Test runs are not recorded in history.

The editor checks a flow as you leave each field and before saving, via `POST {AdminPath}/api/flows/validate` (same body as saving a flow). It always answers `200` with `{ "valid": bool, "errorMessage": string|null, "errors": { "<field path>": ["message"] } }`, e.g. `"branches[0].processors[2].url"`. Save, Test, Debug and import run the same checks and answer `400` with the same `errors` and `errorMessage`. Each processor has its own validator in `DevEcho.Server/Processing/Validation/Validators`; see the *How we check a flow* guide.

Every request is recorded in **history** (request, response, which flow and branch, each processor step). A background worker deletes entries older than the retention period.

### Templates

Templates use [Scriban](https://github.com/scriban/scriban). Available values:

| Name | Meaning |
| --- | --- |
| `request.method`, `request.path`, `request.query.x`, `request.route.x` | Request line |
| `request.headers["x-apikey"]` | Headers (lower-case names) |
| `request.body`, `request.json.x`, `request.form.x` | Body as text, parsed JSON, form fields |
| `response.status_code`, `response.headers`, `response.body` | The response so far |
| `previous.body`, `previous.json.x`, `previous.status_code`, `previous.type` | Output of the processor before this one, so templates can chain |
| `steps[i]` | Outputs of all earlier processors |
| `flow.name`, `branch.name`, `vars.x` | Context, and values shared between processors |
| `guid`, `to_json x`, `parse_json s` | Helpers, plus all Scriban built-ins (`date.now`, `string.upcase`, ...) |

## Flow templates

**New from template** on the Flows page adds a ready-made mock of a common service: SendGrid, Twilio, Stripe, Auth0, OpenAI, DVLA, postcodes.io and about 60 more. Each one checks auth and required fields and answers with the service's own error bodies, not just a 200. Every template is also a single file in [`seeds/`](seeds), so you can import one by hand. See the "Flow templates" guide (docs/guides/17-flow-templates.md).

> These templates were written by an AI from each service's public docs. They haven't been confirmed as exact, because we don't have access to the real services to check them. Treat them as a close starting point, and tell us (or send a fix) when one differs.

## .NET Aspire

The `DevEcho.Aspire.Hosting` package runs DevEcho from an Aspire AppHost:

```csharp
var builder = DistributedApplication.CreateBuilder(args);

var devEcho = builder.AddDevEcho()
    .WithTemplates(DevEchoTemplates.Sms.Twilio, DevEchoTemplates.Email.SendGrid)
    .WithFlows("mocks/flows.json");

builder.AddDotnetProject("api", "../Shop.Api/Shop.Api.csproj")
    .WithDevEchoUrl(devEcho, "Twilio__BaseUrl")
    .WithDevEchoSmtp(devEcho)
    .WithDevEchoProxy(devEcho)
    .WaitFor(devEcho);

builder.Build().Run();
```

`DevEchoTemplates` is generated from `seeds/` when the package builds, so every flow template is a typed property. The mock, SMTP and proxy endpoints are on `devEcho.Resource`. See the [package readme](DevEcho.Aspire.Hosting/README.md) and the "Seed flows and use with Aspire" guide (docs/guides/02-seed-and-aspire.md).

## Mock sign-in (Identity page)

The **Identity** page runs pretend identity providers for development: Microsoft Entra ID, Auth0, Okta, Keycloak, Google, Amazon Cognito, plain OpenID Connect and plain SAML 2.0. Set up people, groups and app registrations; when your app signs in, our sign-in page lets you pick who to be (no passwords), shows the groups, roles and claims we'll return, and signs you in. Entra ID is modelled closely: v1 and v2 endpoints, tenant aliases, `oid`/`tid`/pairwise `sub`, group ids, app roles, client credentials, on-behalf-of, Graph-shaped tokens and AADSTS errors. Providers answer at `/admin/idp/<slug>`, sign tokens and SAML responses with their own keys, and can be loaded at startup from `DevEcho__IdentitySeedFile` or set up from Aspire with `WithIdentityProvider(...)` and `WithDevEchoEntraId(...)`. Like the flow templates, they follow the public docs and aren't checked against the real services. The guide `03-identity.md` has the app settings (Microsoft.Identity.Web needs `RequireHttpsMetadata: false` and `TokenValidationParameters:ValidIssuers` over plain HTTP). Providers have their own `IdentityDbContext` (same SQLite file, migrations in `DevEcho.Server/Identity/Migrations`, history table `__IdentityMigrationsHistory`).

## Configuration

Set in `appsettings.json` under `DevEcho`, or as environment variables such as `DevEcho__AdminPath`.

| Setting | Default | Meaning |
| --- | --- | --- |
| `AdminPath` | `/admin` | The web UI is at `{AdminPath}/` and its API at `{AdminPath}/api`. Paths under it are never mocked. |
| `RedirectRootToAdmin` | `true` | Redirects `/` to the admin UI. While on, flows can't use `/`; set it to `false` to mock `/`. |
| `UiPath` | `wwwroot` | Folder with the built web UI |
| `FixturesPath` | `fixtures` (`/data/fixtures` in Docker) | Folder the Static file processor serves from |
| `DatabasePath` | `data/devecho.db` (`/data/devecho.db` in Docker) | SQLite file |
| `HistoryRetention` | `7.00:00:00` | How long history is kept. `00:00:00` keeps it forever. |
| `HistoryCleanupInterval` | `01:00:00` | How often the cleanup worker runs |
| `MaxCapturedBodyLength` | `1048576` | Bytes of each request and response body kept in history (raw bytes, so files and binary bodies can be downloaded later). Longer bodies are truncated |
| `DiagnosticHeaders` | `true` | Adds `X-DevEcho-Flow`, `X-DevEcho-Branch` and `X-DevEcho-Error` to responses |
| `CorsOrigins` | none | Origins allowed to call the admin API directly from a browser, or `*` |
| `SeedFile` | none | JSON file of flows (the format Export makes) added at every start. See the "Seed flows and use with Aspire" guide (docs/guides/02-seed-and-aspire.md). |
| `SeedMode` | `add` | `add` leaves flows whose method and path already exist alone (UI edits survive restarts); `replace` overwrites them with the file's version. |
| `TemplatesPath` | `seeds` (`/app/seeds` in Docker) | Folder the "New from template" picker lists. Sub-folders are categories; each `*.json` file is one flow. |

## SMTP inbox

We also run an SMTP server on a second port (2525) that accepts any mail from anyone, with no sign-in, and shows it on the **Inbox** page (like smtp4dev). Point your app's mail settings at `localhost:2525`. STARTTLS is offered but optional: clients that ask for it upgrade, others stay plain. Without a configured certificate we create a DevEcho Development CA on first start (`devecho-ca.pfx`, next to the database, so in the `/data` volume in Docker) and use it to issue the SMTP certificate (`smtp-certificate.pfx`). The certificate is issued again from the same CA when `PublicHost` changes or it nears expiry. Developers trust the CA once: download it from Connection settings on the Inbox page or `/admin/api/mail/ca.crt`. The Inbox guide has the commands for Windows, macOS and Linux. A Send email step can also deliver straight to the Inbox. The inbox has its own `MailDbContext` (same SQLite file, migrations in `DevEcho.Server/Mail/Migrations`, history table `__MailMigrationsHistory`). Settings live under `DevEcho:Smtp`:

| Setting | Default | Meaning |
| --- | --- | --- |
| `Smtp:Enabled` | `true` | Runs the SMTP listener |
| `Smtp:Port` | `2525` | Port we accept mail on (map it in Docker) |
| `Smtp:Retention` | `7.00:00:00` | How long mail is kept. `00:00:00` keeps it forever. Cleaned up on `HistoryCleanupInterval` |
| `Smtp:MaxMessageSize` | `26214400` | Largest message accepted, in bytes |
| `Smtp:PublicHost` | none | Host name or IP apps use to reach us (a Kubernetes LoadBalancer, say). Shown in the UI and added to our certificate |
| `Smtp:PublicPort` | `Smtp:Port` | Port apps connect to, when it differs from the one we listen on |
| `Smtp:StartTls` | `true` | Offers STARTTLS (optional for clients) |
| `Smtp:CertificatePath` | none | Your own certificate: a `.pfx`/`.p12`, or a PEM certificate with `Smtp:CertificateKeyPath`. Empty: one issued by our development CA |
| `Smtp:CertificateKeyPath` | none | PEM private key for a PEM certificate |
| `Smtp:CertificatePassword` | none | Password for the `.pfx`, or for an encrypted PEM key |

## HTTP proxy (Traffic page)

We also run a debugging forward proxy on port 8888, like Fiddler. Set an app's `HTTP_PROXY` and `HTTPS_PROXY` to `http://localhost:8888` and every call it makes shows up live on the **Traffic** page: headers, bodies (gzip/deflate/br decoded), timings, WebSocket frames and server-sent events, filtered by host, source IP or destination IP. Calls can be replayed, copied as cURL or PowerShell, or turned into a mock flow. HTTPS is passed through untouched (we record host, timing and bytes only) until someone presses **Decrypt HTTPS** on the Traffic page; that closes the tunnels already open (so apps reconnect) and decrypts connections for the chosen number of minutes, with per-host certificates issued from the same DevEcho Development CA the SMTP inbox uses, then turns itself off. Decryption is always off after a restart. The guide `03-http-proxy.md` has copy-paste examples for C#, PowerShell, curl, Node, Python, Java, PHP, Go, Ruby and Rust. The proxy has its own `TrafficDbContext` (same SQLite file, migrations in `DevEcho.Server/Traffic/Migrations`, history table `__TrafficMigrationsHistory`). Settings live under `DevEcho:HttpProxy`:

| Setting | Default | Meaning |
| --- | --- | --- |
| `HttpProxy:Enabled` | `true` | Runs the proxy listener |
| `HttpProxy:Port` | `8888` | Port we accept proxy connections on (map it in Docker) |
| `HttpProxy:PublicHost` | none | Host name or IP apps use to reach the proxy (a Kubernetes LoadBalancer, say). Shown in the UI |
| `HttpProxy:PublicPort` | `HttpProxy:Port` | Port apps connect to, when it differs from the one we listen on |
| `HttpProxy:Retention` | `7.00:00:00` | How long recorded traffic is kept. Cleaned up on `HistoryCleanupInterval` |
| `HttpProxy:MaxCapturedBodyLength` | `1048576` | Bodies larger than this are cut short in what we record (never on the wire) |
| `HttpProxy:DefaultDecryptMinutes` / `MaxDecryptMinutes` | `15` / `480` | What the Decrypt HTTPS control offers |
| `HttpProxy:IncludeHosts` / `ExcludeHosts` | empty | Hosts to record or never record (`*.example.com` allowed). The Traffic page's Hosts dialog saves its own lists, which win |
| `HttpProxy:IgnoreUpstreamCertificateErrors` | `false` | While decrypting, accept any certificate from the real server |

## Adding a processor

Implement `Processor<TSettings>` (or `IProcessor`), describe its settings with `ProcessorField`s, and register it in `Program.cs`:

```csharp
builder.Services.AddSingleton<IProcessor, MyProcessor>();
```

The web UI builds the settings form from the field list, so no UI change is needed.

## Database changes

```powershell
dotnet tool install --global dotnet-ef
dotnet ef migrations add <Name> --project DevEcho.Server --output-dir Data/Migrations
```

Migrations are applied on start-up.
