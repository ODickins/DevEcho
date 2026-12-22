using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace DevEcho.Server.Data;

public sealed class DevEchoDbContext(DbContextOptions<DevEchoDbContext> options) : DbContext(options)
{
    public DbSet<Flow> Flows => Set<Flow>();
    public DbSet<FlowGroup> FlowGroups => Set<FlowGroup>();
    public DbSet<FlowBranch> FlowBranches => Set<FlowBranch>();
    public DbSet<FlowProcessor> FlowProcessors => Set<FlowProcessor>();
    public DbSet<FlowVersion> FlowVersions => Set<FlowVersion>();
    public DbSet<HistoryEntry> History => Set<HistoryEntry>();
    public DbSet<HistoryTag> HistoryTags => Set<HistoryTag>();
    public DbSet<StoredFile> Files => Set<StoredFile>();
    public DbSet<CapturedUpload> CapturedUploads => Set<CapturedUpload>();
    public DbSet<StoreEntry> StoreEntries => Set<StoreEntry>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // SQLite has no time zone; everything is stored as UTC and read back as UTC.
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Flow>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(200).IsRequired();
            e.Property(x => x.Description).HasMaxLength(2000);
            e.Property(x => x.Method).HasMaxLength(16).IsRequired();
            e.Property(x => x.PathTemplate).HasMaxLength(2048).IsRequired();
            e.HasMany(x => x.Branches)
                .WithOne()
                .HasForeignKey(b => b.FlowId)
                .OnDelete(DeleteBehavior.Cascade);
            // Deleting a group keeps its flows.
            e.HasOne(x => x.Group)
                .WithMany()
                .HasForeignKey(x => x.GroupId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<FlowGroup>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(FlowGroup.MaxNameLength).IsRequired().UseCollation("NOCASE");
            e.HasIndex(x => x.Name).IsUnique();
        });

        modelBuilder.Entity<FlowBranch>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(200).IsRequired();
            e.HasIndex(x => new { x.FlowId, x.Order });
            e.HasMany(x => x.Processors)
                .WithOne()
                .HasForeignKey(p => p.BranchId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<FlowProcessor>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Type).HasMaxLength(100).IsRequired();
            e.Property(x => x.Name).HasMaxLength(FlowProcessorLimits.NameLength);
            e.HasIndex(x => new { x.BranchId, x.Order });
        });

        modelBuilder.Entity<FlowVersion>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.ReplacedBy).HasMaxLength(16).IsRequired();
            e.Property(x => x.Summary).HasMaxLength(FlowVersion.MaxSummaryLength).IsRequired();
            e.HasOne<Flow>().WithMany().HasForeignKey(x => x.FlowId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.FlowId, x.Id });

            // The content goes last, so listing versions never walks its overflow pages (see History).
            var order = 0;
            e.Property(x => x.Id).HasColumnOrder(order++);
            e.Property(x => x.FlowId).HasColumnOrder(order++);
            e.Property(x => x.ReplacedAt).HasColumnOrder(order++);
            e.Property(x => x.ReplacedBy).HasColumnOrder(order++);
            e.Property(x => x.Summary).HasColumnOrder(order++);
            e.Property(x => x.Size).HasColumnOrder(order++);
            e.Property(x => x.Content).HasColumnOrder(order);
        });

        modelBuilder.Entity<HistoryTag>(e =>
        {
            e.ToTable("HistoryTags");
            e.HasKey(x => x.Id);
            // NOCASE: filtering by "Happy path" finds "happy path" too, and still uses the index.
            e.Property(x => x.Tag).HasMaxLength(Processing.Processors.TagRequestProcessor.MaxTagLength).UseCollation("NOCASE");
            e.HasIndex(x => new { x.Tag, x.HistoryId });
            e.HasIndex(x => x.HistoryId);
        });

        modelBuilder.Entity<HistoryEntry>(e =>
        {
            e.ToTable("History");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Method).HasMaxLength(16);
            e.Property(x => x.Kind).HasMaxLength(16).HasDefaultValue(HistoryKinds.Request);
            e.Property(x => x.RequestId).HasMaxLength(64);
            e.Property(x => x.ParentRequestId).HasMaxLength(64);

            // Retention cleanup and the dashboard filter on Timestamp.
            e.HasIndex(x => x.Timestamp);
            e.HasIndex(x => new { x.FlowId, x.Timestamp });
            // The History list pages newest first by Id (UUIDv7, so time ordered), optionally for one flow.
            e.HasIndex(x => new { x.FlowId, x.Id });
            // History detail looks up a callback's parent request, and a request's callbacks.
            e.HasIndex(x => x.RequestId);
            e.HasIndex(x => x.ParentRequestId);
            e.HasMany(x => x.Tags).WithOne().HasForeignKey(t => t.HistoryId).OnDelete(DeleteBehavior.Cascade);

            // SQLite stores a row's columns in order and has to walk a large value's overflow pages to reach
            // any column after it. Small columns the list, filters and dashboard read go first; headers,
            // steps and the raw bodies (up to MaxCapturedBodyLength each) go last. Only used when the table
            // is created or rebuilt; the HistoryColumnOrder migration rebuilds it once.
            var order = 0;
            e.Property(x => x.Id).HasColumnOrder(order++);
            e.Property(x => x.Timestamp).HasColumnOrder(order++);
            e.Property(x => x.Kind).HasColumnOrder(order++);
            e.Property(x => x.FlowId).HasColumnOrder(order++);
            e.Property(x => x.FlowName).HasColumnOrder(order++);
            e.Property(x => x.BranchName).HasColumnOrder(order++);
            e.Property(x => x.Method).HasColumnOrder(order++);
            e.Property(x => x.Path).HasColumnOrder(order++);
            e.Property(x => x.QueryString).HasColumnOrder(order++);
            e.Property(x => x.StatusCode).HasColumnOrder(order++);
            e.Property(x => x.DurationMs).HasColumnOrder(order++);
            e.Property(x => x.Error).HasColumnOrder(order++);
            e.Property(x => x.RequestId).HasColumnOrder(order++);
            e.Property(x => x.ParentRequestId).HasColumnOrder(order++);
            e.Property(x => x.RemoteIp).HasColumnOrder(order++);
            e.Property(x => x.RequestContentType).HasColumnOrder(order++);
            e.Property(x => x.RequestBodySize).HasColumnOrder(order++);
            e.Property(x => x.RequestBodyTruncated).HasColumnOrder(order++);
            e.Property(x => x.ResponseContentType).HasColumnOrder(order++);
            e.Property(x => x.ResponseBodySize).HasColumnOrder(order++);
            e.Property(x => x.ResponseBodyTruncated).HasColumnOrder(order++);
            e.Property(x => x.RequestHeaders).HasColumnOrder(order++);
            e.Property(x => x.ResponseHeaders).HasColumnOrder(order++);
            e.Property(x => x.Steps).HasColumnOrder(order++);
            e.Property(x => x.RequestBodyData).HasColumnOrder(order++);
            e.Property(x => x.ResponseBodyData).HasColumnOrder(order);
        });

        modelBuilder.Entity<StoredFile>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.FileName).HasMaxLength(500).IsRequired();
            e.Property(x => x.ContentType).HasMaxLength(200).IsRequired();
        });

        modelBuilder.Entity<CapturedUpload>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Bucket).HasMaxLength(CapturedUploadLimits.BucketLength).IsRequired();
            e.Property(x => x.FlowName).HasMaxLength(200);
            e.Property(x => x.RequestId).HasMaxLength(64).IsRequired();
            e.Property(x => x.FieldName).HasMaxLength(200);
            e.Property(x => x.FileName).HasMaxLength(CapturedUploadLimits.FileNameLength).IsRequired();
            e.Property(x => x.ContentType).HasMaxLength(200).IsRequired();
            e.HasIndex(x => new { x.Bucket, x.CapturedAt });
            e.HasIndex(x => x.CapturedAt);

            // The file bytes go last, so listing uploads never walks the blob's overflow pages (see History).
            var order = 0;
            e.Property(x => x.Id).HasColumnOrder(order++);
            e.Property(x => x.CapturedAt).HasColumnOrder(order++);
            e.Property(x => x.Bucket).HasColumnOrder(order++);
            e.Property(x => x.FlowId).HasColumnOrder(order++);
            e.Property(x => x.FlowName).HasColumnOrder(order++);
            e.Property(x => x.RequestId).HasColumnOrder(order++);
            e.Property(x => x.FieldName).HasColumnOrder(order++);
            e.Property(x => x.FileName).HasColumnOrder(order++);
            e.Property(x => x.ContentType).HasColumnOrder(order++);
            e.Property(x => x.Size).HasColumnOrder(order++);
            e.Property(x => x.Data).HasColumnOrder(order);
        });

        modelBuilder.Entity<StoreEntry>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Scope).HasMaxLength(64).IsRequired();
            e.Property(x => x.StoreName).HasMaxLength(200).IsRequired();
            e.Property(x => x.Key).HasMaxLength(1000).IsRequired();
            e.HasIndex(x => new { x.Scope, x.StoreName, x.Key }).IsUnique();
            e.HasIndex(x => x.ExpiresAt);
        });
    }

    private sealed class UtcDateTimeConverter() : ValueConverter<DateTime, DateTime>(
        v => v.Kind == DateTimeKind.Utc ? v : v.ToUniversalTime(),
        v => DateTime.SpecifyKind(v, DateTimeKind.Utc));
}
