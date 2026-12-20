using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DevEcho.Server.Processing.Processors;
using static DevEcho.Tests.TestHelpers;

namespace DevEcho.Tests;

/// <summary>Note: a step that does nothing at run time and only carries a comment.</summary>
[Collection(ValidationCollection.Name)]
public sealed class NoteValidationTests(ValidationFixture fixture)
{
    private const string Step = "branches[0].processors[1]";

    [Fact]
    public void Note_text_is_plain_so_braces_are_fine() =>
        Assert.Empty(fixture.CheckOne("note", """{ "text": "Mirrors {{ the real API, which is half broken" }"""));

    [Fact]
    public void Note_needs_text()
    {
        Assert.Contains($"{Step}.text", fixture.CheckOne("note", """{ "text": "  " }""").Keys);
        Assert.Contains($"{Step}.text", fixture.CheckOne("note", "{}").Keys);
    }

    [Fact]
    public void Note_is_capped()
    {
        var text = new string('a', NoteProcessor.MaxLength + 1);
        Assert.Contains($"{Step}.text", fixture.CheckOne("note", $$"""{ "text": "{{text}}" }""").Keys);
        Assert.Empty(fixture.CheckOne("note", $$"""{ "text": "{{text[1..]}}" }"""));
    }

    [Fact]
    public void Notes_go_anywhere_after_setup_and_are_not_body_writers()
    {
        var note = ValidationFixture.Step("note", """{ "text": "why" }""");
        Assert.Empty(fixture.Check(ValidationFixture.Setup(), note, ValidationFixture.Body(), note, note));
        Assert.False(fixture.Registry.TryGet("note", out var processor) && processor.IsBodyWriter);
    }

    [Fact]
    public void Note_cannot_go_before_response_setup()
    {
        var errors = fixture.Check(ValidationFixture.Step("note", """{ "text": "why" }"""), ValidationFixture.Setup());
        Assert.NotEmpty(errors);
    }
}

public sealed class NoteProcessorTests : IDisposable
{
    private readonly DevEchoFactory _factory = new();
    private readonly HttpClient _client;

    public NoteProcessorTests() => _client = _factory.CreateClient();

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    [Fact]
    public async Task Note_changes_nothing_and_shows_as_a_step_in_history()
    {
        await _client.CreateFlowAsync(Flow("Noted", "GET", "/noted", CatchAll(Status("201"),
            Step("note", new { text = "Clients retry on 5xx, so keep this 201. {{ not a template }}" }),
            Body("{{ previous.status_code }}!"),
            Step("note", new { text = "Second note" }))));

        var response = await _client.GetAsync("/noted", TestContext.Current.CancellationToken);
        Assert.Equal(201, (int)response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Equal("201!", body);
        Assert.DoesNotContain("template", body);

        var page = await _client.WaitForHistoryAsync(1);
        var detail = (await _client.GetFromJsonAsync<JsonObject>($"/admin/api/history/{page.Items[0].Id}", cancellationToken: TestContext.Current.CancellationToken))!;
        var json = detail.ToJsonString();
        Assert.Contains("\"note\"", json);
    }
}
