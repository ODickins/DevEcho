using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DevEcho.Server.Admin;
using DevEcho.Server.Processing.Processors;
using static DevEcho.Tests.TestHelpers;

namespace DevEcho.Tests;

/// <summary>Check response: the final answer held against an OpenAPI spec.</summary>
public sealed class CheckResponseTests : IDisposable
{
    private readonly DevEchoFactory _factory = new();
    private readonly HttpClient _client;

    public CheckResponseTests() => _client = _factory.CreateClient();

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Pets = """
        openapi: 3.0.3
        info: { title: Pets, version: "1" }
        servers: [{ url: "https://example.com/api/v3" }]
        paths:
          /pets/{id}:
            get:
              responses:
                "200":
                  description: OK
                  headers:
                    X-Rate-Left: { required: true, schema: { type: integer } }
                  content:
                    application/json: { schema: { $ref: "#/components/schemas/Pet" } }
                4XX: { $ref: "#/components/responses/Problem" }
            delete:
              responses:
                "204": { description: Gone }
          /pets/mine:
            get:
              responses:
                "200":
                  description: Mine
                  content: { application/json: { schema: { type: array, items: { $ref: "#/components/schemas/Pet" } } } }
        components:
          responses:
            Problem:
              description: Error
              content: { application/problem+json: { schema: { type: object, required: [title], properties: { title: { type: string } } } } }
          schemas:
            Pet:
              type: object
              required: [id, name, secret]
              properties:
                id: { type: integer, minimum: 0, exclusiveMinimum: true }
                name: { type: string, example: Rex }
                nickname: { type: string, nullable: true }
                mood: { type: string, nullable: true, enum: [happy, sad] }
                size: { type: string, nullable: true, enum: [small, null] }
                born: { type: string, format: date-time }
                secret: { type: string, writeOnly: true }
                example: { type: string }
                friends: { type: array, items: { $ref: "#/components/schemas/Pet" } }
                owner:
                  nullable: true
                  allOf: [{ $ref: "#/components/schemas/Owner" }]
            Owner: { type: object, required: [email], properties: { email: { type: string } } }
        """;

    private int _asked;

    private static object Json(string body, string contentType = "application/json") => Body(body, contentType);

    private static object Check(string spec, string onMismatch = "report", string? prefix = null) =>
        Step("check-response", new { openApi = spec, onMismatch, pathPrefix = prefix });

    private static object WithHeaders(int status, params (string Name, string Value)[] headers) =>
        new { statusCode = status, headers = headers.Select(h => new { name = h.Name, value = h.Value }) };

    private static string? Mismatch(HttpResponseMessage response) =>
        response.Headers.TryGetValues(CheckResponseProcessor.MismatchHeader, out var values) ? values.Single() : null;

    /// <summary>Answers GET /pets/7 with a body, and gives what the check said about it.</summary>
    private async Task<(HttpResponseMessage Response, List<string> Problems, string? Note)> AskAsync(string body, string spec = Pets, string contentType = "application/json")
    {
        // A path of its own per question, so a test can ask more than one.
        var prefix = $"/ask{++_asked}";
        await _client.CreateFlowAsync(Flow("Pet", "GET", prefix + "/pets/{id}",
            CatchAll(WithHeaders(200, ("X-Rate-Left", "5")), Json(body, contentType), Check(spec, prefix: prefix))));
        var response = await _client.GetAsync(prefix + "/pets/7", Ct);
        await _client.WaitForHistoryAsync(1, $"?search={prefix}/");
        var step = await LastStepAsync();
        return (response, (step["problems"] as JsonArray ?? []).Select(p => (string)p!).ToList(), (string?)step["note"]);
    }

    private async Task<JsonNode> LastStepAsync()
    {
        var entry = (await _client.WaitForHistoryAsync(1)).Items[0];
        return (await _client.GetFromJsonAsync<HistoryDetailDto>($"/admin/api/history/{entry.Id}", Ct))!.Steps!.AsArray()[^1]!;
    }

