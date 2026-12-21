---
title: Watching your app's calls on the Traffic page
group: Getting started
---
# Watching your app's calls on the Traffic page

We run a debugging HTTP proxy next to the mock API, like Fiddler. Point your app's outgoing calls at it and every request and response shows up on the **Traffic** page as it happens: headers, bodies, timings, WebSocket frames and server-sent events. From there you can replay a call, copy it as cURL or PowerShell, or turn it into a mock flow.

The proxy listens on port **8888** (`DevEcho__HttpProxy__Port`). The exact address to use is in **Connection settings** on the Traffic page. If apps reach us through a load balancer or a DNS name, set `DevEcho__HttpProxy__PublicHost` (and `DevEcho__HttpProxy__PublicPort` if the port differs) and the page shows that address instead.

In the examples below, replace `http://localhost:8888` with the address from Connection settings.

## HTTPS: passed through, unless you turn decryption on

Plain `http://` calls are always shown in full. HTTPS is different:

- **Normally** we pass HTTPS through untouched. The Traffic page shows an *Encrypted tunnel*: the host, where it went, how long it stayed open and how many bytes each way. Nothing in it is read.
- **Decrypt HTTPS** (top right of the Traffic page) turns decryption on for the number of minutes you choose. We close any HTTPS tunnels that were already open, so your app reconnects and those calls are decrypted too. While it's on, we finish each new HTTPS connection ourselves with a certificate for that host, issued by our development CA, and send the call on to the real server. You see every request and response in full.
- When the time is up, or you press **Stop**, we close the decrypted connections and go back to passing HTTPS through. Decryption is always off after a restart.

