using DevEcho.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace DevEcho.Server.Admin;

public sealed record StatsTotalsDto(
    int Requests,
    double AvgMs,
    double P95Ms,
    double ErrorRate,
    int FallbackHits,
    int ActiveFlows);

public sealed record StatsBucketDto(DateTime Start, int Requests, double? AvgMs, int Errors);

public sealed record StatusSplitDto(int Success, int Redirect, int ClientError, int ServerError);

public sealed record BusyFlowDto(Guid FlowId, string Name, int Requests, double AvgMs, double ErrorRate);

public sealed record StatsDto(
    string Range,
    DateTime From,
    DateTime To,
    int BucketMinutes,
    StatsTotalsDto Current,
    StatsTotalsDto Previous,
    IReadOnlyList<StatsBucketDto> Buckets,
    StatusSplitDto Status,
    IReadOnlyList<BusyFlowDto> BusiestFlows);

/// <summary>The Dashboard's time range: 1h, 24h (default) or 7d, plus the same length before it for comparison.</summary>
public readonly record struct StatsWindow(string Key, TimeSpan Span, TimeSpan Bucket, DateTime From, DateTime To, DateTime PreviousFrom)
{
    public int BucketCount => (int)(Span / Bucket);

    public int BucketMinutes => (int)Bucket.TotalMinutes;

    /// <summary>Which bucket a time inside [From, To) falls in.</summary>
    public int IndexOf(DateTime time) => Math.Clamp((int)((time - From) / Bucket), 0, BucketCount - 1);

    public DateTime BucketStart(int index) => From + Bucket * index;

    public static StatsWindow For(string? range, TimeProvider time)
    {
        var (key, span, bucket) = (range ?? "24h") switch
        {
            "1h" => ("1h", TimeSpan.FromHours(1), TimeSpan.FromMinutes(1)),
            "7d" => ("7d", TimeSpan.FromDays(7), TimeSpan.FromHours(2)),
            _ => ("24h", TimeSpan.FromHours(24), TimeSpan.FromMinutes(30)),
        };

        var now = time.GetUtcNow().UtcDateTime;
        // Align bucket edges to whole bucket lengths so the chart doesn't shift every second.
        var to = new DateTime((now.Ticks / bucket.Ticks + 1) * bucket.Ticks, DateTimeKind.Utc);
        var from = to - span;
        return new StatsWindow(key, span, bucket, from, to, from - span);
    }
}

public static partial class AdminApi
{
    private sealed record StatRow(DateTime Timestamp, Guid? FlowId, string? FlowName, int StatusCode, double DurationMs);

    /// <summary>Dashboard numbers from History. Callbacks DevEcho made are left out; Test and Debug runs are never recorded.</summary>
    private static void MapStats(RouteGroupBuilder api)
    {
        api.MapGet("/stats", async (string? range, Guid? flowId, DevEchoDbContext db, TimeProvider time, CancellationToken ct) =>
        {
            var (key, span, bucket, from, to, previousFrom) = StatsWindow.For(range, time);

            var query = db.History.AsNoTracking()
                .Where(h => h.Timestamp >= previousFrom && h.Timestamp < to && h.Kind != HistoryKinds.Callback);
            if (flowId is { } id)
            {
                query = query.Where(h => h.FlowId == id);
            }

            // Two ranges of history can be millions of rows, so rows are streamed and summed as they arrive
            // rather than loaded into a list. Only each row's duration is kept, for the p95.
            var count = (int)(span / bucket);
            var current = new TotalsAccumulator();
            var previous = new TotalsAccumulator();
            var bucketCounts = new int[count];
            var bucketSums = new double[count];
            var bucketErrors = new int[count];
            var flows = new Dictionary<Guid, FlowAccumulator>();
            int success = 0, redirect = 0, clientError = 0, serverError = 0;

            await foreach (var r in query
                .Select(h => new StatRow(h.Timestamp, h.FlowId, h.FlowName, h.StatusCode, h.DurationMs))
                .AsAsyncEnumerable()
                .WithCancellation(ct))
            {
                if (r.Timestamp < from)
                {
                    previous.Add(r);
                    continue;
                }

                current.Add(r);
                var isError = r.StatusCode >= 400;
                var index = Math.Clamp((int)((r.Timestamp - from) / bucket), 0, count - 1);
                bucketCounts[index]++;
                bucketSums[index] += r.DurationMs;
                bucketErrors[index] += isError ? 1 : 0;

                switch (r.StatusCode)
                {
                    case < 300: success++; break;
                    case < 400: redirect++; break;
                    case < 500: clientError++; break;
                    default: serverError++; break;
                }

                if (r.FlowId is { } fid)
                {
                    if (!flows.TryGetValue(fid, out var f))
                    {
                        flows[fid] = f = new FlowAccumulator();
                    }

                    f.Requests++;
                    f.SumMs += r.DurationMs;
                    f.Errors += isError ? 1 : 0;
                    if (r.Timestamp >= f.LatestAt)
                    {
                        f.LatestAt = r.Timestamp;
                        f.Name = r.FlowName;
                    }
                }
            }

            var buckets = new List<StatsBucketDto>(count);
            for (var i = 0; i < count; i++)
            {
                buckets.Add(new StatsBucketDto(from + bucket * i, bucketCounts[i],
                    bucketCounts[i] == 0 ? null : Math.Round(bucketSums[i] / bucketCounts[i], 2),
                    bucketErrors[i]));
            }

            var busiest = flows
                .Select(kv => new BusyFlowDto(kv.Key, kv.Value.Name ?? "Flow", kv.Value.Requests,
                    Math.Round(kv.Value.SumMs / kv.Value.Requests, 2), (double)kv.Value.Errors / kv.Value.Requests))
                .OrderByDescending(f => f.Requests)
                .Take(10)
                .ToList();

            return new StatsDto(key, from, to, (int)bucket.TotalMinutes, current.ToDto(), previous.ToDto(), buckets,
                new StatusSplitDto(success, redirect, clientError, serverError),
                busiest);
        });

        MapServiceStats(api);
    }

    private sealed class FlowAccumulator
    {
        public int Requests;
        public double SumMs;
        public int Errors;
        public DateTime LatestAt = DateTime.MinValue;
        public string? Name;
    }

    private sealed class TotalsAccumulator
    {
        private readonly List<double> _durations = [];
        private readonly HashSet<Guid> _flows = [];
        private int _errors;
        private int _fallbackHits;

        public void Add(StatRow row)
        {
            _durations.Add(row.DurationMs);
            _errors += row.StatusCode >= 400 ? 1 : 0;
            if (row.FlowId is { } id)
            {
                _flows.Add(id);
            }
            else
            {
                _fallbackHits++;
            }
        }

        public StatsTotalsDto ToDto()
        {
            if (_durations.Count == 0)
            {
                return new StatsTotalsDto(0, 0, 0, 0, 0, 0);
            }

            _durations.Sort();
            var p95 = _durations[Math.Clamp((int)Math.Ceiling(_durations.Count * 0.95) - 1, 0, _durations.Count - 1)];
            return new StatsTotalsDto(
                _durations.Count,
                Math.Round(_durations.Average(), 2),
                Math.Round(p95, 2),
                (double)_errors / _durations.Count,
                _fallbackHits,
                _flows.Count);
        }
    }
}
