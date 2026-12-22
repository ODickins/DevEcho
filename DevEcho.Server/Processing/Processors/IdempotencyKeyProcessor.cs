using System.Collections.Concurrent;
using System.Security.Cryptography;
using Scriban.Runtime;

namespace DevEcho.Server.Processing.Processors;

public sealed class IdempotencyKeySettings
{
    public string HeaderName { get; set; } = "Idempotency-Key";
    public string WhenMissing { get; set; } = "continue";
    public string OnRepeat { get; set; } = "replay";
    public bool CheckBody { get; set; } = true;
    public int RememberMinutes { get; set; } = 1440;
}

/// <summary>A response kept for one idempotency key.</summary>
public sealed class IdempotentEntry
{
    public required string BodyHash { get; init; }
    public required DateTimeOffset ExpiresAt { get; init; }
    public bool Finished { get; set; }
    public int StatusCode { get; set; }
    public Dictionary<string, string> Headers { get; set; } = [];
    public List<string> Cookies { get; set; } = [];
    public string? ContentType { get; set; }
    public byte[] Body { get; set; } = [];
}

/// <summary>Idempotency keys seen by Idempotency key steps, in memory.</summary>
public sealed class IdempotencyCache(TimeProvider time)
{
    private const int MaxEntries = 20_000;
    private readonly ConcurrentDictionary<string, IdempotentEntry> _entries = new(StringComparer.Ordinal);

    /// <summary>Claims a key; returns the existing entry instead when someone already has it.</summary>
    public IdempotentEntry? TryClaim(string key, IdempotentEntry fresh)
    {
        var now = time.GetUtcNow();
        if (_entries.Count >= MaxEntries)
        {
            foreach (var (k, e) in _entries)
            {
                if (e.ExpiresAt <= now)
                {
                    _entries.TryRemove(k, out _);
                }
            }
        }

        while (true)
        {
            if (_entries.TryAdd(key, fresh))
            {
                return null;
            }

            if (_entries.TryGetValue(key, out var existing))
            {
                if (existing.ExpiresAt > now)
                {
                    return existing;
                }

                _entries.TryRemove(new KeyValuePair<string, IdempotentEntry>(key, existing));
            }
        }
    }

    public void Forget(string key, IdempotentEntry entry) => _entries.TryRemove(new KeyValuePair<string, IdempotentEntry>(key, entry));

    public void Clear() => _entries.Clear();

    public bool Contains(string key) => _entries.TryGetValue(key, out var e) && e.ExpiresAt > time.GetUtcNow();
}

/// <summary>Replays the first response for a repeated Idempotency-Key, or rejects the repeat with 409.</summary>
public sealed class IdempotencyKeyProcessor(IdempotencyCache cache, TimeProvider time) : Processor<IdempotencyKeySettings>, IResettableStep
{
    public const string TypeName = "idempotency-key";

