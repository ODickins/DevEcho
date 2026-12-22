using System.Text;
using System.Text.Json.Nodes;
using DevEcho.Server.Data;
using DevEcho.Server.Flows;
using DevEcho.Server.Processing;
using DevEcho.Server.Processing.Processors;
using Microsoft.EntityFrameworkCore;

namespace DevEcho.Server.Calls;

/// <summary>Saves real upstream replies (from a Proxy processor) as draft branches to review and keep.</summary>
public sealed class ProxyRecorder(IDbContextFactory<DevEchoDbContext> factory, FlowCache cache, ILogger<ProxyRecorder> logger)
{
    private const int MaxDraftsPerFlow = 50;
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Returns a short note for the trace, or null when nothing was recorded.</summary>
    public async Task<string?> RecordAsync(ProcessorContext context, int status, string? contentType, byte[] body, CancellationToken cancellationToken)
    {
        if (context.Flow.Id == Guid.Empty)
        {
            return null;
        }

        if (body.Length > 0 && !ResponseData.IsText(contentType))
        {
            return "not recorded (binary reply)";
        }

        if (context.Flow.Id == Guid.Empty)
        {
            return "not recorded (save the flow first)";
        }

        var request = context.Request;
        var name = $"Recorded {request.Method} {request.Path}{request.QueryString} → {status}";
        if (name.Length > 200)
        {
            name = name[..199] + "…";
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var db = await factory.CreateDbContextAsync(cancellationToken);
            var branches = await db.FlowBranches.Where(b => b.FlowId == context.Flow.Id).ToListAsync(cancellationToken);
            if (branches.Any(b => b.Name == name))
            {
                return "already recorded";
            }

            if (branches.Count(b => b.IsDraft) >= MaxDraftsPerFlow)
            {
                return $"not recorded (this flow already has {MaxDraftsPerFlow} drafts)";
            }

            // Goes just before the Catch-all; nothing else moves.
            var catchAll = branches.FirstOrDefault(b => b.IsCatchAll);
            var order = branches.Where(b => !b.IsCatchAll).Select(b => b.Order).DefaultIfEmpty(-1).Max() + 1;
            if (catchAll is not null && catchAll.Order <= order)
            {
                catchAll.Order = order + 1;
            }

            var text = Encoding.UTF8.GetString(body);
            var branchId = Guid.CreateVersion7();
            var condition = new BranchCondition
            {
                Source = ConditionSources.Template,
                Value = $"{{{{ request.method == {Quote(request.Method)} && request.path == {Quote(request.Path)} && request.query_string == {Quote(request.QueryString)} }}}}",
            };
            var setup = new JsonObject
            {
                ["statusCode"] = status.ToString(),
                ["headers"] = new JsonArray(contentType is null
                    ? []
                    : [new JsonObject { ["name"] = "Content-Type", ["value"] = contentType }]),
            };
            db.FlowBranches.Add(new FlowBranch
            {
                Id = branchId,
                FlowId = context.Flow.Id,
                Order = order,
                Name = name,
                Enabled = false,
                IsDraft = true,
                Conditions = ConditionEvaluator.Serialize([condition]),
                Processors =
                [
                    new FlowProcessor { Id = Guid.CreateVersion7(), BranchId = branchId, Order = 0, Type = ResponseSetupProcessor.TypeName, Settings = setup.ToJsonString() },
                    new FlowProcessor
                    {
                        Id = Guid.CreateVersion7(), BranchId = branchId, Order = 1, Type = ScribanBodyProcessor.TypeName,
                        Settings = new JsonObject { ["template"] = Literal(text), ["contentType"] = "" }.ToJsonString(),
                    },
                ],
            });
            await db.SaveChangesAsync(cancellationToken);
            cache.Invalidate();
            return "saved as a draft branch";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Could not record a proxied reply for flow {Flow}", context.Flow.Name);
            return "not recorded (error)";
        }
        finally
        {
            _gate.Release();
        }
    }

    private static string Quote(string value) => "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    /// <summary>Wraps text in a Scriban raw block when it holds template syntax, so it renders exactly as recorded.</summary>
    private static string Literal(string text) =>
        text.Contains("{{", StringComparison.Ordinal) || text.Contains("}}", StringComparison.Ordinal)
            ? "{%{" + text + "}%}"
            : text;
}
