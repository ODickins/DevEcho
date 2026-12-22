using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Amazon.Runtime;
using Amazon.SQS;
using Amazon.SQS.Model;
using Azure.Messaging.ServiceBus;
using Confluent.Kafka;
using RabbitMQ.Client;
using static DevEcho.Tests.TestHelpers;

namespace DevEcho.Tests;

/// <summary>Save-time rules for Publish message.</summary>
[Collection(ValidationCollection.Name)]
public sealed class PublishMessageValidationTests(ValidationFixture fixture)
{
    private const string Step = "branches[0].processors[1]";

    [Theory]
    [InlineData("""{ "broker": "rabbitmq", "amqpUri": "amqp://guest:guest@localhost:5672/", "routingKey": "orders" }""")]
    [InlineData("""{ "broker": "rabbitmq", "amqpUri": "{{ env.RABBIT_URI }}", "exchange": "events", "routingKey": "order.{{ request.json.type }}" }""")]
    [InlineData("""{ "broker": "kafka", "bootstrapServers": "localhost:9092, kafka-2:9093", "topic": "orders.created", "key": "{{ request.json.id }}" }""")]
    [InlineData("""{ "broker": "kafka", "bootstrapServers": "pkc-1.confluent.cloud:9092", "topic": "orders", "kafkaSecurity": "saslPlain", "saslUsername": "key", "saslPassword": "secret" }""")]
    [InlineData("""{ "broker": "serviceBus", "connectionString": "Endpoint=sb://localhost;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;", "entity": "queue.1" }""")]
    [InlineData("""{ "broker": "sqs", "queueUrl": "http://localhost:9324/000000000000/orders", "region": "eu-west-2", "serviceUrl": "http://localhost:9324", "accessKeyId": "x", "secretAccessKey": "y" }""")]
    [InlineData("""{ "broker": "sqs", "queueUrl": "https://sqs.us-east-1.amazonaws.com/1/orders.fifo", "region": "us-east-1", "messageGroupId": "{{ request.json.customer }}" }""")]
    [InlineData("""{ "deliverTo": "inbox", "broker": "rabbitmq", "routingKey": "orders" }""")]
    [InlineData("""{ "deliverTo": "inbox", "broker": "kafka", "topic": "orders", "bootstrapServers": "not a server" }""")]
    [InlineData("""{ "deliverTo": "inbox", "broker": "serviceBus", "entity": "queue.1" }""")]
    [InlineData("""{ "deliverTo": "inbox", "broker": "sqs", "queueUrl": "orders" }""")]
    public void Valid_settings_pass(string settings) =>
        Assert.Empty(fixture.CheckOne("publish-message", settings));

    [Theory]
    [InlineData("""{ "broker": "rabbitmq", "amqpUri": "http://localhost:5672", "routingKey": "orders" }""", "amqpUri")]
    [InlineData("""{ "broker": "rabbitmq", "amqpUri": "amqp://localhost/" }""", "routingKey")]
    [InlineData("""{ "broker": "rabbitmq", "routingKey": "orders" }""", "amqpUri")]
    [InlineData("""{ "broker": "kafka", "bootstrapServers": "localhost:notaport", "topic": "orders" }""", "bootstrapServers")]
    [InlineData("""{ "broker": "kafka", "bootstrapServers": "localhost:9092", "topic": "orders created" }""", "topic")]
    [InlineData("""{ "broker": "kafka", "bootstrapServers": "localhost:9092", "topic": "orders", "kafkaSecurity": "saslPlain" }""", "saslUsername")]
    [InlineData("""{ "broker": "serviceBus", "connectionString": "not a connection string", "entity": "q" }""", "connectionString")]
    [InlineData("""{ "broker": "serviceBus", "connectionString": "Endpoint=sb://x.servicebus.windows.net/;SharedAccessKeyName=a;SharedAccessKey=b" }""", "entity")]
    [InlineData("""{ "broker": "sqs", "queueUrl": "orders", "region": "us-east-1" }""", "queueUrl")]
    [InlineData("""{ "broker": "sqs", "queueUrl": "https://sqs.us-east-1.amazonaws.com/1/q", "region": "London" }""", "region")]
    [InlineData("""{ "broker": "sqs", "queueUrl": "https://sqs.us-east-1.amazonaws.com/1/q.fifo", "region": "us-east-1" }""", "messageGroupId")]
    [InlineData("""{ "broker": "sqs", "queueUrl": "https://sqs.us-east-1.amazonaws.com/1/q", "region": "us-east-1", "accessKeyId": "AKIA" }""", "secretAccessKey")]
    [InlineData("""{ "broker": "rabbitmq", "amqpUri": "amqp://localhost/", "routingKey": "q", "timeoutMs": 200 }""", "timeoutMs")]
    [InlineData("""{ "broker": "rabbitmq", "amqpUri": "amqp://localhost/", "routingKey": "q", "contentType": "not a type" }""", "contentType")]
    [InlineData("""{ "broker": "nats", "routingKey": "q" }""", "broker")]
    [InlineData("""{ "deliverTo": "inbox", "broker": "rabbitmq" }""", "routingKey")]
    [InlineData("""{ "deliverTo": "inbox", "broker": "kafka", "topic": "orders created" }""", "topic")]
    [InlineData("""{ "deliverTo": "post office", "broker": "kafka", "topic": "orders" }""", "deliverTo")]
    public void Invalid_settings_fail_on_the_field(string settings, string field)
    {
        var errors = fixture.CheckOne("publish-message", settings);
        Assert.True(errors.ContainsKey($"{Step}.{field}"), string.Join("; ", errors.Select(e => $"{e.Key}: {string.Join(", ", e.Value)}")));
    }

