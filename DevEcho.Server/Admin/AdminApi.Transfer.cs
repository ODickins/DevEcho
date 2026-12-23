using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DevEcho.Server.Calls;
using DevEcho.Server.Data;
using DevEcho.Server.Flows;
using DevEcho.Server.Processing;
using DevEcho.Server.Processing.Processors;
using DevEcho.Server.Processing.Validation;
using DevEcho.Server.State;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace DevEcho.Server.Admin;

/// <summary>
/// Moving flows in and out: export (a JSON array of flows), import (the same array), bulk delete,
/// and seeding from a file at startup. Export and the seed file use exactly the same format.
/// </summary>
public static partial class AdminApi
{
    /// <summary>Files up to this size travel inside an export (base64); bigger ones keep only their id.</summary>
    public const long MaxBundledFileBytes = 5 * 1024 * 1024;

    private static readonly JsonSerializerOptions TransferJson = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    private static void MapTransfer(RouteGroupBuilder flows, ReservedPaths paths)
    {
        // No ids exports every flow, or every flow in a group when groupId is sent. The flows they call come along, so the file
        // works on its own. POST, so hundreds of ids never hit a URL length limit.
        flows.MapPost("/export", async (FlowExportInput? input, DevEchoDbContext db, ProcessorRegistry registry, CancellationToken ct) =>
        {
            var ids = input?.Ids ?? [];
            FlowGroup? group = null;
            if (input?.GroupId is { } groupId)
            {
                group = await db.FlowGroups.AsNoTracking().FirstOrDefaultAsync(g => g.Id == groupId, ct);
                if (group is null)
                {
                    return Results.NotFound(new { errorMessage = "We can't find that group. It may have been deleted." });
                }
            }

            var query = db.Flows.AsNoTracking()
                .Include(f => f.Group)
                .Include(f => f.Branches.OrderBy(b => b.Order))
                .ThenInclude(b => b.Processors.OrderBy(p => p.Order))
                .AsSplitQuery();
            var wanted = ids.Count == 0 ? query : query.Where(f => ids.Contains(f.Id));
            if (group is not null)
            {
                wanted = wanted.Where(f => f.GroupId == group.Id);
            }

            var selected = await wanted.ToListAsync(ct);
            var all = selected.ToDictionary(f => f.Id);
            for (var added = selected; added.Count > 0;)
            {
                var called = added.SelectMany(f => f.Branches).SelectMany(b => b.Processors).Select(FlowCalls.TargetOf).OfType<Guid>()
                    .Where(id => !all.ContainsKey(id)).Distinct().ToList();
                added = called.Count == 0 ? [] : await query.Where(f => called.Contains(f.Id)).ToListAsync(ct);
                added.ForEach(f => all.Add(f.Id, f));
            }

            var export = await ExportAsync([.. all.Values], db, registry, ct);
            var json = JsonSerializer.Serialize(export, TransferJson);
            return Results.File(Encoding.UTF8.GetBytes(json), "application/json",
                group is not null ? $"{FileSafe(group.Name)}.devecho.json" : selected.Count == 1 ? $"{FileSafe(selected[0].Name)}.devecho.json" : "devecho-flows.json");
        });

        // onConflict: what to do when a flow with the same method and path exists. skip | replace | keep (add a second one).
        // group: put every flow in this group instead of the one the file says; empty for none. Only flows already in it count as existing then.
        flows.MapPost("/import", async (List<FlowInput>? input, string? onConflict, string? group, DevEchoDbContext db, ProcessorRegistry registry, FlowValidator validator,
            SecretProtector secrets, FileStore files, FlowVersions versions, FlowCache cache, TimeProvider time, CancellationToken ct) =>
        {
            if (input is null || input.Count == 0)
            {
                return ValidationProblem(new Dictionary<string, string[]> { ["flows"] = ["The file has no flows. It should hold a JSON array of flows, like Export makes."] });
            }

            if (GroupNameProblem(group) is { } groupProblem)
            {
                return ValidationProblem(new Dictionary<string, string[]> { ["group"] = [groupProblem] });
            }

            try
            {
                return Results.Ok(await ImportAsync(input, onConflict ?? "skip", db, registry, validator, secrets, files, versions, paths, time.GetUtcNow().UtcDateTime, ct, intoGroup: group));
            }
            finally
            {
                // Flows are saved one by one, so some may be in even when a later one fails.
                cache.Invalidate();
            }
        });

        flows.MapPost("/delete", async (FlowIdsInput input, DevEchoDbContext db, FlowCache cache, StateStore store, CancellationToken ct) =>
        {
            var ids = input.Ids ?? [];
            if (ids.Count == 0)
            {
                return Results.Ok(new { deleted = 0 });
            }

            var (deleted, problem) = await DeleteFlowsAsync(ids, db, ct);
            if (problem is not null)
            {
                return problem;
            }

            cache.Invalidate();
            foreach (var id in ids)
            {
                store.Clear(id.ToString(), null);
            }

            return Results.Ok(new { deleted });
        });
    }

