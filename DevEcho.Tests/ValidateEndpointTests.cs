using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DevEcho.Server.Admin;
using DevEcho.Server.Processing;
using DevEcho.Server.Processing.Validation;
using static DevEcho.Tests.TestHelpers;

namespace DevEcho.Tests;

/// <summary>POST /flows/validate, the 400s from save / test / import, and coverage of every processor.</summary>
[Collection(ValidationCollection.Name)]
public sealed class ValidateEndpointTests(ValidationFixture fixture)
{
    private HttpClient Client() => fixture.Factory.CreateClient();

    private static object BadFlow() => Flow("Bad", "GET", "/validate-me", CatchAll(Status(),
        Step("webhook", new { url = "not a url", timeoutMs = 50 }),
        Body("{{ request.path }}")));

    [Fact]
    public async Task Validate_answers_200_with_no_errors_for_a_good_flow()
    {
        using var client = Client();
        var response = await client.PostAsJsonAsync("/admin/api/flows/validate", Flow("Good", "GET", "/fine", CatchAll(Status(), Body("ok"))), cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = (await response.Content.ReadFromJsonAsync<JsonObject>(cancellationToken: TestContext.Current.CancellationToken))!;
        Assert.True((bool)body["valid"]!);
        Assert.Null(body["errorMessage"]);
        Assert.Empty(body["errors"]!.AsObject());
    }

    [Fact]
    public async Task Validate_answers_200_with_the_errors_save_would_give()
    {
        using var client = Client();
        var response = await client.PostAsJsonAsync("/admin/api/flows/validate", BadFlow(), cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = (await response.Content.ReadFromJsonAsync<JsonObject>(cancellationToken: TestContext.Current.CancellationToken))!;
        Assert.False((bool)body["valid"]!);
        Assert.Equal("2 fields need fixing.", (string?)body["errorMessage"]);
        var errors = body["errors"]!.AsObject();
        Assert.Equal(["branches[0].processors[1].timeoutMs", "branches[0].processors[1].url"], errors.Select(e => e.Key).Order());

        var saved = await client.PostAsJsonAsync("/admin/api/flows", BadFlow(), cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, saved.StatusCode);
        var problem = (await saved.Content.ReadFromJsonAsync<JsonObject>(cancellationToken: TestContext.Current.CancellationToken))!;
        Assert.Equal("2 fields need fixing.", (string?)problem["errorMessage"]);
        Assert.Equal(errors.ToJsonString(), problem["errors"]!.ToJsonString());

        // Nothing was saved.
        var flows = await client.GetFromJsonAsync<JsonArray>("/admin/api/flows", cancellationToken: TestContext.Current.CancellationToken);
        Assert.DoesNotContain(flows!, f => (string?)f!["pathTemplate"] == "/validate-me");
    }

    [Fact]
    public async Task Validate_checks_the_flow_fields_too()
    {
        using var client = Client();
        var response = await client.PostAsJsonAsync("/admin/api/flows/validate", Flow("", "GET", "/admin/x", CatchAll(Status())), cancellationToken: TestContext.Current.CancellationToken);
        var errors = (await response.Content.ReadFromJsonAsync<JsonObject>(cancellationToken: TestContext.Current.CancellationToken))!["errors"]!.AsObject();
        Assert.True(errors.ContainsKey("name"));
        Assert.Equal("Paths starting with /admin are reserved for the admin UI and API.", (string?)errors["pathTemplate"]![0]);
    }

    [Fact]
    public async Task Update_test_and_import_return_the_same_400()
    {
        using var client = Client();
        var created = await client.CreateFlowAsync(Flow("Edit me", "GET", "/edit-me", CatchAll(Status(), Body("ok"))));

        var put = await client.PutAsJsonAsync($"/admin/api/flows/{created.Id}", BadFlow(), cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, put.StatusCode);
        Assert.Equal("2 fields need fixing.", (string?)(await put.Content.ReadFromJsonAsync<JsonObject>(cancellationToken: TestContext.Current.CancellationToken))!["errorMessage"]);

        var test = await client.PostAsJsonAsync("/admin/api/flows/test", new { flow = BadFlow(), request = new { method = "GET", path = "/validate-me" } }, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, test.StatusCode);
        Assert.Equal("2 fields need fixing.", (string?)(await test.Content.ReadFromJsonAsync<JsonObject>(cancellationToken: TestContext.Current.CancellationToken))!["errorMessage"]);

        var missing = await client.PostAsJsonAsync("/admin/api/flows/test", new { flow = BadFlow() }, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("Send both a flow and a request.", (string?)(await missing.Content.ReadFromJsonAsync<JsonObject>(cancellationToken: TestContext.Current.CancellationToken))!["errorMessage"]);

        var import = await client.PostAsJsonAsync("/admin/api/flows/import", new[] { BadFlow() }, cancellationToken: TestContext.Current.CancellationToken);
        var result = (await import.Content.ReadFromJsonAsync<FlowImportResult>(cancellationToken: TestContext.Current.CancellationToken))!;
        var problem = Assert.Single(result.Problems);
        Assert.Equal("2 fields need fixing.", problem.ErrorMessage);
        Assert.True(problem.Errors.ContainsKey("branches[0].processors[1].url"));
    }

    [Fact]
    public void Every_registered_processor_has_a_validator()
    {
        var missing = fixture.Registry.All.Where(p => !fixture.Validator.HasValidator(p.Type)).Select(p => p.Type).ToList();
        Assert.Empty(missing);

        // And no validator is left over for a processor that doesn't exist.
        var types = fixture.Registry.All.Select(p => p.Type).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.All(fixture.Validators, v => Assert.Contains(v.Type, types));
        Assert.Equal(52, fixture.Registry.All.Count);
    }

    /// <summary>A step added with the form's defaults saves as is, unless the form needs something typed in first.</summary>
    [Fact]
    public void Default_settings_pass_unless_a_required_field_has_no_default()
    {
        var checkedTypes = new List<string>();
        foreach (var processor in fixture.Registry.All)
        {
            var settings = new JsonObject();
            foreach (var field in processor.Fields.Where(f => f.Default is not null))
            {
                settings[field.Key] = field.Default!.DeepClone();
            }

            var scope = new SettingsScope(settings, "step", processor.Fields, new ValidationErrors(), processor.DefaultSettings);
            if (processor.Fields.Any(f => f.Required && scope.IsVisible(f.Key) && scope.IsEmpty(f.Key)))
            {
                continue;
            }

            // Around it: a body writer before (Conditional response and Cut the body short need one) and a step after
            // (a Begin needs something to cover).
            List<ProcessorStepDto> steps = processor.Type == "response-setup"
                ? [new ProcessorStepDto(processor.Type, true, settings), ValidationFixture.Body()]
                : processor.IsBodyWriter
                    ? [ValidationFixture.Setup(), new ProcessorStepDto(processor.Type, true, settings), ValidationFixture.Step("delay")]
                    : [ValidationFixture.Setup(), ValidationFixture.Body(), new ProcessorStepDto(processor.Type, true, settings), ValidationFixture.Step("delay")];

            var errors = fixture.Check([.. steps]);
            Assert.True(errors.Count == 0, $"{processor.Type}: " + string.Join("; ", errors.Select(e => $"{e.Key}: {string.Join(" ", e.Value)}")));
            checkedTypes.Add(processor.Type);
        }

        // Most processors work straight from their defaults; the rest need e.g. a URL, a file or a secret.
        Assert.True(checkedTypes.Count >= 18, string.Join(", ", checkedTypes));
    }
}
