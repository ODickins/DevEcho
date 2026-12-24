---
title: Seed flows and use with Aspire
group: Getting started
---
# Seed flows and use with Aspire

Design flows in the UI, export them to a JSON file, and have DevEcho load that file every time it starts. That makes a mock server part of your app's setup, for example in a .NET Aspire AppHost, with no clicking after a fresh start.

## Export flows

On **Flows**, press **Select**. Tap rows (or their boxes) to pick flows. The selection is kept while you change page, search or filter, so you can pick from all of them.

- The box in the table header selects or clears the current page.
- **Select all N** selects every flow that matches the search and method filter.
- **Deselect all** clears the selection, and **Done** (or the ✕ on the bar) leaves select mode and clears it.
- **Export selected** downloads the flows as one JSON file. **Delete selected** asks first, then deletes them.
- **Move to group** puts the selected flows in a group. To export a whole group, use the ⋯ menu on its heading instead.

**Import** (next to Select) loads a file made by Export. You choose what happens when a flow with the same method and path already exists: keep yours, replace it, or add both. Pick a **Group** to put every flow in the file in that group, instead of the ones it was exported from. Only flows already in that group count as existing then, so exporting a group and importing it into a new one gives you a second copy, whose **Call flow** steps call each other. Both copies answer the same paths: switch one group off, give its flows another priority, or send the `X-DevEcho-Group-Name` header to [ask for a group](/guides/flows-and-branches).

Import also takes an OpenAPI spec and makes flows from it: see the "Import an OpenAPI spec" guide.

## The file

The file is a JSON array of flows, in the same shape the API uses to save a flow, without ids or dates:

```json
[
  {
    "name": "Get order",
    "method": "GET",
    "pathTemplate": "/api/orders/{id}",
    "priority": 0,
    "enabled": true,
    "branches": [
      {
        "name": "Catch-all",
        "enabled": true,
        "isCatchAll": true,
        "conditions": [],
        "processors": [
          { "type": "response-setup", "enabled": true, "settings": { "statusCode": "200" } },
          { "type": "scriban-body", "enabled": true, "settings": { "contentType": "application/json", "template": "{ \"id\": \"{{ request.route.id }}\" }" } }
        ]
      }
    ]
  }
]
```

A flow in a [group](/guides/flows-and-branches) also has `"group": "Payments"`, and `"groupEnabled": false` when the group is off, or `"group": ""` when it's in none. The group is made when it doesn't exist yet. One that does keeps the state it has, unless you import with **Replace** or seed in `replace` mode. Leave `group` out (files from older versions do) and a replaced flow stays in the group it's in; an empty one takes it out.

Three things are handled for you:

- **Called flows** come along: when a flow has a [Call flow](/guides/call-flow) step, the flow it calls is in the file too, and the step names it by method and path (`"flow": "POST /shared/check-key"`).
- **Uploaded files** (File download steps) up to 5 MB travel inside the file as base64, under `settings.file`. On import they are stored again, so the flow works straight away. Bigger files keep only their id and need uploading again.
- **Passwords and secrets** (SMTP password, shared secrets for Auth check, Issue token and Verify signature, and headers and values marked secret) are never written out, not even encrypted. Export puts `{{ env.DEVECHO_<FLOW>_<FIELD> }}` in their place, and DevEcho reads that environment variable when the step runs. After an export, the Flows page lists the variables to set. You can also type `{{ env.NAME }}` into any password field yourself.

## Load it at startup

Point `DevEcho__SeedFile` at the file. Every start, DevEcho adds the flows in it.

| Setting | Default | What it does |
| --- | --- | --- |
| `DevEcho__SeedFile` | empty | Path to the JSON file. Empty loads nothing. |
| `DevEcho__SeedMode` | `add` | `add`: a flow whose method and path already exist is left alone, so changes you make in the UI survive restarts. `replace`: the file's version overwrites it on every start, so the file is the source of truth. |

Seeding is safe to run on every start: in `add` mode nothing is added twice. A flow in the file that isn't valid (for example a path under `/admin`) is skipped and the server log says why. `/admin/health/startup` then reports `Degraded` with the rejected flows; a missing or unreadable file shows the same way.

