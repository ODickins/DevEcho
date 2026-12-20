using System.Text.Json;
using DevEcho.Server.Data;
using DevEcho.Server.Processing;
using DevEcho.Server.Processing.Validation;

namespace DevEcho.Server.Admin;

/// <summary>
/// A flow's example request: a request that works against it, kept with the flow (and its export) for the Test and Debug
/// dialogs and Copy as cURL. Every value can be a template, so {{ fake.email }} gives a new address each time it's used.
/// </summary>
public static class ExampleRequests
{
    public const int MaxBodyLength = 256 * 1024;
    public const int MaxRows = 100;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string? Serialize(TestRequestDto? example) =>
        IsEmpty(example) ? null : JsonSerializer.Serialize(Clean(example!), Json);

    public static TestRequestDto? Deserialize(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<TestRequestDto>(json, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Size limits and template syntax, under exampleRequest.* paths.</summary>
    public static void Check(TestRequestDto? example, ValidationErrors errors)
    {
        if (IsEmpty(example))
        {
            return;
        }

        if ((example!.Body?.Length ?? 0) > MaxBodyLength)
        {
            errors.Add("exampleRequest.body", $"The example body must be {MaxBodyLength / 1024} KB or less.");
        }

        if ((example.Headers?.Count ?? 0) > MaxRows || (example.Query?.Count ?? 0) > MaxRows)
        {
            errors.Add("exampleRequest", $"Keep the example to {MaxRows} headers and {MaxRows} query values or fewer.");
        }

        CheckTemplate(example.Path, "exampleRequest.path", errors);
        CheckTemplate(example.Body, "exampleRequest.body", errors);
        foreach (var (row, i) in (example.Headers ?? []).Select((r, i) => (r, i)))
        {
            CheckTemplate(row.Value, $"exampleRequest.headers[{i}].value", errors);
        }

        foreach (var (row, i) in (example.Query ?? []).Select((r, i) => (r, i)))
        {
            CheckTemplate(row.Value, $"exampleRequest.query[{i}].value", errors);
        }
    }

    /// <summary>Renders every value, so fake data and other helpers become a request that can be sent.</summary>
    public static TestRequestDto Render(TestRequestDto example, ScribanRenderer renderer, ProcessorContext context)
    {
        string? Render(string? text) => string.IsNullOrEmpty(text) || !text.Contains("{{", StringComparison.Ordinal)
            ? text
            : renderer.Render(text, context);

        return new TestRequestDto(
            example.Method,
            Render(example.Path),
            (example.Query ?? []).Select(r => new KeyValueDto(r.Name, Render(r.Value))).ToList(),
            (example.Headers ?? []).Select(r => new KeyValueDto(r.Name, Render(r.Value))).ToList(),
            Render(example.Body));
    }

    private static bool IsEmpty(TestRequestDto? example) =>
        example is null || (string.IsNullOrWhiteSpace(example.Path) && string.IsNullOrEmpty(example.Body)
            && (example.Headers?.Count ?? 0) == 0 && (example.Query?.Count ?? 0) == 0);

    private static TestRequestDto Clean(TestRequestDto example) => new(
        string.IsNullOrWhiteSpace(example.Method) ? null : example.Method.Trim().ToUpperInvariant(),
        example.Path?.Trim(),
        (example.Query ?? []).Where(r => !string.IsNullOrWhiteSpace(r.Name)).ToList(),
        (example.Headers ?? []).Where(r => !string.IsNullOrWhiteSpace(r.Name)).ToList(),
        string.IsNullOrEmpty(example.Body) ? null : example.Body);

    private static void CheckTemplate(string? text, string path, ValidationErrors errors)
    {
        if (string.IsNullOrEmpty(text) || !text.Contains("{{", StringComparison.Ordinal))
        {
            return;
        }

        var problems = ScribanRenderer.Validate(text);
        if (problems.Count > 0)
        {
            errors.Add(path, "Template error: " + problems[0]);
        }
    }
}
