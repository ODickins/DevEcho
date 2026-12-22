using DevEcho.Server.Data;
using Microsoft.AspNetCore.Routing.Template;
using Microsoft.EntityFrameworkCore;

namespace DevEcho.Server.Flows;

public sealed record CompiledBranch(FlowBranch Branch, IReadOnlyList<BranchCondition> Conditions);

public sealed record CompiledFlow(Flow Flow, TemplateMatcher Matcher, int ParameterCount, IReadOnlyList<CompiledBranch> Branches);

/// <summary>Every flow as it was at one moment, switched off ones too, for Call flow steps. A run keeps the one it started with.</summary>
/// <param name="draft">A flow from the editor (Test and Debug) that takes the place of its saved version.</param>
public sealed class FlowLookup(IReadOnlyDictionary<Guid, Lazy<CompiledFlow?>> flows, CompiledFlow? draft = null)
{
    public static readonly FlowLookup Empty = new(new Dictionary<Guid, Lazy<CompiledFlow?>>());

    /// <summary>Null when we don't have the flow, or can't read it.</summary>
    public CompiledFlow? Find(Guid id) => draft?.Flow.Id == id ? draft : flows.GetValueOrDefault(id)?.Value;
}

public sealed record FlowMatch(CompiledFlow Flow, IReadOnlyDictionary<string, string?> RouteValues);

/// <summary>
/// Keeps the flows in memory: the enabled ones (in groups that are on) compiled into route matchers. The admin API calls
/// <see cref="Invalidate"/> after every change so the next request reloads them.
/// </summary>
public sealed class FlowCache(IDbContextFactory<DevEchoDbContext> dbFactory, ILogger<FlowCache>? logger = null)
{
    private sealed record Snapshot(long Version, IReadOnlyList<CompiledFlow> Flows, IReadOnlyList<Flow> All, IReadOnlyDictionary<Guid, Lazy<CompiledFlow?>> ById);

    private readonly SemaphoreSlim _loadLock = new(1, 1);
    private volatile Snapshot? _snapshot;
    private long _version;

    /// <summary>
    /// Marks the cached flows stale. A load that started before this can't publish its result over it: each snapshot
    /// carries the version it was loaded at and is only used while that's still current.
    /// </summary>
    public void Invalidate() => Interlocked.Increment(ref _version);

    /// <summary>The flows requests can reach, in the order they are tried.</summary>
    public async Task<IReadOnlyList<CompiledFlow>> GetFlowsAsync(CancellationToken cancellationToken) => (await LoadAsync(cancellationToken)).Flows;

    /// <summary>Every flow, switched off ones too. Shared, so don't change them.</summary>
    public async Task<IReadOnlyList<Flow>> GetAllAsync(CancellationToken cancellationToken) => (await LoadAsync(cancellationToken)).All;

    /// <summary>The flows Call flow steps can run.</summary>
    public async Task<FlowLookup> LookupAsync(CancellationToken cancellationToken, CompiledFlow? draft = null) =>
        new((await LoadAsync(cancellationToken)).ById, draft);

    private async Task<Snapshot> LoadAsync(CancellationToken cancellationToken)
    {
        if (_snapshot is { } cached && cached.Version == Interlocked.Read(ref _version))
        {
            return cached;
        }

        await _loadLock.WaitAsync(cancellationToken);
        try
        {
            if (_snapshot is { } loaded && loaded.Version == Interlocked.Read(ref _version))
            {
                return loaded;
            }

            var version = Interlocked.Read(ref _version);
            await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
            var flows = await db.Flows
                .AsNoTracking()
                .Include(f => f.Group)
                .Include(f => f.Branches.OrderBy(b => b.Order))
                .ThenInclude(b => b.Processors.OrderBy(p => p.Order))
                .AsSplitQuery()
                .ToListAsync(cancellationToken);

            // The switched off ones are only compiled when something calls them.
            var byId = flows.ToDictionary(f => f.Id, f => new Lazy<CompiledFlow?>(() => TryCompile(f)));
            var compiled = BestFirst(flows.Where(f => f.Enabled && (f.Group is null or { Enabled: true })).Select(f => byId[f.Id].Value).OfType<CompiledFlow>());

            // Tagged with the version read before loading: if the flows changed meanwhile, the next call loads again.
            var snapshot = new Snapshot(version, compiled, flows, byId);
            _snapshot = snapshot;
            return snapshot;
        }
        finally
        {
            _loadLock.Release();
        }
    }

