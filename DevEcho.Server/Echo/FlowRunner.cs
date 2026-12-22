using System.Diagnostics;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using DevEcho.Server.Data;
using DevEcho.Server.Flows;
using DevEcho.Server.Processing;
using DevEcho.Server.Requests;
using DevEcho.Server.State;
using DevEcho.Server.Telemetry;

namespace DevEcho.Server.Echo;

/// <summary>Outcome of running one flow against a request.</summary>
public sealed record FlowRunResult(
    ResponseData Response,
    FlowBranch? Branch,
    int? BranchIndex,
    IReadOnlyList<StepLog> Steps,
    string? Error,
    IReadOnlyList<ScheduledCallback> Callbacks,
    string? StoreOutcome = null,
    IReadOnlyList<string>? Tags = null);

/// <summary>
/// One branch being run, one processor at a time. Live requests run it to the end in one go;
/// the debugger steps through it and looks at the state between steps.
/// </summary>
public sealed class BranchRun
{
    private ResponseData? _errorResponse;

    public required ProcessorContext Context { get; init; }
    public CompiledBranch? Branch { get; init; }
    public int? BranchIndex { get; init; }
    public IReadOnlyList<FlowProcessor> Processors { get; init; } = [];

    /// <summary>Index of the next processor to run.</summary>
    public int Position { get; internal set; }

    public List<StepLog> Steps { get; } = [];
    public string? Error { get; private set; }

    /// <summary>What happened to the request's store changes, once it finished.</summary>
    public string? StoreOutcome { get; set; }

    /// <summary>True when the changes held in a transaction couldn't be saved at the end (lost lock, bad value).</summary>
    public bool StoreFailed { get; set; }
    /// <summary>True when the step that just ran asked the debugger to pause (Breakpoint).</summary>
    public bool Paused { get; internal set; }

    /// <summary>A step answered and the rest is skipped, but a step that always runs (Check response) is still to come.</summary>
    internal bool OneMore { get; set; }

    public bool Finished => Error is not null || (Context.Stopped && !OneMore) || Position >= Processors.Count;

    /// <summary>The response to send: the one built so far, or an error response once something failed.</summary>
    public ResponseData Response => _errorResponse ?? Context.Response;

    internal void Fail(ResponseData errorResponse, string error)
    {
        _errorResponse = errorResponse;
        Error = error;
    }

    /// <summary>
    /// The outcome. A transaction whose changes couldn't be saved at the end counts as an error, so history shows it
    /// even though the caller already has its response.
    /// </summary>
    public FlowRunResult ToResult() =>
        new(Response, Branch?.Branch, BranchIndex, Steps,
            Error ?? (StoreFailed ? StoreOutcome : null),
            Error is null ? Context.Callbacks : [], StoreOutcome, [.. Context.Tags]);
}

