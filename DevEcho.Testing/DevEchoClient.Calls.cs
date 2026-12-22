using System.Text.Json;

namespace DevEcho.Testing;

public sealed partial class DevEchoClient
{
    /// <summary>How long history checks wait by default: DevEcho writes history just after it answers.</summary>
    private static readonly TimeSpan HistoryLag = TimeSpan.FromSeconds(2);

    private const int CallsShown = 10;

    /// <summary>
    /// Checks how many times an <b>Expectations</b> step ran, such as
    /// <c>await devEcho.VerifyCalledAsync("send-sms", times: 1)</c>. With no number, at least once.
    /// </summary>
    /// <param name="name">The step's "Record as" name.</param>
    /// <param name="times">Exactly this many. Use it on its own, without <paramref name="atLeast"/> or <paramref name="atMost"/>.</param>
    /// <param name="atLeast">This many or more.</param>
    /// <param name="atMost">This many or fewer.</param>
    /// <param name="value">Count only calls whose "Also record" value is exactly this, such as an order number. DevEcho looks at the latest 500 calls to the name.</param>
    /// <param name="within">
    /// Keep checking for this long, for work your app does in the background. It returns as soon as the count is right,
    /// so it can't see extra calls that come later. Left out, it checks once: a call is counted before the mock answers it.
    /// </param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <returns>The calls that were counted.</returns>
    /// <exception cref="DevEchoVerificationException">The count was wrong. The message lists the calls.</exception>
    public async Task<DevEchoCalls> VerifyCalledAsync(string name, int? times = null, int? atLeast = null, int? atMost = null,
        string? value = null, TimeSpan? within = null, CancellationToken cancellationToken = default)
    {
        var wanted = new Wanted(times, atLeast, atMost);
        var limit = Within(within, TimeSpan.Zero);
        var calls = await PollAsync(limit, () => GetCallsAsync(name, value, cancellationToken), c => wanted.Settled(c.Count), cancellationToken).ConfigureAwait(false);
        if (wanted.Accepts(calls.Count))
        {
            return calls;
        }

        var subject = value is null ? $"\"{Clean(name)}\"" : $"\"{Clean(name)}\" with value \"{Clean(value)}\"";
        var message = $"Expected {subject} {wanted.ToBe("called")}, but it was called {Times(calls.Count)}{After(limit)}.";
        if (calls.Calls.Count > 0)
        {
            message += List(calls.Calls.Select(c => $"{c.At:HH:mm:ss.fff} {Clean(c.Method)} {Clean(c.Path + c.Query)}{(c.Value is null ? "" : $" (value \"{Clean(c.Value)}\")")}"), calls.Count);
        }
        else if (value is not null && await GetCallsAsync(name, null, cancellationToken).ConfigureAwait(false) is { Count: > 0 } others)
        {
            message += $" It was called {Times(others.Count)} with other values:"
                + List(others.Calls.Select(c => c.Value is null ? "(no value)" : $"\"{Clean(c.Value)}\"").Distinct(), null);
        }
        else
        {
            message += " Check that the branch that answers has an Expectations step with this name.";
        }

        throw new DevEchoVerificationException(message);
    }

    /// <summary>Checks that an Expectations step never ran.</summary>
    /// <param name="name">The step's "Record as" name.</param>
    /// <param name="value">Look only at calls whose "Also record" value is exactly this.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="DevEchoVerificationException">It was called.</exception>
    public Task VerifyNotCalledAsync(string name, string? value = null, CancellationToken cancellationToken = default) =>
        VerifyCalledAsync(name, times: 0, value: value, cancellationToken: cancellationToken);

    /// <summary>What an Expectations step recorded; a count of 0 when it never ran.</summary>
    /// <param name="name">The step's "Record as" name.</param>
    /// <param name="value">Only calls whose "Also record" value is exactly this.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    public Task<DevEchoCalls> GetCallsAsync(string name, string? value = null, CancellationToken cancellationToken = default) =>
        GetAsync<DevEchoCalls>($"api/expectations/{Segment(name, nameof(name))}{Query(("value", value))}", cancellationToken);

    /// <summary>Starts one name's count again from zero.</summary>
    /// <param name="name">The step's "Record as" name.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    public Task ResetCallsAsync(string name, CancellationToken cancellationToken = default) =>
        DeleteAsync($"api/expectations/{Segment(name, nameof(name))}", cancellationToken);

    /// <summary>
    /// Checks how many requests reached a path, from History. It needs no Expectations step, and sees requests no flow
    /// matched. With no number, at least once.
    /// </summary>
    /// <param name="method">The HTTP method.</param>
    /// <param name="path">The exact path that was called, without the query string, such as <c>/api/sms/send</c>. Write it as History shows it, with a space rather than %20. Letter case doesn't matter.</param>
    /// <param name="times">Exactly this many. Use it on its own, without <paramref name="atLeast"/> or <paramref name="atMost"/>.</param>
    /// <param name="atLeast">This many or more.</param>
    /// <param name="atMost">This many or fewer.</param>
    /// <param name="within">Keep checking for this long; 2 seconds when left out, because history is written just after DevEcho answers.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <returns>The matching requests, newest first.</returns>
    /// <remarks>For an exact count or "never", an Expectations step with <see cref="VerifyCalledAsync"/> is surer: it counts before the mock answers.</remarks>
    /// <exception cref="DevEchoVerificationException">The count was wrong. The message lists recent requests.</exception>
    public async Task<IReadOnlyList<DevEchoRequest>> VerifyRequestedAsync(HttpMethod method, string path, int? times = null, int? atLeast = null,
        int? atMost = null, TimeSpan? within = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(method);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (path.Contains('?'))
        {
            throw new ArgumentException("Leave the query string out, and check QueryString on the requests this returns.", nameof(path));
        }

        path = "/" + path.Trim().TrimStart('/');
        var wanted = new Wanted(times, atLeast, atMost);
        var limit = Within(within, HistoryLag);
        var found = await PollAsync(limit, Find, r => wanted.Settled(r.Count), cancellationToken).ConfigureAwait(false);
        if (wanted.HasUpperLimit && wanted.Accepts(found.Count))
        {
            // One too many may still be on its way to the database.
            await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken).ConfigureAwait(false);
            found = await Find().ConfigureAwait(false);
        }

        if (wanted.Accepts(found.Count))
        {
            return found;
        }

        var message = $"Expected {method} {Clean(path)} {wanted.ToBe("requested")}, but it was requested {Times(found.Count)}{After(limit)}.";
        var recent = await GetAsync<Page<DevEchoRequest>>($"api/history{Query(("take", CallsShown))}", cancellationToken).ConfigureAwait(false);
        message += recent.Items.Count == 0
            ? " History is empty: is your app pointing at this DevEcho?"
            : " The latest requests were:" + List(recent.Items.Select(r => $"{r.Timestamp:HH:mm:ss.fff} {Clean(r.Method)} {Clean(r.Path + r.QueryString)} -> {r.StatusCode}{(r.FlowName is null ? " (no flow matched)" : "")}"), null);
        throw new DevEchoVerificationException(message);

        async Task<IReadOnlyList<DevEchoRequest>> Find() =>
            (await GetRequestsAsync(path, cancellationToken).ConfigureAwait(false))
                .Where(r => r.Kind == "request"
                    && string.Equals(r.Method, method.Method, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(r.Path, path, StringComparison.OrdinalIgnoreCase))
                .ToList();
    }

    /// <summary>Requests in History, newest first.</summary>
    /// <param name="search">Part of a path, flow name or branch name. Left out, every request.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    public Task<IReadOnlyList<DevEchoRequest>> GetRequestsAsync(string? search = null, CancellationToken cancellationToken = default) =>
        GetPagesAsync<DevEchoRequest>("api/history", r => r.Id, cancellationToken, ("search", search));

    /// <summary>One request from History, with its headers and bodies.</summary>
    /// <param name="id">The request's id.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    public async Task<DevEchoRequestDetail> GetRequestAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var detail = await GetAsync<DevEchoRequestDetail>($"api/history/{id}", cancellationToken).ConfigureAwait(false);
        return detail with { RequestHeaders = AnyCase(detail.RequestHeaders), ResponseHeaders = AnyCase(detail.ResponseHeaders) };
    }

