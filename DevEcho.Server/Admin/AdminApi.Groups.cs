using DevEcho.Server.Data;
using DevEcho.Server.Flows;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace DevEcho.Server.Admin;

/// <summary>Groups that organise the flows list: create, rename, switch on or off, delete, and move flows between them.</summary>
public static partial class AdminApi
{
    private static void MapGroups(RouteGroupBuilder groups, RouteGroupBuilder flows, ReservedPaths paths)
    {
        groups.MapGet("/", async (DevEchoDbContext db, CancellationToken ct) =>
            (await GroupDtos(db.FlowGroups, db).ToListAsync(ct)).OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase));

        groups.MapPost("/", async (FlowGroupInput input, DevEchoDbContext db, TimeProvider time, CancellationToken ct) =>
        {
            if (GroupName(input.Name) is not { } name)
            {
                return GroupNameError("Name is required.");
            }

            if (GroupNameProblem(name) is { } problem)
            {
                return GroupNameError(problem);
            }

            var group = new FlowGroup { Id = Guid.CreateVersion7(), Name = name, Enabled = input.Enabled ?? true, CreatedAt = time.GetUtcNow().UtcDateTime };
            db.FlowGroups.Add(group);
            if (!await SaveGroupAsync(group, db, ct))
            {
                return GroupNameError($"There's already a group called \"{name}\".");
            }

            // An empty group changes nothing for requests, so the flow cache stays.
            return Results.Created($"{paths.AdminPath}/api/flow-groups/{group.Id}", new FlowGroupDto(group.Id, group.Name, group.Enabled, 0));
        });

        // Only what is sent changes, so the switch in the list never undoes a rename made elsewhere.
        groups.MapPatch("/{id:guid}", async (Guid id, FlowGroupInput input, DevEchoDbContext db, FlowCache cache, CancellationToken ct) =>
        {
            // One transaction, so the group can't be deleted between reading and saving it.
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var group = await db.FlowGroups.FirstOrDefaultAsync(g => g.Id == id, ct);
            if (group is null)
            {
                return Results.NotFound();
            }

            if (input.Name is not null)
            {
                if (GroupName(input.Name) is not { } name)
                {
                    return GroupNameError("Name is required.");
                }

                if (GroupNameProblem(name) is { } problem)
                {
                    return GroupNameError(problem);
                }

                group.Name = name;
            }

            group.Enabled = input.Enabled ?? group.Enabled;
            if (!await SaveGroupAsync(group, db, ct))
            {
                return GroupNameError($"There's already a group called \"{group.Name}\".");
            }

            var saved = await GroupDtos(db.FlowGroups.Where(g => g.Id == id), db).SingleAsync(ct);
            await transaction.CommitAsync(ct);
            cache.Invalidate();
            return Results.Ok(saved);
        });

        // The flows stay, in no group (the database sets their GroupId to null).
        groups.MapDelete("/{id:guid}", async (Guid id, DevEchoDbContext db, FlowCache cache, CancellationToken ct) =>
        {
            var deleted = await db.FlowGroups.Where(g => g.Id == id).ExecuteDeleteAsync(ct);
            cache.Invalidate();
            return deleted == 0 ? Results.NotFound() : Results.NoContent();
        });