    /// <summary>Flows as the import / seed format: no ids or timestamps, calls to other flows by method and path, secrets as {{ env.X }} references, small files inlined.</summary>
    private static async Task<List<FlowInput>> ExportAsync(IReadOnlyList<Flow> flows, DevEchoDbContext db, ProcessorRegistry registry, CancellationToken ct)
    {
        var fileIds = flows.SelectMany(f => f.Branches).SelectMany(b => b.Processors)
            .Where(p => p.Type == FileDownloadProcessor.TypeName)
            .Select(p => ParseOrNull(p.Settings)?["fileId"]?.GetValue<string>())
            .Select(id => Guid.TryParse(id, out var guid) ? guid : Guid.Empty)
            .Where(id => id != Guid.Empty)
            .Distinct()
            .ToList();
        var storedFiles = fileIds.Count == 0
            ? new Dictionary<Guid, StoredFile>()
            : await db.Files.AsNoTracking().Where(f => fileIds.Contains(f.Id) && f.Size <= MaxBundledFileBytes).ToDictionaryAsync(f => f.Id, ct);

        var byId = flows.ToDictionary(f => f.Id);
        return flows
            .OrderByDescending(f => f.Priority).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .Select(flow =>
            {
                var usedNames = new HashSet<string>(StringComparer.Ordinal);
                var dto = ToDto(flow);
                var branches = dto.Branches.Select(b => b with
                {
                    Processors = b.Processors?.Select(step =>
                    {
                        var settings = step.Settings?.DeepClone().AsObject();
                        if (settings is not null && registry.TryGet(step.Type, out var processor))
                        {
                            foreach (var (owner, key, name, _) in SecretFields.Find(processor, settings).ToList())
                            {
                                // Also one that was never encrypted, from before its field was a password.
                                if (SecretText(owner[key]) is { Length: > 0 } secret && !SecretProtector.IsEnvironmentReference(secret))
                                {
                                    owner[key] = $"{{{{ env.{EnvName(flow.Name, name, usedNames)} }}}}";
                                }
                            }

                            if (step.Type == FileDownloadProcessor.TypeName
                                && Guid.TryParse(settings["fileId"]?.GetValue<string>(), out var fileId)
                                && storedFiles.TryGetValue(fileId, out var file))
                            {
                                settings["file"] = new JsonObject
                                {
                                    ["fileName"] = file.FileName,
                                    ["contentType"] = file.ContentType,
                                    ["base64"] = Convert.ToBase64String(file.Data),
                                };
                                settings.Remove("fileId");
                            }

                            if (FlowCalls.IsCall(step.Type) && FlowCalls.TargetOf(settings) is { } target && byId.TryGetValue(target, out var called))
                            {
                                settings[FlowCalls.RouteField] = $"{called.Method} {called.PathTemplate}";
                                settings[FlowCalls.NameField] = called.Name;
                                settings.Remove(FlowCalls.IdKey);
                            }
                        }

                        return step with { Settings = settings };
                    }).ToList(),
                }).ToList();
                return new FlowInput(dto.Name, dto.Description, dto.Method, dto.PathTemplate, dto.Priority, dto.Enabled, branches, dto.ExampleRequest,
                    dto.Group ?? "", dto.GroupEnabled);
            })
            .ToList();
    }

