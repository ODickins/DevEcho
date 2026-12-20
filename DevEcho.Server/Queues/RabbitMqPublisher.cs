using DevEcho.Server.Calls;
using DevEcho.Server.Processing;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;

namespace DevEcho.Server.Queues;

/// <summary>Where a RabbitMQ message goes. An empty exchange is the default exchange, where the routing key is the queue name.</summary>
public sealed record RabbitMqTarget(string AmqpUri, string Exchange, string RoutingKey, bool Persistent);

/// <summary>Publishes to a RabbitMQ exchange with publisher confirms, so a message no queue takes is reported, not lost.</summary>
public sealed class RabbitMqPublisher(QueueClients clients, NetworkRules network)
{
    public async Task<PublishOutcome> PublishAsync(RabbitMqTarget target, OutgoingMessage message, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var uri = ParseUri(target.AmqpUri);
        await network.EnsureAllowedAsync(uri.Host, Port(uri), cancellationToken);

        var connection = await clients.GetAsync("rabbitmq", $"{target.AmqpUri}\n{timeout}", async () =>
        {
            var factory = new ConnectionFactory
            {
                Uri = uri,
                ClientProvidedName = "DevEcho",
                RequestedConnectionTimeout = timeout,
                ContinuationTimeout = timeout,
            };
            return await factory.CreateConnectionAsync(cancellationToken);
        }, c => c.IsOpen);

        var messageId = string.IsNullOrWhiteSpace(message.MessageId) ? Guid.CreateVersion7().ToString() : message.MessageId;
        var properties = new BasicProperties
        {
            ContentType = string.IsNullOrWhiteSpace(message.ContentType) ? null : message.ContentType,
            MessageId = messageId,
            DeliveryMode = target.Persistent ? DeliveryModes.Persistent : DeliveryModes.Transient,
            Timestamp = new AmqpTimestamp(DateTimeOffset.UtcNow.ToUnixTimeSeconds()),
            Headers = message.Properties.Count == 0
                ? null
                : message.Properties.GroupBy(p => p.Key).ToDictionary(g => g.Key, g => (object?)g.Last().Value),
        };

        // A channel per message: channels are cheap on an open connection, and one that a broker error closes
        // (an exchange that doesn't exist) doesn't break the next request.
        await using var channel = await connection.CreateChannelAsync(
            new CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true), cancellationToken);
        try
        {
            await channel.BasicPublishAsync(target.Exchange, target.RoutingKey, mandatory: true, properties, message.Body, cancellationToken);
        }
        catch (PublishException ex) when (ex.IsReturn)
        {
            var where = target.Exchange.Length == 0 ? "the default exchange" : $"exchange '{target.Exchange}'";
            throw new ProcessorException($"No queue took the message: nothing on {where} is bound to routing key '{target.RoutingKey}'"
                + (target.Exchange.Length == 0 ? " (on the default exchange the routing key is the queue name; does that queue exist?)." : "."));
        }
        catch (PublishException)
        {
            throw new ProcessorException("RabbitMQ refused the message (nack).");
        }
        catch (OperationInterruptedException ex) when (ex.ShutdownReason is { } reason)
        {
            throw new ProcessorException($"RabbitMQ closed the channel: {reason.ReplyText}");
        }

        var destination = target.Exchange.Length == 0 ? target.RoutingKey : $"{target.Exchange} ({target.RoutingKey})";
        return new PublishOutcome(destination, messageId, new Dictionary<string, object?>
        {
            ["exchange"] = target.Exchange,
            ["routing_key"] = target.RoutingKey,
        });
    }

    public static Uri ParseUri(string text)
    {
        if (!Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("amqp" or "amqps") || uri.Host.Length == 0)
        {
            throw new ProcessorException("The AMQP URI should look like amqp://user:password@host:5672/vhost (or amqps:// for TLS).");
        }

        return uri;
    }

    private static int Port(Uri uri) => uri.Port > 0 ? uri.Port : uri.Scheme == "amqps" ? 5671 : 5672;
}
