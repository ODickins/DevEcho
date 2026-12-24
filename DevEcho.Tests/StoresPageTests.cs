using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using DevEcho.Server.Admin;
using DevEcho.Server.Data;
using DevEcho.Server.State;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static DevEcho.Tests.TestHelpers;

namespace DevEcho.Tests;

/// <summary>The admin API behind the Stores page: looking through stores, and changing entries by hand.</summary>
public sealed class StoresPageTests : IDisposable
{
    private const string Entry = "/admin/api/stores/entry";

    private readonly DevEchoFactory _factory = new();
    private readonly HttpClient _client;
    private readonly StateStore _store;

    public StoresPageTests()
    {
        _client = _factory.CreateClient();
        _store = _factory.Services.GetRequiredService<StateStore>();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _factory.Dispose();

    private void Seed(string scope, string name, string key, string field, JsonNode value, TimeSpan? ttl = null) =>
        _store.Update(scope, name, key, data => data[field] = value, ttl);

    private Task<HttpResponseMessage> SendJson(HttpMethod method, string json) =>
        _client.SendAsync(new HttpRequestMessage(method, Entry) { Content = new StringContent(json, Encoding.UTF8, "application/json") }, Ct);

    private Task<StoreEntryText?> Get(string name, string key, string scope = "*") =>
        _client.GetFromJsonAsync<StoreEntryText>($"{Entry}?scope={Uri.EscapeDataString(scope)}&name={Uri.EscapeDataString(name)}&key={Uri.EscapeDataString(key)}", Ct);

    [Fact]
    public async Task Overview_lists_each_store_once_with_the_flow_it_belongs_to()
    {
        var flow = await _client.CreateFlowAsync(Flow("Carts API", "GET", "/carts", CatchAll(Status())));
        Seed("*", "sms", "a", "n", 1);
        Seed("*", "sms", "b", "n", 1);
        Seed(flow.Id.ToString(), "sms", "a", "n", 1);

        var overview = (await _client.GetFromJsonAsync<StoreOverviewDto>("/admin/api/stores/overview", Ct))!;

        Assert.False(overview.Locked);
        Assert.Equal([("*", "sms", null, 2), (flow.Id.ToString(), "sms", "Carts API", 1)],
            overview.Stores.Select(s => (s.Scope, s.StoreName, s.FlowName, s.Count)));
    }

    [Fact]
    public async Task Entries_are_paged_by_key_and_searched_in_keys_and_values()
    {
        for (var i = 0; i < 5; i++)
        {
            Seed("*", "orders", $"order-{i}", "city", i == 3 ? "Zürich" : "Leeds");
        }

        var first = (await _client.GetFromJsonAsync<StoreEntryPageDto>("/admin/api/stores/entries?scope=*&name=orders&take=3", Ct))!;
        var second = (await _client.GetFromJsonAsync<StoreEntryPageDto>($"/admin/api/stores/entries?scope=*&name=orders&take=3&afterKey={first.NextAfterKey}", Ct))!;
        Assert.Equal(["order-0", "order-1", "order-2"], first.Items.Select(e => e.Key));
        Assert.Equal(["order-3", "order-4"], second.Items.Select(e => e.Key));
        Assert.Equal((5, 5, null), (first.Total, second.Total, second.NextAfterKey));

        var numbered = (await _client.GetFromJsonAsync<StoreEntryPageDto>("/admin/api/stores/entries?scope=*&name=orders&take=2&page=2", Ct))!;
        Assert.Equal(["order-2", "order-3"], numbered.Items.Select(e => e.Key));
        Assert.Equal((5, 2, "order-3"), (numbered.Total, numbered.Page, numbered.NextAfterKey));
        var past = (await _client.GetFromJsonAsync<StoreEntryPageDto>("/admin/api/stores/entries?scope=*&name=orders&take=2&page=9", Ct))!;
        Assert.Equal(["order-4"], past.Items.Select(e => e.Key));
        Assert.Equal((3, null), (past.Page, past.NextAfterKey));

        var byValue = (await _client.GetFromJsonAsync<StoreEntryPageDto>("/admin/api/stores/entries?scope=*&name=orders&search=z%C3%BCRICH", Ct))!;
        Assert.Equal(["order-3"], byValue.Items.Select(e => e.Key));
        var byKey = (await _client.GetFromJsonAsync<StoreEntryPageDto>("/admin/api/stores/entries?scope=*&name=orders&search=ORDER-4", Ct))!;
        Assert.Equal(["order-4"], byKey.Items.Select(e => e.Key));
    }

    [Fact]
    public async Task An_entry_added_by_hand_is_what_the_next_request_reads_and_survives_a_restart()
    {
        await _client.CreateFlowAsync(Flow("Read", "GET", "/read", CatchAll(Status(), Body("{{ store.people[\"a/b?c\"].name }}"))));

        var added = await SendJson(HttpMethod.Post, """{ "storeName": " people ", "key": "a/b?c", "data": { "name": "Ada" } }""");
        Assert.Equal(HttpStatusCode.OK, added.StatusCode);
        Assert.Equal("Ada", await _client.GetStringAsync("/read", Ct));

        Assert.Equal(HttpStatusCode.OK, (await SendJson(HttpMethod.Put, """{ "storeName": "people", "key": "a/b?c", "data": { "name": "Grace" } }""")).StatusCode);
        Assert.Equal("Grace", await _client.GetStringAsync("/read", Ct));

        for (var attempt = 0; ; attempt++)
        {
            using var scope = _factory.Services.CreateScope();
            var row = await scope.ServiceProvider.GetRequiredService<DevEchoDbContext>().StoreEntries.SingleOrDefaultAsync(Ct);
            if (row?.Data == """{"name":"Grace"}""")
            {
                break;
            }

            Assert.True(attempt < 50, "The edit was never saved.");
            await Task.Delay(100, Ct);
        }
    }

    [Fact]
    public async Task Saving_replaces_every_field_and_keeps_numbers_exactly()
    {
        Seed("*", "s", "k", "old", 1);
        const string value = """{"id":12345678901234567890,"price":1.10,"none":null,"list":[1,{"a":"é<b>"}]}""";

        Assert.Equal(HttpStatusCode.OK, (await SendJson(HttpMethod.Put, $$"""{ "storeName": "s", "key": "k", "data": {{value}} }""")).StatusCode);

        Assert.Equal(value, (await Get("s", "k"))!.Json);
    }

    [Fact]
    public async Task Adding_a_key_that_exists_is_refused()
    {
        Seed("*", "s", "k", "n", 1);
        var response = await SendJson(HttpMethod.Post, """{ "storeName": "s", "key": "k", "data": {} }""");
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("""{"n":1}""", (await Get("s", "k"))!.Json);
    }

    [Fact]
    public async Task An_edit_based_on_an_old_value_is_refused()
    {
        Seed("*", "s", "k", "n", 1);
        var opened = (await Get("s", "k"))!;
        var edit = $$"""{ "storeName": "s", "key": "k", "data": { "n": 50 }, "ifUpdatedAt": "{{opened.UpdatedAt:O}}" }""";

        _store.Update("*", "s", "k", data => data["n"] = 2, ttl: null);
        var refused = await SendJson(HttpMethod.Put, edit);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("""{"n":2}""", (string?)(await refused.Content.ReadFromJsonAsync<JsonObject>(Ct))!["current"]!["json"]);

        _store.Clear("*", "s");
        Assert.Equal(HttpStatusCode.Conflict, (await SendJson(HttpMethod.Put, edit)).StatusCode);
        Assert.Empty(_store.List());

        Seed("*", "s", "k", "n", 3);
        var fresh = (await Get("s", "k"))!;
        Assert.Equal(HttpStatusCode.OK, (await SendJson(HttpMethod.Put,
            $$"""{ "storeName": "s", "key": "k", "data": { "n": 50 }, "ifUpdatedAt": "{{fresh.UpdatedAt:O}}" }""")).StatusCode);
    }

    [Fact]
    public async Task Forget_after_keeps_sets_or_clears_the_expiry()
    {
        Seed("*", "s", "k", "n", 1, TimeSpan.FromHours(1));
        var before = (await Get("s", "k"))!.ExpiresAt;

        await SendJson(HttpMethod.Put, """{ "storeName": "s", "key": "k", "data": {} }""");
        Assert.Equal(before, (await Get("s", "k"))!.ExpiresAt);

        await SendJson(HttpMethod.Put, """{ "storeName": "s", "key": "k", "data": {}, "forgetAfter": "1.00:00:00" }""");
        Assert.InRange((await Get("s", "k"))!.ExpiresAt!.Value, DateTime.UtcNow.AddHours(23), DateTime.UtcNow.AddHours(25));

        await SendJson(HttpMethod.Put, """{ "storeName": "s", "key": "k", "data": {}, "forgetAfter": "" }""");
        Assert.Null((await Get("s", "k"))!.ExpiresAt);
    }

    [Theory]
    [InlineData("""{ "storeName": "", "key": "k", "data": {} }""", "storeName")]
    [InlineData("""{ "storeName": "set", "key": "k", "data": {} }""", "storeName")]
    [InlineData("""{ "storeName": "s", "key": "  ", "data": {} }""", "key")]
    [InlineData("""{ "storeName": "s", "key": "k" }""", "data")]
    [InlineData("""{ "storeName": "s", "key": "k", "data": [1] }""", "data")]
    [InlineData("""{ "storeName": "s", "key": "k", "data": { "a": { "b": 1, "b": 2 } } }""", "data")]
    [InlineData("""{ "storeName": "s", "key": "k", "data": { "a": "\ud800" } }""", "data")]
    [InlineData("""{ "storeName": "s", "key": "k", "data": { "\ud800": 1 } }""", "data")]
    [InlineData("""{ "storeName": "s", "key": "k", "data": {}, "forgetAfter": "soon" }""", "forgetAfter")]
    [InlineData("""{ "storeName": "s", "key": "k", "data": {}, "forgetAfter": "10000000.00:00:00" }""", "forgetAfter")]
    [InlineData("""{ "scope": "018f0000-0000-7000-8000-000000000000", "storeName": "s", "key": "k", "data": {} }""", "scope")]
    [InlineData("""{ "scope": "nope", "storeName": "s", "key": "k", "data": {} }""", "scope")]
    public async Task Bad_entries_are_explained_by_field(string json, string field)
    {
        var response = await SendJson(HttpMethod.Post, json);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = (await response.Content.ReadFromJsonAsync<JsonObject>(Ct))!;
        Assert.NotNull(problem["errors"]![field]);
        Assert.NotNull(problem["errorMessage"]);
        Assert.Empty(_store.List());
    }

    [Fact]
    public async Task Long_names_and_deep_values_are_refused_and_the_deepest_allowed_can_still_be_read()
    {
        static string Nested(int depth) => string.Concat(Enumerable.Repeat("{\"a\":", depth - 1)) + "{}" + new string('}', depth - 1);

        Assert.Equal(HttpStatusCode.BadRequest, (await SendJson(HttpMethod.Put, $$"""{ "storeName": "s", "key": "{{new string('k', 1001)}}", "data": {} }""")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendJson(HttpMethod.Put, $$"""{ "storeName": "s", "key": "k", "data": {{Nested(33)}} }""")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendJson(HttpMethod.Put, $$"""{ "storeName": "s", "key": "k", "data": {{Nested(32)}} }""")).StatusCode);

        Assert.Single((await _client.GetFromJsonAsync<JsonArray>("/admin/api/stores?name=s", Ct))!);
    }

    [Fact]
    public async Task A_deep_value_from_a_flow_does_not_break_the_page()
    {
        // Flows can build up deeper values than an edit takes, e.g. by storing a body that nests a lot.
        JsonNode deep = new JsonArray();
        for (var i = 0; i < 200; i++)
        {
            deep = new JsonArray(deep);
        }

        Seed("*", "s", "k", "v", deep);

        foreach (var path in new[] { "/admin/api/stores", "/admin/api/stores/entries?scope=*&name=s", $"{Entry}?scope=*&name=s&key=k" })
        {
            Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync(path, Ct)).StatusCode);
        }
    }

    [Fact]
    public async Task Changes_wait_for_an_open_transaction()
    {
        Seed("*", "s", "k", "n", 1);
        var transaction = new StoreTransaction(_store);
        await transaction.BeginAsync(TransactionEnd.Commit, Ct);
        await transaction.UpdateAsync("*", "s", "k", data => data["n"] = (int)data["n"]! + 1, null, false, Ct);
        Assert.True((await _client.GetFromJsonAsync<StoreOverviewDto>("/admin/api/stores/overview", Ct))!.Locked);

        var edit = SendJson(HttpMethod.Put, """{ "storeName": "s", "key": "k", "data": { "n": 100 } }""");
        await Task.Delay(400, Ct);
        Assert.False(edit.IsCompleted);
        Assert.Equal("""{"n":1}""", (await Get("s", "k"))!.Json);

        transaction.Commit();
        Assert.Equal(HttpStatusCode.OK, (await edit).StatusCode);
        Assert.Equal("""{"n":100}""", (await Get("s", "k"))!.Json);
    }

    [Fact]
    public async Task Changes_give_up_with_423_when_the_transaction_stays_open()
    {
        Seed("*", "s", "k", "n", 1);
        var transaction = new StoreTransaction(_store);
        await transaction.BeginAsync(TransactionEnd.Rollback, Ct);

        var answers = await Task.WhenAll(
            SendJson(HttpMethod.Put, """{ "storeName": "s", "key": "k", "data": {} }"""),
            _client.DeleteAsync($"{Entry}?scope=*&name=s&key=k", Ct),
            _client.DeleteAsync("/admin/api/stores?scope=*&name=s", Ct));

        Assert.All(answers, a => Assert.Equal(HttpStatusCode.Locked, a.StatusCode));
        Assert.Equal("""{"n":1}""", (await Get("s", "k"))!.Json);

        // The lock was only waited for, not taken away: the transaction still ends normally.
        transaction.Rollback();
        Assert.Equal(HttpStatusCode.NoContent, (await _client.DeleteAsync($"{Entry}?scope=*&name=s&key=k", Ct)).StatusCode);
    }

    [Fact]
    public async Task Deleting_touches_only_the_entry_or_store_named()
    {
        var flow = await _client.CreateFlowAsync(Flow("F", "GET", "/f", CatchAll(Status())));
        var own = flow.Id.ToString();
        Seed("*", "s", "a", "n", 1);
        Seed("*", "s", "b", "n", 1);
        Seed(own, "s", "a", "n", 1);
        Seed("*", "", "a", "n", 1);

        Assert.Equal(HttpStatusCode.NoContent, (await _client.DeleteAsync($"{Entry}?scope=*&name=s&key=a", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.DeleteAsync($"{Entry}?scope=*&name=s&key=a", Ct)).StatusCode);
        Assert.Equal(3, _store.List().Count);

        // An empty name is a store of its own here, not "every store", and leaving it out is refused.
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.DeleteAsync("/admin/api/stores?scope=*", Ct)).StatusCode);
        await _client.DeleteAsync("/admin/api/stores?scope=*&name=", Ct);
        await _client.DeleteAsync($"/admin/api/stores?scope={own}&name=s", Ct);
        Assert.Equal([("*", "s", "b")], _store.List().Select(e => (e.Scope, e.StoreName, e.Key)));
    }

    [Fact]
    public async Task Another_website_cannot_change_a_store()
    {
        var request = new HttpRequestMessage(HttpMethod.Post, Entry)
        {
            Content = new StringContent("""{ "storeName": "s", "key": "k", "data": {} }""", Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("Sec-Fetch-Site", "cross-site");
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.SendAsync(request, Ct)).StatusCode);
        Assert.Empty(_store.List());
    }
}
