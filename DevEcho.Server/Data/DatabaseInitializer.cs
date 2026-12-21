using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace DevEcho.Server.Data;

public static class DatabaseInitializer
{
    /// <summary>Creates the database folder, applies migrations and switches SQLite to WAL mode.</summary>
    public static async Task InitializeDatabaseAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        var options = services.GetRequiredService<IOptions<DevEchoOptions>>().Value;
        var environment = services.GetRequiredService<IHostEnvironment>();
        var databasePath = options.ResolveDatabasePath(environment.ContentRootPath);
        Directory.CreateDirectory(Path.GetDirectoryName(databasePath)!);

        var factory = services.GetRequiredService<IDbContextFactory<DevEchoDbContext>>();
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        await db.Database.MigrateAsync(cancellationToken);
        await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;", cancellationToken);
    }
}
