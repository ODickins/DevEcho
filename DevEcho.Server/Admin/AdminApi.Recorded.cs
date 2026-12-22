using DevEcho.Server.Data;
using DevEcho.Server.Expectations;
using DevEcho.Server.Processing;
using Microsoft.EntityFrameworkCore;

namespace DevEcho.Server.Admin;

/// <summary>What Capture upload and Expectations steps recorded: kept files, and call counts tests can check.</summary>
public static partial class AdminApi
{
    private const int MaxUploadsListed = 200;

    private static void MapRecorded(RouteGroupBuilder api)
    {
        var uploads = api.MapGroup("/uploads");

        // Newest first, without the file bytes.
        uploads.MapGet("/", async (string? bucket, Guid? flowId, DevEchoDbContext db, CancellationToken ct) =>
        {
            var query = db.CapturedUploads.AsNoTracking();
            if (!string.IsNullOrWhiteSpace(bucket))
            {
                var name = bucket.Trim();
                query = query.Where(u => u.Bucket == name);
            }

            if (flowId is { } id)
            {
                query = query.Where(u => u.FlowId == id);
            }

            return await query
                .OrderByDescending(u => u.CapturedAt).ThenByDescending(u => u.Id)
                .Take(MaxUploadsListed)
                .Select(u => new CapturedUploadDto(u.Id, u.CapturedAt, u.Bucket, u.FlowId, u.FlowName, u.RequestId, u.FieldName, u.FileName, u.ContentType, u.Size))
                .ToListAsync(ct);
        });

        uploads.MapGet("/{id:guid}/content", async (Guid id, bool? inline, DevEchoDbContext db, CancellationToken ct) =>
        {
            var upload = await db.CapturedUploads.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id, ct);
            if (upload is null)
            {
                return Results.NotFound();
            }

            // The sender chose the content type, so only harmless types open in the tab; HTML, SVG and the rest download.
            return inline == true && AdminGuard.IsSafeInline(upload.ContentType)
                ? Results.File(upload.Data, upload.ContentType, null)
                : Results.File(upload.Data, AdminGuard.IsSafeInline(upload.ContentType) ? upload.ContentType : "application/octet-stream", upload.FileName);
        });

        uploads.MapDelete("/{id:guid}", async (Guid id, DevEchoDbContext db, CancellationToken ct) =>
            await db.CapturedUploads.Where(u => u.Id == id).ExecuteDeleteAsync(ct) == 0 ? Results.NotFound() : Results.NoContent());

        // Clears one "Keep in" name, or every kept file when none is given.
        uploads.MapDelete("/", async (string? bucket, DevEchoDbContext db, CancellationToken ct) =>
        {
            var query = db.CapturedUploads.AsQueryable();
            if (!string.IsNullOrWhiteSpace(bucket))
            {
                var name = bucket.Trim();
                query = query.Where(u => u.Bucket == name);
            }

            return Results.Ok(new { deleted = await query.ExecuteDeleteAsync(ct) });
        });

        var expectations = api.MapGroup("/expectations");
        expectations.MapGet("/", (ExpectationLog log) =>
            log.List().Select(e => new ExpectationSummaryDto(e.Name, e.Count, e.Last)));

        expectations.MapGet("/{name}", (string name, string? value, ExpectationLog log) =>
        {
            var (count, calls) = log.Get(name, value);
            return new ExpectationDto(name, value, count, calls.Reverse().Select(ToDto).ToList());
        });

        // For tests: 200 when the count matches, 417 Expectation Failed (with the calls seen) when it doesn't.
        expectations.MapGet("/{name}/verify", (string name, long? times, long? atLeast, long? atMost, string? value, ExpectationLog log) =>
        {
            if (times is null && atLeast is null && atMost is null)
            {
                atLeast = 1;
            }

            var (count, calls) = log.Get(name, value);
            var wanted = string.Join(" and ", new[]
            {
                times is { } t ? $"exactly {t}" : null,
                atLeast is { } least ? $"at least {least}" : null,
                atMost is { } most ? $"at most {most}" : null,
            }.Where(w => w is not null));
            var ok = (times is null || count == times) && (atLeast is null || count >= atLeast) && (atMost is null || count <= atMost);
            var subject = value is null ? name : $"{name} with value {value}";
            var result = new ExpectationVerifyDto(ok, name, value, count, wanted,
                ok ? $"{subject} was called {count} time(s), as expected ({wanted})." : $"Expected {subject} to be called {wanted} time(s), but it was called {count}.",
                calls.Reverse().Take(20).Select(ToDto).ToList());
            return ok ? Results.Ok(result) : Results.Json(result, statusCode: StatusCodes.Status417ExpectationFailed);
        });

        expectations.MapDelete("/{name}", (string name, ExpectationLog log) => Results.Ok(new { reset = log.Reset(name) }));
        expectations.MapDelete("/", (ExpectationLog log) => Results.Ok(new { reset = log.ResetAll() }));

        // For tests: what steps remember in memory between requests (sequence positions, rate limits, idempotency keys,
        // jobs, "every Nth" counts, cold starts) starts again. Stores, history and the inbox have their own DELETEs.
        api.MapPost("/steps/reset", (ProcessorRegistry registry) =>
        {
            var steps = registry.All.OfType<IResettableStep>().ToList();
            steps.ForEach(step => step.Reset());
            return Results.Ok(new { reset = steps.Cast<IProcessor>().Select(p => p.Type).Order(StringComparer.Ordinal) });
        });
    }

    private static RecordedCallDto ToDto(RecordedCall c) => new(c.At, c.Method, c.Path, c.Query, c.RequestId, c.FlowId, c.FlowName, c.Value);
}

public sealed record CapturedUploadDto(
    Guid Id, DateTime CapturedAt, string Bucket, Guid? FlowId, string? FlowName, string RequestId,
    string? FieldName, string FileName, string ContentType, long Size);

public sealed record ExpectationSummaryDto(string Name, long Count, DateTime? LastCall);

public sealed record RecordedCallDto(DateTime At, string Method, string Path, string? Query, string RequestId, Guid FlowId, string FlowName, string? Value);

public sealed record ExpectationDto(string Name, string? Value, long Count, IReadOnlyList<RecordedCallDto> Calls);

public sealed record ExpectationVerifyDto(bool Ok, string Name, string? Value, long Count, string Expected, string Message, IReadOnlyList<RecordedCallDto> Calls);
