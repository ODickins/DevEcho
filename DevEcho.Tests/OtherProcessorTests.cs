using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DevEcho.Server.Admin;
using DevEcho.Server.Processing.Processors;
using static DevEcho.Tests.TestHelpers;

namespace DevEcho.Tests;

/// <summary>Save checks for the Other group: Breakpoint, Tag request, Snapshot, To do, Link and Section.</summary>
[Collection(ValidationCollection.Name)]
public sealed class OtherValidationTests(ValidationFixture fixture)
{
    private const string Step = "branches[0].processors[1]";

    [Fact]
    public void Other_steps_are_in_the_other_group_and_are_not_body_writers()
    {
        foreach (var type in new[] { "note", "breakpoint", "tag-request", "snapshot", "todo", "link", "section" })
        {
            Assert.True(fixture.Registry.TryGet(type, out var processor), type);
            Assert.Equal("other", processor.Category);
            Assert.False(processor.IsBodyWriter, type);
        }
    }

    [Fact]
    public void Breakpoint_condition_is_optional_but_must_compile()
    {
        Assert.Empty(fixture.CheckOne("breakpoint", "{}"));
        Assert.Empty(fixture.CheckOne("breakpoint", """{ "when": "request.json.amount > 100" }"""));
        Assert.Contains($"{Step}.when", fixture.CheckOne("breakpoint", """{ "when": "request.json.amount >" }""").Keys);
    }

    [Fact]
    public void Tag_request_needs_a_tag()
    {
        Assert.Contains($"{Step}.tags", fixture.CheckOne("tag-request", """{ "tags": " , , " }""").Keys);
        Assert.Contains($"{Step}.tags", fixture.CheckOne("tag-request", "{}").Keys);
        Assert.Empty(fixture.CheckOne("tag-request", """{ "tags": "happy path, retry" }"""));
        Assert.Empty(fixture.CheckOne("tag-request", """{ "tags": "{{ request.json.kind }}" }"""));
    }

    [Fact]
    public void Todo_needs_text_and_is_capped()
    {
        Assert.Contains($"{Step}.text", fixture.CheckOne("todo", "{}").Keys);
        var text = new string('a', NoteProcessor.MaxLength + 1);
        Assert.Contains($"{Step}.text", fixture.CheckOne("todo", $$"""{ "text": "{{text}}" }""").Keys);
        Assert.Empty(fixture.CheckOne("todo", """{ "text": "Add the 429 branch" }"""));
    }

    [Fact]
    public void Link_needs_a_plain_http_address()
    {
        Assert.Contains($"{Step}.url", fixture.CheckOne("link", "{}").Keys);
        Assert.Contains($"{Step}.url", fixture.CheckOne("link", """{ "url": "javascript:alert(1)" }""").Keys);
        Assert.Contains($"{Step}.url", fixture.CheckOne("link", """{ "url": "https://{{ request.host }}/docs" }""").Keys);
        Assert.Empty(fixture.CheckOne("link", """{ "url": "https://docs.example.com/api", "label": "API docs" }"""));
    }

    [Fact]
    public void Section_needs_a_short_title()
    {
        Assert.Contains($"{Step}.title", fixture.CheckOne("section", "{}").Keys);
        var title = new string('a', SectionProcessor.MaxTitleLength + 1);
        Assert.Contains($"{Step}.title", fixture.CheckOne("section", $$"""{ "title": "{{title}}" }""").Keys);
        Assert.Empty(fixture.CheckOne("section", """{ "title": "Auth" }"""));
    }

    [Fact]
    public void Splitting_tags_trims_drops_empties_and_cuts_long_ones()
    {
        var tags = TagRequestProcessor.Split(" a ,, b ," + new string('x', 50)).ToList();
        Assert.Equal(["a", "b", new string('x', TagRequestProcessor.MaxTagLength)], tags);
    }
}

public sealed class OtherProcessorTests : IDisposable
{
    private readonly DevEchoFactory _factory = new();
    private readonly HttpClient _client;

