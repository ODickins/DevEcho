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

**Import** (next to Select) loads a file made by Export. You choose what happens when a flow with the same method and path already exists: keep yours, replace it, or add both.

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

Two things are handled for you:

- **Uploaded files** (File download steps) up to 5 MB travel inside the file as base64, under `settings.file`. On import they are stored again, so the flow works straight away. Bigger files keep only their id and need uploading again.
- **Passwords and secrets** (SMTP password, shared secrets for Auth check, Issue token and Verify signature) are never written out, not even encrypted. Export puts `{{ env.DEVECHO_<FLOW>_<FIELD> }}` in their place, and DevEcho reads that environment variable when the step runs. After an export, the Flows page lists the variables to set. You can also type `{{ env.NAME }}` into any password field yourself.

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

In your AppHost, build DevEcho from its Dockerfile (or use `AddContainer` with an image you pushed), mount the exported file, and set the seed variable. Secrets come from Aspire parameters, so they stay out of the file and out of source control:

```csharp
var builder = DistributedApplication.CreateBuilder(args);

// Secrets that the exported file refers to as {{ env.DEVECHO_LOGIN_SECRET }}.
var loginSecret = builder.AddParameter("devecho-login-secret", secret: true);

var devEcho = builder
    .AddDockerfile("devecho", "../dev-echo", "DevEcho.Server/Dockerfile")
    // Or: builder.AddContainer("devecho", "your-registry/devecho", "latest")
    .WithHttpEndpoint(port: 5080, targetPort: 8080, name: "http")
    .WithEndpoint(port: 2525, targetPort: 2525, name: "smtp", scheme: "tcp")
    .WithBindMount("./mocks/flows.json", "/seed/flows.json", isReadOnly: true)
    .WithEnvironment("DevEcho__SeedFile", "/seed/flows.json")
    .WithEnvironment("DevEcho__SeedMode", "replace")
    .WithEnvironment("DEVECHO_LOGIN_SECRET", loginSecret)
    .WithHttpHealthCheck("/admin/health/ready");

builder.AddProject<Projects.MyApi>("api")
    .WithEnvironment("Payments__BaseUrl", devEcho.GetEndpoint("http"))
    .WaitFor(devEcho);

builder.Build().Run();
```

Set the parameter in the AppHost's user secrets (`Parameters:devecho-login-secret`). `replace` suits Aspire well: each run starts from the file, and changes you want to keep go back into it with **Export selected**. Without a data volume, each run starts with an empty database anyway, so the file is everything.

The workflow:

1. Run DevEcho, build and test flows in the UI.
2. **Select** the flows, **Export selected**, and save the file as `mocks/flows.json` next to your AppHost.
3. Set the environment variables the Flows page listed.
4. Run the AppHost. DevEcho starts with every flow in place.
