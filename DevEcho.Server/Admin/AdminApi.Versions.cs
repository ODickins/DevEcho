using DevEcho.Server.Calls;
using DevEcho.Server.Data;
using DevEcho.Server.Flows;
using DevEcho.Server.Processing;
using DevEcho.Server.Processing.Validation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace DevEcho.Server.Admin;

/// <summary>Earlier versions of a flow: list them, see what changed since, go back to one, or delete them.</summary>
public static partial class AdminApi
{
    private static void MapVersions(RouteGroupBuilder versions, ReservedPaths paths)
    {
        // Newest first, without what they hold.
        versions.MapGet("/", async (Guid id, DevEchoDbContext db, IOptionsMonitor<DevEchoOptions> options, CancellationToken ct) =>
        {
            if (!await db.Flows.AnyAsync(f => f.Id == id, ct))
            {
                return Results.NotFound();
            }

            // Switched off, what is left from before can't be used: restoring one couldn't keep what it replaces.
            var limit = Math.Max(0, options.CurrentValue.MaxFlowVersions);
            var items = limit == 0 ? [] : await db.FlowVersions.AsNoTracking().Where(v => v.FlowId == id)
                .OrderByDescending(v => v.Id)
                .Select(v => new FlowVersionDto(v.Id, v.ReplacedAt, v.ReplacedBy, v.Summary))
                .ToListAsync(ct);
            return Results.Ok(new FlowVersionsDto(items, limit));
        });

        // What changed from this version to another one, or to the flow as it is now. Passwords never leave the server.
        versions.MapGet("/{versionId:guid}/changes", async (Guid id, Guid versionId, Guid? to, DevEchoDbContext db, FlowComparer comparer, IOptionsMonitor<DevEchoOptions> options, CancellationToken ct) =>
        {
            if (options.CurrentValue.MaxFlowVersions <= 0)
            {
                return VersionNotFound();
            }

            var before = await VersionAsync(id, versionId, db, ct);
            var after = to is { } other ? await VersionAsync(id, other, db, ct)
                : await LoadAsync(db, id, ct) is { } flow ? FlowContent.From(ToDto(flow)) : null;
            if (before is null || after is null)
            {
                return VersionNotFound();
            }

            var fileIds = comparer.FileIds(before).Concat(comparer.FileIds(after)).Distinct().ToList();
            var files = fileIds.Count == 0 ? [] : await db.Files.AsNoTracking().Where(f => fileIds.Contains(f.Id))
                .Select(f => new { f.Id, f.FileName, f.Size, f.CreatedAt }).ToListAsync(ct);
            var names = files.ToDictionary(f => f.Id.ToString(), f => $"{f.FileName} ({f.Size:N0} bytes, uploaded {f.CreatedAt:yyyy-MM-dd HH:mm:ss} UTC)", StringComparer.OrdinalIgnoreCase);
            var flowIds = comparer.FlowIds(before).Concat(comparer.FlowIds(after)).Distinct().ToList();
            var flows = flowIds.Count == 0 ? [] : await db.Flows.AsNoTracking().Where(f => flowIds.Contains(f.Id)).ToDictionaryAsync(f => f.Id, f => f.Name, ct);
            foreach (var flowId in flowIds)
            {
                names[flowId.ToString()] = flows.GetValueOrDefault(flowId) ?? $"A flow we no longer have ({flowId})";
            }

            return Results.Ok(comparer.Compare(before, after, names));
        });

        // Saves the flow as it was. What it replaces becomes a version too, so this can be undone.
        versions.MapPost("/{versionId:guid}/restore", async (Guid id, Guid versionId, DevEchoDbContext db, ProcessorRegistry registry, FlowValidator validator, FlowCalls calls,
            SecretProtector secrets, FlowVersions kept, IOptionsMonitor<DevEchoOptions> options, FlowCache cache, TimeProvider time, CancellationToken ct) =>
        {
            if (options.CurrentValue.MaxFlowVersions <= 0)
            {
                return Results.Conflict(new { errorMessage = "Keeping versions is switched off, so we couldn't undo this. Set DevEcho__MaxFlowVersions above 0 first." });
            }

            if (await VersionAsync(id, versionId, db, ct) is not { } content)
            {
                return VersionNotFound();
            }

            // The same checks as any save: the rules, the admin path or the processors may have changed since.
            var input = content.ToInput(enabled: true);
            if (Validate(input, validator, paths, await calls.ForAsync(id, ct)) is { } problem)
            {
                return problem;
            }

            input = ProtectSecrets(input, registry, secrets);
            var flow = await ReplaceFlowAsync(id, input, FlowVersion.ByRestore, db, kept, time.GetUtcNow().UtcDateTime, ct, keepSwitch: true);
            cache.Invalidate();
            return flow is null ? Results.NotFound() : Results.Ok(ToDto(flow));
        });

        versions.MapDelete("/{versionId:guid}", async (Guid id, Guid versionId, DevEchoDbContext db, CancellationToken ct) =>
            await db.FlowVersions.Where(v => v.FlowId == id && v.Id == versionId).ExecuteDeleteAsync(ct) == 0 ? VersionNotFound() : Results.NoContent());

        versions.MapDelete("/", async (Guid id, DevEchoDbContext db, CancellationToken ct) =>
            Results.Ok(new { deleted = await db.FlowVersions.Where(v => v.FlowId == id).ExecuteDeleteAsync(ct) }));
    }

