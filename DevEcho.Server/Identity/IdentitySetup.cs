using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace DevEcho.Server.Identity;

/// <summary>Wires up mock identity providers: storage, keys, protocols and the Identity API.</summary>
public static class IdentitySetup
{
    public static IServiceCollection AddIdentityProviders(this IServiceCollection services)
    {
        // Same SQLite file as the rest of DevEcho, with its own migrations history table.
        services.AddDbContextFactory<IdentityDbContext>((provider, db) =>
        {
            var options = provider.GetRequiredService<IOptions<DevEchoOptions>>().Value;
            var environment = provider.GetRequiredService<IHostEnvironment>();
            var connection = new SqliteConnectionStringBuilder
            {
                DataSource = options.ResolveDatabasePath(environment.ContentRootPath),
                DefaultTimeout = 30,
            };
            db.UseSqlite(connection.ToString(), sqlite => sqlite.MigrationsHistoryTable(IdentityDbContext.MigrationsHistoryTable));
        });

        services.AddSingleton<IdentityKeys>();
        services.AddSingleton<IdentityStore>();
        services.AddSingleton<IdentityRuntime>();
        services.AddSingleton<IdentityTokens>();
        services.AddSingleton<OidcProtocol>();
        services.AddSingleton<SamlProtocol>();
        services.AddSingleton<IdentitySeedStatus>();
        services.AddHealthChecks().AddCheck<IdentitySeedHealthCheck>("identity-seed", HealthStatus.Degraded, [Health.HealthEndpoints.StartupTag]);
        return services;
    }

    public static async Task InitializeIdentityAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        var factory = services.GetRequiredService<IDbContextFactory<IdentityDbContext>>();
        await using (var db = await factory.CreateDbContextAsync(cancellationToken))
        {
            await db.Database.MigrateAsync(cancellationToken);
        }

        await IdentitySeeder.SeedAsync(services, cancellationToken);
    }

    public static IEndpointRouteBuilder MapIdentityProviders(this IEndpointRouteBuilder app, DevEchoOptions settings)
    {
        app.MapIdentityEndpoints(settings.NormalizedAdminPath);
        app.MapIdentityApi(settings.NormalizedAdminPath);
        return app;
    }
}

public sealed class IdentitySeedStatus
{
    public string? File { get; set; }
    public string? Error { get; set; }
    public int Created { get; set; }
    public int Replaced { get; set; }
    public int Skipped { get; set; }
}

public sealed class IdentitySeedHealthCheck(IdentitySeedStatus status) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(status.Error is null
            ? HealthCheckResult.Healthy(status.File is null ? "No identity seed file." : $"Identity seed: {status.Created} created, {status.Replaced} replaced, {status.Skipped} kept.")
            : HealthCheckResult.Degraded(status.Error));
}

/// <summary>Creates providers from exports and from DevEcho:IdentitySeedFile at startup.</summary>
public static class IdentitySeeder
{
    /// <summary>Builds a provider from an export. Missing settings fall back to the template's; missing lists stay empty.</summary>
    public static async Task<(IdentityProviderEntity? Entity, Dictionary<string, string[]>? Problems)> CreateAsync(
        IdentityDbContext db, IdentityStore store, IdentityProviderExport item, bool keepSlug, CancellationToken ct)
    {
        var template = IdentityTemplates.Find(item.Template);
        if (template is null)
        {
            return (null, new Dictionary<string, string[]> { ["template"] = [$"Unknown template '{item.Template}'. Use one of: {string.Join(", ", IdentityTemplates.All.Select(t => t.Id))}."] });
        }

        var name = string.IsNullOrWhiteSpace(item.Name) ? template.Name : item.Name.Trim();
        var wanted = string.IsNullOrWhiteSpace(item.Slug) ? template.DefaultSlug : item.Slug.Trim().ToLowerInvariant();
        var slug = keepSlug ? wanted : await IdentityApi.UniqueSlugAsync(db, wanted, null, ct);
        var config = Complete(template, item.Config, item.SampleUsers, slug);
        IdentityApi.FillIds(config);
        var problems = IdentityApi.Validate(name, slug, config);
        if (problems.Count > 0)
        {
            return (null, problems.ToDictionary(p => $"{slug}.{p.Key}", p => p.Value));
        }

        var entity = store.NewEntity(name, slug, template, config);
        entity.Enabled = item.Enabled;
        db.Providers.Add(entity);
        return (entity, null);
    }

    /// <summary>
    /// Settings left out of a seed get the template's sample values (tenant id, group claim kind). Ids the seed leaves
    /// out are made from the slug and names, so a seed loaded again on every start gives people the same object ids,
    /// groups the same ids and the tenant the same id, and tokens from before a restart still describe the same people.
    /// </summary>
    private static IdentityConfig Complete(IdentityTemplate template, IdentityConfig? config, bool sampleUsers, string slug)
    {
        var sample = Stable(template.Sample(), slug);
        if (config is null)
        {
            return sample;
        }

        config.Settings ??= new IdentitySettings();
        if (string.IsNullOrWhiteSpace(config.Settings.Tenant))
        {
            config.Settings.Tenant = sample.Settings.Tenant;
        }

        if (string.IsNullOrWhiteSpace(config.Settings.Domain))
        {
            config.Settings.Domain = sample.Settings.Domain;
        }

        config.Users ??= [];
        config.Groups ??= [];
        config.Apps ??= [];
        foreach (var group in config.Groups.Where(g => string.IsNullOrWhiteSpace(g.Id) && !string.IsNullOrWhiteSpace(g.Name)))
        {
            group.Id = IdentityTemplate.StableGuid($"{slug}/group/{group.Name.Trim().ToLowerInvariant()}");
        }

        foreach (var user in config.Users.Where(u => string.IsNullOrWhiteSpace(u.Id) && !string.IsNullOrWhiteSpace(u.Username)))
        {
            user.Id = IdentityTemplate.StableGuid($"{slug}/user/{user.Username.Trim().ToLowerInvariant()}");
        }

        if (sampleUsers)
        {
            // The seed's own people and groups win over sample ones with the same name.
            foreach (var group in sample.Groups)
            {
                var same = config.Groups.FirstOrDefault(x => string.Equals(x.Name, group.Name, StringComparison.OrdinalIgnoreCase));
                if (same is null)
                {
                    config.Groups.Add(group);
                    continue;
                }

                foreach (var user in sample.Users)
                {
                    user.Groups = user.Groups.Select(g => g == group.Id ? same.Id : g).ToList();
                }
            }

            config.Users.AddRange(sample.Users.Where(u => !config.Users.Any(x => string.Equals(x.Username, u.Username, StringComparison.OrdinalIgnoreCase))));
        }

        return config;
    }