    [Fact]
    public void Sqs_takes_at_most_ten_attributes()
    {
        var rows = new JsonArray(Enumerable.Range(1, 11).Select(i => (JsonNode)new JsonObject { ["name"] = $"a{i}", ["value"] = "x" }).ToArray());
        var settings = new JsonObject
        {
            ["broker"] = "sqs", ["queueUrl"] = "https://sqs.us-east-1.amazonaws.com/1/q", ["region"] = "us-east-1", ["properties"] = rows,
        };
        Assert.Contains($"{Step}.properties", fixture.CheckOne("publish-message", settings.ToJsonString()).Keys);
    }
}

/// <summary>
/// Publish message at run time. Failures run everywhere; the broker round trips run only when a broker is given in
/// DEVECHO_TEST_RABBITMQ (AMQP URI), DEVECHO_TEST_KAFKA (bootstrap servers), DEVECHO_TEST_SQS (ElasticMQ or LocalStack URL)
/// or DEVECHO_TEST_SERVICEBUS (connection string; queue DEVECHO_TEST_SERVICEBUS_QUEUE, default queue.1).
/// </summary>
public sealed class PublishMessageTests : IDisposable
{
    private readonly DevEchoFactory _factory = new();
    private readonly HttpClient _client;

    public PublishMessageTests() => _client = _factory.CreateClient();

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private async Task<string> PublishThrough(string path, object settings, string body = "{{ vars.message.published }}|{{ vars.message.error }}")
    {
        await _client.CreateFlowAsync(Flow("Publish", "POST", path, CatchAll(Status(), Step("publish-message", settings), Body(body))));
        var response = await _client.PostAsync(path, new StringContent("""{ "id": 7 }""", System.Text.Encoding.UTF8, "application/json"), Token);
        return await response.Content.ReadAsStringAsync(Token);
    }

    [Fact]
    public async Task An_unreachable_broker_is_saved_as_an_error()
    {
        var text = await PublishThrough("/down", new { broker = "rabbitmq", amqpUri = "amqp://guest:guest@127.0.0.1:1/", routingKey = "orders", timeoutMs = 2000 });
        Assert.StartsWith("false|", text);
        Assert.True(text.Length > "false|".Length, text);
    }

    [Fact]
    public async Task Cloud_metadata_addresses_are_refused()
    {
        var rabbit = await PublishThrough("/meta-rabbit", new { broker = "rabbitmq", amqpUri = "amqp://169.254.169.254/", routingKey = "q", timeoutMs = 2000 });
        Assert.Contains("BlockedOutboundNetworks", rabbit);

        var kafka = await PublishThrough("/meta-kafka", new { broker = "kafka", bootstrapServers = "169.254.169.254:9092", topic = "t", timeoutMs = 2000 });
        Assert.Contains("BlockedOutboundNetworks", kafka);

        var sqs = await PublishThrough("/meta-sqs", new
        {
            broker = "sqs", queueUrl = "http://169.254.169.254/1/q", region = "us-east-1", serviceUrl = "http://169.254.169.254",
            accessKeyId = "x", secretAccessKey = "y", timeoutMs = 2000,
        });
        Assert.StartsWith("false|", sqs);
    }

