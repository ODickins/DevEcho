using DevEcho.Server.Mail;
using DevEcho.Server.Traffic;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace DevEcho.Server.Admin;

/// <param name="Received">Emails that arrived in the period, by SMTP or from Send email steps.</param>
/// <param name="FromSteps">Of those, how many a Send email step delivered straight to the inbox.</param>
public sealed record MailStatsTotalsDto(int Received, int FromSteps, int WithAttachments, double AvgSizeBytes, int Recipients);

public sealed record MailStatsBucketDto(DateTime Start, int Received);

public sealed record MailRecipientDto(string Address, int Received);

/// <param name="Unread">Unread emails in the whole inbox right now, whatever the range.</param>
/// <param name="Stored">Emails in the whole inbox right now.</param>
public sealed record MailStatsDto(
    string Range,
    DateTime From,
    DateTime To,
    int BucketMinutes,
    bool Enabled,
    bool Listening,
    int Unread,
    int Stored,
    MailStatsTotalsDto Current,
    MailStatsTotalsDto Previous,
    IReadOnlyList<MailStatsBucketDto> Buckets,
    IReadOnlyList<MailRecipientDto> TopRecipients);

/// <param name="Calls">Requests and tunnels through the proxy. Replays from the Traffic page aren't counted.</param>
/// <param name="Decrypted">HTTPS requests we decrypted.</param>
/// <param name="Tunnelled">HTTPS tunnels we passed through without decrypting.</param>
/// <param name="PlainHttp">Plain http:// requests.</param>
/// <param name="Failed">Calls that never got an answer: couldn't connect, TLS failed, or the connection broke.</param>
/// <param name="ErrorResponses">Answered with 4xx or 5xx.</param>
/// <param name="ErrorRate">(Failed + ErrorResponses) / Calls.</param>
/// <param name="AvgMs">Mean time of finished requests. Tunnels are left out, since their time is how long the connection stayed open.</param>
public sealed record TrafficStatsTotalsDto(
    int Calls, int Decrypted, int Tunnelled, int PlainHttp, int Failed, int ErrorResponses, double ErrorRate, double AvgMs, long Bytes, int Hosts);

public sealed record TrafficStatsBucketDto(DateTime Start, int Calls, double? AvgMs, int Errors);

public sealed record TrafficHostDto(string Host, int Calls, double? AvgMs, double ErrorRate, long Bytes);

public sealed record TrafficStatsDto(
    string Range,
    DateTime From,
    DateTime To,
    int BucketMinutes,
    bool Enabled,
    bool Listening,
    bool Decrypting,
    TrafficStatsTotalsDto Current,
    TrafficStatsTotalsDto Previous,
    IReadOnlyList<TrafficStatsBucketDto> Buckets,
    IReadOnlyList<TrafficHostDto> BusiestHosts);

public static partial class AdminApi
{
    private sealed record MailStatRow(DateTime ReceivedAt, string Recipients, long Size, int AttachmentCount, string? Source);

    private sealed record TrafficStatRow(
        DateTime StartedAt, string Kind, string State, int? StatusCode, double? DurationMs, string Host, long BytesSent, long BytesReceived);

