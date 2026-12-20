using System.Text.Json;
using DevEcho.Server.Admin;
using DevEcho.Server.Data;
using DevEcho.Server.History;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace DevEcho.Server.Health;

/// <summary>
/// Kubernetes-style probes under the admin path:
/// {admin}/health/startup (database reachable and every migration applied),
/// {admin}/health/ready (the same, plus history keeping up) and {admin}/health/live (the process answers).
/// </summary>
public static class HealthEndpoints
{
    public const string StartupTag = "startup";
    public const string ReadyTag = "ready";

    public static IServiceCollection AddDevEchoHealthChecks(this IServiceCollection services)
    {
        services.AddHealthChecks()
            .AddCheck<DatabaseMigrationsHealthCheck>("database", tags: [StartupTag, ReadyTag])
            .AddCheck<HistoryQueueHealthCheck>("history", tags: [ReadyTag])
            .AddCheck<SeedHealthCheck>("seed", tags: [StartupTag]);
        return services;
    }

    public static WebApplication MapDevEchoHealthChecks(this WebApplication app, string adminPath)
    {
        app.MapHealthChecks(adminPath + "/health/startup", Options(c => c.Tags.Contains(StartupTag)));
        app.MapHealthChecks(adminPath + "/health/ready", Options(c => c.Tags.Contains(ReadyTag)));

        // Live means the process can answer at all; nothing it depends on is checked, so a slow database never gets it restarted.
        app.MapHealthChecks(adminPath + "/health/live", Options(_ => false));
        return app;
    }

    /// <summary>
    /// Asks the server running in this container for its ready probe. Uses the first port in ASPNETCORE_HTTP_PORTS
    /// (8080 in the image) and DevEcho__AdminPath. Returns the process exit code: 0 healthy, 1 not.
    /// </summary>
    public static async Task<int> CheckRunningServerAsync()
    {
        var port = (Environment.GetEnvironmentVariable("ASPNETCORE_HTTP_PORTS") ?? "8080").Split(',', ';')[0].Trim();
        var admin = "/" + (Environment.GetEnvironmentVariable("DevEcho__AdminPath") ?? "/admin").Trim().Trim('/');
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(4) };
            using var response = await client.GetAsync($"http://127.0.0.1:{port}{admin}/health/ready");
            Console.WriteLine($"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
            return response.IsSuccessStatusCode ? 0 : 1;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Not healthy: {ex.Message}");
            return 1;
        }
    }

    private static HealthCheckOptions Options(Func<HealthCheckRegistration, bool> predicate) => new()
    {
        Predicate = predicate,
        ResponseWriter = WriteJsonAsync,
        ResultStatusCodes =
        {
            [HealthStatus.Healthy] = StatusCodes.Status200OK,
            [HealthStatus.Degraded] = StatusCodes.Status200OK,
            [HealthStatus.Unhealthy] = StatusCodes.Status503ServiceUnavailable,
        },
    };

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private static Task WriteJsonAsync(HttpContext context, HealthReport report)
    {
        context.Response.ContentType = "application/json; charset=utf-8";
        context.Response.Headers.CacheControl = "no-store";
        var body = new
        {
            status = report.Status.ToString(),
            durationMs = Math.Round(report.TotalDuration.TotalMilliseconds, 1),
            checks = report.Entries.ToDictionary(e => e.Key, e => new
            {
                status = e.Value.Status.ToString(),
                description = e.Value.Description,
                data = e.Value.Data.Count == 0 ? null : e.Value.Data,
            }),
        };
        return context.Response.WriteAsync(JsonSerializer.Serialize(body, JsonOptions));
    }
}

/// <summary>Healthy when the database answers and no migration is waiting to be applied.</summary>
public sealed class DatabaseMigrationsHealthCheck(IDbContextFactory<DevEchoDbContext> factory) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            await using var db = await factory.CreateDbContextAsync(cancellationToken);
            if (!await db.Database.CanConnectAsync(cancellationToken))
            {
                return HealthCheckResult.Unhealthy("Can't open the database.");
            }

            var pending = (await db.Database.GetPendingMigrationsAsync(cancellationToken)).ToList();
            var applied = (await db.Database.GetAppliedMigrationsAsync(cancellationToken)).ToList();
            var data = new Dictionary<string, object>
            {
                ["appliedMigrations"] = applied.Count,
                ["latestMigration"] = applied.LastOrDefault() ?? "(none)",
            };
            if (pending.Count > 0)
            {
                data["pendingMigrations"] = pending;
                return HealthCheckResult.Unhealthy($"{pending.Count} database migration(s) not applied yet.", data: data);
            }

            return HealthCheckResult.Healthy("Database reachable; every migration is applied.", data);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return HealthCheckResult.Unhealthy($"Database check failed: {ex.Message}");
        }
    }
}

/// <summary>Degraded when history writes are piling up (the background writer is behind or stopped).</summary>
public sealed class HistoryQueueHealthCheck(HistoryQueue queue) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var waiting = queue.Reader.CanCount ? queue.Reader.Count : 0;
        var data = new Dictionary<string, object> { ["waiting"] = waiting, ["dropped"] = queue.Dropped };
        return Task.FromResult(waiting switch
        {
            >= HistoryQueue.Capacity => HealthCheckResult.Degraded("History queue is full; new requests aren't being recorded.", data: data),
            >= HistoryQueue.Capacity / 2 => HealthCheckResult.Degraded("History writes are falling behind.", data: data),
            _ => HealthCheckResult.Healthy("History is keeping up.", data),
        });
    }
}

/// <summary>Degraded when DevEcho:SeedFile is set but couldn't be read, or some of its flows were rejected (the log says why).</summary>
public sealed class SeedHealthCheck(SeedStatus status) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        if (status.File is null)
        {
            return Task.FromResult(HealthCheckResult.Healthy("No seed file set."));
        }

        var data = new Dictionary<string, object> { ["file"] = status.File };
        if (status.Error is not null)
        {
            return Task.FromResult(HealthCheckResult.Degraded(status.Error, data: data));
        }

        var result = status.Result!;
        data["added"] = result.Created.Count;
        data["replaced"] = result.Replaced.Count;
        data["alreadyThere"] = result.Skipped.Count;
        data["rejected"] = result.Problems.Select(p => $"{p.Index}: {p.Name}").ToArray();
        return Task.FromResult(result.Problems.Count > 0
            ? HealthCheckResult.Degraded($"{result.Problems.Count} seeded flow(s) were rejected; see the server log.", data: data)
            : HealthCheckResult.Healthy("Seed file applied.", data));
    }
}
