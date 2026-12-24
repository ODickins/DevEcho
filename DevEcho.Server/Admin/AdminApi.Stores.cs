using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using DevEcho.Server.Data;
using DevEcho.Server.State;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace DevEcho.Server.Admin;

public static partial class AdminApi
{
    /// <summary>Largest entry value the admin API takes.</summary>
    private const int MaxStoreEntryBytes = 4 * 1024 * 1024;

    /// <summary>How deep a value can nest. Plenty for a mock, and well within what every reader of the store takes.</summary>
    private const int MaxStoreEntryDepth = 32;

    // As in the StoreEntries table.
    private const int MaxStoreNameLength = 200;
    private const int MaxStoreKeyLength = 1000;

    /// <summary>How much of each value a list shows; the whole value comes from /entry.</summary>
    private const int StorePreviewLength = 300;

    /// <summary>For answers that hold whole values: as deep as the store allows, and the list around them.</summary>
    private static readonly JsonSerializerOptions DeepJson = new(JsonSerializerDefaults.Web) { MaxDepth = StateStore.MaxValueDepth + 8 };

    private static readonly TimeSpan MaxForgetAfter = TimeSpan.FromDays(3650);

    private static void MapStores(RouteGroupBuilder stores)
    {
        // Current values, optionally for one store.
        stores.MapGet("/", (string? name, StateStore store) =>
            Results.Json(store.List(string.IsNullOrWhiteSpace(name) ? null : name.Trim()), DeepJson));

        // Resets a store. With scope, exactly the one store of that name and scope. Without, the name in all scopes,
        // or every store when no name is given.
        stores.MapDelete("/", async (string? name, string? scope, StateStore store, CancellationToken ct) =>
        {
            if (scope is not null)
            {
                // A store can have an empty name (store.set "" ...), so a missing one mustn't quietly mean "all of them".
                return name is null
                    ? ValidationProblem(new Dictionary<string, string[]> { ["name"] = ["Say which store to clear."] })
                    : await UnlessLocked(async () => Results.Ok(new { deleted = await store.ClearAsync(scope, name, ct) }));
            }

            return await UnlessLocked(async () =>
                Results.Ok(new { deleted = await store.ClearAsync(null, string.IsNullOrWhiteSpace(name) ? null : name.Trim(), ct) }));
        });

        // Every store with something in it, without the values.
        stores.MapGet("/overview", async (StateStore store, DevEchoDbContext db, CancellationToken ct) =>
        {
            var summaries = store.Summaries();
            var flowIds = summaries.Select(s => Guid.TryParse(s.Scope, out var id) ? id : Guid.Empty).Where(id => id != Guid.Empty).Distinct().ToList();
            var names = flowIds.Count == 0
                ? []
                : await db.Flows.Where(f => flowIds.Contains(f.Id)).ToDictionaryAsync(f => f.Id.ToString(), f => f.Name, ct);
            return new StoreOverviewDto(store.IsLocked,
                summaries.Select(s => new StoreSummaryDto(s.Scope, s.StoreName, names.GetValueOrDefault(s.Scope), s.Count, s.UpdatedAt)).ToList());
        });

        stores.MapGet("/entries", (string scope, string name, string? search, string? afterKey, int? page, int? take, StateStore store) =>
        {
            var found = store.Page(scope, name, search, afterKey, page, Math.Clamp(take ?? 50, 1, 200));
            return new StoreEntryPageDto(
                found.Items.Select(e => new StoreEntryRowDto(e.Key, Preview(e.Json), e.Json.Length, e.UpdatedAt, e.ExpiresAt)).ToList(),
                found.Total, found.NextAfterKey, found.Page);
        });

        // Names and keys can hold any character, slashes included, so they travel in the query instead of the path.
        stores.MapGet("/entry", (string scope, string name, string key, StateStore store) =>
            store.Find(scope, name, key) is { } entry ? Results.Ok(entry) : EntryNotFound());

        stores.MapPost("/entry", (StoreEntryInput input, StateStore store, DevEchoDbContext db, CancellationToken ct) =>
                SaveEntryAsync(input with { StoreName = input.StoreName?.Trim(), Key = input.Key?.Trim() }, isNew: true, store, db, ct))
            .WithMetadata(new RequestSizeLimitAttribute(MaxStoreEntryBytes));

        // Adds the entry when it isn't there, unless ifUpdatedAt says it should be.
        stores.MapPut("/entry", (StoreEntryInput input, StateStore store, DevEchoDbContext db, CancellationToken ct) =>
                SaveEntryAsync(input, isNew: false, store, db, ct))
            .WithMetadata(new RequestSizeLimitAttribute(MaxStoreEntryBytes));

        stores.MapDelete("/entry", (string scope, string name, string key, StateStore store, CancellationToken ct) =>
            UnlessLocked(async () => await store.RemoveAsync(scope, name, key, ct) ? Results.NoContent() : EntryNotFound()));
    }

