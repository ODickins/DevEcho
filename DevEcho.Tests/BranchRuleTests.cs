using static DevEcho.Tests.ValidationFixture;

namespace DevEcho.Tests;

/// <summary>Rules about the order and mix of steps in a branch.</summary>
[Collection(ValidationCollection.Name)]
public sealed class BranchRuleTests(ValidationFixture fixture)
{
    private static string P(int index, string key) => $"branches[0].processors[{index}].{key}";

    [Fact]
    public void A_plain_branch_passes() =>
        Assert.Empty(fixture.Check(Setup(), Step("delay", """{ "milliseconds": 10 }"""), Body()));

    [Fact]
    public void Response_setup_comes_first_and_only_once()
    {
        Assert.True(fixture.Check(Body()).ContainsKey("branches[0].processors"));
        Assert.True(fixture.Check().ContainsKey("branches[0].processors"));

        var twice = fixture.Check(Setup(), Body(), Setup());
        Assert.Contains("A branch has one Response setup", Assert.Single(twice[P(2, "type")]));
    }

    [Fact]
    public void One_body_writer_per_branch()
    {
        var errors = fixture.Check(Setup(), Body(), Step("redirect", """{ "location": "/x" }"""));
        Assert.Equal("A branch has one body writer, and this one already has Scriban body. Remove one of them.", Assert.Single(errors[P(2, "type")]));
    }

    [Fact]
    public void Unknown_types_and_long_names_are_reported()
    {
        var errors = fixture.Check(Setup(), Step("teleport"), Step("delay", name: new string('n', 81)));
        Assert.Equal("Unknown processor type 'teleport'.", Assert.Single(errors[P(1, "type")]));
        Assert.True(errors.ContainsKey(P(2, "name")));
    }

    [Fact]
    public void Saved_results_need_their_own_names()
    {
        var hook = """{ "url": "https://a.test", "saveAs": "result" }""";
        var errors = fixture.Check(Setup(), Step("webhook", hook), Step("webhook", hook));
        Assert.Equal("Step 2 already saves as vars.result. Each needs its own name.", Assert.Single(errors[P(2, "saveAs")]));

        // Both left at their default name (webhook) would overwrite each other too.
        errors = fixture.Check(Setup(), Step("webhook", """{ "url": "https://a.test" }"""), Step("webhook", """{ "url": "https://b.test" }"""));
        Assert.True(errors.ContainsKey(P(2, "saveAs")));

        // A name another step always writes.
        errors = fixture.Check(Setup(), Step("auth-check", """{ "mode": "apiKey", "apiKeys": "1" }"""),
            Step("webhook", """{ "url": "https://a.test", "saveAs": "auth" }"""));
        Assert.Contains("always writes vars.auth", Assert.Single(errors[P(2, "saveAs")]));
    }

    [Fact]
    public void Store_transactions_begin_before_they_end()
    {
        var begin = """{ "action": "begin" }""";
        var commit = """{ "action": "commit" }""";
        var rollback = """{ "action": "rollback" }""";
        var store = """{ "storeName": "s", "key": "k", "actions": [ { "action": "increment", "field": "n" } ] }""";

        Assert.Empty(fixture.Check(Setup(), Step("store-transaction", begin), Step("store", store), Step("store-transaction", commit), Body()));

        var noBegin = fixture.Check(Setup(), Step("store", store), Step("store-transaction", rollback), Body());
        Assert.Equal("There's no open transaction to roll back. Add a Store transaction step that begins one earlier in this branch.",
            Assert.Single(noBegin[P(2, "action")]));

        var committedTwice = fixture.Check(Setup(), Step("store-transaction", begin), Step("store-transaction", commit), Step("store-transaction", commit), Body());
        Assert.True(committedTwice.ContainsKey(P(3, "action")));
        Assert.False(committedTwice.ContainsKey(P(2, "action")));

        var beganTwice = fixture.Check(Setup(), Step("store-transaction", begin), Step("store-transaction", begin), Body());
        Assert.Equal("Step 2 (Store transaction) already began a transaction. Commit or roll it back before beginning another.",
            Assert.Single(beganTwice[P(2, "action")]));

        var beginLast = fixture.Check(Setup(), Body(), Step("store-transaction", begin));
        Assert.True(beginLast.ContainsKey(P(2, "action")));

        // A switched-off Begin doesn't open anything, but its Commit isn't treated as a mistake either.
        Assert.Empty(fixture.Check(Setup(), Step("store-transaction", begin, enabled: false), Step("store", store), Step("store-transaction", commit), Body()));
    }

    [Fact]
    public void Conditional_response_with_a_body_etag_goes_after_the_body_writer()
    {
        var before = fixture.Check(Setup(), Step("conditional-response", """{ "etag": "auto" }"""), Body());
        Assert.Contains("Move this step below it", Assert.Single(before[P(1, "type")]));

        Assert.Empty(fixture.Check(Setup(), Body(), Step("conditional-response", """{ "etag": "auto" }""")));
        Assert.Empty(fixture.Check(Setup(), Step("conditional-response", """{ "etag": "none" }"""), Body()));
    }

    [Fact]
    public void Cutting_the_body_short_needs_a_body_writer()
    {
        var truncate = """{ "when": "always", "fault": "truncate" }""";
        Assert.True(fixture.Check(Setup(), Step("fault-injection", truncate)).ContainsKey(P(1, "fault")));
        Assert.Empty(fixture.Check(Setup(), Step("fault-injection", truncate), Body()));
    }

    [Fact]
    public void Steps_cannot_read_vars_a_later_step_saves()
    {
        var errors = fixture.Check(Setup(),
            Body("{{ vars.crm.json.id }}"),
            Step("webhook", """{ "url": "https://crm.test", "saveAs": "crm" }"""));
        Assert.Equal("vars.crm is saved by Step 3 (Webhook), which runs after this one. Move this step below it.",
            Assert.Single(errors[P(1, "template")]));

        Assert.Empty(fixture.Check(Setup(),
            Step("webhook", """{ "url": "https://crm.test", "saveAs": "crm" }"""),
            Body("{{ vars.crm.json.id }}")));

        // Set variables rows can use earlier rows, and vars nobody saves are left alone (they may come from elsewhere).
        Assert.Empty(fixture.Check(Setup(),
            Step("set-variables", """{ "variables": [ { "name": "a", "value": "1" }, { "name": "b", "value": "vars.a + 1" } ] }"""),
            Body("{{ vars.b }} {{ vars.unknown }}")));
    }

    [Fact]
    public void Disabled_steps_are_still_checked()
    {
        var errors = fixture.Check(Setup(), Step("webhook", """{ "url": "nope" }""", enabled: false));
        Assert.True(errors.ContainsKey(P(1, "url")));
    }
}
