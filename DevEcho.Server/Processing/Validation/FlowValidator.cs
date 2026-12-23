using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using DevEcho.Server.Admin;
using DevEcho.Server.Calls;

namespace DevEcho.Server.Processing.Validation;

/// <summary>
/// Checks a branch's processor steps: the generic field checks (<see cref="FieldRules"/>), then each processor's own
/// <see cref="IProcessorValidator"/>, then the branch-wide <see cref="BranchRules"/>. The single place save, test, debug,
/// import, seed and the validate endpoint get their answers from.
/// </summary>
public sealed class FlowValidator
{
    private readonly ProcessorRegistry _registry;
    private readonly SecretProtector _secrets;
    private readonly Dictionary<string, IProcessorValidator> _validators;
    private readonly ConcurrentDictionary<string, JsonObject?> _defaults = new(StringComparer.OrdinalIgnoreCase);

    public FlowValidator(ProcessorRegistry registry, IEnumerable<IProcessorValidator> validators, SecretProtector secrets)
    {
        _registry = registry;
        _secrets = secrets;
        _validators = new Dictionary<string, IProcessorValidator>(StringComparer.OrdinalIgnoreCase);
        foreach (var validator in validators)
        {
            _validators[validator.Type] = validator;
        }
    }

    public bool HasValidator(string type) => _validators.ContainsKey(type);

    /// <summary>Checks one branch's steps. <paramref name="prefix"/> is the branch's path, e.g. branches[0].</summary>
    public void ValidateBranch(IReadOnlyList<ProcessorStepDto?>? processors, string prefix, ValidationErrors errors)
    {
        var steps = (processors ?? [])
            .Select((p, i) =>
            {
                var type = p?.Type?.Trim() ?? string.Empty;
                _registry.TryGet(type, out var processor);
                return new BranchStep(i, type, processor, i == 0 || p?.Enabled == true, p?.Settings ?? new JsonObject(), p?.Name,
                    $"{prefix}.processors[{i}]");
            })
            .ToList();

        foreach (var step in steps)
        {
            ValidateStep(step, steps, errors);
        }

        BranchRules.Apply(steps, prefix, errors);
    }

    /// <summary>Checks one step's settings: generic field checks, then the processor's own rules.</summary>
    public void ValidateStep(BranchStep step, IReadOnlyList<BranchStep> branch, ValidationErrors errors)
    {
        BranchRules.StepName(step, errors);
        if (step.Processor is not { } processor)
        {
            errors.TryAdd($"{step.Path}.type", step.Type.Length == 0 ? "Pick a processor type." : $"Unknown processor type '{step.Type}'.");
            return;
        }

        var defaults = _defaults.GetOrAdd(processor.Type, _ => processor.DefaultSettings);
        var scope = new SettingsScope(step.Settings, step.Path, processor.Fields, errors, defaults);
        _validators.TryGetValue(processor.Type, out var validator);
        FieldRules.Apply(scope, validator?.LegacyOptions);
        SecretRules.Apply(scope, processor, _secrets);
        if (validator is not null)
        {
            try
            {
                validator.Validate(scope, new StepContext(step, branch));
            }
            catch (Exception ex)
            {
                errors.TryAdd($"{step.Path}.type", $"We couldn't check this step's settings: {ex.Message}");
            }
        }

        FieldRules.ReadProblems(scope, processor);
    }
}

public static class ValidationServiceCollectionExtensions
{
    /// <summary>Registers <see cref="FlowValidator"/> and every <see cref="IProcessorValidator"/> in this assembly.</summary>
    public static IServiceCollection AddProcessorValidation(this IServiceCollection services)
    {
        var types = typeof(FlowValidator).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IProcessorValidator).IsAssignableFrom(t))
            .OrderBy(t => t.Name, StringComparer.Ordinal);
        foreach (var type in types)
        {
            services.AddSingleton(typeof(IProcessorValidator), type);
        }

        services.AddSingleton<FlowValidator>();
        return services;
    }
}
