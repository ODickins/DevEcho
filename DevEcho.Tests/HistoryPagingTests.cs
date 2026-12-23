using System.Net.Http.Json;
using DevEcho.Server.Admin;

namespace DevEcho.Tests;

/// <summary>History in numbered pages, which must hold still while new requests arrive.</summary>
public sealed class HistoryPagingTests : IDisposable
{
    private readonly DevEchoFactory _factory = new();
    private readonly HttpClient _client;

    public HistoryPagingTests() => _client = _factory.CreateClient();

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task RecordAsync(int from, int to)
    {
        for (var i = from; i <= to; i++)
        {
            await _client.GetAsync($"/orders/{i}", Ct);
            // One at a time, so the order in History is the order here.
            await _client.WaitForHistoryAsync(i);
        }
    }

    private async Task<HistoryPageDto> PageAsync(string query) =>
        (await _client.GetFromJsonAsync<HistoryPageDto>($"/admin/api/history?{query}", Ct))!;

    private static string[] Paths(HistoryPageDto page) => [.. page.Items.Select(i => i.Path)];

    [Fact]
    public async Task Pages_run_from_newest_to_oldest_and_say_how_many_there_are()
    {
        await RecordAsync(1, 5);

        var first = await PageAsync("page=1&take=2");
        Assert.Equal(["/orders/5", "/orders/4"], Paths(first));
        Assert.Equal((5, 1), (first.Total, first.Page));

        var last = await PageAsync("page=3&take=2");
        Assert.Equal(["/orders/1"], Paths(last));
        Assert.Null(last.NextBeforeId);
    }

    [Fact]
    public async Task A_page_past_either_end_gives_the_nearest_one()
    {
        await RecordAsync(1, 3);

        var past = await PageAsync($"page={int.MaxValue}&take=2");
        Assert.Equal(["/orders/1"], Paths(past));
        Assert.Equal(2, past.Page);
        Assert.Equal(1, (await PageAsync("page=-4&take=2")).Page);

        var none = await PageAsync("page=3&search=nothing-like-this");
        Assert.Empty(none.Items);
        Assert.Equal((0, 1), (none.Total, none.Page));
    }

    [Fact]
    public async Task Pinned_pages_hold_still_while_requests_arrive()
    {
        await RecordAsync(1, 4);
        var newest = (await PageAsync("page=1&take=2")).Items[0].Id;
        await RecordAsync(5, 7);

        var second = await PageAsync($"page=2&take=2&upToId={newest}");
        Assert.Equal(["/orders/2", "/orders/1"], Paths(second));
        Assert.Equal(4, second.Total);
    }

    [Fact]
    public async Task The_total_counts_only_what_the_filters_let_through()
    {
        await RecordAsync(1, 3);

        var found = await PageAsync("page=1&take=1&search=orders/2");
        Assert.Equal(["/orders/2"], Paths(found));
        Assert.Equal(1, found.Total);
    }

    [Fact]
    public async Task Without_a_page_number_nothing_is_counted()
    {
        await RecordAsync(1, 1);
        Assert.Null((await PageAsync("take=1")).Total);
    }
}
