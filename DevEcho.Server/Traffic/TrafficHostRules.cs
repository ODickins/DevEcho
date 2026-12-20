using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace DevEcho.Server.Traffic;

/// <summary>
/// Which hosts we record. Excluded hosts, and hosts missing from a non-empty include list, are passed through
/// untouched and never recorded or decrypted. Patterns: "api.example.com" (that host), "*.example.com" (the host and
/// every subdomain), "*" (everything), or an IP address.
/// </summary>
public sealed class TrafficHostRules(IOptions<TrafficOptions> options)
{
    private volatile Lists _lists = new(Clean(options.Value.IncludeHosts), Clean(options.Value.ExcludeHosts));

    public IReadOnlyList<string> Include => _lists.Include;

    public IReadOnlyList<string> Exclude => _lists.Exclude;

    public bool ShouldRecord(string host)
    {
        var lists = _lists;
        var name = host.Trim().TrimEnd('.').ToLowerInvariant();
        if (lists.Exclude.Any(p => Matches(p, name)))
        {
            return false;
        }

        return lists.Include.Count == 0 || lists.Include.Any(p => Matches(p, name));
    }

    public static bool Matches(string pattern, string host)
    {
        if (pattern == "*")
        {
            return true;
        }

        if (pattern.StartsWith("*.", StringComparison.Ordinal))
        {
            var root = pattern[2..];
            return host == root || host.EndsWith("." + root, StringComparison.Ordinal);
        }

        return host == pattern;
    }

    /// <summary>The host lists live in one row. Looking it up by id keeps EF Core from warning about First without OrderBy.</summary>
    private const int SettingsRowId = 1;

    /// <summary>Loads the lists saved from the Traffic page, when there are any.</summary>
    public async Task LoadAsync(TrafficDbContext db, CancellationToken cancellationToken)
    {
        var row = await db.Settings.AsNoTracking().FirstOrDefaultAsync(x => x.Id == SettingsRowId, cancellationToken);
        if (row is not null)
        {
            _lists = new Lists(
                Clean(JsonSerializer.Deserialize<string[]>(row.IncludeHosts) ?? []),
                Clean(JsonSerializer.Deserialize<string[]>(row.ExcludeHosts) ?? []));
        }
    }

    public async Task SaveAsync(TrafficDbContext db, IEnumerable<string> include, IEnumerable<string> exclude, CancellationToken cancellationToken)
    {
        var lists = new Lists(Clean(include), Clean(exclude));
        var row = await db.Settings.FirstOrDefaultAsync(x => x.Id == SettingsRowId, cancellationToken);
        if (row is null)
        {
            row = new TrafficSettingsRow { Id = SettingsRowId };
            db.Settings.Add(row);
        }

        row.IncludeHosts = JsonSerializer.Serialize(lists.Include);
        row.ExcludeHosts = JsonSerializer.Serialize(lists.Exclude);
        await db.SaveChangesAsync(cancellationToken);
        _lists = lists;
    }

    /// <summary>A problem with a pattern, or null when it's fine.</summary>
    public static string? Problem(string pattern)
    {
        var p = pattern.Trim().ToLowerInvariant();
        if (p.Length == 0 || p == "*")
        {
            return null;
        }

        var name = p.StartsWith("*.", StringComparison.Ordinal) ? p[2..] : p;
        if (name.Contains('*'))
        {
            return $"'{pattern}': a * can only start a pattern, as in *.example.com.";
        }

        if (name.Contains('/') || name.Contains(':') && !System.Net.IPAddress.TryParse(name.Trim('[', ']'), out _))
        {
            return $"'{pattern}': give a host name without a scheme, port or path, such as api.example.com.";
        }

        return null;
    }

    private static List<string> Clean(IEnumerable<string> patterns) => patterns
        .Select(p => p.Trim().TrimEnd('.').ToLowerInvariant())
        .Where(p => p.Length > 0)
        .Distinct()
        .ToList();

    private sealed record Lists(List<string> Include, List<string> Exclude);
}