    [Fact]
    public async Task Stop_on_failure_answers_502()
    {
        await _client.CreateFlowAsync(Flow("Publish", "POST", "/stop", CatchAll(Status(),
            Step("publish-message", new { broker = "rabbitmq", amqpUri = "amqp://127.0.0.1:1/", routingKey = "q", timeoutMs = 2000, onFailure = "stop" }),
            Body("never"))));
        var response = await _client.PostAsync("/stop", new StringContent("{}"), Token);
        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        var json = (await response.Content.ReadFromJsonAsync<JsonObject>(Token))!;
        Assert.Equal("Publish message failed", (string?)json["error"]);
    }

    [Fact]
    public async Task Secrets_are_stored_encrypted()
    {
        var created = await _client.CreateFlowAsync(Flow("Publish", "POST", "/secret", CatchAll(Status(),
            Step("publish-message", new { broker = "serviceBus", connectionString = "Endpoint=sb://localhost;SharedAccessKeyName=a;SharedAccessKey=b;UseDevelopmentEmulator=true;", entity = "q" }))));
        Assert.DoesNotContain("SharedAccessKey=b", System.Text.Json.JsonSerializer.Serialize(created));
    }

    [Fact]
    public async Task RabbitMq_round_trip()
    {
        var uri = Environment.GetEnvironmentVariable("DEVECHO_TEST_RABBITMQ");
        Assert.SkipWhen(string.IsNullOrEmpty(uri), "Set DEVECHO_TEST_RABBITMQ to an AMQP URI to run this.");

        var queue = $"devecho-test-{Guid.NewGuid():N}";
        await using var connection = await new ConnectionFactory { Uri = new Uri(uri!) }.CreateConnectionAsync(Token);
        await using var channel = await connection.CreateChannelAsync(cancellationToken: Token);
        // RabbitMQ 4 no longer takes transient shared queues, so this one is durable and deleted at the end.
        await channel.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false, cancellationToken: Token);

        var text = await PublishThrough("/rabbit", new
        {
            broker = "rabbitmq", amqpUri = uri, routingKey = queue, messageId = "order-7",
            body = """{ "orderId": {{ request.json.id }} }""",
            properties = new[] { new { name = "x-source", value = "devecho" } },
        }, "{{ vars.message.published }}|{{ vars.message.message_id }}|{{ vars.message.error }}");
        Assert.Equal("true|order-7|", text);

        var got = await channel.BasicGetAsync(queue, autoAck: true, Token);
        Assert.NotNull(got);
        Assert.Equal("""{ "orderId": 7 }""", System.Text.Encoding.UTF8.GetString(got.Body.Span));
        Assert.Equal("application/json", got.BasicProperties.ContentType);
        Assert.Equal("devecho", System.Text.Encoding.UTF8.GetString((byte[])got.BasicProperties.Headers!["x-source"]!));

