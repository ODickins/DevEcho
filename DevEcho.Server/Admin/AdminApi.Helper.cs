using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using DevEcho.Server.Calls;
using DevEcho.Server.Data;
using DevEcho.Server.Echo;
using DevEcho.Server.Flows;
using DevEcho.Server.Processing;
using DevEcho.Server.Processing.Validation;
using DevEcho.Server.State;
using Microsoft.Extensions.Options;

namespace DevEcho.Server.Admin;

/// <param name="Flow">The flow as it stands in the editor (saved or not). Gives the name, method and path.</param>
/// <param name="Branch">The branch being edited, as in the editor.</param>
/// <param name="ProcessorIndex">Position of the processor being written in <paramref name="Branch"/>'s list. Every enabled step before it runs first.</param>
/// <param name="Request">The sample request. Leave it out to use the flow's method and path with no body.</param>
/// <param name="Template">The template to render. Leave it out to get only the state.</param>
/// <param name="ContentType">The body's content type; when it says JSON, the output is checked as JSON.</param>
/// <param name="FakeOutsideCalls">Webhooks, email and proxies pretend instead of calling out. On unless switched off.</param>
/// <param name="Field">The setting being written, e.g. "url" or "rules.reply", so names only it sees (job, message, tick...) get sample values.</param>
/// <param name="Expression">The template is an expression without braces (Set variables, Paginate); the output is its value as JSON.</param>
public sealed record TemplatePreviewInput(
    FlowInput? Flow,
    BranchDto? Branch,
    int ProcessorIndex,
    TestRequestDto? Request,
    string? Template,
    string? ContentType,
    bool FakeOutsideCalls = true,
    Guid? FlowId = null,
    string? Field = null,
    bool Expression = false);

/// <summary>A template that isn't part of a branch, such as a value in the example request: it has no request or earlier steps to read.</summary>
public sealed record TemplateRenderInput(string? Template, string? ContentType = null, bool Expression = false);

public sealed record TemplateStepDto(string Type, string Name, bool Success, string? Note);

public sealed record TemplateCheckDto(
    IReadOnlyList<TemplateMessage> ParseErrors,
    string? Output,
    string? RenderError,
    bool? IsJson,
    string? JsonError,
    IReadOnlyList<MissingPath> Missing,
    bool? IsXml = null,
    string? XmlError = null);

/// <param name="State">What the template sees, as JSON: request, response, previous, steps, flow, branch, vars, store.</param>
/// <param name="VarSources">For each name in vars, the step that last set it.</param>
/// <param name="Problem">Set when the steps before could not all run (a step failed or stopped the branch).</param>
public sealed record TemplatePreviewDto(
    JsonObject State,
    IReadOnlyDictionary<string, string> VarSources,
    IReadOnlyList<TemplateStepDto> Steps,
    string? Problem,
    TemplateCheckDto? Check,
    double DurationMs);

public static partial class AdminApi
{
    private const int MaxHelperSteps = 200;

