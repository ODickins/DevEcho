namespace DevEcho.Server.Admin;

/// <summary>Turns a page number someone asked for into the rows to read.</summary>
public static class PageNumbers
{
    /// <summary>
    /// The page to show and how many rows come before it. A number outside the list gives the nearest page there is;
    /// null, for callers that don't use numbered pages, skips nothing.
    /// </summary>
    public static (int? Page, int Skip) Locate(int? wanted, int total, int pageSize)
    {
        if (wanted is not { } number)
        {
            return (null, 0);
        }

        var lastPage = Math.Max(1, (int)(((long)total + pageSize - 1) / pageSize));
        var page = Math.Clamp(number, 1, lastPage);
        return (page, (page - 1) * pageSize);
    }
}
