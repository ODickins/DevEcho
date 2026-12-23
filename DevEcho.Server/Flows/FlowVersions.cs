using System.Text.Json.Nodes;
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

        await HideNewSecretsAsync(flowId, before, after, db, ct);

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

    /// <summary>
    /// A header that is marked secret now was plain text until this save, so it is in the versions from before. Marks and encrypts
    /// it there too, including in <paramref name="before"/>, which is about to become one.
    /// </summary>
    private async Task HideNewSecretsAsync(Guid flowId, FlowContent before, FlowContent after, DevEchoDbContext db, CancellationToken ct)
    {
        var marked = Headers(after).Where(h => SecretFields.IsSecret(h.Row)).Select(h => h.Id).ToHashSet();
        marked.ExceptWith(Headers(before).Where(h => SecretFields.IsSecret(h.Row)).Select(h => h.Id));
        if (marked.Count == 0)
        {
            return;
        }

        Hide(before);
        foreach (var version in await db.FlowVersions.Where(v => v.FlowId == flowId).Select(v => new { v.Id, v.Content }).ToListAsync(ct))
        {
            var content = FlowContent.Parse(version.Content);
            if (Hide(content))
            {
                var json = content.ToJson();
                await db.FlowVersions.Where(v => v.Id == version.Id)
                    .ExecuteUpdateAsync(set => set.SetProperty(v => v.Content, json).SetProperty(v => v.Size, json.Length), ct);
            }
        }

        bool Hide(FlowContent content)
        {
            // A template can't be a secret: those are used as written.
            var plain = Headers(content)
                .Where(h => marked.Contains(h.Id) && !SecretFields.IsSecret(h.Row) && !Processing.Validation.ValueChecks.IsTemplate(Text(h.Row, "value")))
                .ToList();
            plain.ForEach(h => h.Row["secret"] = true);
            AdminApi.ProtectSecrets(content.ToInput(enabled: true), registry, secrets);
            return plain.Count > 0;
        }
    }

    /// <summary>Every header row that can be secret, with what it is: the same header in the same kind of step has the same id.</summary>
    private IEnumerable<(string Id, JsonObject Row)> Headers(FlowContent content) =>
        from step in content.Branches.SelectMany(b => b.Processors ?? [])
        where step.Settings is not null && registry.TryGet(step.Type, out _)
        from field in Fields(step.Type)
        where field.CanBeSecret
        from row in (step.Settings![field.Key] as JsonArray ?? []).OfType<JsonObject>()
        select ($"{step.Type} {field.Key} {Text(row, "name")?.Trim().ToLowerInvariant()}", row);

    private IReadOnlyList<ProcessorField> Fields(string type) => registry.TryGet(type, out var processor) ? processor.Fields : [];

    private static string? Text(JsonObject row, string key) => Processing.Validation.SettingsScope.AsText(row[key]);
}