    [Theory]
    [InlineData("""{ "id": 7, "name": "Rex", "nickname": null, "mood": null, "owner": null, "born": "2026-01-02T03:04:05Z", "friends": [{ "id": 8, "name": "Ada" }] }""")]
    [InlineData("""{ "id": 7, "name": "Rex", "mood": "sad", "owner": { "email": "a@b.c" }, "extra": true }""")]
    public async Task An_answer_that_fits_goes_out_untouched(string body)
    {
        var (response, problems, note) = await AskAsync(body);

        Assert.Empty(problems);
        Assert.Null(Mismatch(response));
        Assert.Equal("Matches 200 of GET /pets/{id}", note);
    }

    [Theory]
    [InlineData("""{ "id": "7", "name": "Rex" }""", "body/id")]
    [InlineData("""{ "id": 0, "name": "Rex" }""", "body/id")]
    [InlineData("""{ "id": 7 }""", "name")]
    [InlineData("""{ "id": 7, "name": "Rex", "born": "yesterday" }""", "body/born")]
    [InlineData("""{ "id": 7, "name": "Rex", "example": 1 }""", "body/example")]
    [InlineData("""{ "id": 7, "name": "Rex", "mood": "hungry" }""", "body/mood")]
    [InlineData("""{ "id": 7, "name": "Rex", "owner": {} }""", "email")]
    [InlineData("""{ "id": 7, "name": "Rex", "friends": [{ "id": 1, "name": "Ada" }, { "id": 2 }] }""", "body/friends/1")]
    [InlineData("""{ "id": 7, "name": """, "not valid JSON")]
    [InlineData("""{ "id": 7, "id": 8, "name": "Rex" }""", "twice")]
    [InlineData("", "body is empty")]
    public async Task An_answer_that_differs_goes_out_flagged(string body, string expected)
    {
        var (response, problems, note) = await AskAsync(body);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(body, await response.Content.ReadAsStringAsync(Ct));
        Assert.Contains(expected, Mismatch(response));
        Assert.Contains(expected, Assert.Single(problems));
        Assert.StartsWith("Doesn't match GET /pets/{id}", note);
        var tagged = await _client.WaitForHistoryAsync(1, $"?tag={Uri.EscapeDataString(CheckResponseProcessor.MismatchTag)}");
        Assert.False(tagged.Items[0].HasError);
    }

    [Fact]
    public async Task A_choice_that_was_not_taken_is_not_reported()
    {
        // "owner" is null, which only one of its two choices allows; the wrong id is the only problem.
        var (_, problems, _) = await AskAsync("""{ "id": "7", "name": "Rex", "owner": null }""");
        Assert.StartsWith("body/id", Assert.Single(problems));
    }

    [Fact]
    public async Task Status_header_and_content_type_are_checked()
    {
        await _client.CreateFlowAsync(Flow("Pet", "ANY", "/api/v3/pets/{id}",
            Branch("Header", [Condition("query", "case", "equals", "header")], WithHeaders(200, ("X-Rate-Left", "many")), Json("""{ "id": 1, "name": "a" }"""), Check(Pets)),
            Branch("Missing", [Condition("query", "case", "equals", "missing")], WithHeaders(200), Json("""{ "id": 1, "name": "a" }"""), Check(Pets)),
            Branch("Type", [Condition("query", "case", "equals", "type")], WithHeaders(200, ("X-Rate-Left", "1")), Json("hi", "text/plain"), Check(Pets)),
            Branch("Range", [Condition("query", "case", "equals", "range")], WithHeaders(418), Json("""{ "title": "Tea" }""", "application/problem+json"), Check(Pets)),
            Branch("Status", [Condition("query", "case", "equals", "status")], WithHeaders(503), Json("{}"), Check(Pets)),
            CatchAll(WithHeaders(204), Check(Pets))));

        Assert.Contains("header X-Rate-Left", Mismatch(await _client.GetAsync("/api/v3/pets/1?case=header", Ct)));
        Assert.Equal("Header X-Rate-Left is missing.", Mismatch(await _client.GetAsync("/api/v3/pets/1?case=missing", Ct)));
        Assert.Equal("The content type is text/plain. The spec has application/json.", Mismatch(await _client.GetAsync("/api/v3/pets/1?case=type", Ct)));
        Assert.Null(Mismatch(await _client.GetAsync("/api/v3/pets/1?case=range", Ct)));
        Assert.Equal("The spec has no 503 answer for GET /pets/{id}.", Mismatch(await _client.GetAsync("/api/v3/pets/1?case=status", Ct)));
        Assert.Null(Mismatch(await _client.DeleteAsync("/api/v3/pets/1", Ct)));
        Assert.Equal("The spec has /pets/{id}, but no PUT for it.", Mismatch(await _client.PutAsync("/api/v3/pets/1", null, Ct)));
        // A fixed path goes before one with a parameter: "mine" is a list.
        Assert.Contains("array", Mismatch(await _client.GetAsync("/api/v3/pets/mine?case=missing", Ct)));
    }

