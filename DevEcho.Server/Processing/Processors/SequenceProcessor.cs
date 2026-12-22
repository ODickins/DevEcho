using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json.Nodes;

namespace DevEcho.Server.Processing.Processors;

public sealed class SequenceItemSetting
{
    public string? Status { get; set; }
    public string? ContentType { get; set; }
    public string? Body { get; set; }
}

public sealed class SequenceSettings
{
    public string Mode { get; set; } = "cycle";
    public string? Key { get; set; }
    public List<SequenceItemSetting> Responses { get; set; } = [];
}

/// <summary>Answers with the next response from a list on each call, or a random one.</summary>
public sealed class SequenceProcessor(ScribanRenderer renderer) : Processor<SequenceSettings>, IResettableStep
{
    public const string TypeName = "sequence";
    private readonly ConcurrentDictionary<string, (long Call, long LastUsedTicks)> _positions = new();
    private long _nextSweepTicks;

    /// <summary>Most sequences tracked at once (one per flow step and key); past this the least recently used go.</summary>
    private const int MaxTracked = 100_000;

    /// <summary>A sequence nobody called for this long starts again from the first response.</summary>
    private static readonly TimeSpan Unused = TimeSpan.FromHours(24);

    public override string Type => TypeName;
    public override string Name => "Sequence";
    public override string Category => ProcessorCategories.BodyWriter;
    public override string Description => "Cycles through a list of responses on each call, or picks one at random.";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        Field.Select("mode", "Order", ["cycle=In order, then start again", "stopAtLast=In order, then keep sending the last", "random=At random"]),
        Field.ScribanLine("key", "Separate sequence per", "", "Optional Scriban, e.g. {{ request.headers[\"x-apikey\"] }}. Empty: one sequence for everyone."),
        new ProcessorField("responses", "Responses", ProcessorFieldKinds.Rows,
            new JsonArray(
                new JsonObject { ["status"] = "202", ["contentType"] = "application/json", ["body"] = "{ \"state\": \"pending\" }" },
                new JsonObject { ["status"] = "200", ["contentType"] = "application/json", ["body"] = "{ \"state\": \"done\" }" }),
            "Status empty keeps the one from Response setup. Bodies are Scriban templates.",
            Columns:
            [
                Field.ScribanLine("status", "Status", "200"),
                Field.Text("contentType", "Content-Type", "application/json"),
                Field.ScribanBlock("body", "Body (Scriban)", ""),
            ]) with { Required = true },
    ];

    /// <summary>Every sequence starts again from its first response.</summary>
    public void Reset() => _positions.Clear();

    protected override Task ExecuteAsync(ProcessorContext context, SequenceSettings settings, CancellationToken cancellationToken)
    {
        if (settings.Responses.Count == 0)
        {
            throw new ProcessorException("Add at least one response to the sequence.");
        }

        var count = settings.Responses.Count;
        int index;
        string where;
        if (settings.Mode == "random")
        {
            index = Random.Shared.Next(count);
            where = $"picked {index + 1} of {count} at random";
        }
        else
        {
            var key = string.IsNullOrWhiteSpace(settings.Key) ? "" : renderer.Render(settings.Key, context).Trim();
            var position = $"{context.Flow.Id}/{context.Branch?.Order}/{context.StepIndex}/{key}";
            var nowTicks = DateTime.UtcNow.Ticks;
            var call = context.Mode == RunMode.Preview
                ? (_positions.TryGetValue(position, out var last) ? last.Call + 1 : 0)
                : _positions.AddOrUpdate(position, (0, nowTicks), (_, n) => (n.Call + 1, nowTicks)).Call;
            Sweep(nowTicks);
            index = settings.Mode == "stopAtLast" ? (int)Math.Min(call, count - 1) : (int)(call % count);
            where = $"call {call + 1}, response {index + 1} of {count}";
        }

        var item = settings.Responses[index];
        if (!string.IsNullOrWhiteSpace(item.Status))
        {
            if (!int.TryParse(renderer.Render(item.Status, context).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var status) || status is < 200 or > 599)
            {
                throw new ProcessorException($"Response {index + 1} has status '{item.Status}', which is not between 200 and 599.");
            }

            context.Response.StatusCode = status;
        }

        context.Response.SetBody(renderer.Render(item.Body ?? string.Empty, context));
        if (!string.IsNullOrWhiteSpace(item.ContentType))
        {
            context.Response.ContentType = item.ContentType.Trim();
        }

        context.StepNote = where;
        return Task.CompletedTask;
    }

    /// <summary>Once a minute, forgets sequences unused for a day (deleted flows, one-off keys), and caps how many are kept.</summary>
    private void Sweep(long nowTicks)
    {
        var next = Interlocked.Read(ref _nextSweepTicks);
        if (nowTicks < next && _positions.Count <= MaxTracked)
        {
            return;
        }

        if (Interlocked.CompareExchange(ref _nextSweepTicks, nowTicks + TimeSpan.TicksPerMinute, next) != next)
        {
            return;
        }

        var cutoff = nowTicks - Unused.Ticks;
        foreach (var pair in _positions)
        {
            if (pair.Value.LastUsedTicks < cutoff)
            {
                ((ICollection<KeyValuePair<string, (long, long)>>)_positions).Remove(pair);
            }
        }

        var excess = _positions.Count - (MaxTracked * 9 / 10);
        if (excess > 0)
        {
            foreach (var pair in _positions.OrderBy(p => p.Value.LastUsedTicks).Take(excess).ToList())
            {
                ((ICollection<KeyValuePair<string, (long, long)>>)_positions).Remove(pair);
            }
        }
    }
}
