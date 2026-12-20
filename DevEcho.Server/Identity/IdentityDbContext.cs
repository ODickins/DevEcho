using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace DevEcho.Server.Identity;

/// <summary>
/// Mock sign-in providers. Shares DevEcho's SQLite file but keeps its own table and migrations history
/// (__IdentityMigrationsHistory), like the inbox and the proxy.
/// </summary>
public sealed class IdentityDbContext(DbContextOptions<IdentityDbContext> options) : DbContext(options)
{
    public const string MigrationsHistoryTable = "__IdentityMigrationsHistory";

    public DbSet<IdentityProviderEntity> Providers => Set<IdentityProviderEntity>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<IdentityProviderEntity>(e =>
        {
            e.ToTable("IdentityProviders");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Name).HasMaxLength(200).IsRequired();
            e.Property(x => x.Slug).HasMaxLength(64).IsRequired();
            e.Property(x => x.Template).HasMaxLength(64).IsRequired();
            e.Property(x => x.Config).IsRequired();
            e.Property(x => x.SigningCertificate).IsRequired();
            e.HasIndex(x => x.Slug).IsUnique();
        });
    }

    private sealed class UtcDateTimeConverter() : ValueConverter<DateTime, DateTime>(
        v => v.Kind == DateTimeKind.Utc ? v : v.ToUniversalTime(),
        v => DateTime.SpecifyKind(v, DateTimeKind.Utc));
}
