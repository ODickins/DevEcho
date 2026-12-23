<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/brand/devecho-logo-dark.svg">
    <img alt="DevEcho" src="docs/brand/devecho-logo.svg" width="320">
  </picture>
</p>

<p align="center">
  A mock HTTP server, SMTP inbox and debugging proxy for development environments, with a web UI.
</p>

<p align="center">
  <a href="https://github.com/ODickins/DevEcho/actions/workflows/ci.yml"><img alt="CI" src="https://github.com/ODickins/DevEcho/actions/workflows/ci.yml/badge.svg"></a>
  <a href="LICENSE"><img alt="MIT licence" src="https://img.shields.io/badge/licence-MIT-3e63dd"></a>
</p>

> [!NOTE]
> DevEcho is an experiment. I wanted to try out Claude's project mode, so I used it to build a tool I'd actually use: something to test things against quickly, with a nice UI. It works well for me, but treat it as a development tool, not production software.

## Try it in one line

```powershell
docker run --rm -p 127.0.0.1:5080:8080 -p 127.0.0.1:2525:2525 -p 127.0.0.1:8888:8888 -v devecho-data:/data ghcr.io/odickins/devecho:latest
```

Then open http://localhost:5080/admin/, add a flow, and call it on http://localhost:5080/your/path. Mail sent to `localhost:2525` shows up on the Inbox page, and calls made through the proxy at `http://localhost:8888` show up on the Traffic page. The same line works in PowerShell, bash and cmd. The `devecho-data` volume keeps your flows, history and mail between runs; `docker volume rm devecho-data` starts afresh.

The same, locked down the way the Helm chart runs it (read-only root filesystem, no capabilities, no privilege escalation):

```powershell
docker run --rm --read-only --tmpfs /tmp --cap-drop ALL --security-opt no-new-privileges -p 127.0.0.1:5080:8080 -p 127.0.0.1:2525:2525 -p 127.0.0.1:8888:8888 -v devecho-data:/data ghcr.io/odickins/devecho:latest
```

The ports are published on `127.0.0.1` only, because the admin UI has no sign-in and the proxy forwards anything. To reach DevEcho from other machines, drop the `127.0.0.1:` parts and add the host name you'll use with `-e DevEcho__AdminHosts__0=devecho.example.test` (the admin UI only answers host names it knows; see [Running](docs/guides/02-running.md)). `docker-compose.yml` publishes the same way.

Images are built for `linux/amd64` and `linux/arm64` and published to `ghcr.io/odickins/devecho`:

| Tag | What it is |
| --- | --- |
| `latest` | The newest build of `main` |
| `1.2.3`, `1.2`, `1` | Releases (git tags `v1.2.3`) |
| `<branch>`, e.g. `main` | The newest build of a branch |
| `sha-<commit>` | One exact commit |

## Screenshots

| | |
| --- | --- |
| ![Dashboard](docs/screenshots/dashboard.png) | ![Flows](docs/screenshots/flows.png) |
| **Dashboard**: requests, response times, mail and proxy traffic | **Flows**: every mock, by method and path |
| ![Flow editor](docs/screenshots/flow-editor.png) | ![History](docs/screenshots/history.png) |
| **Flow editor**: branches with conditions, processors as steps | **History**: every request we answered, and which branch answered it |
| ![Inbox](docs/screenshots/inbox.png) | ![Traffic](docs/screenshots/traffic.png) |
| **Inbox**: mail caught by the SMTP listener | **Traffic**: calls made through the debugging proxy |

## What's in the repository


- `DevEcho.Server`: ASP.NET Core (.NET 11). Serves the mocks on every path. Everything DevEcho serves for itself lives under the admin path (default `/admin`): the web UI at `/admin/`, its assets, and the admin API at `/admin/api`. Stores flows and history in SQLite via EF Core.
- `DevEcho.Web`: management UI (React, TypeScript, Vite, Radix Themes). `npm run build` writes it to `DevEcho.Server/wwwroot`, which the server serves under the admin path.

No flow can use a path under the admin path. With `RedirectRootToAdmin` on, `/` redirects to the admin UI and no flow can use `/` either.
- `DevEcho.Tests`: xUnit integration tests against the real server in memory.
- `DevEcho.Aspire.Hosting`: the .NET Aspire integration (NuGet package), with its build-time template generator and tests. `samples/` has an example AppHost.
- `DevEcho.Testing`: the client for automated .NET tests (NuGet package) and its tests. `samples/DevEcho.Sample.Tests` shows it in use.

