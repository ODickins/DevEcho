using System.Net;
using System.Net.Sockets;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using DevEcho.Server.Telemetry;

namespace DevEcho.Server.Traffic;

/// <summary>What the Traffic page shows about the proxy listener.</summary>
public sealed class TrafficProxyStatus
{
    public bool Listening { get; set; }

    public string? Error { get; set; }

    /// <summary>The port we actually listen on (differs from the setting when it is 0, as in tests).</summary>
    public int Port { get; set; }

    private int _connections;

    public int OpenConnections => Volatile.Read(ref _connections);

    public void ConnectionOpened() => Interlocked.Increment(ref _connections);

    public void ConnectionClosed() => Interlocked.Decrement(ref _connections);
}

/// <summary>
/// The debugging proxy: a forward HTTP proxy on its own port. Plain http:// requests are recorded in full. HTTPS
/// (CONNECT) is passed through untouched, recording only host, port, timing and bytes, unless decryption is on;
/// then we finish the TLS handshake ourselves with a certificate from our CA, and record every request and response.
/// </summary>
public sealed class TrafficProxyServer(
    IDbContextFactory<TrafficDbContext> dbFactory,
    TrafficRecorder recorder,
    TrafficDecryption decryption,
    TrafficCertificates certificates,
    TrafficHostRules rules,
    TrafficProxyStatus status,
    DevEcho.Server.Calls.NetworkRules network,
    IOptions<TrafficOptions> options,
    TimeProvider timeProvider,
    ILogger<TrafficProxyServer> logger) : IHostedService
{
    private CancellationTokenSource? _stopping;
    private TcpListener? _listener;
    private Task? _accepting;
    private SemaphoreSlim? _slots;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<IPAddress, int> _perClient = new();

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        // Runs before the web server takes requests, so the Traffic API always finds its tables.
        using (DevEchoTelemetry.StartRoot("traffic database startup"))
        await using (var db = await dbFactory.CreateDbContextAsync(cancellationToken))
        {
            await db.Database.MigrateAsync(cancellationToken);
            await rules.LoadAsync(db, cancellationToken);
        }

        var settings = options.Value;
        if (!settings.Enabled)
        {
            logger.LogInformation("HTTP proxy is off (DevEcho:HttpProxy:Enabled=false)");
            return;
        }

        try
        {
            _listener = Listen(settings.Port);
        }
        catch (Exception ex)
        {
            status.Error = $"We couldn't listen on port {settings.Port}: {ex.Message}";
            logger.LogError(ex, "HTTP proxy couldn't start");
            return;
        }

        status.Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        network.AddServicePort(status.Port);
        _slots = new SemaphoreSlim(Math.Max(1, settings.MaxConnections));
        status.Listening = true;
        status.Error = null;
        _stopping = new CancellationTokenSource();
        _accepting = AcceptAsync(_listener, _stopping.Token);
        logger.LogInformation("HTTP proxy listening on port {Port}", status.Port);
    }

    private static TcpListener Listen(int port)
    {
        // IPv4 and IPv6 together where the host has IPv6; plain IPv4 where it doesn't (some containers).
        try
        {
            var dual = new TcpListener(IPAddress.IPv6Any, port);
            dual.Server.DualMode = true;
            dual.Start(512);
            return dual;
        }
        catch (SocketException)
        {
            var v4 = new TcpListener(IPAddress.Any, port);
            v4.Start(512);
            return v4;
        }
    }

    private async Task AcceptAsync(TcpListener listener, CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
            {
                if (stoppingToken.IsCancellationRequested)
                {
                    break;
                }

                logger.LogWarning(ex, "HTTP proxy accept failed");
                continue;
            }

            var remote = (client.Client.RemoteEndPoint as IPEndPoint)?.Address;
            var plain = remote is { IsIPv4MappedToIPv6: true } ? remote.MapToIPv4() : remote;
            if (!network.AllowsProxyClient(plain))
            {
                // Not one of DevEcho__HttpProxy__AllowedClients: close without a word, like a firewall would.
                logger.LogWarning("HTTP proxy refused a connection from {Client} (not in DevEcho:HttpProxy:AllowedClients)", plain);
                client.Dispose();
                continue;
            }

            var key = plain ?? IPAddress.None;
            if (_perClient.AddOrUpdate(key, 1, (_, n) => n + 1) > Math.Max(1, options.Value.MaxConnectionsPerClient))
            {
                Leave(key);
                client.Dispose();
                continue;
            }

            // Past MaxConnections, wait for a free slot before taking more.
            try
            {
                await _slots!.WaitAsync(stoppingToken);
            }
            catch (OperationCanceledException)
            {
                Leave(key);
                client.Dispose();
                break;
            }

            _ = Task.Run(async () =>
            {
                status.ConnectionOpened();
                try
                {
                    var connection = new ProxyConnection(client, this, stoppingToken);
                    await connection.RunAsync();
                }
                catch (Exception ex)
                {
                    logger.LogDebug(ex, "Proxy connection ended with an error");
                }
                finally
                {
                    status.ConnectionClosed();
                    Leave(key);
                    _slots.Release();
                }
            }, CancellationToken.None);
        }

        status.Listening = false;
    }

    private void Leave(IPAddress key)
    {
        if (_perClient.AddOrUpdate(key, 0, (_, n) => n - 1) <= 0)
        {
            _perClient.TryRemove(new KeyValuePair<IPAddress, int>(key, 0));
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        // The host can call StopAsync more than once (WebApplicationFactory does); only the first call stops the listener.
        var stopping = Interlocked.Exchange(ref _stopping, null);
        if (stopping is null)
        {
            return;
        }

        await stopping.CancelAsync();
        _listener?.Stop();
        if (_accepting is not null)
        {
            await Task.WhenAny(_accepting, Task.Delay(Timeout.Infinite, cancellationToken)).ConfigureAwait(false);
        }

        status.Listening = false;
        stopping.Dispose();
    }

    internal TrafficRecorder Recorder => recorder;
    internal TrafficDecryption Decryption => decryption;
    internal TrafficCertificates Certificates => certificates;
    internal TrafficHostRules Rules => rules;
    internal DevEcho.Server.Calls.NetworkRules Network => network;
    internal TrafficProxyStatus Status => status;
    internal TrafficOptions Options => options.Value;
    internal TimeProvider Time => timeProvider;
    internal ILogger Logger => logger;
}
