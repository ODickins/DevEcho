using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DevEcho.Server.Data;
using DevEcho.Server.Processing.Processors;

namespace DevEcho.Server.Processing.Validation;

/// <summary>
/// Rules about the order and mix of steps in one branch, as opposed to one step's own settings.
/// </summary>
public static partial class BranchRules
{
    /// <summary>vars names that processors always write, whatever their settings say.</summary>
    private static readonly Dictionary<string, string[]> FixedVars = new(StringComparer.OrdinalIgnoreCase)
    {
        [ValidateRequestProcessor.TypeName] = ["validation"],
        [AuthCheckProcessor.TypeName] = ["auth"],
        [IdentityCheckProcessor.TypeName] = ["identity"],
        [VerifySignatureProcessor.TypeName] = ["signature"],
        [RateLimitProcessor.TypeName] = ["rate_limit"],
        [GraphQlProcessor.TypeName] = ["graphql"],
        [GrpcProcessor.TypeName] = ["grpc"],
        [IdempotencyKeyProcessor.TypeName] = ["idempotency"],
        [ColdStartProcessor.TypeName] = ["cold_start"],
        [LoadLatencyProcessor.TypeName] = ["load"],
    };

    public static void Apply(IReadOnlyList<BranchStep> steps, string prefix, ValidationErrors errors)
    {
        ResponseSetupFirstAndOnce(steps, prefix, errors);
        OneBodyWriter(steps, errors);
        LastStepsLast(steps, errors);
        SavedNames(steps, errors);
        VarsReadBeforeSaved(steps, errors);
    }

    private static void ResponseSetupFirstAndOnce(IReadOnlyList<BranchStep> steps, string prefix, ValidationErrors errors)
    {
        if (steps.Count == 0 || !steps[0].Is(ResponseSetupProcessor.TypeName))
        {
            errors.TryAdd($"{prefix}.processors", "The first processor must be Response Setup.");
        }

        foreach (var step in steps.Skip(1).Where(s => s.Is(ResponseSetupProcessor.TypeName)))
        {
            errors.TryAdd($"{step.Path}.type",
                "A branch has one Response setup, and it runs first. Remove this one and put its status and headers in the first step.");
        }
    }

    private static void OneBodyWriter(IReadOnlyList<BranchStep> steps, ValidationErrors errors)
    {
        BranchStep? writer = null;
        foreach (var step in steps.Where(s => s.IsBodyWriter))
        {
            if (writer is not null)
            {
                errors.TryAdd($"{step.Path}.type",
                    $"A branch has one body writer, and this one already has {writer.Processor!.Name}. Remove one of them.");
                continue;
            }

            writer = step;
        }
    }

    /// <summary>A step that looks at the finished response goes after every step that can still change it.</summary>
    private static void LastStepsLast(IReadOnlyList<BranchStep> steps, ValidationErrors errors)
    {
        foreach (var step in steps.Where(s => s.Processor?.RunsLast == true))
        {
            if (steps.Take(step.Index).FirstOrDefault(s => s.Is(step.Type)) is { } first)
            {
                errors.TryAdd($"{step.Path}.type", $"{first.Label} already does this. A branch needs only one.");
            }
            else if (steps.Skip(step.Index + 1).FirstOrDefault(s => s.Processor is { RunsLast: false } p && p.Category != ProcessorCategories.Other) is { } later)
            {
                errors.TryAdd($"{step.Path}.type", $"Move this step to the end. {later.Label} comes after it and could still change the answer.");
            }
        }
    }

    /// <summary>Each saved result needs its own vars name, and it can't be one another step in the branch always writes.</summary>
    private static void SavedNames(IReadOnlyList<BranchStep> steps, ValidationErrors errors)
    {
        var names = new Dictionary<string, BranchStep>(StringComparer.OrdinalIgnoreCase);
        var fixedNames = steps
            .SelectMany(s => FixedVars.GetValueOrDefault(s.Type) is { } vars ? vars.Select(v => (Name: v, Step: s)) : [])
            .GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Step, StringComparer.OrdinalIgnoreCase);

