using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using DevEcho.Server.Admin;
using DevEcho.Server.Calls;
using DevEcho.Server.Processing;

namespace DevEcho.Server.Flows;

/// <summary>One thing that differs between two versions of a flow.</summary>
/// <param name="Kind">added, removed or changed.</param>
/// <param name="Branch">The branch it's in; null for the flow itself.</param>
/// <param name="StepNumber">The step's place in the branch, from 1; null when it's about the branch or the flow.</param>
/// <param name="Step">The step's name, or its type's name when it has none.</param>
public sealed record FlowChange(string Kind, string? Branch, int? StepNumber, string? Step, IReadOnlyList<FlowFieldChange> Fields);

/// <param name="Before">Null when it wasn't there (a step uses its default then); empty when it was blank.</param>
/// <param name="Format">How to show it: text, template, code or json.</param>
/// <param name="HiddenChanged">A password in it changed. Before and After never show passwords, so they can look the same.</param>
public sealed record FlowFieldChange(string Label, string? Before, string? After, string Format = "text", bool HiddenChanged = false);

/// <summary>
/// Works out what changed between two versions of a flow, in the words the editor uses. Passwords are compared decrypted
/// (the same one is encrypted differently each time) but only ever come out as <see cref="Hidden"/>.
/// </summary>
public sealed class FlowComparer(ProcessorRegistry registry, SecretProtector secrets)
{
    public const string Added = "added";
    public const string Removed = "removed";
    public const string Changed = "changed";

    /// <summary>Stands in for a password.</summary>
    public const string Hidden = "••••••";

