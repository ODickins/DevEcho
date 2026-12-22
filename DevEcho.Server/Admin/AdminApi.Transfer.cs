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
        // No ids exports every flow, or every flow in a group when groupId is sent. POST, so hundreds of ids never hit a URL length limit.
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
            var export = await ExportAsync(selected, db, registry, ct);
            var json = JsonSerializer.Serialize(export, TransferJson);
            return Results.File(Encoding.UTF8.GetBytes(json), "application/json",
                group is not null ? $"{FileSafe(group.Name)}.devecho.json" : selected.Count == 1 ? $"{FileSafe(selected[0].Name)}.devecho.json" : "devecho-flows.json");
        });

        // onConflict: what to do when a flow with the same method and path exists. skip | replace | keep (add a second one).
        flows.MapPost("/import", async (List<FlowInput>? input, string? onConflict, DevEchoDbContext db, ProcessorRegistry registry, FlowValidator validator,
            SecretProtector secrets, FileStore files, FlowVersions versions, FlowCache cache, TimeProvider time, CancellationToken ct) =>
        {
            if (input is null || input.Count == 0)
            {
                return ValidationProblem(new Dictionary<string, string[]> { ["flows"] = ["The file has no flows. It should hold a JSON array of flows, like Export makes."] });
            }

            try
            {
                return Results.Ok(await ImportAsync(input, onConflict ?? "skip", db, registry, validator, secrets, files, versions, paths, time.GetUtcNow().UtcDateTime, ct));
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

            var deleted = await db.Flows.Where(f => ids.Contains(f.Id)).ExecuteDeleteAsync(ct);
            cache.Invalidate();
            foreach (var id in ids)
            {
                store.Clear(id.ToString(), null);
            }

            return Results.Ok(new { deleted });
        });
    }

    /// <summary>Flows as the import / seed format: no ids or timestamps, secrets as {{ env.X }} references, small files inlined.</summary>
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
                            foreach (var (owner, key, name) in SecretFields.Find(processor, settings).ToList())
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
    private static async Task<FlowImportResult> ImportAsync(IReadOnlyList<FlowInput> input, string onConflict, DevEchoDbContext db,
        ProcessorRegistry registry, FlowValidator validator, SecretProtector secrets, FileStore files, FlowVersions versions, ReservedPaths paths, DateTime now, CancellationToken ct,
        bool keepGroups = false, string replacedBy = FlowVersion.ByImport)
    {
        var conflict = onConflict.Trim().ToLowerInvariant() switch
        {
            "replace" => "replace",
            "keep" or "keepboth" or "keep-both" => "keep",
            _ => "skip",
        };
        var existing = await db.Flows.AsNoTracking().Select(f => new { f.Id, f.Method, f.PathTemplate }).ToListAsync(ct);
        var byRoute = existing
            .GroupBy(f => RouteKey(f.Method, f.PathTemplate))
            .ToDictionary(g => g.Key, g => g.First().Id);

        var created = new List<string>();
        var replaced = new List<string>();
        var skipped = new List<string>();
        var repeated = new List<string>();
        var problems = new List<FlowImportProblem>();

        // Two flows in the file with one route would replace each other, each time leaving a version nobody asked for.
        // So only the last good one is used.
        var checks = new Dictionary<int, ImportCheck>();
        var lastOnRoute = new Dictionary<string, int>();
        for (var i = 0; conflict == "replace" && i < input.Count; i++)
        {
            if (input[i] is { } flowInput)
            {
                checks[i] = CheckImport(flowInput, validator, paths);
                if (checks[i].Errors is null)
                {
                    lastOnRoute[ImportKey(flowInput)!] = i;
                }
            }
        }

        for (var i = 0; i < input.Count; i++)
        {
            var flowInput = input[i];
            if (flowInput is null)
            {
                problems.Add(new FlowImportProblem(i, null, new Dictionary<string, string[]> { ["flow"] = ["Not a flow."] }, "Not a flow."));
                continue;
            }

            // Skip before touching files, so a restart in "add" mode stores nothing new.
            var earlyKey = ImportKey(flowInput);
            if (conflict == "skip" && earlyKey is not null && byRoute.ContainsKey(earlyKey))
            {
                skipped.Add($"{flowInput.Name?.Trim()} ({NormalizeMethod(flowInput.Method)} /{flowInput.PathTemplate!.Trim().TrimStart('/')})");
                continue;
            }

            var (pending, errors) = checks.GetValueOrDefault(i) ?? CheckImport(flowInput, validator, paths);
            if (errors is not null)
            {
                problems.Add(new FlowImportProblem(i, flowInput.Name, errors.ToDictionary(), errors.Summary()));
                continue;
            }

            if (lastOnRoute.TryGetValue(earlyKey!, out var last) && last != i)
            {
                repeated.Add($"{flowInput.Name!.Trim()} ({NormalizeMethod(flowInput.Method)} /{flowInput.PathTemplate!.Trim().TrimStart('/')})");
                continue;
            }

            foreach (var (settings, fileName, contentType, data) in pending)
            {
                // The same file again (a seed file on every restart) reuses the stored copy.
                var stored = await files.FindOrAddAsync(fileName, contentType, data, ct);
                settings["fileId"] = stored.Id.ToString();
            }

            var protectedInput = ProtectSecrets(flowInput, registry, secrets);
            var key = RouteKey(NormalizeMethod(protectedInput.Method), "/" + protectedInput.PathTemplate!.Trim().TrimStart('/'));
            var label = $"{protectedInput.Name!.Trim()} ({NormalizeMethod(protectedInput.Method)} /{protectedInput.PathTemplate.Trim().TrimStart('/')})";

            if (byRoute.TryGetValue(key, out var existingId) && conflict != "keep")
            {
                if (conflict == "skip")
                {
                    skipped.Add(label);
                    continue;
                }

                var saved = await ReplaceFlowAsync(existingId, protectedInput, replacedBy, db, versions, now, ct, keepGroup: keepGroups, updateGroupState: true);
                db.ChangeTracker.Clear();
                if (saved is not null)
                {
                    replaced.Add(label);
                    continue;
                }

                byRoute.Remove(key); // Deleted since we looked, so it's added instead.
            }

            var added = new Flow { Id = Guid.CreateVersion7(), CreatedAt = now };
            Apply(added, protectedInput, now);
            await AddFlowAsync(added, protectedInput, db, now, ct, updateState: conflict == "replace");
            db.ChangeTracker.Clear();
            byRoute.TryAdd(key, added.Id);
            created.Add(label);
        }

        return new FlowImportResult(created, replaced, skipped, problems, repeated);
    }

    /// <summary>The route an imported flow would answer; null when it has no path.</summary>
    private static string? ImportKey(FlowInput input) => string.IsNullOrWhiteSpace(input.PathTemplate)
        ? null
        : RouteKey(NormalizeMethod(input.Method), "/" + input.PathTemplate.Trim().TrimStart('/'));

    /// <summary>
    /// Checks an imported flow like a save. Bundled files (from Export) are read first and stand in as a placeholder id meanwhile;
    /// they're only stored once the flow is accepted, so a rejected flow leaves no file behind.
    /// </summary>
    private static ImportCheck CheckImport(FlowInput input, FlowValidator validator, ReservedPaths paths)
    {
        var files = new List<BundledFile>();
        try
        {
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

            return new ImportCheck(files, FlowErrors(input, validator, paths));
        }
        catch (ArgumentException)
        {
            // JsonObject throws when a key is there twice. One flow like that mustn't stop the others.
            var errors = new ValidationErrors();
            errors.Add("branches", "A step has the same setting twice.");
            return new ImportCheck([], errors);
        }
    }

    private sealed record BundledFile(JsonObject Settings, string FileName, string ContentType, byte[] Data);

    private sealed record ImportCheck(IReadOnlyList<BundledFile> Files, ValidationErrors? Errors);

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

    private static string RouteKey(string method, string path) => $"{method.ToUpperInvariant()} {path.TrimEnd('/').ToLowerInvariant()}";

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
