using System.Text.Json;
using DevEcho.Server.Calls;
using DevEcho.Server.Data;
using DevEcho.Server.Flows;
using DevEcho.Server.Processing;
using DevEcho.Server.Processing.Validation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace DevEcho.Server.Admin;

/// <summary>"New from template": lists the ready-made flows in the templates folder and creates a flow from one.</summary>
public static partial class AdminApi
{
    private static void MapTemplates(RouteGroupBuilder templates, ReservedPaths paths)
    {
        templates.MapGet("/", async (IOptions<DevEchoOptions> options, IHostEnvironment environment, CancellationToken ct) =>
        {
            var folder = options.Value.ResolveTemplatesPath(environment.ContentRootPath);
            var list = new List<FlowTemplateDto>();
            foreach (var file in FlowTemplates.List(folder))
            {
                List<FlowInput> flows;
                try
                {
                    flows = await FlowTemplates.ReadAsync(file.FilePath, TransferJson, ct);
                }
                catch (Exception ex) when (ex is JsonException or NotSupportedException or IOException)
                {
                    continue; // A broken file is left out; the template tests catch it before release.
                }

                if (flows is not [var flow, ..])
                {
                    continue;
                }

                var (category, categoryLabel, service) = FlowTemplates.Describe(file.Id);
                list.Add(new FlowTemplateDto(file.Id, category, categoryLabel, service, flow.Name ?? file.Id, flow.Description,
                    NormalizeMethod(flow.Method), "/" + (flow.PathTemplate ?? string.Empty).Trim().TrimStart('/')));
            }

            return Results.Ok(list);
        });

        // Creates the template's flow. A flow already on the same method and path gets a 409 naming it, unless keepBoth.
        templates.MapPost("/create", async (FlowTemplateCreateInput input, IOptions<DevEchoOptions> options, IHostEnvironment environment,
            DevEchoDbContext db, ProcessorRegistry registry, FlowValidator validator, SecretProtector secrets, FlowCache cache, TimeProvider time, CancellationToken ct) =>
        {
            var folder = options.Value.ResolveTemplatesPath(environment.ContentRootPath);
            if (FlowTemplates.Find(folder, input.Id) is not { } file)
            {
                return Results.NotFound(new { errorMessage = $"There's no template \"{input.Id}\"." });
            }

            var flows = await FlowTemplates.ReadAsync(file.FilePath, TransferJson, ct);
            if (flows is not [var flowInput, ..])
            {
                return Results.BadRequest(new { errorMessage = $"Template \"{file.Id}\" has no flow." });
            }

            if (Validate(flowInput, validator, paths) is { } problem)
            {
                return problem;
            }

            var method = NormalizeMethod(flowInput.Method);
            var path = "/" + flowInput.PathTemplate!.Trim().TrimStart('/');
            if (!input.KeepBoth)
            {
                var key = RouteKey(method, path);
                var existing = (await db.Flows.AsNoTracking().Select(f => new { f.Id, f.Name, f.Method, f.PathTemplate }).ToListAsync(ct))
                    .FirstOrDefault(f => RouteKey(f.Method, f.PathTemplate) == key);
                if (existing is not null)
                {
                    return Results.Conflict(new
                    {
                        errorMessage = $"\"{existing.Name}\" already answers {method} {path}.",
                        flowId = existing.Id,
                    });
                }
            }

            var protectedInput = ProtectSecrets(flowInput, registry, secrets);
            var now = time.GetUtcNow().UtcDateTime;
            var flow = new Flow { Id = Guid.CreateVersion7(), CreatedAt = now };
            Apply(flow, protectedInput, now);
            await SetGroupAsync(flow, protectedInput, db, now, ct);
            db.Flows.Add(flow);
            await db.SaveChangesAsync(ct);
            cache.Invalidate();
            return Results.Created($"{paths.AdminPath}/api/flows/{flow.Id}", ToDto(flow));
        });
    }
}

/// <param name="Id">The file's path in the templates folder without ".json", e.g. "email/sendgrid".</param>
/// <param name="Category">The first folder, e.g. "email"; <paramref name="CategoryLabel"/> is how the UI names it.</param>
/// <param name="Service">The service folder for services with several templates (e.g. "stripe"), otherwise the file name.</param>
public sealed record FlowTemplateDto(string Id, string Category, string CategoryLabel, string Service, string Name, string? Description, string Method, string Path);

/// <param name="KeepBoth">Create the flow even when another flow already answers the same method and path.</param>
public sealed record FlowTemplateCreateInput(string? Id, bool KeepBoth = false);