    /// <summary>The Scriban template helper: works out the state a template sees and renders a draft against it.</summary>
    private static void MapTemplateHelper(RouteGroupBuilder api)
    {
        api.MapGet("/templates/functions", () => Results.Ok(TemplateFunctions.Catalogue));

        api.MapPost("/templates/render", (TemplateRenderInput input, ScribanRenderer renderer, StateStore store, IServiceProvider services) =>
            Results.Ok(Check(
                renderer.RenderTraced(input.Template ?? string.Empty, StandaloneContext("GET", store, services), expression: input.Expression),
                input.ContentType,
                input.Expression)));

        api.MapPost("/templates/preview", async (TemplatePreviewInput input, FlowRunner runner, ScribanRenderer renderer, FlowCache cache,
            FlowCalls calls, IOptionsMonitor<DevEchoOptions> options, TimeProvider time, CancellationToken ct) =>
        {
            if (input.Flow is null || input.Branch is null)
            {
                return ValidationProblem(new Dictionary<string, string[]> { ["flow"] = ["Send the flow and the branch."] });
            }

            var processors = input.Branch.Processors ?? [];
            if (input.ProcessorIndex < 0 || input.ProcessorIndex > processors.Count)
            {
                return ValidationProblem(new Dictionary<string, string[]> { ["processorIndex"] = ["The processor is not in this branch."] });
            }

            var watch = Stopwatch.StartNew();

            // Only the steps before the one being written matter, so run a copy of the branch holding just those,
            // with its conditions left out: the helper is for this branch whatever the sample request looks like.
            var before = processors.Take(input.ProcessorIndex).ToList();
            var branch = input.Branch with
            {
                Name = string.IsNullOrWhiteSpace(input.Branch.Name) ? "Branch" : input.Branch.Name,
                Enabled = true,
                Conditions = [],
                Processors = before,
            };
            var flowInput = input.Flow with
            {
                Name = string.IsNullOrWhiteSpace(input.Flow.Name) ? "Flow" : input.Flow.Name,
                PathTemplate = string.IsNullOrWhiteSpace(input.Flow.PathTemplate) ? "/" : input.Flow.PathTemplate,
                Branches = [branch],
            };

            // A step can name the flow it calls the way files do. One that names none we have says so when it runs.
            (await calls.ForAsync(input.FlowId, ct)).Link(flowInput, new ValidationErrors());

            CompiledFlowAndRequest prepared;
            try
            {
                var requestInput = input.Request ?? new TestRequestDto(null, SamplePath(flowInput.PathTemplate!), [], [], null);
                requestInput = requestInput with { Method = string.IsNullOrWhiteSpace(requestInput.Method) ? SampleMethod(flowInput.Method) : requestInput.Method };
                var (compiled, request, _, _) = PrepareTest(flowInput, requestInput, input.FlowId, time);
                prepared = new CompiledFlowAndRequest(compiled, request);
            }
            catch (ArgumentException ex)
            {
                return ValidationProblem(new Dictionary<string, string[]> { ["pathTemplate"] = [ex.Message] });
            }

            var run = runner.Start(prepared.Flow, prepared.Request, RunMode.Preview, forceBranchIndex: 0, flows: await cache.LookupAsync(ct));
            if (run is null)
            {
                return ValidationProblem(new Dictionary<string, string[]> { ["branch"] = ["The branch could not be prepared."] });
            }

            run.Context.FakeOutsideCalls = input.FakeOutsideCalls;
            var sources = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            // Never stop inside a called flow: the template belongs to this one. MaxCalls keeps that short.
            while (!run.Finished && (run.Steps.Count < MaxHelperSteps || run.Frames.Count > 1))
            {
                var seen = run.Context.Variables.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
                await runner.StepAsync(run, options.CurrentValue.MaxCapturedBodyLength, ct);
                var name = run.Steps[^1].Name;
                foreach (var (key, value) in run.Context.Variables)
                {
                    if (!seen.TryGetValue(key, out var old) || !ReferenceEquals(old, value))
                    {
                        sources[key] = name;
                    }
                }
            }

            string? problem = null;
            if (run.Error is not null)
            {
                problem = $"A step before this one failed, so later values may be missing. {run.Error}";
            }
            else if (run.Context.Stopped)
            {
                problem = $"\"{run.Steps[^1].Name}\" stopped the branch with this sample, so later steps did not run: {run.Context.StopReason}";
            }

            // Some settings see names their own step sets while it runs. They have no value yet, so they get sample ones.
            var step = input.ProcessorIndex < processors.Count ? processors[input.ProcessorIndex] : null;
            var samples = TemplateSamples.For(step?.Type, input.Field, run.Context);
            var globals = new Dictionary<string, object?>(samples.Globals);
            if (OutgoingSecrets.Samples(step?.Settings) is { } secretNames)
            {
                globals[OutgoingSecrets.FieldKey] = secretNames;
            }

            foreach (var (key, value) in samples.Variables)
            {
                run.Context.Variables[key] = value;
                sources[key] = "This step";
            }

            TemplateCheckDto? check = null;
            if (input.Template is not null)
            {
                check = Check(renderer.RenderTraced(input.Template, run.Context, globals, input.Expression), input.ContentType, input.Expression);
            }

            // Anything held for the store is thrown away: previews never change it.
            var state = ScribanRenderer.DescribeState(run.Context, globals);
            run.Context.Store.Rollback();

            return Results.Ok(new TemplatePreviewDto(
                state,
                sources,
                run.Steps.Select(s => new TemplateStepDto(s.Type, s.Name, s.Success, s.Error ?? s.Note)).ToList(),
                problem,
                check,
                Math.Round(watch.Elapsed.TotalMilliseconds, 2)));
        });
    }

