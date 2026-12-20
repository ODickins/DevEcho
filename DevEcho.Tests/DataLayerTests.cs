using System.Net.Http.Json;
using DevEcho.Server.Data;
using DevEcho.Server.History;
using DevEcho.Server.State;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using static DevEcho.Tests.TestHelpers;

namespace DevEcho.Tests;

/// <summary>EF Core and SQLite behaviour: cascades, orphans, batching and query settings.</summary>
public sealed class DataLayerTests : IDisposable
{
    private readonly DevEchoFactory _factory = new();
    private readonly HttpClient _client;

    public DataLayerTests() => _client = _factory.CreateClient();

    public void Dispose() => _factory.Dispose();

    private async Task<T> WithDbAsync<T>(Func<DevEchoDbContext, Task<T>> action)
    {
        using var scope = _factory.Services.CreateScope();
        return await action(scope.ServiceProvider.GetRequiredService<DevEchoDbContext>());
    }

    [Fact]
    public async Task Saving_and_deleting_a_flow_leaves_no_orphan_branches_or_processors()
    {
        var flow = await _client.CreateFlowAsync(Flow("Orphans", "GET", "/orphans",
            Branch("One", null, Status(), Body("1")),
            Branch("Two", null, Status(), Body("2"))));

        Assert.Equal(3, await WithDbAsync(db => db.FlowBranches.CountAsync()));
        Assert.Equal(5, await WithDbAsync(db => db.FlowProcessors.CountAsync()));

        // Disabling (any save) replaces the branches; the old ones and their processors must go.
        (await _client.PutAsJsonAsync($"/admin/api/flows/{flow.Id}", new { name = "Orphans", method = "GET", pathTemplate = "/orphans", enabled = false, priority = 0,
                branches = new[] { Branch("Only", null, Status(), Body("x")) } }, cancellationToken: TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();

        Assert.Equal(2, await WithDbAsync(db => db.FlowBranches.CountAsync()));
        Assert.Equal(3, await WithDbAsync(db => db.FlowProcessors.CountAsync()));
        var saved = await _client.GetFromJsonAsync<DevEcho.Server.Admin.FlowDto>($"/admin/api/flows/{flow.Id}", cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(saved!.Enabled);
        Assert.Equal(["Only", "Catch-all"], saved.Branches.Select(b => b.Name));

        (await _client.DeleteAsync($"/admin/api/flows/{flow.Id}", TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();
        Assert.Equal(0, await WithDbAsync(db => db.FlowBranches.CountAsync()));
        Assert.Equal(0, await WithDbAsync(db => db.FlowProcessors.CountAsync()));
    }

    [Fact]
    public async Task Deleting_a_flow_clears_the_stores_scoped_to_it()
    {
        var flow = await _client.CreateFlowAsync(Flow("Stores", "GET", "/stores", CatchAll(Status())));
        var store = _factory.Services.GetRequiredService<StateStore>();
        store.Update(flow.Id.ToString(), "carts", "a", data => data["n"] = 1, ttl: null);
        store.Update(StoreEntry.AllFlows, "shared", "a", data => data["n"] = 1, ttl: null);
        await WaitForAsync(async () => await WithDbAsync(db => db.StoreEntries.CountAsync()) == 2);

        (await _client.DeleteAsync($"/admin/api/flows/{flow.Id}", TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();

        Assert.Equal(["shared"], store.List().Select(e => e.StoreName));
        await WaitForAsync(async () => await WithDbAsync(db => db.StoreEntries.CountAsync()) == 1);
    }

    [Fact]
    public async Task Cleanup_deletes_a_backlog_larger_than_one_batch()
    {
        await WithDbAsync(async db =>
        {
            db.History.AddRange(Enumerable.Range(0, 2_345).Select(i =>
                new HistoryEntry { Timestamp = DateTime.UtcNow.AddDays(-30).AddSeconds(i), Method = "GET", Path = "/old" }));
            db.History.Add(new HistoryEntry { Timestamp = DateTime.UtcNow, Method = "GET", Path = "/new" });
            return await db.SaveChangesAsync();
        });

        var deleted = await _factory.Services.GetRequiredService<HistoryCleaner>().CleanupAsync(CancellationToken.None);

        Assert.Equal(2_345, deleted);
        Assert.Equal(["/new"], await WithDbAsync(db => db.History.Select(h => h.Path).ToListAsync()));
    }

    [Fact]
    public async Task Queries_split_multiple_collection_includes_by_default()
    {
        var behavior = await WithDbAsync(db => Task.FromResult(
            RelationalOptionsExtension.Extract(db.GetService<IDbContextOptions>()).QuerySplittingBehavior));
        Assert.Equal(QuerySplittingBehavior.SplitQuery, behavior);
    }

    [Fact]
    public async Task History_columns_put_the_raw_bodies_last()
    {
        var columns = await WithDbAsync(db => db.Database
            .SqlQueryRaw<string>("SELECT name AS Value FROM pragma_table_info('History') ORDER BY cid")
            .ToListAsync());

        Assert.Equal(["Id", "Timestamp", "Kind"], columns.Take(3));
        Assert.Equal(["RequestBodyData", "ResponseBodyData"], columns.TakeLast(2));
    }

    private static async Task WaitForAsync(Func<Task<bool>> condition)
    {
        for (var attempt = 0; attempt < 50; attempt++)
        {
            if (await condition())
            {
                return;
            }

            await Task.Delay(100);
        }

        throw new TimeoutException("Condition never became true.");
    }
}
