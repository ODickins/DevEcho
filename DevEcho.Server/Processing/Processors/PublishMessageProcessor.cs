using System.Text;
using DevEcho.Server.Calls;
using DevEcho.Server.Messages;
using DevEcho.Server.Queues;
using Scriban.Runtime;

namespace DevEcho.Server.Processing.Processors;

public sealed class PublishMessageSettings
{
    /// <summary>"inbox" posts the message to our own Inbox; "broker" publishes it. Steps saved before the choice existed
    /// have no value here and keep publishing to their broker.</summary>
    public string DeliverTo { get; set; } = "broker";
    public string Broker { get; set; } = QueueBrokers.RabbitMq;

    // RabbitMQ
    public string? AmqpUri { get; set; }
    public string? Exchange { get; set; } = string.Empty;
    public string? RoutingKey { get; set; } = string.Empty;
    public bool Persistent { get; set; } = true;

    // Kafka
    public string? BootstrapServers { get; set; } = "localhost:9092";
    public string? Topic { get; set; } = string.Empty;
    public string? Key { get; set; }
    public string KafkaSecurity { get; set; } = "plaintext";
    public string? SaslUsername { get; set; }
    public string? SaslPassword { get; set; }

    // Azure Service Bus
    public string? ConnectionString { get; set; }
    public string? Entity { get; set; } = string.Empty;
    public string? Subject { get; set; }
    public string? SessionId { get; set; }

    // Amazon SQS
    public string? QueueUrl { get; set; } = string.Empty;
    public string Region { get; set; } = "us-east-1";
    public string? ServiceUrl { get; set; }
    public string? AccessKeyId { get; set; }
    public string? SecretAccessKey { get; set; }
    public string? MessageGroupId { get; set; }
    public string? DeduplicationId { get; set; }

    // Every broker
    public string Body { get; set; } = "{{ request.body }}";
    public string? ContentType { get; set; } = "application/json";
    public string? MessageId { get; set; }
    public List<HeaderSetting> Properties { get; set; } = [];
    public List<SecretValueSetting> Secrets { get; set; } = [];
    public string? SaveAs { get; set; } = "message";
    public int TimeoutMs { get; set; } = 10_000;
    public string OnFailure { get; set; } = "continue";
    public bool WaitUntilSent { get; set; } = true;
}

