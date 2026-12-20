using System.Buffers;
using System.Diagnostics;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SmtpServer;
using SmtpServer.Authentication;
using SmtpServer.Net;
using SmtpServer.Protocol;
using SmtpServer.Storage;
using DevEcho.Server.Telemetry;

namespace DevEcho.Server.Mail;

/// <summary>What the Inbox page shows about the listener.</summary>
public sealed class SmtpListenerStatus
{
    public bool Listening { get; set; }

    public string? Error { get; set; }

    /// <summary>The STARTTLS certificate, or null when STARTTLS is off or its certificate couldn't be loaded.</summary>
    public SmtpCertificateInfo? Certificate { get; set; }

    /// <summary>Our development CA as PEM, for download. Null with a mounted certificate.</summary>
    public string? CaPem { get; set; }

    /// <summary>Why STARTTLS isn't offered although it is switched on.</summary>
    public string? TlsError { get; set; }
}

/// <summary>
/// Creates the inbox tables, then runs an SMTP server that accepts any mail from anyone: no sign-in needed, any
/// sign-in accepted, every recipient taken. Each message goes into the inbox.
/// </summary>
public sealed class SmtpListenerService(
    IDbContextFactory<MailDbContext> dbFactory,
    MailInbox inbox,
    SmtpListenerStatus status,
    IOptions<MailOptions> options,
    IOptions<DevEchoOptions> devEchoOptions,
    IHostEnvironment environment,
    ILogger<SmtpListenerService> logger) : IHostedService
{
    private CancellationTokenSource? _stopping;
    private Task? _running;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        // Runs before the web server takes requests, so the Inbox API always finds its table.
        using (DevEchoTelemetry.StartRoot("inbox database startup"))
        await using (var db = await dbFactory.CreateDbContextAsync(cancellationToken))
        {
            await db.Database.MigrateAsync(cancellationToken);
        }

        var settings = options.Value;
        if (!settings.Enabled)
        {
            logger.LogInformation("SMTP listener is off (DevEcho:Smtp:Enabled=false)");
            return;
        }

        // STARTTLS is offered, never required: with a certificate on a plain endpoint, clients may upgrade or stay plain.
        System.Security.Cryptography.X509Certificates.X509Certificate2? certificate = null;
        if (settings.StartTls)
        {
            try
            {
                var databasePath = devEchoOptions.Value.ResolveDatabasePath(environment.ContentRootPath);
                var loaded = SmtpCertificate.Load(settings, environment.ContentRootPath, databasePath);
                (certificate, status.Certificate, status.CaPem) = (loaded.Certificate, loaded.Info, loaded.CaPem);
                logger.LogInformation("SMTP STARTTLS offered with {Subject} (expires {NotAfter:yyyy-MM-dd})", certificate.Subject, certificate.NotAfter);
            }
            catch (Exception ex)
            {
                status.TlsError = $"We couldn't load the STARTTLS certificate, so we only accept plain connections: {ex.Message}";
                logger.LogError(ex, "SMTP STARTTLS certificate failed to load; accepting plain connections only");
            }
        }

        var serverOptions = new SmtpServerOptionsBuilder()
            .ServerName(settings.ServerName)
            .MaxMessageSize(Math.Max(1024, settings.MaxMessageSize), MaxMessageSizeHandling.Strict)
            .Endpoint(endpoint =>
            {
                endpoint
                    .Endpoint(new IPEndPoint(IPAddress.Any, settings.Port))
                    .IsSecure(false)
                    .AuthenticationRequired(false)
                    .AllowUnsecureAuthentication(true);
                if (certificate is not null)
                {
                    endpoint.Certificate(certificate);
                }
            })
            .Build();

        var services = new SmtpServer.ComponentModel.ServiceProvider();
        services.Add(new InboxMessageStore(inbox, logger));
        // Clients configured with a username and password still get in: any sign-in is accepted.
        services.Add(new DelegatingUserAuthenticator((_, _) => true));

        var server = new SmtpServer.SmtpServer(serverOptions, services);
        _stopping = new CancellationTokenSource();
        _running = RunAsync(server, settings.Port, _stopping.Token);
    }

    private async Task RunAsync(SmtpServer.SmtpServer server, int port, CancellationToken stoppingToken)
    {
        try
        {
            // Let the host finish starting before we block on the socket.
            await Task.Yield();
            var started = server.StartAsync(stoppingToken);
            status.Listening = true;
            status.Error = null;
            logger.LogInformation("SMTP inbox listening on port {Port}", port);
            await started;
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            status.Error = $"We couldn't listen on port {port}: {ex.Message}";
            logger.LogError(ex, "SMTP listener stopped");
        }
        finally
        {
            status.Listening = false;
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        // The host can call StopAsync more than once (WebApplicationFactory does); only the first call stops the listener.
        var stopping = Interlocked.Exchange(ref _stopping, null);
        if (stopping is null || _running is null)
        {
            return;
        }

        await stopping.CancelAsync();
        await Task.WhenAny(_running, Task.Delay(Timeout.Infinite, cancellationToken)).ConfigureAwait(false);
        stopping.Dispose();
    }

    /// <summary>Added to a message's Source when the client upgraded with STARTTLS.</summary>
    public const string TlsSuffix = "via STARTTLS";

    private sealed class InboxMessageStore(MailInbox inbox, ILogger logger) : MessageStore
    {
        public override async Task<SmtpResponse> SaveAsync(
            ISessionContext context, IMessageTransaction transaction, ReadOnlySequence<byte> buffer, CancellationToken cancellationToken)
        {
            // SMTP carries no trace context, so each message received starts a trace of its own.
            using var activity = DevEchoTelemetry.StartRoot("smtp receive", ActivityKind.Server);
            activity?.SetTag("network.protocol.name", "smtp");
            activity?.SetTag("devecho.mail.recipients", transaction.To.Count);
            activity?.SetTag("devecho.mail.size", buffer.Length);
            try
            {
                var remote = context.Properties.TryGetValue(EndpointListener.RemoteEndPointKey, out var endpoint) && endpoint is IPEndPoint ip
                    ? ip.Address.ToString()
                    : null;
                var from = transaction.From is { } f && !string.IsNullOrEmpty(f.User) ? $"{f.User}@{f.Host}" : null;
                var to = transaction.To.Select(m => string.IsNullOrEmpty(m.Host) ? m.User : $"{m.User}@{m.Host}");
                // Noted with the client's address, so the Inbox can show the message came in over STARTTLS.
                var source = context.Pipe.IsSecure ? $"{remote} {TlsSuffix}".Trim() : remote;
                activity?.SetTag("client.address", remote);
                await inbox.SaveAsync(buffer.ToArray(), from, to, source, cancellationToken);
                return SmtpResponse.Ok;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                activity.Fail(ex);
                logger.LogWarning(ex, "We couldn't store an incoming email");
                return new SmtpResponse(SmtpReplyCode.TransactionFailed, "We couldn't store this message: " + ex.Message);
            }
        }
    }
}
