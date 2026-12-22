using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using DevEcho.Server.Admin;
using DevEcho.Server.Data;
using DevEcho.Server.Flows;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using static DevEcho.Tests.TestHelpers;

namespace DevEcho.Tests;

/// <summary>Earlier versions of a flow: what makes one, what changed since, going back, limits and passwords.</summary>
public sealed class FlowVersionTests : IDisposable
{
    private readonly DevEchoFactory _factory = new();
    private readonly HttpClient _client;

    public FlowVersionTests() => _client = _factory.CreateClient();

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static object Answering(string body, string path = "/v", bool enabled = true, string? group = null) => new
    {
        name = "Versioned", method = "GET", pathTemplate = path, enabled, priority = 0, group,
        branches = new[] { CatchAll(Status(), Body(body)) },
    };

    private static object WithSecret(string secret, string body = "hi") =>
        Flow("Secret", "POST", "/secret", CatchAll(Status(), Step("verify-signature", new { secret }), Body(body)));

    private static string Url(Guid flow, string rest = "") => $"/admin/api/flows/{flow}/versions{rest}";

    private async Task<FlowDto> SaveAsync(Guid id, object flow)
    {
        var response = await _client.PutAsJsonAsync($"/admin/api/flows/{id}", flow, Ct);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<FlowDto>(Ct))!;
    }

    private static async Task<FlowVersionsDto> VersionsAsync(HttpClient client, Guid id) => (await client.GetFromJsonAsync<FlowVersionsDto>(Url(id), Ct))!;

    private async Task<IReadOnlyList<FlowVersionDto>> VersionsAsync(Guid id) => (await VersionsAsync(_client, id)).Items;

    private async Task<List<FlowChange>> ChangesAsync(Guid id, Guid version, Guid? to = null) =>
        (await _client.GetFromJsonAsync<List<FlowChange>>(Url(id, $"/{version}/changes{(to is null ? "" : $"?to={to}")}"), Ct))!;

    private async Task RestoreAsync(Guid id, Guid version) => (await _client.PostAsync(Url(id, $"/{version}/restore"), null, Ct)).EnsureSuccessStatusCode();

    private async Task ImportAsync(object flows) =>
        (await _client.PostAsJsonAsync("/admin/api/flows/import?onConflict=replace", flows, Ct)).EnsureSuccessStatusCode();

    [Fact]
    public async Task Saving_a_change_keeps_the_earlier_version_and_restoring_can_be_undone()
    {
        var flow = await _client.CreateFlowAsync(Answering("one"));
        Assert.Empty(await VersionsAsync(flow.Id));

        await SaveAsync(flow.Id, Answering("two"));
        var version = Assert.Single(await VersionsAsync(flow.Id));
        Assert.Equal((FlowVersion.ByEdit, "Catch-all: Scriban body"), (version.ReplacedBy, version.Summary));
        var change = Assert.Single(await ChangesAsync(flow.Id, version.Id));
        Assert.Equal(("changed", "Catch-all", 2), (change.Kind, change.Branch, change.StepNumber));
        var field = Assert.Single(change.Fields);
        Assert.Equal(("one", "two", "template"), (field.Before, field.After, field.Format));

        await RestoreAsync(flow.Id, version.Id);
        Assert.Equal("one", await _client.GetStringAsync("/v", Ct));
        var versions = await VersionsAsync(flow.Id);
        Assert.Equal([FlowVersion.ByRestore, FlowVersion.ByEdit], versions.Select(v => v.ReplacedBy));
        Assert.Empty(await ChangesAsync(flow.Id, version.Id));
        Assert.Equal("one", Assert.Single(Assert.Single(await ChangesAsync(flow.Id, versions[0].Id, versions[1].Id)).Fields).After);

        await RestoreAsync(flow.Id, versions[0].Id);
        Assert.Equal("two", await _client.GetStringAsync("/v", Ct));
    }

    [Fact]
    public async Task Only_changes_to_what_the_flow_does_make_a_version()
    {
        var flow = await _client.CreateFlowAsync(Answering("one", group: "First"));
        await SaveAsync(flow.Id, Answering("one"));
        await SaveAsync(flow.Id, Answering("one", enabled: false));
        await SaveAsync(flow.Id, Answering("one", enabled: false, group: "Second"));
        await ImportAsync(new[] { Answering("one", enabled: false) });
        Assert.Empty(await VersionsAsync(flow.Id));

        // Going back leaves the switch and the group as they are now.
        await SaveAsync(flow.Id, Answering("two"));
        await SaveAsync(flow.Id, Answering("two", enabled: false, group: "Third"));
        await RestoreAsync(flow.Id, Assert.Single(await VersionsAsync(flow.Id)).Id);
        var now = (await _client.GetFromJsonAsync<FlowDto>($"/admin/api/flows/{flow.Id}", Ct))!;
        Assert.Equal((false, "Third"), (now.Enabled, now.Group));
        Assert.Equal("one", (string?)now.Branches[0].Processors![1].Settings!["template"]);
    }

    [Fact]
    public async Task Importing_over_a_flow_keeps_a_version()
    {
        var flow = await _client.CreateFlowAsync(Answering("one"));
        await ImportAsync(new[] { Answering("two") });
        Assert.Equal(FlowVersion.ByImport, Assert.Single(await VersionsAsync(flow.Id)).ReplacedBy);
    }

    [Fact]
    public async Task Passwords_are_never_shown_and_come_back_with_the_version()
    {
        var (first, second) = ($"first-{Guid.NewGuid()}", $"second-{Guid.NewGuid()}");
        var flow = await _client.CreateFlowAsync(WithSecret(first));
        var stored = (string)flow.Branches[0].Processors![1].Settings!["secret"]!;
        Assert.StartsWith("enc:", stored);

        // The same password typed again is encrypted differently, but nothing changed.
        await SaveAsync(flow.Id, WithSecret(first));
        await ImportAsync(new[] { WithSecret(first) });
        Assert.Empty(await VersionsAsync(flow.Id));

        await SaveAsync(flow.Id, WithSecret(second));
        var version = Assert.Single(await VersionsAsync(flow.Id));
        var raw = await _client.GetStringAsync(Url(flow.Id, $"/{version.Id}/changes"), Ct) + await _client.GetStringAsync(Url(flow.Id), Ct);
        Assert.DoesNotContain(first, raw);
        Assert.DoesNotContain(second, raw);
        Assert.DoesNotContain("enc:", raw);
        var field = Assert.Single(Assert.Single(await ChangesAsync(flow.Id, version.Id)).Fields);
        Assert.Equal((FlowComparer.Hidden, FlowComparer.Hidden, true), (field.Before, field.After, field.HiddenChanged));

        // On disk it's encrypted too.
        await using (var db = await _factory.Services.GetRequiredService<IDbContextFactory<DevEchoDbContext>>().CreateDbContextAsync(Ct))
        {
            var content = Encoding.UTF8.GetString((await db.FlowVersions.SingleAsync(Ct)).Content);
            Assert.DoesNotContain(first, content);
            Assert.Contains("enc:", content);
        }

        await RestoreAsync(flow.Id, version.Id);
        var newest = (await VersionsAsync(flow.Id))[0];
        Assert.Empty(await ChangesAsync(flow.Id, version.Id));
        Assert.True(Assert.Single(Assert.Single(await ChangesAsync(flow.Id, newest.Id)).Fields).HiddenChanged);
    }

    [Fact]
    public async Task A_password_stored_as_plain_text_is_encrypted_in_versions_and_on_the_way_back()
    {
        var secret = $"plain-{Guid.NewGuid()}";
        var spaced = await _client.CreateFlowAsync(Flow("Spaced", "POST", "/spaced", CatchAll(Status(), Step("verify-signature ", new { secret }))));
        Assert.StartsWith("enc:", (string)spaced.Branches[0].Processors![1].Settings!["secret"]!);

        var flow = await _client.CreateFlowAsync(WithSecret(secret));
        await using var db = await _factory.Services.GetRequiredService<IDbContextFactory<DevEchoDbContext>>().CreateDbContextAsync(Ct);
        async Task StorePlainAsync()
        {
            var branch = (await db.FlowBranches.AsNoTracking().SingleAsync(b => b.FlowId == flow.Id, Ct)).Id;
            await db.FlowProcessors.Where(p => p.BranchId == branch && p.Type == "verify-signature")
                .ExecuteUpdateAsync(set => set.SetProperty(p => p.Settings, $$"""{"secret":"{{secret}}"}"""), Ct);
        }

        await StorePlainAsync();
        await SaveAsync(flow.Id, WithSecret(secret, "changed"));
        var version = await db.FlowVersions.SingleAsync(Ct);
        Assert.DoesNotContain(secret, Encoding.UTF8.GetString(version.Content));

        // Steps read a setting whatever its case, so it's a password however it's written.
        var users = await _client.CreateFlowAsync(Flow("Users", "GET", "/users", CatchAll(Status(),
            Step("auth-check", new { mode = "basic", users = new[] { new { username = "kim", Password = secret } } }))));
        Assert.StartsWith("enc:", (string)users.Branches[0].Processors![1].Settings!["users"]![0]!["Password"]!);

        version.Content = Encoding.UTF8.GetBytes(System.Text.RegularExpressions.Regex.Replace(Encoding.UTF8.GetString(version.Content), "enc:[^\"]+", secret));
        await db.SaveChangesAsync(Ct);
        await RestoreAsync(flow.Id, version.Id);
        Assert.DoesNotContain(secret, await _client.GetStringAsync($"/admin/api/flows/{flow.Id}", Ct));
    }

    [Fact]
    public async Task Two_flows_with_one_route_in_a_file_count_as_one_change()
    {
        var flow = await _client.CreateFlowAsync(Answering("b"));
        await ImportAsync(new[] { Answering("a"), Answering("b") });
        Assert.Empty(await VersionsAsync(flow.Id));

        // A later one that can't be saved doesn't stand in the way of one that can.
        await ImportAsync(new[] { Answering("a"), Answering("c"), Answering("{{ if") });
        var field = Assert.Single(Assert.Single(await ChangesAsync(flow.Id, Assert.Single(await VersionsAsync(flow.Id)).Id)).Fields);
        Assert.Equal(("b", "c"), (field.Before, field.After));
    }

    [Fact]
    public async Task A_broken_flow_in_a_file_doesnt_stop_the_others()
    {
        var file = """
            [{ "name": "Good", "method": "GET", "pathTemplate": "/good", "enabled": true, "priority": 0, "branches": [] },
             { "name": "Null branch", "method": "GET", "pathTemplate": "/b1", "enabled": true, "priority": 0, "branches": [null] },
             { "name": "Null step", "method": "GET", "pathTemplate": "/b2", "enabled": true, "priority": 0, "branches": [{ "name": "x", "processors": [null] }] },
             { "name": "Twice", "method": "GET", "pathTemplate": "/b3", "enabled": true, "priority": 0, "branches": [{ "name": "x", "processors": [{ "type": "response-setup", "settings": { "a": 1, "a": 2 } }] }] },
             { "name": "Good too", "method": "GET", "pathTemplate": "/good", "enabled": true, "priority": 0, "branches": [] }]
            """;
        var response = await _client.PostAsync("/admin/api/flows/import?onConflict=replace", new StringContent(file, Encoding.UTF8, "application/json"), Ct);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        var result = (await response.Content.ReadFromJsonAsync<FlowImportResult>(Ct))!;
        Assert.Equal(["Good too (GET /good)"], result.Created);
        Assert.Equal(["Good (GET /good)"], result.Repeated!);
        Assert.Empty(result.Skipped);
        Assert.Equal([1, 2, 3], result.Problems.Select(p => p.Index));
    }

    [Fact]
    public async Task Passwords_must_be_text_and_exports_never_hold_one()
    {
        static object With(object saslPassword) => Flow("Numbers", "GET", "/n", CatchAll(Status(),
            Step("publish-message", new { broker = "rabbitmq", amqpUri = "amqp://127.0.0.1:1/", routingKey = "q", saslPassword })));
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PostAsJsonAsync("/admin/api/flows", With(12345678), Ct)).StatusCode);

        var left = Guid.NewGuid().ToString("N");
        // One saved before its field was a password.
        var flow = await _client.CreateFlowAsync(With("text"));
        await using var db = await _factory.Services.GetRequiredService<IDbContextFactory<DevEchoDbContext>>().CreateDbContextAsync(Ct);
        await db.FlowProcessors.Where(p => p.Type == "publish-message").ExecuteUpdateAsync(set => set.SetProperty(p => p.Settings, """{"saslPassword":"XX"}""".Replace("XX", left)), Ct);
        var export = await (await _client.PostAsJsonAsync("/admin/api/flows/export", new { ids = new[] { flow.Id } }, Ct)).Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain(left, export);
        Assert.Contains("env.DEVECHO_NUMBERS_SASLPASSWORD", export);
    }

    [Fact]
    public async Task Switched_off_versions_left_from_before_cant_be_restored()
    {
        using var factory = new DevEchoFactory { ExtraSettings = { ["DevEcho:MaxFlowVersions"] = "0" } };
        using var client = factory.CreateClient();
        var flow = await client.CreateFlowAsync(Answering("now"));
        await using var db = await factory.Services.GetRequiredService<IDbContextFactory<DevEchoDbContext>>().CreateDbContextAsync(Ct);
        var left = new FlowVersion { FlowId = flow.Id, ReplacedAt = DateTime.UtcNow, Content = FlowContent.From(flow).ToJson() };
        db.FlowVersions.Add(left);
        await db.SaveChangesAsync(Ct);

        Assert.Empty((await VersionsAsync(client, flow.Id)).Items);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(Url(flow.Id, $"/{left.Id}/changes"), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync(Url(flow.Id, $"/{left.Id}/restore"), null, Ct)).StatusCode);
    }

    [Fact]
    public void Passwords_in_rows_unknown_steps_and_odd_cases_are_hidden_too()
    {
        var comparer = _factory.Services.GetRequiredService<FlowComparer>();
        var made = Guid.NewGuid().ToString("N");
        static FlowContent Content(params (string Type, string Settings)[] steps) => new("F", null, "GET", "/", 0,
            [new BranchDto("Catch-all", true, true, [], steps.Select(s => new ProcessorStepDto(s.Type, true, JsonNode.Parse(s.Settings)!.AsObject())).ToList())], null);
        var text = System.Text.Json.JsonSerializer.Serialize(comparer.Compare(Content(), Content(
            ("auth-check", $$"""{ "mode": "basic", "users": [{ "username": "sam", "password": "{{made}}" }, { "username": "kim", "Password": "{{made}}" }] }"""),
            ("verify-signature", $$"""{ "Secret": "{{made}}" }"""),
            ("long-gone", """{ "a": { "b": "enc:left-behind" }, "twice": 1, "twice": 2 }"""))));
        Assert.Contains("sam", text);
        Assert.DoesNotContain(made, text);
        Assert.DoesNotContain("left-behind", text);
    }

    [Fact]
    public async Task Branches_and_steps_are_followed_when_they_move()
    {
        var a = Branch("A", [Condition("query", "x", "equals", "1")], Status(), Body("a"));
        var b = Branch("B", null, Status("201"), Body("b"));
        var flow = await _client.CreateFlowAsync(Flow("F", "GET", "/f", a, b, CatchAll(Status(), Step("delay", new { milliseconds = 1 }), Body("c"))));

        await SaveAsync(flow.Id, Flow("G", "GET", "/f",
            Branch("B", null, Status("202"), Body("b")),
            Branch("Renamed", [Condition("query", "x", "equals", "1")], Status(), Body("a")),
            CatchAll(Status(), Body("c"), Step("delay", new { milliseconds = 1 }), Step("note", new { text = "new" }))));

        var changes = await ChangesAsync(flow.Id, Assert.Single(await VersionsAsync(flow.Id)).Id);
        Assert.Equal(["Name", "Branch order"], changes[0].Fields.Select(f => f.Label));
        Assert.Equal(("B", 1, "201", "202"), (changes[1].Branch, changes[1].StepNumber, changes[1].Fields.Single().Before, changes[1].Fields.Single().After));
        Assert.Equal(("Renamed", null, "A"), (changes[2].Branch, changes[2].Step, changes[2].Fields.Single().Before));
        Assert.Equal(("Catch-all", (string?)null, "Step order"), (changes[3].Branch, changes[3].Step, changes[3].Fields.Single().Label));
        Assert.Equal(("added", 4), (changes[4].Kind, changes[4].StepNumber));
        Assert.Equal(5, changes.Count);
    }

    [Fact]
    public async Task Headers_read_as_lines()
    {
        static object With(string value) => Flow("F", "GET", "/f", CatchAll(new { statusCode = "200", headers = new[] { new { name = "X-One", value }, new { name = "X-Two", value = "2" } } }));
        var flow = await _client.CreateFlowAsync(With("a"));
        await SaveAsync(flow.Id, With("b"));

        var field = Assert.Single(Assert.Single(await ChangesAsync(flow.Id, Assert.Single(await VersionsAsync(flow.Id)).Id)).Fields);
        Assert.Equal(("X-One: a\nX-Two: 2", "X-One: b\nX-Two: 2", "text"), (field.Before, field.After, field.Format));
    }

    [Theory]
    [InlineData("MaxFlowVersions", "3", 3)]
    [InlineData("MaxFlowVersionBytes", "1", 1)]
    [InlineData("MaxFlowVersions", "0", 0)]
    public async Task Old_versions_make_room_for_new_ones(string setting, string value, int expected)
    {
        using var factory = new DevEchoFactory { ExtraSettings = { [$"DevEcho:{setting}"] = value } };
        using var client = factory.CreateClient();
        var other = await client.CreateFlowAsync(Answering("0", "/other"));
        (await client.PutAsJsonAsync($"/admin/api/flows/{other.Id}", Answering("1", "/other"), Ct)).EnsureSuccessStatusCode();
        var flow = await client.CreateFlowAsync(Answering("0"));
        for (var i = 1; i <= 6; i++)
        {
            (await client.PutAsJsonAsync($"/admin/api/flows/{flow.Id}", Answering($"{i}"), Ct)).EnsureSuccessStatusCode();
        }

        var versions = (await VersionsAsync(client, flow.Id)).Items;
        Assert.Equal(expected, versions.Count);
        Assert.Equal(Math.Min(expected, 1), (await VersionsAsync(client, other.Id)).Items.Count);
        if (expected > 0)
        {
            (await client.PostAsync(Url(flow.Id, $"/{versions[^1].Id}/restore"), null, Ct)).EnsureSuccessStatusCode();
            Assert.Equal($"{6 - expected}", await client.GetStringAsync("/v", Ct));
        }
    }

    [Fact]
    public async Task Versions_belong_to_one_flow_and_go_with_it()
    {
        var flow = await _client.CreateFlowAsync(Answering("one"));
        await SaveAsync(flow.Id, Answering("two"));
        await SaveAsync(flow.Id, Answering("three"));
        var other = await _client.CreateFlowAsync(Answering("other", "/other"));
        var version = (await VersionsAsync(flow.Id))[0].Id;

        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync(Url(other.Id, $"/{version}/changes"), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.PostAsync(Url(other.Id, $"/{version}/restore"), null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.DeleteAsync(Url(other.Id, $"/{version}"), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync(Url(Guid.NewGuid()), Ct)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await _client.DeleteAsync(Url(flow.Id, $"/{version}"), Ct)).StatusCode);
        Assert.Single(await VersionsAsync(flow.Id));
        (await _client.DeleteAsync($"/admin/api/flows/{flow.Id}", Ct)).EnsureSuccessStatusCode();
        await using var db = await _factory.Services.GetRequiredService<IDbContextFactory<DevEchoDbContext>>().CreateDbContextAsync(Ct);
        Assert.Equal(0, await db.FlowVersions.CountAsync(Ct));
    }

    [Fact]
    public async Task A_version_that_no_longer_passes_our_checks_is_not_restored()
    {
        var flow = await _client.CreateFlowAsync(Answering("one"));
        await SaveAsync(flow.Id, Answering("two"));
        var version = Assert.Single(await VersionsAsync(flow.Id)).Id;
        await using (var db = await _factory.Services.GetRequiredService<IDbContextFactory<DevEchoDbContext>>().CreateDbContextAsync(Ct))
        {
            var row = await db.FlowVersions.SingleAsync(Ct);
            row.Content = (FlowContent.Parse(row.Content) with { PathTemplate = "/admin/x" }).ToJson();
            await db.SaveChangesAsync(Ct);
        }

        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PostAsync(Url(flow.Id, $"/{version}/restore"), null, Ct)).StatusCode);
        Assert.Equal("two", await _client.GetStringAsync("/v", Ct));
    }

    [Fact]
    public async Task Many_saves_at_once_keep_every_version_in_order()
    {
        var flow = await _client.CreateFlowAsync(Answering("start"));
        await Task.WhenAll(Enumerable.Range(0, 10).Select(i => SaveAsync(flow.Id, Answering($"{i}"))));

        var versions = await VersionsAsync(flow.Id);
        Assert.Equal(10, versions.Count);
        Assert.Equal(10, versions.Select(v => v.Id).Distinct().Count());
        Assert.All(await Task.WhenAll(versions.Zip(versions.Skip(1), (newer, older) => ChangesAsync(flow.Id, older.Id, newer.Id))), c => Assert.Single(c));
    }

    [Fact]
    public async Task A_database_from_before_versions_keeps_its_flows()
    {
        var path = Path.Combine(_factory.DataDirectory, "old.db");
        var options = new DbContextOptionsBuilder<DevEchoDbContext>().UseSqlite($"Data Source={path};Pooling=False").Options;
        await using var db = new DevEchoDbContext(options);
        await db.GetService<IMigrator>().MigrateAsync("20261222214336_FlowGroups", Ct);
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO Flows (Id, Name, Method, PathTemplate, Priority, Enabled, CreatedAt, UpdatedAt)
            VALUES ('01900000-0000-7000-8000-000000000001', 'Old', 'GET', '/old', 0, 1, '2026-12-01 00:00:00', '2026-12-01 00:00:00');
            """, Ct);

        await db.Database.MigrateAsync(Ct);

        Assert.Equal("Old", (await db.Flows.SingleAsync(Ct)).Name);
        Assert.Equal(0, await db.FlowVersions.CountAsync(Ct));
        Assert.False(db.Database.HasPendingModelChanges());
    }
}
