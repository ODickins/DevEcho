using DevEcho.Server.Data;

namespace DevEcho.Tests;

public sealed class OrderedIdTests
{
    [Fact]
    public void Ids_made_in_the_same_millisecond_sort_in_the_order_they_were_made()
    {
        // Far more than one millisecond holds, compared as text because that's how SQLite stores and sorts them.
        var ids = Enumerable.Range(0, 20_000).Select(_ => OrderedId.New().ToString()).ToList();
        Assert.Equal(ids.Order(StringComparer.Ordinal), ids);
        Assert.Equal(ids.Count, ids.Distinct().Count());
    }

    [Fact]
    public void Ids_keep_their_order_when_the_clock_goes_back()
    {
        var before = OrderedId.New();
        var after = OrderedId.New(DateTimeOffset.UtcNow.AddHours(-1));
        Assert.True(after > before);
    }

    [Fact]
    public void Ids_are_version_7_with_the_current_time()
    {
        var id = OrderedId.New();
        Assert.Equal(7, id.Version);
        Assert.InRange(id.Variant, 8, 11);
        var milliseconds = Convert.ToInt64(id.ToString("N")[..12], 16);
        Assert.InRange(DateTimeOffset.FromUnixTimeMilliseconds(milliseconds), DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddMinutes(1));
    }
}
