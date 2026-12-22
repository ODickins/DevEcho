using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using DevEcho.Server.Echo;
using DevEcho.Server.Processing;

namespace DevEcho.Server.Debugging;

/// <summary>A branch being stepped through in the debugger.</summary>
public sealed class DebugSession(string id, BranchRun run, EchoExchange exchange, EchoCandidate candidate, bool methodMatched, bool pathMatched)
{
    public string Id => id;
    public BranchRun Run => run;
    public EchoExchange Exchange => exchange;
    public EchoCandidate Candidate => candidate;
    public bool MethodMatched => methodMatched;
    public bool PathMatched => pathMatched;
    public SemaphoreSlim Gate { get; } = new(1, 1);
    public TimeSpan Elapsed { get; set; }
    /// <summary>True when a different flow than the one in the editor answers.</summary>
    public bool OtherFlow { get; set; }
    public bool Edited { get; set; }
    public DateTime LastUsed { get; set; } = DateTime.UtcNow;
}

/// <summary>Open debug sessions, kept in memory. Sessions unused for 30 minutes are dropped.</summary>
public sealed class DebugSessions
{
    private static readonly TimeSpan IdleLimit = TimeSpan.FromMinutes(30);
    private const int MaxSessions = 100;
    private readonly ConcurrentDictionary<string, DebugSession> _sessions = new();

    public DebugSession Add(BranchRun run, EchoExchange exchange, EchoCandidate candidate, bool methodMatched, bool pathMatched)
    {
        Prune();
        var session = new DebugSession(Guid.CreateVersion7().ToString("N"), run, exchange, candidate, methodMatched, pathMatched);
        _sessions[session.Id] = session;
        return session;
    }

    public DebugSession? Get(string id)
    {
        if (!_sessions.TryGetValue(id, out var session))
        {
            return null;
        }

        session.LastUsed = DateTime.UtcNow;
        return session;
    }

    public void Remove(string id)
    {
        if (_sessions.TryRemove(id, out var session))
        {
            End(session);
        }
    }

    /// <summary>
    /// Rolls back a store transaction the session left open, so its lock goes back straight away rather than after
    /// the 60 s takeover. Waits for a step that is still running to finish first.
    /// </summary>
    private static void End(DebugSession session)
    {
        _ = Task.Run(async () =>
        {
            await session.Gate.WaitAsync();
            try
            {
                FlowRunner.Abandon(session.Run);
            }
            finally
            {
                session.Gate.Release();
            }
        });
    }

    private void Prune()
    {
        var cutoff = DateTime.UtcNow - IdleLimit;
        foreach (var (id, session) in _sessions)
        {
            if (session.LastUsed < cutoff && _sessions.TryRemove(id, out _))
            {
                End(session);
            }
        }

        foreach (var oldest in _sessions.Values.OrderBy(s => s.LastUsed).Take(Math.Max(0, _sessions.Count - MaxSessions + 1)).ToList())
        {
            if (_sessions.TryRemove(oldest.Id, out _))
            {
                End(oldest);
            }
        }
    }
}

/// <summary>The state a processor sees, as JSON: vars, response, request, steps and store changes held in a transaction.</summary>
public static class DebugSnapshot
{
    private static JsonObject StoreView(ProcessorContext context)
    {
        var values = new JsonObject();
        foreach (var (name, entries) in context.Store.Snapshot(context.Flow.Id).OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            var byKey = new JsonObject();
            foreach (var (key, data) in entries.OrderBy(kv => kv.Key, StringComparer.Ordinal).Take(200))
            {
                byKey[key] = data.DeepClone();
            }

            values[name] = byKey;
        }

        return new JsonObject
        {
            ["transaction_open"] = context.Store.IsOpen,
            ["held_changes"] = context.Store.PendingChanges,
            ["values"] = values,
        };
    }

    private static JsonObject VarsView(ProcessorContext context)
    {
        var vars = new JsonObject();
        foreach (var (key, value) in context.Variables.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
        {
            vars[key] = ScribanRenderer.ToJsonNode(value);
        }

        return vars;
    }

    private static JsonObject ResponseView(ResponseData response)
    {
        var headers = new JsonObject();
        foreach (var (name, value) in response.Headers)
        {
            headers[name] = value;
        }

        return new JsonObject
        {
            ["status_code"] = response.StatusCode,
            ["headers"] = headers,
            ["content_type"] = response.ContentType,
            ["body"] = response.TextBody,
            ["json"] = ScribanRenderer.ToJsonNode(ScribanRenderer.ParseJson(response.Body)),
        };
    }

    /// <summary>
    /// What a Snapshot step keeps in History: vars, the response so far and, when asked, the store. The request is
    /// left out because History already holds it.
    /// </summary>
    public static JsonObject State(ProcessorContext context, bool includeStore)
    {
        var state = new JsonObject
        {
            ["vars"] = VarsView(context),
            ["response"] = ResponseView(context.Response),
        };
        if (includeStore)
        {
            state["store"] = StoreView(context);
        }

        return state;
    }

    public static JsonObject Capture(BranchRun run)
    {
        var context = run.Context;

        var request = context.Request;
        var requestHeaders = new JsonObject();
        foreach (var (name, value) in request.Headers)
        {
            requestHeaders[name] = value;
        }

        var query = new JsonObject();
        foreach (var (name, values) in request.Query)
        {
            query[name] = values.Length == 1 ? JsonValue.Create(values[0]) : new JsonArray(values.Select(v => (JsonNode?)JsonValue.Create(v)).ToArray());
        }

        var route = new JsonObject();
        foreach (var (name, value) in request.Route)
        {
            route[name] = value;
        }

        return new JsonObject
        {
            ["vars"] = VarsView(context),
            ["response"] = ResponseView(run.Response),
            ["request"] = new JsonObject
            {
                ["id"] = request.Id,
                ["method"] = request.Method,
                ["path"] = request.Path,
                ["query"] = query,
                ["route"] = route,
                ["headers"] = requestHeaders,
                ["body"] = request.Body,
                ["json"] = ScribanRenderer.ToJsonNode(ScribanRenderer.ParseJson(request.Body)),
            },
            ["steps"] = new JsonArray(run.Steps.Select(s => (JsonNode?)new JsonObject
            {
                ["name"] = s.Name,
                ["success"] = s.Success,
                ["duration_ms"] = Math.Round(s.DurationMs, 2),
                ["note"] = s.Note ?? s.Error,
            }).ToArray()),
            ["store"] = StoreView(context),
        };
    }
}
