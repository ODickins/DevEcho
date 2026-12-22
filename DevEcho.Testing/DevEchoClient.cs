using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DevEcho.Testing;

/// <summary>
/// Talks to a running DevEcho from an automated test: check which calls were made, wait for the emails and messages your
/// app sent, read stores and history, load flows, and reset everything between tests.
/// </summary>
/// <remarks>
/// Methods that start with Verify or Wait throw <see cref="DevEchoVerificationException"/> when the check fails. Problems
/// reaching DevEcho throw <see cref="DevEchoException"/>. One client can be shared by many tests at once.
/// </remarks>
public sealed partial class DevEchoClient : IDisposable
{
    /// <summary>For the caller's own types.</summary>
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// For DevEcho's answers. A missing property is an error, not a zero: otherwise "never called" would pass against
    /// any server that answers with JSON.
    /// </summary>
    private static readonly JsonSerializerOptions Answers = new(JsonSerializerDefaults.Web) { RespectRequiredConstructorParameters = true };

    private static readonly TimeSpan FirstPause = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan LongestPause = TimeSpan.FromMilliseconds(500);

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly Uri _admin;

    /// <summary>Connects to DevEcho at a URL.</summary>
    /// <param name="baseUrl">Where DevEcho answers, such as <c>http://localhost:5080</c>.</param>
    /// <param name="adminPath">The admin path, when it isn't <c>/admin</c> (DevEcho__AdminPath).</param>
    public DevEchoClient(string baseUrl, string adminPath = "/admin")
        : this(ParseBaseUrl(baseUrl), adminPath)
    {
    }

