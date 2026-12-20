using DevEcho.Server.State;

namespace DevEcho.Server.Processing.Processors;

public sealed class StoreTransactionSettings
{
    public string Action { get; set; } = "begin";
    public string AtEnd { get; set; } = "commit";
}

/// <summary>
/// Begins, commits or rolls back a Stateful store transaction. Between Begin and Commit, store changes
/// (from Stateful store steps and store.set) are held, and later steps already see them.
/// </summary>
public sealed class StoreTransactionProcessor : Processor<StoreTransactionSettings>
{
    public const string TypeName = "store-transaction";

    public override string Type => TypeName;
    public override string Name => "Store transaction";
    public override string Category => ProcessorCategories.Data;
    public override string Description => "Begins, commits or rolls back a transaction. While one is open the store is locked: reads are fresh and no other request can change it.";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        Field.Select("action", "Do this", ["begin=Begin a transaction", "commit=Commit: save the held changes", "rollback=Roll back: undo the held changes"],
            "Begin locks the store for this request, so you can read a value, use it in the body and update it with nothing slipping in between. Other requests wait (up to 10 s). Without a transaction, store changes are saved as soon as their step runs."),
        Field.Select("atEnd", "If still open at the end",
            ["commit=Commit", "rollback=Roll back", "commitUnlessFailed=Commit, unless the request failed (processor error, fault or 5xx)"],
            "What we do when no later step commits or rolls back before the request ends.",
            visibleWhen: "action=begin"),
    ];

    protected override async Task ExecuteAsync(ProcessorContext context, StoreTransactionSettings settings, CancellationToken cancellationToken)
    {
        var transaction = context.Store;
        switch (settings.Action)
        {
            case "commit":
                context.StepNote = transaction.IsOpen
                    ? $"Committed {transaction.Commit()} change(s)"
                    : "No transaction was open; nothing to commit";
                break;
            case "rollback":
                context.StepNote = transaction.IsOpen
                    ? $"Rolled back {transaction.Rollback()} change(s)"
                    : "No transaction was open; nothing to roll back";
                break;
            default:
                var end = settings.AtEnd switch
                {
                    "rollback" => TransactionEnd.Rollback,
                    "commitUnlessFailed" => TransactionEnd.CommitUnlessFailed,
                    _ => TransactionEnd.Commit,
                };
                await transaction.BeginAsync(end, cancellationToken);
                context.StepNote = end switch
                {
                    TransactionEnd.Rollback => "Transaction begun, store locked; rolls back at the end unless committed",
                    TransactionEnd.CommitUnlessFailed => "Transaction begun, store locked; commits at the end unless the request fails",
                    _ => "Transaction begun, store locked; commits at the end unless rolled back",
                };
                break;
        }
    }
}