    /// <summary>Dashboard numbers for the SMTP inbox and the HTTP proxy, on the same ranges and buckets as /stats.</summary>
    private static void MapServiceStats(RouteGroupBuilder api)
    {
        api.MapGet("/stats/mail", async (string? range, MailDbContext db, IOptions<MailOptions> options, SmtpListenerStatus status,
            TimeProvider time, CancellationToken ct) =>
        {
            var window = StatsWindow.For(range, time);
            var current = new MailAccumulator();
            var previous = new MailAccumulator();
            var buckets = new int[window.BucketCount];
            var recipients = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            await foreach (var m in db.Messages.AsNoTracking()
                .Where(m => m.ReceivedAt >= window.PreviousFrom && m.ReceivedAt < window.To)
                .Select(m => new MailStatRow(m.ReceivedAt, m.Recipients, m.Size, m.AttachmentCount, m.Source))
                .AsAsyncEnumerable()
                .WithCancellation(ct))
            {
                var addresses = m.Recipients.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (m.ReceivedAt < window.From)
                {
                    previous.Add(m, addresses);
                    continue;
                }

                current.Add(m, addresses);
                buckets[window.IndexOf(m.ReceivedAt)]++;
                foreach (var address in addresses)
                {
                    recipients[address] = recipients.GetValueOrDefault(address) + 1;
                }
            }

            var unread = await db.Messages.CountAsync(m => !m.IsRead, ct);
            var stored = await db.Messages.CountAsync(ct);

            return new MailStatsDto(window.Key, window.From, window.To, window.BucketMinutes, options.Value.Enabled, status.Listening,
                unread, stored, current.ToDto(), previous.ToDto(),
                buckets.Select((n, i) => new MailStatsBucketDto(window.BucketStart(i), n)).ToList(),
                recipients
                    .OrderByDescending(kv => kv.Value)
                    .ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                    .Take(5)
                    .Select(kv => new MailRecipientDto(kv.Key.ToLowerInvariant(), kv.Value))
                    .ToList());
        });

        api.MapGet("/stats/traffic", async (string? range, TrafficDbContext db, IOptions<TrafficOptions> options, TrafficProxyStatus status,
            TrafficDecryption decryption, TimeProvider time, CancellationToken ct) =>
        {
            var window = StatsWindow.For(range, time);
            var current = new TrafficAccumulator();
            var previous = new TrafficAccumulator();
            var count = window.BucketCount;
            var calls = new int[count];
            var errors = new int[count];
            var timed = new int[count];
            var sums = new double[count];
            var hosts = new Dictionary<string, TrafficAccumulator>(StringComparer.OrdinalIgnoreCase);

            await foreach (var r in db.Sessions.AsNoTracking()
                .Where(s => s.StartedAt >= window.PreviousFrom && s.StartedAt < window.To && s.Kind != TrafficKinds.Replay)
                .Select(s => new TrafficStatRow(s.StartedAt, s.Kind, s.State, s.StatusCode, s.DurationMs, s.Host, s.BytesSent, s.BytesReceived))
                .AsAsyncEnumerable()
                .WithCancellation(ct))
            {
                if (r.StartedAt < window.From)
                {
                    previous.Add(r);
                    continue;
                }

                current.Add(r);
                var i = window.IndexOf(r.StartedAt);
                calls[i]++;
                errors[i] += TrafficAccumulator.IsError(r) ? 1 : 0;
                if (TrafficAccumulator.TimedMs(r) is { } ms)
                {
                    timed[i]++;
                    sums[i] += ms;
                }

                if (!hosts.TryGetValue(r.Host, out var host))
                {
                    hosts[r.Host] = host = new TrafficAccumulator();
                }

                host.Add(r);
            }

            var buckets = new List<TrafficStatsBucketDto>(count);
            for (var i = 0; i < count; i++)
            {
                buckets.Add(new TrafficStatsBucketDto(window.BucketStart(i), calls[i],
                    timed[i] == 0 ? null : Math.Round(sums[i] / timed[i], 2), errors[i]));
            }

            var busiest = hosts
                .Select(kv => (Host: kv.Key, kv.Value.Timed, Totals: kv.Value.ToDto()))
                .OrderByDescending(h => h.Totals.Calls)
                .ThenBy(h => h.Host, StringComparer.OrdinalIgnoreCase)
                .Take(10)
                .Select(h => new TrafficHostDto(h.Host, h.Totals.Calls, h.Timed == 0 ? null : h.Totals.AvgMs,
                    h.Totals.ErrorRate, h.Totals.Bytes))
                .ToList();

            return new TrafficStatsDto(window.Key, window.From, window.To, window.BucketMinutes, options.Value.Enabled, status.Listening,
                decryption.IsOn, current.ToDto(), previous.ToDto(), buckets, busiest);
        });
    }

    private sealed class MailAccumulator
    {
        private readonly HashSet<string> _recipients = new(StringComparer.OrdinalIgnoreCase);
        private int _received;
        private int _fromSteps;
        private int _withAttachments;
        private long _bytes;

        public void Add(MailStatRow row, string[] addresses)
        {
            _received++;
            _fromSteps += row.Source == "send-email" ? 1 : 0;
            _withAttachments += row.AttachmentCount > 0 ? 1 : 0;
            _bytes += row.Size;
            _recipients.UnionWith(addresses);
        }

        public MailStatsTotalsDto ToDto() => new(
            _received, _fromSteps, _withAttachments, _received == 0 ? 0 : Math.Round((double)_bytes / _received, 0), _recipients.Count);
    }

    private sealed class TrafficAccumulator
    {
        private readonly HashSet<string> _hosts = new(StringComparer.OrdinalIgnoreCase);
        private int _calls, _decrypted, _tunnelled, _plain, _failed, _errorResponses, _timed;
        private double _sumMs;
        private long _bytes;

        /// <summary>Finished requests with a time (tunnels and open requests aren't timed).</summary>
        public int Timed => _timed;

        /// <summary>Failed outright, or answered 4xx/5xx.</summary>
        public static bool IsError(TrafficStatRow row) => row.State == TrafficStates.Failed || row.StatusCode >= 400;

        /// <summary>The request's time, when it finished and isn't a tunnel (a tunnel's time is how long it stayed open).</summary>
        public static double? TimedMs(TrafficStatRow row) =>
            row.Kind != TrafficKinds.Tunnel && row.State == TrafficStates.Done ? row.DurationMs : null;

        public void Add(TrafficStatRow row)
        {
            _calls++;
            switch (row.Kind)
            {
                case TrafficKinds.Https: _decrypted++; break;
                case TrafficKinds.Tunnel: _tunnelled++; break;
                default: _plain++; break;
            }

            if (row.State == TrafficStates.Failed)
            {
                _failed++;
            }
            else if (row.StatusCode >= 400)
            {
                _errorResponses++;
            }

            if (TimedMs(row) is { } ms)
            {
                _timed++;
                _sumMs += ms;
            }

            _bytes += row.BytesSent + row.BytesReceived;
            _hosts.Add(row.Host);
        }

        public TrafficStatsTotalsDto ToDto() => new(
            _calls, _decrypted, _tunnelled, _plain, _failed, _errorResponses,
            _calls == 0 ? 0 : (double)(_failed + _errorResponses) / _calls,
            _timed == 0 ? 0 : Math.Round(_sumMs / _timed, 2),
            _bytes, _hosts.Count);
    }
}