/// <summary>Publishes a message to RabbitMQ, Kafka, Azure Service Bus or Amazon SQS, or posts it to our Inbox, while the request is handled.</summary>
public sealed class PublishMessageProcessor(
    ScribanRenderer renderer,
    SecretProtector protector,
    RabbitMqPublisher rabbitMq,
    KafkaPublisher kafka,
    ServiceBusPublisher serviceBus,
    SqsPublisher sqs,
    MessageInbox inbox,
    ILogger<PublishMessageProcessor> logger)
    : Processor<PublishMessageSettings>
{
    public const string TypeName = "publish-message";

    private const string SecretHelp = "Stored encrypted and never shown again. You can also write {{ env.NAME }} to read it from an environment variable.";

    public override string Type => TypeName;
    public override string Name => "Publish message";
    public override string Category => ProcessorCategories.Calls;
    public override string Description => "Publishes a message to a queue or topic (RabbitMQ, Kafka, Azure Service Bus, Amazon SQS) or to our Inbox.";

    /// <summary>Settings that only matter when a real broker takes the message; the form hides them for our Inbox.</summary>
    private static readonly HashSet<string> BrokerOnly =
    [
        "amqpUri", "persistent", "bootstrapServers", "kafkaSecurity", "saslUsername", "saslPassword", "connectionString",
        "region", "serviceUrl", "accessKeyId", "secretAccessKey", "timeoutMs", "onFailure", "waitUntilSent",
    ];

    public override IReadOnlyList<ProcessorField> Fields { get; } = HideForInbox(
    [
        Field.Select("deliverTo", "Deliver to", ["inbox=Our Inbox (built in)", "broker=The broker"], value: "inbox",
            help: "Our Inbox: the message shows on the Inbox page straight away and no broker is needed. The broker: the real one, or an emulator."),
        Field.Select("broker", "Broker",
            [$"{QueueBrokers.RabbitMq}=RabbitMQ", $"{QueueBrokers.Kafka}=Kafka", $"{QueueBrokers.ServiceBus}=Azure Service Bus", $"{QueueBrokers.Sqs}=Amazon SQS"],
            "Kafka also covers Redpanda, Confluent Cloud and Event Hubs' Kafka endpoint. Service Bus works with the local emulator; SQS with LocalStack and ElasticMQ."),

        new("amqpUri", "AMQP URI", ProcessorFieldKinds.Password, null,
            "amqp://user:password@host:5672/vhost, or amqps:// for TLS. " + SecretHelp, VisibleWhen: "broker=rabbitmq", Required: true),
        Field.ScribanLine("exchange", "Exchange", "", "Leave empty for the default exchange, where the routing key is the queue name.", "broker=rabbitmq"),
        Field.ScribanLine("routingKey", "Routing key", "", "The queue name on the default exchange. Scriban allowed.", "broker=rabbitmq") with { Required = true },
        Field.Switch("persistent", "Persistent", true, "Kept on disk by the broker, so it survives a broker restart.", "broker=rabbitmq"),

        Field.ScribanLine("bootstrapServers", "Bootstrap servers", "localhost:9092", "host:port, separated by commas.", "broker=kafka") with { Required = true },
        Field.ScribanLine("topic", "Topic", "", "Scriban allowed.", "broker=kafka") with { Required = true },
        Field.ScribanLine("key", "Key (optional)", "", "Messages with the same key go to the same partition, in order. Scriban allowed, such as {{ request.json.orderId }}.", "broker=kafka"),
        Field.Select("kafkaSecurity", "Security",
            ["plaintext=None (plaintext)", "ssl=TLS", "saslPlain=TLS + SASL PLAIN", "saslScram256=TLS + SASL SCRAM-SHA-256", "saslScram512=TLS + SASL SCRAM-SHA-512"],
            "SASL PLAIN for Confluent Cloud (API key and secret) and Event Hubs (username $ConnectionString, password the connection string).",
            "broker=kafka"),
        Field.ScribanLine("saslUsername", "Username", "", visibleWhen: "broker=kafka&kafkaSecurity=saslPlain|saslScram256|saslScram512") with { Required = true },
        new("saslPassword", "Password", ProcessorFieldKinds.Password, null, SecretHelp,
            VisibleWhen: "broker=kafka&kafkaSecurity=saslPlain|saslScram256|saslScram512", Required: true),

        new("connectionString", "Connection string", ProcessorFieldKinds.Password, null,
            "From the namespace's Shared access policies, or the emulator's (UseDevelopmentEmulator=true). " + SecretHelp,
            VisibleWhen: "broker=serviceBus", Required: true),
        Field.ScribanLine("entity", "Queue or topic", "", "Scriban allowed.", "broker=serviceBus") with { Required = true },
        Field.ScribanLine("subject", "Subject (optional)", "", "Also called the label. Subscriptions often filter on it.", "broker=serviceBus"),
        Field.ScribanLine("sessionId", "Session ID (optional)", "", "Needed when the queue or subscription has sessions turned on.", "broker=serviceBus"),

        Field.ScribanLine("queueUrl", "Queue URL", "", "Such as https://sqs.eu-west-2.amazonaws.com/123456789012/orders. Scriban allowed.", "broker=sqs") with { Required = true },
        Field.ScribanLine("region", "Region", "us-east-1", visibleWhen: "broker=sqs") with { Required = true },
        Field.ScribanLine("serviceUrl", "Service URL (optional)", "", "For LocalStack (http://localhost:4566) or ElasticMQ (http://localhost:9324). Empty sends to AWS.", "broker=sqs"),
        Field.ScribanLine("accessKeyId", "Access key ID (optional)", "", "Empty uses the default AWS sign-in (environment, profile or role). LocalStack takes any key.", "broker=sqs"),
        new("secretAccessKey", "Secret access key", ProcessorFieldKinds.Password, null, SecretHelp, VisibleWhen: "broker=sqs"),
        Field.ScribanLine("messageGroupId", "Message group ID (FIFO queues)", "", "Required by FIFO queues (names ending .fifo). Scriban allowed.", "broker=sqs"),
        Field.ScribanLine("deduplicationId", "Deduplication ID (FIFO, optional)", "", "Leave empty when the queue has content-based deduplication.", "broker=sqs"),

        Field.Template("body", "Body", "{{ request.body }}", "The message. Scriban, so you can reshape the request, such as { \"orderId\": {{ request.json.id }} }."),
        Field.ScribanLine("contentType", "Content type", "application/json", visibleWhen: "broker=rabbitmq|serviceBus"),
        Field.ScribanLine("messageId", "Message ID (optional)", "", "Empty makes a new UUID. Scriban allowed.", "broker=rabbitmq|serviceBus"),
        Field.SentHeaders("properties", "Headers and properties",
            "Kafka and RabbitMQ headers, Service Bus application properties, SQS message attributes (at most 10). Values are templates. A secret one is used as written and never shown again."),
        Field.Secrets("the body or any other template here"),
        Field.SaveAs("message", "Later steps read the result as vars.<name>: published, broker, destination, message_id, error, and partition and offset (Kafka) or sequence_number (SQS FIFO)."),
        Field.Number("timeoutMs", "Timeout (ms)", 10_000, 1, 600000),
        Field.OnFailure(),
        Field.Switch("waitUntilSent", "Wait until sent", true, "Turn off to publish in the background without holding up the response."),
    ]);

    private static List<ProcessorField> HideForInbox(IEnumerable<ProcessorField> fields) =>
        fields.Select(f => !BrokerOnly.Contains(f.Key) ? f
            : f with { VisibleWhen = f.VisibleWhen is null ? "deliverTo=broker" : $"deliverTo=broker&{f.VisibleWhen}" }).ToList();

    public static bool ToInbox(PublishMessageSettings settings) => string.Equals(settings.DeliverTo, "inbox", StringComparison.OrdinalIgnoreCase);

    /// <summary>The broker, by the settings that say which one it is. The same for our Inbox, which only ever shows secrets as dots.</summary>
    protected override string SecretDestination(PublishMessageSettings settings)
    {
        var target = settings.Broker switch
        {
            QueueBrokers.RabbitMq => HostOf(settings.AmqpUri, RabbitMqHost),
            QueueBrokers.ServiceBus => HostOf(settings.ConnectionString, ServiceBusEndpoint),
            QueueBrokers.Kafka => settings.BootstrapServers,
            QueueBrokers.Sqs => $"{OutgoingSecrets.UrlDestination(settings.QueueUrl)} {OutgoingSecrets.UrlDestination(settings.ServiceUrl)} {settings.Region}",
            _ => null,
        };
        return $"{settings.Broker} {target?.Trim().ToLowerInvariant()}";

        // The host is inside a secret of its own. An environment reference counts as written: whoever runs us decides what it says.
        string? HostOf(string? stored, Func<string, string?> read)
        {
            if (SecretProtector.IsEnvironmentReference(stored))
            {
                return stored;
            }

            try
            {
                return protector.Unprotect(stored) is { Length: > 0 } text ? read(text) : null;
            }
            catch (ProcessorException)
            {
                return null;
            }
        }
    }

    private static string RabbitMqHost(string amqpUri)
    {
        var uri = RabbitMqPublisher.ParseUri(amqpUri);
        return $"{uri.Scheme}://{uri.Host}:{uri.Port}";
    }

    private static string? ServiceBusEndpoint(string connectionString) => connectionString.Split(';')
        .Select(part => part.Split('=', 2))
        .FirstOrDefault(part => part.Length == 2 && part[0].Trim().Equals("Endpoint", StringComparison.OrdinalIgnoreCase))?[1];

    protected override async Task ExecuteAsync(ProcessorContext context, PublishMessageSettings settings, CancellationToken cancellationToken)
    {
        var broker = settings.Broker;
        var label = QueueBrokers.Label(broker);
        var timeout = TimeSpan.FromMilliseconds(Math.Clamp(settings.TimeoutMs, 1000, 300_000));

        var toInbox = ToInbox(settings);
        var secrets = new OutgoingSecrets(protector, SecretDestination(settings), settings.Secrets, pretend: toInbox || context.FakeOutsideCalls);
        OutgoingMessage message;
        Func<CancellationToken, Task<PublishOutcome>> publish;
        string destination;
        string? messageId;
        try
        {
            var body = renderer.Render(settings.Body, context, secrets.Globals);
            var contentType = settings.Broker is QueueBrokers.RabbitMq or QueueBrokers.ServiceBus ? Render(settings.ContentType, context, secrets) : null;
            message = new OutgoingMessage(
                Encoding.UTF8.GetBytes(secrets.Fill(body, OutgoingSecrets.PlaceInBody(contentType, body))),
                Render(settings.ContentType, context, secrets),
                Render(settings.MessageId, context, secrets),
                [.. secrets.Fill(secrets.Headers(settings.Properties, renderer, context))]);
            if (toInbox)
            {
                await PostToInboxAsync(context, settings, message, secrets, cancellationToken);
                return;
            }

            (destination, publish) = Prepare(settings, message, timeout, context, secrets);
            destination = secrets.Clean(destination);
            messageId = message.MessageId is null ? null : secrets.Clean(message.MessageId);
        }
        catch (ProcessorException ex)
        {
            Fail(context, settings, label, null, secrets.Clean(ex.Message));
            return;
        }

        if (context.FakeOutsideCalls)
        {
            ProcessorResults.Save(context, settings.SaveAs, Result(true, broker, destination, messageId, null, faked: true));
            context.StepNote = $"Faked publishing to {label} {destination} (nothing sent)";
            return;
        }

        if (!settings.WaitUntilSent)
        {
            _ = Task.Run(async () =>
            {
                using var cts = new CancellationTokenSource(timeout);
                try
                {
                    await publish(cts.Token);
                }
                catch (Exception ex)
                {
                    logger.LogInformation("Background publish to {Broker} {Destination} failed: {Error}", label, destination, secrets.Clean(ex.Message));
                }
            }, CancellationToken.None);
            ProcessorResults.Save(context, settings.SaveAs, Result(true, broker, destination, messageId, null));
            context.StepNote = $"Publishing to {label} {destination} in the background";
            return;
        }

        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(timeout);
            var outcome = await publish(cts.Token);
            outcome = outcome with
            {
                Destination = secrets.Clean(outcome.Destination),
                MessageId = outcome.MessageId is null ? null : secrets.Clean(outcome.MessageId),
                Extra = outcome.Extra.ToDictionary(e => e.Key, e => e.Value is string text ? secrets.Clean(text) : e.Value),
            };
            var result = Result(true, broker, outcome.Destination, outcome.MessageId, null);
            foreach (var (key, value) in outcome.Extra)
            {
                result[key] = value;
            }

            ProcessorResults.Save(context, settings.SaveAs, result);
            context.StepNote = $"Published to {label} {outcome.Destination}"
                + (outcome.Extra.TryGetValue("partition", out var partition) ? $" (partition {partition}, offset {outcome.Extra["offset"]})" : "");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            Fail(context, settings, label, destination, $"{label} didn't answer within {timeout.TotalMilliseconds:0} ms.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var error = secrets.Clean(ex is ProcessorException or BlockedDestinationException ? ex.Message : $"{ex.GetType().Name}: {ex.Message}");
            Fail(context, settings, label, destination, error);
        }
    }

    /// <summary>Posts the message to our Inbox under its queue or topic, with what the broker would have been told as details.</summary>
    private async Task PostToInboxAsync(ProcessorContext context, PublishMessageSettings s, OutgoingMessage message, OutgoingSecrets secrets, CancellationToken cancellationToken)
    {
        var details = new List<MessageDetail> { new("Broker", QueueBrokers.Label(s.Broker)) };
        void Add(string name, string? value)
        {
            if (!string.IsNullOrEmpty(value))
            {
                details.Add(new MessageDetail(name, value));
            }
        }

        string channel;
        var messageId = message.MessageId ?? Guid.CreateVersion7().ToString();
        switch (s.Broker)
        {
            case QueueBrokers.RabbitMq:
                var exchange = Render(s.Exchange, context, secrets);
                channel = Required(Render(s.RoutingKey, context, secrets) ?? exchange, "Routing key");
                Add("Exchange", exchange ?? "(default)");
                Add("Routing key", Render(s.RoutingKey, context, secrets));
                break;

            case QueueBrokers.Kafka:
                channel = Required(Render(s.Topic, context, secrets), "Topic");
                Add("Topic", channel);
                Add("Key", Render(s.Key, context, secrets));
                break;

            case QueueBrokers.ServiceBus:
                channel = Required(Render(s.Entity, context, secrets), "Queue or topic");
                Add("Queue or topic", channel);
                Add("Subject", Render(s.Subject, context, secrets));
                Add("Session ID", Render(s.SessionId, context, secrets));
                break;

            case QueueBrokers.Sqs:
                var queueUrl = Required(Render(s.QueueUrl, context, secrets), "Queue URL");
                channel = queueUrl.TrimEnd('/').Split('/')[^1];
                channel = channel.Length == 0 ? queueUrl : channel;
                Add("Queue URL", queueUrl);
                Add("Message group ID", Render(s.MessageGroupId, context, secrets));
                Add("Deduplication ID", Render(s.DeduplicationId, context, secrets));
                break;

            default:
                throw UnknownBroker(s.Broker);
        }

        if (s.Broker is QueueBrokers.RabbitMq or QueueBrokers.ServiceBus)
        {
            Add("Content type", message.ContentType);
        }

        // Kafka has no message id of its own; for the others this is what a consumer would see.
        if (s.Broker != QueueBrokers.Kafka)
        {
            Add("Message ID", messageId);
        }

        details.AddRange(message.Properties.Select(p => new MessageDetail(p.Key, p.Value)));

        // The template helper runs the steps before the one being edited, again and again: it must not fill the Inbox.
        var faked = context.Mode == RunMode.Preview;
        if (!faked)
        {
            await inbox.PostAsync(
                new NewMessage(channel, Encoding.UTF8.GetString(message.Body), TypeName) { To = channel, Broker = s.Broker, Details = details },
                context, cancellationToken);
        }

        ProcessorResults.Save(context, s.SaveAs, Result(true, s.Broker, channel, s.Broker == QueueBrokers.Kafka ? null : messageId, null, faked));
        context.StepNote = faked ? $"Faked posting to our Inbox, {channel}" : $"Posted to our Inbox, {channel}";
    }

    private static ProcessorException UnknownBroker(string broker) =>
        new($"Unknown broker '{broker}'. Pick RabbitMQ, Kafka, Azure Service Bus or Amazon SQS.");

    /// <summary>Renders the broker's own settings and returns where the message goes and how to send it.</summary>
    private (string Destination, Func<CancellationToken, Task<PublishOutcome>> Publish) Prepare(
        PublishMessageSettings s, OutgoingMessage message, TimeSpan timeout, ProcessorContext context, OutgoingSecrets outgoing)
    {
        switch (s.Broker)
        {
            case QueueBrokers.RabbitMq:
            {
                var target = new RabbitMqTarget(
                    Secret(s.AmqpUri, "the AMQP URI"),
                    Render(s.Exchange, context, outgoing) ?? string.Empty,
                    Render(s.RoutingKey, context, outgoing) ?? string.Empty,
                    s.Persistent);
                RabbitMqPublisher.ParseUri(target.AmqpUri);
                return (target.Exchange.Length == 0 ? target.RoutingKey : target.Exchange, ct => rabbitMq.PublishAsync(target, message, timeout, ct));
            }

            case QueueBrokers.Kafka:
            {
                var sasl = s.KafkaSecurity.StartsWith("sasl", StringComparison.Ordinal);
                var target = new KafkaTarget(
                    Required(Render(s.BootstrapServers, context, outgoing), "Bootstrap servers"),
                    Required(Render(s.Topic, context, outgoing), "Topic"),
                    Render(s.Key, context, outgoing),
                    s.KafkaSecurity,
                    sasl ? Render(s.SaslUsername, context, outgoing) : null,
                    sasl ? Secret(s.SaslPassword, "the Kafka password") : null);
                return (target.Topic, ct => kafka.PublishAsync(target, message, timeout, ct));
            }

            case QueueBrokers.ServiceBus:
            {
                var target = new ServiceBusTarget(
                    Secret(s.ConnectionString, "the Service Bus connection string"),
                    Required(Render(s.Entity, context, outgoing), "Queue or topic"),
                    Render(s.Subject, context, outgoing),
                    Render(s.SessionId, context, outgoing));
                ServiceBusPublisher.ParseConnectionString(target.ConnectionString);
                return (target.Entity, ct => serviceBus.PublishAsync(target, message, timeout, ct));
            }

            case QueueBrokers.Sqs:
            {
                var target = new SqsTarget(
                    Required(Render(s.QueueUrl, context, outgoing), "Queue URL"),
                    Required(Render(s.Region, context, outgoing), "Region"),
                    Render(s.ServiceUrl, context, outgoing),
                    Render(s.AccessKeyId, context, outgoing),
                    string.IsNullOrWhiteSpace(s.SecretAccessKey) ? null : protector.Unprotect(s.SecretAccessKey),
                    Render(s.MessageGroupId, context, outgoing),
                    Render(s.DeduplicationId, context, outgoing));
                return (target.QueueUrl, ct => sqs.PublishAsync(target, message, timeout, ct));
            }

            default:
                throw UnknownBroker(s.Broker);
        }
    }

    private string? Render(string? template, ProcessorContext context, OutgoingSecrets outgoing)
    {
        if (string.IsNullOrWhiteSpace(template))
        {
            return null;
        }

        var text = outgoing.Fill(renderer.Render(template, context, outgoing.Globals)).Trim();
        return text.Length == 0 ? null : text;
    }

    /// <summary>A password setting, decrypted (or read from {{ env.NAME }}); never rendered as a template.</summary>
    private string Secret(string? value, string what) =>
        protector.Unprotect(value) is { Length: > 0 } plain ? plain : throw new ProcessorException($"Enter {what}.");

    private static string Required(string? value, string label) =>
        string.IsNullOrWhiteSpace(value) ? throw new ProcessorException($"{label} came out empty.") : value;

    private void Fail(ProcessorContext context, PublishMessageSettings settings, string label, string? destination, string error)
    {
        if (settings.OnFailure == "stop")
        {
            ProcessorResults.StopWith502(context, Name, error);
            return;
        }

        ProcessorResults.Save(context, settings.SaveAs, Result(false, settings.Broker, destination, null, error));
        context.StepNote = $"Publishing to {label} failed: {error}";
    }

    private static ScriptObject Result(bool published, string broker, string? destination, string? messageId, string? error, bool faked = false) => new()
    {
        ["published"] = published,
        ["broker"] = broker,
        ["destination"] = destination,
        ["message_id"] = messageId,
        ["error"] = error,
        ["faked"] = faked,
    };
}