        // A queue that doesn't exist is reported, not silently dropped.
        var missing = await PublishThrough("/rabbit-missing", new { broker = "rabbitmq", amqpUri = uri, routingKey = $"nope-{Guid.NewGuid():N}" });
        Assert.Contains("No queue took the message", missing);
        await channel.QueueDeleteAsync(queue, cancellationToken: Token);
    }

    [Fact]
    public async Task Kafka_round_trip()
    {
        var servers = Environment.GetEnvironmentVariable("DEVECHO_TEST_KAFKA");
        Assert.SkipWhen(string.IsNullOrEmpty(servers), "Set DEVECHO_TEST_KAFKA to bootstrap servers to run this.");

        var topic = $"devecho-test-{Guid.NewGuid():N}";
        var text = await PublishThrough("/kafka", new
        {
            broker = "kafka", bootstrapServers = servers, topic, key = "order-{{ request.json.id }}", timeoutMs = 30000,
            body = """{ "orderId": {{ request.json.id }} }""",
            properties = new[] { new { name = "x-source", value = "devecho" } },
        }, "{{ vars.message.published }}|{{ vars.message.partition }}|{{ vars.message.error }}");
        Assert.Equal("true|0|", text);

        using var consumer = new ConsumerBuilder<string, string>(new ConsumerConfig
        {
            BootstrapServers = servers, GroupId = topic, AutoOffsetReset = AutoOffsetReset.Earliest,
        }).Build();
        consumer.Subscribe(topic);
        var result = consumer.Consume(TimeSpan.FromSeconds(20));
        consumer.Close();
        Assert.NotNull(result);
        Assert.Equal("order-7", result.Message.Key);
        Assert.Equal("""{ "orderId": 7 }""", result.Message.Value);
        Assert.Equal("devecho", System.Text.Encoding.UTF8.GetString(result.Message.Headers.GetLastBytes("x-source")));
    }

    [Fact]
    public async Task Sqs_round_trip()
    {
        var serviceUrl = Environment.GetEnvironmentVariable("DEVECHO_TEST_SQS");
        Assert.SkipWhen(string.IsNullOrEmpty(serviceUrl), "Set DEVECHO_TEST_SQS to an ElasticMQ or LocalStack URL to run this.");

        using var sqs = new AmazonSQSClient(new BasicAWSCredentials("x", "y"), new AmazonSQSConfig { ServiceURL = serviceUrl, AuthenticationRegion = "us-east-1" });
        var queueUrl = (await sqs.CreateQueueAsync($"devecho-test-{Guid.NewGuid():N}", Token)).QueueUrl;

        var text = await PublishThrough("/sqs", new
        {
            broker = "sqs", queueUrl, region = "us-east-1", serviceUrl, accessKeyId = "x", secretAccessKey = "y",
            body = """{ "orderId": {{ request.json.id }} }""",
            properties = new[] { new { name = "source", value = "devecho" } },
        }, "{{ vars.message.published }}|{{ vars.message.message_id != null }}|{{ vars.message.error }}");
        Assert.Equal("true|true|", text);

        var received = await sqs.ReceiveMessageAsync(new ReceiveMessageRequest
        {
            QueueUrl = queueUrl, WaitTimeSeconds = 5, MessageAttributeNames = ["All"],
        }, Token);
        var message = Assert.Single(received.Messages);
        Assert.Equal("""{ "orderId": 7 }""", message.Body);
        Assert.Equal("devecho", message.MessageAttributes["source"].StringValue);
    }

    [Fact]
    public async Task ServiceBus_round_trip()
    {
        var connection = Environment.GetEnvironmentVariable("DEVECHO_TEST_SERVICEBUS");
        Assert.SkipWhen(string.IsNullOrEmpty(connection), "Set DEVECHO_TEST_SERVICEBUS to a connection string to run this.");
        var queue = Environment.GetEnvironmentVariable("DEVECHO_TEST_SERVICEBUS_QUEUE") is { Length: > 0 } q ? q : "queue.1";

        var text = await PublishThrough("/servicebus", new
        {
            broker = "serviceBus", connectionString = connection, entity = queue, subject = "order.created", timeoutMs = 30000,
            body = """{ "orderId": {{ request.json.id }} }""",
            properties = new[] { new { name = "source", value = "devecho" } },
        }, "{{ vars.message.published }}|{{ vars.message.error }}");
        Assert.Equal("true|", text);

        await using var client = new ServiceBusClient(connection);
        await using var receiver = client.CreateReceiver(queue, new ServiceBusReceiverOptions { ReceiveMode = ServiceBusReceiveMode.ReceiveAndDelete });
        var message = await receiver.ReceiveMessageAsync(TimeSpan.FromSeconds(20), Token);
        Assert.NotNull(message);
        Assert.Equal("""{ "orderId": 7 }""", message.Body.ToString());
        Assert.Equal("order.created", message.Subject);
        Assert.Equal("application/json", message.ContentType);
        Assert.Equal("devecho", message.ApplicationProperties["source"]);

        var missing = await PublishThrough("/servicebus-missing", new { broker = "serviceBus", connectionString = connection, entity = "no-such-queue", timeoutMs = 30000 });
        Assert.StartsWith("false|", missing);
    }
}
