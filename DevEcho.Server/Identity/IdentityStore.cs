using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using DevEcho.Server.Calls;
using DevEcho.Server.Identity.Templates;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace DevEcho.Server.Identity;

public static class IdentityTemplates
{
    public static readonly IReadOnlyList<IdentityTemplate> All =
    [
        new EntraIdTemplate(),
        new Auth0Template(),
        new OktaTemplate(),
        new KeycloakTemplate(),
        new GoogleTemplate(),
        new CognitoTemplate(),
        new GenericOidcTemplate(),
        new GenericSamlTemplate(),
    ];

    public static IdentityTemplate? Find(string? id) =>
        All.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase));
}

/// <summary>Loads and saves providers, and builds the per-request <see cref="ProviderContext"/>.</summary>
public sealed class IdentityStore(
    IDbContextFactory<IdentityDbContext> dbFactory,
    IdentityKeys keys,
    SecretProtector secrets,
    IOptions<DevEchoOptions> options,
    TimeProvider time)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    // Providers change only when someone saves; cache them by slug so token calls don't hit SQLite each time.
    private readonly ConcurrentDictionary<string, (IdentityProviderEntity Entity, IdentityConfig Config)> _bySlug = new(StringComparer.OrdinalIgnoreCase);

    public string AdminPath => options.Value.NormalizedAdminPath;

    public void Invalidate() => _bySlug.Clear();

    public async Task<(IdentityProviderEntity Entity, IdentityConfig Config)?> FindBySlugAsync(string slug, CancellationToken ct)
    {
        if (_bySlug.TryGetValue(slug, out var cached))
        {
            return cached;
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var entity = await db.Providers.AsNoTracking().FirstOrDefaultAsync(p => p.Slug == slug.ToLowerInvariant(), ct);
        if (entity is null)
        {
            return null;
        }

        var loaded = (entity, ReadConfig(entity));
        _bySlug[slug] = loaded;
        return loaded;
    }

    /// <summary>The stored config with client secrets decrypted.</summary>
    public IdentityConfig ReadConfig(IdentityProviderEntity entity)
    {
        var config = JsonSerializer.Deserialize<IdentityConfig>(entity.Config, Json) ?? new IdentityConfig();
        foreach (var app in config.Apps)
        {
            if (SecretProtector.IsProtected(app.ClientSecret))
            {
                try
                {
                    app.ClientSecret = secrets.Unprotect(app.ClientSecret);
                }
                catch (Processing.ProcessorException)
                {
                    app.ClientSecret = null;
                }
            }
        }

        return config;
    }

    public string WriteConfig(IdentityConfig config)
    {
        var copy = JsonSerializer.Deserialize<IdentityConfig>(JsonSerializer.Serialize(config, Json), Json)!;
        foreach (var app in copy.Apps)
        {
            app.ClientSecret = string.IsNullOrEmpty(app.ClientSecret) ? null : secrets.Protect(app.ClientSecret);
        }

        return JsonSerializer.Serialize(copy, Json);
    }

    public ProviderContext Context(IdentityProviderEntity entity, IdentityConfig config, HttpRequest request)
    {
        var template = IdentityTemplates.Find(entity.Template) ?? IdentityTemplates.Find("generic-oidc")!;
        var relative = $"{AdminPath}/idp/{entity.Slug}";
        var requestBase = $"{request.Scheme}://{request.Host}{request.PathBase}{relative}";
        var publicBase = string.IsNullOrWhiteSpace(config.Settings.PublicBaseUrl)
            ? requestBase
            : config.Settings.PublicBaseUrl.Trim().TrimEnd('/') + relative;
        return new ProviderContext
        {
            Entity = entity,
            Config = config,
            Template = template,
            Keys = keys.Load(entity.SigningCertificate),
            PublicBase = publicBase,
            RequestBase = requestBase,
        };
    }

    public IdentityProviderEntity NewEntity(string name, string slug, IdentityTemplate template, IdentityConfig config)
    {
        var now = time.GetUtcNow().UtcDateTime;
        return new IdentityProviderEntity
        {
            Id = Guid.CreateVersion7(),
            Name = name,
            Slug = slug,
            Template = template.Id,
            Enabled = true,
            CreatedAt = now,
            UpdatedAt = now,
            Config = WriteConfig(config),
            SigningCertificate = keys.CreateCertificate(name),
        };
    }
}
