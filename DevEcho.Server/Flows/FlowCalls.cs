using System.Text.Json;
using System.Text.Json.Nodes;
using DevEcho.Server.Admin;
using DevEcho.Server.Data;
using DevEcho.Server.Processing;
using DevEcho.Server.Processing.Processors;
using DevEcho.Server.Processing.Validation;

namespace DevEcho.Server.Flows;

/// <summary>
/// The links between flows that Call flow steps make. A saved flow holds the called flow's id; files name it by method, path and
/// name instead, because ids mean nothing on another server.
/// </summary>
public sealed class FlowCalls(FlowCache cache, ProcessorRegistry registry)
{
    public const string IdKey = "flowId";
    public const string RouteField = "flow";
    public const string NameField = "flowName";

    /// <summary>What a save, test or check of one flow needs to know about the others.</summary>
    /// <param name="flowId">The flow being saved; null for a new one.</param>
    public async Task<FlowCallCheck> ForAsync(Guid? flowId, CancellationToken cancellationToken) =>
        new(flowId ?? Guid.CreateVersion7(), await cache.GetAllAsync(cancellationToken), registry);

    /// <summary>The flow a step calls; null for other steps, and while none is picked.</summary>
    public static Guid? TargetOf(FlowProcessor step) => IsCall(step.Type) ? TargetOf(Parse(step.Settings)) : null;

    internal static Guid? TargetOf(JsonObject? settings)
    {
        try
        {
            return Guid.TryParse(Text(settings, IdKey), out var id) ? id : null;
        }
        catch (ArgumentException)
        {
            return null; // JsonObject throws when a key is there twice.
        }
    }

    public static bool IsCall(string? type) => string.Equals(type?.Trim(), CallFlowProcessor.TypeName, StringComparison.OrdinalIgnoreCase);

    /// <summary>Two flows with the same key answer the same requests, as far as imports are concerned.</summary>
    public static string RouteKey(string method, string path) => $"{method.ToUpperInvariant()} {path.TrimEnd('/').ToLowerInvariant()}";

    /// <summary>The Call flow steps of an input, with where each is.</summary>
    internal static IEnumerable<(string Path, JsonObject Settings)> StepsIn(FlowInput input)
    {
        for (var b = 0; b < (input.Branches?.Count ?? 0); b++)
        {
            var steps = input.Branches![b]?.Processors;
            for (var s = 0; s < (steps?.Count ?? 0); s++)
            {
                if (steps![s] is { Settings: { } settings } step && IsCall(step.Type))
                {
                    yield return ($"branches[{b}].processors[{s}]", settings);
                }
            }
        }
    }

    /// <summary>
    /// Takes "flow" and "flowName" off a step that names its flow that way. Null when it doesn't. Settings are read ignoring case
    /// when a request runs, so another spelling of the id's key goes too: what runs is what was checked.
    /// </summary>
    internal static FlowReference? TakeReference(JsonObject settings)
    {
        foreach (var key in settings.Select(p => p.Key).Where(k => k != IdKey && k.Equals(IdKey, StringComparison.OrdinalIgnoreCase)).ToList())
        {
            settings.Remove(key);
        }

        var route = Text(settings, RouteField);
        var name = Text(settings, NameField);
        settings.Remove(NameField);
        return settings.Remove(RouteField) && !string.IsNullOrWhiteSpace(route) ? new FlowReference(route.Trim(), name?.Trim()) : null;
    }