    [Fact]
    public async Task A_path_prefix_replaces_the_specs_servers()
    {
        await _client.CreateFlowAsync(Flow("Gone", "DELETE", "/mock/pets/{id}", CatchAll(Status("204"), Check(Pets, prefix: "/mock/"))));
        Assert.Null(Mismatch(await _client.DeleteAsync("/mock/pets/1", Ct)));

        await _client.CreateFlowAsync(Flow("Other", "DELETE", "/other/pets/{id}", CatchAll(Status("204"), Check(Pets))));
        Assert.Equal("The spec has no path for /other/pets/1.", Mismatch(await _client.DeleteAsync("/other/pets/1", Ct)));
    }

    [Fact]
    public async Task It_can_answer_500_instead()
    {
        await _client.CreateFlowAsync(Flow("Pet", "GET", "/pets/{id}",
            CatchAll(WithHeaders(200, ("X-Rate-Left", "5")), Json("""{ "id": "x" }"""), Check(Pets, "fail"))));

        var response = await _client.GetAsync("/pets/1", Ct);
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        var message = (string)(await response.Content.ReadFromJsonAsync<JsonNode>(Ct))!["errorMessage"]!;
        Assert.StartsWith("The answer doesn't match the spec.", message);
        Assert.Contains("body/id", message);
        Assert.Equal(2, (await LastStepAsync())["problems"]!.AsArray().Count);
        var entry = (await _client.WaitForHistoryAsync(1)).Items[0];
        Assert.True(entry.HasError);
        Assert.Contains(CheckResponseProcessor.MismatchTag, entry.Tags);
    }

