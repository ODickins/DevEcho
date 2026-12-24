using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DevEcho.Server.Mail;
using DevEcho.Server.Messages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static DevEcho.Tests.TestHelpers;

namespace DevEcho.Tests;

/// <summary>Save-time rules for Post to inbox.</summary>
[Collection(ValidationCollection.Name)]
public sealed class PostToInboxValidationTests(ValidationFixture fixture)
{
    [Theory]
    [InlineData("""{ "channel": "SMS", "body": "x", "details": [{ "name": "", "value": "" }, { "name": "Credits used", "value": "1" }] }""", null)]
    [InlineData("""{ "body": "x" }""", "channel")]
    [InlineData("""{ "channel": "SMS", "body": "" }""", "body")]
    [InlineData("""{ "channel": "SMS", "body": "{{ if }" }""", "body")]
    [InlineData("""{ "channel": "SMS", "body": "x", "details": [{ "name": "", "value": "1" }] }""", "details[0].name")]
    [InlineData("""{ "channel": "SMS", "body": "x", "details": [{ "name": "a", "value": "{{ if }" }] }""", "details[0].value")]
    public void Settings_are_checked(string settings, string? field) =>
        Assert.Equal(field is null ? [] : [$"branches[0].processors[1].{field}"], fixture.CheckOne("post-to-inbox", settings).Keys);
}

/// <summary>Messages flows post to the Inbox: the Post to inbox step, Publish message to our Inbox, and /admin/api/messages.</summary>
public sealed class MessagesTests : IDisposable
{
    private readonly DevEchoFactory _factory = new();
    private readonly HttpClient _client;

    public MessagesTests() => _client = _factory.CreateClient();

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private async Task<PostedMessagePageDto> ListAsync(string query = "") =>
        (await _client.GetFromJsonAsync<PostedMessagePageDto>($"/admin/api/messages/{query}", Token))!;

    private async Task<PostedMessageDetailDto> OpenAsync(Guid id, string query = "") =>
        (await _client.GetFromJsonAsync<PostedMessageDetailDto>($"/admin/api/messages/{id}{query}", Token))!;

    private async Task<int> UnreadAsync() =>
        (await _client.GetFromJsonAsync<MessagesUnreadDto>("/admin/api/messages/unread", Token))!.Unread;

    private Task<Guid> PostAsync(string channel, string body, string? to = null) =>
        _factory.Services.GetRequiredService<MessageInbox>().PostAsync(new NewMessage(channel, body, "sample") { To = to }, null, Token);

    private static object SmsStep() => Step("post-to-inbox", new
    {
        channel = "SMS",
        from = "{{ request.json.from }}",
        to = "{{ request.json.to }}",
        body = "{{ request.json.text }}",
        details = new[] { new { name = "Credits used", value = "{{ 1 + 1 }}" }, new { name = "Media", value = "{{ request.json.media }}" } },
    });

    [Fact]
    public async Task A_flow_posts_a_message_that_links_to_its_request_and_flow()
    {
        var flow = await _client.CreateFlowAsync(Flow("Send SMS", "POST", "/sms", CatchAll(Status("202"), SmsStep(), Body("{{ vars.posted.id }}|{{ vars.posted.faked }}"))));
        var response = await _client.PostAsJsonAsync("/sms", new { from = "Garage", to = "07700 900123", text = "Your car\nis ready" }, Token);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var answer = (await response.Content.ReadAsStringAsync(Token)).Split('|');

        var item = Assert.Single((await ListAsync()).Items);
        Assert.Equal(answer[0], item.Id.ToString());
        Assert.Equal("false", answer[1]);
        Assert.False(item.IsRead);
        Assert.Equal(("SMS", "Garage", "07700 900123", "Your car is ready"), (item.Channel, item.From, item.To, item.Preview));

        var history = Assert.Single((await _client.WaitForHistoryAsync(1)).Items);
        var message = await OpenAsync(item.Id);
        Assert.Equal("Your car\nis ready", message.Body);
        Assert.Equal([new MessageDetail("Credits used", "2")], message.Details);
        Assert.Equal("post-to-inbox", message.Source);
        Assert.Equal(history.Id, message.HistoryId);
        Assert.Equal((flow.Id, "Send SMS"), (message.FlowId!.Value, message.FlowName));

        // The flow's name stays on the message after the flow is gone; the link doesn't.
        await _client.DeleteAsync($"/admin/api/flows/{flow.Id}", Token);
        message = await OpenAsync(item.Id);
        Assert.Null(message.FlowId);
        Assert.Equal("Send SMS", message.FlowName);
    }

    [Fact]
    public async Task Opening_reads_a_message_and_it_can_be_marked_unread_again()
    {
        var id = await PostAsync("SMS", "one");
        await PostAsync("SMS", "two");
        Assert.Equal(2, await UnreadAsync());

        await OpenAsync(id);
        Assert.Equal(1, await UnreadAsync());
        Assert.Equal(HttpStatusCode.NoContent, (await _client.PostAsync($"/admin/api/messages/{id}/unread", null, Token)).StatusCode);
        Assert.Equal(2, await UnreadAsync());
        await _client.PostAsync("/admin/api/messages/read-all", null, Token);
        Assert.Equal(0, await UnreadAsync());
    }