    /// <summary>Swaps the random ids a template's sample makes for ones made from the slug and names.</summary>
    private static IdentityConfig Stable(IdentityConfig sample, string slug)
    {
        var ids = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string Swap(string old, string key)
        {
            if (!Guid.TryParse(old, out _))
            {
                return old;
            }

            if (!ids.TryGetValue(old, out var stable))
            {
                stable = IdentityTemplate.StableGuid($"{slug}/{key}");
                ids[old] = stable;
            }

            return stable;
        }

        if (sample.Settings.Tenant is { } tenant)
        {
            sample.Settings.Tenant = Swap(tenant, "tenant");
        }

        foreach (var group in sample.Groups)
        {
            group.Id = Swap(group.Id, "group/" + group.Name.ToLowerInvariant());
        }

        foreach (var user in sample.Users)
        {
            user.Id = Swap(user.Id, "user/" + user.Username.ToLowerInvariant());
            user.Groups = user.Groups.Select(g => ids.GetValueOrDefault(g, g)).ToList();
        }

        foreach (var app in sample.Apps)
        {
            var old = app.ClientId;
            app.ClientId = Swap(old, "app/" + app.Name.ToLowerInvariant());
            if (app.IdentifierUri is not null)
            {
                app.IdentifierUri = app.IdentifierUri.Replace(old, app.ClientId, StringComparison.OrdinalIgnoreCase);
            }
        }

        return sample;
    }

    public static async Task SeedAsync(IServiceProvider services, CancellationToken ct)
    {
        var status = services.GetRequiredService<IdentitySeedStatus>();
        var options = services.GetRequiredService<IOptions<DevEchoOptions>>().Value;
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("DevEcho.IdentitySeed");
        if (string.IsNullOrWhiteSpace(options.IdentitySeedFile))
        {
            return;
        }

        var path = Path.GetFullPath(options.IdentitySeedFile, services.GetRequiredService<IHostEnvironment>().ContentRootPath);
        status.File = path;
        List<IdentityProviderExport>? items;
        try
        {
            await using var stream = File.OpenRead(path);
            items = await JsonSerializer.DeserializeAsync<List<IdentityProviderExport>>(stream, IdentityStore.Json, ct);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or IOException or UnauthorizedAccessException)
        {
            status.Error = $"Identity seed file {path} isn't a JSON array of identity providers: {ex.Message}";
            logger.LogError("{Error}", status.Error);
            return;
        }

        var replace = string.Equals(options.SeedMode, "replace", StringComparison.OrdinalIgnoreCase);
        var store = services.GetRequiredService<IdentityStore>();
        await using var db = await services.GetRequiredService<IDbContextFactory<IdentityDbContext>>().CreateDbContextAsync(ct);
        var errors = new List<string>();
        foreach (var item in items ?? [])
        {
            var slug = (string.IsNullOrWhiteSpace(item.Slug) ? IdentityTemplates.Find(item.Template)?.DefaultSlug : item.Slug)?.Trim().ToLowerInvariant();
            var existing = slug is null ? null : await db.Providers.FirstOrDefaultAsync(p => p.Slug == slug, ct);
            if (existing is not null && !replace)
            {
                status.Skipped++;
                continue;
            }

            var (entity, problems) = await CreateAsync(db, store, item with { Slug = slug }, keepSlug: true, ct);
            if (problems is not null)
            {
                errors.AddRange(problems.SelectMany(p => p.Value.Select(v => $"{p.Key}: {v}")));
                if (entity is not null)
                {
                    db.Providers.Remove(entity);
                }

                continue;
            }

            if (existing is not null)
            {
                // Keep the id and signing key, so tokens issued before the restart still validate.
                db.Providers.Remove(entity!);
                existing.Name = entity!.Name;
                existing.Template = entity.Template;
                existing.Enabled = entity.Enabled;
                existing.Config = entity.Config;
                existing.UpdatedAt = entity.UpdatedAt;
                status.Replaced++;
            }
            else
            {
                status.Created++;
            }
        }

        await db.SaveChangesAsync(ct);
        store.Invalidate();
        if (errors.Count > 0)
        {
            status.Error = $"Identity seed file {path}: {string.Join(" ", errors)}";
            logger.LogError("{Error}", status.Error);
        }
        else
        {
            logger.LogInformation("Identity seed {Path}: {Created} created, {Replaced} replaced, {Skipped} kept", path, status.Created, status.Replaced, status.Skipped);
        }
    }
}