    private static IResult VersionNotFound() =>
        Results.NotFound(new { errorMessage = "We don't have that version any more. We keep a limited number, and drop the oldest first." });

    private static async Task<FlowContent?> VersionAsync(Guid flowId, Guid versionId, DevEchoDbContext db, CancellationToken ct) =>
        await db.FlowVersions.AsNoTracking().Where(v => v.FlowId == flowId && v.Id == versionId).Select(v => v.Content).FirstOrDefaultAsync(ct) is { } json
            ? FlowContent.Parse(json)
            : null;

    /// <summary>
    /// Saves <paramref name="input"/> over a flow and keeps what it replaces as a version, in one transaction: a failed save must not
    /// leave the flow with its old branches deleted. Null when the flow is gone.
    /// </summary>
    /// <param name="input">Already checked, with its secrets protected.</param>
    /// <param name="keepSwitch">Leave the flow on or off as it is.</param>
    /// <param name="keepGroup">Leave the flow in the group it's in, whatever the input says.</param>
    /// <param name="updateGroupState">Switch its group on or off as the input says.</param>
    private static async Task<Flow?> ReplaceFlowAsync(Guid id, FlowInput input, string replacedBy, DevEchoDbContext db, FlowVersions versions, DateTime now,
        CancellationToken ct, bool keepSwitch = false, bool keepGroup = false, bool updateGroupState = false)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (await LoadAsync(db, id, ct) is not { } before)
        {
            return null;
        }

        // Branches and processors are replaced wholesale on every save, so only the flow row is tracked.
        // The database cascades the delete to each branch's processors (EF turns SQLite foreign keys on).
        var flow = await db.Flows.Include(f => f.Group).FirstAsync(f => f.Id == id, ct);
        await db.FlowBranches.Where(b => b.FlowId == id).ExecuteDeleteAsync(ct);
        Apply(flow, input, now);
        if (keepSwitch)
        {
            flow.Enabled = before.Enabled;
        }

        if (!keepGroup)
        {
            await SetGroupAsync(flow, input, db, now, ct, updateGroupState);
        }

        await versions.KeepAsync(id, FlowContent.From(ToDto(before)), FlowContent.From(ToDto(flow)), replacedBy, db, now, ct);
        db.FlowBranches.AddRange(flow.Branches);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return flow;
    }
}

/// <param name="ReplacedAt">When a newer version took its place.</param>
/// <param name="ReplacedBy">What did that: edit, import, seed or restore.</param>
/// <param name="Summary">What that change touched, e.g. "Catch-all: Scriban body".</param>
public sealed record FlowVersionDto(Guid Id, DateTime ReplacedAt, string ReplacedBy, string Summary);

/// <param name="Limit">How many we keep; 0 when versions are switched off.</param>
public sealed record FlowVersionsDto(IReadOnlyList<FlowVersionDto> Items, int Limit);