    [Fact]
    public async Task An_answer_from_an_earlier_step_is_checked_too()
    {
        await _client.CreateFlowAsync(Flow("Pet", "GET", "/pets/{id}",
            CatchAll(WithHeaders(200), Step("auth-check", new { mode = "apiKey", headerName = "X-Key", apiKeys = "k", onFailure = "401" }), Json("{}"), Check(Pets))));

        // Auth check answers plain JSON, where the spec wants problem+json for any 4xx.
        var response = await _client.GetAsync("/pets/1", Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains("application/problem+json", Mismatch(response));

        var entry = (await _client.WaitForHistoryAsync(1)).Items[0];
        var steps = (await _client.GetFromJsonAsync<HistoryDetailDto>($"/admin/api/history/{entry.Id}", Ct))!.Steps!;
        Assert.Equal(4, steps.AsArray().Count);
        Assert.True((bool)steps[2]!["skipped"]!);
        Assert.False((bool)steps[3]!["skipped"]!);
        Assert.StartsWith("Doesn't match", (string?)steps[3]!["note"]);
    }

    [Fact]
    public async Task Compressed_answers_are_unpacked_and_broken_ones_left_alone()
    {
        await _client.CreateFlowAsync(Flow("Packed", "GET", "/pets/{id}", CatchAll(WithHeaders(200, ("X-Rate-Left", "1")),
            Json("""{ "id": "{{ string.pad_right "x" 5000 }}", "name": "a" }"""), Step("compress", new { encoding = "gzip" }), Check(Pets))));
        using var request = new HttpRequestMessage(HttpMethod.Get, "/pets/1");
        request.Headers.Add("Accept-Encoding", "gzip");
        var response = await _client.SendAsync(request, Ct);
        Assert.Equal("gzip", Assert.Single(response.Content.Headers.ContentEncoding));
        Assert.Contains("body/id", Mismatch(response));

        await _client.CreateFlowAsync(Flow("Broken", "GET", "/broken", CatchAll(WithHeaders(200), Json("{}"),
            Step("fault-injection", new { when = "always", fault = "truncate" }), Check(Pets))));
        await Assert.ThrowsAnyAsync<Exception>(async () => await (await _client.GetAsync("/broken", Ct)).Content.ReadAsStringAsync(Ct));
        await _client.WaitForHistoryAsync(2);
        Assert.Equal("Not checked: the answer is broken on purpose", (string?)(await LastStepAsync())["note"]);
    }

    [Fact]
    public async Task Swagger_2_works_too()
    {
        const string swagger = """
            swagger: "2.0"
            info: { title: Old, version: "1" }
            basePath: /v1
            produces: [application/json]
            paths:
              /pets/{id}:
                get:
                  responses:
                    200: { description: OK, schema: { $ref: "#/definitions/Pet" } }
            definitions:
              Pet: { type: object, required: [name], properties: { name: { type: string } } }
            """;
        var (_, problems, _) = await AskAsync("""{ "name": 1 }""", swagger);
        Assert.StartsWith("body/name", Assert.Single(problems));
    }

    [Fact]
    public async Task A_base_schema_that_lists_its_own_children_does_not_go_round_in_circles()
    {
        const string spec = """
            openapi: 3.0.0
            info: { title: Pets, version: "1" }
            paths:
              /pets/{id}:
                get:
                  responses:
                    "200": { description: OK, content: { application/json: { schema: { $ref: "#/components/schemas/Pet" } } } }
            components:
              schemas:
                Pet: { type: object, required: [kind], properties: { kind: { type: string } }, oneOf: [{ $ref: "#/components/schemas/Cat" }, { $ref: "#/components/schemas/Dog" }] }
                Cat: { allOf: [{ $ref: "#/components/schemas/Pet" }, { type: object, properties: { lives: { type: integer } } }] }
                Dog: { allOf: [{ $ref: "#/components/schemas/Pet" }, { type: object, properties: { barks: { type: boolean } } }] }
            """;
        Assert.Empty((await AskAsync("""{ "kind": "cat", "lives": 9 }""", spec)).Problems);
    }

    [Fact]
    public async Task References_outside_the_spec_are_never_fetched()
    {
        var asked = false;
        using var listener = new HttpListener();
        var port = FreePort();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        _ = listener.GetContextAsync().ContinueWith(_ => asked = true, TaskContinuationOptions.OnlyOnRanToCompletion);

        var spec = Spec($$"""{ "$ref": "http://127.0.0.1:{{port}}/pet.json" }""", "{}");
        var (_, problems, note) = await AskAsync("""{ "id": 1 }""", spec);

        Assert.Empty(problems);
        Assert.Contains($"not checked: http://127.0.0.1:{port}/pet.json", note);
        Assert.False(asked);
    }

    /// <summary>Specs made to keep us busy, use up memory, or crash the server.</summary>
    [Theory]
    [InlineData("doubling")]
    [InlineData("chain")]
    [InlineData("aliases")]
    [InlineData("own-anchor")]
    [InlineData("long-alias")]
    [InlineData("slow-pattern")]
    [InlineData("many-slow-patterns")]
    [InlineData("unique-items")]
    public async Task A_hostile_spec_is_turned_down_quickly(string kind)
    {
        var watch = Stopwatch.StartNew();
        switch (kind)
        {
            case "doubling":
                // Every level checks the next one twice: 2^60 checks for a body of 60 braces.
                var twice = Spec("""{ "$ref": "#/components/schemas/A" }""",
                    """{ "A": { "anyOf": [{ "properties": { "x": { "$ref": "#/components/schemas/A" }, "y": false } }, { "properties": { "x": { "$ref": "#/components/schemas/A" }, "z": false } }] } }""");
                var body = string.Concat(Enumerable.Repeat("{\"x\":", 60)) + "1" + new string('}', 60);
                Assert.Contains("too much work", Assert.Single((await AskAsync(body, twice)).Problems));
                break;
            case "chain":
                var links = string.Join(",", Enumerable.Range(0, 4000).Select(i => $$"""  "S{{i}}": { "allOf": [{ "$ref": "#/components/schemas/S{{i + 1}}" }] }"""));
                var (response, problems, _) = await AskAsync("{}", Spec("""{ "$ref": "#/components/schemas/S0" }""", $"{{ {links}, \"S4000\": {{}} }}"));
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.Contains("build on each other", Assert.Single(problems));
                break;
            case "aliases":
                var yaml = "openapi: 3.0.0\npaths: {}\nx0: &x0 [1,1,1,1,1,1,1,1,1,1]\n" + string.Concat(Enumerable.Range(1, 9)
                    .Select(i => $"x{i}: &x{i} [{string.Join(",", Enumerable.Repeat($"*x{i - 1}", 10))}]\n"));
                Assert.Contains("aliases repeat too much", await SaveErrorAsync(yaml));
                break;
            case "long-alias":
                // Few values, but a megabyte each.
                var repeated = $"swagger: '2.0'\nx: &x {new string('a', 1_000_000)}\npaths: {{}}\ny: [{string.Join(",", Enumerable.Repeat("*x", 100_000))}]\n";
                Assert.Contains("aliases repeat too much", await SaveErrorAsync(repeated));
                break;
            case "slow-pattern":
                Assert.Contains("takes too long", Assert.Single((await AskAsync($"\"{new string('a', 40)}!\"", Spec("""{ "type": "string", "pattern": "^(a+)+$" }""", "{}"))).Problems));
                break;
            case "many-slow-patterns":
                // Each one stays under the limit for a single text.
                var texts = string.Join(",", Enumerable.Range(0, 5000).Select(i => $"\"{new string('a', 18)}{i}\""));
                Assert.Contains("too much work", Assert.Single((await AskAsync($"[{texts}]", Spec("""{ "items": { "pattern": "^(a+)+$" } }""", "{}"))).Problems));
                break;
            case "unique-items":
                Assert.Contains("too much work", Assert.Single((await AskAsync($"[{string.Join(",", Enumerable.Range(0, 100_000))}]", Spec("""{ "uniqueItems": true }""", "{}"))).Problems));
                break;
            case "own-anchor":
                Assert.Contains("could not be read", await SaveErrorAsync("openapi: 3.0.0\npaths: &p\n  /a: *p\n"));
                break;
        }

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), $"Took {watch.Elapsed}.");
    }

    [Fact]
    public async Task A_pattern_only_javascript_reads_is_left_out()
    {
        var (_, problems, note) = await AskAsync("5", Spec("""{ "type": "string", "pattern": "^\\p{Script=Latin}+$" }""", "{}"));
        Assert.StartsWith("body: Value is", Assert.Single(problems));
        Assert.Contains("not checked: the pattern", note);
    }

    [Theory]
    [InlineData("", "required")]
    [InlineData("hello: there", "no paths")]
    [InlineData("{ nope", "could not be read")]
    public async Task A_spec_we_cannot_use_is_refused_on_save(string spec, string expected) =>
        Assert.Contains(expected, await SaveErrorAsync(spec), StringComparison.OrdinalIgnoreCase);

    [Fact]
    public async Task It_goes_at_the_end_and_only_once()
    {
        Assert.Contains("Move this step to the end. Step 3", await SaveErrorAsync(Check(Pets), Json("{}")));
        Assert.Contains("needs only one", await SaveErrorAsync(Check(Pets), Check(Pets)));
        await _client.CreateFlowAsync(Flow("Note", "GET", "/note", CatchAll(Status(), Check(Pets), Step("note", new { text = "Hi" }))));
    }

    [Fact]
    public async Task Validate_request_reads_the_same_specs()
    {
        // "secret" is required when writing, unlike in an answer, and the path has the server's prefix.
        var spec = Pets.Replace("    delete:", "    put: { requestBody: { content: { application/json: { schema: { $ref: \"#/components/schemas/Pet\" } } } }, responses: {} }\n    delete:", StringComparison.Ordinal);
        await _client.CreateFlowAsync(Flow("Put", "PUT", "/api/v3/pets/{id}", CatchAll(Status(), Step("validate-request", new { mode = "openApi", openApi = spec }), Body("ok"))));

        var missing = await _client.PutAsJsonAsync("/api/v3/pets/1", new { id = 1, name = "a", nickname = (string?)null }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Contains("secret", await missing.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.OK, (await _client.PutAsJsonAsync("/api/v3/pets/1", new { id = 1, name = "a", secret = "s", nickname = (string?)null }, Ct)).StatusCode);
    }

    [Fact]
    public async Task Import_can_add_the_check_with_only_the_flows_part_of_the_spec()
    {
        var result = await (await _client.PostAsJsonAsync("/admin/api/openapi/import", new { text = Pets, checkAnswers = true }, Ct)).Content.ReadFromJsonAsync<FlowImportResult>(Ct);
        Assert.Empty(result!.Problems);
        var flows = await (await _client.PostAsJsonAsync("/admin/api/flows/export", new { }, Ct)).Content.ReadFromJsonAsync<JsonArray>(Ct)!;
        var get = flows!.Single(f => (string?)f!["method"] == "GET" && ((string)f["pathTemplate"]!).EndsWith("{id}", StringComparison.Ordinal))!;
        var own = JsonNode.Parse((string)get["branches"]![0]!["processors"]!.AsArray()[^1]!["settings"]!["openApi"]!)!;
        Assert.Equal(["/pets/{id}"], own["paths"]!.AsObject().Select(p => p.Key));
        Assert.Equal(["Owner", "Pet"], own["components"]!["schemas"]!.AsObject().Select(p => p.Key).Order());

        for (var i = 0; i < 5; i++)
        {
            foreach (var (path, code) in new[] { ("/api/v3/pets/7", 0), ("/api/v3/pets/mine", 0), ("/api/v3/pets/7", 400) })
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, path);
                if (code > 0)
                {
                    request.Headers.Add("Prefer", $"code={code}");
                }

                Assert.Null(Mismatch(await _client.SendAsync(request, Ct)));
            }
        }
    }

    [Fact]
    public async Task Import_leaves_out_what_is_deep_inside_a_huge_schema()
    {
        // S0 has S1 in it, and so on; each is a few KB, so they don't all fit.
        var padding = string.Join(",", Enumerable.Range(0, 60).Select(i => $"\"property{i}\": {{ \"type\": \"string\", \"maxLength\": 100 }}"));
        var schemas = string.Join(",", Enumerable.Range(0, 100).Select(i =>
            $$"""
            "S{{i}}": { "type": "object", "properties": { "n": { "type": "integer" }, "next": { "oneOf": [{ "type": "string" }, { "$ref": "#/components/schemas/S{{(i + 1) % 100}}" }] }, {{padding}} } }
            """));
        var text = Spec("""{ "$ref": "#/components/schemas/S0" }""", $"{{ {schemas} }}");
        await _client.PostAsJsonAsync("/admin/api/openapi/import", new { text, checkAnswers = true }, Ct);
        var flow = (await (await _client.PostAsJsonAsync("/admin/api/flows/export", new { }, Ct)).Content.ReadFromJsonAsync<JsonArray>(Ct))![0]!;
        var own = (string)flow["branches"]![0]!["processors"]!.AsArray()[^1]!["settings"]!["openApi"]!;
        Assert.InRange(own.Length, 50_000, 200_000);
        Assert.Contains("x-left-out", own);

        static string Nested(int depth) => string.Concat(Enumerable.Repeat("{ \"next\": ", depth)) + "{ \"n\": \"text\" }" + string.Concat(Enumerable.Repeat(" }", depth));
        Assert.Contains("body/next/n", Assert.Single((await AskAsync(Nested(1), own)).Problems));
        var (_, problems, note) = await AskAsync(Nested(40), own);
        Assert.Empty(problems);
        Assert.Contains("not checked: parts that import left out", note);
    }

    [Fact]
    public async Task What_import_leaves_out_never_makes_an_answer_wrong()
    {
        var text = Spec("""
            { "not": { "$ref": "other.json#/A" }, "allOf": [{ "$ref": "other.json#/B" }], "unevaluatedProperties": false,
              "properties": { "a": { "oneOf": [{ "$ref": "other.json#/C" }, { "type": "string" }] }, "b": { "type": "integer" } } }
            """, "{}");
        await _client.PostAsJsonAsync("/admin/api/openapi/import", new { text, checkAnswers = true, pathPrefix = "/{tenant}/v1" }, Ct);
        var flow = (await (await _client.PostAsJsonAsync("/admin/api/flows/export", new { }, Ct)).Content.ReadFromJsonAsync<JsonArray>(Ct))![0]!;
        Assert.Null(Mismatch(await _client.GetAsync("/acme/v1/pets/3", Ct)));

        var own = (string)flow["branches"]![0]!["processors"]!.AsArray()[^1]!["settings"]!["openApi"]!;
        foreach (var spec in new[] { text, own.Replace("/{tenant}/v1", "", StringComparison.Ordinal) })
        {
            Assert.StartsWith("body/b", Assert.Single((await AskAsync("""{ "a": "x", "b": "y", "c": 1 }""", spec)).Problems));
        }
    }

    [Fact]
    public async Task The_debugger_goes_on_to_the_check_after_a_step_answered()
    {
        var flow = Flow("Pet", "GET", "/pets/{id}",
            CatchAll(WithHeaders(200), Step("auth-check", new { mode = "apiKey", headerName = "X-Key", apiKeys = "k", onFailure = "401" }), Json("{}"), Check(Pets)));
        var session = (await (await _client.PostAsJsonAsync("/admin/api/debug", new { flow, request = new { method = "GET", path = "/pets/1" } }, Ct)).Content.ReadFromJsonAsync<JsonNode>(Ct))!;
        for (var i = 0; i < 3; i++)
        {
            Assert.False((bool)session["finished"]!);
            session = (await (await _client.PostAsync($"/admin/api/debug/{session["sessionId"]}/step", null, Ct)).Content.ReadFromJsonAsync<JsonNode>(Ct))!;
        }

        Assert.True((bool)session["finished"]!);
        Assert.Equal(4, session["steps"]!.AsArray().Count);
        Assert.NotEmpty(session["steps"]![3]!["problems"]!.AsArray());
    }

    private Task<string> SaveErrorAsync(string spec) => SaveErrorAsync(Check(spec));

    private async Task<string> SaveErrorAsync(params object[] steps)
    {
        var response = await _client.PostAsJsonAsync("/admin/api/flows", Flow("Bad", "GET", "/bad", CatchAll(Status(), steps)), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        return System.Text.RegularExpressions.Regex.Unescape(await response.Content.ReadAsStringAsync(Ct));
    }

    private static string Spec(string schema, string schemas) => $$"""
        { "openapi": "3.1.0", "info": { "title": "T", "version": "1" },
          "paths": { "/pets/{id}": { "get": { "responses": { "200": { "description": "OK", "content": { "application/json": { "schema": {{schema}} } } } } } } },
          "components": { "schemas": {{schemas}} } }
        """;

    private static int FreePort()
    {
        using var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }
}