    /// <summary>Connects to DevEcho at a URL.</summary>
    /// <param name="baseUrl">Where DevEcho answers, such as <c>http://localhost:5080</c>.</param>
    /// <param name="adminPath">The admin path, when it isn't <c>/admin</c> (DevEcho__AdminPath).</param>
    public DevEchoClient(Uri baseUrl, string adminPath = "/admin")
    {
        _admin = AdminUri(baseUrl, adminPath);

        // The admin API never redirects, so a redirect means the URL is wrong. Following one could send a delete elsewhere.
        _http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(30) };
        _ownsHttp = true;
    }

    /// <summary>
    /// Uses an <see cref="HttpClient"/> you already have, such as Aspire's <c>app.CreateHttpClient("devecho")</c>. Its
    /// <see cref="HttpClient.BaseAddress"/> must point at DevEcho. You stay responsible for disposing it.
    /// </summary>
    /// <remarks>Its handlers apply to our calls too: turn off redirects if the URL could lead somewhere other than DevEcho.</remarks>
    /// <param name="httpClient">A client whose base address is DevEcho's URL.</param>
    /// <param name="adminPath">The admin path, when it isn't <c>/admin</c> (DevEcho__AdminPath).</param>
    public DevEchoClient(HttpClient httpClient, string adminPath = "/admin")
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        _admin = AdminUri(httpClient.BaseAddress ?? throw new ArgumentException("Set the client's BaseAddress to DevEcho's URL first.", nameof(httpClient)), adminPath);
        _http = httpClient;
    }

    /// <summary>Waits until DevEcho is up and ready to answer. Call it once, before the first test.</summary>
    /// <param name="within">How long to wait; 30 seconds when left out.</param>
    /// <param name="cancellationToken">Stops waiting.</param>
    public async Task WaitUntilReadyAsync(TimeSpan? within = null, CancellationToken cancellationToken = default)
    {
        var limit = Within(within, TimeSpan.FromSeconds(30));
        DevEchoException? last = null;
        var ready = await PollAsync(limit, async () =>
        {
            try
            {
                using var response = await SendAsync(HttpMethod.Get, "health/ready", null, cancellationToken).ConfigureAwait(false);
                return true;
            }
            catch (DevEchoException ex)
            {
                last = ex;
                return false;
            }
        }, done => done, cancellationToken).ConfigureAwait(false);
        if (!ready)
        {
            throw new DevEchoException($"DevEcho wasn't ready within {Seconds(limit)}. {last?.Message}", last?.StatusCode, last);
        }
    }

    /// <summary>
    /// Puts DevEcho back to a clean slate between tests. By default that is everything except flows and identity
    /// providers: call counts, step memory, stores, emails, messages, uploads and history.
    /// </summary>
    /// <remarks>
    /// This deletes data for everyone using the same DevEcho, so give tests their own, or pass only the parts you need.
    /// Tests that run in parallel shouldn't reset: tell their calls apart with an Expectations value instead.
    /// </remarks>
    /// <param name="what">What to clear.</param>
    /// <param name="cancellationToken">Cancels the reset.</param>
    public async Task ResetAsync(DevEchoReset what = DevEchoReset.Everything, CancellationToken cancellationToken = default)
    {
        if ((what & ~DevEchoReset.Everything) != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(what));
        }

        if (what.HasFlag(DevEchoReset.Calls))
        {
            await DeleteAsync("api/expectations", cancellationToken).ConfigureAwait(false);
        }

        if (what.HasFlag(DevEchoReset.Steps))
        {
            try
            {
                using var response = await SendAsync(HttpMethod.Post, "api/steps/reset", null, cancellationToken).ConfigureAwait(false);
            }
            catch (DevEchoException ex) when (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
            {
                throw new DevEchoException(
                    "This DevEcho can't reset step memory: that needs version 0.3 or later. Update it, or leave out DevEchoReset.Steps.", ex.StatusCode, ex);
            }
        }

        if (what.HasFlag(DevEchoReset.Stores))
        {
            await DeleteAsync("api/stores", cancellationToken).ConfigureAwait(false);
        }

        if (what.HasFlag(DevEchoReset.Emails))
        {
            await ClearEmailsAsync(cancellationToken).ConfigureAwait(false);
        }

        if (what.HasFlag(DevEchoReset.Messages))
        {
            await ClearMessagesAsync(cancellationToken).ConfigureAwait(false);
        }

        if (what.HasFlag(DevEchoReset.Uploads))
        {
            await DeleteAsync("api/uploads", cancellationToken).ConfigureAwait(false);
        }

        if (what.HasFlag(DevEchoReset.History))
        {
            await DeleteAsync("api/history", cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Closes the connection. An <see cref="HttpClient"/> you passed in stays open.</summary>
    public void Dispose()
    {
        if (_ownsHttp)
        {
            _http.Dispose();
        }
    }

    private static Uri ParseBaseUrl(string baseUrl)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseUrl);

        // The value isn't repeated in the message: it could hold a password.
        return Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri)
            ? uri
            : throw new ArgumentException("Use a full URL, such as http://localhost:5080.", nameof(baseUrl));
    }

    private static Uri AdminUri(Uri baseUrl, string adminPath)
    {
        ArgumentNullException.ThrowIfNull(baseUrl);
        ArgumentException.ThrowIfNullOrWhiteSpace(adminPath);
        if (!baseUrl.IsAbsoluteUri || (baseUrl.Scheme != Uri.UriSchemeHttp && baseUrl.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException("Use an http or https URL, such as http://localhost:5080.", nameof(baseUrl));
        }

        if (baseUrl.UserInfo.Length > 0)
        {
            throw new ArgumentException("Leave the user name and password out of the URL. DevEcho's admin API has no sign-in.", nameof(baseUrl));
        }

        var path = adminPath.Trim().Trim('/');
        if (path.Length == 0 || path.IndexOfAny(['?', '#', '\\', '%']) >= 0 || path.Split('/').Any(part => part is "" or "." or ".."))
        {
            throw new ArgumentException("Use the admin path DevEcho was started with, such as /admin.", nameof(adminPath));
        }

        return new Uri(new Uri(baseUrl.GetLeftPart(UriPartial.Path).TrimEnd('/') + "/"), path + "/");
    }

    /// <summary>
    /// A name as one path segment. "." and ".." would be folded away (turning "delete this one" into "delete them all"),
    /// and DevEcho doesn't allow the others in a name.
    /// </summary>
    private static string Segment(string name, string parameter)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name, parameter);
        var trimmed = name.Trim();
        return trimmed is "." or ".." || trimmed.IndexOfAny(['/', '?', '#']) >= 0
            ? throw new ArgumentException("DevEcho doesn't allow this name: leave out / ? and #.", parameter)
            : Uri.EscapeDataString(trimmed);
    }

    private static string Query(params (string Name, object? Value)[] values)
    {
        var parts = values
            .Where(v => v.Value is not null)
            .Select(v => $"{v.Name}={Uri.EscapeDataString(Convert.ToString(v.Value, System.Globalization.CultureInfo.InvariantCulture)!)}")
            .ToList();
        return parts.Count == 0 ? string.Empty : "?" + string.Join("&", parts);
    }

    private async Task<T> GetAsync<T>(string path, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Get, path, null, cancellationToken).ConfigureAwait(false);
        return await ReadAsync<T>(response, cancellationToken).ConfigureAwait(false);
    }

    private async Task DeleteAsync(string path, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Delete, path, null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Sends a request under the admin path. Throws when the answer isn't a success.</summary>
    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, HttpContent? content, CancellationToken cancellationToken)
    {
        var uri = new Uri(_admin, path);
        using var request = new HttpRequestMessage(method, uri) { Content = content };
        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new DevEchoException($"We couldn't reach DevEcho at {_admin}. Is it running? {ex.Message}", ex.StatusCode, ex);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new DevEchoException($"DevEcho at {_admin} didn't answer in time.", null, ex);
        }

        if (response.IsSuccessStatusCode)
        {
            return response;
        }

        using (response)
        {
            var message = await ErrorMessageAsync(response, cancellationToken).ConfigureAwait(false);
            throw new DevEchoException(
                $"{method} {uri.AbsolutePath} answered {(int)response.StatusCode}. {message ?? $"Check that DevEcho runs at {_admin} and that this is its admin path."}",
                response.StatusCode);
        }
    }

    private async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            if (await response.Content.ReadFromJsonAsync<T>(Answers, cancellationToken).ConfigureAwait(false) is { } value)
            {
                return value;
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            throw NotDevEcho(ex);
        }

        throw NotDevEcho(null);

        DevEchoException NotDevEcho(Exception? inner) => new(
            $"The answer from {_admin} isn't what DevEcho's admin API sends. Check the URL and the admin path.", response.StatusCode, inner);
    }

    private static async Task<string?> ErrorMessageAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            var body = await response.Content.ReadFromJsonAsync<JsonObject>(Json, cancellationToken).ConfigureAwait(false);
            return body?["errorMessage"] is JsonValue value && value.TryGetValue<string>(out var message) ? Clean(message, 1000) : null;
        }
        catch (Exception ex) when (ex is JsonException or HttpRequestException or InvalidOperationException)
        {
            return null; // Not JSON: a proxy's error page, say.
        }
    }

    /// <summary>Asks again, with growing pauses, until the answer will do or the time is up. Returns the last answer.</summary>
    private static async Task<T> PollAsync<T>(TimeSpan within, Func<Task<T>> ask, Func<T, bool> done, CancellationToken cancellationToken)
    {
        var clock = Stopwatch.StartNew();
        var pause = FirstPause;
        while (true)
        {
            var answer = await ask().ConfigureAwait(false);
            var left = within - clock.Elapsed;
            if (done(answer) || left <= TimeSpan.Zero)
            {
                return answer;
            }

            await Task.Delay(pause < left ? pause : left, cancellationToken).ConfigureAwait(false);
            pause = pause * 2 < LongestPause ? pause * 2 : LongestPause;
        }
    }

    private static TimeSpan Within(TimeSpan? within, TimeSpan fallback)
    {
        var value = within ?? fallback;
        return value >= TimeSpan.Zero && value <= TimeSpan.FromHours(1)
            ? value
            : throw new ArgumentOutOfRangeException(nameof(within), "Use a time between zero and an hour.");
    }

    private static string Seconds(TimeSpan time) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{time.TotalSeconds:0.##} s");

    /// <summary>
    /// Recorded text for an exception message: one line and not too long. Whoever called the mock chose it, and test
    /// output often ends up in a terminal or a CI log, where line breaks and control characters can do more than print.
    /// </summary>
    private static string Clean(string? text, int max = 200)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var cut = text.Length > max ? text[..max] + "..." : text;
        return new string(cut.Select(c => char.IsControl(c) || char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.Format
            or System.Globalization.UnicodeCategory.LineSeparator or System.Globalization.UnicodeCategory.ParagraphSeparator ? ' ' : c).ToArray());
    }
}
