using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using DevEcho.Server.Mail;
using DevEcho.Server.Traffic;
using Microsoft.Extensions.Options;

namespace DevEcho.Server.Calls;

/// <summary>
/// Where DevEcho's own outgoing connections may go (Webhook, Callback later, Proxy steps, the debugging proxy, replay,
/// the test-email button), and who may use the debugging proxy.
/// <list type="bullet">
/// <item>Never to cloud metadata and other link-local addresses (169.254.0.0/16, fe80::/10): a request that names
/// its own callback URL could otherwise read the machine's cloud credentials.</item>
/// <item>Never to DevEcho's own admin API, SMTP or proxy ports: that would let a mock caller, or anyone who can use
/// the proxy, reach what the admin path keeps for the developer. Mock paths on our own port are fine.</item>
/// </list>
/// The checks run on the address we actually connect to, after DNS, so a name that resolves somewhere else can't slip by.
/// </summary>
public sealed class NetworkRules
{
    private readonly IServiceProvider _services;
    private readonly IOptionsMonitor<DevEchoOptions> _options;
    private readonly List<IpRange> _blocked;
    private readonly List<IpRange> _proxyClients;
    private readonly bool _anyProxyClient;
    private HashSet<int>? _httpPorts;
    private int _smtpPort = -1;

    /// <summary>Ports of our own that the proxy and outbound calls must never reach: SMTP and the proxy itself.</summary>
    public HashSet<int> ServicePorts { get; } = [];

    public NetworkRules(IServiceProvider services, IOptionsMonitor<DevEchoOptions> options)
    {
        _services = services;
        _options = options;
        var settings = options.CurrentValue;
        _blocked = settings.BlockedOutboundNetworks.Select(IpRange.Parse).ToList();
        var proxy = services.GetService<IOptions<TrafficOptions>>()?.Value;
        var clients = proxy?.AllowedClients ?? ["*"];
        _anyProxyClient = clients.Any(c => c.Trim() == "*");
        _proxyClients = clients.Where(c => c.Trim() != "*").Select(IpRange.Parse).ToList();
        // Only listeners that are on: with one off, its port may well be another dev server's.
        if (proxy is { Enabled: true, Port: > 0 })
        {
            ServicePorts.Add(proxy.Port);
        }

        if (services.GetService<IOptions<MailOptions>>()?.Value is { Enabled: true, Port: > 0 } mail)
        {
            ServicePorts.Add(mail.Port);
            _smtpPort = mail.Port;
        }
    }

    /// <summary>Adds a port a listener actually bound (port 0 in settings picks one).</summary>
    public void AddServicePort(int port)
    {
        lock (ServicePorts)
        {
            ServicePorts.Add(port);
        }
    }

    /// <summary>Why a connection to this address is refused, or null when it's allowed.</summary>
    /// <param name="toHttpPortAllowed">True for HTTP requests whose path we already checked (not under the admin path).</param>
    public string? Refuse(IPAddress address, int port, bool toHttpPortAllowed = false, bool allowOwnSmtp = false)
    {
        var plain = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        if (_blocked.FirstOrDefault(r => r.Contains(plain)) is { } range)
        {
            return $"DevEcho doesn't connect to {plain} (in {range}, which DevEcho__BlockedOutboundNetworks blocks, e.g. cloud metadata).";
        }

        if (IsSelf(plain))
        {
            bool service;
            lock (ServicePorts)
            {
                service = ServicePorts.Contains(port);
            }

            if (service && !(allowOwnSmtp && port == _smtpPort))
            {
                return $"DevEcho doesn't connect to its own SMTP or proxy port ({plain}:{port}).";
            }

            if (!toHttpPortAllowed && HttpPorts().Contains(port))
            {
                return $"DevEcho doesn't open raw connections to its own web port ({plain}:{port}); send HTTP requests to mock paths instead.";
            }
        }

        return null;
    }