    /// <summary>Adds flows from the export format. Every flow is checked like a save; bad ones are reported and skipped.</summary>
    /// <param name="keepGroups">Leave flows that are replaced in the group they're in, whatever the input says.</param>
    /// <param name="replacedBy">What the versions of replaced flows say happened to them.</param>
    /// <param name="intoGroup">
    /// Put every flow in this group, whatever the input says; empty for none. Flows outside it are left alone, even ones with the
    /// same method and path, so an export can come back as a second copy. Null goes by the input.
    /// </param>
    private static async Task<FlowImportResult> ImportAsync(IReadOnlyList<FlowInput> input, string onConflict, DevEchoDbContext db,
        ProcessorRegistry registry, FlowValidator validator, SecretProtector secrets, FileStore files, FlowVersions versions, ReservedPaths paths, DateTime now, CancellationToken ct,
        bool keepGroups = false, string replacedBy = FlowVersion.ByImport, string? intoGroup = null)
    {
        var conflict = onConflict.Trim().ToLowerInvariant() switch
        {
            "replace" => "replace",
            "keep" or "keepboth" or "keep-both" => "keep",
            _ => "skip",
        };
        var saved = await db.Flows.AsNoTracking().Include(f => f.Branches).ThenInclude(b => b.Processors).AsSplitQuery().ToListAsync(ct);
        IReadOnlyList<Flow> existing = saved;
        if (intoGroup is not null)
        {
            // The switch in the file is that of the group it came from, so it says nothing about this one.
            input = [.. input.Select(f => f is null ? f! : f with { Group = intoGroup, GroupEnabled = null })];
            var name = GroupName(intoGroup);
            var groupId = name is null ? null : await db.FlowGroups.Where(g => g.Name == name).Select(g => (Guid?)g.Id).FirstOrDefaultAsync(ct);
            existing = name is not null && groupId is null ? [] : [.. saved.Where(f => f.GroupId == groupId)];
        }

        var plan = new ImportPlan(input, conflict, saved, existing, registry, validator, paths);
        plan.Make();

        var created = new List<(int Index, string Label)>();
        var replaced = new List<(int Index, string Label)>();
        foreach (var item in plan.InCallOrder())
        {
            foreach (var (settings, fileName, contentType, data) in item.Files)
            {
                // The same file again (a seed file on every restart) reuses the stored copy.
                var stored = await files.FindOrAddAsync(fileName, contentType, data, ct);
                settings["fileId"] = stored.Id.ToString();
            }

            var protectedInput = ProtectSecrets(item.Input, registry, secrets);
            if (item.Replaces)
            {
                var flow = await ReplaceFlowAsync(item.Id, protectedInput, replacedBy, db, versions, now, ct, keepGroup: keepGroups, updateGroupState: true);
                db.ChangeTracker.Clear();
                if (flow is not null)
                {
                    replaced.Add((item.Index, ImportLabel(item.Input)));
                    continue;
                }

                // Deleted since we looked, so it's added instead. It keeps its id, which other flows in the file may call it by.
            }

            var added = new Flow { Id = item.Id, CreatedAt = now };
            Apply(added, protectedInput, now);
            await AddFlowAsync(added, protectedInput, db, now, ct, updateState: conflict == "replace");
            db.ChangeTracker.Clear();
            created.Add((item.Index, ImportLabel(item.Input)));
        }

        return new FlowImportResult(InFileOrder(created), InFileOrder(replaced), plan.Skipped, plan.Problems, plan.Repeated);

        static List<string> InFileOrder(List<(int Index, string Label)> flows) => [.. flows.OrderBy(f => f.Index).Select(f => f.Label)];
    }

    private static string ImportLabel(FlowInput input) => $"{input.Name?.Trim()} ({NormalizeMethod(input.Method)} /{input.PathTemplate!.Trim().TrimStart('/')})";

    /// <summary>
    /// Decides what an import does with each flow in the file before anything is saved: which are used, under what id, and so which
    /// flows their Call flow steps mean. A flow that calls one we can't use can't be used either.
    /// </summary>
    /// <param name="saved">Every flow we have, which the imported ones may call.</param>
    /// <param name="existing">The saved flows that count when one in the file has the same method and path.</param>
    private sealed class ImportPlan(IReadOnlyList<FlowInput> input, string conflict, IReadOnlyList<Flow> saved, IReadOnlyList<Flow> existing, ProcessorRegistry registry, FlowValidator validator, ReservedPaths paths)
    {
        public sealed record Item(int Index, FlowInput Input, Guid Id, bool Replaces, string Key, IReadOnlyList<BundledFile> Files);

        private readonly Dictionary<int, ImportCheck> _checks = [];
        private readonly Dictionary<int, ValidationErrors> _callErrors = [];
        private readonly Dictionary<int, Guid> _newIds = [];
        private List<Item> _items = [];

        public List<string> Skipped { get; } = [];
        public List<string> Repeated { get; } = [];
        public List<FlowImportProblem> Problems { get; } = [];

