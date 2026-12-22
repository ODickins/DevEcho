using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Text.Json;
using DevEcho.Server.Data;
using DevEcho.Server.Telemetry;

namespace DevEcho.Server.Traffic;

/// <summary>One app connection to the proxy: plain HTTP requests, a CONNECT tunnel, or a decrypted HTTPS tunnel.</summary>
internal sealed class ProxyConnection(TcpClient client, TrafficProxyServer server, CancellationToken stopping)
{
    private static readonly byte[] ConnectEstablished = "HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray();
    private static readonly byte[] Continue = "HTTP/1.1 100 Continue\r\n\r\n"u8.ToArray();

    private readonly TrafficOptions _options = server.Options;
    private readonly TrafficRecorder _recorder = server.Recorder;
    private readonly TimeProvider _time = server.Time;
    private string? _clientIp;
    private int? _clientPort;
    private Upstream? _upstream;

    /// <summary>
    /// A CONNECT tunnel we read requests from: decrypted HTTPS (<see cref="Tls"/>), or plain HTTP that an app sent through
    /// CONNECT (Node's env proxy does this for http:// URLs). Requests go to <see cref="Host"/>:<see cref="Port"/>.
    /// </summary>
    private sealed record TlsTunnel(string Host, int Port, string ServerName, Guid ConnectionId, CancellationToken Off, bool Tls = true);

    /// <summary>How long a passed-through tunnel waits for the app to speak first, to spot plain HTTP inside it.</summary>
    private static readonly TimeSpan SniffWait = TimeSpan.FromSeconds(1);

    /// <summary>A TLS record starts with 0x16 (handshake); an HTTP request starts with its method in capitals.</summary>
    private static bool LooksLikeHttp(int first) => first is >= 'A' and <= 'Z';

    private sealed class Upstream(string host, int port, bool tls, TcpClient tcp, Stream stream, string? serverIp) : IDisposable
    {
        public string Host => host;
        public int Port => port;
        public bool Tls => tls;
        public Stream Stream => stream;
        public WireReader Reader { get; } = new(stream);
        public string? ServerIp => serverIp;
        public Socket Socket => tcp.Client;
        public double? ConnectMs { get; init; }
        public double? TlsMs { get; init; }

        public bool Matches(string h, int p, bool t) => string.Equals(h, host, StringComparison.OrdinalIgnoreCase) && p == port && t == tls;

        /// <summary>False when the server has closed its end while the connection sat idle.</summary>
        public bool Alive
        {
            get
            {
                try
                {
                    return tcp.Connected && !(tcp.Client.Poll(0, SelectMode.SelectRead) && tcp.Client.Available == 0);
                }
                catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
                {
                    return false;
                }
            }
        }

        public void Dispose()
        {
            stream.Dispose();
            tcp.Dispose();
        }
    }

