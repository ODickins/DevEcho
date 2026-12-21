using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace DevEcho.Server.Traffic;

/// <summary>
/// The Traffic page's own context. It shares DevEcho's SQLite file but keeps its own tables and migrations history
/// table (__TrafficMigrationsHistory), so its migrations never interleave with the other contexts'.
/// </summary>
public sealed class TrafficDbContext(DbContextOptions<TrafficDbContext> options) : DbContext(options)
{
    public const string MigrationsHistoryTable = "__TrafficMigrationsHistory";

    public DbSet<TrafficSession> Sessions => Set<TrafficSession>();

    public DbSet<TrafficFrame> Frames => Set<TrafficFrame>();

    public DbSet<TrafficSettingsRow> Settings => Set<TrafficSettingsRow>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<TrafficSession>(e =>
        {
            e.ToTable("TrafficSessions");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.FrameCount);
            e.Property(x => x.Kind).HasMaxLength(16).IsRequired();
            e.Property(x => x.State).HasMaxLength(16).IsRequired();
            e.Property(x => x.ClientIp).HasMaxLength(64);
            e.Property(x => x.Host).HasMaxLength(512).IsRequired();
            e.Property(x => x.ServerIp).HasMaxLength(64);
            e.Property(x => x.Method).HasMaxLength(32);
            e.Property(x => x.Url).HasMaxLength(8192);
            e.Property(x => x.HttpVersion).HasMaxLength(16);
            e.Property(x => x.ReasonPhrase).HasMaxLength(256);
            e.Property(x => x.Upgrade).HasMaxLength(16);
            e.Property(x => x.RequestContentType).HasMaxLength(256);
            e.Property(x => x.ResponseContentType).HasMaxLength(256);
            e.Property(x => x.Error).HasMaxLength(4000);

            // Retention cleanup filters on StartedAt; the list pages newest first by Id (UUIDv7) and filters by these.
            e.HasIndex(x => x.StartedAt);
            e.HasIndex(x => x.Host);
            e.HasIndex(x => x.ClientIp);
            e.HasIndex(x => x.ServerIp);

            // Small columns first, headers and bodies last, so the list never walks overflow pages (as with History).
            var order = 0;
            e.Property(x => x.Id).HasColumnOrder(order++);
            e.Property(x => x.StartedAt).HasColumnOrder(order++);
            e.Property(x => x.Kind).HasColumnOrder(order++);
            e.Property(x => x.State).HasColumnOrder(order++);
            e.Property(x => x.ConnectionId).HasColumnOrder(order++);
            e.Property(x => x.ClientIp).HasColumnOrder(order++);
            e.Property(x => x.ClientPort).HasColumnOrder(order++);
            e.Property(x => x.Host).HasColumnOrder(order++);
            e.Property(x => x.Port).HasColumnOrder(order++);
            e.Property(x => x.ServerIp).HasColumnOrder(order++);
            e.Property(x => x.Method).HasColumnOrder(order++);
            e.Property(x => x.Url).HasColumnOrder(order++);
            e.Property(x => x.HttpVersion).HasColumnOrder(order++);
            e.Property(x => x.StatusCode).HasColumnOrder(order++);
            e.Property(x => x.ReasonPhrase).HasColumnOrder(order++);
            e.Property(x => x.Upgrade).HasColumnOrder(order++);
            e.Property(x => x.RequestContentType).HasColumnOrder(order++);
            e.Property(x => x.ResponseContentType).HasColumnOrder(order++);
            e.Property(x => x.RequestBodySize).HasColumnOrder(order++);
            e.Property(x => x.ResponseBodySize).HasColumnOrder(order++);
            e.Property(x => x.RequestBodyTruncated).HasColumnOrder(order++);
            e.Property(x => x.ResponseBodyTruncated).HasColumnOrder(order++);
            e.Property(x => x.BytesSent).HasColumnOrder(order++);
            e.Property(x => x.BytesReceived).HasColumnOrder(order++);
            e.Property(x => x.ConnectMs).HasColumnOrder(order++);
            e.Property(x => x.TlsMs).HasColumnOrder(order++);
            e.Property(x => x.TimeToFirstByteMs).HasColumnOrder(order++);
            e.Property(x => x.DurationMs).HasColumnOrder(order++);
            e.Property(x => x.FrameCount).HasColumnOrder(order++);
            e.Property(x => x.Error).HasColumnOrder(order++);
            e.Property(x => x.RequestHeaders).HasColumnOrder(order++);
            e.Property(x => x.ResponseHeaders).HasColumnOrder(order++);
            e.Property(x => x.RequestBody).HasColumnOrder(order++);
            e.Property(x => x.ResponseBody).HasColumnOrder(order);
        });

        modelBuilder.Entity<TrafficFrame>(e =>
        {
            e.ToTable("TrafficFrames");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Direction).HasMaxLength(16).IsRequired();
            e.Property(x => x.Type).HasMaxLength(16).IsRequired();
            e.HasIndex(x => new { x.SessionId, x.Sequence });
            e.HasOne<TrafficSession>().WithMany().HasForeignKey(x => x.SessionId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<TrafficSettingsRow>(e =>
        {
            e.ToTable("TrafficSettings");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
        });
    }

    private sealed class UtcDateTimeConverter() : ValueConverter<DateTime, DateTime>(
        v => v.Kind == DateTimeKind.Utc ? v : v.ToUniversalTime(),
        v => DateTime.SpecifyKind(v, DateTimeKind.Utc));
}
