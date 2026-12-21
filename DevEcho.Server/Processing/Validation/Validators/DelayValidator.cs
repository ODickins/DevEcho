using DevEcho.Server.Processing.Processors;

namespace DevEcho.Server.Processing.Validation.Validators;

/// <summary>Ranges (generic); the wait, margin included, can't go past the 5 minute cap.</summary>
public sealed class DelayValidator : IProcessorValidator
{
    public string Type => DelayProcessor.TypeName;

    public void Validate(SettingsScope s, StepContext step)
    {
        WaitWithinCap(s, "milliseconds", "randomMarginPercent");
        if (!step.Step.Enabled || s.HasError("milliseconds") || s.HasError("randomMarginPercent") || s.Number("milliseconds") is not { } ms)
        {
            return;
        }

        // A transaction open across this wait holds the whole store. Past the lock's limit it loses the lock and its
        // changes are thrown away at commit, so refuse a wait that can get there.
        var longest = ms * (1 + (s.Number("randomMarginPercent") ?? 0) / 100);
        var limitMs = State.StateStore.MaxLockHold.TotalMilliseconds;
        if (longest >= limitMs && OpenTransaction(step) is { } begin)
        {
            s.Error("milliseconds",
                $"{begin.Label} holds a store transaction across this wait, and a transaction loses its lock after {limitMs / 1000:0} s. " +
                "Wait less, or commit before this step.");
        }
    }

    /// <summary>The enabled Store transaction step that began a transaction still open at this step, if any.</summary>
    internal static BranchStep? OpenTransaction(StepContext step)
    {
        BranchStep? open = null;
        foreach (var earlier in step.Earlier.Where(e => e.Enabled && e.Is(StoreTransactionProcessor.TypeName)))
        {
            open = earlier.Text("action") is "commit" or "rollback" ? null : earlier;
        }

        return open;
    }

    /// <summary>ComputeDelay caps every wait at 5 minutes; a longer base wait would be cut short.</summary>
    internal static void WaitWithinCap(SettingsScope s, string msKey, string marginKey)
    {
        if (s.HasError(msKey) || s.Number(msKey) is not { } ms)
        {
            return;
        }

        if (ms > CommonRules.MaxWaitMs)
        {
            s.Error(msKey, $"We wait at most {CommonRules.MaxWaitMs} ms (5 minutes). Use {CommonRules.MaxWaitMs} or less.");
        }
        else if (!s.HasError(marginKey) && s.Number(marginKey) is { } margin && ms * (1 + margin / 100) > CommonRules.MaxWaitMs)
        {
            s.Error(marginKey, $"With this margin the wait can reach {ms * (1 + margin / 100):0} ms, over our 5 minute cap. Lower the margin or the wait.");
        }
    }
}
