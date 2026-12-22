using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using DevEcho.Server.Admin;
using DevEcho.Server.OpenApi;
using Json.Schema;

namespace DevEcho.Tests;

/// <summary>Import from an OpenAPI spec: listing endpoints, and flows whose answers fit the spec's schemas.</summary>
public sealed class OpenApiImportTests : IDisposable
{
    private readonly DevEchoFactory _factory = new();
    private readonly HttpClient _client;

    public OpenApiImportTests() => _client = _factory.CreateClient();

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Orders = """
        openapi: 3.1.0
        info: { title: Orders, version: "2.1" }
        servers:
          - url: https://{region}.example.com/api/{version}/
            variables:
              region: { default: eu }
              version: { default: v2 }
        paths:
          /orders:
            get:
              tags: [Orders]
              summary: List orders.
              parameters:
                - { name: page, in: query, schema: { type: integer } }
              responses:
                "200":
                  description: OK
                  content:
                    application/json:
                      schema:
                        type: object
                        required: [items, total, page]
                        properties:
                          items: { type: array, items: { $ref: "#/components/schemas/Order" } }
                          total: { type: integer }
                          page: { type: integer }
            post:
              tags: [Orders]
              operationId: createOrder
              requestBody:
                content:
                  application/json: { schema: { $ref: "#/components/schemas/Order" } }
              responses:
                "201":
                  description: Created
                  headers:
                    X-Request-Id: { schema: { type: string, format: uuid } }
                  content:
                    application/json: { schema: { $ref: "#/components/schemas/Order" } }
                "422":
                  description: Not valid
                  content:
                    application/problem+json:
                      schema: { type: object, required: [detail], properties: { detail: { type: string } } }
          /orders/{order-id}:
            parameters:
              - { name: order-id, in: path, required: true, schema: { type: integer } }
            get:
              tags: [Orders]
              deprecated: true
              responses:
                "200":
                  description: OK
                  content:
                    application/json:
                      schema: { $ref: "#/components/schemas/Order" }
                      example: { id: 1, note: "uses {{ braces }}" }
                default:
                  description: Error
                  content:
                    application/json: { schema: { type: object, properties: { message: { type: string } } } }
            delete:
              responses:
                "204": { description: Gone }
          /report:
            get:
              responses:
                "200":
                  description: OK
                  content:
                    application/xml: { schema: { $ref: "#/components/schemas/Report" } }
        components:
          schemas:
            Order:
              type: object
              required: [id, reference, status, lines, buyer, payment, unitPrice, parent]
              properties:
                id: { type: integer, readOnly: true }
                secret: { type: string, writeOnly: true }
                reference: { type: string, pattern: "^ORD-[0-9A-F]{8}$" }
                status: { type: string, enum: [new, paid, sent] }
                unitPrice: { type: number, minimum: 5, exclusiveMaximum: 6 }
                quantity: { type: ["integer", "null"], minimum: 10, maximum: 20, multipleOf: 5 }
                discount: { type: integer, minimum: -10, maximum: -5 }
                token: { type: string, minLength: 40, maxLength: 40 }
                code: { type: string, maxLength: 4 }
                createdAt: { type: string, format: date-time }
                due: { type: string, format: date }
                buyer: { $ref: "#/components/schemas/Buyer" }
                lines:
                  type: array
                  minItems: 4
                  items: { type: object, required: [sku], properties: { sku: { type: string }, tags: { type: array, items: { type: string } } } }
                payment:
                  oneOf:
                    - $ref: "#/components/schemas/Card"
                  discriminator: { propertyName: kind, mapping: { card: "#/components/schemas/Card" } }
                parent: { oneOf: [{ type: "null" }, { type: object, properties: { id: { type: integer } } }] }
                children: { type: array, items: { $ref: "#/components/schemas/Order" } }
                "odd \"name\" {{x}}": { type: boolean }
                extra: { type: object, additionalProperties: { type: integer } }
            Person: { type: object, required: [email], properties: { email: { type: string, format: email }, name: { type: string } } }
            Buyer:
              allOf:
                - $ref: "#/components/schemas/Person"
                - { type: object, required: [vip], properties: { vip: { const: true, type: boolean } } }
            Card: { type: object, required: [kind, last4], properties: { kind: { const: card }, last4: { type: string, pattern: "^\\d{4}$" } } }
            Report:
              type: object
              xml: { name: report }
              properties:
                id: { type: integer, xml: { attribute: true } }
                rows: { type: array, xml: { wrapped: true }, items: { type: string, xml: { name: row } } }
        """;