    /// <summary>The order flows are tried in when several match.</summary>
    private static List<CompiledFlow> BestFirst(IEnumerable<CompiledFlow> flows) =>
    [
        .. flows
            .OrderByDescending(f => f.Flow.Priority)
            .ThenBy(f => f.ParameterCount)
            .ThenBy(f => f.Flow.Name, StringComparer.OrdinalIgnoreCase),
    ];

    /// <summary>
    /// The flows as they would be with <paramref name="draft"/> saved. A draft that is switched off, or whose group is, goes first instead:
    /// real requests never reach it, and testing it before switching it on is the point.
    /// </summary>
    private static List<CompiledFlow> WithDraft(IReadOnlyList<CompiledFlow> flows, CompiledFlow draft)
    {
        var others = flows.Where(f => f.Flow.Id != draft.Flow.Id);
        return draft.Flow is { Enabled: true, Group: null or { Enabled: true } } ? BestFirst(others.Append(draft)) : [draft, .. others];
    }

    /// <summary>All enabled flows whose method and path match, best first.</summary>
    /// <param name="draft">A flow from the editor (Test and Debug) that takes the place of its saved version.</param>
    public async Task<IReadOnlyList<FlowMatch>> MatchAsync(string method, PathString path, CancellationToken cancellationToken, CompiledFlow? draft = null)
    {
        var matches = new List<FlowMatch>();
        var flows = await GetFlowsAsync(cancellationToken);
        foreach (var candidate in draft is null ? flows : WithDraft(flows, draft))
        {
            if (!MethodMatches(candidate.Flow.Method, method))
            {
                continue;
            }

            var values = new RouteValueDictionary();
            if (candidate.Matcher.TryMatch(path, values))
            {
                var route = values.ToDictionary(kv => kv.Key, kv => kv.Value?.ToString(), StringComparer.OrdinalIgnoreCase);
                matches.Add(new FlowMatch(candidate, route));
            }
        }

        return matches;
    }

    public static bool MethodMatches(string flowMethod, string requestMethod) =>
        string.Equals(flowMethod, Flow.AnyMethod, StringComparison.OrdinalIgnoreCase)
        || flowMethod == "*"
        || string.Equals(flowMethod, requestMethod, StringComparison.OrdinalIgnoreCase);

    /// <summary>Compiles a flow, or skips it (with a log line) when its stored path can't be parsed, so one bad row can't stop every flow.</summary>
    private CompiledFlow? TryCompile(Flow flow)
    {
        try
        {
            return Compile(flow);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or InvalidOperationException)
        {
            logger?.LogError(ex, "Flow {FlowId} ({Name}) has a path we can't read ({Path}); it is skipped until it is fixed", flow.Id, flow.Name, flow.PathTemplate);
            return null;
        }
    }

    public static CompiledFlow Compile(Flow flow)
    {
        var template = ParseTemplate(flow.PathTemplate);
        var branches = flow.Branches
            .Where(b => b.Enabled)
            .OrderBy(b => b.IsCatchAll) // Catch-all always last.
            .ThenBy(b => b.Order)
            .Select(b => b.IsCatchAll
                ? new CompiledBranch(b, [])
                // Unreadable conditions would otherwise read as "no conditions" and match every request.
                : ConditionEvaluator.TryParse(b.Conditions, out var conditions) ? new CompiledBranch(b, conditions) : null)
            .OfType<CompiledBranch>()
            .ToList();
        return new CompiledFlow(flow, new TemplateMatcher(template, new RouteValueDictionary()), template.Parameters.Count, branches);
    }

    /// <summary>Parses a path template, throwing <see cref="ArgumentException"/> when it is invalid.</summary>
    public static RouteTemplate ParseTemplate(string pathTemplate) =>
        TemplateParser.Parse(pathTemplate.Trim().TrimStart('/'));
}
