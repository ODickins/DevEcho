---
title: Running DevEcho
group: Getting started
---
# Running DevEcho

DevEcho ships as one Docker image. From the repository folder, in PowerShell:

```
docker compose up --build
```

Then open `http://localhost:5080/admin/`. Mocks answer on every other path, for example `http://localhost:5080/api/orders`.

## Settings

Set these as environment variables (in `docker-compose.yml`) or in `appsettings.json`:

| Setting | Default | What it does |
| --- | --- | --- |
| `DevEcho__AdminPath` | `/admin` | Where the UI and the management API live. |
| `DevEcho__RedirectRootToAdmin` | `true` | `/` sends you to the admin UI, and no flow can use `/`. Set it to `false` to mock `/` with a flow. |
| `DevEcho__HistoryRetention` | `7.00:00:00` | How long History keeps requests. |
| `DevEcho__HistoryCleanupInterval` | `01:00:00` | How often old history (and expired store values) is removed. |
| `DevEcho__DatabasePath` | `/data/devecho.db` | The SQLite database with flows, history, files and stores. |
| `DevEcho__FixturesPath` | `/data/fixtures` | The folder the Static file processor serves from. |
| `DevEcho__SeedFile` | empty | A JSON file of flows to add at every start. See [Seed flows and use with Aspire](/guides/seed-and-aspire). |
| `DevEcho__SeedMode` | `add` | `add` keeps flows you changed in the UI; `replace` lets the file win on every start. |
| `DevEcho__MaxCapturedUploadBytes` | `1073741824` | Most bytes Capture upload steps keep in total (1 GB). Past it, the oldest captured files are deleted. `0` means no limit. |
| `DevEcho__MaxFlowVersions` | `50` | How many earlier versions of each flow are kept, to compare with and go back to. `0` keeps none, and removes the ones there are when DevEcho starts. |
| `DevEcho__MaxFlowVersionBytes` | `20971520` | Most bytes the earlier versions of one flow take up together. The oldest go first; the latest one always stays. `0` means no limit. |
| `DevEcho__AdminHosts__0` | empty | Extra host names the admin UI may be opened on, such as `devecho.internal` or `*.dev.example.com`. See below. |
| `DevEcho__SandboxMockPages` | `true` | Mock replies that are web pages (HTML, SVG, XML) get a sandbox `Content-Security-Policy`, so their scripts can't use the admin UI on the same address. Set a CSP header in the flow to use your own. |
| `DevEcho__BlockedOutboundNetworks__0` | cloud metadata ranges | Networks Proxy, Webhook, Callback later and Send email steps may never call. The defaults block cloud metadata addresses (`169.254.0.0/16` and friends). |

Everything is kept in the `devecho-data` volume, so it survives restarts.

## Keeping the admin UI to yourself

`docker-compose.yml` publishes our ports on `127.0.0.1` only, so other machines on your network can't reach them. To share DevEcho with your team, change `127.0.0.1:5080:8080` to `5080:8080` (and the same for 2525 and 8888) on purpose.

The admin UI and API answer only when the browser asked for a host we know: `localhost`, an IP address, this machine's name, the `PublicHost` settings, or a name in `DevEcho__AdminHosts`. This stops a web page you visit from reaching the admin API through DNS tricks. If you open the UI on another name (an ingress or a Gateway, say) and get "We don't answer admin requests for this host", add that name to `DevEcho__AdminHosts` (the Helm chart adds its ingress and HTTPRoute host names for you). `*` turns the check off.

Changes made from another site in your browser (a form on some page posting to `/admin/api/...`) are refused. Scripts and tools such as curl, PowerShell and Postman aren't affected.

Steps that call out (Proxy, Webhook, Callback later, Send email) can call your mocks, but not our admin API, the SMTP or proxy ports, or the networks in `DevEcho__BlockedOutboundNetworks`.

## Keys and certificates in the data folder

The data folder holds more than the database:

- `keys/` encrypts the passwords and secrets in your steps. Keep it with the database: without it, stored passwords can't be decrypted and you need to enter them again. Anyone who can read both can read the passwords.
- `devecho-ca.pfx` is our certificate authority's private key, used for STARTTLS and for decrypting HTTPS in the proxy. Anyone who has it can make certificates your machines trust, if you trusted our CA. If it might have leaked, use **Make a new CA** on the Traffic page, then trust the new `devecho-ca.crt` and remove the old one. Our CA is valid for 10 years.

## Health checks
The server answers Kubernetes-style probes under the admin path. Each returns JSON with a `status` (`Healthy`, `Degraded` or `Unhealthy`) and the checks behind it; `Unhealthy` answers 503.

| Probe | Path | Healthy when |
| --- | --- | --- |
| Startup | `/admin/health/startup` | The database opens and every migration is applied |
| Readiness | `/admin/health/ready` | The same, and history writing is keeping up |
| Liveness | `/admin/health/live` | The process answers (nothing else is checked, so a slow database never gets it restarted) |

A Kubernetes container spec could use:

```yaml
startupProbe:
  httpGet: { path: /admin/health/startup, port: 8080 }
  periodSeconds: 2
  failureThreshold: 30
readinessProbe:
  httpGet: { path: /admin/health/ready, port: 8080 }
  periodSeconds: 10
livenessProbe:
  httpGet: { path: /admin/health/live, port: 8080 }
  periodSeconds: 20
```

The Docker image has a `HEALTHCHECK` that asks the readiness probe, so `docker ps` shows `healthy` once the server is up.

## Serving fixture files

Mount a folder of your own at `/data/fixtures` to serve files with the Static file processor:

```
volumes:
  - devecho-data:/data
  - ./fixtures:/data/fixtures:ro
```