For decryption to work, your app has to trust our CA. Download it from **Connection settings → Download CA certificate** (it's the same CA the SMTP inbox uses, so you only trust it once). Then trust it as shown below. Only do this on a development machine.

**Hosts** (next to Connection settings) chooses what we record. Hosts on the *never record* list, and hosts missing from a non-empty *only record* list, are passed through untouched and never decrypted. Use it for noisy telemetry, or for services that pin their certificates and refuse ours.

## C# and .NET

### One HttpClient

```csharp
using System.Net;

var handler = new SocketsHttpHandler
{
    Proxy = new WebProxy("http://localhost:8888"),
    UseProxy = true,
};
using var client = new HttpClient(handler);

var response = await client.GetAsync("https://api.example.com/orders");
```

`HttpClientHandler` works the same way: set `Proxy = new WebProxy("http://localhost:8888")` and `UseProxy = true`.

### IHttpClientFactory (typed or named clients)

```csharp
using System.Net;

builder.Services.AddHttpClient<OrdersClient>(client =>
    {
        client.BaseAddress = new Uri("https://api.example.com/");
    })
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
    {
        Proxy = new WebProxy("http://localhost:8888"),
        UseProxy = true,
    });
```

To send **every** factory client through us only while developing:

```csharp
if (builder.Environment.IsDevelopment())
{
    builder.Services.ConfigureHttpClientDefaults(http => http
        .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
        {
            Proxy = new WebProxy("http://localhost:8888"),
            UseProxy = true,
        }));
}
```

### No code change: environment variables

.NET's default proxy reads `HTTP_PROXY`, `HTTPS_PROXY` and `NO_PROXY`, so any `HttpClient` that doesn't set its own proxy goes through us:

```powershell
$env:HTTP_PROXY  = 'http://localhost:8888'
$env:HTTPS_PROXY = 'http://localhost:8888'
$env:NO_PROXY    = 'localhost,127.0.0.1'   # calls you don't want to see
dotnet run
```

In `launchSettings.json`:

```json
"environmentVariables": {
  "HTTP_PROXY": "http://localhost:8888",
  "HTTPS_PROXY": "http://localhost:8888"
}
```

With .NET Aspire and the `DevEcho.Aspire.Hosting` package, one call sets them (plus `NO_PROXY`, so calls to `localhost` go direct):

```csharp
var devecho = builder.AddDevEcho();

builder.AddDotnetProject("orders", "../Orders.Api/Orders.Api.csproj")
    .WithDevEchoProxy(devecho)
    .WaitFor(devecho);
```

Without the package, pass the proxy endpoint yourself:

```csharp
var devecho = builder.AddContainer("devecho", "ghcr.io/odickins/devecho", "latest")
    .WithHttpEndpoint(port: 5080, targetPort: 8080, name: "http")
    .WithEndpoint(port: 8888, targetPort: 8888, name: "proxy", scheme: "http");

builder.AddDotnetProject("orders", "../Orders.Api/Orders.Api.csproj")
    .WithEnvironment("HTTP_PROXY", devecho.GetEndpoint("proxy"))
    .WithEnvironment("HTTPS_PROXY", devecho.GetEndpoint("proxy"));
```

### Trusting our CA

On Windows, add it to your user's trusted roots once (no admin rights needed):

```powershell
Import-Certificate -FilePath .\devecho-ca.crt -CertStoreLocation Cert:\CurrentUser\Root
```

In a Linux container (Debian or Ubuntu based images, including the .NET ones):

```dockerfile
COPY devecho-ca.crt /usr/local/share/ca-certificates/devecho-ca.crt
RUN update-ca-certificates
```

Or trust it in code, for this client only, in development builds only:

```csharp
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

var devechoCa = X509CertificateLoader.LoadCertificateFromFile("devecho-ca.crt");
var handler = new SocketsHttpHandler
{
    Proxy = new WebProxy("http://localhost:8888"),
    SslOptions = new SslClientAuthenticationOptions
    {
        CertificateChainPolicy = new X509ChainPolicy
        {
            TrustMode = X509ChainTrustMode.CustomRootTrust,
            CustomTrustStore = { devechoCa },
            // Our CA doesn't publish a revocation list, so skip that check.
            RevocationMode = X509RevocationMode.NoCheck,
        },
    },
};
```

That client then trusts *only* our CA, so it can't reach HTTPS sites while decryption is off. Use it while you're debugging, or trust the CA in the machine store instead.

## PowerShell

```powershell
# One call
Invoke-RestMethod https://api.example.com/orders -Proxy 'http://localhost:8888'

# Everything in this session (PowerShell 7 reads these)
$env:HTTP_PROXY  = 'http://localhost:8888'
$env:HTTPS_PROXY = 'http://localhost:8888'
Invoke-RestMethod https://api.example.com/orders
```

## curl

```powershell
curl.exe -x http://localhost:8888 https://api.example.com/orders
```

On Windows, `curl.exe` uses the Windows certificate store, so it trusts our CA once you've imported it. Elsewhere, pass it: `curl -x http://localhost:8888 --cacert devecho-ca.crt https://api.example.com/orders`.

## Node.js

Node 24 can use the proxy variables for `fetch` and `http`/`https`:

```powershell
$env:NODE_USE_ENV_PROXY  = '1'
$env:HTTP_PROXY          = 'http://localhost:8888'
$env:HTTPS_PROXY         = 'http://localhost:8888'
$env:NODE_EXTRA_CA_CERTS = "$PWD\devecho-ca.crt"
node app.js
```

On older versions, use undici's `ProxyAgent`:

```js
import { ProxyAgent, setGlobalDispatcher } from 'undici'
setGlobalDispatcher(new ProxyAgent('http://localhost:8888'))
```

## Python (requests)

```python
import requests

proxies = {"http": "http://localhost:8888", "https": "http://localhost:8888"}
r = requests.get("https://api.example.com/orders", proxies=proxies, verify="devecho-ca.crt")
```

`requests` also reads `HTTP_PROXY` and `HTTPS_PROXY`. `verify="devecho-ca.crt"` trusts only our CA, which is what you want while decryption is on.

## Java

```powershell
java "-Dhttp.proxyHost=localhost" "-Dhttp.proxyPort=8888" "-Dhttps.proxyHost=localhost" "-Dhttps.proxyPort=8888" -jar app.jar
```

Java skips the proxy for `localhost` by default (`http.nonProxyHosts`). Trust our CA with:

```powershell
keytool -importcert -alias devecho -file devecho-ca.crt -cacerts -storepass changeit -noprompt
```

## PHP

With Guzzle:

```php
$client = new GuzzleHttp\Client([
    'proxy'  => 'http://localhost:8888',
    'verify' => __DIR__ . '/devecho-ca.crt',
]);
$response = $client->get('https://api.example.com/orders');
```

With the curl extension:

```php
$ch = curl_init('https://api.example.com/orders');
curl_setopt($ch, CURLOPT_PROXY, 'http://localhost:8888');
curl_setopt($ch, CURLOPT_CAINFO, __DIR__ . '/devecho-ca.crt');
curl_setopt($ch, CURLOPT_RETURNTRANSFER, true);
$body = curl_exec($ch);
```

Guzzle also reads `HTTPS_PROXY` (and `HTTP_PROXY`, but only from the command line). Pointing `verify` or `CURLOPT_CAINFO` at our CA trusts only our CA, which is what you want while decryption is on.

## Go

`net/http`'s default transport reads `HTTP_PROXY`, `HTTPS_PROXY` and `NO_PROXY`, so setting them is usually enough. In code:

```go
proxy, _ := url.Parse("http://localhost:8888")
pem, _ := os.ReadFile("devecho-ca.crt")
roots, _ := x509.SystemCertPool()
roots.AppendCertsFromPEM(pem)

client := &http.Client{Transport: &http.Transport{
    Proxy:           http.ProxyURL(proxy),
    TLSClientConfig: &tls.Config{RootCAs: roots},
}}
resp, err := client.Get("https://api.example.com/orders")
```

On Windows, Go uses the Windows certificate store, so the `Import-Certificate` step above is enough. On Linux, `SSL_CERT_FILE` or `update-ca-certificates` works too. With the environment variables, Go never sends `localhost` requests through a proxy.

## Ruby

```ruby
require "net/http"

uri  = URI("https://api.example.com/orders")
http = Net::HTTP.new(uri.host, uri.port, "localhost", 8888)
http.use_ssl = true
http.ca_file = "devecho-ca.crt"
response = http.get(uri.request_uri)
```

When you don't pass a proxy, `Net::HTTP` reads `http_proxy`, for https:// URLs too (not `https_proxy`). Faraday takes `proxy: "http://localhost:8888"` and `ssl: { ca_file: "devecho-ca.crt" }`.

## Rust (reqwest)

```rust
let ca = reqwest::Certificate::from_pem(&std::fs::read("devecho-ca.crt")?)?;
let client = reqwest::Client::builder()
    .proxy(reqwest::Proxy::all("http://localhost:8888")?)
    .add_root_certificate(ca)
    .build()?;
let body = client.get("https://api.example.com/orders").send().await?.text().await?;
```

reqwest reads `HTTPS_PROXY` by default too, so without the `.proxy(...)` line setting the variable is enough.

## Good to know

- **Source** is the address of the app that connected to us. **Destination** is the address we actually connected to. The list filters by host, source IP and destination IP.
- Bodies over `DevEcho__HttpProxy__MaxCapturedBodyLength` (1 MB) are cut short in what we record. The call itself is never cut.
- gzip, deflate and br bodies are shown decoded.
- While decrypting, we offer HTTP/1.1 only, so apps that need HTTP/2 end to end (gRPC) won't work through us; add those hosts to *never record*.
- If the real server has a certificate nobody trusts (a dev server's self-signed one), decrypted calls fail with a 502 that says so. Set `DevEcho__HttpProxy__IgnoreUpstreamCertificateErrors=true` to accept it.
- Recorded traffic is kept for `DevEcho__HttpProxy__Retention` (7 days), and cleaned up with history.
- Some tools skip the proxy for local calls: Go (with the environment variables) and Java skip `localhost`, and Ruby skips any host that points at your own machine. All of them skip hosts in `NO_PROXY`. Use your machine's name or IP to see local calls.
- Opening the proxy port in a browser just shows a note saying what it is; it isn't a website.
- Only this machine and private networks (Docker, Kubernetes, your LAN) may use the proxy, so it can't become an open proxy for the internet. Change that with `DevEcho__HttpProxy__AllowedClients__0` (address ranges like `10.0.0.0/8`, or `*` for anyone). We serve up to `DevEcho__HttpProxy__MaxConnections` (512) connections at once, `DevEcho__HttpProxy__MaxConnectionsPerClient` (128) from one address.
- Passed-through tunnels and WebSockets with no traffic either way for `DevEcho__HttpProxy__TunnelIdleTimeout` (10 minutes) are closed.
- The proxy never connects to our own admin API, the SMTP port or the networks in `DevEcho__BlockedOutboundNetworks` (cloud metadata addresses by default).
- **Make a new CA** (next to Download CA certificate) replaces our CA and its key, for when the old key might have leaked. Apps that trusted the old CA need the new `devecho-ca.crt`; remove the old one from their trust store.
- **Copy as cURL (bash)** is for bash, zsh and other Unix shells. On Windows, use **Copy as PowerShell**.
