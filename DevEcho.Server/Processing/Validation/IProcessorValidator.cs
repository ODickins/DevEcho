using System.Text.Json.Nodes;

namespace DevEcho.Server.Processing.Validation;

/// <summary>
/// A processor's own save-time rules: anything that would fail or quietly misbehave when a request runs.
/// One per processor type. Implementations in this assembly are registered automatically
/// (<see cref="ValidationServiceCollectionExtensions.AddProcessorValidation"/>); a validator elsewhere is registered with
/// <c>services.AddSingleton&lt;IProcessorValidator, MyValidator&gt;()</c>.
/// </summary>
/// <remarks>
/// The generic checks from the processor's <see cref="IProcessor.Fields"/> have already run when <see cref="Validate"/> is
/// called: required fields, number ranges, select choices, on/off values, header names, template and expression syntax.
/// Hidden fields (VisibleWhen not met) are skipped there; use <see cref="SettingsScope.IsVisible"/> to do the same.
/// </remarks>
public interface IProcessorValidator
{
    /// <summary>The processor type this validator checks, e.g. "webhook".</summary>
    string Type { get; }

    /// <summary>Select values that older flows saved and the processor still reads, per field key. They pass the choice check.</summary>
    IReadOnlyDictionary<string, IReadOnlyList<string>> LegacyOptions => NoLegacyOptions.Value;

    void Validate(SettingsScope settings, StepContext step);
}

internal static class NoLegacyOptions
{
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> Value = new Dictionary<string, IReadOnlyList<string>>();
}

/// <summary>One step of a branch, as sent by the editor.</summary>
/// <param name="Processor">Null when the type is unknown.</param>
public sealed record BranchStep(int Index, string Type, IProcessor? Processor, bool Enabled, JsonObject Settings, string? Name, string Path)
{
    public bool Is(string type) => string.Equals(Type, type, StringComparison.OrdinalIgnoreCase);

    public bool IsBodyWriter => Processor?.IsBodyWriter == true;

    /// <summary>A select or text setting, or what the processor uses when it's missing.</summary>
    public string? Text(string key) =>
        SettingsScope.AsText(Settings.ContainsKey(key) ? Settings[key] : Processor?.DefaultSettings?[key]);

    /// <summary>"Step 3 (Webhook)" or "Step 3 (my name)", for messages that point at another step.</summary>
    public string Label => $"Step {Index + 1} ({(string.IsNullOrWhiteSpace(Name) ? Processor?.Name ?? Type : Name.Trim())})";
}

/// <summary>Where a step sits in its branch, for rules that depend on the steps around it.</summary>
public sealed record StepContext(BranchStep Step, IReadOnlyList<BranchStep> Branch)
{
    public IEnumerable<BranchStep> Earlier => Branch.Take(Step.Index);

    public IEnumerable<BranchStep> Later => Branch.Skip(Step.Index + 1);
}
