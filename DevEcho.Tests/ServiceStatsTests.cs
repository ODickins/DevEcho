using System.Net.Http.Json;
using DevEcho.Server.Admin;
using DevEcho.Server.Mail;
using DevEcho.Server.Traffic;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DevEcho.Tests;

/// <summary>Dashboard numbers for the SMTP inbox and the HTTP proxy (/admin/api/stats/mail and /stats/traffic).</summary>
public sealed class ServiceStatsTests : IDisposable
{
    private readonly DevEchoFactory _factory = new();
    private readonly HttpClient _client;

    public ServiceStatsTests() => _client = _factory.CreateClient();

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    [Fact]
    public async Task Mail_stats_count_received_unread_attachments_and_top_recipients()
    {
        var now = DateTime.UtcNow;
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MailDbContext>();
            db.Messages.AddRange(
                Mail(now.AddMinutes(-5), "a@example.com, B@example.com", 1000, attachments: 1),
                Mail(now.AddMinutes(-10), "a@example.com", 3000, source: "send-email", read: true),
                Mail(now.AddMinutes(-20), "c@example.com", 2000),
                // Previous hour, for the comparison.
                Mail(now.AddMinutes(-90), "a@example.com", 500, read: true),
                // Outside both ranges, but still in the inbox.
                Mail(now.AddHours(-5), "old@example.com", 500));
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        var stats = (await _client.GetFromJsonAsync<MailStatsDto>("/admin/api/stats/mail?range=1h", cancellationToken: TestContext.Current.CancellationToken))!;

        Assert.Equal("1h", stats.Range);
        Assert.Equal(60, stats.Buckets.Count);
        Assert.Equal(3, stats.Current.Received);
        Assert.Equal(1, stats.Current.FromSteps);
        Assert.Equal(1, stats.Current.WithAttachments);
        Assert.Equal(2000, stats.Current.AvgSizeBytes);
        Assert.Equal(3, stats.Current.Recipients);
        Assert.Equal(1, stats.Previous.Received);
        Assert.Equal(3, stats.Buckets.Sum(b => b.Received));
        Assert.Equal(3, stats.Unread);
        Assert.Equal(5, stats.Stored);
        Assert.Equal("a@example.com", stats.TopRecipients[0].Address);
        Assert.Equal(2, stats.TopRecipients[0].Received);
        Assert.Contains(stats.TopRecipients, r => r.Address == "b@example.com");
        Assert.False(stats.Enabled);
    }

    [Fact]
    public async Task Traffic_stats_split_decrypted_tunnelled_and_plain_and_count_errors()
    {
        var now = DateTime.UtcNow;
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TrafficDbContext>();
            db.Sessions.AddRange(
                Session(now.AddMinutes(-1), TrafficKinds.Https, "api.example.com", 200, 100),
                Session(now.AddMinutes(-2), TrafficKinds.Https, "api.example.com", 500, 300),
                Session(now.AddMinutes(-3), TrafficKinds.Http, "plain.example.com", 404, 50),
                // A tunnel's time is how long it stayed open, so it isn't averaged.
                Session(now.AddMinutes(-4), TrafficKinds.Tunnel, "secure.example.com", null, 60_000),
                Session(now.AddMinutes(-5), TrafficKinds.Http, "down.example.com", null, 5, TrafficStates.Failed),
                // Replays from the Traffic page aren't counted.
                Session(now.AddMinutes(-6), TrafficKinds.Replay, "api.example.com", 200, 10),
                Session(now.AddMinutes(-70), TrafficKinds.Http, "plain.example.com", 200, 10));
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        var stats = (await _client.GetFromJsonAsync<TrafficStatsDto>("/admin/api/stats/traffic?range=1h", cancellationToken: TestContext.Current.CancellationToken))!;

        Assert.Equal(5, stats.Current.Calls);
        Assert.Equal(2, stats.Current.Decrypted);
        Assert.Equal(1, stats.Current.Tunnelled);
        Assert.Equal(2, stats.Current.PlainHttp);
        Assert.Equal(1, stats.Current.Failed);
        Assert.Equal(2, stats.Current.ErrorResponses);
        Assert.Equal(0.6, stats.Current.ErrorRate, 3);
        Assert.Equal(150, stats.Current.AvgMs);
        Assert.Equal(4, stats.Current.Hosts);
        Assert.Equal(1, stats.Previous.Calls);
        Assert.Equal(5, stats.Buckets.Sum(b => b.Calls));
        Assert.Equal(3, stats.Buckets.Sum(b => b.Errors));

        var top = stats.BusiestHosts[0];
        Assert.Equal("api.example.com", top.Host);
        Assert.Equal(2, top.Calls);
        Assert.Equal(200, top.AvgMs);
        Assert.Equal(0.5, top.ErrorRate, 3);
        Assert.Null(stats.BusiestHosts.Single(h => h.Host == "secure.example.com").AvgMs);
        Assert.False(stats.Enabled);
        Assert.False(stats.Decrypting);
    }

    [Fact]
    public async Task Empty_stores_give_zeros_and_a_full_set_of_buckets()
    {
        var mail = (await _client.GetFromJsonAsync<MailStatsDto>("/admin/api/stats/mail?range=7d", cancellationToken: TestContext.Current.CancellationToken))!;
        var traffic = (await _client.GetFromJsonAsync<TrafficStatsDto>("/admin/api/stats/traffic", cancellationToken: TestContext.Current.CancellationToken))!;

        Assert.Equal(0, mail.Current.Received);
        Assert.Equal(84, mail.Buckets.Count);
        Assert.Empty(mail.TopRecipients);
        Assert.Equal("24h", traffic.Range);
        Assert.Equal(48, traffic.Buckets.Count);
        Assert.Equal(0, traffic.Current.ErrorRate);
        Assert.All(traffic.Buckets, b => Assert.Null(b.AvgMs));
    }

    private static InboxMessage Mail(DateTime at, string recipients, long size, int attachments = 0, string? source = "127.0.0.1", bool read = false) => new()
    {
        Id = Guid.CreateVersion7(new DateTimeOffset(at)),
        ReceivedAt = at,
        Recipients = recipients,
        Subject = "Subject",
        Size = size,
        AttachmentCount = attachments,
        Source = source,
        IsRead = read,
    };

    private static TrafficSession Session(DateTime at, string kind, string host, int? status, double duration, string state = TrafficStates.Done) => new()
    {
        Id = Guid.CreateVersion7(new DateTimeOffset(at)),
        StartedAt = at,
        Kind = kind,
        State = state,
        Host = host,
        Port = 443,
        StatusCode = status,
        DurationMs = duration,
        BytesSent = 100,
        BytesReceived = 200,
    };
}
