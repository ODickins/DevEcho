using DevEcho.Server.Admin;
using DevEcho.Server.Calls;
using DevEcho.Server.Data;
using DevEcho.Server.Processing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace DevEcho.Server.Flows;

/// <summary>Keeps what a flow looked like before each change, up to a number of versions and a total size per flow.</summary>
public sealed class FlowVersions(FlowComparer comparer, ProcessorRegistry registry, SecretProtector secrets, IOptionsMonitor<DevEchoOptions> options)
{
    /// <summary>With versions switched off, removes the ones kept before that.</summary>
    public async Task RemoveWhenOffAsync(DevEchoDbContext db, CancellationToken ct)
    {
        if (options.CurrentValue.MaxFlowVersions <= 0)
        {
            await db.FlowVersions.ExecuteDeleteAsync(ct);
        }
    }

    /// <summary>
    /// Adds a version holding <paramref name="before"/> when <paramref name="after"/> differs from it, and drops the oldest ones past
    /// the limits. Call it in the transaction that saves the flow; the version is written by that save.
    /// </summary>
    public async Task KeepAsync(Guid flowId, FlowContent before, FlowContent after, string replacedBy, DevEchoDbContext db, DateTime now, CancellationToken ct)
    {
        var settings = options.CurrentValue;
        if (settings.MaxFlowVersions <= 0)
        {
            // Switched off: what was kept before goes too.
            await db.FlowVersions.Where(v => v.FlowId == flowId).ExecuteDeleteAsync(ct);
            return;
        }

        var changes = comparer.Compare(before, after);
        if (changes.Count == 0)
        {
            return;
        }

        // Encrypts, in place, what a flow saved before its field was a password still has as plain text.
        AdminApi.ProtectSecrets(before.ToInput(enabled: true), registry, secrets);
        var content = before.ToJson();
        var kept = await db.FlowVersions.Where(v => v.FlowId == flowId)
            .OrderByDescending(v => v.Id)
            .Select(v => new { v.Id, v.Size })
            .ToListAsync(ct);
        var count = 1;
        var size = (long)content.Length;
        foreach (var version in kept)
        {
            size += version.Size;
            if (++count > settings.MaxFlowVersions || (settings.MaxFlowVersionBytes > 0 && size > settings.MaxFlowVersionBytes))
            {
                await db.FlowVersions.Where(v => v.FlowId == flowId && v.Id <= version.Id).ExecuteDeleteAsync(ct);
                break;
            }
        }

        db.FlowVersions.Add(new FlowVersion
        {
            FlowId = flowId,
            ReplacedAt = now,
            ReplacedBy = replacedBy,
            Summary = FlowComparer.Summarize(changes, FlowVersion.MaxSummaryLength),
            Size = content.Length,
            Content = content,
        });
    }
}
