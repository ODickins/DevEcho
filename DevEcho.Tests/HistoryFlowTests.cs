using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DevEcho.Server.Admin;
using DevEcho.Server.Data;
using DevEcho.Server.History;
using static DevEcho.Tests.TestHelpers;

namespace DevEcho.Tests;

/// <summary>Making a flow from a recorded request: what it answers, and what is left behind.</summary>
public sealed class HistoryFlowTests : IDisposable
{
    /// <summary>Made up, and put together here so secret scanners don't take it for a real one.</summary>
    private static readonly string Jwt = string.Join('.', new[] { """{"alg":"none"}""", """{"sub":"sam"}""", "not a signature" }
        .Select(part => Convert.ToBase64String(Encoding.UTF8.GetBytes(part)).TrimEnd('=')));

    private static readonly string BasicSignIn = Convert.ToBase64String("sam:not-real"u8);

    private readonly DevEchoFactory _factory = new();
    private readonly HttpClient _client;

    public HistoryFlowTests() => _client = _factory.CreateClient();

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<Guid> RecordAsync(HttpMethod method, string url, HttpContent? content = null, params (string Name, string Value)[] headers)
    {
        var before = (await _client.GetFromJsonAsync<HistoryPageDto>("/admin/api/history", Ct))!.Items.Count;
        using var request = new HttpRequestMessage(method, url) { Content = content };
        foreach (var (name, value) in headers)
        {
            request.Headers.TryAddWithoutValidation(name, value);
        }

        await _client.SendAsync(request, Ct);
        return (await _client.WaitForHistoryAsync(before + 1)).Items[0].Id;
    }

    private static StringContent Json(string body) => new(body, Encoding.UTF8, "application/json");

    private async Task<HistoryFlowDto> DraftAsync(Guid id, string query = "") =>
        (await _client.GetFromJsonAsync<HistoryFlowDto>($"/admin/api/history/{id}/flow{query}", Ct))!;

    private static string TemplateOf(FlowInput flow) => flow.Branches![0].Processors![1].Settings!["template"]!.GetValue<string>();