With Docker Compose:

```yaml
services:
  devecho:
    # ...
    environment:
      DevEcho__SeedFile: /seed/flows.json
      DEVECHO_LOGIN_SECRET: dev-only-secret
    volumes:
      - devecho-data:/data
      - ./mocks/flows.json:/seed/flows.json:ro
```

## .NET Aspire

The `DevEcho.Aspire.Hosting` NuGet package adds DevEcho to an Aspire AppHost in one line, seeds it with templates and your exported file, and hands its endpoints to your other resources:

```powershell
dotnet add package DevEcho.Aspire.Hosting
```

```csharp
var builder = DistributedApplication.CreateBuilder(args);

// Secrets that the exported file refers to as {{ env.DEVECHO_LOGIN_SECRET }}.
var loginSecret = builder.AddParameter("devecho-login-secret", secret: true);

var devEcho = builder.AddDevEcho()
    .WithTemplates(DevEchoTemplates.Payments.Stripe.All)   // ready-made mocks
    .WithFlows("mocks/flows.json")                         // your exported flows
    .WithEnvironment("DEVECHO_LOGIN_SECRET", loginSecret);

builder.AddDotnetProject("api", "../MyApi/MyApi.csproj")
    .WithDevEchoUrl(devEcho, "Payments__BaseUrl")   // http://localhost:<port>
    .WithDevEchoSmtp(devEcho)                       // Smtp__Host and Smtp__Port: the Inbox
    .WithDevEchoProxy(devEcho)                      // outgoing calls show on the Traffic page
    .WaitFor(devEcho);

builder.Build().Run();
```

- `AddDevEcho()` runs the `ghcr.io/odickins/devecho` image whose tag matches the package version, waits for `/admin/health/ready`, and links the admin UI from the Aspire dashboard. Ports are picked for you; pass `httpPort: 5080` (and `smtpPort`, `proxyPort`) to fix them.
- `WithTemplates` takes anything from `DevEchoTemplates`, which lists every template in the **New from template** picker, grouped the same way (`DevEchoTemplates.Email.SendGrid`, `DevEchoTemplates.Payments.All`, `DevEchoTemplates.All`). It's generated from the `seeds/` folder when the package is built.
- `WithFlows` reads your file (relative to the AppHost project) each time the AppHost starts DevEcho. Templates and files are merged in order; a flow with the same method and path as an earlier one replaces it.
- The seed runs in `replace` mode, so each start matches the AppHost. Add `WithDataVolume()` to keep history and inbox between runs, and `WithSeedMode(DevEchoSeedMode.Add)` if you'd rather keep flows you edit in the UI.
- `devEcho.Resource` has every endpoint for your own settings: `BaseUrl`, `UrlFor("/path")`, `AdminUrl`, `SmtpHost`, `SmtpPort`, `ProxyUrl`. `WithReference(devEcho)` gives the usual service discovery variables.

`samples/DevEcho.Sample.AppHost` in the repository is a working example.

The workflow:

1. Run the AppHost, open DevEcho from the dashboard, build and test flows in the UI.
2. **Select** the flows, **Export selected**, and save the file as `mocks/flows.json` next to your AppHost.
3. Add parameters for the environment variables the Flows page listed.
4. Restart the AppHost. DevEcho starts with every flow in place.

### Without the package

Any AppHost can run the image directly, mount the exported file and set the seed variables:

```csharp
var devEcho = builder
    .AddContainer("devecho", "ghcr.io/odickins/devecho", "latest")
    // Or build it from source: .AddDockerfile("devecho", "../dev-echo", "DevEcho.Server/Dockerfile")
    .WithHttpEndpoint(port: 5080, targetPort: 8080, name: "http")
    .WithEndpoint(port: 2525, targetPort: 2525, name: "smtp", scheme: "tcp")
    .WithBindMount("./mocks/flows.json", "/seed/flows.json", isReadOnly: true)
    .WithEnvironment("DevEcho__SeedFile", "/seed/flows.json")
    .WithEnvironment("DevEcho__SeedMode", "replace")
    .WithHttpHealthCheck("/admin/health/ready");
```