    [Fact]
    public async Task Filters_by_channel_and_search_and_newer_and_older_stay_inside()
    {
        var first = await PostAsync("SMS", "code 100% sure", "alice");
        await PostAsync("orders", "code for an order");
        var last = await PostAsync("SMS", "hello", "bob");

        var channels = (await _client.GetFromJsonAsync<List<MessageChannelDto>>("/admin/api/messages/channels", Token))!;
        Assert.Equal([new MessageChannelDto("orders", 1, 1), new MessageChannelDto("SMS", 2, 2)], channels);

        Assert.Equal([last, first], (await ListAsync("?channel=SMS")).Items.Select(m => m.Id));
        Assert.Equal(2, (await ListAsync("?search=CODE")).Total);
        Assert.Equal(1, (await ListAsync("?search=CODE&channel=SMS")).Total);
        Assert.Equal([first], (await ListAsync("?search=100%25")).Items.Select(m => m.Id));
        Assert.Equal([last], (await ListAsync("?search=bob")).Items.Select(m => m.Id));

        var opened = await OpenAsync(last, "?channel=SMS");
        Assert.Null(opened.NewerId);
        Assert.Equal(first, opened.OlderId);
    }

    [Fact]
    public async Task The_list_pages_from_newest_to_oldest()
    {
        for (var i = 0; i < 5; i++)
        {
            await PostAsync("SMS", $"n{i}");
        }

        var page = await ListAsync("?take=3");
        Assert.Equal(["n4", "n3", "n2"], page.Items.Select(m => m.Preview));
        Assert.Equal(5, page.Total);
        page = await ListAsync($"?take=3&beforeId={page.NextBeforeId}");
        Assert.Equal(["n1", "n0"], page.Items.Select(m => m.Preview));
        Assert.Null(page.NextBeforeId);
    }

    [Fact]
    public async Task Numbered_pages_hold_still_while_messages_arrive()
    {
        for (var i = 0; i < 5; i++)
        {
            await PostAsync("SMS", $"n{i}");
        }

        var first = await ListAsync("?page=1&take=2");
        Assert.Equal(["n4", "n3"], first.Items.Select(m => m.Preview));
        await PostAsync("SMS", "later");

        var second = await ListAsync($"?page=2&take=2&upToId={first.Items[0].Id}");
        Assert.Equal(["n2", "n1"], second.Items.Select(m => m.Preview));
        Assert.Equal((5, 2), (second.Total, second.Page));

        var past = await ListAsync("?page=99&take=4");
        Assert.Equal(["n1", "n0"], past.Items.Select(m => m.Preview));
        Assert.Equal(2, past.Page);
        Assert.Null((await ListAsync()).Page);
    }

