using DevEcho.Server.Data;

namespace DevEcho.Server.Flows;

/// <summary>
/// The flows a request may go to: all of them, or the ones its caller asked for with a header. Someone who asks for a flow
/// or a group wants to be certain, so when it can't answer we say why and never try another one.
/// </summary>
/// <param name="Flows">The flows to try, best first.</param>
/// <param name="Asked">What was asked for, to start a sentence with; null when the request can go to any flow.</param>
/// <param name="Problem">Why what was asked for can't answer any request at the moment.</param>
/// <param name="Only">The one flow that may answer, when a flow was asked for.</param>
public sealed record FlowPick(IReadOnlyList<CompiledFlow> Flows, string? Asked = null, string? Problem = null, Flow? Only = null)
{
    /// <summary>Asks for one flow by its id. Wins over <see cref="GroupNameHeader"/>.</summary>
    public const string FlowIdHeader = "X-DevEcho-Flow-Id";

    /// <summary>Asks for the flows of one group. A name that isn't plain ASCII can be percent-encoded.</summary>
    public const string GroupNameHeader = "X-DevEcho-Group-Name";

    /// <summary>True for the headers above. They are for us, so they don't go on to other servers or into example requests.</summary>
    public static bool IsHeader(string name) =>
        name.Equals(FlowIdHeader, StringComparison.OrdinalIgnoreCase) || name.Equals(GroupNameHeader, StringComparison.OrdinalIgnoreCase);

    /// <summary>Test and Debug: only the flow in the editor, switched on or not.</summary>
    public static FlowPick Draft(CompiledFlow draft) => new([draft], Quote(draft.Flow.Name), Only: draft.Flow);

    /// <param name="flows">The flows requests can reach, best first.</param>
    /// <param name="all">Every flow, switched off ones too.</param>
    public static FlowPick FromHeaders(IReadOnlyDictionary<string, string> headers, IReadOnlyList<CompiledFlow> flows, IReadOnlyList<Flow> all) =>
        headers.TryGetValue(FlowIdHeader, out var id) ? ById(id.Trim(), flows, all)
        : headers.TryGetValue(GroupNameHeader, out var group) ? ByGroup(group.Trim(), flows, all)
        : new FlowPick(flows);

    /// <summary>Why nothing answered, for a request that asked for a flow or a group.</summary>
    public string Explain(string method, string path, int pathMatches) =>
        Problem is not null ? $"{Asked} {Problem}"
        : Only is not null
            ? pathMatches == 0
                ? $"{Asked} answers {Only.Method} {Only.PathTemplate}, not {method} {path}."
                : $"{Asked} matched {method} {path}, but none of its branches' conditions passed."
            : pathMatches == 0
                ? $"{Asked} has no flow switched on that matches {method} {path}."
                : $"{Asked} has {pathMatches} flow(s) that matched {method} {path}, but none of their branches' conditions passed.";

    private static FlowPick ById(string value, IReadOnlyList<CompiledFlow> flows, IReadOnlyList<Flow> all)
    {
        if (!Guid.TryParse(value, out var id))
        {
            return new FlowPick([], FlowIdHeader, value.Length == 0 ? "is empty. Send a flow's id, or leave the header out." : $"is {Quote(value)}, which isn't a flow id.");
        }

        if (all.FirstOrDefault(f => f.Id == id) is not { } flow)
        {
            return new FlowPick([], FlowIdHeader, $"asks for flow {id}, which we don't have.");
        }

        var asked = $"{FlowIdHeader} asks for {Quote(flow.Name)}, which";
        if (!flow.Enabled)
        {
            return new FlowPick([], asked, "is switched off.");
        }

        if (flow.Group is { Enabled: false } group)
        {
            return new FlowPick([], asked, $"is in the group {Quote(group.Name)}, and that is switched off.");
        }

        return flows.FirstOrDefault(f => f.Flow.Id == id) is { } compiled
            ? new FlowPick([compiled], asked, Only: flow)
            : new FlowPick([], asked, $"has a path we can't read ({flow.PathTemplate}).");
    }

    private static FlowPick ByGroup(string value, IReadOnlyList<CompiledFlow> flows, IReadOnlyList<Flow> all)
    {
        if (value.Length == 0)
        {
            return new FlowPick([], GroupNameHeader, "is empty. Send a group's name, or leave the header out.");
        }

        var groups = all.Select(f => f.Group).OfType<FlowGroup>().ToList();
        if ((Find(groups, value) ?? Find(groups, Uri.UnescapeDataString(value))) is not { } group)
        {
            return new FlowPick([], GroupNameHeader, $"asks for the group {Quote(value)}, but no flow is in a group with that name.");
        }

        var asked = $"{GroupNameHeader} asks for the group {Quote(group.Name)}, which";
        return group.Enabled
            ? new FlowPick([.. flows.Where(f => f.Flow.Group?.Id == group.Id)], asked)
            : new FlowPick([], asked, "is switched off.");
    }

    /// <summary>The exact name first: the database only ignores the case of a to z, so "É" and "é" can be two groups.</summary>
    private static FlowGroup? Find(List<FlowGroup> groups, string name) =>
        groups.FirstOrDefault(g => g.Name == name) ?? groups.FirstOrDefault(g => g.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    private static string Quote(string text) => $"'{(text.Length > FlowGroup.MaxNameLength ? text[..FlowGroup.MaxNameLength] + "..." : text)}'";
}