        public void Make()
        {
            var savedRoutes = Routes(saved);
            var existingRoutes = Routes(existing);
            var byRoute = existingRoutes.ToDictionary(g => g.Key, g => g.First().Id);
            var before = FlowCallGraph.Of(saved, registry);
            do
            {
                Choose(byRoute);
            }
            while (!CallsWork(existingRoutes, savedRoutes, before));

            static ILookup<string, (Guid Id, string Name)> Routes(IEnumerable<Flow> flows) =>
                flows.ToLookup(f => RouteKey(f.Method, f.PathTemplate), f => (f.Id, f.Name));
        }

        /// <summary>The flows to save, each after the ones it calls: if we're stopped half way, no saved flow calls one that isn't there.</summary>
        public IEnumerable<Item> InCallOrder()
        {
            var byId = _items.ToDictionary(i => i.Id);
            var done = new HashSet<Guid>();
            var order = new List<Item>();
            _items.ForEach(Visit);
            return order;

            void Visit(Item item)
            {
                if (!done.Add(item.Id))
                {
                    return;
                }

                foreach (var target in FlowCalls.StepsIn(item.Input).Select(s => FlowCalls.TargetOf(s.Settings)))
                {
                    if (target is { } id && byId.TryGetValue(id, out var called))
                    {
                        Visit(called);
                    }
                }

                order.Add(item);
            }
        }

        private void Choose(Dictionary<string, Guid> byRoute)
        {
            _items = [];
            Skipped.Clear();
            Repeated.Clear();
            Problems.Clear();

            // Two flows in the file with one route would replace each other, each time leaving a version nobody asked for.
            // So only the last good one is used.
            var lastOnRoute = new Dictionary<string, int>();
            for (var i = 0; conflict == "replace" && i < input.Count; i++)
            {
                if (input[i] is not null && ErrorsOf(i) is null)
                {
                    lastOnRoute[ImportKey(input[i])!] = i;
                }
            }

            var added = new HashSet<string>();
            for (var i = 0; i < input.Count; i++)
            {
                var flow = input[i];
                if (flow is null)
                {
                    Problems.Add(new FlowImportProblem(i, null, new Dictionary<string, string[]> { ["flow"] = ["Not a flow."] }, "Not a flow."));
                    continue;
                }

                // Skip before reading files, so a restart in "add" mode stores nothing new.
                var key = ImportKey(flow);
                if (conflict == "skip" && key is not null && (byRoute.ContainsKey(key) || added.Contains(key)))
                {
                    Skipped.Add(ImportLabel(flow));
                    continue;
                }

                if (ErrorsOf(i) is { } errors)
                {
                    Problems.Add(new FlowImportProblem(i, flow.Name, errors.ToDictionary(), errors.Summary()));
                    continue;
                }

                if (lastOnRoute.TryGetValue(key!, out var last) && last != i)
                {
                    Repeated.Add(ImportLabel(flow));
                    continue;
                }

                added.Add(key!);
                var id = Guid.Empty;
                var replaces = conflict == "replace" && byRoute.TryGetValue(key!, out id);
                if (!replaces && !_newIds.TryGetValue(i, out id))
                {
                    _newIds[i] = id = Guid.CreateVersion7();
                }

                _items.Add(new Item(i, flow, id, replaces, key!, _checks[i].Files));
            }
        }

        /// <summary>Links the Call flow steps to the flows chosen. False when that shows some can't be used, so we have to choose again.</summary>
        private bool CallsWork(ILookup<string, (Guid Id, string Name)> existingRoutes, ILookup<string, (Guid Id, string Name)> savedRoutes, FlowCallGraph before)
        {
            var good = true;
            var chosen = _items.ToLookup(i => i.Key, i => (i.Id, Name: i.Input.Name!.Trim()));
            foreach (var item in _items)
            {
                var errors = new ValidationErrors();
                foreach (var (path, settings, reference) in _checks[item.Index].Calls)
                {
                    // What is in the file goes first: that's the flow it was exported with. Then one in the group we import into.
                    if ((reference.In(chosen) ?? reference.In(existingRoutes) ?? reference.In(savedRoutes)) is { } id)
                    {
                        settings[FlowCalls.IdKey] = id.ToString();
                    }
                    else
                    {
                        errors.TryAdd($"{path}.{FlowCalls.IdKey}", reference.Problem);
                    }
                }

                good &= Accept(item, errors);
            }

            if (!good)
            {
                return false;
            }

            var after = before.With(_items.Select(i => FlowCallGraph.NodeOf(i.Id, i.Input, registry)));
            foreach (var item in _items)
            {
                var errors = new ValidationErrors();
                after.Check(item.Id, before, errors);
                good &= Accept(item, errors);
            }

            return good;
        }

