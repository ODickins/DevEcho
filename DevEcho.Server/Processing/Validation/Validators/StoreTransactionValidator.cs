using DevEcho.Server.Processing.Processors;

namespace DevEcho.Server.Processing.Validation.Validators;

/// <summary>
/// Commit and Roll back need a transaction begun earlier in the branch (and not already ended); Begin can't start a
/// second one while one is open (that fails the request); a Begin with nothing after it holds nothing.
/// </summary>
public sealed class StoreTransactionValidator : IProcessorValidator
{
    public string Type => StoreTransactionProcessor.TypeName;

    public void Validate(SettingsScope s, StepContext step)
    {
        if (!step.Step.Enabled)
        {
            return;
        }

        // Replay the earlier transaction steps. A switched-off Begin still counts as "there is a Begin", so switching one
        // off to try something doesn't make its Commit an error; it just doesn't open anything.
        BranchStep? open = null;
        var begunSinceLastEnd = false;
        foreach (var earlier in step.Earlier.Where(e => e.Is(Type)))
        {
            if (Action(earlier) is "commit" or "rollback")
            {
                if (earlier.Enabled)
                {
                    open = null;
                    begunSinceLastEnd = false;
                }
            }
            else
            {
                begunSinceLastEnd = true;
                if (earlier.Enabled)
                {
                    open ??= earlier;
                }
            }
        }

        var action = Action(step.Step);
        if (action is "commit" or "rollback")
        {
            if (open is null && !begunSinceLastEnd)
            {
                s.Error("action", $"There's no open transaction to {(action == "commit" ? "commit" : "roll back")}. "
                    + "Add a Store transaction step that begins one earlier in this branch.");
            }

            return;
        }

        if (open is not null)
        {
            s.Error("action", $"{open.Label} already began a transaction. Commit or roll it back before beginning another.");
        }
        else if (!step.Later.Any(l => l.Enabled))
        {
            s.Error("action", "Nothing runs after this step, so the transaction would hold no changes. Move it above the steps that read or change the store.");
        }
    }

    private static string Action(BranchStep step) => step.Text("action") is { Length: > 0 } action ? action : "begin";
}