    public async Task RunAsync()
    {
        using var _ = client;
        client.NoDelay = true;
        if (client.Client.RemoteEndPoint is IPEndPoint remote)
        {
            _clientIp = Plain(remote.Address);
            _clientPort = remote.Port;
        }

        var network = client.GetStream();
        var reader = new WireReader(network);
        try
        {
            HttpHead? head;
            using (var idle = CancellationTokenSource.CreateLinkedTokenSource(stopping))
            {
                idle.CancelAfter(_options.IdleTimeout);
                head = await HttpHead.ReadAsync(reader, idle.Token);
            }

            if (head is null)
            {
                return;
            }

            var (method, target, _) = head.Parts();
            if (string.Equals(method, "CONNECT", StringComparison.OrdinalIgnoreCase))
            {
                await ConnectAsync(reader, network, target);
            }
            else
            {
                await ExchangesAsync(reader, network, head, null);
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException or AuthenticationException)
        {
            server.Logger.LogDebug(ex, "Proxy connection from {Client} ended", _clientIp);
        }
        catch (Exception ex)
        {
            server.Logger.LogWarning(ex, "Proxy connection from {Client} failed", _clientIp);
        }
        finally
        {
            _upstream?.Dispose();
            if (_current is { } unfinished)
            {
                // The connection died (or we stopped) part way through: don't leave the session "Open" for ever.
                Finish(unfinished, _currentStarted, TrafficStates.Failed, "The connection ended before this call finished.", null);
            }
        }
    }

    // ---------------------------------------------------------------- CONNECT

    private async Task ConnectAsync(WireReader reader, NetworkStream network, string target)
    {
        if (!TrySplitAuthority(target, 443, out var host, out var port))
        {
            await WriteErrorAsync(network, 400, "Bad Request", $"We couldn't read the CONNECT target '{target}'. Use host:port.");
            return;
        }

        var record = server.Rules.ShouldRecord(host);
        var on = server.Decryption.OnToken; // read before IsOn, so turning it on in between still closes this tunnel
        if (!record || !server.Decryption.IsOn || server.Certificates.Ca is null)
        {
            await TunnelAsync(reader, network, host, port, record, record && server.Certificates.Ca is not null ? on : CancellationToken.None);
            return;
        }

        var off = server.Decryption.OffToken;
        await network.WriteAsync(ConnectEstablished, stopping);

        int first;
        using (var idle = CancellationTokenSource.CreateLinkedTokenSource(stopping))
        {
            idle.CancelAfter(_options.IdleTimeout);
            first = await reader.PeekAsync(idle.Token);
        }

        if (first < 0)
        {
            return;
        }

        if (LooksLikeHttp(first))
        {
            // Plain HTTP inside the tunnel: nothing to decrypt, record it like any http:// call.
            await ExchangesAsync(reader, network, null, new TlsTunnel(host, port, host, Guid.CreateVersion7(), CancellationToken.None, Tls: false));
            return;
        }

        // We finish the handshake ourselves, with a certificate for the name the app asked for (SNI).
        var serverName = host;
        var ssl = new SslStream(new WireStream(reader), leaveInnerStreamOpen: false);
        await using var _ = ssl;
        var started = _time.GetTimestamp();
        try
        {
            using var handshake = CancellationTokenSource.CreateLinkedTokenSource(stopping);
            handshake.CancelAfter(TimeSpan.FromSeconds(30));
            await ssl.AuthenticateAsServerAsync((_, hello, _, _) =>
            {
                if (!string.IsNullOrEmpty(hello.ServerName))
                {
                    serverName = hello.ServerName;
                }

                return ValueTask.FromResult(new SslServerAuthenticationOptions
                {
                    ServerCertificateContext = server.Certificates.For(serverName),
                    ApplicationProtocols = [SslApplicationProtocol.Http11],
                    ClientCertificateRequired = false,
                    CertificateRevocationCheckMode = System.Security.Cryptography.X509Certificates.X509RevocationMode.NoCheck,
                });
            }, null, handshake.Token);
        }
        catch (Exception ex) when (ex is AuthenticationException or IOException or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            var failed = CreateSession(TrafficKinds.Https, serverName, port, "CONNECT", $"{serverName}:{port}", null);
            failed.DurationMs = Elapsed(started);
            failed.State = TrafficStates.Failed;
            failed.Error = $"The app didn't accept our certificate for {serverName}, so we couldn't decrypt. Trust the DevEcho CA " +
                $"(Connection settings on the Traffic page), or add {serverName} to the excluded hosts. Details: {Inner(ex)}";
            _recorder.Save(failed);
            return;
        }

        var tunnel = new TlsTunnel(host, port, serverName, Guid.CreateVersion7(), off);
        await ExchangesAsync(new WireReader(ssl), ssl, null, tunnel);
    }

    /// <summary>Passes a CONNECT tunnel through without decrypting, counting bytes each way.</summary>
    /// <param name="decryptionOn">Closes the tunnel when decryption goes on, so the app reconnects and is decrypted.</param>
    private async Task TunnelAsync(WireReader reader, NetworkStream network, string host, int port, bool record, CancellationToken decryptionOn)
    {
        if (await server.Network.IsOwnWebPortAsync(host, port, stopping))
        {
            // A tunnel to our own web port: only plain HTTP may go through (each request is checked, so mocks work
            // and the admin path stays out of reach). Anything else is closed.
            await network.WriteAsync(ConnectEstablished, stopping);
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(stopping);
            wait.CancelAfter(_options.IdleTimeout);
            if (LooksLikeHttp(await reader.PeekAsync(wait.Token)))
            {
                await ExchangesAsync(reader, network, null, new TlsTunnel(host, port, host, Guid.CreateVersion7(), CancellationToken.None, Tls: false));
            }

            return;
        }

        // A tunnel we can't see into: one span for its whole life. The CONNECT request carries no trace context.
        using var activity = DevEchoTelemetry.StartRoot(ProxySpanName + "CONNECT", ActivityKind.Server);
        activity?.SetTag("http.request.method", "CONNECT");
        activity?.SetTag("server.address", host);
        activity?.SetTag("server.port", port);
        activity?.SetTag("client.address", _clientIp);
        activity?.SetTag(DevEchoTelemetry.TrafficDecrypted, false);
        var session = record ? NewSession(TrafficKinds.Tunnel, host, port, "CONNECT", $"{host}:{port}", null) : null;
        var started = _time.GetTimestamp();
        Upstream upstream;
        try
        {
            upstream = await ConnectUpstreamAsync(host, port, tls: false, serverName: null, stopping, httpChecked: false);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or SocketException)
        {
            if (session is not null)
            {
                _recorder.Save(session);
            }

            await WriteErrorAsync(network, 502, "Bad Gateway", ex.Message);
            Finish(session, started, TrafficStates.Failed, ex.Message, 502);
            return;
        }

        await network.WriteAsync(ConnectEstablished, stopping);

        // Most apps speak first. If what they send is plain HTTP, record it in full on the connection we just opened.
        // Otherwise (TLS, or a protocol where the server speaks first) we pass the bytes through untouched.
        using var pumps = CancellationTokenSource.CreateLinkedTokenSource(stopping, decryptionOn);
        var peek = record ? reader.PeekAsync(pumps.Token).AsTask() : Task.FromResult(-1);
        if (record && await Task.WhenAny(peek, Task.Delay(SniffWait, _time, stopping)) == peek && LooksLikeHttp(await peek))
        {
            _upstream = upstream;
            await ExchangesAsync(reader, network, null, new TlsTunnel(host, port, host, Guid.CreateVersion7(), CancellationToken.None, Tls: false));
            return;
        }

        using var _ = upstream;
        if (session is not null)
        {
            session.StatusCode = 200;
            session.ServerIp = upstream.ServerIp;
            session.ConnectMs = upstream.ConnectMs;
            _recorder.Save(session);
        }

        long sent = 0, received = 0;
        pumps.CancelAfter(_options.TunnelIdleTimeout); // pushed back on every chunk; closes a tunnel nobody uses
        var up = PumpAfterAsync(peek, () => PumpAsync(reader.ReadAsync, upstream.Stream, n => { Interlocked.Add(ref sent, n); pumps.CancelAfter(_options.TunnelIdleTimeout); }, null, upstream.Socket, pumps.Token));
        var down = PumpAsync(upstream.Reader.ReadAsync, network, n => { Interlocked.Add(ref received, n); pumps.CancelAfter(_options.TunnelIdleTimeout); }, null, client.Client, pumps.Token);
        var first = await Task.WhenAny(up, down);
        if (first.IsFaulted)
        {
            await pumps.CancelAsync();
        }

        await Task.WhenAll(up.ContinueWith(_ => { }), down.ContinueWith(_ => { }));
        if (session is not null)
        {
            session.BytesSent = sent;
            session.BytesReceived = received;
            Finish(session, started, TrafficStates.Done, null, 200);
        }
    }

    /// <summary>Starts the app-to-server pump once the sniffing read has finished, so the two never read at once.</summary>
    private static async Task PumpAfterAsync(Task<int> peek, Func<Task> pump)
    {
        try
        {
            await peek;
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
        {
        }

        await pump();
    }

    // ---------------------------------------------------------------- HTTP exchanges

    private async Task ExchangesAsync(WireReader reader, Stream stream, HttpHead? first, TlsTunnel? tunnel)
    {
        while (true)
        {
            var head = first;
            first = null;
            if (head is null)
            {
                // Between requests: close when idle too long, when we stop, or when decryption goes off (the app
                // reconnects, and from then on it is passed through untouched).
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(stopping, tunnel?.Off ?? CancellationToken.None);
                wait.CancelAfter(_options.IdleTimeout);
                try
                {
                    head = await HttpHead.ReadAsync(reader, wait.Token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                if (head is null)
                {
                    return;
                }
            }

            if (!await ExchangeAsync(reader, stream, head, tunnel))
            {
                return;
            }
        }
    }

    /// <summary>Forwards one request and its response. Returns false when the connection must close afterwards.</summary>
    private async Task<bool> ExchangeAsync(WireReader clientReader, Stream clientStream, HttpHead head, TlsTunnel? tunnel)
    {
        // A span per call, joined to the app's trace when its request carries trace context. We never change the
        // request itself: the server still sees the app's own traceparent.
        var (method, target, _) = head.Parts();
        using var activity = DevEchoTelemetry.StartFromHeaders(ProxySpanName + method, ActivityKind.Server, head.Get);
        if (activity is not null)
        {
            activity.SetTag("http.request.method", method);
            activity.SetTag("network.protocol.name", "http");
            activity.SetTag(DevEchoTelemetry.TrafficDecrypted, tunnel is { Tls: true });
            if (tunnel is not null)
            {
                activity.SetTag("server.address", tunnel.ServerName);
                activity.SetTag("server.port", tunnel.Port);
            }
            else if (Uri.TryCreate(target, UriKind.Absolute, out var uri))
            {
                activity.SetTag("server.address", uri.Host);
                activity.SetTag("server.port", uri.Port);
            }

            activity.SetTag("client.address", _clientIp);
        }

        try
        {
            return await ExchangeCoreAsync(clientReader, clientStream, head, tunnel);
        }
        catch (Exception ex)
        {
            activity.Fail(ex);
            throw;
        }
    }

    private const string ProxySpanName = "proxy ";

    private async Task<bool> ExchangeCoreAsync(WireReader clientReader, Stream clientStream, HttpHead head, TlsTunnel? tunnel)
    {
        var started = _time.GetTimestamp();
        var (method, target, version) = head.Parts();

        string host, path, url;
        int port;
        bool tls;
        if (tunnel is not null)
        {
            (host, port, tls, path) = (tunnel.ServerName, tunnel.Port, tunnel.Tls, target);
            url = (tls ? "https://" + Authority(host, port, 443) : "http://" + Authority(host, port, 80))
                + (target.StartsWith('/') ? target : "/" + target);
        }
        else if (!TryParseAbsolute(target, out var scheme, out host, out port, out path))
        {
            if (target.StartsWith('/') || target == "*")
            {
                // Someone opened the proxy port as a website.
                await WriteInfoAsync(clientStream);
                return false;
            }

            await WriteErrorAsync(clientStream, 400, "Bad Request", $"We couldn't read the request target '{target}'. A proxy request needs a full URL.");
            return false;
        }
        else
        {
            tls = scheme == "https";
            url = target;
            if (IsSelf(host, port))
            {
                await WriteInfoAsync(clientStream);
                return false;
            }
        }

        // DevEcho's own mocks can be reached through the proxy (apps in other containers often do), its admin path can't.
        if (Uri.TryCreate(url, UriKind.Absolute, out var targetUri)
            && await server.Network.RefuseHttpAsync(targetUri, stopping) is { } refusal)
        {
            await WriteErrorAsync(clientStream, 403, "Forbidden", refusal);
            return false;
        }

        var record = tunnel is not null || server.Rules.ShouldRecord(host);
        var session = record
            ? NewSession(tunnel is { Tls: true } ? TrafficKinds.Https : TrafficKinds.Http, host, port, method, url, tunnel?.ConnectionId)
            : null;
        if (session is not null)
        {
            session.HttpVersion = version;
            session.RequestHeaders = head.ToJson();
            session.RequestContentType = head.Get("Content-Type");
            _recorder.Save(session);
        }

        // What we send on: origin-form target, without the proxy's own headers.
        var outgoing = new HttpHead { StartLine = $"{method} {path} {version}" };
        outgoing.Headers.AddRange(head.Headers);
        outgoing.Remove("Proxy-Connection");
        outgoing.Remove("Proxy-Authorization");
        var expectContinue = head.Get("Expect")?.Contains("100-continue", StringComparison.OrdinalIgnoreCase) == true;
        if (expectContinue)
        {
            outgoing.Remove("Expect");
        }

        var webSocket = head.HasToken("Upgrade", "websocket");
        if (webSocket && session is not null)
        {
            // No permessage-deflate while we record, so frames stay readable.
            outgoing.Remove("Sec-WebSocket-Extensions");
        }

        BodyFraming requestFraming;
        long requestLength;
        try
        {
            requestFraming = HttpBody.RequestFraming(head, out requestLength);
        }
        catch (HttpWireException ex)
        {
            await WriteErrorAsync(clientStream, 400, "Bad Request", ex.Message);
            Finish(session, started, TrafficStates.Failed, ex.Message, 400);
            return false;
        }

        if (requestFraming == BodyFraming.Chunked)
        {
            outgoing.Remove("Content-Length"); // never both: the server could frame the body differently from us
        }

        var requestClose = head.HasToken("Connection", "close") || (version == "HTTP/1.0" && !head.HasToken("Connection", "keep-alive"));
        var requestCapture = new BodyCapture(_options.MaxCapturedBodyLength);
        var requestBytes = outgoing.Serialize();

        using var exchange = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        exchange.CancelAfter(_options.ResponseTimeout);
        var token = exchange.Token;

        Upstream upstream;
        HttpHead? response = null;
        try
        {
            var reused = false;
            for (var attempt = 0; ; attempt++)
            {
                (upstream, reused) = await GetUpstreamAsync(host, tunnel?.Host ?? host, port, tls, token);
                if (session is not null)
                {
                    session.ServerIp = upstream.ServerIp;
                    session.ConnectMs ??= reused ? null : upstream.ConnectMs;
                    session.TlsMs ??= reused ? null : upstream.TlsMs;
                }

                try
                {
                    await upstream.Stream.WriteAsync(requestBytes, token);
                    if (attempt == 0)
                    {
                        if (expectContinue)
                        {
                            await clientStream.WriteAsync(Continue, token);
                        }

                        await HttpBody.CopyAsync(clientReader, upstream.Stream, requestFraming, requestLength, requestCapture, null, token);
                    }

                    await upstream.Stream.FlushAsync(token);
                    response = await ReadResponseHeadAsync(upstream, clientStream, token);
                }
                catch (IOException) when (reused && attempt == 0 && requestFraming == BodyFraming.None)
                {
                    response = null;
                }

                // A kept-alive connection the server had already closed: try once more on a fresh one.
                if (response is null && reused && attempt == 0 && requestFraming == BodyFraming.None)
                {
                    DropUpstream();
                    continue;
                }

                break;
            }

            if (response is null)
            {
                throw new HttpWireException($"{host} closed the connection without answering.");
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or TimeoutException or AuthenticationException or OperationCanceledException && !stopping.IsCancellationRequested)
        {
            var message = ex is OperationCanceledException
                ? $"{host} didn't answer within {_options.ResponseTimeout.TotalSeconds:0} seconds."
                : ex.Message;
            DropUpstream();
            if (session is not null)
            {
                session.RequestBody = requestCapture.ToArray();
                session.RequestBodySize = requestCapture.Total;
                session.RequestBodyTruncated = requestCapture.Truncated;
                session.BytesSent = requestBytes.Length + requestCapture.Total;
            }

            Finish(session, started, TrafficStates.Failed, message, 502);
            await WriteErrorAsync(clientStream, 502, "Bad Gateway", message);
            return false;
        }

        var (responseVersion, statusText, reason) = response.Parts();
        var status = int.TryParse(statusText, NumberStyles.None, CultureInfo.InvariantCulture, out var s) ? s : 502;
        var responseHeadBytes = response.Serialize();
        if (session is not null)
        {
            session.TimeToFirstByteMs = Elapsed(started);
            session.StatusCode = status;
            session.ReasonPhrase = reason;
            session.ResponseHeaders = response.ToJson();
            session.ResponseContentType = response.Get("Content-Type");
            session.RequestBody = requestCapture.ToArray();
            session.RequestBodySize = requestCapture.Total;
            session.RequestBodyTruncated = requestCapture.Truncated;
            session.BytesSent = requestBytes.Length + requestCapture.Total;
            session.BytesReceived = responseHeadBytes.Length;
        }

        // The body can stream for as long as it keeps moving (downloads, server-sent events); it's only cut off after
        // TunnelIdleTimeout with no bytes. Each chunk pushes the deadline back.
        var idle = _options.TunnelIdleTimeout;
        exchange.CancelAfter(idle);
        await clientStream.WriteAsync(responseHeadBytes, token);
        await clientStream.FlushAsync(token);

        if (status == 101)
        {
            if (session is not null)
            {
                session.Upgrade = webSocket ? "websocket" : response.Get("Upgrade");
                _recorder.Save(session);
            }

            await UpgradedAsync(clientReader, clientStream, upstream, session, webSocket, started);
            DropUpstream();
            return false;
        }

        BodyFraming responseFraming;
        long responseLength;
        try
        {
            responseFraming = HttpBody.ResponseFraming(response, method, status, out responseLength);
        }
        catch (HttpWireException ex)
        {
            DropUpstream();
            Finish(session, started, TrafficStates.Failed, $"The server's response can't be framed safely: {ex.Message}", status);
            return false;
        }
        var responseCapture = new BodyCapture(_options.MaxCapturedBodyLength);
        Action<ReadOnlyMemory<byte>>? tap = null;
        if (session is not null)
        {
            if (response.Get("Content-Type")?.StartsWith("text/event-stream", StringComparison.OrdinalIgnoreCase) == true)
            {
                session.Upgrade = "sse";
                var events = new ServerSentEventTap(_options.MaxFramePayload, f => _recorder.AddFrame(session, "received", f));
                tap = data => events.Feed(data.Span);
            }

            _recorder.Save(session);
        }

        var inner = tap;
        tap = data =>
        {
            exchange.CancelAfter(idle);
            inner?.Invoke(data);
        };

        string? error = null;
        try
        {
            await HttpBody.CopyAsync(upstream.Reader, clientStream, responseFraming, responseLength, responseCapture, tap, token);
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException)
        {
            error = ex is OperationCanceledException
                ? stopping.IsCancellationRequested
                    ? "We stopped while the response was still arriving."
                    : $"The response stopped arriving for {idle.TotalSeconds:0} seconds, so we closed it."
                : $"The response was cut short: {ex.Message}";
        }

        if (session is not null)
        {
            session.ResponseBody = responseCapture.ToArray();
            session.ResponseBodySize = responseCapture.Total;
            session.ResponseBodyTruncated = responseCapture.Truncated;
            session.BytesReceived = responseHeadBytes.Length + responseCapture.Total;
        }

        Finish(session, started, error is null ? TrafficStates.Done : TrafficStates.Failed, error, status);

        var responseClose = error is not null
            || responseFraming == BodyFraming.UntilClose
            || response.HasToken("Connection", "close")
            || (responseVersion == "HTTP/1.0" && !response.HasToken("Connection", "keep-alive"));
        if (responseClose || requestClose)
        {
            DropUpstream();
            return false;
        }

        return true;
    }

    /// <summary>Reads the final response head, passing interim ones (100 Continue, 103 Early Hints) straight to the app.</summary>
    private static async Task<HttpHead?> ReadResponseHeadAsync(Upstream upstream, Stream clientStream, CancellationToken cancellationToken)
    {
        while (true)
        {
            var head = await HttpHead.ReadAsync(upstream.Reader, cancellationToken);
            if (head is null)
            {
                return null;
            }

            var status = int.TryParse(head.Parts().Second, NumberStyles.None, CultureInfo.InvariantCulture, out var s) ? s : 0;
            if (status is >= 100 and < 200 && status != 101)
            {
                await clientStream.WriteAsync(head.Serialize(), cancellationToken);
                continue;
            }

            return head;
        }
    }

    /// <summary>After 101 Switching Protocols: bytes flow both ways; WebSocket frames are recorded as they pass.</summary>
    private async Task UpgradedAsync(WireReader clientReader, Stream clientStream, Upstream upstream, TrafficSession? session, bool webSocket, long started)
    {
        Action<ReadOnlyMemory<byte>>? upTap = null, downTap = null;
        if (session is not null && webSocket)
        {
            var sent = new WebSocketTap(_options.MaxFramePayload, f => _recorder.AddFrame(session, "sent", f));
            var received = new WebSocketTap(_options.MaxFramePayload, f => _recorder.AddFrame(session, "received", f));
            upTap = d => sent.Feed(d.Span);
            downTap = d => received.Feed(d.Span);
        }

        long bytesUp = 0, bytesDown = 0;
        using var pumps = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        var idle = _options.TunnelIdleTimeout;
        pumps.CancelAfter(idle); // pushed back on every chunk; closes an upgraded connection nobody uses
        var up = PumpAsync(clientReader.ReadAsync, upstream.Stream, n => { Interlocked.Add(ref bytesUp, n); pumps.CancelAfter(idle); }, upTap, null, pumps.Token);
        var down = PumpAsync(upstream.Reader.ReadAsync, clientStream, n => { Interlocked.Add(ref bytesDown, n); pumps.CancelAfter(idle); }, downTap, null, pumps.Token);

        // Once either side is done (a close frame, a dropped connection), give the other a moment, then close both.
        await Task.WhenAny(up, down);
        await Task.WhenAny(Task.WhenAll(up, down), Task.Delay(TimeSpan.FromSeconds(2), stopping)).ContinueWith(_ => { });
        await pumps.CancelAsync();
        await Task.WhenAll(up.ContinueWith(_ => { }), down.ContinueWith(_ => { }));

        if (session is not null)
        {
            session.BytesSent += bytesUp;
            session.BytesReceived += bytesDown;
            Finish(session, started, TrafficStates.Done, null, 101);
        }
    }

    /// <summary>Copies one direction until it ends. On a clean end, half-closes the other side so it sees the end too.</summary>
    private static async Task PumpAsync(
        Func<Memory<byte>, CancellationToken, ValueTask<int>> read, Stream to, Action<int> count,
        Action<ReadOnlyMemory<byte>>? tap, Socket? halfClose, CancellationToken cancellationToken)
    {
        var buffer = new byte[16 * 1024];
        while (true)
        {
            var n = await read(buffer, cancellationToken);
            if (n == 0)
            {
                try
                {
                    halfClose?.Shutdown(SocketShutdown.Send);
                }
                catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
                {
                }

                return;
            }

            count(n);
            if (tap is not null)
            {
                try
                {
                    tap(buffer.AsMemory(0, n));
                }
                catch (Exception)
                {
                    // A frame we can't read (bad length, broken framing) only stops the recording, never the traffic.
                    tap = null;
                }
            }

            await to.WriteAsync(buffer.AsMemory(0, n), cancellationToken);
            await to.FlushAsync(cancellationToken);
        }
    }

    // ---------------------------------------------------------------- upstream connections

    private async Task<(Upstream Upstream, bool Reused)> GetUpstreamAsync(string serverName, string connectHost, int port, bool tls, CancellationToken cancellationToken)
    {
        if (_upstream is { } existing && existing.Matches(connectHost, port, tls) && existing.Alive)
        {
            return (existing, true);
        }

        DropUpstream();
        _upstream = await ConnectUpstreamAsync(connectHost, port, tls, serverName, cancellationToken);
        return (_upstream, false);
    }

    private void DropUpstream()
    {
        _upstream?.Dispose();
        _upstream = null;
    }

    /// <param name="httpChecked">True when the caller sends HTTP whose path was checked (not our admin path); raw tunnels can't be checked.</param>
    private async Task<Upstream> ConnectUpstreamAsync(string host, int port, bool tls, string? serverName, CancellationToken cancellationToken, bool httpChecked = true)
    {
        var started = _time.GetTimestamp();
        using var connect = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        connect.CancelAfter(_options.ConnectTimeout);
        Socket socket;
        try
        {
            // Resolves the name ourselves and connects to an allowed address only (no cloud metadata, not our own ports).
            socket = await server.Network.ConnectAsync(host.Trim('[', ']'), port, httpChecked, connect.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"We couldn't connect to {host}:{port} within {_options.ConnectTimeout.TotalSeconds:0} seconds.");
        }
        catch (ArgumentException ex)
        {
            throw new IOException($"We couldn't connect to '{host}:{port}': {ex.Message}", ex);
        }

        var tcp = new TcpClient { Client = socket, NoDelay = true };
        SslStream? ssl = null;
        try
        {
            var connectMs = Elapsed(started);
            var serverIp = socket.RemoteEndPoint is IPEndPoint remote ? Plain(remote.Address) : null;
            Stream stream = tcp.GetStream();
            double? tlsMs = null;
            if (tls)
            {
                var name = serverName ?? host;
                ssl = new SslStream(stream, leaveInnerStreamOpen: false);
                SslPolicyErrors seen = SslPolicyErrors.None;
                var tlsStarted = _time.GetTimestamp();
                try
                {
                    await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                    {
                        // An IP address as the target host: no SNI is sent, and the certificate must name that address.
                        TargetHost = name.Trim('[', ']'),
                        ApplicationProtocols = [SslApplicationProtocol.Http11],
                        CertificateRevocationCheckMode = System.Security.Cryptography.X509Certificates.X509RevocationMode.NoCheck,
                        RemoteCertificateValidationCallback = (_, _, _, errors) =>
                        {
                            seen = errors;
                            return errors == SslPolicyErrors.None || _options.IgnoreUpstreamCertificateErrors;
                        },
                    }, connect.Token);
                }
                catch (AuthenticationException ex)
                {
                    throw new IOException(seen != SslPolicyErrors.None
                        ? $"{name}'s certificate isn't trusted ({seen}). For a dev server with its own certificate, set DevEcho__HttpProxy__IgnoreUpstreamCertificateErrors=true."
                        : $"We couldn't start TLS with {name}: {Inner(ex)}", ex);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new TimeoutException($"{name} didn't finish the TLS handshake within {_options.ConnectTimeout.TotalSeconds:0} seconds.");
                }

                tlsMs = Elapsed(tlsStarted);
                stream = ssl;
            }

            return new Upstream(host, port, tls, tcp, stream, serverIp) { ConnectMs = connectMs, TlsMs = tlsMs };
        }
        catch
        {
            // Whatever went wrong (timeout, reset, bad certificate), the socket goes with it.
            if (ssl is not null)
            {
                await ssl.DisposeAsync();
            }

            tcp.Dispose();
            throw;
        }
    }

    // ---------------------------------------------------------------- recording and helpers

    /// <summary>The session being recorded on this connection, until it is finished; closed as failed if the connection dies first.</summary>
    private TrafficSession? _current;
    private long _currentStarted;

    private TrafficSession NewSession(string kind, string host, int port, string method, string url, Guid? connectionId)
    {
        var session = CreateSession(kind, host, port, method, url, connectionId);
        _current = session;
        _currentStarted = _time.GetTimestamp();
        return session;
    }

    private TrafficSession CreateSession(string kind, string host, int port, string method, string url, Guid? connectionId) => new()
    {
        Id = OrderedId.New(),
        StartedAt = _time.GetUtcNow().UtcDateTime,
        Kind = kind,
        State = TrafficStates.Open,
        ConnectionId = connectionId,
        ClientIp = _clientIp,
        ClientPort = _clientPort,
        Host = host.Trim('[', ']').TrimEnd('.').ToLowerInvariant(),
        Port = port,
        Method = method,
        Url = url.Length > 8192 ? url[..8192] : url,
    };

    private void Finish(TrafficSession? session, long started, string state, string? error, int? status)
    {
        // The proxy span this call or tunnel runs in (see ExchangeAsync and TunnelAsync), if we're traced.
        if (Activity.Current is { } activity && activity.Source == DevEchoTelemetry.Source
            && activity.OperationName.StartsWith(ProxySpanName, StringComparison.Ordinal))
        {
            activity.SetTag("http.response.status_code", status ?? session?.StatusCode);
            activity.SetTag(DevEchoTelemetry.TrafficRecorded, session is not null);
            activity.SetTag(DevEchoTelemetry.TrafficSessionId, session?.Id.ToString());
            if (state == TrafficStates.Failed)
            {
                activity.Fail(error);
            }
        }

        if (session is null)
        {
            return;
        }

        if (ReferenceEquals(_current, session))
        {
            _current = null;
        }

        session.State = state;
        session.Error = error is { Length: > 4000 } ? error[..4000] : error;
        session.StatusCode ??= status;
        session.DurationMs = Elapsed(started);
        _recorder.Save(session);
    }

    private double Elapsed(long started) => Math.Round(_time.GetElapsedTime(started).TotalMilliseconds, 1);

    private bool IsSelf(string host, int port) =>
        port == server.Status.Port
        && (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) || (IPAddress.TryParse(host.Trim('[', ']'), out var ip) && IPAddress.IsLoopback(ip)));

    private static async Task WriteErrorAsync(Stream stream, int status, string reason, string message)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(new { errorMessage = message });
        var head = $"HTTP/1.1 {status} {reason}\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\nX-DevEcho-Proxy: error\r\n\r\n";
        try
        {
            await stream.WriteAsync(Encoding.ASCII.GetBytes(head));
            await stream.WriteAsync(body);
            await stream.FlushAsync();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException)
        {
        }
    }

    private static async Task WriteInfoAsync(Stream stream)
    {
        var body = Encoding.UTF8.GetBytes(
            "This is DevEcho's HTTP proxy. It isn't a website: point your app's HTTP_PROXY and HTTPS_PROXY at this address, " +
            "then watch its requests on the Traffic page of the admin UI.\n");
        var head = $"HTTP/1.1 200 OK\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head));
        await stream.WriteAsync(body);
        await stream.FlushAsync();
    }

    /// <summary>"http://host:port/path?q" into its parts. Only http and https.</summary>
    internal static bool TryParseAbsolute(string target, out string scheme, out string host, out int port, out string path)
    {
        scheme = host = path = string.Empty;
        port = 0;
        var marker = target.IndexOf("://", StringComparison.Ordinal);
        if (marker <= 0)
        {
            return false;
        }

        scheme = target[..marker].ToLowerInvariant();
        if (scheme is not ("http" or "https"))
        {
            return false;
        }

        var rest = target[(marker + 3)..];
        var slash = rest.IndexOfAny(['/', '?']);
        var authority = slash < 0 ? rest : rest[..slash];
        path = slash < 0 ? "/" : rest[slash] == '?' ? "/" + rest[slash..] : rest[slash..];
        var at = authority.LastIndexOf('@');
        if (at >= 0)
        {
            authority = authority[(at + 1)..];
        }

        return TrySplitAuthority(authority, scheme == "https" ? 443 : 80, out host, out port);
    }

    /// <summary>"host:port", "[::1]:port" or "host" into host and port.</summary>
    internal static bool TrySplitAuthority(string authority, int defaultPort, out string host, out int port)
    {
        host = string.Empty;
        port = defaultPort;
        if (string.IsNullOrWhiteSpace(authority))
        {
            return false;
        }

        if (authority.StartsWith('['))
        {
            var close = authority.IndexOf(']');
            if (close < 0)
            {
                return false;
            }

            host = authority[1..close];
            var after = authority[(close + 1)..];
            return after.Length == 0 || (after[0] == ':' && int.TryParse(after[1..], NumberStyles.None, CultureInfo.InvariantCulture, out port) && port is > 0 and < 65536);
        }

        var colon = authority.LastIndexOf(':');
        if (colon < 0)
        {
            host = authority;
            return true;
        }

        host = authority[..colon];
        return host.Length > 0 && int.TryParse(authority[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out port) && port is > 0 and < 65536;
    }

    private static string Authority(string host, int port, int defaultPort)
    {
        var name = host.Contains(':') ? $"[{host}]" : host;
        return port == defaultPort ? name : $"{name}:{port}";
    }

    private static string Plain(IPAddress address) => (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).ToString();

    private static string Inner(Exception ex) => ex.InnerException is { } inner ? $"{ex.Message} ({inner.Message})" : ex.Message;
}