        private bool Accept(Item item, ValidationErrors errors)
        {
            if (!errors.IsEmpty)
            {
                _callErrors[item.Index] = errors;
            }

            return errors.IsEmpty;
        }

        private ValidationErrors? ErrorsOf(int index)
        {
            if (!_checks.TryGetValue(index, out var check))
            {
                _checks[index] = check = CheckImport(input[index], validator, paths);
            }

            return check.Errors ?? _callErrors.GetValueOrDefault(index);
        }
    }

    /// <summary>The route an imported flow would answer; null when it has no path.</summary>
    private static string? ImportKey(FlowInput input) => string.IsNullOrWhiteSpace(input.PathTemplate)
        ? null
        : RouteKey(NormalizeMethod(input.Method), "/" + input.PathTemplate.Trim().TrimStart('/'));

    /// <summary>
    /// Checks an imported flow like a save. Bundled files (from Export) are read first and stand in as a placeholder id meanwhile;
    /// they're only stored once the flow is accepted, so a rejected flow leaves no file behind. Flows it calls by method and path
    /// get a placeholder too, until <see cref="ImportPlan"/> knows them all.
    /// </summary>
    private static ImportCheck CheckImport(FlowInput input, FlowValidator validator, ReservedPaths paths)
    {
        var files = new List<BundledFile>();
        try
        {
            var calls = new List<(string, JsonObject, FlowReference)>();
            foreach (var (path, settings) in FlowCalls.StepsIn(input))
            {
                if (FlowCalls.TakeReference(settings) is { } reference)
                {
                    settings[FlowCalls.IdKey] = Guid.Empty.ToString();
                    calls.Add((path, settings, reference));
                }
            }

            foreach (var step in (input.Branches ?? []).SelectMany(b => b?.Processors ?? []).Where(s => s is not null))
            {
                if (step.Settings?["file"] is JsonObject bundled && step.Settings is { } settings)
                {
                    settings.Remove("file");
                    try
                    {
                        var data = Convert.FromBase64String(AsString(bundled["base64"]) ?? string.Empty);
                        settings["fileId"] = Guid.CreateVersion7().ToString();
                        files.Add(new BundledFile(settings, AsString(bundled["fileName"]) ?? "file", AsString(bundled["contentType"]) ?? "application/octet-stream", data));
                    }
                    catch (FormatException)
                    {
                        // Not base64: the step is left without a file, and validation says so.
                    }
                }
            }

            return new ImportCheck(files, calls, FlowErrors(input, validator, paths, null));
        }
        catch (ArgumentException)
        {
            // JsonObject throws when a key is there twice. One flow like that mustn't stop the others.
            var errors = new ValidationErrors();
            errors.Add("branches", "A step has the same setting twice.");
            return new ImportCheck([], [], errors);
        }
    }

    private sealed record BundledFile(JsonObject Settings, string FileName, string ContentType, byte[] Data);

    private sealed record ImportCheck(IReadOnlyList<BundledFile> Files, IReadOnlyList<(string Path, JsonObject Settings, FlowReference Reference)> Calls, ValidationErrors? Errors);

    /// <summary>
    /// Adds the flows in DevEcho:SeedFile at startup. "add" mode skips flows whose method and path already exist (so it's safe
    /// on every restart and UI edits are kept); "replace" overwrites them with the file's version.
    /// </summary>
    public static async Task<SeedStatus> SeedFlowsAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        var status = services.GetRequiredService<SeedStatus>();
        var options = services.GetRequiredService<IOptions<DevEchoOptions>>().Value;
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("DevEcho.Seed");
        if (string.IsNullOrWhiteSpace(options.SeedFile))
        {
            return status;
        }

        var path = Path.GetFullPath(options.SeedFile, services.GetRequiredService<IHostEnvironment>().ContentRootPath);
        status.File = path;
        if (!File.Exists(path))
        {
            status.Error = $"Seed file {path} doesn't exist.";
            logger.LogError("{Error}", status.Error);
            return status;
        }

        List<FlowInput>? flows;
        try
        {
            await using var stream = File.OpenRead(path);
            flows = await JsonSerializer.DeserializeAsync<List<FlowInput>>(stream, TransferJson, cancellationToken);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or IOException or UnauthorizedAccessException)
        {
            status.Error = $"Seed file {path} is not a JSON array of flows: {ex.Message}";
            logger.LogError("{Error}", status.Error);
            return status;
        }