    private static async Task<IResult> SaveEntryAsync(StoreEntryInput input, bool isNew, StateStore store, DevEchoDbContext db, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        var scope = await ResolveScopeAsync(input.Scope, db, ct);
        if (scope is null)
        {
            errors["scope"] = ["Pick all flows (*) or a flow that exists."];
        }

        CheckName(errors, "storeName", input.StoreName, "Name the store.", MaxStoreNameLength, isNew);
        CheckName(errors, "key", input.Key, "Enter a key.", MaxStoreKeyLength, isNew);
        if (isNew && input.StoreName == "set")
        {
            errors["storeName"] = ["Templates use store.set to write values, so a store can't be called set."];
        }

        var data = ParseEntry(input.Data, out var problem);
        if (problem is not null)
        {
            errors["data"] = [problem];
        }

        // Left out keeps the current expiry; empty means never.
        TimeSpan? ttl = null;
        if (!string.IsNullOrWhiteSpace(input.ForgetAfter))
        {
            if (TimeSpan.TryParse(input.ForgetAfter, CultureInfo.InvariantCulture, out var parsed) && parsed > TimeSpan.Zero && parsed <= MaxForgetAfter)
            {
                ttl = parsed;
            }
            else
            {
                errors["forgetAfter"] = ["Use a time such as 01:00:00 (an hour) or 7.00:00:00 (7 days), up to 10 years, or leave it empty for never."];
            }
        }

        if (errors.Count > 0)
        {
            return ValidationProblem(errors);
        }

        return await UnlessLocked(async () =>
        {
            var result = await store.ReplaceAsync(scope!, input.StoreName!, input.Key!, data!, ttl,
                clearExpiry: input.ForgetAfter is not null && ttl is null, new ExpectedEntry(isNew, input.IfUpdatedAt?.UtcDateTime), ct);
            return result.Outcome switch
            {
                StoreEditOutcome.Saved => Results.Ok(result.Current),
                StoreEditOutcome.AlreadyExists => EntryConflict("This store already has that key. Edit it instead, or pick another key.", result.Current),
                StoreEditOutcome.Gone => EntryConflict("This entry was deleted or expired since you opened it.", null),
                _ => EntryConflict("This entry changed since you opened it.", result.Current),
            };
        });
    }

    /// <summary>The scope as the store keeps it ("*" or a flow's id), or null when it's neither.</summary>
    private static async Task<string?> ResolveScopeAsync(string? scope, DevEchoDbContext db, CancellationToken ct)
    {
        if (scope is null or StoreEntry.AllFlows)
        {
            return StoreEntry.AllFlows;
        }

        return Guid.TryParse(scope, out var flowId) && await db.Flows.AnyAsync(f => f.Id == flowId, ct) ? flowId.ToString() : null;
    }