        // Moves flows into a group by name (made if it doesn't exist), or out of any group when the name is empty.
        flows.MapPost("/group", async (FlowMoveInput input, DevEchoDbContext db, FlowCache cache, TimeProvider time, CancellationToken ct) =>
        {
            if (GroupNameProblem(input.Group) is { } problem)
            {
                return ValidationProblem(new Dictionary<string, string[]> { ["group"] = [problem] });
            }

            var ids = input.Ids ?? [];
            if (ids.Count == 0)
            {
                return Results.Ok(new { moved = 0 });
            }

            var now = time.GetUtcNow().UtcDateTime;
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var groupId = (await FindOrAddGroupAsync(input.Group, null, db, now, ct))?.Id;
            var moved = await db.Flows.Where(f => ids.Contains(f.Id))
                .ExecuteUpdateAsync(set => set.SetProperty(f => f.GroupId, groupId).SetProperty(f => f.UpdatedAt, now), ct);
            await transaction.CommitAsync(ct);
            cache.Invalidate();
            return Results.Ok(new { moved });
        });
    }

    private static IQueryable<FlowGroupDto> GroupDtos(IQueryable<FlowGroup> groups, DevEchoDbContext db) =>
        groups.AsNoTracking().Select(g => new FlowGroupDto(g.Id, g.Name, g.Enabled, db.Flows.Count(f => f.GroupId == g.Id)));

    private static IResult GroupNameError(string message) => ValidationProblem(new Dictionary<string, string[]> { ["name"] = [message] });

    /// <summary>False when another group already has the name.</summary>
    private static async Task<bool> SaveGroupAsync(FlowGroup group, DevEchoDbContext db, CancellationToken ct)
    {
        const int uniqueConstraint = 2067; // SQLITE_CONSTRAINT_UNIQUE
        if (await db.FlowGroups.AnyAsync(g => g.Name == group.Name && g.Id != group.Id, ct))
        {
            return false;
        }

        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqliteException { SqliteExtendedErrorCode: uniqueConstraint })
        {
            return false; // Someone else took the name since the check.
        }
    }

    /// <summary>The name as stored; null for no group.</summary>
    private static string? GroupName(string? name) => string.IsNullOrWhiteSpace(name) ? null : name.Trim();

    /// <summary>What's wrong with a group name, or null. Empty is fine here: it means no group.</summary>
    private static string? GroupNameProblem(string? name) => GroupName(name) switch
    {
        null => null,
        { Length: > FlowGroup.MaxNameLength } => $"Group name must be {FlowGroup.MaxNameLength} characters or fewer.",
        { } value when value.Any(char.IsControl) => "Group name can't have line breaks or other control characters.",
        _ => null,
    };

    /// <summary>
    /// Puts a flow in the group its input names, or in none when that's empty. An input that doesn't mention a group leaves
    /// the flow where it is. Call it in the transaction that saves the flow, so the group can't be deleted in between.
    /// </summary>
    /// <param name="updateState">Switch an existing group on or off as the input says, for imports that replace.</param>
    private static async Task SetGroupAsync(Flow flow, FlowInput input, DevEchoDbContext db, DateTime now, CancellationToken ct, bool updateState = false)
    {
        if (input.Group is null)
        {
            return;
        }

        var group = await FindOrAddGroupAsync(input.Group, input.GroupEnabled, db, now, ct);
        flow.GroupId = group?.Id;
        flow.Group = group;
        if (updateState && group is not null && input.GroupEnabled is { } enabled)
        {
            group.Enabled = enabled;
        }
    }

    /// <summary>Saves a new flow, and its group when that is new too: both or neither.</summary>
    private static async Task AddFlowAsync(Flow flow, FlowInput input, DevEchoDbContext db, DateTime now, CancellationToken ct, bool updateState = false)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await SetGroupAsync(flow, input, db, now, ct, updateState);
        db.Flows.Add(flow);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    private static async Task<FlowGroup?> FindOrAddGroupAsync(string? input, bool? enabled, DevEchoDbContext db, DateTime now, CancellationToken ct)
    {
        if (GroupName(input) is not { } name)
        {
            return null;
        }

        // Written straight away and only if it's missing, so two saves naming the same new group can't clash.
        await db.Database.ExecuteSqlAsync(
            $"INSERT INTO FlowGroups (Id, Name, Enabled, CreatedAt) VALUES ({Guid.CreateVersion7()}, {name}, {enabled ?? true}, {now}) ON CONFLICT DO NOTHING", ct);
        return await db.FlowGroups.FirstAsync(g => g.Name == name, ct);
    }
}

/// <param name="Flows">How many flows are in it.</param>
public sealed record FlowGroupDto(Guid Id, string Name, bool Enabled, int Flows);

public sealed record FlowGroupInput(string? Name = null, bool? Enabled = null);

/// <param name="Group">Name of the group to move them to; empty for no group.</param>
public sealed record FlowMoveInput(IReadOnlyList<Guid>? Ids, string? Group);