        foreach (var step in steps)
        {
            if (step.Processor?.Fields.Any(f => f.Key == "saveAs") != true)
            {
                continue;
            }

            var path = $"{step.Path}.saveAs";
            var name = step.Text("saveAs")?.Trim();
            if (string.IsNullOrEmpty(name))
            {
                continue;
            }

            if (!ValueChecks.IsIdentifier(name))
            {
                errors.TryAdd(path, "Use letters, digits and _ only, starting with a letter.");
            }
            else if (names.TryGetValue(name, out var first))
            {
                errors.TryAdd(path, $"Step {first.Index + 1} already saves as vars.{name}. Each needs its own name.");
            }
            else if (fixedNames.TryGetValue(name, out var writer))
            {
                errors.TryAdd(path, $"{writer.Label} always writes vars.{name}, so one would overwrite the other. Pick another name.");
            }
            else
            {
                names[name] = step;
            }
        }
    }

    /// <summary>A step reading vars.x that only a later step saves gets nothing: x isn't there yet when it runs.</summary>
    private static void VarsReadBeforeSaved(IReadOnlyList<BranchStep> steps, ValidationErrors errors)
    {
        var saves = steps.Select(SavedVars).ToList();
        for (var i = 0; i < steps.Count; i++)
        {
            if (i > 0 && steps[i - 1].Is(CallFlowProcessor.TypeName))
            {
                break; // From here on, a name can also come from the called flow.
            }

            var earlier = saves.Take(i).SelectMany(s => s).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var (path, text) in Strings(steps[i].Settings, steps[i].Path))
            {
                if (path.EndsWith(".saveAs", StringComparison.Ordinal) || !text.Contains("vars.", StringComparison.Ordinal))
                {
                    continue;
                }

                foreach (Match match in VarsReference().Matches(text))
                {
                    var name = match.Groups[1].Value;
                    if (earlier.Contains(name) || saves[i].Contains(name, StringComparer.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var later = Enumerable.Range(i + 1, steps.Count - i - 1).FirstOrDefault(j => saves[j].Contains(name, StringComparer.OrdinalIgnoreCase), -1);
                    if (later >= 0)
                    {
                        errors.TryAdd(path, $"vars.{name} is saved by {steps[later].Label}, which runs after this one. Move this step below it.");
                        break;
                    }
                }
            }
        }
    }

    /// <summary>The vars names a step writes.</summary>
    private static List<string> SavedVars(BranchStep step)
    {
        var names = new List<string>();
        if (step.Processor?.Fields.Any(f => f.Key == "saveAs") == true && step.Text("saveAs")?.Trim() is { Length: > 0 } saveAs)
        {
            names.Add(saveAs);
        }

        if (FixedVars.GetValueOrDefault(step.Type) is { } fixedNames)
        {
            names.AddRange(fixedNames);
        }

        if ((step.Is(SetVariablesProcessor.TypeName) ? step.Settings["variables"] : step.Is(CallFlowProcessor.TypeName) ? step.Settings["values"] : null) is JsonArray rows)
        {
            names.AddRange(rows.OfType<JsonObject>().Select(r => SettingsScope.AsText(r["name"])?.Trim()).OfType<string>().Where(n => n.Length > 0));
        }

        if (step.Is(ServerSentEventsProcessor.TypeName))
        {
            names.AddRange(["event_number", "repeat_number"]);
        }

        return names;
    }

    /// <summary>Every text value in a step's settings, with its path (e.g. branches[0].processors[1].headers[0].value).</summary>
    private static IEnumerable<(string Path, string Text)> Strings(JsonNode? node, string path)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var (key, value) in obj)
                {
                    foreach (var item in Strings(value, $"{path}.{key}"))
                    {
                        yield return item;
                    }
                }

                break;
            case JsonArray array:
                for (var i = 0; i < array.Count; i++)
                {
                    foreach (var item in Strings(array[i], $"{path}[{i}]"))
                    {
                        yield return item;
                    }
                }

                break;
            case JsonValue value when value.TryGetValue<string>(out var text):
                yield return (path, text);
                break;
        }
    }

    [GeneratedRegex(@"\bvars\.([A-Za-z_][A-Za-z0-9_]*)", RegexOptions.None, 250)]
    private static partial Regex VarsReference();

    /// <summary>Step names are labels in the editor and in history; keep them short.</summary>
    internal static void StepName(BranchStep step, ValidationErrors errors)
    {
        if (step.Name is { Length: > FlowProcessorLimits.NameLength })
        {
            errors.TryAdd($"{step.Path}.name", $"Keep the step name to {FlowProcessorLimits.NameLength} characters or fewer.");
        }
    }
}