    /// <summary>True when an HTTP request to this host and port would reach our own admin path.</summary>
    public async Task<string?> RefuseHttpAsync(Uri uri, CancellationToken cancellationToken)
    {
        var adminPath = _options.CurrentValue.NormalizedAdminPath;
        var path = uri.AbsolutePath;
        var underAdmin = path.Equals(adminPath, StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(adminPath + "/", StringComparison.OrdinalIgnoreCase);
        if (!underAdmin || !HttpPorts().Contains(uri.Port))
        {
            return null;
        }

        foreach (var address in await ResolveAsync(uri.IdnHost, cancellationToken))
        {
            if (IsSelf(address))
            {
                return $"DevEcho doesn't call its own admin path ({adminPath}) from a flow or the proxy.";
            }
        }

        return null;
    }

    /// <summary>True when host:port is DevEcho's own web port (mocks and admin), so only checked HTTP may go there.</summary>
    public async Task<bool> IsOwnWebPortAsync(string host, int port, CancellationToken cancellationToken)
    {
        if (!HttpPorts().Contains(port))
        {
            return false;
        }

        try
        {
            return (await ResolveAsync(host, cancellationToken)).Any(IsSelf);
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>Whether this client may use the debugging proxy (DevEcho__ProxyAllowedClients).</summary>
    public bool AllowsProxyClient(IPAddress? address)
    {
        if (_anyProxyClient)
        {
            return true;
        }

        if (address is null)
        {
            return false;
        }

        var plain = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        return _proxyClients.Any(r => r.Contains(plain));
    }

    /// <summary>Resolves a host and connects to the first allowed address. Throws <see cref="IOException"/> when none is allowed.</summary>
    /// <param name="allowOwnSmtp">Send email may deliver to our own SMTP inbox: it stores mail and never relays.</param>
    public async Task<Socket> ConnectAsync(string host, int port, bool toHttpPortAllowed, CancellationToken cancellationToken, bool allowOwnSmtp = false)
    {
        var addresses = await ResolveAsync(host, cancellationToken);
        string? refusal = null;
        Exception? last = null;
        foreach (var address in addresses)
        {
            if (Refuse(address, port, toHttpPortAllowed, allowOwnSmtp) is { } reason)
            {
                refusal ??= reason;
                continue;
            }

            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(address, port, cancellationToken);
                return socket;
            }
            catch (Exception ex)
            {
                socket.Dispose();
                if (ex is OperationCanceledException)
                {
                    throw;
                }

                last = ex;
            }
        }

        if (last is not null)
        {
            throw new IOException($"We couldn't connect to {host}:{port}: {last.Message}", last);
        }

        throw new BlockedDestinationException(refusal ?? $"We couldn't find an address for {host}.");
    }

    /// <summary>
    /// Checks a host before a client library that opens its own connections (Kafka, RabbitMQ, Service Bus) connects to it.
    /// Throws <see cref="BlockedDestinationException"/> when no address of the host is allowed.
    /// </summary>
    public async Task EnsureAllowedAsync(string host, int port, CancellationToken cancellationToken)
    {
        var addresses = await ResolveAsync(host, cancellationToken);
        string? refusal = null;
        foreach (var address in addresses)
        {
            if (Refuse(address, port) is not { } reason)
            {
                return;
            }

            refusal ??= reason;
        }

        throw new BlockedDestinationException(refusal ?? $"We couldn't find an address for {host}.");
    }

    /// <summary>For SocketsHttpHandler: connects only to allowed addresses.</summary>
    public async ValueTask<Stream> ConnectCallback(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        var socket = await ConnectAsync(context.DnsEndPoint.Host, context.DnsEndPoint.Port, toHttpPortAllowed: true, cancellationToken);
        return new NetworkStream(socket, ownsSocket: true);
    }

    private static async Task<IPAddress[]> ResolveAsync(string host, CancellationToken cancellationToken)
    {
        var bare = host.Trim('[', ']');
        if (IPAddress.TryParse(bare, out var literal))
        {
            return [literal];
        }

        try
        {
            return await Dns.GetHostAddressesAsync(bare, cancellationToken);
        }
        catch (SocketException ex)
        {
            throw new IOException($"We couldn't find {host}: {ex.Message}", ex);
        }
    }

    private static (DateTime At, HashSet<IPAddress> Addresses) _local = (DateTime.MinValue, []);

    /// <summary>Loopback, the "any" addresses, or one of this machine's own addresses (refreshed every minute).</summary>
    private static bool IsSelf(IPAddress address)
    {
        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any))
        {
            return true;
        }

        var local = _local;
        if (DateTime.UtcNow - local.At > TimeSpan.FromMinutes(1))
        {
            try
            {
                local = (DateTime.UtcNow, NetworkInterface.GetAllNetworkInterfaces()
                    .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                    .Select(a => a.Address.IsIPv4MappedToIPv6 ? a.Address.MapToIPv4() : a.Address)
                    .ToHashSet());
            }
            catch (NetworkInformationException)
            {
                local = (DateTime.UtcNow, []);
            }

            _local = local;
        }

        return local.Addresses.Contains(address);
    }