    internal static string? Text(JsonObject? settings, string key) =>
        settings?[key] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static JsonObject? Parse(string json)
    {
        try
        {
            return JsonNode.Parse(json) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>A flow named the way files do.</summary>
/// <param name="Route">Its method and path, e.g. "POST /shared/check-key".</param>
/// <param name="Name">Tells flows with the same method and path apart.</param>
internal sealed record FlowReference(string Route, string? Name)
{
    /// <summary>Null when it isn't a method and a path.</summary>
    public string? Key => Route.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) is [var method, ['/', ..] path]
        ? FlowCalls.RouteKey(method == "*" ? Flow.AnyMethod : method, path)
        : null;

    /// <summary>Picks the flow meant; the first with its name, else the first on its route.</summary>
    /// <param name="flows">By route key.</param>
    public Guid? In(ILookup<string, (Guid Id, string Name)> flows)
    {
        var onRoute = Key is { } key ? flows[key].ToList() : [];
        return onRoute.Count == 0 ? null : onRoute.Where(f => f.Name == Name).Concat(onRoute).First().Id;
    }

    public string Problem => Key is null
        ? $"Name the flow to call by its method and path, such as \"POST /shared/check-key\". We got \"{Short}\"."
        : $"We have no flow at {Short}. Add it first, or import it in the same file.";

    private string Short => Route.Length <= 200 ? Route : Route[..200] + "…";
}

/// <summary>Checks the Call flow steps of one flow against all the others.</summary>
public sealed class FlowCallCheck(Guid flowId, IReadOnlyList<Flow> flows, ProcessorRegistry registry)
{
    /// <summary>Fills in the ids of flows named by method and path. Do this before checking or saving the settings.</summary>
    public void Link(FlowInput input, ValidationErrors errors)
    {
        var routes = new Lazy<ILookup<string, (Guid, string)>>(() => flows.ToLookup(f => FlowCalls.RouteKey(f.Method, f.PathTemplate), f => (f.Id, f.Name)));
        foreach (var (path, settings) in FlowCalls.StepsIn(input))
        {
            try
            {
                if (FlowCalls.TakeReference(settings) is not { } reference)
                {
                    continue;
                }

                if (reference.In(routes.Value) is { } id)
                {
                    settings[FlowCalls.IdKey] = id.ToString();
                }
                else
                {
                    settings.Remove(FlowCalls.IdKey);
                    errors.TryAdd($"{path}.{FlowCalls.IdKey}", reference.Problem);
                }
            }
            catch (ArgumentException)
            {
                errors.TryAdd($"{path}.type", "This step has the same setting twice.");
            }
        }
    }

    /// <summary>Reports calls to flows that don't exist, that lead back here, that go too deep, or that would write a second body.</summary>
    public void Check(FlowInput input, ValidationErrors errors)
    {
        var saved = FlowCallGraph.Of(flows, registry);
        saved.With(FlowCallGraph.NodeOf(flowId, input, registry)).Check(flowId, saved, errors);
    }
}

/// <summary>Which flows call which, and which write a body.</summary>
internal sealed class FlowCallGraph
{
    internal sealed record Step(int Branch, string Path, string Label, bool IsCall, Guid? Target, bool WritesBody);

    internal sealed record Node(Guid Id, string Name, IReadOnlyList<Step> Steps);

    private readonly Dictionary<Guid, Node> _nodes;
    private readonly Dictionary<Guid, bool> _writes = [];
    private readonly Lazy<ILookup<Guid, Guid>> _callers;

    private FlowCallGraph(Dictionary<Guid, Node> nodes)
    {
        _nodes = nodes;
        _callers = new(() => nodes.Values.SelectMany(n => Targets(n).Select(t => (Target: t, Caller: n.Id))).ToLookup(x => x.Target, x => x.Caller));
    }

    public static FlowCallGraph Of(IEnumerable<Flow> flows, ProcessorRegistry registry) => new(flows.ToDictionary(f => f.Id, f => new Node(f.Id, f.Name,
    [
        .. f.Branches.SelectMany((b, bi) => b.Processors.Select((p, pi) =>
            ToStep(bi, pi, p.Type, p.Name, FlowCalls.TargetOf(p), registry))),
    ])));

    public static Node NodeOf(Guid id, FlowInput input, ProcessorRegistry registry) => new(id, input.Name?.Trim() ?? string.Empty,
    [
        .. (input.Branches ?? []).SelectMany((b, bi) => (b?.Processors ?? []).Select((p, pi) =>
            ToStep(bi, pi, p?.Type?.Trim() ?? string.Empty, p?.Name, FlowCalls.IsCall(p?.Type) ? FlowCalls.TargetOf(p!.Settings) : null, registry))),
    ]);

    private static Step ToStep(int branch, int index, string type, string? name, Guid? target, ProcessorRegistry registry)
    {
        registry.TryGet(type, out var processor);
        return new Step(branch, $"branches[{branch}].processors[{index}]", $"Step {index + 1} ({(string.IsNullOrWhiteSpace(name) ? processor?.Name ?? type : name.Trim())})",
            FlowCalls.IsCall(type), target, processor?.IsBodyWriter == true);
    }

    /// <summary>The same flows with some added or changed.</summary>
    public FlowCallGraph With(params IEnumerable<Node> nodes)
    {
        var all = new Dictionary<Guid, Node>(_nodes);
        foreach (var node in nodes)
        {
            all[node.Id] = node;
        }

        return new FlowCallGraph(all);
    }

    /// <summary>Reports what is wrong with one flow's calls, and what it would break in the flows that call it.</summary>
    /// <param name="before">The flows without the change being checked: a problem they already had isn't this one's.</param>
    public void Check(Guid id, FlowCallGraph before, ValidationErrors errors)
    {
        var node = _nodes[id];
        var above = new Lazy<int>(() => Longest(id, n => _callers.Value[n]));
        foreach (var step in node.Steps.Where(s => s.IsCall))
        {
            var path = $"{step.Path}.{FlowCalls.IdKey}";
            if (step.Target is not { } target)
            {
                continue; // The step's own check says to pick one.
            }

            if (target == id)
            {
                errors.TryAdd(path, "A flow can't call itself: it would never end.");
            }
            else if (!_nodes.TryGetValue(target, out var called))
            {
                errors.TryAdd(path, "We can't find the flow this step calls. It may have been deleted, so pick another one.");
            }
            else if (Reaches(target, id))
            {
                errors.TryAdd(path, $"“{called.Name}” already calls this flow, itself or through others, so calling it from here would never end.");
            }
            else if (above.Value + Longest(target, n => Targets(_nodes[n])) > CallFlowProcessor.MaxDepth)
            {
                errors.TryAdd(path, $"Flows can call each other up to {CallFlowProcessor.MaxDepth} deep, and this would go deeper.");
            }
            else if (BodyWriterBefore(node, step) is { } writer && Writes(target))
            {
                errors.TryAdd(path, $"“{called.Name}” writes a body too, and a branch has one body. Move this step above {writer.Label}.");
            }
        }

        // One body per branch also has to hold in the flows that call this one. Callers changed along with it (import) report their own calls.
        if (Writes(id) && !before.Writes(id))
        {
            var broken = _nodes.Values.FirstOrDefault(n => n.Id != id && before._nodes.TryGetValue(n.Id, out var same) && ReferenceEquals(n, same)
                && n.Steps.Any(s => s.Target is { } t && BodyWriterBefore(n, s) is not null && !before.Writes(t) && _nodes.ContainsKey(t) && (t == id || Reaches(t, id))));
            if (broken is not null)
            {
                var writer = node.Steps.First(s => s.WritesBody || (s.Target is { } t && Writes(t)));
                errors.TryAdd($"{writer.Path}.type", $"“{broken.Name}” calls this flow after writing its own body, so this flow can't write one too. Move the call up in “{broken.Name}” first.");
            }
        }
    }

    private static Step? BodyWriterBefore(Node node, Step call) =>
        node.Steps.TakeWhile(s => s != call).FirstOrDefault(s => s.Branch == call.Branch && s.WritesBody);

    /// <summary>The flows a flow calls, leaving out ones we don't have.</summary>
    private IEnumerable<Guid> Targets(Node node) => node.Steps.Select(s => s.Target).OfType<Guid>().Where(_nodes.ContainsKey).Distinct();

    private bool Reaches(Guid from, Guid to) => CalledFrom(from).Contains(to);

    /// <summary>Every flow that runs when this one does, however many calls away.</summary>
    private HashSet<Guid> CalledFrom(Guid from)
    {
        var seen = new HashSet<Guid>();
        var next = new Stack<Guid>([from]);
        while (next.TryPop(out var id))
        {
            foreach (var target in Targets(_nodes[id]).Where(seen.Add))
            {
                next.Push(target);
            }
        }

        return seen;
    }

    /// <summary>Whether a flow, or one it calls, writes a body in any branch.</summary>
    private bool Writes(Guid id)
    {
        if (!_writes.TryGetValue(id, out var writes))
        {
            writes = _nodes.ContainsKey(id) && CalledFrom(id).Append(id).Any(n => _nodes[n].Steps.Any(s => s.WritesBody));
            _writes[id] = writes;
        }

        return writes;
    }

    /// <summary>How many flows the longest line of calls from here has, this one included. Stops counting once it is too long.</summary>
    private static int Longest(Guid from, Func<Guid, IEnumerable<Guid>> next)
    {
        // By depth too, so each flow is measured a few times at most however many flows call it.
        var known = new Dictionary<(Guid, int), int>();
        return Measure(from, 1);

        int Measure(Guid id, int depth)
        {
            if (depth > CallFlowProcessor.MaxDepth)
            {
                return 1;
            }

            if (!known.TryGetValue((id, depth), out var length))
            {
                length = 1 + next(id).Select(n => Measure(n, depth + 1)).DefaultIfEmpty(0).Max();
                known[(id, depth)] = length;
            }

            return length;
        }
    }
}