/// <summary>
/// Picks a flow's branch and runs its processors. Shared by live mock requests, the admin "Test" dialog and the debugger.
/// </summary>
public sealed class FlowRunner(
    ProcessorRegistry processors,
    ConditionEvaluator conditions,
    StateStore store,
    IServiceProvider services,
    ILogger<FlowRunner> logger)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>
    /// Runs the first branch whose conditions pass. Returns null when no branch applies,
    /// so the caller can try the next flow. <paramref name="request"/> must already carry its route values.
    /// </summary>
    public async Task<FlowRunResult?> RunAsync(
        CompiledFlow flow,
        RequestData request,
        RunMode mode,
        int maxCapturedBodyLength,
        CancellationToken cancellationToken,
        string? requireProcessorType = null)
    {
        using var activity = DevEchoTelemetry.Source.StartActivity($"flow {flow.Flow.Name}");
        activity?.SetTag(DevEchoTelemetry.FlowId, flow.Flow.Id.ToString());
        activity?.SetTag(DevEchoTelemetry.FlowName, flow.Flow.Name);
        activity?.SetTag(DevEchoTelemetry.FlowPath, flow.Flow.PathTemplate);
        activity?.SetTag(DevEchoTelemetry.RunMode, mode.ToString());
        activity?.SetTag(DevEchoTelemetry.RequestId, request.Id);

        var run = Start(flow, request, mode, requireProcessorType: requireProcessorType);
        if (run is null)
        {
            activity?.SetTag(DevEchoTelemetry.Matched, false);
            return null;
        }

        activity?.SetTag(DevEchoTelemetry.Matched, true);
        if (run.Branch is not null)
        {
            activity?.SetTag(DevEchoTelemetry.BranchName, run.Branch.Branch.Name);
            activity?.SetTag(DevEchoTelemetry.BranchIndex, run.BranchIndex);
        }

        try
        {
            while (!run.Finished)
            {
                await StepAsync(run, maxCapturedBodyLength, cancellationToken);
            }

            Complete(run);
            var result = run.ToResult();
            activity?.SetTag("http.response.status_code", result.Response.StatusCode);
            activity?.SetTag(DevEchoTelemetry.StoreOutcome, result.StoreOutcome);
            if (result.Error is not null)
            {
                activity.Fail(result.Error);
            }

            return result;
        }
        catch (Exception ex)
        {
            activity.Fail(ex);
            throw;
        }
        finally
        {
            // The caller went away (or something unexpected escaped): never leave the store locked.
            Abandon(run);
        }
    }

    /// <summary>Picks the branch and gets it ready to run. Returns null when no branch applies.</summary>
    /// <param name="requireProcessorType">Only consider branches that have an enabled processor of this type (CORS preflights).</param>
    public BranchRun? Start(CompiledFlow flow, RequestData request, RunMode mode, int? forceBranchIndex = null, string? requireProcessorType = null)
    {
        var context = new ProcessorContext
        {
            Request = request, Flow = flow.Flow, Services = services, Mode = mode, Store = new StoreTransaction(store, dryRun: mode == RunMode.Preview),
        };

        CompiledBranch? branch;
        try
        {
            branch = forceBranchIndex is { } forced
                ? flow.Branches.ElementAtOrDefault(forced)
                : flow.Branches
                    .Where(b => requireProcessorType is null || b.Branch.Processors.Any(p => p.Enabled && p.Type == requireProcessorType))
                    .FirstOrDefault(b => conditions.Matches(b.Conditions, context));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var failed = new BranchRun { Context = context };
            failed.Fail(ErrorResponse(flow.Flow, "Branch conditions", ex.Message), $"Branch conditions: {ex.Message}");
            return failed;
        }

        if (branch is null)
        {
            return null;
        }

        context.Branch = branch.Branch;
        return new BranchRun
        {
            Context = context,
            Branch = branch,
            BranchIndex = flow.Flow.Branches.OrderBy(b => b.IsCatchAll).ThenBy(b => b.Order).ToList().IndexOf(branch.Branch),
            Processors = branch.Branch.Processors.Where(p => p.Enabled).OrderBy(p => p.Order).ToList(),
        };
    }

    /// <summary>Rolls back a store transaction a run left open, so its lock goes back. Safe to call more than once.</summary>
    public static void Abandon(BranchRun run)
    {
        RunCompletions(run, abandoned: true);
        if (run.Context.Store.IsOpen)
        {
            var undone = run.Context.Store.Rollback();
            run.StoreOutcome ??= $"Store transaction rolled back because the request ended early ({undone} change(s) undone)";
        }
    }

    /// <summary>
    /// Ends the run. A store transaction still open is committed or rolled back as its Store transaction step chose.
    /// </summary>
    public static void Complete(BranchRun run)
    {
        RunCompletions(run);
        var store = run.Context.Store;
        if (!store.IsOpen)
        {
            return;
        }

        var failed = run.Error is not null || run.Response.StatusCode >= 500 || run.Response.Fault != ResponseFault.None;
        var commit = store.End switch
        {
            TransactionEnd.Commit => true,
            TransactionEnd.Rollback => false,
            _ => !failed,
        };

        try
        {
            run.StoreOutcome = commit
                ? $"Store transaction committed at the end of the request ({store.Commit()} change(s))"
                : $"Store transaction rolled back at the end of the request ({store.Rollback()} change(s) undone)";
        }
        catch (Exception ex)
        {
            // Commit gives the lock back even when it fails; say what happened instead of crashing the request.
            run.StoreOutcome = ex is ProcessorException ? ex.Message : $"Store transaction failed and was rolled back: {ex.Message}";
            run.StoreFailed = true;
        }
    }

    /// <summary>Tells steps that asked (Idempotency key) how the branch ended. Each callback runs once.</summary>
    private static void RunCompletions(BranchRun run, bool abandoned = false)
    {
        var callbacks = run.Context.OnCompleted.ToList();
        run.Context.OnCompleted.Clear();
        var failed = abandoned || run.Error is not null || run.Response.StatusCode >= 500 || run.Response.Fault != ResponseFault.None;
        foreach (var callback in callbacks)
        {
            try
            {
                callback(run.Response, failed);
            }
            catch (Exception)
            {
                // A step's bookkeeping must never break the response.
            }
        }
    }

    /// <summary>Runs the next processor of the branch.</summary>
    public async Task StepAsync(BranchRun run, int maxCapturedBodyLength, CancellationToken cancellationToken)
    {
        if (run.Finished)
        {
            return;
        }

        var context = run.Context;
        var step = run.Processors[run.Position];
        context.StepIndex = run.Position;
        context.StepNote = null;
        context.PauseRequested = false;
        context.StepSnapshot = null;
        context.StepProblems = null;
        run.Paused = false;
        run.Position++;
        var alreadyStopped = context.Stopped;

        var stepWatch = Stopwatch.StartNew();
        var name = step.Type;
        using var activity = DevEchoTelemetry.Source.StartActivity($"step {step.Type}");
        activity?.SetTag(DevEchoTelemetry.StepType, step.Type);
        activity?.SetTag(DevEchoTelemetry.StepIndex, context.StepIndex);
        activity?.SetTag(DevEchoTelemetry.FlowName, context.Flow.Name);
        try
        {
            if (!processors.TryGet(step.Type, out var processor))
            {
                throw new ProcessorException($"Unknown processor type '{step.Type}'.");
            }

            name = string.IsNullOrWhiteSpace(step.Name) ? processor.Name : step.Name;
            activity?.SetTag(DevEchoTelemetry.StepName, name);
            var stepSettings = JsonNode.Parse(step.Settings) as JsonObject ?? new JsonObject();
            await processor.ExecuteAsync(context, stepSettings, cancellationToken);
            context.RecordStep(step.Type, name);
            var output = context.Previous!;
            run.Steps.Add(new StepLog(
                step.Type, name, true, stepWatch.Elapsed.TotalMilliseconds, null,
                output.StatusCode, output.Headers, output.ContentType,
                Truncate(output.Body, maxCapturedBodyLength).Value,
                alreadyStopped ? context.StepNote : context.StopReason ?? context.StepNote,
                context.StepSnapshot,
                context.StepProblems));
            run.Paused = context.PauseRequested;
            activity?.SetTag(DevEchoTelemetry.StepNote, alreadyStopped ? context.StepNote : context.StopReason ?? context.StepNote);
            if (context.Stopped)
            {
                SkipToLast(run);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            var message = ex is ProcessorException or JsonException ? ex.Message : $"{ex.GetType().Name}: {ex.Message}";
            activity?.SetTag(DevEchoTelemetry.StepName, name);
            activity.Fail(message);
            if (ex is not ProcessorException and not JsonException)
            {
                activity?.AddException(ex);
            }

            if (ex is not ProcessorException)
            {
                logger.LogWarning(ex, "Processor {Processor} failed in flow {Flow}", step.Type, context.Flow.Name);
            }

            run.Steps.Add(new StepLog(step.Type, name, false, stepWatch.Elapsed.TotalMilliseconds, message, Note: context.StepNote, Problems: context.StepProblems));
            run.Fail(ErrorResponse(context.Flow, name, message), $"{name}: {message}");
        }
    }

    /// <summary>The branch has its answer: skips to the next step that looks at the finished one, if there is any.</summary>
    private void SkipToLast(BranchRun run)
    {
        var next = Enumerable.Range(run.Position, run.Processors.Count - run.Position)
            .FirstOrDefault(i => processors.TryGet(run.Processors[i].Type, out var p) && p.RunsLast, -1);
        run.OneMore = next >= 0;
        for (; run.Position < next; run.Position++)
        {
            var step = run.Processors[run.Position];
            var name = !string.IsNullOrWhiteSpace(step.Name) ? step.Name : processors.TryGet(step.Type, out var p) ? p.Name : step.Type;
            run.Steps.Add(new StepLog(step.Type, name, true, 0, null, Note: "Skipped: an earlier step answered", Skipped: true));
        }
    }

    public static ResponseData ErrorResponse(Flow flow, string processor, string message)
    {
        var response = new ResponseData
        {
            StatusCode = StatusCodes.Status500InternalServerError,
            ContentType = "application/json; charset=utf-8",
            Body = JsonSerializer.Serialize(new { errorMessage = message, flow = flow.Name, processor }, JsonOptions),
        };
        response.Headers["X-DevEcho-Error"] = message;
        return response;
    }

    public static ResponseData NotMatchedResponse(RequestData request, int pathMatches, string adminPath)
    {
        var body = new
        {
            message = pathMatches == 0
                ? $"DevEcho: no flow matched {request.Method} {request.Path}. Create one in the DevEcho web UI."
                : $"DevEcho: {pathMatches} flow(s) matched {request.Method} {request.Path}, but none of their branches' conditions passed.",
            adminApi = adminPath + "/api",
            request = new
            {
                method = request.Method,
                path = request.Path,
                query = request.Query,
                headers = request.Headers,
                body = request.Body,
            },
        };

        var response = new ResponseData
        {
            StatusCode = StatusCodes.Status404NotFound,
            ContentType = "application/json; charset=utf-8",
            Body = JsonSerializer.Serialize(body, JsonOptions),
        };
        response.Headers["X-DevEcho-Unmatched"] = "true";
        return response;
    }

    public static (string? Value, bool Truncated) Truncate(string? value, int maxLength) =>
        value is null || maxLength <= 0 || value.Length <= maxLength
            ? (value, false)
            : (value[..maxLength], true);
}
