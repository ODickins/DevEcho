using System.Diagnostics;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using DevEcho.Server.Data;
using DevEcho.Server.Flows;
using DevEcho.Server.Processing;
using DevEcho.Server.Processing.Processors;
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

/// <summary>A step that ran or is next, for the debugger's list.</summary>
/// <param name="Key">Says which step it is: its place in each branch on the way to it, e.g. "2/0" for the first step of the flow step 3 calls.</param>
/// <param name="FlowName">The flow it belongs to.</param>
public sealed record RunStep(FlowProcessor Processor, string Key, int Depth, string FlowName);

/// <summary>A branch on its way through its steps: the one that answers the request, or one a Call flow step is running.</summary>
internal sealed class RunFrame
{
    public required Flow Flow { get; init; }
    public IReadOnlyList<FlowProcessor> Processors { get; init; } = [];

    /// <summary>Index of the next processor to run.</summary>
    public int Position { get; set; }

    /// <summary>A step answered and the rest is skipped, but a step that always runs (Check response) is still to come.</summary>
    public bool OneMore { get; set; }

    /// <summary>The Call flow step that runs this branch; null for the one that answers the request.</summary>
    public OpenCall? Call { get; init; }

    public bool Finished(ProcessorContext context) => (context.Stopped && !OneMore) || Position >= Processors.Count;
}

/// <summary>A Call flow step whose flow is running: what to put back afterwards, and what the flow did to the answer.</summary>
internal sealed class OpenCall
{
    public required string StepName { get; init; }

    /// <summary>The step's place in <see cref="BranchRun.Steps"/>.</summary>
    public required int LogIndex { get; init; }

    /// <summary>In front of the keys of the called flow's steps.</summary>
    public required string KeyPrefix { get; init; }
    public required bool KeepStatus { get; init; }

    public required Flow CallerFlow { get; init; }
    public required FlowBranch? CallerBranch { get; init; }
    public required List<StepOutput> CallerSteps { get; init; }
    public required int StatusBefore { get; init; }

    public string BranchName { get; set; } = string.Empty;

    /// <summary>The status the called flow's Response setup set; null when it set none, or when it doesn't count.</summary>
    public int? SetupStatus { get; set; }
    public bool WroteBody { get; set; }

    /// <summary>Time spent in the step and in everything it ran. Added up from the steps, so waiting in the debugger doesn't count.</summary>
    public double DurationMs { get; set; }
    public Activity? Activity { get; init; }

    /// <summary>Whether the called flow gives the request its answer, as opposed to doing its part and handing back.</summary>
    public bool Answers(ProcessorContext context) => context.Stopped || WroteBody || SetupStatus >= 400;
}

/// <summary>
/// One branch being run, one processor at a time. Live requests run it to the end in one go;
/// the debugger steps through it and looks at the state between steps.
/// </summary>
public sealed class BranchRun
{
    private ResponseData? _errorResponse;
    private readonly List<RunStep> _ran = [];

    public required ProcessorContext Context { get; init; }

    /// <summary>The flow that answers, whatever flows it calls.</summary>
    public required Flow Flow { get; init; }
    public CompiledBranch? Branch { get; init; }
    public int? BranchIndex { get; init; }

    /// <summary>The flows Call flow steps can run.</summary>
    internal FlowLookup Flows { get; init; } = FlowLookup.Empty;

    /// <summary>The branch, then each called one that is still running. The last one runs next.</summary>
    internal List<RunFrame> Frames { get; } = [];

    /// <summary>How many flows were called so far.</summary>
    internal int Calls { get; set; }

    /// <summary>Called flows' steps keep this much of the bodies they saw between them, so many calls can't fill History with copies.</summary>
    internal long? NestedBodyLeft { get; set; }

    /// <summary>For a CORS preflight, the processor type a branch needs to answer it.</summary>
    internal string? RequiredProcessor { get; init; }

    public List<StepLog> Steps { get; } = [];
    public string? Error { get; private set; }

    /// <summary>What happened to the request's store changes, once it finished.</summary>
    public string? StoreOutcome { get; set; }