## Run it from source

With Docker (builds the image from this repository):

```powershell
docker compose up --build
```

- Mocks: http://localhost:5080/your/path
- Admin UI: http://localhost:5080/admin/

Locally (needs the .NET 11 SDK and Node 22.22 or later):

```powershell
cd DevEcho.Web; npm install; npm run build; cd ..   # builds the UI into DevEcho.Server/wwwroot
dotnet run --project DevEcho.Server                 # mocks on http://localhost:5080, UI on /admin/
dotnet test DevEcho.slnx
```

While working on the UI, `npm run dev` in `DevEcho.Web` gives hot reload on http://localhost:5173 and proxies `/api` to the server's admin API.

## With AI coding agents

[docs/AI-GUIDE.md](docs/AI-GUIDE.md) teaches an AI coding agent to write flows as seed JSON, validate them, and wire DevEcho into a .NET Aspire AppHost as a stand-in for upstream APIs and mail servers. It includes a worked example ([docs/examples/aspire-payments-mock](docs/examples/aspire-payments-mock)) and example prompts.

## How a request is handled

1. **Flows** match on HTTP method (including `QUERY`, or `ANY`) and a path template such as `/api/sms/{provider}/send` or `/files/{**rest}`. Higher priority flows are tried first. A caller can ask for one group with the `X-DevEcho-Group-Name` header, or for one flow with `X-DevEcho-Flow-Id`; then no other flow answers.
2. Each flow has **branches**, checked top to bottom. A branch runs when all its **conditions** pass (header, query, route value, JSON body path, form field, raw body, or a Scriban template that renders `true`).
3. Every flow ends with a permanent **Catch-all** branch for everything else. Switch it off to let unmatched requests fall through to the next flow.
4. The branch runs its **processors** in order. The first is always **Response Setup** (status code and headers), which cannot be removed. After that you can add:

   | Group | Processors |
   | --- | --- |
   | Body writer (one per branch) | Scriban body, File download, Proxy to real upstream (can record replies as draft branches), Sequence, Static file (from `FixturesPath`) |
   | Calls | Call flow (runs another flow's steps, so an auth check or error body lives in one place), Webhook (reply saved as `vars.<saveAs>`), Send email (SMTP), Post to inbox (fake SMS, push or any event), Publish message (RabbitMQ, Kafka, Azure Service Bus, Amazon SQS, or our Inbox), Callback later (after the response, shown in History linked to its request) |
   | Checks | Validate request (JSON schema / OpenAPI), Check response (flags mocks that drift from the OpenAPI spec), Auth check (JWT / Basic / API key), Rate limit, CORS, Fault injection |
   | Data | Set variables, Fake data, Stateful store (`store.<name>[key].<field>`, persisted in SQLite), Store transaction |
   | Timing | Delay (with random margin %) |

   A **Store transaction** step with *Begin* locks the stores and reads them fresh; changes are held until a *Commit* or *Rollback* step, or the default chosen at *Begin* when the request ends. No other request can change a store while a transaction holds it, so read-then-increment is safe. The **Stores** page (`{AdminPath}/api/stores`) shows what every store holds and lets you add, change and delete entries; those changes wait for an open transaction too.
5. If nothing matches, DevEcho returns 404 with the request echoed back as JSON.

Secrets (SMTP passwords, JWT secrets) are encrypted with ASP.NET Data Protection when saved; the keys live in a `keys` folder next to the database.

The flow editor's **Debug** button steps through the branch one processor at a time (`{AdminPath}/api/debug`), shows `vars`, `response`, `request`, `steps` and `store` and each step's settings between steps, lets you edit the state and set breakpoints, and can fake outside calls. Otherwise it behaves like a real request too, and is recorded once the last step has run.

The **Dashboard** reads `{AdminPath}/api/stats?range=1h|24h|7d&flowId=`. The **Guides** are the Markdown files in `docs/guides`, bundled into the UI at build time; add a file with `title` and `group` front matter to add a page. Worked examples ("how do I…?") go in the `Usage examples` group: add a file named like `20-example-inject-fake-data.md`, and nothing else needs to change.

The flow editor's **Test** button opens an API-client dialog that sends a request you build through the same path as a real one, with the flow as it is in the editor (unsaved changes included), via `POST {AdminPath}/api/flows/test`. Outside calls go out, and it is recorded in history like any other request.

The editor checks a flow as you leave each field and before saving, via `POST {AdminPath}/api/flows/validate` (same body as saving a flow). It always answers `200` with `{ "valid": bool, "errorMessage": string|null, "errors": { "<field path>": ["message"] } }`, e.g. `"branches[0].processors[2].url"`. Save, Test, Debug and import run the same checks and answer `400` with the same `errors` and `errorMessage`. Each processor has its own validator in `DevEcho.Server/Processing/Validation/Validators`; see the *How we check a flow* guide.

Every request is recorded in **history** (request, response, which flow and branch, each processor step). A background worker deletes entries older than the retention period. **Create flow from this** turns a recorded request into a flow, above all one that nothing matched yet; secrets in the request are left out of it.

### Templates

Templates use [Scriban](https://github.com/scriban/scriban). Available values:

| Name | Meaning |
| --- | --- |
| `request.method`, `request.path`, `request.query.x`, `request.route.x` | Request line |
| `request.headers["x-apikey"]` | Headers (lower-case names) |
| `request.body`, `request.json.x`, `request.form.x` | Body as text, parsed JSON, form fields |
| `request.xml.Root.x`, `request.soap.body.x`, `request.soap.operation` | Body parsed as XML (namespaces dropped), and the SOAP operation when it's an envelope |
| `response.status_code`, `response.headers`, `response.body` | The response so far |
| `previous.body`, `previous.json.x`, `previous.status_code`, `previous.type` | Output of the processor before this one, so templates can chain |
| `steps[i]` | Outputs of all earlier processors |
| `flow.name`, `branch.name`, `vars.x` | Context, and values shared between processors |
| `guid`, `to_json x`, `parse_json s`, `x \| remove_whitespace`, `x \| trim` | Helpers, plus all Scriban built-ins (`date.now`, `string.upcase`, ...) |
| `x \| xml.escape`, `to_xml x "Root"`, `parse_xml s`, `xml.xpath s "//a"`, `soap.envelope s`, `soap.fault "msg"` | XML and SOAP helpers. See the "XML and SOAP" guide (docs/guides/18-xml-and-soap.md) |

## Import an OpenAPI spec

**Import**, **OpenAPI spec** on the Flows page reads a Swagger 2.0 or OpenAPI 3.x spec (a file or an address, JSON or YAML), shows its endpoints in a tree, and makes a flow for each one you tick. The flows take any request and answer with fake data in the shape the spec describes, after 80 ms give or take 25%. Send `Prefer: code=404` to get one of the spec's other answers. See the "Import an OpenAPI spec" guide (docs/guides/19-openapi-import.md).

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

## In automated tests

The `DevEcho.Testing` package checks what your app did, from any .NET test framework:

```csharp
using DevEcho.Testing;

using var devEcho = new DevEchoClient("http://localhost:5080");
await devEcho.ResetAsync();                                         // a clean slate; flows stay

// ... run your app ...

await devEcho.VerifyCalledAsync("send-sms", times: 1);              // an Expectations step
var email = await devEcho.WaitForEmailAsync(recipient: "sam@example.com", subject: "Receipt");
```

It also reads messages, stores and history, and loads flows. See the [package readme](DevEcho.Testing/README.md) and the "Automated tests" guide (docs/guides/06-automated-tests.md).

## Mock sign-in (Identity page)

The **Identity** page runs pretend identity providers for development: Microsoft Entra ID, Auth0, Okta, Keycloak, Google, Amazon Cognito, plain OpenID Connect and plain SAML 2.0. Set up people, groups and app registrations; when your app signs in, our sign-in page lets you pick who to be (no passwords), shows the groups, roles and claims we'll return, and signs you in. Entra ID is modelled closely: v1 and v2 endpoints, tenant aliases, `oid`/`tid`/pairwise `sub`, group ids, app roles, client credentials, on-behalf-of, Graph-shaped tokens and AADSTS errors. Providers answer at `/admin/idp/<slug>`, sign tokens and SAML responses with their own keys, and can be loaded at startup from `DevEcho__IdentitySeedFile` or set up from Aspire with `WithIdentityProvider(...)` and `WithDevEchoEntraId(...)`. Like the flow templates, they follow the public docs and aren't checked against the real services. The guide `03-identity.md` has the app settings (Microsoft.Identity.Web needs `RequireHttpsMetadata: false` and `TokenValidationParameters:ValidIssuers` over plain HTTP). Providers have their own `IdentityDbContext` (same SQLite file, migrations in `DevEcho.Server/Identity/Migrations`, history table `__IdentityMigrationsHistory`).

## AI prompts

DevEcho is open source, so an AI coding agent (Claude Code, GitHub Copilot, Cursor and the like) can read this repository and learn how to write flows and wire DevEcho into your .NET Aspire AppHost by itself. Open your own solution in the agent, then paste one of the prompts below. The agent looks through your code first, asks you what to mock, and only then makes changes.

### Mock a service in your Aspire app

Use this one for anything your app calls: a payments provider, an SMS or email API, a partner API, or your sign-in provider.

```text
I want to use DevEcho (https://github.com/ODickins/DevEcho) to mock services my app depends on, running inside our .NET Aspire AppHost for local development and tests.

1. Learn DevEcho first. Read these from the repository's main branch:
   - README.md
   - docs/AI-GUIDE.md (flow JSON, the rules every flow must follow, validation, Aspire wiring, common mistakes)
   - DevEcho.Aspire.Hosting/README.md (AddDevEcho, WithTemplates, WithFlows, WithDevEchoUrl, WithDevEchoSmtp, WithDevEchoProxy)
   - seeds/ (ready-made mocks of about 65 services; each folder is a template group)
   - docs/guides/ for anything else you need, such as 03-identity.md for mock identity providers and 16-protocols.md for GraphQL, gRPC and WebSocket
   Read the source in DevEcho.Server when the docs don't answer something. Don't guess at settings.

2. Look through my solution. Find the AppHost (if there isn't one, tell me and offer to add one). List every outside dependency you can see: HTTP clients and the config keys holding their base URLs, SDKs for third-party services, SMTP settings, and how sign-in and API auth are configured (authority, issuer, audience, client id).

3. Stop and ask me before you change anything:
   - Which of those dependencies should DevEcho mock? Show me the list you found, and say which ones already have a template in seeds/.
   - If sign-in or API auth is involved: which identity provider should we mock (Auth0, Microsoft Entra ID, Okta, Keycloak, a generic OpenID Connect server, or something else)? Which flows do we need (user sign-in with authorization code and PKCE, client credentials between services, password grant in tests)? Which test user (or users) should we sign in as, with which claims, roles and scopes?
   - Which scenarios matter for each mock (happy path, validation errors, 401/403, 404, 409, 429, timeouts, slow replies, retries), and how should tests trigger each one (I suggest an X-Mock-Scenario header)?
   - Should DevEcho also catch our outgoing email (SMTP inbox) or outgoing traffic (debugging proxy)?
   Wait for my answers.

4. Implement it:
   - Add the DevEcho.Aspire.Hosting package to the AppHost and call builder.AddDevEcho().
   - Use WithTemplates for anything seeds/ already covers. For everything else, write flows as seed JSON in a mocks/ folder next to the AppHost and load them with WithFlows. Follow the AI guide's rules: Response Setup first, one body writer per branch, a Catch-all branch on every flow, error bodies that match the real service.
   - For identity, use a mock identity provider (WithIdentityProvider with the matching template: Entra ID, Auth0, Okta, Keycloak, Google, Cognito, OIDC or SAML), with the users, groups, roles, claims and app registrations my app expects, and point apps at it with WithDevEchoEntraId or WithDevEchoIdentity, so tokens validate the same way they would against the real provider.
   - Point each service at DevEcho from the AppHost (WithDevEchoUrl, WithDevEchoSmtp, WithDevEchoProxy) using the config keys the services already read. Change service code only if there is no other way, and tell me why.
   - Keep secrets out of source: use Aspire secret parameters for anything secret.
   - This is for development and tests only. Don't change production config.

5. Check your work:
   - Validate every flow against a running DevEcho (POST /admin/api/flows/validate, as the AI guide shows) and fix everything it reports.
   - Build the AppHost. If you can run it, call each mocked endpoint once per scenario and confirm the reply.

6. When you're done, tell me: what is mocked, which file holds each mock, a table of scenarios and how to trigger each one, and where to watch it work in the DevEcho admin UI (History for requests, Inbox for email, Traffic for the proxy).
```

### Mock sign-in only

A shorter version when all you need is a pretend identity provider.

```text
Using DevEcho (https://github.com/ODickins/DevEcho), replace our identity provider with a mock in our .NET Aspire AppHost for local development.

First read README.md, docs/AI-GUIDE.md, DevEcho.Aspire.Hosting/README.md, docs/guides/03-identity.md (mock identity providers) in that repository, plus DevEcho.Server source where the docs fall short.

Then look at how my apps sign users in and validate tokens (authority, issuer, audience, client ids, scopes, the claims and roles the code reads), and ask me:
- Which identity provider are we mocking (Auth0, Microsoft Entra ID, Okta, Keycloak, a generic OpenID Connect server, or another)?
- Which flows we need: user sign-in (authorization code with PKCE), client credentials between services, or password grant for tests.
- Which test user (or users) to sign in as, and with which claims, roles and scopes.
Wait for my answers.

Then add DevEcho to the AppHost with the DevEcho.Aspire.Hosting package, add a mock identity provider with WithIdentityProvider (the template matching our real provider, our test users with their groups, roles and claims, and an app registration per client), and point each app's auth settings at it with WithDevEchoEntraId or WithDevEchoIdentity. Build the AppHost, and tell me how to sign in (and switch user, if there is more than one) and how to get a token for each client.
```

The more you tell the agent up front (which service, where its contract lives, which scenarios), the fewer questions it asks. [docs/AI-GUIDE.md](docs/AI-GUIDE.md) has more example prompts and the full reference the agent works from.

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
| `MaxFlowVersions` | `50` | How many earlier versions of each flow are kept, to compare with and go back to. `0` keeps none, and removes the ones there are when DevEcho starts. |
| `MaxFlowVersionBytes` | `20971520` | Most bytes the earlier versions of one flow take up together. The oldest go first; the latest one always stays. `0` means no limit. |
| `DiagnosticHeaders` | `true` | Adds `X-DevEcho-Flow`, `X-DevEcho-Branch` and `X-DevEcho-Error` to responses |
| `CorsOrigins` | none | Origins allowed to call the admin API directly from a browser, or `*` |
| `SeedFile` | none | JSON file of flows (the format Export makes) added at every start. See the "Seed flows and use with Aspire" guide (docs/guides/02-seed-and-aspire.md). |
| `SeedMode` | `add` | `add` leaves flows whose method and path already exist alone (UI edits survive restarts); `replace` overwrites them with the file's version. |
| `TemplatesPath` | `seeds` (`/app/seeds` in Docker) | Folder the "New from template" picker lists. Sub-folders are categories; each `*.json` file is one flow. |
| `ForwardedHeaders:Enabled` | `false` | Behind a reverse proxy that terminates TLS (an ingress, a Gateway, nginx, Traefik): take the scheme, host name and client address from `X-Forwarded-Proto`, `X-Forwarded-Host` and `X-Forwarded-For`. URLs we build (identity provider discovery documents, the OAuth / OIDC server's issuer, SAML) then say `https://` and the name the browser used, and the `AdminHosts` check applies to the forwarded host name. Off, those headers are ignored. |
| `ForwardedHeaders:KnownNetworks` | none | Address ranges (CIDR, e.g. `DevEcho__ForwardedHeaders__KnownNetworks__0=10.42.0.0/16`) of proxies whose forwarded headers we believe. Loopback is always believed. |
| `ForwardedHeaders:KnownProxies` | none | Single proxy addresses (e.g. `10.42.0.15`) whose forwarded headers we believe. With `KnownNetworks` and `KnownProxies` both empty, any sender is believed, like `ASPNETCORE_FORWARDEDHEADERS_ENABLED`. That's fine when the proxy is the only way to reach DevEcho; otherwise anyone who can reach it directly could claim any host name (one in `AdminHosts`, say) or scheme, so list your proxies. |

## SMTP inbox

We also run an SMTP server on a second port (2525) that accepts any mail from anyone, with no sign-in, and shows it on the **Inbox** page (like smtp4dev). Point your app's mail settings at `localhost:2525`. STARTTLS is offered but optional: clients that ask for it upgrade, others stay plain. Without a configured certificate we create a DevEcho Development CA on first start (`devecho-ca.pfx`, next to the database, so in the `/data` volume in Docker) and use it to issue the SMTP certificate (`smtp-certificate.pfx`). The certificate is issued again from the same CA when `PublicHost` changes or it nears expiry. Developers trust the CA once: download it from Connection settings on the Inbox page or `/admin/api/mail/ca.crt`. The Inbox guide has the commands for Windows, macOS and Linux. A Send email step can also deliver straight to the Inbox. The Messages tab beside it shows what flows post with a Post to inbox step, or a Publish message step set to our Inbox. The inbox has its own `MailDbContext` (same SQLite file, migrations in `DevEcho.Server/Mail/Migrations`, history table `__MailMigrationsHistory`). Settings live under `DevEcho:Smtp`:

| Setting | Default | Meaning |
| --- | --- | --- |
| `Smtp:Enabled` | `true` | Runs the SMTP listener |
| `Smtp:Port` | `2525` | Port we accept mail on (map it in Docker) |
| `Smtp:Retention` | `7.00:00:00` | How long mail and messages from flows are kept. `00:00:00` keeps them forever. Cleaned up on `HistoryCleanupInterval` |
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

## Kubernetes (Helm)

The chart in [`charts/devecho`](charts/devecho) runs DevEcho as one pod, in one of two ways:

- `workload.kind: StatefulSet` (default): a StatefulSet with one replica and a volume for `/data`.
- `workload.kind: Singleton`: a [Singleton](https://github.com/ODickins/SingletonOperator), which never runs two pods at once, even while it replaces one, and mounts its claim `ReadWriteOncePod`. Install the Singleton Operator in the cluster first.

```powershell
helm install devecho oci://ghcr.io/odickins/charts/devecho --namespace devecho --create-namespace
# or from a clone:
helm install devecho ./charts/devecho --namespace devecho --create-namespace --set workload.kind=Singleton
```

Pods are hardened by default, in line with the CIS Kubernetes Benchmark and the Pod Security Standards' `restricted` profile: non-root (UID 1654), every capability dropped, no privilege escalation, `RuntimeDefault` seccomp, a read-only root filesystem with an emptyDir at `/tmp`, and no service account token. The image is Microsoft's chiseled (distroless) ASP.NET image: no shell, no package manager, no setuid binaries. `networkPolicy.enabled` adds a NetworkPolicy that limits who may connect to each port.

The Service exposes `5080` (mocks and admin UI), `2525` (SMTP) and `8888` (proxy) inside the cluster. [`values.yaml`](charts/devecho/values.yaml) covers an ingress or a Gateway API `HTTPRoute` (their host names are added to `AdminHosts`), an extra `LoadBalancer` Service for SMTP and the proxy (its address becomes their `PublicHost`), `config.adminHosts`, seed flows (inline or from a ConfigMap), the startup, readiness and liveness probes, and storage. `./build/lint-chart.ps1` lints and validates the chart, as CI does.

### Behind an ingress or Gateway (https)

An ingress controller or Gateway usually ends TLS and forwards plain HTTP to the pod with `X-Forwarded-Proto: https` and `X-Forwarded-Host`. The chart turns on `DevEcho__ForwardedHeaders__Enabled` whenever `ingress.enabled` or `httpRoute.enabled` is set (`forwardedHeaders.enabled: auto`), so the URLs DevEcho builds (identity provider token, keys and user info endpoints, the OAuth server's issuer, the SAML reply address) use `https://` and the host name the browser used. Without it the browser is sent to `http://` addresses, which the admin UI's Content Security Policy blocks.

```yaml
forwardedHeaders:
  enabled: auto          # or true / false
  # Whose X-Forwarded-* headers to believe. Both empty: any sender.
  knownNetworks: []      # e.g. [10.42.0.0/16], the ingress controller's or Gateway's pod network
  knownProxies: []       # e.g. [10.42.0.15]
```

With both lists empty, DevEcho believes forwarded headers from anyone who can reach the pod. That's fine while the ingress or Gateway is the only way in. If other pods or a `loadBalancer` reach port `http` directly, set `knownNetworks` (or limit who connects with `networkPolicy`): otherwise a caller could claim any host name, including one in `AdminHosts`, or scheme. If you set `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` in `extraEnv` as a workaround, you can drop it; it only reads the scheme and client address, not the host name.

### Gateway API (HTTPRoute)

If your cluster routes with the [Gateway API](https://gateway-api.sigs.k8s.io/) instead of an ingress controller, the chart can add an `HTTPRoute` (off by default). It needs the Gateway API CRDs (v1.0 or later) and a Gateway to attach to:

```yaml
# values-gateway.yaml
httpRoute:
  enabled: true
  parentRefs:
    - name: shared-gateway
      namespace: gateway-system
      sectionName: https
  hostnames:
    - devecho.example.com
```

```powershell
helm upgrade --install devecho ./charts/devecho --namespace devecho -f values-gateway.yaml
```

Every path goes to the Service's `http` port (mocks and admin UI). Set `httpRoute.rules` to match only some paths or headers, or to add `filters` and `timeouts`; each rule's backend is always DevEcho. Exact host names in `hostnames` are added to `AdminHosts`; wildcard ones (`*.example.com`) aren't, so list the names you open the UI by in `config.adminHosts`. SMTP and the proxy aren't HTTP routes: use `loadBalancer` for those. If the Gateway is in another namespace, its listener must allow routes from DevEcho's namespace (`allowedRoutes.namespaces`).

### Tracing (OpenTelemetry)

DevEcho has no exporter of its own: it is built for [OpenTelemetry .NET auto-instrumentation](https://opentelemetry.io/docs/zero-code/dotnet/), which the [OpenTelemetry Operator](https://opentelemetry.io/docs/platforms/kubernetes/operator/automatic/) injects into the pod. With an `Instrumentation` resource in place, turn it on in the chart:

```powershell
helm upgrade devecho ./charts/devecho --set openTelemetry.autoInstrumentation.enabled=true
# a specific Instrumentation resource:
#   --set openTelemetry.autoInstrumentation.instrumentation=observability/dotnet
```

That adds the `instrumentation.opentelemetry.io/inject-dotnet` annotation (for the `devecho` container only) and sets `OTEL_SERVICE_NAME`. Use auto-instrumentation 1.20.0 or later, the first release that supports .NET 11.

What you get, besides ASP.NET Core, HttpClient, EF Core (SQLite) and MailKit spans:

- `flow <name>` under each mock request, then a `step <type>` span for every processor, with the flow, branch and step as `devecho.*` attributes. A failing step marks both as errors. The request span gets `devecho.flow.name` too, so you can search traces by flow.
- A caller's `traceparent` is honoured, so mock calls join your app's trace. A Proxy step sends our trace context upstream, so the real service's spans sit under it.
- `callback <METHOD>` for Callback later, in its own trace linked to the request that scheduled it.
- `smtp receive` for each email the inbox accepts, and `proxy <METHOD>` / `proxy CONNECT` for calls through the debugging proxy, joined to the app's trace when the call carries `traceparent` (the call itself is passed on unchanged).
- Background work (history writes, cleanups, migrations at startup) as their own small traces. Health probes are left out.

It works with the hardened pod: the operator's init container runs with the pod's security context and writes only to its own emptyDir, and the image points auto-instrumentation's log folder at `/tmp` (`OTEL_DOTNET_AUTO_LOG_DIRECTORY`) because the root filesystem is read-only. The image also sets `OTEL_DOTNET_AUTO_TRACES_ADDITIONAL_SOURCES=DevEcho,MailKit.Net.SmtpClient`; if your `Instrumentation` resource sets that variable, include those two sources.

## CI

[`.github/workflows/ci.yml`](.github/workflows/ci.yml) builds the web UI, builds the solution with warnings as errors, runs the tests, lints the Helm chart, then builds the image for amd64 and arm64 and pushes it to GHCR (pull requests build it but push nothing). Tags `v*` also publish the chart to `oci://ghcr.io/odickins/charts/devecho`.

## Licence

[MIT](LICENSE).