    public override string Type => TypeName;
    public override string Name => "Idempotency key";
    public override string Category => ProcessorCategories.Checks;
    public override string Description => "Replays the first response for a repeated Idempotency-Key header, or rejects the repeat with a conflict.";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        Field.Text("headerName", "Header", "Idempotency-Key") with { Required = true },
        Field.Select("onRepeat", "When a key comes again", ["replay=Send the first response again", "reject=Answer 409 Conflict"]),
        Field.Select("whenMissing", "When there's no key", ["continue=Carry on as normal", "reject=Answer 400 Bad Request"]),
        Field.Switch("checkBody", "Check the body matches", true, "On: the same key with a different body gets 422, like Stripe."),
        Field.Number("rememberMinutes", "Remember keys for (minutes)", 1440, 1, 10080),
    ];

    /// <summary>Forgets every key, so the next request with one counts as the first.</summary>
    public void Reset() => cache.Clear();

    protected override Task ExecuteAsync(ProcessorContext context, IdempotencyKeySettings settings, CancellationToken cancellationToken)
    {
        var header = settings.HeaderName.Trim();
        context.Request.Headers.TryGetValue(header.ToLowerInvariant(), out var value);
        var key = value?.Trim();
        if (string.IsNullOrEmpty(key))
        {
            if (settings.WhenMissing == "reject")
            {
                Answer(context, StatusCodes.Status400BadRequest, $"Send an {header} header with this request.");
                context.Stop($"No {header} header");
                return Task.CompletedTask;
            }

            context.Variables["idempotency"] = new ScriptObject { ["key"] = null, ["replayed"] = false };
            context.StepNote = $"No {header} header; carried on";
            return Task.CompletedTask;
        }

        if (key.Length > 255)
        {
            Answer(context, StatusCodes.Status400BadRequest, $"{header} is longer than 255 characters.");
            context.Stop($"{header} too long");
            return Task.CompletedTask;
        }

        var hash = Convert.ToHexString(SHA256.HashData(context.Request.BodyBytes));
        // The kept response is the answering flow's, so flows that share this step through Call flow never get each other's.
        var cacheKey = $"{context.AnsweringFlow.Id:N}|{key}";
        context.Variables["idempotency"] = new ScriptObject { ["key"] = key, ["replayed"] = false };

        if (context.Mode == RunMode.Preview)
        {
            context.StepNote = cache.Contains(cacheKey) ? $"Key {key} was seen before" : $"Key {key} is new";
            return Task.CompletedTask;
        }

        var fresh = new IdempotentEntry { BodyHash = hash, ExpiresAt = time.GetUtcNow().AddMinutes(Math.Clamp(settings.RememberMinutes, 1, 10080)) };
        var existing = cache.TryClaim(cacheKey, fresh);
        if (existing is null)
        {
            context.OnCompleted.Add((response, failed) =>
            {
                if (failed)
                {
                    cache.Forget(cacheKey, fresh); // A failed answer isn't kept, so a retry runs again.
                    return;
                }

                fresh.StatusCode = response.StatusCode;
                fresh.Headers = new Dictionary<string, string>(response.Headers, StringComparer.OrdinalIgnoreCase);
                fresh.Cookies = [.. response.Cookies];
                fresh.ContentType = response.ContentType;
                fresh.Body = response.GetBodyBytes();
                fresh.Finished = true;
            });
            context.StepNote = $"New key {key}; we'll keep this response";
            return Task.CompletedTask;
        }

        if (settings.CheckBody && existing.BodyHash != hash)
        {
            Answer(context, StatusCodes.Status422UnprocessableEntity, $"{header} {key} was already used with a different body.");
            context.Stop($"Key {key} reused with a different body");
            return Task.CompletedTask;
        }

        if (settings.OnRepeat == "reject")
        {
            Answer(context, StatusCodes.Status409Conflict, $"{header} {key} was already used.");
            context.Stop($"Key {key} already used");
            return Task.CompletedTask;
        }

        if (!existing.Finished)
        {
            Answer(context, StatusCodes.Status409Conflict, $"A request with {header} {key} is still being handled. Try again shortly.");
            context.Stop($"Key {key} still in progress");
            return Task.CompletedTask;
        }

        var reply = context.Response;
        reply.StatusCode = existing.StatusCode;
        reply.Headers.Clear();
        foreach (var (name, headerValue) in existing.Headers)
        {
            reply.Headers[name] = headerValue;
        }

        reply.Cookies.Clear();
        reply.Cookies.AddRange(existing.Cookies);
        reply.Headers["Idempotent-Replayed"] = "true";
        reply.ContentType = existing.ContentType;
        reply.SetBody(existing.Body, existing.ContentType);
        context.Variables["idempotency"] = new ScriptObject { ["key"] = key, ["replayed"] = true };
        context.Stop($"Replayed the first response for key {key}");
        return Task.CompletedTask;
    }

    private static void Answer(ProcessorContext context, int status, string message)
    {
        context.Response.StatusCode = status;
        context.Response.ContentType = "application/json; charset=utf-8";
        context.Response.SetBody(ScribanRenderer.ToJson(new ScriptObject { ["errorMessage"] = message }));
    }
}
