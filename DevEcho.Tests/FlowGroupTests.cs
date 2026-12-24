using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DevEcho.Server.Admin;
using DevEcho.Server.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using static DevEcho.Tests.TestHelpers;

namespace DevEcho.Tests;

/// <summary>Flow groups: organising flows, switching a group on and off, and moving groups between servers.</summary>
public sealed class FlowGroupTests : IDisposable
{
    private readonly DevEchoFactory _factory = new();
    private readonly HttpClient _client;

    public FlowGroupTests() => _client = _factory.CreateClient();

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static object InGroup(string name, string path, string? group, bool enabled = true, bool? groupEnabled = null) => new
    {
        name, method = "GET", pathTemplate = path, enabled, priority = 0, group, groupEnabled,
        branches = new[] { CatchAll(Status(), Body(name)) },
    };

    private async Task<List<FlowGroupDto>> GroupsAsync() => (await _client.GetFromJsonAsync<List<FlowGroupDto>>("/admin/api/flow-groups", Ct))!;

    private async Task<FlowDto> FlowAsync(Guid id) => (await _client.GetFromJsonAsync<FlowDto>($"/admin/api/flows/{id}", Ct))!;

    private Task<HttpResponseMessage> PatchAsync(Guid id, object change) => _client.PatchAsJsonAsync($"/admin/api/flow-groups/{id}", change, Ct);

    private async Task<HttpStatusCode> GetAsync(string path) => (await _client.GetAsync(path, Ct)).StatusCode;

    private async Task<JsonArray> ExportAsync(object input)
    {
        var response = await _client.PostAsJsonAsync("/admin/api/flows/export", input, Ct);
        response.EnsureSuccessStatusCode();
        return JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!.AsArray();
    }

    private async Task<FlowImportResult> ImportAsync(object flows, string onConflict)
    {
        var response = await _client.PostAsJsonAsync($"/admin/api/flows/import?onConflict={onConflict}", flows, Ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<FlowImportResult>(Ct))!;
    }