    [Fact]
    public async Task A_request_nothing_matched_becomes_a_flow_that_answers_it()
    {
        var id = await RecordAsync(HttpMethod.Post, "/api/sms/send?dry=true", Json("""{"to":"someone","count":1.10}"""), ("X-Api-Version", "2"));
        var draft = await DraftAsync(id, "?copyAnswer=true");

        Assert.False(draft.CanCopyAnswer); // Our 404 repeats the request; it is never the starting point.
        Assert.Null(draft.Overlap);
        Assert.Equal("POST /api/sms/send", draft.Flow.Name);
        await _client.CreateFlowAsync(draft.Flow);

        var answer = await _client.PostAsync("/api/sms/send", Json("{}"), Ct);
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.Equal("OK", JsonNode.Parse(await answer.Content.ReadAsStringAsync(Ct))!["message"]!.GetValue<string>());

        var example = draft.Flow.ExampleRequest!;
        Assert.Equal("/api/sms/send", example.Path);
        Assert.Equal(new KeyValueDto("dry", "true"), Assert.Single(example.Query!));
        Assert.Contains(new KeyValueDto("x-api-version", "2"), example.Headers!);
        Assert.Contains("1.10", example.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Secrets_never_reach_the_flow()
    {
        var body = $$"""
            {
              "user": "sam", "password": "hunter2", "cardNumber": 4111111111111111,
              "credentials": { "id": "abc", "parts": ["one-part"] },
              "settings": [{ "name": "db-password", "value": "swordfish" }],
              "note": "use Bearer abcdef123456 please", "link": "https://sam:letmein@example.com/?api_key=k123",
              "nested": "{\"clientSecret\":\"inner-secret\"}", "opaque": "{{Jwt}}"
            }
            """;
        var id = await RecordAsync(HttpMethod.Post, $"/hooks/{Jwt}/password-reset/9f3c1?access_token=t0ps3cret&page=2", Json(body),
            ("Authorization", "Basic " + BasicSignIn), ("Cookie", "sid=cookie-value"), ("X-Acme-Thing", "custom-value"));
        var draft = await DraftAsync(id);
        var text = JsonSerializer.Serialize(draft);

        foreach (var secret in new[]
                 {
                     "eyJ", "9f3c1", "t0ps3cret", BasicSignIn, "cookie-value", "custom-value", "hunter2", "4111", "\"abc\"", "one-part",
                     "swordfish", "abcdef123456", "letmein", "k123", "inner-secret",
                 })
        {
            Assert.DoesNotContain(secret, text, StringComparison.Ordinal);
        }

        Assert.Equal("/hooks/{value}/password-reset/{value2}", draft.Flow.PathTemplate);
        Assert.Contains("sam", draft.Flow.ExampleRequest!.Body, StringComparison.Ordinal);
        Assert.Contains(new KeyValueDto("page", "2"), draft.Flow.ExampleRequest.Query!);
        foreach (var name in new[] { "path", "access_token", "authorization", "cookie", "x-acme-thing", "password", "cardNumber", "nested" })
        {
            Assert.Contains(name, draft.HiddenInRequest);
        }

        // The masked path still answers the original request.
        await _client.CreateFlowAsync(draft.Flow);
        var again = await _client.PostAsync($"/hooks/{Jwt}/password-reset/9f3c1", Json("{}"), Ct);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
    }

    [Fact]
    public async Task Form_and_xml_bodies_lose_their_secrets_too()
    {
        var form = await RecordAsync(HttpMethod.Post, "/token", new FormUrlEncodedContent(
            [new("grant_type", "client_credentials"), new("client_secret", "form-secret"), new("scope", "a b")]));
        var formBody = (await DraftAsync(form)).Flow.ExampleRequest!.Body!;
        Assert.Equal("grant_type=client_credentials&client_secret=REDACTED&scope=a%20b", formBody);

        var xml = await RecordAsync(HttpMethod.Post, "/soap", new StringContent(
            """<!-- pw: comment-secret --><Login apiKey="attr-secret"><User>sam</User><wsse:Password xmlns:wsse="urn:x" Type="t">xml-secret</wsse:Password><add key="password" value="pair-secret"/></Login>""",
            Encoding.UTF8, "text/xml"));
        var xmlBody = (await DraftAsync(xml)).Flow.ExampleRequest!.Body!;
        Assert.Contains("<User>sam</User>", xmlBody, StringComparison.Ordinal);
        Assert.DoesNotContain("-secret", xmlBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Json_sent_as_a_form_is_read_as_json()
    {
        var id = await RecordAsync(HttpMethod.Post, "/curl", new StringContent("""{"pin":1234,"text":"a=%7B%7B 6 * 7 %7D%7D"}""", Encoding.UTF8, "application/x-www-form-urlencoded"));
        var example = (await DraftAsync(id)).Flow.ExampleRequest!;
        Assert.Contains(new KeyValueDto("content-type", "application/json"), example.Headers!);
        var body = JsonNode.Parse((await RenderAsync(example)).Body!)!;
        Assert.Equal(0, body["pin"]!.GetValue<int>());
        Assert.Equal("a=%7B%7B 6 * 7 %7D%7D", body["text"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("connect with password=\"two words\" now", "two words")]
    [InlineData("Password: hunter2", "hunter2")]
    [InlineData("https://a.example/?next=https%3A%2F%2Fb.example%3Ftoken%3Dabc", "abc")]
    [InlineData("Server=db;User Id=sam;Pwd=hunter2;", "hunter2")]
    [InlineData("-----BEGIN RSA PRIVATE KEY-----\nabc/def\n-----END RSA PRIVATE KEY-----", "abc/def")]
    public void Secrets_inside_text_are_hidden(string text, string secret) =>
        Assert.DoesNotContain(secret, SecretScrubber.CleanText(text, out _), StringComparison.Ordinal);

    [Fact]
    public void Hostile_bodies_are_read_quickly()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        const int Depth = 30_000;
        new SecretScrubber().Xml(string.Concat(Enumerable.Repeat("<a>", Depth)) + string.Concat(Enumerable.Repeat("</a>", Depth)));
        foreach (var part in new[] { "a=", "eyJaaaaa.", "://a:", "-----BEGIN PRIVATE KEY-----", "Bearer ", "[", "\"", "%253D", "Aa1-" })
        {
            var text = string.Concat(Enumerable.Repeat(part, 256 * 1024 / part.Length));
            SecretScrubber.CleanText(text, out _);
            new SecretScrubber().Json(JsonSerializer.Serialize(new { text }));
        }

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"Took {watch.Elapsed}.");
    }

    [Fact]
    public void Escaped_text_always_renders_as_it_was()
    {
        var random = new Random(42);
        const string Alphabet = "{{{}}}%-~\"\\ \na1";
        for (var i = 0; i < 5_000; i++)
        {
            var text = new string(Enumerable.Range(0, random.Next(1, 24)).Select(_ => Alphabet[random.Next(Alphabet.Length)]).ToArray());
            var entry = new HistoryEntry { Method = "GET", Path = "/", QueryString = "?q=" + Uri.EscapeDataString(text) };
            var flow = HistoryFlowBuilder.Build(entry, new HistoryFlowChoices(false, false)).Flow;
            var template = Scriban.Template.Parse(flow.ExampleRequest!.Query![0].Value!);
            Assert.False(template.HasErrors, text);
            Assert.Equal(text, template.Render());
        }
    }

    [Fact]
    public async Task A_body_we_cannot_read_is_left_out_with_its_content_type()
    {
        var id = await RecordAsync(HttpMethod.Post, "/text", new StringContent("my password is hunter2"));
        var draft = await DraftAsync(id);
        Assert.Null(draft.Flow.ExampleRequest!.Body);
        Assert.DoesNotContain(draft.Flow.ExampleRequest.Headers!, h => h.Name == "content-type");
        Assert.Contains("left it out", draft.ExampleNote, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Template_code_in_a_request_never_runs()
    {
        const string Code = "{{ 6 * 7 }}{%{ {{ env.PATH }} }%}";
        var form = await RecordAsync(HttpMethod.Post, "/form-code/a{b}c?q=" + Uri.EscapeDataString(Code), new FormUrlEncodedContent([new("text", Code)]),
            ("Prefer", Code));
        var json = await RecordAsync(HttpMethod.Post, "/json-code", Json(JsonSerializer.Serialize(new { text = Code })));

        var formFlow = await _client.CreateFlowAsync((await DraftAsync(form)).Flow);
        var rendered = await RenderAsync(formFlow.ExampleRequest!);
        Assert.Equal("/form-code/a{b}c", rendered.Path);
        Assert.Equal(Code, rendered.Query![0].Value);
        Assert.Equal(Code, rendered.Headers!.Single(h => h.Name == "prefer").Value);
        Assert.Equal(Code, WebUtility.UrlDecode(rendered.Body!.Split('=', 2)[1]));
        Assert.Equal(HttpStatusCode.OK, (await _client.PostAsync("/form-code/a{b}c", null, Ct)).StatusCode);

        var jsonFlow = await _client.CreateFlowAsync((await DraftAsync(json)).Flow);
        Assert.Equal(Code, JsonNode.Parse((await RenderAsync(jsonFlow.ExampleRequest!)).Body!)!["text"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_code_in_the_path_is_hidden_even_when_it_is_only_digits()
    {
        var draft = await DraftAsync(await RecordAsync(HttpMethod.Get, "/verify/otp/123456"));
        Assert.Equal("/verify/otp/{value}", draft.Flow.PathTemplate);
        Assert.DoesNotContain("123456", JsonSerializer.Serialize(draft), StringComparison.Ordinal);
    }

    private async Task<TestRequestDto> RenderAsync(TestRequestDto example)
    {
        var response = await _client.PostAsJsonAsync("/admin/api/flows/example", example, Ct);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<TestRequestDto>(Ct))!;
    }

    [Fact]
    public async Task Ids_can_become_route_values()
    {
        var guid = Guid.NewGuid();
        var id = await RecordAsync(HttpMethod.Get, $"/orders/42/items/{guid}");

        var exact = await DraftAsync(id);
        Assert.True(exact.HasIds);
        Assert.Equal($"/orders/42/items/{guid}", exact.Flow.PathTemplate);

        var any = await DraftAsync(id, "?anyId=true");
        Assert.Equal("/orders/{id}/items/{id2}", any.Flow.PathTemplate);
        Assert.Equal($"/orders/42/items/{guid}", any.Flow.ExampleRequest!.Path);
        await _client.CreateFlowAsync(any.Flow);
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/orders/7/items/8", Ct)).StatusCode);
    }

    [Fact]
    public async Task A_flows_answer_can_be_copied_and_is_sent_exactly_as_it_was()
    {
        const string Answer = """{"access_token":"abc","template":"{{ not code }}"}""";
        await _client.CreateFlowAsync(Flow("Everything", "ANY", "/{**rest}", CatchAll(new { statusCode = 201 }, Body(Answer.Replace("{{ not code }}", "{{ '{{ not code }}' }}", StringComparison.Ordinal)))));
        var id = await RecordAsync(HttpMethod.Get, "/copy-me");

        var starter = await DraftAsync(id);
        Assert.True(starter.CanCopyAnswer);
        Assert.Contains("\"OK\"", TemplateOf(starter.Flow), StringComparison.Ordinal);

        var draft = await DraftAsync(id, "?copyAnswer=true");
        Assert.Equal(["access_token"], draft.SecretsInAnswer);
        Assert.Equal("Everything", draft.Overlap!.Name);
        Assert.True(draft.Overlap.NewFlowFirst); // An exact path goes before {**rest}.

        var created = await _client.CreateFlowAsync(draft.Flow);
        var response = await _client.GetAsync("/copy-me", Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(created.Name, response.Headers.GetValues("X-DevEcho-Flow").Single());
        Assert.Equal(Answer, await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task A_flow_whose_branches_did_not_apply_keeps_going_first()
    {
        await _client.CreateFlowAsync(Flow("Zed", "GET", "/shared",
            Branch("Special", [new { source = "query", key = "kind", @operator = "equals", value = "special" }], new { statusCode = 202 }), DisabledCatchAll()));
        var id = await RecordAsync(HttpMethod.Get, "/shared");

        var draft = await DraftAsync(id);
        Assert.False(draft.Overlap!.NewFlowFirst);
        Assert.Equal(-1, draft.Flow.Priority);
        await _client.CreateFlowAsync(draft.Flow);
        Assert.Equal(HttpStatusCode.Accepted, (await _client.GetAsync("/shared?kind=special", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/shared", Ct)).StatusCode);
    }

    [Fact]
    public async Task A_request_that_is_gone_says_so()
    {
        var response = await _client.GetAsync($"/admin/api/history/{Guid.NewGuid()}/flow", Ct);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Contains("errorMessage", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("password", true)]
    [InlineData("X-Amz-Signature", true)]
    [InlineData("userPwd", true)]
    [InlineData("pin", true)]
    [InlineData("shippingAddress", false)]
    [InlineData("author", false)]
    [InlineData("footprint", false)]
    public void Names_that_hold_secrets_are_known(string name, bool secret) => Assert.Equal(secret, SecretScrubber.IsSecretName(name));

    [Theory]
    [InlineData("Example-Mixed-Case-Value-With-Digits-123", true)]
    [InlineData("9f86d081884c7d659a2feaa0c55ad015", true)]
    [InlineData("0190b6f0-7c1e-7a3b-9d44-1f2e3d4c5b6a", false)]
    [InlineData("my-post-about-the-2026-launch", false)]
    [InlineData("someone@example.com", false)]
    [InlineData("application/vnd.example.v2+json", false)]
    public void Long_random_strings_are_known(string text, bool secret)
    {
        SecretScrubber.CleanText(text, out var changed);
        Assert.Equal(secret, changed);
    }
}
