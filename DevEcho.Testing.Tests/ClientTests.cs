using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DevEcho.Testing.Tests;

public sealed class ClientTests : IDisposable
{
    private readonly Server _server = new();

    private DevEchoClient Client => _server.Client;

    private static CancellationToken Token => Server.Token;

    public void Dispose() => _server.Dispose();

    private Task AddSmsAsync() => _server.AddAsync(Server.Flow("POST", "/sms",
        ("expectations", new { name = "send-sms", value = "{{ request.json.to }}" }),
        ("post-to-inbox", new { channel = "SMS", to = "{{ request.json.to }}", body = "{{ request.json.text }}" }),
        ("store", new { storeName = "sms", key = "{{ request.json.to }}", actions = new[] { new { action = "increment", field = "count", value = "1" } } })));

    [Fact]
    public async Task Verify_passes_on_the_right_count_and_returns_the_calls()
    {
        await AddSmsAsync();
        await Client.VerifyNotCalledAsync("send-sms", cancellationToken: Token);
        await _server.PostAsync("/sms?x=1", new { to = "42", text = "hi" });
        await _server.PostAsync("/sms", new { to = "43", text = "hi" });

        await Client.VerifyCalledAsync("send-sms", cancellationToken: Token);
        await Client.VerifyCalledAsync("SEND-SMS", times: 2, cancellationToken: Token);
        await Client.VerifyCalledAsync("send-sms", atLeast: 1, atMost: 2, cancellationToken: Token);
        var calls = await Client.VerifyCalledAsync("send-sms", times: 1, value: "42", cancellationToken: Token);

        var call = Assert.Single(calls.Calls);
        Assert.Equal(("POST", "/sms", "?x=1", "42"), (call.Method, call.Path, call.Query, call.Value));
    }

    [Fact]
    public async Task Verify_says_what_was_expected_and_what_was_seen()
    {
        await AddSmsAsync();
        await _server.PostAsync("/sms", new { to = "42", text = "hi" });

        var count = await Assert.ThrowsAsync<DevEchoVerificationException>(() => Client.VerifyCalledAsync("send-sms", times: 2, cancellationToken: Token));
        Assert.StartsWith("Expected \"send-sms\" to be called exactly 2 times, but it was called once.", count.Message);
        Assert.Contains("POST /sms (value \"42\")", count.Message);

        var value = await Assert.ThrowsAsync<DevEchoVerificationException>(() => Client.VerifyCalledAsync("send-sms", value: "99", cancellationToken: Token));
        Assert.Contains("with value \"99\"", value.Message);
        Assert.Contains("called once with other values:", value.Message);
        Assert.Contains("\"42\"", value.Message);

        var never = await Assert.ThrowsAsync<DevEchoVerificationException>(() => Client.VerifyNotCalledAsync("send-sms", cancellationToken: Token));
        Assert.StartsWith("Expected \"send-sms\" never to be called, but it was called once.", never.Message);

        var missing = await Assert.ThrowsAsync<DevEchoVerificationException>(() => Client.VerifyCalledAsync("typo", cancellationToken: Token));
        Assert.Contains("Expectations step with this name", missing.Message);
    }

    [Fact]
    public async Task Verify_waits_for_background_work()
    {
        await AddSmsAsync();
        var check = Client.VerifyCalledAsync("send-sms", times: 1, within: TimeSpan.FromSeconds(10), cancellationToken: Token);
        await Task.Delay(200, Token);
        Assert.False(check.IsCompleted);
        await _server.PostAsync("/sms", new { to = "42", text = "hi" });
        await check;
    }

    [Fact]
    public async Task Recorded_text_cannot_break_out_of_the_message()
    {
        await AddSmsAsync();
        await _server.PostAsync("/sms", new { to = "a\n::error::\u001b[31mfake\u202e", text = "hi" });

        var ex = await Assert.ThrowsAsync<DevEchoVerificationException>(() => Client.VerifyCalledAsync("send-sms", times: 5, cancellationToken: Token));

        Assert.DoesNotContain("\n::error", ex.Message);
        Assert.DoesNotContain('\u001b', ex.Message);
        Assert.DoesNotContain('\u202e', ex.Message);
    }