    private sealed record CompiledFlowAndRequest(Flows.CompiledFlow Flow, Requests.RequestData Request);

    /// <summary>What a template on its own runs with: helpers and fake data, an empty request, and a store it can't change.</summary>
    private static ProcessorContext StandaloneContext(string method, StateStore store, IServiceProvider services) => new()
    {
        Request = BuildTestRequest(new TestRequestDto(method, "/example", [], [], null)),
        Flow = new Flow { Id = Guid.Empty, Name = "Example request" },
        Services = services,
        Mode = RunMode.Preview,
        Store = new StoreTransaction(store, dryRun: true),
    };

    private static TemplateCheckDto Check(TemplateTrace trace, string? contentType, bool expression = false)
    {
        if (expression)
        {
            // An expression's value is shown as JSON for reading; it isn't a body to check.
            return new TemplateCheckDto(trace.ParseErrors, trace.Output, trace.RenderError, null, null, trace.Missing);
        }

        bool? isJson = null;
        string? jsonError = null;
        var output = trace.Output;
        // A JSON content type is always checked. With none set we check output that looks like JSON. Any other type
        // (text/plain, XML, CSV...) isn't checked as JSON.
        var hasType = !string.IsNullOrWhiteSpace(contentType);
        var wantsJson = hasType && contentType!.Contains("json", StringComparison.OrdinalIgnoreCase);
        var looksJson = output is not null && (output.TrimStart().StartsWith('{') || output.TrimStart().StartsWith('['));
        if (output is not null && (wantsJson || (!hasType && looksJson)))
        {
            try
            {
                using var _ = JsonDocument.Parse(output);
                isJson = true;
            }
            catch (JsonException ex)
            {
                isJson = false;
                jsonError = ex.LineNumber is { } line
                    ? $"Line {line + 1}, column {(ex.BytePositionInLine ?? 0) + 1}: {FirstSentence(ex.Message)}"
                    : FirstSentence(ex.Message);
            }
        }

        // XML types (text/xml, application/soap+xml...) are checked as XML, and so is output that starts with "<" when no type is set.
        bool? isXml = null;
        string? xmlError = null;
        if (output is not null && (Processing.Xml.XmlTools.IsXmlType(contentType) || (!hasType && output.TrimStart().StartsWith('<'))))
        {
            try
            {
                Processing.Xml.XmlTools.Parse(output);
                isXml = true;
            }
            catch (System.Xml.XmlException ex)
            {
                isXml = false;
                xmlError = ex.Message;
            }
        }

        return new TemplateCheckDto(trace.ParseErrors, output, trace.RenderError, isJson, jsonError, trace.Missing, isXml, xmlError);
    }

    private static string FirstSentence(string message)
    {
        foreach (var marker in new[] { " Path:", " LineNumber:" })
        {
            var cut = message.IndexOf(marker, StringComparison.Ordinal);
            if (cut > 0)
            {
                message = message[..cut];
            }
        }

        return message.TrimEnd(' ', '|');
    }

    private static string SampleMethod(string? method) =>
        string.IsNullOrWhiteSpace(method) || method.Equals("ANY", StringComparison.OrdinalIgnoreCase) ? "GET" : method.Trim().ToUpperInvariant();

    /// <summary>The path template with each {name} filled with "sample", so route values have something in them.</summary>
    private static string SamplePath(string template) =>
        System.Text.RegularExpressions.Regex.Replace(template, @"\{[^}]+\}", "sample");
}