        if (flows is null || flows.Count == 0)
        {
            status.Error = $"Seed file {path} has no flows.";
            logger.LogWarning("{Error}", status.Error);
            return status;
        }

        var settings = options;
        var paths = new ReservedPaths(settings.NormalizedAdminPath, settings.RedirectRootToAdmin);
        await using var scope = services.CreateAsyncScope();
        var provider = scope.ServiceProvider;
        FlowImportResult result;
        try
        {
            result = await ImportAsync(flows, string.Equals(options.SeedMode, "replace", StringComparison.OrdinalIgnoreCase) ? "replace" : "skip",
                provider.GetRequiredService<DevEchoDbContext>(), provider.GetRequiredService<ProcessorRegistry>(), provider.GetRequiredService<FlowValidator>(),
                provider.GetRequiredService<SecretProtector>(), provider.GetRequiredService<FileStore>(), provider.GetRequiredService<FlowVersions>(), paths,
                provider.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime, cancellationToken, replacedBy: FlowVersion.BySeed);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A broken seed file must never stop DevEcho starting; the health check reports it.
            services.GetRequiredService<FlowCache>().Invalidate();
            status.Error = $"Seeding from {path} stopped part way: {ex.Message}";
            logger.LogError(ex, "Seeding from {Path} failed", path);
            return status;
        }

        services.GetRequiredService<FlowCache>().Invalidate();

        status.Result = result;
        logger.LogInformation("Seeded flows from {Path}: {Created} added, {Replaced} replaced, {Skipped} already there, {Problems} with problems",
            path, result.Created.Count, result.Replaced.Count, result.Skipped.Count, result.Problems.Count);
        if (result.Repeated is { Count: > 0 } repeated)
        {
            logger.LogWarning("Seed flows not used, because a later one in the file has the same method and path: {Repeated}", string.Join(", ", repeated));
        }

        foreach (var problem in result.Problems)
        {
            logger.LogError("Seed flow {Index} ({Name}) was not added: {Errors}", problem.Index, problem.Name,
                string.Join("; ", problem.Errors.Select(e => $"{e.Key}: {string.Join(" ", e.Value)}")));
        }

        return status;
    }

    private static string? AsString(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static string RouteKey(string method, string path) => FlowCalls.RouteKey(method, path);

    /// <summary>DEVECHO_&lt;FLOW&gt;_&lt;FIELD&gt;, upper snake case, unique within the flow.</summary>
    private static string EnvName(string flowName, string field, HashSet<string> used)
    {
        static string Snake(string value)
        {
            var builder = new StringBuilder();
            foreach (var c in value)
            {
                builder.Append(char.IsAsciiLetterOrDigit(c) ? char.ToUpperInvariant(c) : '_');
            }

            return System.Text.RegularExpressions.Regex.Replace(builder.ToString(), "_+", "_").Trim('_');
        }

        var name = $"DEVECHO_{Snake(flowName)}_{Snake(field)}";
        var candidate = name;
        for (var n = 2; !used.Add(candidate); n++)
        {
            candidate = $"{name}_{n}";
        }

        return candidate;
    }

    private static string FileSafe(string name)
    {
        var safe = new string(name.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? char.ToLowerInvariant(c) : '-').ToArray()).Trim('-');
        return safe.Length == 0 ? "flow" : safe;
    }
}

public sealed record FlowIdsInput(IReadOnlyList<Guid>? Ids);

/// <param name="GroupId">Only flows in this group.</param>
public sealed record FlowExportInput(IReadOnlyList<Guid>? Ids, Guid? GroupId = null);

/// <param name="ErrorMessage">A one-line summary, e.g. "3 fields need fixing."</param>
public sealed record FlowImportProblem(int Index, string? Name, IReadOnlyDictionary<string, string[]> Errors, string? ErrorMessage = null);

/// <param name="Repeated">Flows an import that replaces didn't use, because a later one in the file has the same method and path.</param>
public sealed record FlowImportResult(
    IReadOnlyList<string> Created,
    IReadOnlyList<string> Replaced,
    IReadOnlyList<string> Skipped,
    IReadOnlyList<FlowImportProblem> Problems,
    IReadOnlyList<string>? Repeated = null);

/// <summary>What the seed file did at startup; the startup health probe reports it.</summary>
public sealed class SeedStatus
{
    public string? File { get; set; }
    public string? Error { get; set; }
    public FlowImportResult? Result { get; set; }
}
