using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace DevEcho.Server.Mail;

/// <summary>Wires up the SMTP inbox: listener, storage, cleanup and the Inbox API.</summary>
public static class MailSetup
{
    public static IServiceCollection AddMailInbox(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<MailOptions>()
            .Bind(configuration.GetSection(MailOptions.SectionName))
            .Validate(o => o.Port is >= 0 and <= 65535, "DevEcho:Smtp:Port must be between 0 and 65535.");

        // Same SQLite file as the rest of DevEcho, but its own context and migrations history table.
        services.AddDbContextFactory<MailDbContext>((provider, db) =>
        {
            var options = provider.GetRequiredService<IOptions<DevEchoOptions>>().Value;
            var environment = provider.GetRequiredService<IHostEnvironment>();
            var connection = new SqliteConnectionStringBuilder
            {
                DataSource = options.ResolveDatabasePath(environment.ContentRootPath),
                DefaultTimeout = 30,
            };
            db.UseSqlite(connection.ToString(), sqlite => sqlite.MigrationsHistoryTable(MailDbContext.MigrationsHistoryTable));
        });

        services.AddSingleton<MailInbox>();
        services.AddSingleton<SmtpListenerStatus>();
        services.AddSingleton<MailCleaner>();
        services.AddHostedService<SmtpListenerService>();
        services.AddHostedService<MailCleanupService>();
        services.AddHealthChecks()
            .AddCheck<SmtpListenerHealthCheck>("smtp", Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Degraded, [DevEcho.Server.Health.HealthEndpoints.ReadyTag]);
        return services;
    }

    public static IEndpointRouteBuilder MapMailInbox(this IEndpointRouteBuilder app, DevEchoOptions settings) =>
        app.MapMailApi(settings.NormalizedAdminPath);
}
