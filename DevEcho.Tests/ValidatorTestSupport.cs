using System.Text.Json.Nodes;
using DevEcho.Server.Admin;
using DevEcho.Server.Processing;
using DevEcho.Server.Processing.Validation;
using Microsoft.Extensions.DependencyInjection;

namespace DevEcho.Tests;

/// <summary>One in-memory server shared by the validation tests; they only read its validator and registry.</summary>
public sealed class ValidationFixture : IDisposable
{
    public DevEchoFactory Factory { get; } = new();

    public FlowValidator Validator => Factory.Services.GetRequiredService<FlowValidator>();

    public ProcessorRegistry Registry => Factory.Services.GetRequiredService<ProcessorRegistry>();

    public IEnumerable<IProcessorValidator> Validators => Factory.Services.GetServices<IProcessorValidator>();

    /// <summary>Errors for one branch holding these steps, keyed like save's (branches[0].processors[i].key).</summary>
    public Dictionary<string, string[]> Check(params ProcessorStepDto[] steps)
    {
        var errors = new ValidationErrors();
        Validator.ValidateBranch(steps, "branches[0]", errors);
        return errors.ToDictionary();
    }

    /// <summary>Errors for a branch of Response setup followed by one step of this type and settings.</summary>
    public Dictionary<string, string[]> CheckOne(string type, string settingsJson) =>
        Check(Setup(), Step(type, settingsJson));

    public static ProcessorStepDto Setup(string json = """{ "statusCode": 200 }""") => Step("response-setup", json);

    public static ProcessorStepDto Step(string type, string settingsJson = "{}", bool enabled = true, string? name = null) =>
        new(type, enabled, JsonNode.Parse(settingsJson)!.AsObject(), name);

    public static ProcessorStepDto Body(string template = "ok") =>
        Step("scriban-body", $$"""{ "template": {{JsonValue.Create(template)!.ToJsonString()}}, "contentType": "text/plain" }""");

    public void Dispose() => Factory.Dispose();
}

[CollectionDefinition(Name)]
public sealed class ValidationCollection : ICollectionFixture<ValidationFixture>
{
    public const string Name = "validation";
}
