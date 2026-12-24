using System.Net;
using System.Text;

namespace DevEcho.Testing.Tests;

public sealed class ConnectionTests
{
    private static CancellationToken Token => Server.Token;

    [Theory]
    [InlineData("localhost:5080")]
    [InlineData("ftp://localhost")]
    [InlineData("/admin")]
    [InlineData("not a url")]
    public void Base_URLs_must_be_http(string url) => Assert.Throws<ArgumentException>(() => new DevEchoClient(url));

    [Fact]
    public void Credentials_in_the_URL_are_refused_without_repeating_them()
    {
        var ex = Assert.Throws<ArgumentException>(() => new DevEchoClient("http://user:hunter2@localhost:5080"));
        Assert.DoesNotContain("hunter2", ex.Message);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/admin/../other")]
    [InlineData("/admin?x")]
    [InlineData("//evil.example/x//y")]
    public void Admin_paths_must_be_plain(string path) => Assert.Throws<ArgumentException>(() => new DevEchoClient("http://localhost:5080", path));

    [Fact]
    public void An_HttpClient_needs_a_base_address()
    {
        using var http = new HttpClient();
        Assert.Throws<ArgumentException>(() => new DevEchoClient(http));
    }

    [Fact]
    public async Task Another_admin_path_works_and_the_wrong_one_is_explained()
    {
        using var server = new Server("/manage/devecho");
        await server.Client.WaitUntilReadyAsync(cancellationToken: Token);
        await server.Client.ResetAsync(cancellationToken: Token);

        using var wrong = new DevEchoClient(server.Http);
        var ex = await Assert.ThrowsAsync<DevEchoException>(() => wrong.GetFlowsAsync(Token));
        Assert.Equal(HttpStatusCode.NotFound, ex.StatusCode);
        Assert.Contains("http://localhost/admin/", ex.Message);
    }

    [Fact]
    public async Task Disposing_leaves_your_HttpClient_open()
    {
        using var server = new Server();
        server.Client.Dispose();
        Assert.True((await server.Http.GetAsync("/admin/health/ready", Token)).IsSuccessStatusCode);
    }

    [Fact]
    public async Task Nothing_running_is_explained()
    {
        using var client = new DevEchoClient("http://127.0.0.1:1");
        var ex = await Assert.ThrowsAsync<DevEchoException>(() => client.WaitUntilReadyAsync(TimeSpan.FromMilliseconds(200), Token));
        Assert.Contains("wasn't ready within 0.2 s", ex.Message);
        Assert.Contains("http://127.0.0.1:1/admin/", ex.Message);
    }

    [Fact]
    public async Task Redirects_are_not_followed()
    {
        using var listener = new HttpListener();
        var port = Random.Shared.Next(20000, 60000);
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        var paths = new List<string>();
        var serve = Task.Run(async () =>
        {
            var context = await listener.GetContextAsync();
            paths.Add(context.Request.Url!.AbsolutePath);
            context.Response.StatusCode = 307;
            context.Response.RedirectLocation = $"http://127.0.0.1:{port}/elsewhere";
            context.Response.Close();
        }, Token);

        using var client = new DevEchoClient($"http://127.0.0.1:{port}");
        var ex = await Assert.ThrowsAsync<DevEchoException>(() => client.ClearEmailsAsync(Token));
        await serve;

        Assert.Equal(HttpStatusCode.TemporaryRedirect, ex.StatusCode);
        Assert.Equal(["/admin/api/mail"], paths);
    }

    [Fact]
    public async Task An_older_server_without_step_reset_is_explained()
    {
        using var http = Answering(HttpStatusCode.NotFound, "{}");
        using var client = new DevEchoClient(http);
        var ex = await Assert.ThrowsAsync<DevEchoException>(() => client.ResetAsync(DevEchoReset.Steps, Token));
        Assert.Contains("0.3 or later", ex.Message);
    }

    [Theory]
    [InlineData("<html>hello</html>", "text/html")]
    [InlineData("null", "application/json")]
    [InlineData("{ \"items\": null }", "application/json")]
    [InlineData("[]", "application/json")]
    [InlineData("{ \"hello\": 1 }", "application/json")]
    public async Task A_server_that_is_not_DevEcho_is_explained(string body, string type)
    {
        using var http = Answering(HttpStatusCode.OK, body, type);
        using var client = new DevEchoClient(http);
        var ex = await Assert.ThrowsAsync<DevEchoException>(() => client.VerifyNotCalledAsync("send-sms", cancellationToken: Token));
        Assert.Contains("isn't what DevEcho's admin API sends", ex.Message);
        ex = await Assert.ThrowsAsync<DevEchoException>(() => client.VerifyNoEmailAsync(cancellationToken: Token));
        Assert.Contains("isn't what DevEcho's admin API sends", ex.Message);
    }

    [Fact]
    public async Task Cancelling_stops_a_wait()
    {
        using var server = new Server();
        using var cancel = new CancellationTokenSource(200);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => server.Client.WaitForEmailAsync("nobody@example.com", cancellationToken: cancel.Token));
    }

    private static HttpClient Answering(HttpStatusCode status, string body, string type = "application/json") =>
        new(new Stub(() => new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, type) })) { BaseAddress = new Uri("http://localhost") };

    private sealed class Stub(Func<HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(answer());
    }
}
