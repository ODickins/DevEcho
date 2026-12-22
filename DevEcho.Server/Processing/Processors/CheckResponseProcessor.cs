using System.Text.Json.Nodes;
using DevEcho.Server.OpenApi;

namespace DevEcho.Server.Processing.Processors;

public sealed class CheckResponseSettings
{
    public string? OpenApi { get; set; }
    public string? PathPrefix { get; set; }

    /// <summary>"report" sends the answer and flags it in History; "fail" sends a 500 that says what's wrong instead.</summary>
    public string OnMismatch { get; set; } = "report";
}

/// <summary>
/// Holds the answer that is about to go out against an OpenAPI spec, so a mock that no longer looks like the real API
/// gets noticed. It runs last, also when an earlier step already answered (an Auth check's 401, say).
/// </summary>
public sealed class CheckResponseProcessor : Processor<CheckResponseSettings>
{
    public const string TypeName = "check-response";

    /// <summary>The History tag a request gets when its answer doesn't match.</summary>
    public const string MismatchTag = "spec mismatch";

    /// <summary>Tells callers, such as a test, that the answer doesn't match. Only sent when diagnostic headers are on.</summary>
    public const string MismatchHeader = "X-DevEcho-Spec-Mismatch";

    public override string Type => TypeName;
    public override string Name => "Check response";
    public override string Category => ProcessorCategories.Checks;
    public override string Description => "Compares the final answer with an OpenAPI spec: status, headers, content type and JSON body. Flags it in History, or fails the request, when they differ.";
    public override bool RunsLast => true;

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        Field.Code("openApi", "OpenAPI description", "",
            "Paste an OpenAPI 3 or Swagger 2.0 document (JSON or YAML). We find the operation by the request's method and path.") with { Required = true },
        Field.Text("pathPrefix", "Path prefix", "", "The start of the request's path that isn't in the spec, e.g. /api/v3. Leave empty to use the spec's server addresses."),
        Field.Select("onMismatch", "When they differ", ["report=Send the answer, flag it in History", "fail=Answer 500 with what's wrong"],
            $"Flagged requests are tagged \"{MismatchTag}\" and the answer gets an {MismatchHeader} header."),
    ];

    protected override Task ExecuteAsync(ProcessorContext context, CheckResponseSettings settings, CancellationToken cancellationToken)
    {
        var request = context.Request;
        var response = context.Response;
        var skipped = CorsProcessor.IsPreflight(request.Method, request.Headers) ? "it's a browser's CORS preflight"
            : response.Fault != ResponseFault.None ? "the answer is broken on purpose"
            : response.WebSocket is not null ? "it's a WebSocket"
            : null;
        if (skipped is not null)
        {
            context.StepNote = $"Not checked: {skipped}";
            return Task.CompletedTask;
        }

        AnswerCheckResult result;
        try
        {
            var contract = OpenApiContract.Parse(settings.OpenApi ?? string.Empty);
            result = AnswerCheck.Run(contract, request.Method, request.Path, settings.PathPrefix, response);
        }
        catch (OpenApiSpecException ex)
        {
            result = new AnswerCheckResult(null, [ex.Message], []);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Something in a spec we didn't think of. The answer itself is fine, so it isn't lost over this.
            result = new AnswerCheckResult(null, [$"We couldn't check the answer: {ex.Message}"], []);
        }

        var remarks = result.Remarks.Count == 0 ? string.Empty : $" ({string.Join("; ", result.Remarks)})";
        if (result.Problems.Count == 0)
        {
            context.StepNote = $"Matches {response.StatusCode} of {result.Operation}{remarks}";
            return Task.CompletedTask;
        }

        context.StepProblems = result.Problems;
        if (!context.Tags.Contains(MismatchTag, StringComparer.OrdinalIgnoreCase))
        {
            context.Tags.Add(MismatchTag);
        }

        var more = result.Problems.Count - 1;
        var summary = result.Problems[0] + (more > 0 ? $" (and {more} more)" : string.Empty);
        if (settings.OnMismatch == "fail")
        {
            throw new ProcessorException($"The answer doesn't match the spec. {string.Join(" ", result.Problems.Take(5).Select(p => p.EndsWith('.') ? p : p + "."))}"
                + (result.Problems.Count > 5 ? $" And {result.Problems.Count - 5} more." : string.Empty));
        }

        response.Headers[MismatchHeader] = summary;
        context.StepNote = $"Doesn't match {result.Operation ?? "the spec"}: {summary}{remarks}";
        return Task.CompletedTask;
    }
}