    private static readonly JsonWriterOptions JsonOutput = new() { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <param name="names">What to call uploaded files and other flows, by id. One that isn't in it shows as its id.</param>
    /// <returns>Empty when both are the same.</returns>
    public IReadOnlyList<FlowChange> Compare(FlowContent before, FlowContent after, IReadOnlyDictionary<string, string>? names = null)
    {
        var changes = new List<FlowChange>();
        var flow = new FieldList();
        flow.Add("Name", before.Name, after.Name);
        flow.Add("Method", before.Method, after.Method);
        flow.Add("Path", before.PathTemplate, after.PathTemplate);
        flow.Add("Priority", before.Priority.ToString(), after.Priority.ToString());
        flow.Add("Description", before.Description ?? string.Empty, after.Description ?? string.Empty);
        AddExample(flow, before.ExampleRequest, after.ExampleRequest);

        var pairs = Match(before.Branches, after.Branches,
            b => b.IsCatchAll ? "catch-all" : $"branch {b.Name}",
            // Renamed, but otherwise the same.
            b => b.IsCatchAll ? "catch-all" : $"steps {JsonSerializer.Serialize(new { b.Conditions, b.Processors })}");
        flow.AddOrder("Branch order", pairs, before.Branches.Select(BranchName), after.Branches.Select(BranchName));
        flow.AddTo(changes, null, null, null);

        foreach (var (old, @new) in InOrder(pairs))
        {
            CompareBranch(old < 0 ? null : before.Branches[old], @new < 0 ? null : after.Branches[@new], changes, names);
        }

        return changes;
    }

    /// <summary>Ids of the uploaded files a flow's steps use.</summary>
    public IEnumerable<Guid> FileIds(FlowContent content) => Ids(content, ProcessorFieldKinds.File);

    /// <summary>Ids of the flows a flow's steps call.</summary>
    public IEnumerable<Guid> FlowIds(FlowContent content) => Ids(content, ProcessorFieldKinds.Flow);

    private IEnumerable<Guid> Ids(FlowContent content, string kind) =>
        from step in content.Branches.SelectMany(b => b.Processors ?? [])
        where registry.TryGet(step.Type, out _)
        let settings = Settings(step)
        from field in FieldsOf(step.Type)
        where field.Kind == kind
        let id = settings.GetValueOrDefault(field.Key)
        where id.ValueKind == JsonValueKind.String && Guid.TryParse(id.GetString(), out _)
        select Guid.Parse(id.GetString()!);

    /// <summary>A line naming what changed, never the values: "Path; Catch-all: Scriban body".</summary>
    public static string Summarize(IReadOnlyList<FlowChange> changes, int maxLength)
    {
        var text = string.Join("; ", changes
            // An added or removed branch says enough without its steps.
            .Where(c => c.Step is null || !changes.Any(b => b.Step is null && b.Kind != Changed && b.Branch == c.Branch))
            .Take(20)
            .Select(c => (c.Branch, c.Step, c.Kind) switch
            {
                (null, _, _) => string.Join(", ", c.Fields.Select(f => f.Label)),
                (_, null, Changed) => $"{c.Branch}: {string.Join(", ", c.Fields.Select(f => f.Label))}",
                (_, null, _) => $"{c.Branch} {c.Kind}",
                (_, _, Changed) => $"{c.Branch}: {c.Step}",
                _ => $"{c.Branch}: {c.Step} {c.Kind}",
            }));
        return text.Length <= maxLength ? text : text[..(maxLength - 1)] + "…";
    }

    private void CompareBranch(BranchDto? before, BranchDto? after, List<FlowChange> changes, IReadOnlyDictionary<string, string>? names)
    {
        var name = BranchName((after ?? before)!);
        var fields = new FieldList();
        fields.Add("Name", before is null ? null : BranchName(before), after is null ? null : BranchName(after));
        fields.Add("Switch", Switch(before?.Enabled), Switch(after?.Enabled));
        fields.Add("Draft", YesNo(before?.IsDraft), YesNo(after?.IsDraft));
        fields.Add("Conditions", Conditions(before), Conditions(after));

        var old = before?.Processors ?? [];
        var @new = after?.Processors ?? [];
        var pairs = Match(old, @new,
            s => $"{s.Type}\n{s.Name}\n{s.Settings?.ToJsonString()}",
            s => $"{s.Type}\n{s.Name}",
            s => s.Type);
        if (before is not null && after is not null)
        {
            fields.AddOrder("Step order", pairs, old.Select(StepName), @new.Select(StepName));
        }

        fields.AddTo(changes, name, null, null, before is null ? Added : after is null ? Removed : Changed);

        foreach (var (from, to) in InOrder(pairs))
        {
            CompareStep(name, (to < 0 ? from : to) + 1, from < 0 ? null : old[from], to < 0 ? null : @new[to], changes, names);
        }
    }

    private void CompareStep(string branch, int number, ProcessorStepDto? before, ProcessorStepDto? after, List<FlowChange> changes, IReadOnlyDictionary<string, string>? names)
    {
        var step = (after ?? before)!;
        var fields = new FieldList();
        fields.Add("Name", before is null ? null : before.Name ?? string.Empty, after is null ? null : after.Name ?? string.Empty);
        fields.Add("Switch", Switch(before?.Enabled), Switch(after?.Enabled));

        var old = Settings(before);
        var @new = Settings(after);
        var known = FieldsOf(step.Type);
        // Settings we have no field for (a processor we no longer have, say) still count, by their key.
        var others = old.Keys.Concat(@new.Keys).Distinct().Where(key => known.All(f => f.Key != key))
            // A key in another case still works in a step, so a password's stays hidden.
            .Select(key => (known.FirstOrDefault(f => f.Key.Equals(key, StringComparison.OrdinalIgnoreCase)) ?? new ProcessorField(key, key, string.Empty)) with { Key = key, Label = key });
        foreach (var field in known.Concat(others))
        {
            var was = Read(field, old);
            var now = Read(field, @new);
            var sameSecrets = was.Secrets.SequenceEqual(now.Secrets, StringComparer.Ordinal);
            if (sameSecrets && Same(was.Value, now.Value))
            {
                continue;
            }

            fields.Add(new FlowFieldChange(field.Label, Show(field, was.Value, names), Show(field, now.Value, names), Format(field, was.Value, now.Value),
                !sameSecrets && was.Secrets.Count > 0 && now.Secrets.Count > 0));
        }

        fields.AddTo(changes, branch, number, StepName(step), before is null ? Added : after is null ? Removed : Changed);
    }

    private static void AddExample(FieldList fields, TestRequestDto? before, TestRequestDto? after)
    {
        fields.Add("Example request", Line(before), Line(after));
        fields.Add("Example query", Pairs(before?.Query, "="), Pairs(after?.Query, "="));
        fields.Add("Example headers", Pairs(before?.Headers, ": "), Pairs(after?.Headers, ": "));
        fields.Add("Example body", before?.Body ?? string.Empty, after?.Body ?? string.Empty, "template");

        static string Line(TestRequestDto? example) => example is null ? string.Empty : $"{example.Method} {example.Path}".Trim();
        static string Pairs(IReadOnlyList<KeyValueDto>? pairs, string separator) =>
            string.Join("\n", (pairs ?? []).Select(p => $"{p.Name}{separator}{p.Value}"));
    }

    private static string BranchName(BranchDto branch) => branch.Name ?? string.Empty;

    private string StepName(ProcessorStepDto step) =>
        !string.IsNullOrWhiteSpace(step.Name) ? step.Name : registry.TryGet(step.Type, out var processor) ? processor.Name : step.Type;

    private IReadOnlyList<ProcessorField> FieldsOf(string type) => registry.TryGet(type, out var processor) ? processor.Fields : [];

    private static string? Switch(bool? on) => on switch { null => null, true => "On", false => "Off" };

    private static string? YesNo(bool? yes) => yes switch { null => null, true => "Yes", false => "No" };

    private static string? Conditions(BranchDto? branch) => branch is null ? null : string.Join("\n", (branch.Conditions ?? []).Select(c =>
    {
        var text = new StringBuilder(c.Source);
        text.Append(string.IsNullOrEmpty(c.Key) ? string.Empty : $" {c.Key}");
        text.Append(c.Source == ConditionSources.Template ? string.Empty : $" {c.Operator}");
        text.Append(string.IsNullOrEmpty(c.Value) ? string.Empty : $" {c.Value}");
        return text.Append(c.IgnoreCase ? " (any case)" : string.Empty).ToString();
    }));

    // JsonElement rather than JsonObject: settings with the same key twice can be saved, and JsonObject throws on them.
    private static Dictionary<string, JsonElement> Settings(ProcessorStepDto? step)
    {
        var settings = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (step?.Settings is { } json)
        {
            foreach (var property in JsonElement.Parse(json.ToJsonString()).EnumerateObject())
            {
                settings[property.Name] = property.Value;
            }
        }

        return settings;
    }

    private static bool Same(JsonElement? a, JsonElement? b) =>
        a is null || b is null ? a is null && b is null : JsonElement.DeepEquals(a.Value, b.Value);

    /// <summary>A setting with its passwords replaced by <see cref="Hidden"/>, and those passwords decrypted, to compare.</summary>
    private (JsonElement? Value, List<string> Secrets) Read(ProcessorField field, Dictionary<string, JsonElement> settings)
    {
        var found = new List<string>();
        if (!settings.TryGetValue(field.Key, out var value))
        {
            return (null, found);
        }

        var secretColumns = (field.Columns ?? []).Where(c => c.Kind == ProcessorFieldKinds.Password).Select(c => c.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        using var output = new MemoryStream();
        using (var writer = new Utf8JsonWriter(output, JsonOutput))
        {
            Write(value, field.Kind == ProcessorFieldKinds.Password);

            void Write(JsonElement node, bool secret)
            {
                switch (node.ValueKind)
                {
                    case JsonValueKind.Object:
                        writer.WriteStartObject();
                        var secretHeader = field.CanBeSecret && IsSecretHeader(node);
                        foreach (var property in node.EnumerateObject())
                        {
                            writer.WritePropertyName(property.Name);
                            Write(property.Value, secret || secretColumns.Contains(property.Name)
                                || (secretHeader && property.Name.Equals("value", StringComparison.OrdinalIgnoreCase)));
                        }

                        writer.WriteEndObject();
                        break;
                    case JsonValueKind.Array:
                        writer.WriteStartArray();
                        foreach (var item in node.EnumerateArray())
                        {
                            Write(item, secret);
                        }

                        writer.WriteEndArray();
                        break;
                    // Anything encrypted is a password, also in a step whose type we no longer have.
                    case JsonValueKind.String when node.GetString() is { Length: > 0 } text
                        && (SecretProtector.IsProtected(text) || (secret && !SecretProtector.IsEnvironmentReference(text))):
                        found.Add(Reveal(text));
                        writer.WriteStringValue(Hidden);
                        break;
                    case JsonValueKind.Number when secret:
                        found.Add(node.GetRawText());
                        writer.WriteStringValue(Hidden);
                        break;
                    default:
                        node.WriteTo(writer);
                        break;
                }
            }
        }

        return (found.Count == 0 ? value : JsonElement.Parse(output.ToArray()), found);
    }

    private string Reveal(string secret)
    {
        try
        {
            return secrets.Reveal(secret) ?? string.Empty;
        }
        catch (ProcessorException)
        {
            return secret; // The server's keys changed. Compare what's stored instead.
        }
    }

    private static string? Show(ProcessorField field, JsonElement? value, IReadOnlyDictionary<string, string>? names)
    {
        if (value is not { } json)
        {
            return null;
        }

        switch (json.ValueKind)
        {
            case JsonValueKind.Null:
                return string.Empty;
            case JsonValueKind.True or JsonValueKind.False:
                return Switch(json.GetBoolean());
            case JsonValueKind.Number:
                return json.GetRawText();
            case JsonValueKind.String:
                var text = json.GetString()!;
                var option = field.Options?.ToList().IndexOf(text) ?? -1;
                return option >= 0 && field.OptionLabels?.ElementAtOrDefault(option) is { } label ? label
                    : field.Kind is ProcessorFieldKinds.File or ProcessorFieldKinds.Flow && names?.GetValueOrDefault(text) is { } name ? name
                    : text;
            case JsonValueKind.Array when json.GetArrayLength() == 0:
                return string.Empty;
            case JsonValueKind.Array when IsHeaders(field, json):
                return string.Join("\n", json.EnumerateArray().Select(h => $"{h.GetProperty("name")}: {h.GetProperty("value")}"));
            default:
                using (var output = new MemoryStream())
                {
                    using (var writer = new Utf8JsonWriter(output, JsonOutput))
                    {
                        json.WriteTo(writer);
                    }

                    return Encoding.UTF8.GetString(output.ToArray());
                }
        }
    }

    private static bool IsSecretHeader(JsonElement row) =>
        row.EnumerateObject().Any(p => p.Name.Equals("secret", StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind == JsonValueKind.True);

    /// <summary>True when every row is just a name and a value (which may be secret), so "Name: value" lines say it all.</summary>
    private static bool IsHeaders(ProcessorField field, JsonElement json) =>
        field.Kind == ProcessorFieldKinds.Headers && json.ValueKind == JsonValueKind.Array && json.EnumerateArray().All(row =>
            row.ValueKind == JsonValueKind.Object && row.EnumerateObject().All(p => p.Name is "name" or "value" or "secret")
            && row.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String
            && row.TryGetProperty("value", out var value) && value.ValueKind == JsonValueKind.String);

    private static string Format(ProcessorField field, params JsonElement?[] values) =>
        values.Any(v => v is { ValueKind: JsonValueKind.Object or JsonValueKind.Array } json && !IsHeaders(field, json)) ? "json"
        : field.Kind switch
        {
            ProcessorFieldKinds.Template => "template",
            ProcessorFieldKinds.Code => "code",
            _ => "text",
        };

    /// <summary>
    /// Pairs up what is the same thing on both sides, by each key in turn: the first says "exactly this one", later ones are looser.
    /// Gives (index before, index after), with -1 for what is only on one side.
    /// </summary>
    private static List<(int Before, int After)> Match<T>(IReadOnlyList<T> before, IReadOnlyList<T> after, params Func<T, string>[] keys)
    {
        var pairs = new List<(int, int)>();
        var oldLeft = Enumerable.Range(0, before.Count).ToList();
        var newLeft = Enumerable.Range(0, after.Count).ToList();
        foreach (var key in keys)
        {
            var waiting = newLeft.GroupBy(i => key(after[i]), StringComparer.Ordinal).ToDictionary(g => g.Key, g => new Queue<int>(g), StringComparer.Ordinal);
            var taken = new HashSet<int>();
            oldLeft = oldLeft.Where(i =>
            {
                if (!waiting.TryGetValue(key(before[i]), out var queue) || !queue.TryDequeue(out var match))
                {
                    return true;
                }

                taken.Add(match);
                pairs.Add((i, match));
                return false;
            }).ToList();
            newLeft = newLeft.Where(i => !taken.Contains(i)).ToList();
        }

        pairs.AddRange(oldLeft.Select(i => (i, -1)));
        pairs.AddRange(newLeft.Select(i => (-1, i)));
        return pairs;
    }

    /// <summary>In the order of the newer side, with what was removed at the end.</summary>
    private static IEnumerable<(int Before, int After)> InOrder(IEnumerable<(int Before, int After)> pairs) =>
        pairs.OrderBy(p => p.After < 0).ThenBy(p => p.After).ThenBy(p => p.Before);

    private sealed class FieldList
    {
        private readonly List<FlowFieldChange> _fields = [];

        public void Add(FlowFieldChange field) => _fields.Add(field);

        public void Add(string label, string? before, string? after, string format = "text")
        {
            if (!string.Equals(before, after, StringComparison.Ordinal))
            {
                _fields.Add(new FlowFieldChange(label, before, after, format));
            }
        }

        public void AddOrder(string label, IEnumerable<(int Before, int After)> pairs, IEnumerable<string> before, IEnumerable<string> after)
        {
            var moved = pairs.Where(p => p is { Before: >= 0, After: >= 0 }).OrderBy(p => p.Before).Select(p => p.After).ToList();
            if (moved.Zip(moved.Skip(1)).Any(next => next.First > next.Second))
            {
                _fields.Add(new FlowFieldChange(label, Numbered(before), Numbered(after)));
            }

            static string Numbered(IEnumerable<string> names) => string.Join("\n", names.Select((name, i) => $"{i + 1}. {name}"));
        }

        public void AddTo(List<FlowChange> changes, string? branch, int? number, string? step, string kind = Changed)
        {
            if (_fields.Count > 0 || kind != Changed)
            {
                changes.Add(new FlowChange(kind, branch, number, step, _fields));
            }
        }
    }
}