    /// <summary>The ports Kestrel listens on (read once the server has started).</summary>
    private HashSet<int> HttpPorts()
    {
        if (_httpPorts is { Count: > 0 } known)
        {
            return known;
        }

        var ports = new HashSet<int>();
        var addresses = _services.GetService<IServer>()?.Features.Get<IServerAddressesFeature>()?.Addresses ?? [];
        foreach (var address in addresses)
        {
            var text = address.Replace("://*", "://localhost").Replace("://+", "://localhost").Replace("://[::]", "://localhost");
            if (Uri.TryCreate(text, UriKind.Absolute, out var uri))
            {
                ports.Add(uri.Port);
            }
        }

        foreach (var variable in new[] { "ASPNETCORE_HTTP_PORTS", "ASPNETCORE_HTTPS_PORTS" })
        {
            foreach (var part in (Environment.GetEnvironmentVariable(variable) ?? string.Empty).Split(',', ';'))
            {
                if (int.TryParse(part.Trim(), out var port))
                {
                    ports.Add(port);
                }
            }
        }

        _httpPorts = ports;
        return ports;
    }

    /// <summary>An address range in CIDR form ("10.0.0.0/8", "fe80::/10") or a single address.</summary>
    public sealed record IpRange(IPAddress Network, int PrefixLength)
    {
        public static IpRange Parse(string text)
        {
            var parts = text.Trim().Split('/', 2);
            var address = IPAddress.Parse(parts[0]);
            var max = address.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
            var prefix = parts.Length == 2 ? int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : max;
            if (prefix < 0 || prefix > max)
            {
                throw new FormatException($"'{text}' has a prefix length outside 0-{max}.");
            }

            return new IpRange(address, prefix);
        }

        public bool Contains(IPAddress address)
        {
            if (address.AddressFamily != Network.AddressFamily)
            {
                return false;
            }

            var a = address.GetAddressBytes();
            var n = Network.GetAddressBytes();
            var bits = PrefixLength;
            for (var i = 0; i < a.Length && bits > 0; i++, bits -= 8)
            {
                var mask = bits >= 8 ? 0xFF : (byte)(0xFF << (8 - bits));
                if ((a[i] & mask) != (n[i] & mask))
                {
                    return false;
                }
            }

            return true;
        }

        public override string ToString() => $"{Network}/{PrefixLength}";
    }
}

/// <summary>A connection DevEcho refused to make (see <see cref="NetworkRules"/>).</summary>
public sealed class BlockedDestinationException(string message) : IOException(message);

/// <summary>Refuses outgoing HTTP requests that would reach DevEcho's own admin path.</summary>
public sealed class AdminPathGuardHandler(NetworkRules rules) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri is { } uri && await rules.RefuseHttpAsync(uri, cancellationToken) is { } reason)
        {
            throw new BlockedDestinationException(reason);
        }

        return await base.SendAsync(request, cancellationToken);
    }
}