    private static async Task<string> ErrorAsync(HttpResponseMessage response, string field)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        return (string)(await response.Content.ReadFromJsonAsync<JsonObject>(Ct))!["errors"]![field]![0]!;
    }

    [Fact]
    public async Task Saving_a_flow_makes_its_group_once_whatever_the_case()
    {
        var one = await _client.CreateFlowAsync(InGroup("One", "/one", " Payments "));
        var two = await _client.CreateFlowAsync(InGroup("Two", "/two", "payments"));

        Assert.Equal("Payments", one.Group);
        Assert.True(one.GroupEnabled);
        Assert.Equal("Payments", two.Group);
        var group = Assert.Single(await GroupsAsync());
        Assert.Equal(2, group.Flows);

        // Saving without mentioning a group leaves the flow in it. An empty one takes it out; the group stays.
        var kept = await _client.PutAsJsonAsync($"/admin/api/flows/{one.Id}", InGroup("One", "/one", null), Ct);
        Assert.Equal("Payments", (await kept.Content.ReadFromJsonAsync<FlowDto>(Ct))!.Group);
        (await _client.PutAsJsonAsync($"/admin/api/flows/{one.Id}", InGroup("One", "/one", ""), Ct)).EnsureSuccessStatusCode();
        Assert.Null((await FlowAsync(one.Id)).Group);
        Assert.Equal(1, Assert.Single(await GroupsAsync()).Flows);
    }

    [Fact]
    public async Task Many_flows_saved_at_once_share_one_new_group()
    {
        await Task.WhenAll(Enumerable.Range(0, 12).Select(i => _client.CreateFlowAsync(InGroup($"Flow {i}", $"/many/{i}", "Together"))));

        Assert.Equal(12, Assert.Single(await GroupsAsync()).Flows);
    }

    [Fact]
    public async Task Switching_a_group_off_stops_its_flows_and_on_again_keeps_each_flows_own_switch()
    {
        await _client.CreateFlowAsync(InGroup("On", "/on", "Payments"));
        var off = await _client.CreateFlowAsync(InGroup("Off", "/off", "Payments", enabled: false));
        await _client.CreateFlowAsync(InGroup("Outside", "/outside", null));
        var group = Assert.Single(await GroupsAsync());
        Assert.Equal(HttpStatusCode.OK, await GetAsync("/on"));

        (await PatchAsync(group.Id, new { enabled = false })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NotFound, await GetAsync("/on"));
        Assert.Equal(HttpStatusCode.OK, await GetAsync("/outside"));
        Assert.False((await FlowAsync(off.Id)).GroupEnabled);

        (await PatchAsync(group.Id, new { enabled = true })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.OK, await GetAsync("/on"));
        Assert.Equal(HttpStatusCode.NotFound, await GetAsync("/off"));
        Assert.False((await FlowAsync(off.Id)).Enabled);
    }

    [Fact]
    public async Task A_flow_in_a_group_that_is_off_can_still_be_tested()
    {
        var saved = await _client.CreateFlowAsync(InGroup("Quiet", "/shared", "Off for now", groupEnabled: false));
        await _client.CreateFlowAsync(InGroup("Answering", "/shared", null));
        Assert.Equal("Answering", await _client.GetStringAsync("/shared", Ct));

        // By name, and by its saved group when none is mentioned.
        // Where real requests go only matters for a flow that gets any.
        foreach (var (group, usual) in new[] { ("off for now", null), ("Not made yet", "Answering"), (null, null), ("", "Answering") })
        {
            var response = await _client.PostAsJsonAsync("/admin/api/flows/test",
                new { flow = InGroup("Quiet", "/shared", group), flowId = saved.Id, request = new { method = "GET", path = "/shared" } }, Ct);

            var test = (await response.Content.ReadFromJsonAsync<JsonObject>(Ct))!;
            Assert.Equal("Quiet", (string?)test["body"]);
            Assert.Equal(usual, (string?)test["usualFlowName"]);
        }
    }

    [Fact]
    public async Task Renaming_checks_the_name_and_changing_one_thing_leaves_the_other()
    {
        var flow = await _client.CreateFlowAsync(InGroup("One", "/one", "First"));
        (await _client.PostAsJsonAsync("/admin/api/flow-groups", new { name = "Second", enabled = false }, Ct)).EnsureSuccessStatusCode();
        var first = (await GroupsAsync()).Single(g => g.Name == "First");
        var second = (await GroupsAsync()).Single(g => g.Name == "Second");
        Assert.False(second.Enabled);

        Assert.Contains("already a group", await ErrorAsync(await PatchAsync(first.Id, new { name = "SECOND" }), "name"));
        Assert.Contains("already a group", await ErrorAsync(await _client.PostAsJsonAsync("/admin/api/flow-groups", new { name = "first" }, Ct), "name"));
        Assert.Contains("required", await ErrorAsync(await PatchAsync(first.Id, new { name = " " }), "name"));
        Assert.Contains("100", await ErrorAsync(await PatchAsync(first.Id, new { name = new string('x', 101) }), "name"));
        Assert.Contains("control", await ErrorAsync(await _client.PostAsJsonAsync("/admin/api/flows", InGroup("Bad", "/bad", "a\nb"), Ct), "group"));

        (await PatchAsync(second.Id, new { name = "second" })).EnsureSuccessStatusCode();
        Assert.False((await GroupsAsync()).Single(g => g.Id == second.Id).Enabled);
        (await PatchAsync(first.Id, new { name = "Renamed" })).EnsureSuccessStatusCode();
        Assert.Equal("Renamed", (await FlowAsync(flow.Id)).Group);
        Assert.Equal(HttpStatusCode.NotFound, (await PatchAsync(Guid.NewGuid(), new { enabled = false })).StatusCode);
    }

    [Fact]
    public async Task Moving_and_deleting_a_group_keep_the_flows()
    {
        var one = await _client.CreateFlowAsync(InGroup("One", "/one", null));
        var two = await _client.CreateFlowAsync(InGroup("Two", "/two", "Old"));

        (await _client.PostAsJsonAsync("/admin/api/flows/group", new { ids = new[] { one.Id, two.Id }, group = "New" }, Ct)).EnsureSuccessStatusCode();
        var made = (await GroupsAsync()).Single(g => g.Name == "New");
        Assert.Equal(2, made.Flows);

        (await PatchAsync(made.Id, new { enabled = false })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NoContent, (await _client.DeleteAsync($"/admin/api/flow-groups/{made.Id}", Ct)).StatusCode);
        Assert.Null((await FlowAsync(one.Id)).Group);
        Assert.Equal(HttpStatusCode.OK, await GetAsync("/two"));

        (await _client.PostAsJsonAsync("/admin/api/flows/group", new { ids = new[] { one.Id }, group = "Old" }, Ct)).EnsureSuccessStatusCode();
        (await _client.PostAsJsonAsync("/admin/api/flows/group", new { ids = new[] { one.Id }, group = "" }, Ct)).EnsureSuccessStatusCode();
        Assert.Null((await FlowAsync(one.Id)).Group);
    }

    [Fact]
    public async Task Duplicating_a_flow_keeps_its_group()
    {
        var flow = await _client.CreateFlowAsync(InGroup("One", "/one", "Payments"));
        var copy = await (await _client.PostAsync($"/admin/api/flows/{flow.Id}/duplicate", null, Ct)).Content.ReadFromJsonAsync<FlowDto>(Ct);

        Assert.Equal("Payments", copy!.Group);
        Assert.Equal(2, Assert.Single(await GroupsAsync()).Flows);
    }

    [Fact]
    public async Task A_group_exports_on_its_own_and_comes_back_with_its_switch()
    {
        await _client.CreateFlowAsync(InGroup("One", "/one", "Payments"));
        await _client.CreateFlowAsync(InGroup("Two", "/two", "Payments"));
        await _client.CreateFlowAsync(InGroup("Other", "/other", null));
        (await _client.PostAsJsonAsync("/admin/api/flow-groups", new { name = "Empty" }, Ct)).EnsureSuccessStatusCode();
        var groups = await GroupsAsync();
        var payments = groups.Single(g => g.Name == "Payments");
        (await PatchAsync(payments.Id, new { enabled = false })).EnsureSuccessStatusCode();

        // An empty group exports nothing, not everything.
        Assert.Empty(await ExportAsync(new { groupId = groups.Single(g => g.Name == "Empty").Id }));
        Assert.Equal(3, (await ExportAsync(new { })).Count);
        var export = await ExportAsync(new { groupId = payments.Id });
        Assert.Equal(["One", "Two"], export.Select(f => (string?)f!["name"]));
        Assert.All(export, f => Assert.Equal("Payments", (string?)f!["group"]));

        using var otherFactory = new DevEchoFactory();
        using var other = otherFactory.CreateClient();
        (await other.PostAsJsonAsync("/admin/api/flows/import", export, Ct)).EnsureSuccessStatusCode();
        var imported = Assert.Single((await other.GetFromJsonAsync<List<FlowGroupDto>>("/admin/api/flow-groups", Ct))!);
        Assert.Equal(("Payments", false, 2), (imported.Name, imported.Enabled, imported.Flows));
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync("/one", Ct)).StatusCode);
    }

    [Fact]
    public async Task Import_changes_an_existing_group_only_when_it_replaces()
    {
        var one = await _client.CreateFlowAsync(InGroup("One", "/one", "Payments"));

        await ImportAsync(new[] { InGroup("One", "/one", "Payments", groupEnabled: false), InGroup("Two", "/two", "Payments", groupEnabled: false) }, "skip");
        Assert.True(Assert.Single(await GroupsAsync()).Enabled);

        await ImportAsync(new[] { InGroup("One", "/one", "Payments", groupEnabled: false) }, "replace");
        Assert.False(Assert.Single(await GroupsAsync()).Enabled);

        // A file from before groups has no "group": the flow is replaced but stays where it was.
        Assert.Single((await ImportAsync(new[] { Flow("One again", "GET", "/one", CatchAll(Status())) }, "replace")).Replaced);
        var flow = await FlowAsync(one.Id);
        Assert.Equal(("One again", "Payments"), (flow.Name, flow.Group));

        // One exported while it was in no group goes back to none.
        (await _client.PostAsJsonAsync("/admin/api/flows/group", new { ids = new[] { one.Id }, group = "" }, Ct)).EnsureSuccessStatusCode();
        var export = await ExportAsync(new { });
        (await _client.PostAsJsonAsync("/admin/api/flows/group", new { ids = new[] { one.Id }, group = "Payments" }, Ct)).EnsureSuccessStatusCode();
        await ImportAsync(export, "replace");
        Assert.Null((await FlowAsync(one.Id)).Group);
    }

    private async Task<FlowImportResult> ImportIntoAsync(object flows, string group, string onConflict = "skip")
    {
        var response = await _client.PostAsJsonAsync($"/admin/api/flows/import?onConflict={onConflict}&group={Uri.EscapeDataString(group)}", flows, Ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<FlowImportResult>(Ct))!;
    }

    private async Task<List<FlowDto>> FlowsInAsync(string? group) =>
        [.. (await _client.GetFromJsonAsync<List<FlowDto>>("/admin/api/flows", Ct))!.Where(f => f.Group == group).OrderBy(f => f.PathTemplate)];

    private static Guid? CalledBy(FlowDto flow) => flow.Branches.SelectMany(b => b.Processors ?? []).Where(p => p.Type == "call-flow")
        .Select(p => (Guid?)Guid.Parse((string)p.Settings!["flowId"]!)).SingleOrDefault();

    [Fact]
    public async Task An_export_imported_into_a_new_group_is_a_second_copy()
    {
        var called = await _client.CreateFlowAsync(InGroup("Called", "/called", "Payments"));
        var caller = await _client.CreateFlowAsync(Flow("Caller", "GET", "/caller", CatchAll(Status(), Step("call-flow", new { flowId = called.Id }))));
        (await _client.PostAsJsonAsync("/admin/api/flows/group", new { ids = new[] { caller.Id }, group = "Payments" }, Ct)).EnsureSuccessStatusCode();
        var payments = Assert.Single(await GroupsAsync());
        (await PatchAsync(payments.Id, new { enabled = false })).EnsureSuccessStatusCode();
        var export = await ExportAsync(new { groupId = payments.Id });

        // The default, skip, leaves nothing out: the flows with the same paths are in another group.
        var result = await ImportIntoAsync(export, " Copy ");
        Assert.Equal(2, result.Created.Count);
        Assert.Empty(result.Skipped);

        // The group it came from was off, which says nothing about this one.
        Assert.Equal([("Copy", true, 2), ("Payments", false, 2)], (await GroupsAsync()).Select(g => (g.Name, g.Enabled, g.Flows)));
        var copies = await FlowsInAsync("Copy");
        Assert.Equal(["/called", "/caller"], copies.Select(f => f.PathTemplate));
        Assert.Equal(copies[0].Id, CalledBy(copies[1]));
        Assert.Equal(called.Id, CalledBy(await FlowAsync(caller.Id)));
        Assert.Equal("Called", await _client.GetStringAsync("/caller", Ct));
    }

    [Fact]
    public async Task Importing_into_a_group_goes_by_the_flows_already_in_it()
    {
        var original = await _client.CreateFlowAsync(InGroup("Original", "/one", "Payments"));
        var loose = await _client.CreateFlowAsync(InGroup("Loose", "/one", null));
        var copy = await _client.CreateFlowAsync(InGroup("Copy", "/one", "Copy", groupEnabled: false));
        var file = new[] { InGroup("New", "/one", "Payments", groupEnabled: true) };

        Assert.Single((await ImportIntoAsync(file, "copy")).Skipped);
        Assert.Single((await ImportIntoAsync(file, "copy", "replace")).Replaced);
        Assert.Equal(("New", "Original", "Loose"), ((await FlowAsync(copy.Id)).Name, (await FlowAsync(original.Id)).Name, (await FlowAsync(loose.Id)).Name));
        Assert.False((await GroupsAsync()).Single(g => g.Name == "Copy").Enabled);

        Assert.Single((await ImportIntoAsync(file, "copy", "keep")).Created);
        Assert.Equal(2, (await FlowsInAsync("Copy")).Count);

        // Empty is no group, so only flows outside any group count.
        Assert.Single((await ImportIntoAsync(file, "", "replace")).Replaced);
        Assert.Equal(("New", null), ((await FlowAsync(loose.Id)).Name, (await FlowAsync(loose.Id)).Group));
        Assert.Equal("Original", (await FlowAsync(original.Id)).Name);
    }

    [Fact]
    public async Task A_flow_imported_into_a_group_calls_the_one_already_there()
    {
        await _client.CreateFlowAsync(InGroup("Called", "/called", "Payments"));
        var there = await _client.CreateFlowAsync(InGroup("Called too", "/called", "Copy"));

        await ImportIntoAsync(new[] { Flow("Caller", "GET", "/caller", CatchAll(Status(), Step("call-flow", new { flow = "GET /called", flowName = "Called" }))) }, "Copy");

        Assert.Equal(there.Id, CalledBy((await FlowsInAsync("Copy")).Single(f => f.Name == "Caller")));
    }

    [Fact]
    public async Task Importing_into_a_group_checks_its_name_first()
    {
        var file = new[] { InGroup("One", "/one", null) };
        Assert.Contains("100", await ErrorAsync(await _client.PostAsJsonAsync($"/admin/api/flows/import?group={new string('x', 101)}", file, Ct), "group"));
        Assert.Empty((await _client.GetFromJsonAsync<List<FlowDto>>("/admin/api/flows", Ct))!);
    }

    [Fact]
    public async Task An_openapi_import_can_put_its_flows_in_a_group()
    {
        const string text = """{ "openapi": "3.0.0", "info": { "title": "Pets", "version": "1" }, "paths": { "/pets": { "get": { "responses": { "200": { "description": "ok" } } } } } }""";

        Assert.Contains("100", await ErrorAsync(await _client.PostAsJsonAsync("/admin/api/openapi/import", new { text, group = new string('x', 101) }, Ct), "group"));
        (await _client.PostAsJsonAsync("/admin/api/openapi/import", new { text, group = "Pets" }, Ct)).EnsureSuccessStatusCode();

        Assert.Equal(("Pets", 1), (Assert.Single(await GroupsAsync()).Name, (await GroupsAsync())[0].Flows));

        // Importing a newer spec over it keeps how the flows were sorted since.
        var flow = Assert.Single((await _client.GetFromJsonAsync<List<FlowDto>>("/admin/api/flows", Ct))!);
        (await _client.PostAsJsonAsync("/admin/api/flows/group", new { ids = new[] { flow.Id }, group = "Mine" }, Ct)).EnsureSuccessStatusCode();
        (await _client.PostAsJsonAsync("/admin/api/openapi/import", new { text, group = "Pets", onConflict = "replace" }, Ct)).EnsureSuccessStatusCode();
        Assert.Equal("Mine", (await FlowAsync(flow.Id)).Group);
    }

    [Fact]
    public async Task A_database_from_before_groups_keeps_its_flows()
    {
        var path = Path.Combine(_factory.DataDirectory, "old.db");
        var options = new DbContextOptionsBuilder<DevEchoDbContext>().UseSqlite($"Data Source={path};Pooling=False").Options;
        await using var db = new DevEchoDbContext(options);
        await db.GetService<IMigrator>().MigrateAsync("20261221092350_HistoryTags", Ct);
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO Flows (Id, Name, Method, PathTemplate, Priority, Enabled, CreatedAt, UpdatedAt)
            VALUES ('01900000-0000-7000-8000-000000000001', 'Old', 'GET', '/old', 0, 1, '2026-12-01 00:00:00', '2026-12-01 00:00:00');
            INSERT INTO FlowBranches (Id, FlowId, "Order", Name, Enabled, IsCatchAll, IsDraft, Conditions)
            VALUES ('01900000-0000-7000-8000-000000000002', '01900000-0000-7000-8000-000000000001', 0, 'Catch-all', 1, 1, 0, '[]');
            """, Ct);

        await db.Database.MigrateAsync(Ct);

        var flow = await db.Flows.Include(f => f.Branches).SingleAsync(Ct);
        Assert.Equal("Old", flow.Name);
        Assert.Null(flow.GroupId);
        Assert.Single(flow.Branches);

        var group = new FlowGroup { Id = Guid.CreateVersion7(), Name = "New", CreatedAt = DateTime.UtcNow };
        db.FlowGroups.Add(group);
        flow.GroupId = group.Id;
        await db.SaveChangesAsync(Ct);
        await db.FlowGroups.ExecuteDeleteAsync(Ct);
        db.ChangeTracker.Clear();
        Assert.Null((await db.Flows.SingleAsync(Ct)).GroupId);
    }
}
