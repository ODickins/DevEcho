using DevEcho.Server.Data;
using DevEcho.Server.Flows;
using DevEcho.Server.History;
using Microsoft.EntityFrameworkCore;

namespace DevEcho.Server.Admin;

/// <summary>A flow made from a recorded request, ready to be sent to POST {admin}/api/flows. Nothing is saved yet.</summary>
/// <param name="Overlap">Another flow that answers the same request, if any.</param>
public sealed record HistoryFlowDto(
    FlowInput Flow,
    bool HasIds,
    bool CanCopyAnswer,
    IReadOnlyList<string> HiddenInRequest,
    IReadOnlyList<string> SecretsInAnswer,
    string? ExampleNote,
    HistoryFlowOverlapDto? Overlap);

/// <param name="NewFlowFirst">True when the new flow is tried before this one, so this one stops answering the request.</param>
public sealed record HistoryFlowOverlapDto(Guid Id, string Name, bool NewFlowFirst);

public static partial class AdminApi
{
    private static void MapHistoryFlow(RouteGroupBuilder history)
    {
        history.MapGet("/{id:guid}/flow", async (Guid id, bool? anyId, bool? copyAnswer, DevEchoDbContext db, FlowCache cache,
            TimeProvider time, CancellationToken ct) =>
        {
            var entry = await db.History.AsNoTracking().FirstOrDefaultAsync(h => h.Id == id, ct);
            if (entry is null)
            {
                return Results.NotFound(new { errorMessage = "This request is no longer in history." });
            }

            if (HistoryFlowBuilder.Problem(entry) is { } problem)
            {
                return Results.BadRequest(new { errorMessage = problem });
            }

            var draft = HistoryFlowBuilder.Build(entry, new HistoryFlowChoices(anyId == true, copyAnswer == true));
            var (flow, overlap) = await FitInAsync(draft.Flow, entry, cache, time, ct);
            return Results.Ok(new HistoryFlowDto(flow, draft.HasIds, draft.CanCopyAnswer, draft.HiddenInRequest, draft.SecretsInAnswer, draft.ExampleNote, overlap));
        });
    }

    /// <summary>
    /// Finds the flow that would share this request with the new one. When that flow left the request unanswered (none of
    /// its branches applied), the new flow goes after it: it has no conditions, so in front it would hide the other completely.
    /// </summary>
    private static async Task<(FlowInput Flow, HistoryFlowOverlapDto? Overlap)> FitInAsync(
        FlowInput input, HistoryEntry entry, FlowCache cache, TimeProvider time, CancellationToken ct)
    {
        CompiledFlow compiled;
        try
        {
            var flow = new Flow { Id = Guid.NewGuid() };
            Apply(flow, input, time.GetUtcNow().UtcDateTime);
            compiled = FlowCache.Compile(flow);
        }
        catch (ArgumentException)
        {
            return (input, null); // A path we can't match on, such as one with "//". Saving says what's wrong with it.
        }

        var matches = await cache.MatchWithAsync(compiled, entry.Method, entry.Path, ct);
        var others = matches.Select(m => m.Flow.Flow).Where(f => f.Id != compiled.Flow.Id).ToList();
        if (others.Count == 0)
        {
            return (input, null);
        }

        // One that asked for a flow or a group by header may never have tried the others.
        if (entry.FlowId is null && !HistoryFlowBuilder.ReadHeaders(entry.RequestHeaders).Keys.Any(FlowPick.IsHeader))
        {
            var lowest = others.Min(f => f.Priority);
            return (input with { Priority = lowest == int.MinValue ? lowest : lowest - 1 }, new HistoryFlowOverlapDto(others[0].Id, others[0].Name, false));
        }

        return (input, new HistoryFlowOverlapDto(others[0].Id, others[0].Name, matches[0].Flow.Flow.Id == compiled.Flow.Id));
    }
}