    [Fact]
    public async Task Deletes_one_or_all_and_leaves_mail_alone()
    {
        await _client.PostAsync("/admin/api/mail/sample", null, Token);
        var sample = await (await _client.PostAsync("/admin/api/messages/sample", null, Token)).Content.ReadFromJsonAsync<JsonObject>(Token);
        await PostAsync("SMS", "two");
        await PostAsync("SMS", "three");

        var url = $"/admin/api/messages/{sample!["id"]}";
        Assert.Equal(HttpStatusCode.NoContent, (await _client.DeleteAsync(url, Token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.DeleteAsync(url, Token)).StatusCode);
        var missing = await _client.GetAsync(url, Token);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Contains("errorMessage", await missing.Content.ReadAsStringAsync(Token));

        var cleared = await (await _client.DeleteAsync("/admin/api/messages/", Token)).Content.ReadFromJsonAsync<JsonObject>(Token);
        Assert.Equal(2, (int)cleared!["deleted"]!);
        Assert.Equal(1, (await _client.GetFromJsonAsync<MailPageDto>("/admin/api/mail/", Token))!.Total);
    }

    [Fact]
    public async Task Retention_and_the_limits_cover_posted_messages()
    {
        for (var i = 0; i < 4; i++)
        {
            await PostAsync("SMS", $"n{i}");
        }

        MailCleaner Cleaner(MailOptions options, TimeSpan ahead) => new(
            _factory.Services.GetRequiredService<IDbContextFactory<MailDbContext>>(), new MailTests.StaticOptionsMonitor<MailOptions>(options), new MailTests.ShiftedTime(ahead));

        Assert.Equal(1, await Cleaner(new MailOptions { MaxStoredMessages = 3 }, TimeSpan.Zero).TrimAsync(Token));
        Assert.Equal(1, await Cleaner(new MailOptions { MaxStoredBytes = 4 }, TimeSpan.Zero).TrimAsync(Token));
        Assert.Equal(["n3", "n2"], (await ListAsync()).Items.Select(m => m.Preview));

        var options = new MailOptions { Retention = TimeSpan.FromMinutes(1) };
        Assert.Equal(0, await Cleaner(options, TimeSpan.Zero).CleanupAsync(Token));
        Assert.Equal(2, await Cleaner(options, TimeSpan.FromMinutes(5)).CleanupAsync(Token));
    }

    [Fact]
    public async Task An_empty_channel_is_an_error()
    {
        await _client.CreateFlowAsync(Flow("Empty", "POST", "/empty", CatchAll(Status(), Step("post-to-inbox", new { channel = "{{ request.json.none }}", body = "x" }))));
        var response = await _client.PostAsJsonAsync("/empty", new { }, Token);
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Contains("Channel came out empty", await response.Content.ReadAsStringAsync(Token));
        Assert.Empty((await ListAsync()).Items);
    }

    [Theory]
    [InlineData("""{ "broker": "rabbitmq", "exchange": "", "routingKey": "orders", "contentType": "application/json", "messageId": "m-1" }""",
        "orders", "m-1", "Broker=RabbitMQ;Exchange=(default);Routing key=orders;Content type=application/json;Message ID=m-1;x-source=7")]
    [InlineData("""{ "broker": "kafka", "topic": "stock", "key": "{{ request.json.id }}" }""",
        "stock", "", "Broker=Kafka;Topic=stock;Key=7;x-source=7")]
    [InlineData("""{ "broker": "serviceBus", "entity": "queue.1", "subject": "created", "messageId": "m-1" }""",
        "queue.1", "m-1", "Broker=Azure Service Bus;Queue or topic=queue.1;Subject=created;Content type=application/json;Message ID=m-1;x-source=7")]
    [InlineData("""{ "broker": "sqs", "queueUrl": "https://sqs.eu-west-2.amazonaws.com/123456789012/orders", "messageId": "m-1" }""",
        "orders", "m-1", "Broker=Amazon SQS;Queue URL=https://sqs.eu-west-2.amazonaws.com/123456789012/orders;Message ID=m-1;x-source=7")]
    public async Task Publish_message_to_our_inbox_needs_no_broker(string json, string channel, string messageId, string details)
    {
        var settings = JsonNode.Parse(json)!.AsObject();
        settings["deliverTo"] = "inbox";
        settings["body"] = """{ "order": {{ request.json.id }} }""";
        settings["properties"] = new JsonArray(new JsonObject { ["name"] = "x-source", ["value"] = "{{ request.json.id }}" });
        await _client.CreateFlowAsync(Flow("Orders", "POST", "/orders", CatchAll(Status(), Step("publish-message", settings),
            Body("{{ vars.message.published }}|{{ vars.message.destination }}|{{ vars.message.message_id }}|{{ vars.message.faked }}"))));
        var response = await _client.PostAsJsonAsync("/orders", new { id = 7 }, Token);
        Assert.Equal($"true|{channel}|{messageId}|false", await response.Content.ReadAsStringAsync(Token));

        var item = Assert.Single((await ListAsync()).Items);
        Assert.Equal((channel, "publish-message", (string?)settings["broker"]), (item.Channel, item.Source, item.Broker));
        var message = await OpenAsync(item.Id);
        Assert.Equal("""{ "order": 7 }""", message.Body);
        Assert.Equal(details, string.Join(";", message.Details.Select(d => $"{d.Name}={d.Value}")));
    }

    [Fact]
    public async Task The_template_helper_never_fills_the_inbox()
    {
        var branch = CatchAll(Status(), SmsStep(),
            Step("publish-message", new { deliverTo = "inbox", broker = "kafka", topic = "stock" }),
            Step("send-email", new { deliverTo = "inbox", from = "a@example.test", to = "b@example.test", subject = "Hi", body = "Hi" }),
            Body("{{ vars.posted.faked }}|{{ vars.message.faked }}|{{ vars.email.faked }}"));
        var response = await _client.PostAsJsonAsync("/admin/api/templates/preview", new
        {
            flow = Flow("Preview", "POST", "/preview", branch),
            branch,
            processorIndex = 4,
            template = "{{ vars.posted.faked }}|{{ vars.message.faked }}|{{ vars.email.faked }}",
            request = new { method = "POST", path = "/preview", body = "{}" },
        }, Token);
        var text = await response.Content.ReadAsStringAsync(Token);
        Assert.True(response.IsSuccessStatusCode, text);
        Assert.Contains("true|true|true", text);
        Assert.Empty((await ListAsync()).Items);
        Assert.Empty((await _client.GetFromJsonAsync<MailPageDto>("/admin/api/mail/", Token))!.Items);
    }

    [Fact]
    public async Task Processor_types_say_what_a_step_saved_without_a_setting_uses()
    {
        var types = (await _client.GetFromJsonAsync<JsonArray>("/admin/api/processors", Token))!;
        var publish = types.Single(t => (string?)t!["type"] == "publish-message")!;
        Assert.Equal("broker", (string?)publish["defaults"]!["deliverTo"]);
        var deliverTo = publish["fields"]!.AsArray().Single(f => (string?)f!["key"] == "deliverTo")!;
        Assert.Equal("inbox", (string?)deliverTo["default"]);
    }
}
