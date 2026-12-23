using System.Text.Json;
using System.Text.Json.Nodes;
using System.Diagnostics;
using DevEcho.Server.Calls;
using DevEcho.Server.Data;
using DevEcho.Server.Echo;
using DevEcho.Server.Requests;
using DevEcho.Server.State;
using Microsoft.AspNetCore.WebUtilities;
using DevEcho.Server.Flows;
using DevEcho.Server.Processing;
using DevEcho.Server.Processing.Processors;
using DevEcho.Server.Processing.Validation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace DevEcho.Server.Admin;

/// <summary>JSON API used by the management web UI, mapped under {AdminPath}/api.</summary>
public static partial class AdminApi
{
    public const string CorsPolicy = "DevEchoAdmin";

    /// <summary>Methods offered in the UI. QUERY is the safe, body-carrying method from the IETF HTTP QUERY draft.</summary>
    public static readonly string[] KnownMethods = ["ANY", "GET", "POST", "PUT", "PATCH", "DELETE", "QUERY", "HEAD", "OPTIONS"];

    public static IEndpointRouteBuilder MapAdminApi(this IEndpointRouteBuilder app, DevEchoOptions settings)
    {
        var adminPath = settings.NormalizedAdminPath;
        var paths = new ReservedPaths(adminPath, settings.RedirectRootToAdmin);
        var api = app.MapGroup(adminPath + "/api");

        api.MapGet("/info", (IOptionsMonitor<DevEchoOptions> options) =>
        {
            var o = options.CurrentValue;
            return new ServerInfoDto(
                o.NormalizedAdminPath, o.RedirectRootToAdmin, o.HistoryRetention, o.HistoryCleanupInterval, o.MaxCapturedBodyLength,
                KnownMethods, ConditionSources.All, ConditionOperators.All, ResponseSetupProcessor.TypeName);
        });

        api.MapGet("/processors", (ProcessorRegistry registry) =>
            registry.All
                .OrderBy(p => p.Name)
                .Select(p => new ProcessorTypeDto(p.Type, p.Name, p.Description, p.Category, p.IsBodyWriter, p.Fields.Select(ToFieldDto).ToList(), p.DefaultSettings, p.RunsLast)));

        api.MapPost("/templates/validate", (TemplateValidationInput input) =>
        {
            var errors = ScribanRenderer.Validate(input.Template ?? string.Empty);
            return new TemplateValidationDto(errors.Count == 0, errors);
        });

        MapTemplateHelper(api);
        MapFlows(api.MapGroup("/flows"), paths);
        MapGroups(api.MapGroup("/flow-groups"), api.MapGroup("/flows"), paths);
        MapVersions(api.MapGroup("/flows/{id:guid}/versions"), paths);
        MapTransfer(api.MapGroup("/flows"), paths);
        MapTemplates(api.MapGroup("/flow-templates"), paths);
        MapOpenApi(api.MapGroup("/openapi"), paths);
        MapExtras(api, paths);
        MapHistory(api.MapGroup("/history"));
        return app;
    }

    private static void MapFlows(RouteGroupBuilder flows, ReservedPaths paths)
    {
        var adminPath = paths.AdminPath;
        flows.MapGet("/", async (DevEchoDbContext db, CancellationToken ct) =>
        {
            var all = await db.Flows.AsNoTracking()
                .Include(f => f.Group)
                .Include(f => f.Branches.OrderBy(b => b.Order))
                .ThenInclude(b => b.Processors.OrderBy(p => p.Order))
                .AsSplitQuery()
                .ToListAsync(ct);
            return all.OrderByDescending(f => f.Priority).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase).Select(ToDto);
        });

        flows.MapGet("/{id:guid}", async (Guid id, DevEchoDbContext db, CancellationToken ct) =>
        {
            var flow = await LoadAsync(db, id, ct);
            return flow is null ? Results.NotFound() : Results.Ok(ToDto(flow));
        });