    /// <summary>True when the changes held in a transaction couldn't be saved at the end (lost lock, bad value).</summary>
    public bool StoreFailed { get; set; }

    /// <summary>True when the step that just ran asked the debugger to pause (Breakpoint).</summary>
    public bool Paused { get; internal set; }

    public bool Finished => Error is not null || Frames.Count == 0 || (Frames.Count == 1 && Frames[0].Finished(Context));

    /// <summary>The steps that ran, in line with <see cref="Steps"/>, and the ones to come as far as we know: a flow's steps show up once it is called.</summary>
    public IEnumerable<RunStep> AllSteps() => _ran.Concat(
        Enumerable.Range(0, Frames.Count).Reverse().SelectMany(depth =>
            Enumerable.Range(Frames[depth].Position, Frames[depth].Processors.Count - Frames[depth].Position).Select(i => Describe(depth, i))));

    /// <summary>The response to send: the one built so far, or an error response once something failed.</summary>
    public ResponseData Response => _errorResponse ?? Context.Response;

    /// <summary>Notes what a step of the running branch did.</summary>
    internal void Log(int position, StepLog log)
    {
        var depth = Frames.Count - 1;
        _ran.Add(Describe(depth, position));
        Steps.Add(log with { Depth = depth });
        if (Frames[^1].Call is { } call)
        {
            call.DurationMs += log.DurationMs;
        }
    }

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

