using System.Text.Json.Nodes;

namespace DevEcho.Server.Processing.Processors;

public sealed class DelaySettings
{
    public int Milliseconds { get; set; } = 500;

    /// <summary>Randomizes the delay by up to this percentage either way, e.g. 20 turns 500 ms into 400–600 ms.</summary>
    public double RandomMarginPercent { get; set; }
}

/// <summary>Waits before the response is sent, to simulate a slow API.</summary>
public sealed class DelayProcessor : Processor<DelaySettings>
{
    public const string TypeName = "delay";
    private static readonly TimeSpan MaxDelay = TimeSpan.FromMinutes(5);

    public override string Type => TypeName;
    public override string Name => "Delay";
    public override string Category => ProcessorCategories.Timing;
    public override string Description => "Waits before responding, to simulate a slow API, with an optional random margin.";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        new("milliseconds", "Delay (ms)", ProcessorFieldKinds.Number, JsonValue.Create(500), Min: 0, Max: 600000),
        new("randomMarginPercent", "Random margin (%)", ProcessorFieldKinds.Number, JsonValue.Create(0),
            "Varies the delay by up to this much either way. 20 turns 500 ms into anything from 400 to 600 ms.", Min: 0, Max: 100),
    ];

    public static TimeSpan ComputeDelay(DelaySettings settings, Random random)
    {
        var baseMs = Math.Max(0, settings.Milliseconds);
        var margin = Math.Clamp(settings.RandomMarginPercent, 0, 100) / 100d;
        var factor = 1 + ((random.NextDouble() * 2) - 1) * margin;
        var delay = TimeSpan.FromMilliseconds(Math.Max(0, baseMs * factor));
        return delay < MaxDelay ? delay : MaxDelay;
    }

    protected override Task ExecuteAsync(ProcessorContext context, DelaySettings settings, CancellationToken cancellationToken)
    {
        var delay = ComputeDelay(settings, Random.Shared);
        if (context.Mode == RunMode.Preview)
        {
            context.StepNote = $"Skipped a {delay.TotalMilliseconds:0} ms wait in the preview";
            return Task.CompletedTask;
        }

        return Task.Delay(delay, cancellationToken);
    }
}