        flows.MapPost("/", async (FlowInput input, DevEchoDbContext db, ProcessorRegistry registry, FlowValidator validator, FlowCalls calls, FlowCache cache, TimeProvider time, SecretProtector secrets, CancellationToken ct) =>
        {
            if (Validate(input, validator, paths, await calls.ForAsync(null, ct)) is { } problem)
            {
                return problem;
            }

            input = ProtectSecrets(input, registry, secrets);

            var now = time.GetUtcNow().UtcDateTime;
            var flow = new Flow { Id = Guid.CreateVersion7(), CreatedAt = now };
            Apply(flow, input, now);
            await AddFlowAsync(flow, input, db, now, ct);
            cache.Invalidate();
            return Results.Created($"{adminPath}/api/flows/{flow.Id}", ToDto(flow));
        });

        flows.MapPut("/{id:guid}", async (Guid id, FlowInput input, DevEchoDbContext db, ProcessorRegistry registry, FlowValidator validator, FlowCalls calls, FlowCache cache, TimeProvider time, SecretProtector secrets, FlowVersions versions, CancellationToken ct) =>
        {
            if (Validate(input, validator, paths, await calls.ForAsync(id, ct)) is { } problem)
            {
                return problem;
            }

            input = ProtectSecrets(input, registry, secrets);

            var flow = await ReplaceFlowAsync(id, input, FlowVersion.ByEdit, db, versions, time.GetUtcNow().UtcDateTime, ct);
            cache.Invalidate();
            return flow is null ? Results.NotFound() : Results.Ok(ToDto(flow));
        });

        // Checks a flow without saving it: the editor calls this when a field loses focus and before saving.
        // Always 200; "valid" says whether save would accept it, and "errors" holds the same messages save would return.
        // Renders an example request's templates (fake data and so on) into a request the Test dialog or cURL can send.
        flows.MapPost("/example", (TestRequestDto input, ScribanRenderer renderer, StateStore store, IServiceProvider services) =>
        {
            var errors = new ValidationErrors();
            ExampleRequests.Check(input, errors);
            if (!errors.IsEmpty)
            {
                return ValidationProblem(errors);
            }

            var context = StandaloneContext(input.Method ?? "GET", store, services);
            try
            {
                return Results.Ok(ExampleRequests.Render(input, renderer, context));
            }
            catch (Exception ex) when (ex is ProcessorException or Scriban.Syntax.ScriptRuntimeException)
            {
                return ValidationProblem(new Dictionary<string, string[]> { ["exampleRequest"] = [ex.Message] });
            }
        });

        // flowId is the saved flow being edited, so we can tell when a flow it calls leads back to it.
        flows.MapPost("/validate", async (FlowInput input, Guid? flowId, FlowValidator validator, FlowCalls calls, CancellationToken ct) =>
        {
            var errors = CheckFlow(input, validator, paths, await calls.ForAsync(flowId, ct));
            return Results.Ok(new FlowValidationDto(errors.IsEmpty, errors.Summary(), errors.ToDictionary()));
        });