    [Theory]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("a/b")]
    [InlineData("a?b")]
    [InlineData(" ")]
    public async Task Names_that_would_change_the_URL_are_refused(string name)
    {
        await AddSmsAsync();
        await _server.PostAsync("/sms", new { to = "42", text = "hi" });

        await Assert.ThrowsAnyAsync<ArgumentException>(() => Client.ResetCallsAsync(name, Token));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => Client.VerifyCalledAsync(name, cancellationToken: Token));

        await Client.VerifyCalledAsync("send-sms", times: 1, cancellationToken: Token);
    }

    [Fact]
    public async Task Names_and_values_are_escaped()
    {
        await _server.AddAsync(Server.Flow("POST", "/odd", ("expectations", new { name = "50% off & more+", value = "{{ request.json.v }}" })));
        await _server.PostAsync("/odd", new { v = "a&b=c #1+é" });

        await Client.VerifyCalledAsync("50% off & more+", times: 1, value: "a&b=c #1+é", cancellationToken: Token);
        await Client.ResetCallsAsync("50% off & more+", Token);
        await Client.VerifyNotCalledAsync("50% off & more+", cancellationToken: Token);
    }

    [Fact]
    public async Task Impossible_counts_are_refused()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => Client.VerifyCalledAsync("a", times: 1, atLeast: 1, cancellationToken: Token));
        await Assert.ThrowsAsync<ArgumentException>(() => Client.VerifyCalledAsync("a", atLeast: 3, atMost: 1, cancellationToken: Token));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Client.VerifyCalledAsync("a", times: -1, cancellationToken: Token));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Client.VerifyCalledAsync("a", within: TimeSpan.FromSeconds(-1), cancellationToken: Token));
    }

    [Fact]
    public async Task Requests_are_checked_from_history()
    {
        await AddSmsAsync();
        await _server.PostAsync("/sms?x=1", new { to = "42", text = "hi" });
        await _server.PostAsync("/sms/other", new { });
        await _server.Http.GetAsync("/sms", Token);

        var request = Assert.Single(await Client.VerifyRequestedAsync(HttpMethod.Post, "/SMS", times: 1, cancellationToken: Token));
        var detail = await Client.GetRequestAsync(request.Id, Token);

        Assert.Equal("?x=1", request.QueryString);
        Assert.Equal(DateTimeKind.Utc, request.Timestamp.Kind);
        Assert.InRange(request.Timestamp, DateTime.UtcNow.AddMinutes(-5), DateTime.UtcNow.AddMinutes(1));
        Assert.Equal("42", detail.RequestBody.Json<JsonElement>().GetProperty("to").GetString());
        Assert.StartsWith("application/json", detail.RequestHeaders["Content-Type"]);

        var unmatched = Assert.Single(await Client.VerifyRequestedAsync(HttpMethod.Post, "sms/other", cancellationToken: Token));
        Assert.Null(unmatched.FlowName);

        var ex = await Assert.ThrowsAsync<DevEchoVerificationException>(() =>
            Client.VerifyRequestedAsync(HttpMethod.Put, "/sms", within: TimeSpan.Zero, cancellationToken: Token));
        Assert.Contains("PUT /sms", ex.Message);
        Assert.Contains("/sms/other -> 404 (no flow matched)", ex.Message);
    }

    [Fact]
    public async Task Emails_match_every_filter_and_come_with_their_bodies()
    {
        await _server.MailAsync("sam@example.com", "Receipt 1", "Total: 10", "<p>Total: <b>10</b></p>", [1, 2, 3]);
        await _server.MailAsync("alex@example.com", "Receipt 2", "Total: 20");
        await _server.MailAsync("sam@example.com", "Welcome", "Hello");

        var email = await Client.WaitForEmailAsync(recipient: "SAM@example.com", subject: "receipt", body: "10", sender: "shop@", cancellationToken: Token);

        Assert.Equal("Receipt 1", email.Subject);
        Assert.Contains("Total: 10", email.Text);
        Assert.Contains("<b>10</b>", email.Html);
        var attachment = Assert.Single(email.Attachments);
        Assert.Equal([1, 2, 3], await Client.GetEmailAttachmentAsync(email.Id, attachment.Index, Token));

        Assert.Equal(3, (await Client.GetEmailsAsync(cancellationToken: Token)).Count);
        Assert.Equal("Welcome", (await Client.WaitForEmailAsync("sam@example.com", cancellationToken: Token)).Subject);
        await Client.VerifyNoEmailAsync("alex@example.com", subject: "Welcome", cancellationToken: Token);
        await Assert.ThrowsAsync<DevEchoVerificationException>(() => Client.VerifyNoEmailAsync("alex@example.com", cancellationToken: Token));
    }

    [Fact]
    public async Task A_missing_email_lists_what_did_arrive()
    {
        await _server.MailAsync("sam@example.com", "Welcome", "Hello");

        var ex = await Assert.ThrowsAsync<DevEchoVerificationException>(() =>
            Client.WaitForEmailAsync("nobody@example.com", within: TimeSpan.FromMilliseconds(100), cancellationToken: Token));

        Assert.Contains("No email to \"nobody@example.com\" arrived within 0.1 s.", ex.Message);
        Assert.Contains("\"Welcome\"", ex.Message);
        await Assert.ThrowsAsync<ArgumentException>(() => Client.WaitForEmailAsync(recipient: "", cancellationToken: Token));
    }

    [Fact]
    public async Task Messages_and_stores_can_be_read()
    {
        await AddSmsAsync();
        await _server.PostAsync("/sms", new { to = "42", text = "Your code is 123" });

        var message = await Client.WaitForMessageAsync("SMS", "code", cancellationToken: Token);
        Assert.Equal(("42", "Your code is 123"), (message.To, message.Body));
        await Assert.ThrowsAsync<DevEchoVerificationException>(() => Client.WaitForMessageAsync("Push", within: TimeSpan.Zero, cancellationToken: Token));

        Assert.Equal(1, (await Client.GetStoredAsync<Counter>("sms", "42", Token))!.Count);
        Assert.Null(await Client.GetStoredAsync<Counter>("sms", "43", Token));
        await Assert.ThrowsAsync<ArgumentException>(() => Client.ClearStoreAsync(" ", Token));
        Assert.Single(await Client.GetStoreAsync("sms", Token));
        await Client.ClearStoreAsync("sms", Token);
        Assert.Empty(await Client.GetStoreAsync("sms", Token));
    }

    [Fact]
    public async Task Reset_clears_everything_but_the_flows()
    {
        await AddSmsAsync();
        await _server.AddAsync(
            Server.Flow("GET", "/job", ("sequence", new { mode = "stopAtLast", responses = new[] { new { status = "200", body = "pending" }, new { status = "200", body = "done" } } })),
            Server.Flow("GET", "/limited", ("rate-limit", new { key = "all", limit = 1, windowSeconds = 600 })));
        await _server.PostAsync("/sms", new { to = "42", text = "hi" });
        await _server.MailAsync("sam@example.com", "Welcome", "Hello");
        Assert.Equal("pending", await _server.Http.GetStringAsync("/job", Token));
        Assert.Equal("done", await _server.Http.GetStringAsync("/job", Token));
        await _server.Http.GetAsync("/limited", Token);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await _server.Http.GetAsync("/limited", Token)).StatusCode);
        await Client.VerifyRequestedAsync(HttpMethod.Get, "/limited", atLeast: 2, cancellationToken: Token);

        await Client.ResetAsync(cancellationToken: Token);

        await Client.VerifyNotCalledAsync("send-sms", cancellationToken: Token);
        Assert.Empty(await Client.GetEmailsAsync(cancellationToken: Token));
        Assert.Empty(await Client.GetMessagesAsync(cancellationToken: Token));
        Assert.Empty(await Client.GetStoreAsync("sms", Token));
        Assert.Empty(await Client.GetRequestsAsync(cancellationToken: Token));
        Assert.Equal(3, (await Client.GetFlowsAsync(Token)).Count);
        Assert.Equal("pending", await _server.Http.GetStringAsync("/job", Token));
        Assert.Equal(HttpStatusCode.OK, (await _server.Http.GetAsync("/limited", Token)).StatusCode);
    }

    [Fact]
    public async Task Reset_can_clear_one_part()
    {
        await AddSmsAsync();
        await _server.PostAsync("/sms", new { to = "42", text = "hi" });

        await Client.ResetAsync(DevEchoReset.Messages, Token);

        Assert.Empty(await Client.GetMessagesAsync(cancellationToken: Token));
        await Client.VerifyCalledAsync("send-sms", times: 1, cancellationToken: Token);
    }

    [Fact]
    public async Task Flows_import_replace_and_delete()
    {
        var flow = Server.Flow("GET", "/one");
        Assert.Single((await _server.AddAsync(flow)).Created);
        Assert.Single((await _server.AddAsync((JsonObject)flow.DeepClone())).Replaced);
        Assert.Single((await Client.ImportFlowsAsync(new JsonArray(flow.DeepClone()).ToJsonString(), DevEchoImportConflict.Skip, Token)).Skipped);

        var ex = await Assert.ThrowsAsync<DevEchoException>(() => _server.AddAsync(Server.Flow("GET", "/admin/nope")));
        Assert.Contains("GET /admin/nope", ex.Message);

        var one = Assert.Single(await Client.GetFlowsAsync(Token));
        await Client.DeleteFlowAsync(one.Id, Token);
        Assert.Empty(await Client.GetFlowsAsync(Token));
        await Assert.ThrowsAsync<DevEchoException>(() => Client.ImportFlowsAsync("not json", cancellationToken: Token));
    }

    [Fact]
    public async Task Lists_longer_than_a_page_come_back_whole()
    {
        await AddSmsAsync();
        for (var i = 0; i < 510; i++)
        {
            await _server.PostAsync("/sms", new { to = "42", text = $"message {i}" });
        }

        var messages = await Client.GetMessagesAsync("SMS", cancellationToken: Token);
        Assert.Equal(510, messages.Count);
        Assert.Equal(510, messages.DistinctBy(m => m.Id).Count());
        await Client.VerifyRequestedAsync(HttpMethod.Post, "/sms", times: 510, within: TimeSpan.FromSeconds(10), cancellationToken: Token);
    }

    private sealed record Counter(int Count);
}