    private RunStep Describe(int depth, int position)
    {
        var frame = Frames[depth];
        return new RunStep(frame.Processors[position], (frame.Call?.KeyPrefix ?? string.Empty) + position, depth, frame.Flow.Name);
    }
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
        string? requireProcessorType = null,
        FlowLookup? flows = null)
    {
        using var activity = DevEchoTelemetry.Source.StartActivity($"flow {flow.Flow.Name}");
        activity?.SetTag(DevEchoTelemetry.FlowId, flow.Flow.Id.ToString());
        activity?.SetTag(DevEchoTelemetry.FlowName, flow.Flow.Name);
        activity?.SetTag(DevEchoTelemetry.FlowPath, flow.Flow.PathTemplate);
        activity?.SetTag(DevEchoTelemetry.RunMode, mode.ToString());
        activity?.SetTag(DevEchoTelemetry.RequestId, request.Id);

        var run = Start(flow, request, mode, requireProcessorType: requireProcessorType, flows: flows);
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
    /// <param name="flows">The flows Call flow steps can run.</param>
    public BranchRun? Start(CompiledFlow flow, RequestData request, RunMode mode, int? forceBranchIndex = null, string? requireProcessorType = null, FlowLookup? flows = null)
    {
        flows ??= FlowLookup.Empty;
        var context = new ProcessorContext
        {
            Request = request, Flow = flow.Flow, AnsweringFlow = flow.Flow, Services = services, Mode = mode, Store = new StoreTransaction(store, dryRun: mode == RunMode.Preview),
        };

        CompiledBranch? branch;
        try
        {
            branch = forceBranchIndex is { } forced
                ? flow.Branches.ElementAtOrDefault(forced)
                : flow.Branches
                    .Where(b => requireProcessorType is null || HasStep(b, requireProcessorType, flows))
                    .FirstOrDefault(b => conditions.Matches(b.Conditions, context));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var failed = new BranchRun { Context = context, Flow = flow.Flow };
            failed.Fail(ErrorResponse(flow.Flow, "Branch conditions", ex.Message), $"Branch conditions: {ex.Message}");
            return failed;
        }

        if (branch is null)
        {
            return null;
        }

        context.Branch = branch.Branch;
        var run = new BranchRun
        {
            Context = context,
            Flow = flow.Flow,
            Flows = flows,
            RequiredProcessor = requireProcessorType,
            Branch = branch,
            BranchIndex = flow.Flow.Branches.OrderBy(b => b.IsCatchAll).ThenBy(b => b.Order).ToList().IndexOf(branch.Branch),
        };
        run.Frames.Add(new RunFrame { Flow = flow.Flow, Processors = StepsOf(branch) });
        return run;
    }

    private static List<FlowProcessor> StepsOf(CompiledBranch branch) => branch.Branch.Processors.Where(p => p.Enabled).OrderBy(p => p.Order).ToList();

    /// <summary>True when the branch has a step of this type switched on, itself or in a flow it calls.</summary>
    private static bool HasStep(CompiledBranch branch, string type, FlowLookup flows)
    {
        return Has(branch, []);

        bool Has(CompiledBranch b, HashSet<Guid> seen) => b.Branch.Processors.Any(p => p.Enabled && (p.Type == type
            || (FlowCalls.TargetOf(p) is { } id && seen.Add(id) && flows.Find(id)?.Branches.Any(inner => Has(inner, seen)) == true)));
    }

    /// <summary>Rolls back a store transaction a run left open, so its lock goes back. Safe to call more than once.</summary>
    public static void Abandon(BranchRun run)
    {
        RunCompletions(run, abandoned: true);
        foreach (var frame in run.Frames)
        {
            frame.Call?.Activity?.Dispose();
        }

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

    /// <summary>Runs the next processor. When that is a Call flow step, the one after it is the called flow's first.</summary>
    public async Task StepAsync(BranchRun run, int maxCapturedBodyLength, CancellationToken cancellationToken)
    {
        if (run.Finished)
        {
            return;
        }

        var context = run.Context;
        var frame = run.Frames[^1];
        var position = frame.Position++;
        var step = frame.Processors[position];
        context.StepIndex = position;
        context.StepNote = null;
        context.PauseRequested = false;
        context.StepSnapshot = null;
        context.StepProblems = null;
        context.Call = null;
        run.Paused = false;
        var alreadyStopped = context.Stopped;

        var stepWatch = Stopwatch.StartNew();
        var name = step.Type;
        // The steps of a called flow go under the step that called it, which is still open.
        var activity = DevEchoTelemetry.Source.StartActivity($"step {step.Type}", ActivityKind.Internal, frame.Call?.Activity?.Context ?? default);
        var called = false;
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
            if (processor.RunsLast && frame.Call?.Answers(context) == false)
            {
                // It looks at a finished answer, and this flow is about to hand back an unfinished one.
                run.Log(position, new StepLog(step.Type, name, true, 0, null, Note: "Skipped: this flow doesn't give the answer", Skipped: true));
                Return(run);
                return;
            }

            await processor.ExecuteAsync(context, stepSettings, cancellationToken);
            if (context.Call is { } call)
            {
                called = Enter(run, call, step.Type, name, position, stepWatch.Elapsed.TotalMilliseconds, activity);
                Return(run); // Nothing to run in it: straight back.
                return;
            }

            if (frame.Call is { } open)
            {
                open.WroteBody |= processor.IsBodyWriter;
                if (processor.Type == ResponseSetupProcessor.TypeName && !(stepSettings.ContainsKey("statusCode") && stepSettings["statusCode"] is null))
                {
                    if (open.KeepStatus)
                    {
                        context.Response.StatusCode = open.StatusBefore;
                    }
                    else
                    {
                        open.SetupStatus = context.Response.StatusCode;
                    }
                }
            }

            context.RecordStep(step.Type, name);
            var output = context.Previous!;
            run.Log(position, new StepLog(
                step.Type, name, true, stepWatch.Elapsed.TotalMilliseconds, null,
                output.StatusCode, output.Headers, output.ContentType,
                Keep(run, output.Body, maxCapturedBodyLength),
                alreadyStopped ? context.StepNote : context.StopReason ?? context.StepNote,
                context.StepSnapshot,
                context.StepProblems));
            run.Paused = context.PauseRequested;
            activity?.SetTag(DevEchoTelemetry.StepNote, alreadyStopped ? context.StepNote : context.StopReason ?? context.StepNote);
            if (context.Stopped)
            {
                SkipToLast(run);
            }

            Return(run);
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

            run.Log(position, new StepLog(step.Type, name, false, stepWatch.Elapsed.TotalMilliseconds, message, Note: context.StepNote, Problems: context.StepProblems));
            var where = string.Concat(run.Frames.Skip(1).Select(f => $"{f.Flow.Name} › "));
            FailCalls(run, $"{name}: {message}");
            run.Fail(ErrorResponse(context.Flow, name, message), $"{where}{name}: {message}");
        }
        finally
        {
            if (!called)
            {
                activity?.Dispose();
            }
        }
    }

    /// <summary>
    /// Makes the called flow's branch the one that runs next. Its steps see its own name, stores and earlier steps, as when it
    /// answers a request itself, and share everything else with the caller: the request, vars and the response so far.
    /// </summary>
    /// <returns>False when none of its branches applies, so there is nothing to run.</returns>
    private bool Enter(BranchRun run, FlowCallRequest call, string type, string name, int position, double durationMs, Activity? activity)
    {
        var context = run.Context;
        var target = run.Flows.Find(call.FlowId)
            ?? throw new ProcessorException("We can't find the flow this step calls. It may have been deleted, so pick another one.");
        activity?.SetTag(DevEchoTelemetry.CalledFlow, target.Flow.Name);

        // Saving already refuses these. This is for flows that got past it, such as two saved at the same moment.
        if (run.Frames.Any(f => f.Flow.Id == target.Flow.Id))
        {
            throw new ProcessorException($"“{target.Flow.Name}” is already running, so calling it from here would never end.");
        }

        if (run.Frames.Count >= CallFlowProcessor.MaxDepth)
        {
            throw new ProcessorException($"Flows can call each other up to {CallFlowProcessor.MaxDepth} deep, and “{target.Flow.Name}” would be one more.");
        }

        if (++run.Calls > CallFlowProcessor.MaxCalls)
        {
            throw new ProcessorException($"This request already called {CallFlowProcessor.MaxCalls} flows, which is the most it can.");
        }

        var open = new OpenCall
        {
            StepName = name,
            LogIndex = run.Steps.Count,
            KeyPrefix = $"{run.Frames[^1].Call?.KeyPrefix}{position}/",
            KeepStatus = call.KeepStatus,
            CallerFlow = context.Flow,
            CallerBranch = context.Branch,
            CallerSteps = context.Steps,
            StatusBefore = context.Response.StatusCode,
            DurationMs = durationMs,
            Activity = activity,
        };
        context.Flow = target.Flow;
        context.Branch = null;
        context.Steps = [];
        CompiledBranch? branch;
        try
        {
            // A CORS preflight goes to the branch that answers it, as it does in the flow itself.
            var answersPreflight = run.RequiredProcessor is { } required ? target.Branches.Where(b => HasStep(b, required, run.Flows)).ToList() : [];
            branch = (answersPreflight.Count > 0 ? answersPreflight : target.Branches).FirstOrDefault(b => conditions.Matches(b.Conditions, context));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            GiveBack(context, open);
            throw new ProcessorException($"Branch conditions of “{target.Flow.Name}”: {ex.Message}");
        }

        var log = new StepLog(type, name, true, durationMs, null, Note: $"Running “{target.Flow.Name}”", CalledFlowId: target.Flow.Id, CalledFlow: target.Flow.Name);
        run.Log(position, log);
        if (branch is null)
        {
            GiveBack(context, open);
            context.RecordStep(type, name);
            run.Steps[open.LogIndex] = Outcome(run.Steps[open.LogIndex], context, $"No branch of “{target.Flow.Name}” applied, so we carried on");
            return false;
        }

        open.BranchName = branch.Branch.Name;
        context.Branch = branch.Branch;
        run.Frames.Add(new RunFrame { Flow = target.Flow, Processors = StepsOf(branch), Call = open });
        return true;
    }

    /// <summary>Goes back to the caller of each called flow that has nothing left to run.</summary>
    private void Return(BranchRun run)
    {
        var context = run.Context;
        while (run.Frames.Count > 1 && run.Frames[^1].Finished(context))
        {
            var frame = run.Frames[^1];
            var call = frame.Call!;
            var answered = call.Answers(context);
            if (!answered && call.SetupStatus is { } status && context.Response.StatusCode == status)
            {
                context.Response.StatusCode = call.StatusBefore;
            }

            run.Frames.RemoveAt(run.Frames.Count - 1);
            GiveBack(context, call);
            var log = run.Steps[call.LogIndex];
            context.RecordStep(log.Type, call.StepName);
            var note = answered
                ? $"“{frame.Flow.Name}” answered {context.Response.StatusCode} in its {call.BranchName} branch"
                : $"Ran the {call.BranchName} branch of “{frame.Flow.Name}”";
            run.Steps[call.LogIndex] = Outcome(log, context, note) with { DurationMs = call.DurationMs };
            if (run.Frames[^1].Call is { } outer)
            {
                // The step's own time was added when it started; now add what it ran.
                outer.DurationMs += call.DurationMs - log.DurationMs;
            }

            call.Activity?.SetTag(DevEchoTelemetry.StepNote, note);
            call.Activity?.Dispose();
            if (answered && !context.Stopped)
            {
                context.Stop(note);
            }

            if (context.Stopped)
            {
                SkipToLast(run);
            }
        }
    }

    private static void GiveBack(ProcessorContext context, OpenCall call)
    {
        context.Flow = call.CallerFlow;
        context.Branch = call.CallerBranch;
        context.Steps = call.CallerSteps;
    }

    /// <summary>The Call flow step's entry once its flow is done. The body is left out: the last step in the flow has it.</summary>
    private static StepLog Outcome(StepLog log, ProcessorContext context, string note) => log with
    {
        StatusCode = context.Response.StatusCode,
        Headers = context.Previous!.Headers,
        ContentType = context.Response.ContentType,
        Note = note,
    };

    /// <summary>A step in a called flow failed, so the steps that called it did too.</summary>
    private static void FailCalls(BranchRun run, string error)
    {
        var duration = 0d;
        for (var i = run.Frames.Count - 1; i > 0; i--)
        {
            var call = run.Frames[i].Call!;
            var log = run.Steps[call.LogIndex];
            call.DurationMs += duration;
            duration = call.DurationMs - log.DurationMs;
            run.Steps[call.LogIndex] = log with { Success = false, DurationMs = call.DurationMs, Error = $"“{run.Frames[i].Flow.Name}” failed: {error}", Note = null };
            call.Activity.Fail(error);
            call.Activity?.Dispose();
        }
    }

    /// <summary>The part of a step's body its log keeps.</summary>
    private static string? Keep(BranchRun run, string? body, int maxLength)
    {
        var kept = Truncate(body, maxLength).Value;
        if (kept is null || maxLength <= 0 || run.Frames.Count == 1)
        {
            return kept;
        }

        var left = run.NestedBodyLeft ?? maxLength * 4L;
        kept = left <= 0 ? null : kept.Length > left ? kept[..(int)left] : kept;
        run.NestedBodyLeft = left - (kept?.Length ?? 0);
        return kept;
    }

    /// <summary>The branch has its answer: skips to the next step that looks at the finished one, if there is any.</summary>
    private void SkipToLast(BranchRun run)
    {
        var frame = run.Frames[^1];
        var next = Enumerable.Range(frame.Position, frame.Processors.Count - frame.Position)
            .FirstOrDefault(i => processors.TryGet(frame.Processors[i].Type, out var p) && p.RunsLast, -1);
        frame.OneMore = next >= 0;
        for (; frame.Position < next; frame.Position++)
        {
            var step = frame.Processors[frame.Position];
            var name = !string.IsNullOrWhiteSpace(step.Name) ? step.Name : processors.TryGet(step.Type, out var p) ? p.Name : step.Type;
            run.Log(frame.Position, new StepLog(step.Type, name, true, 0, null, Note: "Skipped: an earlier step answered", Skipped: true));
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

    public static ResponseData NotMatchedResponse(RequestData request, int pathMatches, string adminPath, FlowPick? pick = null)
    {
        var problem = pick?.Asked is null ? null : pick.Explain(request.Method, request.Path, pathMatches);
        var body = new
        {
            message = problem is not null ? $"DevEcho: {problem}"
                : pathMatches == 0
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
        if (problem is not null)
        {
            response.Headers["X-DevEcho-Error"] = problem;
        }

        return response;
    }

    public static (string? Value, bool Truncated) Truncate(string? value, int maxLength) =>
        value is null || maxLength <= 0 || value.Length <= maxLength
            ? (value, false)
            : (value[..maxLength], true);
}