        // Sends a request built in the UI through the same path as a real one, with the flow in the editor (saved or not)
        // in place of its saved version. It is recorded in history like any other request.
        flows.MapPost("/test", async (FlowTestInput input, HttpContext http, DevEchoDbContext db, FlowValidator validator, FlowCalls calls, EchoHandler echo,
            TimeProvider time, CancellationToken ct) =>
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
            var simulated = Simulate(request, input.Request, http, ct);
            if (await echo.RunAsync(simulated, compiled, RunMode.Test) is not { Response: { } response, Entry: { } entry } exchange)
            {
                return Results.Ok(new FlowTestResultDto(methodMatched, pathMatched, request.Route, null, null,
                    simulated.Response.StatusCode, new Dictionary<string, string>(), null, 0, AdminPathAnswer, []));
            }

            var received = SimulatedRequest.ReceivedBody(simulated);
            var headers = simulated.Response.Headers.ToDictionary(h => h.Key, h => h.Value.ToString(), StringComparer.OrdinalIgnoreCase);
            ResponseExtras.AddToHistoryHeaders(headers, response);
            var result = exchange.Result;
            return Results.Ok(new FlowTestResultDto(
                methodMatched, pathMatched, exchange.Request.Route, result?.Branch?.Name, result?.BranchIndex,
                simulated.Response.StatusCode, headers,
                received.Length == 0 ? null : response.Body is null ? response.TextBody : System.Text.Encoding.UTF8.GetString(received),
                entry.DurationMs, entry.Error, result?.Steps ?? [], result?.StoreOutcome,
                entry.Id, exchange.Flow?.Name, exchange.Flow is not null && exchange.Flow != compiled.Flow,
                SimulatedRequest.ConnectionClosed(simulated),
                response.Body is null && received.Length > 0 ? received : null));
        });

        flows.MapPost("/{id:guid}/duplicate", async (Guid id, DevEchoDbContext db, FlowCache cache, TimeProvider time, CancellationToken ct) =>
        {
            // One transaction, so its group can't be deleted between reading the flow and saving the copy.
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var source = await LoadAsync(db, id, ct);
            if (source is null)
            {
                return Results.NotFound();
            }

            var now = time.GetUtcNow().UtcDateTime;
            var copy = new Flow
            {
                Id = Guid.CreateVersion7(),
                Name = Truncate(source.Name + " (copy)", 200),
                Description = source.Description,
                Method = source.Method,
                PathTemplate = source.PathTemplate,
                Priority = source.Priority,
                ExampleRequest = source.ExampleRequest,
                Enabled = false,
                GroupId = source.GroupId,
                CreatedAt = now,
                UpdatedAt = now,
                Branches = source.Branches.Select(b => new FlowBranch
                {
                    Id = Guid.CreateVersion7(),
                    Order = b.Order,
                    Name = b.Name,
                    Enabled = b.Enabled,
                    IsCatchAll = b.IsCatchAll,
                    IsDraft = b.IsDraft,
                    Conditions = b.Conditions,
                    Processors = b.Processors.Select(p => new FlowProcessor
                    {
                        Id = Guid.CreateVersion7(), Order = p.Order, Type = p.Type, Name = p.Name, Enabled = p.Enabled, Settings = p.Settings,
                    }).ToList(),
                }).ToList(),
            };
            db.Flows.Add(copy);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            cache.Invalidate();
            copy.Group = source.Group;
            return Results.Created($"{adminPath}/api/flows/{copy.Id}", ToDto(copy));
        });

        flows.MapDelete("/{id:guid}", async (Guid id, DevEchoDbContext db, FlowCache cache, StateStore store, CancellationToken ct) =>
        {
            // Branches, processors and earlier versions go with it (database cascade). History keeps its rows: they carry the flow's name.
            var (deleted, problem) = await DeleteFlowsAsync([id], db, ct);
            if (problem is not null)
            {
                return problem;
            }

            cache.Invalidate();
            // Stores scoped to this flow would otherwise stay in memory and in StoreEntries with nothing able to reach them.
            store.Clear(id.ToString(), null);
            return deleted == 0 ? Results.NotFound() : Results.NoContent();
        });
    }

    /// <summary>Deletes flows, unless one that stays calls one of them. Then nothing is deleted, and the answer says which.</summary>
    private static async Task<(int Deleted, IResult? Problem)> DeleteFlowsAsync(IReadOnlyList<Guid> ids, DevEchoDbContext db, CancellationToken ct)
    {
        // One transaction, so no flow can start calling them in between.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var calls = await db.FlowProcessors.AsNoTracking()
            .Where(p => p.Type.ToLower() == CallFlowProcessor.TypeName)
            .Join(db.FlowBranches.Where(b => !ids.Contains(b.FlowId)), p => p.BranchId, b => b.Id, (p, b) => new { b.FlowId, Step = p })
            .ToListAsync(ct);
        var wanted = ids.ToHashSet();
        var links = calls.Select(c => (c.FlowId, Target: FlowCalls.TargetOf(c.Step))).Where(c => c.Target is { } target && wanted.Contains(target)).ToList();
        if (links.Count > 0)
        {
            var involved = links.SelectMany(l => new[] { l.FlowId, l.Target!.Value }).Distinct().ToList();
            var names = await db.Flows.Where(f => involved.Contains(f.Id)).ToDictionaryAsync(f => f.Id, f => f.Name, ct);
            var called = links[0].Target!.Value;
            var callers = links.Where(l => l.Target == called).Select(l => l.FlowId).Distinct().ToList();
            if (names.TryGetValue(called, out var name))
            {
                var by = string.Join(", ", callers.Take(3).Select(c => $"“{names[c]}”")) + (callers.Count > 3 ? $" and {callers.Count - 3} more" : string.Empty);
                return (0, Results.Conflict(new
                {
                    errorMessage = $"We didn't delete anything: “{name}” is called by {by}. Take out the Call flow step there first, or delete those flows with it.",
                    flowId = called,
                    calledBy = callers,
                }));
            }
        }

        var deleted = await db.Flows.Where(f => ids.Contains(f.Id)).ExecuteDeleteAsync(ct);
        await transaction.CommitAsync(ct);
        return (deleted, null);
    }

    private static void MapHistory(RouteGroupBuilder history)
    {
        MapHistoryFlow(history);

        history.MapGet("/", async (
            DevEchoDbContext db,
            Guid? flowId,
            bool? unmatched,
            string? search,
            int? status,
            bool? errorsOnly,
            string? tag,
            Guid? beforeId,
            Guid? upToId,
            int? page,
            int? take,
            CancellationToken ct) =>
        {
            var pageSize = Math.Clamp(take ?? 50, 1, 500);
            var query = db.History.AsNoTracking();
            if (flowId is { } fid)
            {
                query = query.Where(h => h.FlowId == fid);
            }

            if (unmatched == true)
            {
                query = query.Where(h => h.FlowId == null);
            }

            if (!string.IsNullOrWhiteSpace(search))
            {
                var term = search.Trim();
                query = query.Where(h => EF.Functions.Like(h.Path, "%" + term + "%") || EF.Functions.Like(h.FlowName ?? "", "%" + term + "%") || EF.Functions.Like(h.BranchName ?? "", "%" + term + "%"));
            }

            if (status is { } s)
            {
                query = s is >= 1 and <= 5
                    ? query.Where(h => h.StatusCode >= s * 100 && h.StatusCode < (s + 1) * 100)
                    : query.Where(h => h.StatusCode == s);
            }

            if (errorsOnly == true)
            {
                query = query.Where(h => h.Error != null);
            }

            if (!string.IsNullOrWhiteSpace(tag))
            {
                var wanted = tag.Trim();
                query = query.Where(h => h.Tags.Any(t => t.Tag == wanted));
            }

            if (beforeId is { } before)
            {
                query = query.Where(h => h.Id < before);
            }

            // Numbered pages shift down with every new request, so whoever pages through them can pin the newest one.
            if (upToId is { } upTo)
            {
                query = query.Where(h => h.Id <= upTo);
            }

            // Counting reads every match, so only callers that want numbered pages pay for it.
            int? total = null;
            int? shownPage = null;
            var skip = 0;
            if (page is { } wantedPage)
            {
                var count = await query.CountAsync(ct);
                var lastPage = Math.Max(1, (count + pageSize - 1) / pageSize);
                total = count;
                shownPage = Math.Clamp(wantedPage, 1, lastPage);
                skip = (shownPage.Value - 1) * pageSize;
            }

            var items = await query
                .OrderByDescending(h => h.Id)
                .Skip(skip)
                .Take(pageSize + 1)
                .Select(h => new HistorySummaryDto(h.Id, h.Timestamp, h.FlowId, h.FlowName, h.BranchName, h.Method, h.Path, h.QueryString, h.StatusCode, h.DurationMs, h.Error != null, h.Kind, h.ParentRequestId, h.Tags.OrderBy(t => t.Id).Select(t => t.Tag).ToList()))
                .ToListAsync(ct);

            var hasMore = items.Count > pageSize;
            if (hasMore)
            {
                items.RemoveAt(items.Count - 1);
            }

            return new HistoryPageDto(items, hasMore ? items[^1].Id : null, total, shownPage);
        });

        history.MapGet("/{id:guid}", async (Guid id, Guid? flowId, bool? unmatched, DevEchoDbContext db, CancellationToken ct) =>
        {
            var h = await db.History.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (h is null)
            {
                return Results.NotFound();
            }

            Guid? parentId = h.ParentRequestId is null
                ? null
                : await db.History.Where(x => x.RequestId == h.ParentRequestId && x.Kind == HistoryKinds.Request).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(ct);
            var callbacks = h.RequestId is null || h.Kind != HistoryKinds.Request
                ? []
                : await db.History.AsNoTracking()
                    .Where(x => x.ParentRequestId == h.RequestId)
                    .OrderBy(x => x.Id)
                    .Select(x => new HistorySummaryDto(x.Id, x.Timestamp, x.FlowId, x.FlowName, x.BranchName, x.Method, x.Path, x.QueryString, x.StatusCode, x.DurationMs, x.Error != null, x.Kind, x.ParentRequestId, x.Tags.OrderBy(t => t.Id).Select(t => t.Tag).ToList()))
                    .ToListAsync(ct);

            // Newer/Older stay within the same flow filter the list was showing.
            var scope = db.History.AsNoTracking();
            if (flowId is { } fid)
            {
                scope = scope.Where(x => x.FlowId == fid);
            }
            else if (unmatched == true)
            {
                scope = scope.Where(x => x.FlowId == null);
            }

            var newerId = await scope.Where(x => x.Id > id).OrderBy(x => x.Id).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(ct);
            var olderId = await scope.Where(x => x.Id < id).OrderByDescending(x => x.Id).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(ct);

            return Results.Ok(new HistoryDetailDto(
                h.Id, h.Timestamp, h.FlowId, h.FlowName, h.BranchName, h.Method, h.Path, h.QueryString, h.RemoteIp,
                ParseOrNull(h.RequestHeaders), new BodyDto(h.RequestBodyData, h.RequestBodySize, h.RequestContentType, h.RequestBodyTruncated),
                h.StatusCode, ParseOrNull(h.ResponseHeaders), new BodyDto(h.ResponseBodyData, h.ResponseBodySize, h.ResponseContentType, h.ResponseBodyTruncated),
                h.DurationMs, h.Error, ParseOrNull(h.Steps), newerId, olderId, h.Kind, h.RequestId, parentId, callbacks,
                await db.HistoryTags.Where(t => t.HistoryId == h.Id).OrderBy(t => t.Id).Select(t => t.Tag).ToListAsync(ct)));
        });

        // Raw stored body, for Download and for previews (images, HTML) in the UI.
        history.MapGet("/{id:guid}/body/{part}", async (Guid id, string part, DevEchoDbContext db, CancellationToken ct) =>
        {
            var isRequest = part.Equals("request", StringComparison.OrdinalIgnoreCase);
            if (!isRequest && !part.Equals("response", StringComparison.OrdinalIgnoreCase))
            {
                return Results.NotFound();
            }

            var body = await db.History.AsNoTracking()
                .Where(x => x.Id == id)
                .Select(x => isRequest
                    ? new { Data = x.RequestBodyData, ContentType = x.RequestContentType }
                    : new { Data = x.ResponseBodyData, ContentType = x.ResponseContentType })
                .FirstOrDefaultAsync(ct);
            if (body is null)
            {
                return Results.NotFound();
            }

            var contentType = string.IsNullOrWhiteSpace(body.ContentType) ? "application/octet-stream" : body.ContentType;
            return Results.File(body.Data ?? [], contentType, $"devecho-{id}-{part.ToLowerInvariant()}{GuessExtension(contentType)}");
        });

        history.MapDelete("/", async (Guid? flowId, DevEchoDbContext db, CancellationToken ct) =>
        {
            var query = db.History.AsQueryable();
            if (flowId is { } fid)
            {
                query = query.Where(h => h.FlowId == fid);
            }

            // In batches, so clearing a big history never holds SQLite's write lock long enough to time out live requests.
            var total = 0;
            int deleted;
            do
            {
                deleted = await query.OrderBy(h => h.Id).Take(1000).ExecuteDeleteAsync(ct);
                total += deleted;
            }
            while (deleted == 1000);

            return Results.Ok(new { deleted = total });
        });
    }

    private static string GuessExtension(string contentType)
    {
        var mediaType = contentType.Split(';')[0].Trim().ToLowerInvariant();
        return mediaType switch
        {
            "application/json" => ".json",
            "application/xml" or "text/xml" => ".xml",
            "text/html" => ".html",
            "text/plain" => ".txt",
            "text/csv" => ".csv",
            "application/x-www-form-urlencoded" => ".txt",
            "application/pdf" => ".pdf",
            _ when mediaType.StartsWith("image/") => "." + mediaType["image/".Length..].Split('+')[0],
            _ when mediaType.EndsWith("+json") => ".json",
            _ when mediaType.EndsWith("+xml") => ".xml",
            _ => ".bin",
        };
    }

    private static RequestData BuildTestRequest(TestRequestDto input)
    {
        var path = "/" + (input.Path ?? string.Empty).Trim().TrimStart('/');
        var queryString = string.Empty;
        var questionMark = path.IndexOf('?');
        if (questionMark >= 0)
        {
            queryString = path[questionMark..];
            path = path[..questionMark];
        }

        var query = QueryHelpers.ParseQuery(queryString)
            .ToDictionary(kv => kv.Key, kv => kv.Value.Select(v => v ?? string.Empty).ToList(), StringComparer.OrdinalIgnoreCase);
        foreach (var pair in input.Query ?? [])
        {
            if (string.IsNullOrWhiteSpace(pair.Name))
            {
                continue;
            }

            if (!query.TryGetValue(pair.Name.Trim(), out var values))
            {
                query[pair.Name.Trim()] = values = [];
            }

            values.Add(pair.Value ?? string.Empty);
        }

        var queryParts = query.SelectMany(kv => kv.Value.Select(v => $"{Uri.EscapeDataString(kv.Key)}={Uri.EscapeDataString(v)}")).ToList();

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var header in input.Headers ?? [])
        {
            if (string.IsNullOrWhiteSpace(header.Name))
            {
                continue;
            }

            var name = header.Name.Trim().ToLowerInvariant();
            headers[name] = headers.TryGetValue(name, out var existing) ? $"{existing}, {header.Value}" : header.Value ?? string.Empty;
        }

        var body = input.Body ?? string.Empty;
        headers.TryGetValue("content-type", out var contentType);
        IReadOnlyDictionary<string, string[]>? form = null;
        if (contentType?.StartsWith("application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase) == true)
        {
            form = QueryHelpers.ParseQuery(body).ToDictionary(kv => kv.Key, kv => kv.Value.Select(v => v ?? string.Empty).ToArray(), StringComparer.OrdinalIgnoreCase);
        }

        return new RequestData
        {
            Method = string.IsNullOrWhiteSpace(input.Method) ? "GET" : input.Method.Trim().ToUpperInvariant(),
            Path = path,
            QueryString = queryParts.Count == 0 ? string.Empty : "?" + string.Join("&", queryParts),
            Query = query.ToDictionary(kv => kv.Key, kv => kv.Value.ToArray(), StringComparer.OrdinalIgnoreCase),
            Headers = headers,
            ContentType = contentType,
            Body = body,
            BodyBytes = System.Text.Encoding.UTF8.GetBytes(body),
            Form = form,
            RemoteIp = "test",
            Host = headers.TryGetValue("host", out var host) && host.Length > 0 ? host : "localhost",
        };
    }

    private static Task<Flow?> LoadAsync(DevEchoDbContext db, Guid id, CancellationToken ct) =>
        db.Flows.AsNoTracking()
            .Include(f => f.Group)
            .Include(f => f.Branches.OrderBy(b => b.Order))
            .ThenInclude(b => b.Processors.OrderBy(p => p.Order))
            .AsSplitQuery()
            .FirstOrDefaultAsync(f => f.Id == id, ct);

    private static void Apply(Flow flow, FlowInput input, DateTime now)
    {
        flow.Name = input.Name!.Trim();
        flow.Description = string.IsNullOrWhiteSpace(input.Description) ? null : input.Description.Trim();
        flow.Method = NormalizeMethod(input.Method);
        flow.PathTemplate = "/" + input.PathTemplate!.Trim().TrimStart('/');
        flow.Priority = input.Priority;
        flow.Enabled = input.Enabled;
        flow.ExampleRequest = ExampleRequests.Serialize(input.ExampleRequest);
        flow.UpdatedAt = now;
        flow.Branches = NormalizeBranches(input.Branches)
            .Select((branch, branchIndex) =>
            {
                var branchId = Guid.CreateVersion7();
                return new FlowBranch
                {
                    Id = branchId,
                    FlowId = flow.Id,
                    Order = branchIndex,
                    Name = branch.IsCatchAll ? FlowBranch.CatchAllName : branch.Name!.Trim(),
                    Enabled = branch.Enabled,
                    IsCatchAll = branch.IsCatchAll,
                    IsDraft = !branch.IsCatchAll && branch.IsDraft,
                    Conditions = branch.IsCatchAll ? "[]" : ConditionEvaluator.Serialize(branch.Conditions ?? []),
                    Processors = (branch.Processors ?? [])
                        .Select((p, index) => new FlowProcessor
                        {
                            Id = Guid.CreateVersion7(),
                            BranchId = branchId,
                            Order = index,
                            Type = p.Type.Trim(),
                            Name = string.IsNullOrWhiteSpace(p.Name) ? null : p.Name.Trim(),
                            // Response Setup always runs first and cannot be switched off.
                            Enabled = index == 0 || p.Enabled,
                            Settings = (p.Settings ?? new JsonObject()).ToJsonString(),
                        })
                        .ToList(),
                };
            })
            .ToList();
    }

    /// <summary>
    /// Puts the Catch-all branch last, adding a default one (200, empty body) when the input has none.
    /// </summary>
    private static List<BranchDto> NormalizeBranches(IReadOnlyList<BranchDto>? input)
    {
        var branches = (input ?? []).Where(b => !b.IsCatchAll).ToList();
        var catchAll = (input ?? []).FirstOrDefault(b => b.IsCatchAll)
            ?? new BranchDto(FlowBranch.CatchAllName, true, true, [],
                [new ProcessorStepDto(ResponseSetupProcessor.TypeName, true, new JsonObject { ["statusCode"] = "200" })]);
        branches.Add(catchAll);
        return branches;
    }

    private static IResult? Validate(FlowInput input, FlowValidator validator, ReservedPaths paths, FlowCallCheck calls) =>
        FlowErrors(input, validator, paths, calls) is { } errors ? ValidationProblem(errors) : null;

    /// <summary>400 with the errors by field, and errorMessage summing them up, e.g. "3 fields need fixing."</summary>
    private static IResult ValidationProblem(ValidationErrors errors) =>
        Results.ValidationProblem(errors.ToDictionary(), extensions: new Dictionary<string, object?> { ["errorMessage"] = errors.Summary() });

    /// <summary>400 for a request-level problem; errorMessage is the message itself when there is one.</summary>
    private static IResult ValidationProblem(Dictionary<string, string[]> errors) =>
        Results.ValidationProblem(errors, extensions: new Dictionary<string, object?>
        {
            ["errorMessage"] = errors.Count == 1 && errors.First().Value is [var only] ? only : ValidationErrors.Summarize(errors.Count),
        });

    /// <summary>Everything wrong with a flow, keyed by field path; null when it can be saved.</summary>
    private static ValidationErrors? FlowErrors(FlowInput input, FlowValidator validator, ReservedPaths paths, FlowCallCheck? calls)
    {
        var errors = CheckFlow(input, validator, paths, calls);
        return errors.IsEmpty ? null : errors;
    }

    /// <summary>Checks a whole flow: name, method, path, branches and every processor step. The same checks save uses.</summary>
    /// <param name="calls">Checks its Call flow steps, and turns the names of flows in them into ids. Null leaves that to the caller (import).</param>
    private static ValidationErrors CheckFlow(FlowInput input, FlowValidator validator, ReservedPaths paths, FlowCallCheck? calls)
    {
        var adminPath = paths.AdminPath;
        var errors = new ValidationErrors();
        calls?.Link(input, errors);

        if (string.IsNullOrWhiteSpace(input.Name))
        {
            errors.Add("name", "Name is required.");
        }
        else if (input.Name.Trim().Length > 200)
        {
            errors.Add("name", "Name must be 200 characters or fewer.");
        }

        if (GroupNameProblem(input.Group) is { } groupProblem)
        {
            errors.Add("group", groupProblem);
        }

        ExampleRequests.Check(input.ExampleRequest, errors);

        var method = NormalizeMethod(input.Method);
        if (!KnownMethods.Contains(method) && !IsToken(method))
        {
            errors.Add("method", $"'{input.Method}' is not a valid HTTP method.");
        }

        if (string.IsNullOrWhiteSpace(input.PathTemplate))
        {
            errors.Add("pathTemplate", "Path is required.");
        }
        else
        {
            var path = "/" + input.PathTemplate.Trim().TrimStart('/');
            if (path.Equals(adminPath, StringComparison.OrdinalIgnoreCase) || path.StartsWith(adminPath + "/", StringComparison.OrdinalIgnoreCase))
            {
                errors.Add("pathTemplate", $"Paths starting with {adminPath} are reserved for the admin UI and API.");
            }
            else if (paths.RootReserved && path == "/")
            {
                errors.Add("pathTemplate", $"\"/\" is reserved because it redirects to {adminPath}. Turn off DevEcho:RedirectRootToAdmin to mock it.");
            }
            else
            {
                try
                {
                    FlowCache.ParseTemplate(path);
                }
                catch (ArgumentException ex)
                {
                    errors.Add("pathTemplate", $"Invalid path template: {ex.Message}");
                }
            }
        }

        var branches = input.Branches ?? [];
        if (branches.Count(b => b?.IsCatchAll == true) > 1)
        {
            errors.Add("branches", "A flow has exactly one Catch-all branch.");
        }

        for (var b = 0; b < branches.Count; b++)
        {
            var branch = branches[b];
            var prefix = $"branches[{b}]";
            if (branch is null)
            {
                errors.Add(prefix, "This branch is empty. Remove it and add it again.");
                continue;
            }

            if (branch.IsCatchAll && branch.Conditions is { Count: > 0 })
            {
                errors.Add($"{prefix}.conditions", "The Catch-all branch cannot have conditions.");
            }

            if (!branch.IsCatchAll && string.IsNullOrWhiteSpace(branch.Name))
            {
                errors.Add($"{prefix}.name", "Branch name is required.");
            }

            var conditions = branch.Conditions ?? [];
            for (var c = 0; c < conditions.Count; c++)
            {
                if (ConditionEvaluator.Validate(conditions[c]) is { } conditionError)
                {
                    errors.Add($"{prefix}.conditions[{c}]", conditionError);
                }
            }

            validator.ValidateBranch(branch.Processors, prefix, errors);
        }

        calls?.Check(input, errors);

        return errors;
    }

    private static string NormalizeMethod(string? method)
    {
        var m = (method ?? string.Empty).Trim().ToUpperInvariant();
        return m is "" or "*" ? Flow.AnyMethod : m;
    }

    private static bool IsToken(string value) => value.Length is > 0 and <= 16 && value.All(char.IsAsciiLetter);

    private static FlowDto ToDto(Flow f) => new(
        f.Id, f.Name, f.Description, f.Method, f.PathTemplate, f.Priority, f.Enabled, f.CreatedAt, f.UpdatedAt,
        f.Branches.OrderBy(b => b.Order).Select(b => new BranchDto(
            b.Name,
            b.Enabled,
            b.IsCatchAll,
            ConditionEvaluator.Parse(b.Conditions),
            b.Processors.OrderBy(p => p.Order).Select(p => new ProcessorStepDto(p.Type, p.Enabled, ParseOrNull(p.Settings) as JsonObject, p.Name)).ToList(),
            b.IsDraft))
        .ToList(),
        ExampleRequests.Deserialize(f.ExampleRequest),
        f.Group?.Name,
        f.Group?.Enabled);

    private static JsonNode? ParseOrNull(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonNode.Parse(json);
        }
        catch (JsonException)
        {
            return JsonValue.Create(json);
        }
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];

    /// <summary>Paths flows may not use: everything under the admin path, and "/" while it redirects to the admin UI.</summary>
    private sealed record ReservedPaths(string AdminPath, bool RootReserved);
}
