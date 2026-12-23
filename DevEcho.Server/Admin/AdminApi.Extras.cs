using System.Diagnostics;
using System.Text.Json.Nodes;
using DevEcho.Server.Calls;
using DevEcho.Server.Data;
using DevEcho.Server.Debugging;
using DevEcho.Server.Echo;
using DevEcho.Server.Flows;
using DevEcho.Server.Processing;
using DevEcho.Server.Processing.Processors;
using DevEcho.Server.Processing.Validation;
using DevEcho.Server.Requests;
using DevEcho.Server.State;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Scriban.Runtime;

namespace DevEcho.Server.Admin;

public static partial class AdminApi
{
    private const long MaxUploadBytes = 50 * 1024 * 1024;

    /// <summary>Uploads, stores, the test email button and the debugger.</summary>
    private static void MapExtras(RouteGroupBuilder api, ReservedPaths paths)
    {
        MapFiles(api.MapGroup("/files"));
        MapFixtures(api.MapGroup("/fixtures"));
        MapStores(api.MapGroup("/stores"));
        MapDebug(api.MapGroup("/debug"), paths);
        MapStats(api);
        MapRecorded(api);

        api.MapPost("/processors/send-email/test", async (EmailTestInput input, SendEmailProcessor email, StateStore store,
            IServiceProvider services, TimeProvider time, CancellationToken ct) =>
        {
            var settings = System.Text.Json.JsonSerializer.Deserialize<SendEmailSettings>(input.Settings ?? new JsonObject(), new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))
                ?? new SendEmailSettings();
            var request = BuildTestRequest(input.Request ?? new TestRequestDto("POST", "/test-email", [], [], "{}"));
            var context = new ProcessorContext
            {
                Request = request,
                Flow = new Flow { Id = Guid.Empty, Name = "Test email" },
                Services = services,
                Mode = RunMode.Test,
                Store = new StoreTransaction(store),
            };

            IReadOnlyList<string> to = [];
            try
            {
                var message = email.BuildMessage(context, settings);
                to = message.To;
                var id = await email.SendAsync(context, settings, message.Mime, ct);
                return new EmailTestResultDto(true, id, to, null);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                return new EmailTestResultDto(false, null, to, ex is ProcessorException ? ex.Message : $"{ex.GetType().Name}: {ex.Message}");
            }
        });
    }

    private static void MapFiles(RouteGroupBuilder files)
    {
        files.MapPost("/", async (HttpRequest request, FileStore store, CancellationToken ct) =>
        {
            if (!request.HasFormContentType)
            {
                return ValidationProblem(new Dictionary<string, string[]> { ["file"] = ["Send the file as multipart/form-data."] });
            }

            var form = await request.ReadFormAsync(ct);
            var file = form.Files.FirstOrDefault();
            if (file is null || file.Length == 0)
            {
                return ValidationProblem(new Dictionary<string, string[]> { ["file"] = ["Choose a file to upload."] });
            }

            if (file.Length > MaxUploadBytes)
            {
                return ValidationProblem(new Dictionary<string, string[]> { ["file"] = ["Files can be at most 50 MB."] });
            }

            using var buffer = new MemoryStream();
            await file.CopyToAsync(buffer, ct);
            var contentType = string.IsNullOrWhiteSpace(file.ContentType) ? "application/octet-stream" : file.ContentType;
            var saved = await store.AddAsync(Path.GetFileName(file.FileName), contentType, buffer.ToArray(), ct);
            return Results.Ok(ToFileDto(saved));
        })
            .DisableAntiforgery()
            // Kestrel's default 30 MB cap would refuse files between 30 and 50 MB before our own check could explain it.
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MaxUploadBytes + 1024 * 1024));

        files.MapGet("/{id:guid}", async (Guid id, FileStore store, CancellationToken ct) =>
            await store.GetAsync(id, ct) is { } file ? Results.Ok(ToFileDto(file)) : Results.NotFound());

        files.MapGet("/{id:guid}/content", async (Guid id, FileStore store, CancellationToken ct) =>
            await store.GetAsync(id, ct) is { } file ? Results.File(file.Data, file.ContentType, file.FileName) : Results.NotFound());
    }

    private static StoredFileDto ToFileDto(StoredFile f) => new(f.Id, f.FileName, f.ContentType, f.Size, f.CreatedAt);

    private static void MapDebug(RouteGroupBuilder debug, ReservedPaths paths)
    {
        // Steps a request through the flow in the editor. Everything else is what a real request that asks for it by id
        // gets: outside calls go out (unless faked), and once it finishes it is recorded in history.
        debug.MapPost("/", async (DebugStartInput input, HttpContext http, DevEchoDbContext db, ProcessorRegistry registry, FlowValidator validator, FlowCalls calls, EchoHandler echo,
            DebugSessions sessions, TimeProvider time, CancellationToken ct) =>
        {
            if (input.Flow is null || input.Request is null)
            {
                return ValidationProblem(new Dictionary<string, string[]> { ["flow"] = ["Send both a flow and a request."] });
            }

            if (Validate(input.Flow, validator, paths, await calls.ForAsync(input.FlowId, ct)) is { } problem)
            {
                return problem;
            }

            var (compiled, request, methodMatched, pathMatched) = PrepareTest(input.Flow, input.Request, input.FlowId, time);
            await SetTestGroupAsync(compiled.Flow, input.Flow, db, ct);
            if (IsAdminPath(request, paths))
            {
                return Results.Ok(new DebugSessionDto(null, methodMatched, pathMatched, request.Route, null, null, [], 0, true,
                    AdminPathAnswer, null, null, input.FakeOutsideCalls, [], new JsonObject(), 0));
            }

            // The session outlives this call, so the simulated request isn't tied to it.
            var (exchange, candidate, run) = await echo.StartDebugAsync(Simulate(request, input.Request, input.FlowId, http, CancellationToken.None), compiled, ct);
            if (run is null || candidate is null)
            {
                await echo.FinishAsync(exchange);
                return Results.Ok(new DebugSessionDto(null, methodMatched, pathMatched, exchange.Request.Route, null, null, [], 0, true,
                    methodMatched && pathMatched ? "No branch's conditions passed, and the Catch-all is switched off." : "The request does not match this flow's method and path.",
                    null, null, input.FakeOutsideCalls, [], new JsonObject(), 0, HistoryId: exchange.Entry?.Id, Exchange: ToExchangeDto(exchange)));
            }

            run.Context.FakeOutsideCalls = input.FakeOutsideCalls;
            var session = sessions.Add(run, exchange, candidate, methodMatched, pathMatched);
            if (run.Finished)
            {
                await FinishDebugAsync(session, echo);
            }

            return Results.Ok(ToDebugDto(session, registry));
        });

        debug.MapPost("/{id}/step", async (string id, DebugSessions sessions, FlowRunner runner, EchoHandler echo, ProcessorRegistry registry,
            IOptionsMonitor<DevEchoOptions> options, CancellationToken ct) =>
        {
            if (sessions.Get(id) is not { } session)
            {
                return Results.NotFound();
            }

            await session.Gate.WaitAsync(ct);
            try
            {
                if (!session.Run.Finished)
                {
                    var watch = Stopwatch.StartNew();
                    await runner.StepAsync(session.Run, options.CurrentValue.MaxCapturedBodyLength, ct);
                    session.Elapsed += watch.Elapsed;
                    if (session.Run.Finished)
                    {
                        await FinishDebugAsync(session, echo);
                    }
                }

                return Results.Ok(ToDebugDto(session, registry));
            }
            finally
            {
                session.Gate.Release();
            }
        });

        debug.MapPut("/{id}/state", async (string id, DebugStateInput input, DebugSessions sessions, ProcessorRegistry registry, CancellationToken ct) =>
        {
            if (sessions.Get(id) is not { } session)
            {
                return Results.NotFound();
            }

            await session.Gate.WaitAsync(ct);
            try
            {
                var context = session.Run.Context;
                if (input.Vars is { } vars)
                {
                    context.Variables.Clear();
                    foreach (var (key, value) in vars)
                    {
                        context.Variables[key] = ScribanRenderer.FromJsonNode(value);
                    }
                }

                if (input.Response is { } response)
                {
                    if (response.StatusCode is { } status)
                    {
                        if (status is < 200 or > 599)
                        {
                            return ValidationProblem(new Dictionary<string, string[]> { ["status_code"] = ["Use a status code between 200 and 599."] });
                        }

                        context.Response.StatusCode = status;
                    }

                    if (response.Headers is { } headers)
                    {
                        context.Response.Headers.Clear();
                        foreach (var (name, value) in headers)
                        {
                            context.Response.Headers[name] = value;
                        }
                    }

                    if (response.ContentType is not null)
                    {
                        context.Response.ContentType = response.ContentType.Length == 0 ? null : response.ContentType;
                    }

                    if (response.Body is not null)
                    {
                        context.Response.SetBody(response.Body);
                    }
                }

                session.Edited = true;
                return Results.Ok(ToDebugDto(session, registry));
            }
            finally
            {
                session.Gate.Release();
            }
        });

        debug.MapPut("/{id}/fake", async (string id, bool fake, DebugSessions sessions, ProcessorRegistry registry, CancellationToken ct) =>
        {
            if (sessions.Get(id) is not { } session)
            {
                return Results.NotFound();
            }

            // Under the session's lock: a step running at the same time changes the steps list we describe.
            await session.Gate.WaitAsync(ct);
            try
            {
                session.Run.Context.FakeOutsideCalls = fake;
                return Results.Ok(ToDebugDto(session, registry));
            }
            finally
            {
                session.Gate.Release();
            }
        });

        debug.MapDelete("/{id}", (string id, DebugSessions sessions) =>
        {
            sessions.Remove(id);
            return Results.NoContent();
        });
    }

    /// <summary>The last step is done: answer, send callbacks and record it, as for a real request.</summary>
    private static async Task FinishDebugAsync(DebugSession session, EchoHandler echo)
    {
        FlowRunner.Complete(session.Run);
        session.Exchange.Answer(session.Candidate, session.Run.ToResult());
        session.Exchange.DebugTime = session.Elapsed;
        await echo.FinishAsync(session.Exchange);
    }

    private static DebugSessionDto ToDebugDto(DebugSession session, ProcessorRegistry registry)
    {
        var run = session.Run;
        var context = run.Context;
        return new DebugSessionDto(
            session.Id,
            session.MethodMatched,
            session.PathMatched,
            context.Request.Route,
            run.Branch?.Branch.Name,
            run.BranchIndex,
            run.AllSteps().Select(s => new DebugProcessorDto(
                s.Processor.Type,
                !string.IsNullOrWhiteSpace(s.Processor.Name) ? s.Processor.Name : registry.TryGet(s.Processor.Type, out var processor) ? processor.Name : s.Processor.Type,
                ParseOrNull(s.Processor.Settings) as JsonObject,
                s.Key,
                s.Depth,
                s.FlowName)).ToList(),
            run.Steps.Count,
            run.Finished,
            run.Error,
            context.StopReason,
            run.StoreOutcome,
            context.FakeOutsideCalls,
            run.Steps,
            DebugSnapshot.Capture(run),
            Math.Round(session.Elapsed.TotalMilliseconds, 2),
            run.Paused,
            session.Exchange.Entry?.Id,
            run.Flow.Name,
            session.Exchange.UsualFlowName,
            ToExchangeDto(session.Exchange));
    }

    /// <summary>The request and the answer the caller received; null until the run is finished.</summary>
    private static DebugExchangeDto? ToExchangeDto(EchoExchange exchange)
    {
        if (exchange.Response is not { } response)
        {
            return null;
        }

        var http = exchange.Http;
        var request = exchange.Request;
        var received = SimulatedRequest.ReceivedBody(http);
        return new DebugExchangeDto(
            request.Method,
            request.Path,
            string.IsNullOrEmpty(request.QueryString) ? null : request.QueryString,
            request.Headers,
            new BodyDto(request.BodyBytes, request.BodyBytes.Length, request.ContentType, false),
            http.Response.StatusCode,
            ReceivedHeaders(http, response),
            new BodyDto(received, received.Length, http.Response.ContentType, false),
            SimulatedRequest.ConnectionClosed(http));
    }

    /// <summary>The response headers a simulated caller received.</summary>
    private static Dictionary<string, string> ReceivedHeaders(HttpContext http, ResponseData response)
    {
        var headers = http.Response.Headers.ToDictionary(h => h.Key, h => h.Value.ToString(), StringComparer.OrdinalIgnoreCase);
        ResponseExtras.AddToHistoryHeaders(headers, response);
        return headers;
    }

    private const string AdminPathAnswer = "This path belongs to the admin UI, so flows never see it.";

    private static bool IsAdminPath(RequestData request, ReservedPaths paths) =>
        new PathString(request.Path).StartsWithSegments(paths.AdminPath);

    /// <summary>
    /// The request built in the UI, as the server would receive it: with the header that asks for the flow being tested.
    /// A flow that was never saved has no id to ask for.
    /// </summary>
    private static HttpContext Simulate(RequestData request, TestRequestDto input, Guid? flowId, HttpContext sentBy, CancellationToken ct)
    {
        var headers = (input.Headers ?? [])
            .Where(h => !string.IsNullOrWhiteSpace(h.Name))
            .Select(h => KeyValuePair.Create(h.Name!.Trim(), h.Value ?? string.Empty))
            .Where(h => !FlowPick.IsHeader(h.Key));
        if (flowId is { } id && id != Guid.Empty)
        {
            headers = headers.Append(KeyValuePair.Create(FlowPick.FlowIdHeader, id.ToString()));
        }

        return SimulatedRequest.Create(request.Method, request.Path, request.QueryString, headers, input.Body, sentBy, ct);
    }

    /// <summary>Builds the flow (unsaved changes included) and the request for Test and Debug.</summary>
    private static (CompiledFlow Flow, RequestData Request, bool MethodMatched, bool PathMatched) PrepareTest(
        FlowInput input, TestRequestDto requestInput, Guid? flowId, TimeProvider time)
    {
        var flow = new Flow { Id = flowId ?? Guid.Empty };
        Apply(flow, input, time.GetUtcNow().UtcDateTime);
        var compiled = FlowCache.Compile(flow);
        var request = BuildTestRequest(requestInput);
        var methodMatched = FlowCache.MethodMatches(flow.Method, request.Method);
        var route = new RouteValueDictionary();
        var pathMatched = compiled.Matcher.TryMatch(request.Path, route);
        request.Route = route.ToDictionary(kv => kv.Key, kv => kv.Value?.ToString(), StringComparer.OrdinalIgnoreCase);
        return (compiled, request, methodMatched, pathMatched);
    }

    /// <summary>
    /// Gives a flow being tested its group, which decides whether real requests reach it. As on save, not mentioning a group
    /// means the saved one. A name we don't have yet is a group that would be made, switched on.
    /// </summary>
    private static async Task SetTestGroupAsync(Flow flow, FlowInput input, DevEchoDbContext db, CancellationToken ct) =>
        flow.Group = GroupName(input.Group) is { } name ? await db.FlowGroups.AsNoTracking().FirstOrDefaultAsync(g => g.Name == name, ct)
            : input.Group is null ? await db.Flows.AsNoTracking().Where(f => f.Id == flow.Id).Select(f => f.Group).FirstOrDefaultAsync(ct)
            : null;

    private static ProcessorFieldDto ToFieldDto(ProcessorField f) => new(
        f.Key, f.Label, f.Kind, f.Default?.DeepClone(), f.Help, f.Options, f.OptionLabels, f.VisibleWhen,
        f.Columns?.Select(ToFieldDto).ToList(), f.Min, f.Max, f.Required, f.Scriban, f.CanBeSecret);

    /// <summary>Encrypts passwords and secrets before a flow is saved.</summary>
    internal static FlowInput ProtectSecrets(FlowInput input, ProcessorRegistry registry, SecretProtector secrets)
    {
        foreach (var step in (input.Branches ?? []).SelectMany(b => b.Processors ?? []))
        {
            if (step.Settings is null || !registry.TryGet((step.Type ?? string.Empty).Trim(), out var processor))
            {
                continue;
            }

            // Read first: it can depend on a setting that is about to be encrypted.
            var destination = processor.SecretDestination(step.Settings) ?? string.Empty;
            foreach (var (owner, key, _, sent) in SecretFields.Find(processor, step.Settings).ToList())
            {
                if (SecretText(owner[key]) is { } secret)
                {
                    owner[key] = sent ? secrets.ProtectFor(secret, destination) : secrets.Protect(secret);
                }
            }
        }

        return input;
    }

    /// <summary>A password as text; one sent as a number counts too.</summary>
    private static string? SecretText(JsonNode? value) => value?.GetValueKind() switch
    {
        System.Text.Json.JsonValueKind.String => value.GetValue<string>(),
        System.Text.Json.JsonValueKind.Number => value.ToJsonString(),
        _ => null,
    };
}