    private static Dictionary<string, string> AnyCase(IReadOnlyDictionary<string, string>? headers)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in headers ?? new Dictionary<string, string>())
        {
            result[name] = value;
        }

        return result;
    }

    /// <summary>Every page of a list that pages with beforeId, newest first.</summary>
    private async Task<IReadOnlyList<T>> GetPagesAsync<T>(string path, Func<T, Guid> id, CancellationToken cancellationToken, params (string Name, object? Value)[] filter)
    {
        var all = new List<T>();
        var seen = new HashSet<Guid>();
        Guid? before = null;
        do
        {
            var page = await GetAsync<Page<T>>(path + Query([.. filter, ("take", 500), ("beforeId", before)]), cancellationToken).ConfigureAwait(false);
            var added = page.Items.Where(item => seen.Add(id(item))).ToList();
            all.AddRange(added);
            before = added.Count == 0 ? null : page.NextBeforeId;
        }
        while (before is not null);
        return all;
    }

    private static string Times(long count) => count == 1 ? "once" : $"{count} times";

    private static string After(TimeSpan limit) => limit > TimeSpan.Zero ? $" within {Seconds(limit)}" : string.Empty;

    private static string List(IEnumerable<string> lines, long? total)
    {
        var shown = lines.Take(CallsShown).ToList();
        var text = string.Concat(shown.Select(line => $"{Environment.NewLine}  {line}"));
        return total > shown.Count ? $"{text}{Environment.NewLine}  and {total - shown.Count} more" : text;
    }

    private sealed record Page<T>(IReadOnlyList<T> Items, Guid? NextBeforeId)
    {
        public IReadOnlyList<T> Items { get; } = Items ?? throw new JsonException("items is null.");
    }

    /// <summary>How many calls a check wants.</summary>
    private readonly struct Wanted
    {
        private readonly int _least;
        private readonly int? _most;

        public Wanted(int? times, int? atLeast, int? atMost)
        {
            if (times is not null && (atLeast is not null || atMost is not null))
            {
                throw new ArgumentException("Use times on its own, or atLeast and atMost.", nameof(times));
            }

            foreach (var (number, name) in new[] { (times, nameof(times)), (atLeast, nameof(atLeast)), (atMost, nameof(atMost)) })
            {
                if (number < 0)
                {
                    throw new ArgumentOutOfRangeException(name, "Use zero or more.");
                }
            }

            if (atLeast > atMost)
            {
                throw new ArgumentException("atLeast is more than atMost.", nameof(atLeast));
            }

            _least = times ?? atLeast ?? (atMost is null ? 1 : 0);
            _most = times ?? atMost;
        }

        public bool HasUpperLimit => _most is not null;

        public bool Accepts(long count) => count >= _least && (_most is null || count <= _most);

        /// <summary>No point asking again: it's right, or already too many (counts only go up).</summary>
        public bool Settled(long count) => count >= _least;

        /// <summary>Such as "to be called exactly 2 times" or "never to be called".</summary>
        public string ToBe(string done) =>
            _most == 0 ? $"never to be {done}"
            : _most is null ? $"to be {done} at least {Times(_least)}"
            : _most == _least ? $"to be {done} exactly {Times(_least)}"
            : _least == 0 ? $"to be {done} at most {Times(_most.Value)}"
            : $"to be {done} between {_least} and {_most} times";
    }
}
