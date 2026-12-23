using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using DevEcho.Server.Mail;
using DevEcho.Server.Traffic;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DevEcho.Tests;

/// <summary>The debugging proxy: real sockets end to end, an app (HttpClient) through the proxy to a real upstream server.</summary>
public sealed class TrafficTests : IAsyncLifetime
{
    private readonly DevEchoFactory _factory = new()
    {
        ProxyEnabled = true,
        // The upstream test server uses a self-signed certificate.
        ExtraSettings = { ["DevEcho:HttpProxy:IgnoreUpstreamCertificateErrors"] = "true" },
    };

    private HttpClient _admin = null!;
    private WebApplication _upstream = null!;
    private X509Certificate2 _upstreamCertificate = null!;
    private int _httpPort;
    private int _httpsPort;

    public async ValueTask InitializeAsync()
    {
        _admin = _factory.CreateClient();
        _upstreamCertificate = SmtpCertificate.CreateSelfSigned("localhost");

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.Listen(IPAddress.Loopback, 0);
            kestrel.Listen(IPAddress.Loopback, 0, listen => listen.UseHttps(_upstreamCertificate));
        });
        _upstream = builder.Build();
        _upstream.UseWebSockets();
        _upstream.MapGet("/hello", () => Results.Json(new { message = "hello" }));
        _upstream.MapPost("/echo", async (HttpRequest request) =>
        {
            using var reader = new StreamReader(request.Body);
            return Results.Text("echo:" + await reader.ReadToEndAsync(), "text/plain");
        });
        _upstream.MapGet("/gzip", (HttpContext context) =>
        {
            using var output = new MemoryStream();
            using (var gzip = new GZipStream(output, CompressionLevel.Fastest, leaveOpen: true))
            {
                gzip.Write("{\"zipped\":true}"u8);
            }

            context.Response.Headers.ContentEncoding = "gzip";
            return Results.Bytes(output.ToArray(), "application/json");
        });
        _upstream.MapGet("/events", async (HttpContext context) =>
        {
            context.Response.ContentType = "text/event-stream";
            for (var i = 1; i <= 3; i++)
            {
                await context.Response.WriteAsync($"event: tick\ndata: {i}\n\n");
                await context.Response.Body.FlushAsync();
            }
        });
        _upstream.Map("/ws", async (HttpContext context) =>
        {
            using var socket = await context.WebSockets.AcceptWebSocketAsync();
            var buffer = new byte[1024];
            var result = await socket.ReceiveAsync(buffer, CancellationToken.None);
            var text = Encoding.UTF8.GetString(buffer, 0, result.Count);
            await socket.SendAsync(Encoding.UTF8.GetBytes("pong:" + text), WebSocketMessageType.Text, true, CancellationToken.None);
            await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);
        });
        await _upstream.StartAsync();

        var addresses = _upstream.Urls.Select(u => new Uri(u)).ToList();
        _httpPort = addresses.First(u => u.Scheme == "http").Port;
        _httpsPort = addresses.First(u => u.Scheme == "https").Port;
    }

    public async ValueTask DisposeAsync()
    {
        _admin.Dispose();
        await _upstream.DisposeAsync();
        _factory.Dispose();
    }

    private int ProxyPort => _factory.Services.GetRequiredService<TrafficProxyStatus>().Port;

    /// <summary>An app configured to use the proxy. It trusts the DevEcho CA (as a developer machine would) and the upstream's own certificate.</summary>
    private HttpClient App(List<X509Certificate2>? seen = null)
    {
        var handler = new SocketsHttpHandler
        {
            Proxy = new WebProxy($"http://127.0.0.1:{ProxyPort}"),
            UseProxy = true,
            AutomaticDecompression = DecompressionMethods.None,
            PooledConnectionLifetime = TimeSpan.Zero,
            SslOptions =
            {
                RemoteCertificateValidationCallback = (_, certificate, _, _) =>
                {
                    if (certificate is not null)
                    {
                        seen?.Add(new X509Certificate2(certificate));
                    }

                    return true;
                },
            },
        };
        return new HttpClient(new ShowProxyErrors(handler));
    }

    /// <summary>Puts our own errors (errorMessage) in the reason phrase, so a failed test says what went wrong and not just "502".</summary>
    private sealed class ShowProxyErrors(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = await base.SendAsync(request, cancellationToken);
            if (response.Headers.Contains("X-DevEcho-Proxy"))
            {
                response.ReasonPhrase = await response.Content.ReadAsStringAsync(cancellationToken);
            }

            return response;
        }
    }

    private async Task<TrafficPageDto> WaitForSessionsAsync(Func<TrafficPageDto, bool> done, string query = "")
    {
        TrafficPageDto? page = null;
        for (var attempt = 0; attempt < 80; attempt++)
        {
            page = (await _admin.GetFromJsonAsync<TrafficPageDto>($"/admin/api/traffic/sessions{query}"))!;
            if (done(page))
            {
                return page;
            }

            await Task.Delay(100);
        }

        throw new TimeoutException("Traffic never showed what we expected: " + JsonSerializer.Serialize(page));
    }

    private Task<TrafficDetailDto?> DetailAsync(Guid id) => _admin.GetFromJsonAsync<TrafficDetailDto>($"/admin/api/traffic/sessions/{id}");

    [Fact]
    public async Task Numbered_pages_hold_still_while_calls_are_made()
    {
        using var app = App();
        for (var i = 1; i <= 3; i++)
        {
            await app.GetAsync($"http://127.0.0.1:{_httpPort}/echo?x={i}", TestContext.Current.CancellationToken);
        }

        var all = (await WaitForSessionsAsync(p => p.Total == 3)).Items;
        await app.GetAsync($"http://127.0.0.1:{_httpPort}/echo?x=4", TestContext.Current.CancellationToken);
        await WaitForSessionsAsync(p => p.Total == 4);

        var second = await WaitForSessionsAsync(_ => true, $"?page=2&take=2&upToId={all[0].Id}");
        Assert.Equal([all[2].Id], second.Items.Select(s => s.Id));
        Assert.Equal((3, 2), (second.Total, second.Page));
    }

    [Fact]
    public async Task A_plain_http_request_is_recorded_in_full()
    {
        using var app = App();
        var response = await app.PostAsync($"http://127.0.0.1:{_httpPort}/echo?x=1", new StringContent("ping", Encoding.UTF8, "text/plain"), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("echo:ping", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        var page = await WaitForSessionsAsync(p => p.Items.Any(s => s.State == TrafficStates.Done));
        var summary = page.Items.Single();
        Assert.Equal(TrafficKinds.Http, summary.Kind);
        Assert.Equal("POST", summary.Method);
        Assert.Equal($"http://127.0.0.1:{_httpPort}/echo?x=1", summary.Url);
        Assert.Equal("127.0.0.1", summary.Host);
        Assert.Equal("127.0.0.1", summary.ClientIp);
        Assert.Equal("127.0.0.1", summary.ServerIp);
        Assert.Equal(200, summary.StatusCode);

        var detail = (await DetailAsync(summary.Id))!;
        Assert.Equal("ping", Encoding.UTF8.GetString(Convert.FromBase64String(detail.RequestBody.Data!)));
        Assert.Equal("echo:ping", Encoding.UTF8.GetString(Convert.FromBase64String(detail.ResponseBody.Data!)));
        Assert.Contains(detail.RequestHeaders, h => h.Name == "Content-Type" && h.Value.StartsWith("text/plain"));
        Assert.NotNull(detail.TimeToFirstByteMs);
    }

    [Fact]
    public async Task Keep_alive_requests_reuse_the_connection_and_each_is_recorded()
    {
        using var app = new HttpClient(new SocketsHttpHandler { Proxy = new WebProxy($"http://127.0.0.1:{ProxyPort}") });
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal("{\"message\":\"hello\"}", await app.GetStringAsync($"http://127.0.0.1:{_httpPort}/hello", TestContext.Current.CancellationToken));
        }

        await WaitForSessionsAsync(p => p.Items.Count(s => s.State == TrafficStates.Done) == 3);
    }

    [Fact]
    public async Task Https_is_passed_through_untouched_while_decryption_is_off()
    {
        var seen = new List<X509Certificate2>();
        using var app = App(seen);
        Assert.Equal("{\"message\":\"hello\"}", await app.GetStringAsync($"https://localhost:{_httpsPort}/hello", TestContext.Current.CancellationToken));

        // The app saw the real server's certificate, not one of ours.
        Assert.Equal(_upstreamCertificate.Thumbprint, seen.Single().Thumbprint);

        var page = await WaitForSessionsAsync(p => p.Items.Any(s => s.State == TrafficStates.Done));
        var tunnel = page.Items.Single();
        Assert.Equal(TrafficKinds.Tunnel, tunnel.Kind);
        Assert.Equal("CONNECT", tunnel.Method);
        Assert.Equal($"localhost:{_httpsPort}", tunnel.Url);
        Assert.True(tunnel.BytesSent > 0 && tunnel.BytesReceived > 0);

        var detail = (await DetailAsync(tunnel.Id))!;
        Assert.Null(detail.ResponseBody.Data);
    }

    [Fact]
    public async Task Https_is_decrypted_while_switched_on_and_passed_through_again_once_stopped()
    {
        var on = await _admin.PostAsJsonAsync("/admin/api/traffic/decrypt", new { minutes = 5 }, cancellationToken: TestContext.Current.CancellationToken);
        var info = (await on.Content.ReadFromJsonAsync<TrafficInfoDto>(cancellationToken: TestContext.Current.CancellationToken))!;
        Assert.True(info.Decrypting);
        Assert.NotNull(info.DecryptUntil);

        var seen = new List<X509Certificate2>();
        using (var app = App(seen))
        {
            var response = await app.PostAsync($"https://localhost:{_httpsPort}/echo", new StringContent("secret"), TestContext.Current.CancellationToken);
            Assert.Equal("echo:secret", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        }

        // The app was shown a certificate for localhost issued by our CA.
        var leaf = seen.Single();
        Assert.Contains(SmtpCertificate.CaCommonName, leaf.Issuer);
        Assert.Contains("localhost", SmtpCertificate.Names(leaf));

        var page = await WaitForSessionsAsync(p => p.Items.Any(s => s.State == TrafficStates.Done));
        var https = page.Items.Single();
        Assert.Equal(TrafficKinds.Https, https.Kind);
        Assert.Equal($"https://localhost:{_httpsPort}/echo", https.Url);
        var detail = (await DetailAsync(https.Id))!;
        Assert.Equal("secret", Encoding.UTF8.GetString(Convert.FromBase64String(detail.RequestBody.Data!)));
        Assert.Equal("echo:secret", Encoding.UTF8.GetString(Convert.FromBase64String(detail.ResponseBody.Data!)));
        Assert.NotNull(detail.TlsMs);

        var off = (await (await _admin.DeleteAsync("/admin/api/traffic/decrypt", TestContext.Current.CancellationToken)).Content.ReadFromJsonAsync<TrafficInfoDto>(cancellationToken: TestContext.Current.CancellationToken))!;
        Assert.False(off.Decrypting);

        seen.Clear();
        using (var app = App(seen))
        {
            await app.GetStringAsync($"https://localhost:{_httpsPort}/hello", TestContext.Current.CancellationToken);
        }

        Assert.Equal(_upstreamCertificate.Thumbprint, seen.Single().Thumbprint);
        await WaitForSessionsAsync(p => p.Items.Any(s => s.Kind == TrafficKinds.Tunnel && s.State == TrafficStates.Done));
    }

    [Fact]
    public async Task Turning_decryption_on_closes_open_tunnels_so_apps_reconnect_and_are_decrypted()
    {
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, ProxyPort, TestContext.Current.CancellationToken);
        var stream = tcp.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"CONNECT localhost:{_httpsPort} HTTP/1.1\r\nHost: localhost:{_httpsPort}\r\n\r\n"), TestContext.Current.CancellationToken);
        var head = new byte[39];
        await stream.ReadExactlyAsync(head, TestContext.Current.CancellationToken);
        Assert.StartsWith("HTTP/1.1 200", Encoding.ASCII.GetString(head));

        X509Certificate? seen = null;
        await using var ssl = new SslStream(stream, false, (_, certificate, _, _) => { seen = certificate; return true; });
        await ssl.AuthenticateAsClientAsync("localhost");
        Assert.Equal(_upstreamCertificate.Thumbprint, new X509Certificate2(seen!).Thumbprint);

        (await _admin.PostAsJsonAsync("/admin/api/traffic/decrypt", new { minutes = 5 }, cancellationToken: TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();

        // The tunnel closes under the app...
        using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var read = await Record.ExceptionAsync(async () => Assert.Equal(0, await ssl.ReadAsync(new byte[16], wait.Token)));
        Assert.True(read is null or IOException, read?.ToString());
        Assert.False(wait.IsCancellationRequested, "The tunnel stayed open after decryption went on.");

        // ...and when it reconnects, it gets one of our certificates.
        var certificates = new List<X509Certificate2>();
        using var app = App(certificates);
        Assert.Equal("{\"message\":\"hello\"}", await app.GetStringAsync($"https://localhost:{_httpsPort}/hello", TestContext.Current.CancellationToken));
        Assert.NotEqual(_upstreamCertificate.Thumbprint, certificates.Single().Thumbprint);
    }

    [Fact]
    public async Task Decryption_turns_itself_off_when_the_time_runs_out()
    {
        var decryption = _factory.Services.GetRequiredService<TrafficDecryption>();
        decryption.Start(TimeSpan.FromMilliseconds(200));
        Assert.True(decryption.IsOn);
        var token = decryption.OffToken;
        await Task.Delay(600, TestContext.Current.CancellationToken);
        Assert.False(decryption.IsOn);
        Assert.True(token.IsCancellationRequested);
        var info = (await _admin.GetFromJsonAsync<TrafficInfoDto>("/admin/api/traffic/info", cancellationToken: TestContext.Current.CancellationToken))!;
        Assert.False(info.Decrypting);
    }

    [Fact]
    public async Task Decrypt_minutes_out_of_range_give_an_errorMessage()
    {
        var response = await _admin.PostAsJsonAsync("/admin/api/traffic/decrypt", new { minutes = 100000 }, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: TestContext.Current.CancellationToken);
        Assert.Contains("minutes", body.GetProperty("errorMessage").GetString());
    }

    [Fact]
    public async Task Gzip_bodies_are_shown_decoded()
    {
        using var app = App();
        await app.GetByteArrayAsync($"http://127.0.0.1:{_httpPort}/gzip", TestContext.Current.CancellationToken);
        var page = await WaitForSessionsAsync(p => p.Items.Any(s => s.State == TrafficStates.Done));
        var detail = (await DetailAsync(page.Items.Single().Id))!;
        Assert.True(detail.ResponseBody.Decoded);
        Assert.Equal("gzip", detail.ResponseBody.Encoding);
        Assert.Equal("{\"zipped\":true}", Encoding.UTF8.GetString(Convert.FromBase64String(detail.ResponseBody.Data!)));
    }

    [Fact]
    public async Task A_dev_server_on_the_smtp_port_is_reachable_while_our_smtp_is_off()
    {
        // The port is only ours while our listener is on. We used to refuse it either way (502).
        using var factory = new DevEchoFactory
        {
            ProxyEnabled = true,
            ExtraSettings = { ["DevEcho:Smtp:Port"] = _httpPort.ToString(CultureInfo.InvariantCulture) },
        };
        using var admin = factory.CreateClient();
        var proxyPort = factory.Services.GetRequiredService<TrafficProxyStatus>().Port;
        using var app = new HttpClient(new SocketsHttpHandler { Proxy = new WebProxy($"http://127.0.0.1:{proxyPort}") });
        var response = await app.GetAsync($"http://127.0.0.1:{_httpPort}/hello", TestContext.Current.CancellationToken);
        Assert.Equal("{\"message\":\"hello\"}", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Server_sent_events_are_recorded_as_frames()
    {
        using var app = App();
        var text = await app.GetStringAsync($"http://127.0.0.1:{_httpPort}/events", TestContext.Current.CancellationToken);
        Assert.Contains("data: 3", text);

        var page = await WaitForSessionsAsync(p => p.Items.Any(s => s.State == TrafficStates.Done));
        var session = page.Items.Single();
        Assert.Equal("sse", session.Upgrade);

        var frames = (await _admin.GetFromJsonAsync<TrafficFramesDto>($"/admin/api/traffic/sessions/{session.Id}/frames", cancellationToken: TestContext.Current.CancellationToken))!;
        Assert.Equal(3, frames.Items.Count);
        Assert.All(frames.Items, f => Assert.Equal("event", f.Type));
        Assert.Equal("event: tick\ndata: 2", Encoding.UTF8.GetString(Convert.FromBase64String(frames.Items[1].Data)));
    }

    [Fact]
    public async Task WebSocket_frames_are_recorded_both_ways()
    {
        // Through a proxy, .NET tunnels WebSockets with CONNECT even for ws://, so frames are visible once we decrypt.
        (await _admin.PostAsJsonAsync("/admin/api/traffic/decrypt", new { minutes = 5 }, cancellationToken: TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();
        using var socket = new ClientWebSocket();
        socket.Options.Proxy = new WebProxy($"http://127.0.0.1:{ProxyPort}");
        socket.Options.RemoteCertificateValidationCallback = (_, _, _, _) => true;
        await socket.ConnectAsync(new Uri($"wss://localhost:{_httpsPort}/ws"), CancellationToken.None);
        await socket.SendAsync("hi"u8.ToArray(), WebSocketMessageType.Text, true, CancellationToken.None);
        var buffer = new byte[1024];
        var result = await socket.ReceiveAsync(buffer, CancellationToken.None);
        Assert.Equal("pong:hi", Encoding.UTF8.GetString(buffer, 0, result.Count));
        await socket.ReceiveAsync(buffer, CancellationToken.None);
        await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);

        var page = await WaitForSessionsAsync(p => p.Items.Any(s => s.State == TrafficStates.Done));
        var session = page.Items.Single();
        Assert.Equal(TrafficKinds.Https, session.Kind);
        Assert.Equal("websocket", session.Upgrade);
        Assert.Equal(101, session.StatusCode);

        var frames = (await _admin.GetFromJsonAsync<TrafficFramesDto>($"/admin/api/traffic/sessions/{session.Id}/frames", cancellationToken: TestContext.Current.CancellationToken))!;
        Assert.Contains(frames.Items, f => f.Direction == "sent" && f.Type == "text" && Encoding.UTF8.GetString(Convert.FromBase64String(f.Data)) == "hi");
        Assert.Contains(frames.Items, f => f.Direction == "received" && f.Type == "text" && Encoding.UTF8.GetString(Convert.FromBase64String(f.Data)) == "pong:hi");
    }

    [Fact]
    public async Task Excluded_hosts_pass_through_without_being_recorded()
    {
        var saved = await _admin.PutAsJsonAsync("/admin/api/traffic/hosts", new { includeHosts = Array.Empty<string>(), excludeHosts = new[] { "127.0.0.1" } }, cancellationToken: TestContext.Current.CancellationToken);
        saved.EnsureSuccessStatusCode();

        using var app = App();
        Assert.Equal("{\"message\":\"hello\"}", await app.GetStringAsync($"http://127.0.0.1:{_httpPort}/hello", TestContext.Current.CancellationToken));
        await app.GetStringAsync($"http://localhost:{_httpPort}/hello", TestContext.Current.CancellationToken);

        var page = await WaitForSessionsAsync(p => p.Items.Any(s => s.State == TrafficStates.Done));
        Assert.All(page.Items, s => Assert.Equal("localhost", s.Host));
    }

    [Fact]
    public async Task Bad_host_patterns_give_an_errorMessage()
    {
        var response = await _admin.PutAsJsonAsync("/admin/api/traffic/hosts", new { includeHosts = new[] { "https://example.com/x" } }, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("scheme", (await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: TestContext.Current.CancellationToken)).GetProperty("errorMessage").GetString());
    }

    [Fact]
    public async Task The_list_filters_by_host_source_ip_and_destination_ip()
    {
        using var app = App();
        await app.GetStringAsync($"http://127.0.0.1:{_httpPort}/hello", TestContext.Current.CancellationToken);
        await app.GetStringAsync($"http://localhost:{_httpPort}/hello", TestContext.Current.CancellationToken);
        await WaitForSessionsAsync(p => p.Items.Count(s => s.State == TrafficStates.Done) == 2);

        Assert.Single((await WaitForSessionsAsync(_ => true, "?host=localhost")).Items);
        Assert.Equal(2, (await WaitForSessionsAsync(_ => true, "?clientIp=127.0.0")).Total);
        Assert.Equal(0, (await WaitForSessionsAsync(_ => true, "?clientIp=10.")).Total);
        Assert.Equal(0, (await WaitForSessionsAsync(_ => true, "?serverIp=192.168.")).Total);
    }

    [Fact]
    public async Task Replay_sends_the_request_again_and_records_it()
    {
        using var app = App();
        await app.PostAsync($"http://127.0.0.1:{_httpPort}/echo", new StringContent("again"), TestContext.Current.CancellationToken);
        var original = (await WaitForSessionsAsync(p => p.Items.Any(s => s.State == TrafficStates.Done))).Items.Single();

        var replay = await _admin.PostAsync($"/admin/api/traffic/sessions/{original.Id}/replay", null, TestContext.Current.CancellationToken);
        replay.EnsureSuccessStatusCode();
        var id = (await replay.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: TestContext.Current.CancellationToken)).GetProperty("id").GetGuid();
        var detail = (await DetailAsync(id))!;
        Assert.Equal(TrafficKinds.Replay, detail.Kind);
        Assert.Equal(200, detail.StatusCode);
        Assert.Equal("echo:again", Encoding.UTF8.GetString(Convert.FromBase64String(detail.ResponseBody.Data!)));
    }

    [Fact]
    public async Task A_server_we_cannot_reach_gives_the_app_a_502_with_an_errorMessage()
    {
        using var app = App();
        var response = await app.GetAsync("http://127.0.0.1:1/nothing", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Contains("couldn't connect", (await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: TestContext.Current.CancellationToken)).GetProperty("errorMessage").GetString());

        var page = await WaitForSessionsAsync(p => p.Items.Any(s => s.State == TrafficStates.Failed));
        Assert.NotNull(page.Items.Single().Error);
    }

    [Fact]
    public async Task Info_health_and_ca_download()
    {
        var info = (await _admin.GetFromJsonAsync<TrafficInfoDto>("/admin/api/traffic/info", cancellationToken: TestContext.Current.CancellationToken))!;
        Assert.True(info.Listening);
        Assert.Equal(ProxyPort, info.Port);
        Assert.False(info.Decrypting);
        Assert.NotNull(info.Ca);

        var ca = await _admin.GetStringAsync("/admin/api/traffic/ca.crt", TestContext.Current.CancellationToken);
        Assert.StartsWith("-----BEGIN CERTIFICATE-----", ca);

        var health = await _admin.GetStringAsync("/admin/health/ready", TestContext.Current.CancellationToken);
        Assert.Contains("http-proxy", health);

        var clear = await _admin.DeleteAsync("/admin/api/traffic/sessions", TestContext.Current.CancellationToken);
        clear.EnsureSuccessStatusCode();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Plain_http_sent_through_CONNECT_is_recorded_in_full(bool decrypting)
    {
        // Node's NODE_USE_ENV_PROXY (and .NET for ws://) send http:// calls through a CONNECT tunnel.
        if (decrypting)
        {
            (await _admin.PostAsJsonAsync("/admin/api/traffic/decrypt", new { minutes = 5 }, cancellationToken: TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();
        }

        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, ProxyPort, TestContext.Current.CancellationToken);
        var stream = tcp.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"CONNECT 127.0.0.1:{_httpPort} HTTP/1.1\r\nHost: 127.0.0.1:{_httpPort}\r\n\r\n"), TestContext.Current.CancellationToken);
        var reader = new StreamReader(stream, Encoding.ASCII);
        Assert.StartsWith("HTTP/1.1 200", await reader.ReadLineAsync(TestContext.Current.CancellationToken));
        Assert.Equal("", await reader.ReadLineAsync(TestContext.Current.CancellationToken));

        await stream.WriteAsync(Encoding.ASCII.GetBytes($"GET /hello?via=connect HTTP/1.1\r\nHost: 127.0.0.1:{_httpPort}\r\nConnection: close\r\n\r\n"), TestContext.Current.CancellationToken);
        var response = await reader.ReadToEndAsync(TestContext.Current.CancellationToken);
        Assert.StartsWith("HTTP/1.1 200", response);
        Assert.Contains("{\"message\":\"hello\"}", response);

        var page = await WaitForSessionsAsync(p => p.Items.Any(s => s.State == TrafficStates.Done));
        var session = page.Items.Single();
        Assert.Equal(TrafficKinds.Http, session.Kind);
        Assert.Equal("GET", session.Method);
        Assert.Equal($"http://127.0.0.1:{_httpPort}/hello?via=connect", session.Url);
        Assert.Equal(200, session.StatusCode);
    }

    [Fact]
    public async Task Opening_the_proxy_port_as_a_website_explains_what_it_is()
    {
        using var plain = new HttpClient();
        var text = await plain.GetStringAsync($"http://127.0.0.1:{ProxyPort}/", TestContext.Current.CancellationToken);
        Assert.Contains("HTTP_PROXY", text);
    }
}

public sealed class TrafficUnitTests
{
    [Theory]
    [InlineData("example.com", "example.com", true)]
    [InlineData("example.com", "api.example.com", false)]
    [InlineData("*.example.com", "api.example.com", true)]
    [InlineData("*.example.com", "example.com", true)]
    [InlineData("*.example.com", "badexample.com", false)]
    [InlineData("*", "anything", true)]
    public void Host_patterns(string pattern, string host, bool matches) =>
        Assert.Equal(matches, TrafficHostRules.Matches(pattern, host));

    [Fact]
    public void WebSocket_tap_unmasks_frames_split_across_reads()
    {
        var frames = new List<TappedFrame>();
        var tap = new WebSocketTap(1024, frames.Add);
        byte[] mask = [1, 2, 3, 4];
        var payload = "hello"u8.ToArray();
        var masked = payload.Select((b, i) => (byte)(b ^ mask[i % 4])).ToArray();
        byte[] frame = [0x81, (byte)(0x80 | payload.Length), .. mask, .. masked];
        foreach (var b in frame)
        {
            tap.Feed([b]);
        }

        var only = Assert.Single(frames);
        Assert.Equal("text", only.Type);
        Assert.Equal("hello", Encoding.UTF8.GetString(only.Payload));
    }

    [Fact]
    public void Ca_issues_a_leaf_for_a_host_and_an_ip()
    {
        var folder = Path.Combine(Path.GetTempPath(), "devecho-tests", Guid.NewGuid().ToString("N"));
        var ca = SmtpCertificate.LoadOrCreateCa(folder);
        var leaf = TrafficCertificates.Issue(ca, "api.example.test", DateTimeOffset.UtcNow);
        Assert.Equal(ca.Subject, leaf.Issuer);
        Assert.Contains("api.example.test", SmtpCertificate.Names(leaf));
        Assert.True(leaf.HasPrivateKey);
        var ip = TrafficCertificates.Issue(ca, "10.1.2.3", DateTimeOffset.UtcNow);
        Assert.Contains("10.1.2.3", SmtpCertificate.Names(ip));
    }
}