    public OtherProcessorTests() => _client = _factory.CreateClient();

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    [Fact]
    public async Task Helper_steps_change_nothing_for_real_requests()
    {
        await _client.CreateFlowAsync(Flow("Helpers", "GET", "/helpers", CatchAll(Status("201"),
            Step("section", new { title = "Answer" }),
            Step("breakpoint", new { }),
            Step("todo", new { text = "Add the 429 branch" }),
            Step("link", new { url = "https://docs.example.com/api" }),
            Body("{{ previous.status_code }}!"))));

        var response = await _client.GetAsync("/helpers", TestContext.Current.CancellationToken);
        Assert.Equal(201, (int)response.StatusCode);
        Assert.Equal("201!", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        var page = await _client.WaitForHistoryAsync(1);
        var detail = (await _client.GetFromJsonAsync<JsonObject>($"/admin/api/history/{page.Items[0].Id}", cancellationToken: TestContext.Current.CancellationToken))!;
        var steps = detail["steps"]!.AsArray();
        Assert.Equal(6, steps.Count);
        Assert.Null((string?)steps[2]!["note"]);
        Assert.Equal("Still to do: Add the 429 branch", (string?)steps[3]!["note"]);
    }

    [Fact]
    public async Task Tags_show_in_history_and_filter_it()
    {
        await _client.CreateFlowAsync(Flow("Tagged", "POST", "/tagged", CatchAll(Status(),
            Step("tag-request", new { tags = "happy path, {{ request.json.kind }}" }),
            Step("tag-request", new { tags = "Happy Path, second" }),
            Body("ok"))));

        await _client.PostAsJsonAsync("/tagged", new { kind = "refund" }, TestContext.Current.CancellationToken);
        await _client.PostAsJsonAsync("/tagged", new { kind = "order" }, TestContext.Current.CancellationToken);
        var all = await _client.WaitForHistoryAsync(2);
        Assert.Equal(["happy path", "order", "second"], all.Items[0].Tags);

        var refunds = await _client.WaitForHistoryAsync(1, "?tag=REFUND");
        Assert.Single(refunds.Items);
        Assert.Equal(["happy path", "refund", "second"], refunds.Items[0].Tags);
        Assert.Equal(2, (await _client.WaitForHistoryAsync(2, "?tag=happy%20path")).Items.Count);

        // Wildcards are plain text, not patterns.
        Assert.Empty((await _client.GetFromJsonAsync<HistoryPageDto>("/admin/api/history?tag=%25", TestContext.Current.CancellationToken))!.Items);

        var detail = (await _client.GetFromJsonAsync<JsonObject>($"/admin/api/history/{all.Items[0].Id}", cancellationToken: TestContext.Current.CancellationToken))!;
        Assert.Equal("order", (string?)detail["tags"]![1]);
    }

    [Fact]
    public async Task Snapshot_keeps_vars_and_the_response_so_far_with_the_step()
    {
        await _client.CreateFlowAsync(Flow("Snap", "GET", "/snap", CatchAll(Status("202"),
            Step("set-variables", new { variables = new[] { new { name = "who", value = "'Ada'" } } }),
            Step("snapshot", new { includeStore = false }),
            Body("done"))));

        await _client.GetAsync("/snap", TestContext.Current.CancellationToken);
        var page = await _client.WaitForHistoryAsync(1);
        var detail = (await _client.GetFromJsonAsync<JsonObject>($"/admin/api/history/{page.Items[0].Id}", cancellationToken: TestContext.Current.CancellationToken))!;
        var snapshot = detail["steps"]![2]!["snapshot"]!;
        Assert.Equal("Ada", (string?)snapshot["vars"]!["who"]);
        Assert.Equal(202, (int)snapshot["response"]!["status_code"]!);
        Assert.Null(snapshot["store"]);
        Assert.Null(detail["steps"]![1]!["snapshot"]);
    }

    [Fact]
    public async Task Breakpoint_pauses_the_debugger_only_when_its_condition_holds()
    {
        var flow = Flow("Pause", "POST", "/pause", CatchAll(Status(),
            Step("breakpoint", new { when = "request.json.amount > 100" }),
            Step("breakpoint", new { }),
            Body("ok")));

        var request = new { method = "POST", path = "/pause", headers = new[] { new { name = "Content-Type", value = "application/json" } }, body = "{ \"amount\": 5 }" };
        var start = await (await _client.PostAsJsonAsync("/admin/api/debug", new { flow, request, fakeOutsideCalls = true }, cancellationToken: TestContext.Current.CancellationToken))
            .Content.ReadFromJsonAsync<DebugSessionDto>(cancellationToken: TestContext.Current.CancellationToken);

        async Task<DebugSessionDto> Next(DebugSessionDto s) =>
            (await (await _client.PostAsync($"/admin/api/debug/{s.SessionId}/step", null, TestContext.Current.CancellationToken))
                .Content.ReadFromJsonAsync<DebugSessionDto>(TestContext.Current.CancellationToken))!;

        var afterSetup = await Next(start!);
        Assert.False(afterSetup.Paused);
        var afterConditional = await Next(afterSetup);
        Assert.False(afterConditional.Paused);
        Assert.Contains("condition was false", afterConditional.Steps[^1].Note);
        var afterPlain = await Next(afterConditional);
        Assert.True(afterPlain.Paused);
        Assert.Equal("Paused here", afterPlain.Steps[^1].Note);
        var done = await Next(afterPlain);
        Assert.False(done.Paused);
        Assert.True(done.Finished);
        await _client.DeleteAsync($"/admin/api/debug/{start!.SessionId}", TestContext.Current.CancellationToken);
    }
}
