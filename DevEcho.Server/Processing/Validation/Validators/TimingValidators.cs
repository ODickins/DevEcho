using System.Globalization;
using DevEcho.Server.Processing.Processors;

namespace DevEcho.Server.Processing.Validation.Validators;

/// <summary>Fastest ≤ p50 ≤ p95 ≤ p99 ≤ slowest.</summary>
public sealed class LatencyProfileValidator : IProcessorValidator
{
    public string Type => LatencyProfileProcessor.TypeName;

    public void Validate(SettingsScope s, StepContext step)
    {
        s.NotMoreThan("minMs", "p50Ms", "Fastest can't be slower than p50.");
        s.NotMoreThan("p50Ms", "p95Ms", "p50 can't be slower than p95.");
        s.NotMoreThan("p95Ms", "p99Ms", "p95 can't be slower than p99.");
        s.NotMoreThan("p99Ms", "maxMs", "p99 can't be slower than the slowest.");
    }
}

/// <summary>Nothing beyond the number ranges.</summary>
public sealed class ColdStartValidator : IProcessorValidator
{
    public string Type => ColdStartProcessor.TypeName;

    public void Validate(SettingsScope s, StepContext step)
    {
    }
}

/// <summary>The one-request wait can't be longer than the longest wait.</summary>
public sealed class LoadLatencyValidator : IProcessorValidator
{
    public string Type => LoadLatencyProcessor.TypeName;

    public void Validate(SettingsScope s, StepContext step) =>
        s.NotMoreThan("baseMs", "maxMs", "The wait with one request can't be longer than the longest wait.");
}

/// <summary>Days are day names or ranges; times are HH:mm and differ; the time zone exists.</summary>
public sealed class TimeWindowValidator : IProcessorValidator
{
    public string Type => TimeWindowProcessor.TypeName;

    public void Validate(SettingsScope s, StepContext step)
    {
        s.Check("days", v => TimeWindowProcessor.ParseDays(v) is null ? "Use day names like Mon,Wed,Fri or a range like Mon-Fri." : null);
        s.Check("from", v => TimeWindowProcessor.TryTime(v, out _) ? null : "Write a time like 02:00.");
        s.Check("to", v => TimeWindowProcessor.TryTime(v, out _) ? null : "Write a time like 03:00.");
        if (TimeWindowProcessor.TryTime(s.Value("from"), out var from) && TimeWindowProcessor.TryTime(s.Value("to"), out var to) && from == to)
        {
            s.Error("to", "From and Until are the same, so the window is empty. Pick another time.");
        }

        s.Check("timeZone", v => TimeWindowProcessor.FindZone(v) is null ? $"We don't know the time zone {v.Trim()}. Use an IANA name such as Europe/London." : null);
    }
}

/// <summary>A written moment is an ISO date and time; a shift is days.hours:minutes:seconds.</summary>
public sealed class FreezeClockValidator : IProcessorValidator
{
    public string Type => FreezeClockProcessor.TypeName;

    public void Validate(SettingsScope s, StepContext step)
    {
        if (s.IsVisible("at"))
        {
            s.Check("at", v => v.Contains("{{") || DateTimeOffset.TryParse(v.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out _)
                ? null
                : "Write a date and time like 2026-02-28T23:59:30Z.");
        }

        if (s.IsVisible("shift"))
        {
            s.Check("shift", v => TimeSpan.TryParse(v.Trim(), CultureInfo.InvariantCulture, out _)
                ? null
                : "Write it as days.hours:minutes:seconds, e.g. 1.00:00:00 or -0.02:00:00.");
        }
    }
}
