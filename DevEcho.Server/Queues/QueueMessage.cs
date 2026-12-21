namespace DevEcho.Server.Queues;

/// <summary>The brokers the Publish message step can send to, as stored in its "broker" setting.</summary>
public static class QueueBrokers
{
    public const string RabbitMq = "rabbitmq";
    public const string Kafka = "kafka";
    public const string ServiceBus = "serviceBus";
    public const string Sqs = "sqs";

    public static string Label(string broker) => broker switch
    {
        RabbitMq => "RabbitMQ",
        Kafka => "Kafka",
        ServiceBus => "Azure Service Bus",
        Sqs => "Amazon SQS",
        _ => broker,
    };
}

/// <summary>A rendered message, ready to send.</summary>
/// <param name="Properties">Headers (Kafka, RabbitMQ), application properties (Service Bus) or message attributes (SQS).</param>
public sealed record OutgoingMessage(
    byte[] Body,
    string? ContentType,
    string? MessageId,
    IReadOnlyList<KeyValuePair<string, string>> Properties);

/// <summary>What the broker told us about a sent message. Extra holds broker-specific values (partition, offset, sequence number).</summary>
public sealed record PublishOutcome(string Destination, string? MessageId, IReadOnlyDictionary<string, object?> Extra);
