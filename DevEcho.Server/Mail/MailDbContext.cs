using DevEcho.Server.Messages;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace DevEcho.Server.Mail;

/// <summary>
/// The inbox's own context. It shares DevEcho's SQLite file but keeps its own tables and its own migrations
/// history table (__MailMigrationsHistory), so its migrations never interleave with DevEchoDbContext's.
/// </summary>
public sealed class MailDbContext(DbContextOptions<MailDbContext> options) : DbContext(options)
{
    public const string MigrationsHistoryTable = "__MailMigrationsHistory";

    public DbSet<InboxMessage> Messages => Set<InboxMessage>();

    /// <summary>What flows posted: the Inbox's Messages tab.</summary>
    public DbSet<PostedMessage> PostedMessages => Set<PostedMessage>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<InboxMessage>(e =>
        {
            e.ToTable("InboxMessages");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.From).HasMaxLength(1000);
            e.Property(x => x.To).HasMaxLength(4000);
            e.Property(x => x.Cc).HasMaxLength(4000);
            e.Property(x => x.Recipients).HasMaxLength(4000).IsRequired();
            e.Property(x => x.EnvelopeFrom).HasMaxLength(1000);
            e.Property(x => x.Subject).HasMaxLength(2000).IsRequired();
            e.Property(x => x.MessageId).HasMaxLength(1000);
            e.Property(x => x.Source).HasMaxLength(64);

            // Retention cleanup filters on ReceivedAt; the list pages newest first by Id (UUIDv7).
            e.HasIndex(x => x.ReceivedAt);
            e.HasIndex(x => x.IsRead);

            // As with History: small columns first, bodies and the raw message last, so the list never walks overflow pages.
            var order = 0;
            e.Property(x => x.Id).HasColumnOrder(order++);
            e.Property(x => x.ReceivedAt).HasColumnOrder(order++);
            e.Property(x => x.IsRead).HasColumnOrder(order++);
            e.Property(x => x.From).HasColumnOrder(order++);
            e.Property(x => x.To).HasColumnOrder(order++);
            e.Property(x => x.Cc).HasColumnOrder(order++);
            e.Property(x => x.Recipients).HasColumnOrder(order++);
            e.Property(x => x.EnvelopeFrom).HasColumnOrder(order++);
            e.Property(x => x.Subject).HasColumnOrder(order++);
            e.Property(x => x.MessageId).HasColumnOrder(order++);
            e.Property(x => x.Source).HasColumnOrder(order++);
            e.Property(x => x.Size).HasColumnOrder(order++);
            e.Property(x => x.HasHtml).HasColumnOrder(order++);
            e.Property(x => x.AttachmentCount).HasColumnOrder(order++);
            e.Property(x => x.TextBody).HasColumnOrder(order++);
            e.Property(x => x.HtmlBody).HasColumnOrder(order++);
            e.Property(x => x.Raw).HasColumnOrder(order);
        });

        modelBuilder.Entity<PostedMessage>(e =>
        {
            e.ToTable("InboxPostedMessages");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Channel).HasMaxLength(200).IsRequired();
            e.Property(x => x.Title).HasMaxLength(2000);
            e.Property(x => x.From).HasMaxLength(1000);
            e.Property(x => x.To).HasMaxLength(4000);
            e.Property(x => x.Source).HasMaxLength(64).IsRequired();
            e.Property(x => x.Broker).HasMaxLength(64);
            e.Property(x => x.RequestId).HasMaxLength(64);
            e.Property(x => x.FlowName).HasMaxLength(200);

            e.HasIndex(x => x.ReceivedAt);
            e.HasIndex(x => x.IsRead);
            e.HasIndex(x => x.Channel);

            // Small columns first here too, and the body last.
            var order = 0;
            e.Property(x => x.Id).HasColumnOrder(order++);
            e.Property(x => x.ReceivedAt).HasColumnOrder(order++);
            e.Property(x => x.IsRead).HasColumnOrder(order++);
            e.Property(x => x.Channel).HasColumnOrder(order++);
            e.Property(x => x.Title).HasColumnOrder(order++);
            e.Property(x => x.From).HasColumnOrder(order++);
            e.Property(x => x.To).HasColumnOrder(order++);
            e.Property(x => x.Source).HasColumnOrder(order++);
            e.Property(x => x.Broker).HasColumnOrder(order++);
            e.Property(x => x.RequestId).HasColumnOrder(order++);
            e.Property(x => x.FlowId).HasColumnOrder(order++);
            e.Property(x => x.FlowName).HasColumnOrder(order++);
            e.Property(x => x.Size).HasColumnOrder(order++);
            e.Property(x => x.Details).HasColumnOrder(order++);
            e.Property(x => x.Body).HasColumnOrder(order);
        });
    }

    private sealed class UtcDateTimeConverter() : ValueConverter<DateTime, DateTime>(
        v => v.Kind == DateTimeKind.Utc ? v : v.ToUniversalTime(),
        v => DateTime.SpecifyKind(v, DateTimeKind.Utc));
}
