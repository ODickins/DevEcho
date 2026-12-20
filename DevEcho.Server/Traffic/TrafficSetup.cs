using System.Net.Security;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using DevEcho.Server.Telemetry;

namespace DevEcho.Server.Traffic;

/// <summary>Wires up the debugging proxy: listener, decryption, storage, cleanup and the Traffic API.</summary>
public static class TrafficSetup
{
    public static IServiceCollection AddTrafficProxy(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<TrafficOptions>()
            .Bind(configuration.GetSection(TrafficOptions.SectionName))
            .Validate(o => o.Port is >= 0 and <= 65535, "DevEcho:HttpProxy:Port must be between 0 and 65535.")
            .Validate(o => o.MaxDecryptMinutes >= 1, "DevEcho:HttpProxy:MaxDecryptMinutes must be at least 1.");

        // Same SQLite file as the rest of DevEcho, but its own context and migrations history table.
        services.AddDbContextFactory<TrafficDbContext>((provider, db) =>
        {
            var options = provider.GetRequiredService<IOptions<DevEchoOptions>>().Value;
            var environment = provider.GetRequiredService<IHostEnvironment>();
            var connection = new SqliteConnectionStringBuilder
            {
                DataSource = options.ResolveDatabasePath(environment.ContentRootPath),
                DefaultTimeout = 30,
            };
            db.UseSqlite(connection.ToString(), sqlite => sqlite.MigrationsHistoryTable(TrafficDbContext.MigrationsHistoryTable));
        });

        services.AddSingleton<TrafficProxyStatus>();
        services.AddSingleton<TrafficDecryption>();
        services.AddSingleton<TrafficCertificates>();
        services.AddSingleton<TrafficHostRules>();
        services.AddSingleton<TrafficRecorder>();
        services.AddSingleton<TrafficCleaner>();
        services.AddHostedService<TrafficProxyServer>();
        services.AddHostedService<TrafficWriterService>();
        services.AddHostedService<TrafficCleanupService>();

        // Replay goes straight to the server, never through a system proxy, and leaves bodies and redirects as they are.
        services.AddHttpClient(TrafficApi.ReplayClientName, client => client.Timeout = TimeSpan.FromMinutes(2))
            .ConfigurePrimaryHttpMessageHandler(provider =>
            {
                var options = provider.GetRequiredService<IOptions<TrafficOptions>>().Value;
                return new SocketsHttpHandler
                {
                    UseProxy = false,
                    AllowAutoRedirect = false,
                    AutomaticDecompression = System.Net.DecompressionMethods.None,
                    UseCookies = false,
                    ConnectCallback = provider.GetRequiredService<DevEcho.Server.Calls.NetworkRules>().ConnectCallback,
                    SslOptions = new SslClientAuthenticationOptions
                    {
                        RemoteCertificateValidationCallback = (_, _, _, errors) =>
                            errors == SslPolicyErrors.None || options.IgnoreUpstreamCertificateErrors,
                    },
                };
            })
            .AddHttpMessageHandler<DevEcho.Server.Calls.AdminPathGuardHandler>();

        services.AddHealthChecks()
            .AddCheck<TrafficProxyHealthCheck>("http-proxy", HealthStatus.Degraded, [DevEcho.Server.Health.HealthEndpoints.ReadyTag]);
        return services;
    }

    public static IEndpointRouteBuilder MapTrafficProxy(this IEndpointRouteBuilder app, DevEchoOptions settings) =>
        app.MapTrafficApi(settings.NormalizedAdminPath);
}

/// <summary>
/// Reports the proxy listener on {admin}/health/ready. A listener that can't bind its port reports Degraded, not
/// Unhealthy: mocks still work, so the container shouldn't be taken out of service for it.
/// </summary>
public sealed class TrafficProxyHealthCheck(TrafficProxyStatus status, IOptions<TrafficOptions> options) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var port = status.Listening ? status.Port : options.Value.Port;
        return Task.FromResult(
            !options.Value.Enabled ? HealthCheckResult.Healthy("HTTP proxy is off.")
            : status.Listening ? HealthCheckResult.Healthy($"Listening on port {port}.")
            : new HealthCheckResult(context.Registration.FailureStatus, status.Error ?? $"Not listening on port {port} yet."));
    }
}

/// <summary>Deletes recorded traffic older than DevEcho:HttpProxy:Retention, on history cleanup's interval.</summary>
public sealed class TrafficCleaner(IDbContextFactory<TrafficDbContext> dbFactory, IOptionsMonitor<TrafficOptions> options, TimeProvider timeProvider)
{
    private const int DeleteBatchSize = 500;

    public async Task<int> CleanupAsync(CancellationToken cancellationToken)
    {
        var retention = options.CurrentValue.Retention;
        if (retention <= TimeSpan.Zero)
        {
            return 0;
        }

        var cutoff = timeProvider.GetUtcNow().UtcDateTime - retention;
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);

        // Batches, so one big delete never holds SQLite's write lock long enough to time out other writers.
        var total = 0;
        while (true)
        {
            var ids = await db.Sessions
                .Where(s => s.StartedAt < cutoff)
                .OrderBy(s => s.StartedAt)
                .Select(s => s.Id)
                .Take(DeleteBatchSize)
                .ToListAsync(cancellationToken);
            if (ids.Count == 0)
            {
                return total;
            }

            await db.Frames.Where(f => ids.Contains(f.SessionId)).ExecuteDeleteAsync(cancellationToken);
            total += await db.Sessions.Where(s => ids.Contains(s.Id)).ExecuteDeleteAsync(cancellationToken);
        }
    }
}

public sealed class TrafficCleanupService(
    TrafficCleaner cleaner,
    IOptionsMonitor<DevEchoOptions> devEchoOptions,
    TimeProvider timeProvider,
    ILogger<TrafficCleanupService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = devEchoOptions.CurrentValue.HistoryCleanupInterval;
        if (interval <= TimeSpan.Zero)
        {
            interval = TimeSpan.FromHours(1);
        }

        using var timer = new PeriodicTimer(interval, timeProvider);
        do
        {
            using var activity = DevEchoTelemetry.StartRoot("traffic cleanup");
            try
            {
                var deleted = await cleaner.CleanupAsync(stoppingToken);
                activity?.SetTag(DevEchoTelemetry.Deleted, deleted);
                if (deleted > 0)
                {
                    logger.LogInformation("Deleted {Count} traffic sessions past retention", deleted);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                activity.Fail(ex);
                logger.LogError(ex, "Traffic cleanup failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
