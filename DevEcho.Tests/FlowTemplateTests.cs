using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DevEcho.Server.Admin;
using DevEcho.Server.Messages;
using DevEcho.Server.Processing.Processors;

namespace DevEcho.Tests;

/// <summary>
/// The ready-made flow templates in seeds/: every file is one valid flow, all of them can be created side by side
/// (no two answer the same method and path), and each one answers a happy path and a failure the way the real service
/// does, as listed in FlowTemplateCases.json.
/// </summary>
public sealed partial class FlowTemplateTests(FlowTemplateTests.Host host) : IClassFixture<FlowTemplateTests.Host>
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    /// <summary>The templates folder the build copies beside the tests (the same files the image ships).</summary>
    public static string TemplatesFolder => Path.Combine(AppContext.BaseDirectory, "seeds");

    public static TheoryData<string> TemplateIds() => new(FlowTemplates.List(TemplatesFolder).Select(t => t.Id));

    public static TheoryData<string> CaseNames() => new(Cases().Select(c => c.Name));

    [Fact]
    public void The_library_holds_templates()
    {
        Assert.True(FlowTemplates.List(TemplatesFolder).Count >= 60, $"No templates found in {TemplatesFolder}.");
    }

    [Theory]
    [MemberData(nameof(TemplateIds))]
    public async Task Template_is_one_valid_flow(string id)
    {
        var text = await File.ReadAllTextAsync(Path.Combine(TemplatesFolder, id + ".json"), TestContext.Current.CancellationToken);
        var flows = JsonSerializer.Deserialize<List<FlowInput>>(text, Web);
        var flow = Assert.Single(flows!);
        Assert.False(string.IsNullOrWhiteSpace(flow.Description), "Every template explains itself in its description.");

        var response = await host.Client.PostAsJsonAsync("/admin/api/flows/validate", flow, TestContext.Current.CancellationToken);
        var result = await response.Content.ReadFromJsonAsync<FlowValidationDto>(TestContext.Current.CancellationToken);
        Assert.True(result!.Valid, $"{id}: {result.ErrorMessage} {JsonSerializer.Serialize(result.Errors)}");
    }

    [Theory]
    [MemberData(nameof(TemplateIds))]
    public async Task Every_branch_waits_like_a_real_service(string id)
    {
        var text = await File.ReadAllTextAsync(Path.Combine(TemplatesFolder, id + ".json"), TestContext.Current.CancellationToken);
        var flow = Assert.Single(JsonSerializer.Deserialize<List<FlowInput>>(text, Web)!);
        Assert.All(flow.Branches!, branch =>
        {
            var processors = branch.Processors!.ToList();
            var delay = Assert.Single(processors, p => p.Type == DelayProcessor.TypeName);
            Assert.True(delay.Enabled);
            var settings = delay.Settings.Deserialize<DelaySettings>(Web)!;
            Assert.Equal(80, settings.Milliseconds);
            Assert.Equal(25, settings.RandomMarginPercent);

            // A validation failure ends the branch, so the wait comes first. Stores are saved before the wait,
            // so a second call made meanwhile already sees them.
            var position = processors.IndexOf(delay);
            Assert.DoesNotContain(processors.Take(position), p => p.Type == "validate-request");
            Assert.DoesNotContain(processors.Skip(position), p => p.Type == "store");
        });
    }

    [Theory]
    [MemberData(nameof(TemplateIds))]
    public async Task Template_example_request_works(string id)
    {
        var text = await File.ReadAllTextAsync(Path.Combine(TemplatesFolder, id + ".json"), TestContext.Current.CancellationToken);
        var flow = Assert.Single(JsonSerializer.Deserialize<List<FlowInput>>(text, Web)!);
        var example = flow.ExampleRequest;
        Assert.NotNull(example);

        // Rendered twice: fake data gives a new request each time, and both work.
        for (var i = 0; i < 2; i++)
        {
            var rendered = await host.Client.PostAsJsonAsync("/admin/api/flows/example", example, TestContext.Current.CancellationToken);
            var renderedText = await rendered.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            Assert.True(rendered.IsSuccessStatusCode, $"{id}: the example didn't render: {renderedText}");
            var request = JsonSerializer.Deserialize<TestRequestDto>(renderedText, Web)!;
            Assert.DoesNotContain("{{", renderedText, StringComparison.Ordinal);

            var test = await host.Client.PostAsJsonAsync("/admin/api/flows/test", new FlowTestInput(flow, request), TestContext.Current.CancellationToken);
            var result = await test.Content.ReadFromJsonAsync<JsonObject>(TestContext.Current.CancellationToken);
            var status = result!["statusCode"]!.GetValue<int>();
            var needsAnId = example.Path!.Contains("ID_FROM_THE_CREATE_CALL", StringComparison.Ordinal);
            Assert.True(needsAnId ? status < 500 : status < 400,
                $"{id}: the example got {status} from branch {result["branchName"]}: {result["body"]}");
            if (!needsAnId)
            {
                Assert.Equal(0, result["branchIndex"]!.GetValue<int>()); // The working request is the first branch.
            }
        }
    }

    [Fact]
    public void Every_template_has_a_happy_and_a_failure_case()
    {
        var cases = Cases().ToList();
        foreach (var template in FlowTemplates.List(TemplatesFolder))
        {
            Assert.True(cases.Any(c => c.Template == template.Id && c.Kind == "happy"), $"{template.Id} has no happy-path case.");
            Assert.True(cases.Any(c => c.Template == template.Id && c.Kind == "failure"), $"{template.Id} has no failure case.");
        }

        Assert.All(cases, c => Assert.True(File.Exists(Path.Combine(TemplatesFolder, c.Template + ".json")), $"Case {c.Name} names a missing template."));
    }

    [Theory]
    [MemberData(nameof(CaseNames))]
    public async Task Template_answers_like_the_service(string name)
    {
        await host.CreateAllAsync();
        var test = Cases().Single(c => c.Name == name);
        if (test.Before is { } before)
        {
            // An earlier call makes something (a payment, an order) whose id this case then uses.
            using var setup = BuildRequest(before);
            using var made = await host.Client.SendAsync(setup, TestContext.Current.CancellationToken);
            var madeBody = await made.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            Assert.True(made.IsSuccessStatusCode, $"{name}: the setup call failed with {(int)made.StatusCode}: {madeBody}");
            JsonNode? captured = JsonNode.Parse(madeBody);
            foreach (var part in before.Capture!.Split('.'))
            {
                captured = int.TryParse(part, out var index) ? captured?[index] : captured?[part];
            }

            var value = captured?.GetValue<string>() ?? throw new InvalidOperationException($"{name}: the setup answer has no {before.Capture}.");
            test = JsonSerializer.Deserialize<TemplateCase>(JsonSerializer.Serialize(test, Web).Replace("{captured}", value, StringComparison.Ordinal), Web)!;
        }

        using var request = BuildRequest(test);
        using var response = await host.Client.SendAsync(request, TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True((int)response.StatusCode == test.Status, $"{name}: expected {test.Status}, got {(int)response.StatusCode}: {body}");
        Assert.Contains(test.Contains ?? string.Empty, body, StringComparison.Ordinal);
        if (response.Content.Headers.ContentType?.MediaType?.Contains("json", StringComparison.OrdinalIgnoreCase) == true && body.Trim().Length > 0)
        {
            // A template that builds JSON by hand must still produce JSON.
            using var _ = JsonDocument.Parse(body);
        }
    }

    [Theory]
    [InlineData("sms/aws-sns")]
    [InlineData("sms/bird")]
    [InlineData("sms/plivo")]
    [InlineData("sms/twilio")]
    [InlineData("sms/vonage")]
    public async Task Sms_templates_post_the_message_to_the_inbox(string id)
    {
        await host.CreateAllAsync();
        await host.Client.DeleteAsync("/admin/api/messages/", TestContext.Current.CancellationToken);

        // A refused message isn't sent, so it doesn't show either.
        using var refused = await host.Client.SendAsync(BuildRequest(Cases().First(c => c.Template == id && c.Kind == "failure")), TestContext.Current.CancellationToken);
        var happy = Cases().First(c => c.Template == id && c.Kind == "happy");
        using var response = await host.Client.SendAsync(BuildRequest(happy), TestContext.Current.CancellationToken);
        var answer = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        var page = await host.Client.GetFromJsonAsync<PostedMessagePageDto>("/admin/api/messages/", TestContext.Current.CancellationToken);
        var item = Assert.Single(page!.Items);
        var message = await host.Client.GetFromJsonAsync<PostedMessageDetailDto>($"/admin/api/messages/{item.Id}", TestContext.Current.CancellationToken);
        Assert.Equal("SMS", message!.Channel);
        var sent = happy.Form is null ? happy.Json!.ToJsonString() : JsonSerializer.Serialize(happy.Form);
        Assert.Contains(JsonSerializer.Serialize(message.Body), sent, StringComparison.Ordinal);
        // Plivo takes several numbers at once and answers with an id for each.
        Assert.All(message.To!.Split(", "), to => Assert.Contains(JsonSerializer.Serialize(to).Trim('"'), sent, StringComparison.Ordinal));
        Assert.All(Assert.Single(message.Details).Value.Split(", "), sid => Assert.Contains(sid, answer, StringComparison.Ordinal));
    }

    /// <summary>
    /// "{base64:user:password}" becomes its base64 form, so the cases file holds readable made-up credentials
    /// instead of encoded strings that secret scanners mistake for real ones.
    /// </summary>
    private static string ExpandHeader(string value) => Base64Token().Replace(value,
        m => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(m.Groups[1].Value)));

    [System.Text.RegularExpressions.GeneratedRegex(@"\{base64:([^}]*)\}")]
    private static partial System.Text.RegularExpressions.Regex Base64Token();

    private static HttpRequestMessage BuildRequest(TemplateCase test)
    {
        var request = new HttpRequestMessage(new HttpMethod(test.Method), test.Path);
        foreach (var (header, value) in test.Headers ?? [])
        {
            request.Headers.TryAddWithoutValidation(header, ExpandHeader(value));
        }

        if (test.Json is not null)
        {
            request.Content = new StringContent(test.Json.ToJsonString(), Encoding.UTF8, test.ContentType ?? "application/json");
        }
        else if (test.Form is not null)
        {
            var pairs = test.Form.SelectMany(kv => kv.Value is JsonArray many
                ? many.Select(v => new KeyValuePair<string, string>(kv.Key, v!.GetValue<string>()))
                : [new KeyValuePair<string, string>(kv.Key, kv.Value!.GetValue<string>())]);
            request.Content = new FormUrlEncodedContent(pairs);
        }
        else if (test.Body is not null)
        {
            request.Content = new StringContent(test.Body, Encoding.UTF8);
            request.Content.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse(test.ContentType ?? "text/plain");
        }

        return request;
    }

    /// <summary>
    /// Templates build bodies by hand from whatever arrives, so junk must give the service's error, never a 500:
    /// each happy-path request is sent again with an empty JSON object, a JSON array, an empty form, no body and plain
    /// text, with and without its headers.
    /// </summary>
    [Theory]
    [MemberData(nameof(TemplateIds))]
    public async Task Template_never_fails_on_junk_bodies(string id)
    {
        await host.CreateAllAsync();
        var happy = Cases().First(c => c.Template == id && c.Kind == "happy");
        var path = happy.Path.Replace("{captured}", "missing", StringComparison.Ordinal);
        Func<HttpContent?>[] bodies =
        [
            () => new StringContent("{}", Encoding.UTF8, "application/json"),
            () => new StringContent("[]", Encoding.UTF8, "application/json"),
            () => new FormUrlEncodedContent([]),
            () => null,
            () => new StringContent("hello", Encoding.UTF8, "text/plain"),
        ];

        // Sent side by side: every template has a Delay step, and one at a time the waits would add up to a minute.
        await Task.WhenAll(new[] { true, false }.SelectMany(withHeaders => bodies.Select(makeBody => SendAsync(withHeaders, makeBody()))));

        async Task SendAsync(bool withHeaders, HttpContent? content)
        {
            using var request = new HttpRequestMessage(new HttpMethod(happy.Method), path) { Content = content };
            foreach (var (header, value) in withHeaders ? happy.Headers ?? [] : [])
            {
                request.Headers.TryAddWithoutValidation(header, ExpandHeader(value));
            }

            using var response = await host.Client.SendAsync(request, TestContext.Current.CancellationToken);
            var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            // SOAP answers faults with 500 on purpose; that's the service's error, not a failure.
            var soapFault = body.Contains("Fault>", StringComparison.Ordinal) && id.StartsWith("soap/", StringComparison.Ordinal);
            Assert.True((int)response.StatusCode < 500 || soapFault,
                $"{id} answered {(int)response.StatusCode} to {content?.Headers.ContentType?.MediaType ?? "no body"} ({(withHeaders ? "with" : "without")} headers): {body}");
        }
    }

    [Fact]
    public async Task Templates_are_listed_with_their_category_and_route()
    {
        var list = await host.Client.GetFromJsonAsync<List<FlowTemplateDto>>("/admin/api/flow-templates", TestContext.Current.CancellationToken);
        var sendGrid = Assert.Single(list!, t => t.Id == "email/sendgrid");
        Assert.Equal("email", sendGrid.Category);
        Assert.Equal("Email", sendGrid.CategoryLabel);
        Assert.Equal("POST", sendGrid.Method);
        Assert.Equal("/v3/mail/send", sendGrid.Path);
        Assert.Equal(FlowTemplates.List(TemplatesFolder).Count, list!.Count);
    }

    [Fact]
    public async Task Creating_a_template_twice_names_the_existing_flow_unless_keep_both()
    {
        await using var factory = new DevEchoFactory();
        var client = factory.CreateClient();
        var created = await client.PostAsJsonAsync("/admin/api/flow-templates/create", new { id = "email/postmark" }, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var flow = await created.Content.ReadFromJsonAsync<FlowDto>(TestContext.Current.CancellationToken);
        Assert.Equal("/email", flow!.PathTemplate);

        var again = await client.PostAsJsonAsync("/admin/api/flow-templates/create", new { id = "email/postmark" }, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        var conflict = await again.Content.ReadFromJsonAsync<JsonObject>(TestContext.Current.CancellationToken);
        Assert.Equal(flow.Id.ToString(), conflict!["flowId"]!.GetValue<string>());
        Assert.Contains("already answers POST /email", conflict["errorMessage"]!.GetValue<string>(), StringComparison.Ordinal);

        var both = await client.PostAsJsonAsync("/admin/api/flow-templates/create", new { id = "email/postmark", keepBoth = true }, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Created, both.StatusCode);
    }

    [Theory]
    [InlineData("email/nope")]
    [InlineData("../appsettings")]
    [InlineData("")]
    public async Task Unknown_templates_are_not_found(string id)
    {
        var response = await host.Client.PostAsJsonAsync("/admin/api/flow-templates/create", new { id }, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private static IEnumerable<TemplateCase> Cases()
    {
        var cases = JsonSerializer.Deserialize<List<TemplateCase>>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlowTemplateCases.json")), Web)!;
        return cases.Select((c, i) => c with { Name = $"{c.Template} {c.Kind} #{i}" });
    }

    /// <summary>A request and what must come back. A Before request has no Template, Status or Contains of its own.</summary>
    private sealed record TemplateCase(
        string? Template,
        string? Kind,
        string Method,
        string Path,
        int Status,
        string? Contains,
        Dictionary<string, string>? Headers,
        JsonNode? Json,
        Dictionary<string, JsonNode?>? Form,
        string? Body,
        string? ContentType,
        TemplateCase? Before = null,
        string? Capture = null,
        string Name = "");

    /// <summary>One server for the whole class, with every template created once.</summary>
    public sealed class Host : IAsyncLifetime
    {
        private readonly DevEchoFactory _factory = new();
        private readonly SemaphoreSlim _gate = new(1, 1);
        private bool _created;

        public HttpClient Client { get; private set; } = null!;

        public ValueTask InitializeAsync()
        {
            Client = _factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
            return ValueTask.CompletedTask;
        }

        /// <summary>Creates every template without keepBoth, so two templates on the same method and path fail here.</summary>
        public async Task CreateAllAsync()
        {
            await _gate.WaitAsync(TestContext.Current.CancellationToken);
            try
            {
                if (_created)
                {
                    return;
                }

                foreach (var template in FlowTemplates.List(TemplatesFolder))
                {
                    var response = await Client.PostAsJsonAsync("/admin/api/flow-templates/create", new { id = template.Id }, TestContext.Current.CancellationToken);
                    var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
                    Assert.True(response.StatusCode == HttpStatusCode.Created, $"{template.Id}: {(int)response.StatusCode} {body}");
                }

                _created = true;
            }
            finally
            {
                _gate.Release();
            }
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            _gate.Dispose();
            await _factory.DisposeAsync();
        }
    }
}