    private async Task<OpenApiSpecDto> ReadAsync(string text)
    {
        var response = await _client.PostAsJsonAsync("/admin/api/openapi/read", new { text }, Ct);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<OpenApiSpecDto>(Ct))!;
    }

    private async Task<FlowImportResult> ImportAsync(object input)
    {
        var response = await _client.PostAsJsonAsync("/admin/api/openapi/import", input, Ct);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<FlowImportResult>(Ct))!;
    }

    private async Task<(HttpResponseMessage Response, JsonNode Body)> SendAsync(HttpMethod method, string path, object? body = null, string? prefer = null)
    {
        using var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
        if (prefer is not null)
        {
            request.Headers.TryAddWithoutValidation("Prefer", prefer);
        }

        var response = await _client.SendAsync(request, Ct);
        return (response, JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!);
    }

    [Fact]
    public async Task Reading_lists_the_endpoints_and_changes_nothing()
    {
        var spec = await ReadAsync(Orders);

        Assert.Equal(("Orders", "2.1", "OpenAPI 3.1", "/api/v2"), (spec.Title, spec.Version, spec.Format, spec.BasePath));
        Assert.Empty(spec.Warnings);
        Assert.Equal(["GET /orders", "POST /orders", "GET /orders/{order-id}", "DELETE /orders/{order-id}", "GET /report"], spec.Endpoints.Select(e => e.Id));
        Assert.Equal(new OpenApiEndpointDto("GET /orders", "GET", "/orders", "List orders", "Orders", false), spec.Endpoints[0]);
        Assert.Equal("createOrder", spec.Endpoints[1].Name);
        Assert.True(spec.Endpoints[2].Deprecated);
        Assert.Null(spec.Endpoints[4].Tag);
        Assert.Empty((await _client.GetFromJsonAsync<JsonArray>("/admin/api/flows", Ct))!);
    }

    [Fact]
    public async Task Answers_fit_the_schema_every_time_and_match_the_call()
    {
        Assert.Equal(5, (await ImportAsync(new { text = Orders })).Created.Count);
        var schemas = Yaml(Orders)["components"]!["schemas"]!;
        // As plain JSON Schema: the parts only OpenAPI knows go.
        schemas.AsObject().Remove("Report");
        schemas["Order"]!["properties"]!["payment"]!.AsObject().Remove("discriminator");
        var schema = JsonSchema.FromText(new JsonObject { ["$ref"] = "#/$defs/Order", ["$defs"] = schemas.DeepClone() }
            .ToJsonString().Replace("#/components/schemas/", "#/$defs/", StringComparison.Ordinal));

        for (var i = 0; i < 10; i++)
        {
            var (response, order) = await SendAsync(HttpMethod.Get, "/api/v2/orders/42");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var document = JsonDocument.Parse(order.ToJsonString());
            var result = schema.Evaluate(document.RootElement, new EvaluationOptions { OutputFormat = OutputFormat.List });
            Assert.True(result.IsValid, order.ToJsonString() + JsonSerializer.Serialize(result));
            Assert.Null(order["secret"]);
            Assert.NotNull(order["odd \"name\" {{x}}"]);
        }

        var (_, page) = await SendAsync(HttpMethod.Get, "/api/v2/orders?page=7");
        Assert.Equal(7, (int)page["page"]!);
        Assert.Equal(page["items"]!.AsArray().Count, (int)page["total"]!);

        var (created, sent) = await SendAsync(HttpMethod.Post, "/api/v2/orders", new { reference = "ORD-\"quoted\"", id = 5 });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.True(Guid.TryParse(created.Headers.GetValues("X-Request-Id").Single(), out _));
        Assert.Equal("ORD-\"quoted\"", (string?)sent["reference"]);

        var gone = await _client.DeleteAsync("/api/v2/orders/42", Ct);
        Assert.Equal(HttpStatusCode.NoContent, gone.StatusCode);

        var report = System.Xml.Linq.XDocument.Parse(await _client.GetStringAsync("/api/v2/report", Ct));
        Assert.Equal("report", report.Root!.Name.LocalName);
        Assert.NotNull(report.Root.Attribute("id"));
        Assert.Equal(2, report.Root.Element("rows")!.Elements("row").Count());
    }

    private static JsonNode Yaml(string text)
    {
        var yaml = new YamlDotNet.Serialization.DeserializerBuilder().WithAttemptingUnquotedStringTypeDeserialization().Build().Deserialize(new StringReader(text));
        return JsonNode.Parse(JsonSerializer.Serialize(yaml))!;
    }

    [Fact]
    public async Task Other_answers_come_with_a_Prefer_header()
    {
        await ImportAsync(new { text = Orders });

        var (invalid, problem) = await SendAsync(HttpMethod.Post, "/api/v2/orders", new { }, "code=422");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);
        Assert.Equal("application/problem+json", invalid.Content.Headers.ContentType!.MediaType);
        Assert.NotNull(problem["detail"]);

        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Post, "/api/v2/orders", new { }, "code=418")).Response.StatusCode);

        // The spec's "default" answers for any code it doesn't list.
        var (error, body) = await SendAsync(HttpMethod.Get, "/api/v2/orders/42", prefer: "code=503");
        Assert.Equal(HttpStatusCode.InternalServerError, error.StatusCode);
        Assert.NotNull(body["message"]);

        // Other uses of the header don't count.
        Assert.Equal(HttpStatusCode.Created, (await SendAsync(HttpMethod.Post, "/api/v2/orders", new { }, "return=minimal")).Response.StatusCode);
    }

    [Fact]
    public async Task Every_answer_waits_and_the_example_request_works()
    {
        await ImportAsync(new { text = Orders });
        var flows = (await _client.GetFromJsonAsync<List<FlowDto>>("/admin/api/flows", Ct))!;

        foreach (var flow in flows)
        {
            Assert.All(flow.Branches, branch =>
            {
                Assert.Equal("delay", branch.Processors![1].Type);
                Assert.Equal(80, (int)branch.Processors[1].Settings!["milliseconds"]!);
                Assert.Equal(25, (int)branch.Processors[1].Settings!["randomMarginPercent"]!);
            });

            var rendered = await _client.PostAsJsonAsync("/admin/api/flows/example", flow.ExampleRequest, Ct);
            var request = await rendered.Content.ReadFromJsonAsync<TestRequestDto>(Ct);
            var test = await _client.PostAsJsonAsync("/admin/api/flows/test", new { flow, request }, Ct);
            var result = (await test.Content.ReadFromJsonAsync<FlowTestResultDto>(Ct))!;
            Assert.Null(result.Error);
            Assert.Equal(0, result.BranchIndex);
            Assert.InRange(result.StatusCode, 200, 299);
        }

        // Callers don't send read-only properties.
        var example = flows.Single(f => f.Method == "POST").ExampleRequest!.Body!;
        Assert.DoesNotContain("\n  \"id\":", example);
        Assert.Contains("\n  \"secret\":", example);
    }

    [Fact]
    public async Task Picks_endpoints_prefix_examples_and_conflicts()
    {
        var picked = new { text = Orders, endpoints = new[] { "GET /orders/{order-id}" }, pathPrefix = "mock/", useExamples = true };
        Assert.Single((await ImportAsync(picked)).Created);
        Assert.Single((await ImportAsync(picked)).Skipped);
        Assert.Single((await ImportAsync(new { picked.text, picked.endpoints, picked.pathPrefix, picked.useExamples, onConflict = "replace" })).Replaced);

        var (_, order) = await SendAsync(HttpMethod.Get, "/mock/orders/42");
        Assert.Equal("""{"id":1,"note":"uses {{ braces }}"}""", order.ToJsonString());

        var none = await _client.PostAsJsonAsync("/admin/api/openapi/import", new { text = Orders, endpoints = Array.Empty<string>() }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, none.StatusCode);
    }

    [Fact]
    public async Task Swagger_2_schemas_that_contain_themselves_and_routes_we_cannot_use()
    {
        const string spec = """
            { "swagger": "2.0", "info": { "title": "Tree", "version": "1" }, "basePath": "/", "produces": ["application/json"],
              "paths": {
                "/tree": { "get": { "responses": { "200": { "description": "ok", "schema": { "$ref": "#/definitions/Node" } } } } },
                "/tree#Action=Two": { "get": { "responses": { "200": { "description": "ok" } } } },
                "/admin/x": { "get": { "responses": { "200": { "description": "ok" } } } },
                "/files/{path*}": { "get": { "responses": { "200": { "description": "ok" } } } } },
              "definitions": { "Node": { "type": "object", "required": ["next", "children"], "properties": {
                "next": { "$ref": "#/definitions/Node" }, "up": { "$ref": "#/definitions/Node" },
                "children": { "type": "array", "items": { "$ref": "#/definitions/Node" } } } } } }
            """;

        var result = await ImportAsync(new { text = spec });

        Assert.Equal(2, result.Created.Count);
        Assert.Equal(["GET /admin/x", "GET /tree#Action=Two"], result.Problems.Select(p => p.Name));
        var (_, tree) = await SendAsync(HttpMethod.Get, "/tree");
        Assert.Equal("""{"next":{},"children":[]}""", tree.ToJsonString());
    }

    [Theory]
    [InlineData("", "empty")]
    [InlineData("hello", "isn't an OpenAPI spec")]
    [InlineData("[{ \"name\": \"A flow\" }]", "isn't an OpenAPI spec")]
    [InlineData("{ \"openapi\": \"3.0.0\", ", "couldn't read")]
    [InlineData("{ \"openapi\": \"3.0.0\", \"info\": { \"title\": \"a\", \"version\": \"1\" }, \"paths\": {} }", "no endpoints")]
    public async Task Says_what_is_wrong_with_a_file_it_cannot_use(string text, string expected)
    {
        var response = await _client.PostAsJsonAsync("/admin/api/openapi/read", new { text }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(expected, (string?)(await response.Content.ReadFromJsonAsync<JsonObject>(Ct))!["errorMessage"]);
    }

    [Fact]
    public async Task Fetches_a_spec_from_an_address_and_follows_redirects()
    {
        await _client.CreateFlowAsync(TestHelpers.Flow("Spec", "GET", "/spec.yaml", TestHelpers.CatchAll(TestHelpers.Status(), TestHelpers.Body(Orders.Replace("{{x}}", "x").Replace("{{ braces }}", "braces")))));
        await _client.CreateFlowAsync(TestHelpers.Flow("Moved", "GET", "/moved", TestHelpers.CatchAll(
            new { statusCode = 302, headers = new[] { new { name = "Location", value = "/spec.yaml" } } })));

        var response = await _client.PostAsJsonAsync("/admin/api/openapi/read", new { url = "http://localhost/moved" }, Ct);
        var spec = (await response.Content.ReadFromJsonAsync<OpenApiSpecDto>(Ct))!;
        Assert.Equal(5, spec.Endpoints.Count);
        Assert.StartsWith("openapi: 3.1.0", spec.Text);

        foreach (var url in new[] { "http://localhost/nothing-here", "file:///etc/passwd", "not a url" })
        {
            var refused = await _client.PostAsJsonAsync("/admin/api/openapi/read", new { url }, Ct);
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        }
    }

    [Theory]
    [InlineData(@"^AC[0-9a-fA-F]{32}$", null, null)]
    [InlineData(@"^\d{2}-\d{2}-\d{2}$", null, null)]
    [InlineData(@"^[A-Z]{2}[0-9]{2} ?[A-Z]{3}$", null, null)]
    [InlineData(@"^[a-z0-9_\-]+$", 12, 20)]
    public void Makes_text_that_matches_simple_patterns(string pattern, int? min, int? max)
    {
        var sample = PatternSample.For(pattern, min, max);
        Assert.NotNull(sample);
        Assert.Matches(pattern, sample);
        Assert.InRange(sample.Length, min ?? 0, max ?? 1000);
    }

    [Theory]
    [InlineData("^(a|b)c$")]
    [InlineData("^[a-z")]
    [InlineData("^a{5000}$")]
    public void Leaves_other_patterns_alone(string pattern) => Assert.Null(PatternSample.For(pattern));
}