    private static void CheckName(Dictionary<string, string[]> errors, string field, string? value, string missing, int maxLength, bool isNew)
    {
        // Templates can write odd names (even empty ones), so only new entries need a proper one.
        if (value is null || (isNew && value.Length == 0))
        {
            errors[field] = [missing];
        }
        else if (value.Length > maxLength)
        {
            errors[field] = [$"Use at most {maxLength} characters."];
        }
    }

    /// <summary>Reads an entry's value strictly: an object, not too deep, and no field twice (which would fail later, when a template reads it).</summary>
    private static JsonObject? ParseEntry(JsonElement? data, out string? problem)
    {
        problem = null;
        if (data is not { ValueKind: JsonValueKind.Object } element)
        {
            problem = "The value must be a JSON object, such as { \"count\": 1 }.";
            return null;
        }

        try
        {
            var value = (JsonObject)JsonNode.Parse(element.GetRawText(),
                documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false, MaxDepth = MaxStoreEntryDepth })!;
            value.ToJsonString(); // Half an emoji (\ud800 on its own) parses, but can't be written back.
            return value;
        }
        catch (InvalidOperationException)
        {
            problem = "The value has text that isn't valid Unicode, such as \\ud800 on its own.";
            return null;
        }
        catch (JsonException)
        {
            problem = $"The value has the same field twice, or nests more than {MaxStoreEntryDepth} levels deep.";
            return null;
        }
    }

    private static string Preview(string json)
    {
        if (json.Length <= StorePreviewLength)
        {
            return json;
        }

        // Not through the middle of an emoji.
        var end = char.IsHighSurrogate(json[StorePreviewLength - 1]) ? StorePreviewLength - 1 : StorePreviewLength;
        return json[..end] + "…";
    }

    private static async Task<IResult> UnlessLocked(Func<Task<IResult>> change)
    {
        try
        {
            return await change();
        }
        catch (StoreLockedException)
        {
            return Results.Json(new { errorMessage = "A request or a paused debug run has a store transaction open, so nothing changed. Try again in a moment." },
                statusCode: StatusCodes.Status423Locked);
        }
    }

    private static IResult EntryNotFound() =>
        Results.NotFound(new { errorMessage = "This entry isn't in the store any more. It was deleted, or it expired." });

    private static IResult EntryConflict(string message, StoreEntryText? current) => Results.Conflict(new { errorMessage = message, current });
}

/// <param name="Locked">True while a transaction is open, so changes wait for it.</param>
public sealed record StoreOverviewDto(bool Locked, IReadOnlyList<StoreSummaryDto> Stores);

/// <param name="Scope">"*" for a store all flows share, else the id of the flow it belongs to.</param>
/// <param name="FlowName">The flow it belongs to; null for a shared store, or when the flow is gone.</param>
public sealed record StoreSummaryDto(string Scope, string StoreName, string? FlowName, int Count, DateTime UpdatedAt);

/// <param name="Preview">The start of the value's JSON.</param>
/// <param name="Size">The value's length in characters.</param>
public sealed record StoreEntryRowDto(string Key, string Preview, int Size, DateTime UpdatedAt, DateTime? ExpiresAt);

/// <param name="Page">The page these are from, when a page number was asked for: the last one when that is past the end.</param>
public sealed record StoreEntryPageDto(IReadOnlyList<StoreEntryRowDto> Items, int Total, string? NextAfterKey, int? Page = null);

/// <param name="Scope">"*" (the default) or a flow's id.</param>
/// <param name="Data">The entry's fields; replaces everything there.</param>
/// <param name="ForgetAfter">How long to keep it, such as "01:00:00". Empty keeps it forever; left out keeps the current expiry.</param>
/// <param name="IfUpdatedAt">Only save if the entry was last updated at this time, i.e. nothing changed it since.</param>
public sealed record StoreEntryInput(string? Scope, string? StoreName, string? Key, JsonElement? Data, string? ForgetAfter = null, DateTimeOffset? IfUpdatedAt = null);
