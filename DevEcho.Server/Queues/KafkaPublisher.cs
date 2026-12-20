using Confluent.Kafka;
using DevEcho.Server.Calls;

namespace DevEcho.Server.Queues;

/// <summary>Where and how a Kafka message goes.</summary>
/// <param name="Security">plaintext, ssl, saslPlain, saslScram256 or saslScram512.</param>
public sealed record KafkaTarget(string BootstrapServers, string Topic, string? Key, string Security, string? Username, string? Password);

/// <summary>Produces to a Kafka topic (or anything that speaks the Kafka protocol: Redpanda, Event Hubs, Confluent Cloud).</summary>
public sealed class KafkaPublisher(QueueClients clients, NetworkRules network, ILogger<KafkaPublisher> logger)
{
    public async Task<PublishOutcome> PublishAsync(KafkaTarget target, OutgoingMessage message, TimeSpan timeout, CancellationToken cancellationToken)
    {
        foreach (var (host, port) in Servers(target.BootstrapServers))
        {
            await network.EnsureAllowedAsync(host, port, cancellationToken);
        }

        var config = new ProducerConfig
        {
            BootstrapServers = target.BootstrapServers,
            ClientId = "devecho",
            MessageTimeoutMs = (int)timeout.TotalMilliseconds,
            RequestTimeoutMs = (int)Math.Min(timeout.TotalMilliseconds, 30_000),
            SocketConnectionSetupTimeoutMs = (int)Math.Max(timeout.TotalMilliseconds, 1000),
        };
        switch (target.Security)
        {
            case "ssl":
                config.SecurityProtocol = SecurityProtocol.Ssl;
                break;
            case "saslPlain" or "saslScram256" or "saslScram512":
                config.SecurityProtocol = SecurityProtocol.SaslSsl;
                config.SaslMechanism = target.Security switch
                {
                    "saslScram256" => SaslMechanism.ScramSha256,
                    "saslScram512" => SaslMechanism.ScramSha512,
                    _ => SaslMechanism.Plain,
                };
                config.SaslUsername = target.Username;
                config.SaslPassword = target.Password;
                break;
            default:
                config.SecurityProtocol = SecurityProtocol.Plaintext;
                break;
        }

        var key = string.Join('\n', config.Select(p => $"{p.Key}={p.Value}"));
        var holder = await clients.GetAsync("kafka", key, () => Task.FromResult(new ProducerHolder(
            new ProducerBuilder<string?, byte[]>(config)
                // librdkafka logs every retry; keep that out of the server log unless debugging.
                .SetLogHandler((_, log) => logger.LogDebug("Kafka: {Message}", log.Message))
                .SetErrorHandler((_, error) => logger.LogDebug("Kafka: {Reason}", error.Reason))
                .Build())));

        var kafkaMessage = new Message<string?, byte[]> { Key = string.IsNullOrEmpty(target.Key) ? null : target.Key, Value = message.Body, Headers = [] };
        foreach (var (name, value) in message.Properties)
        {
            kafkaMessage.Headers.Add(name, System.Text.Encoding.UTF8.GetBytes(value));
        }

        try
        {
            var result = await holder.Producer.ProduceAsync(target.Topic, kafkaMessage, cancellationToken);
            return new PublishOutcome(target.Topic, null, new Dictionary<string, object?>
            {
                ["partition"] = result.Partition.Value,
                ["offset"] = result.Offset.Value,
                ["key"] = kafkaMessage.Key,
            });
        }
        catch (ProduceException<string?, byte[]> ex)
        {
            throw new Processing.ProcessorException($"Kafka didn't take the message: {ex.Error.Reason}");
        }
    }

    /// <summary>The host and port of each bootstrap server ("host:9092,host2:9092"); 9092 when no port is given.</summary>
    public static IEnumerable<(string Host, int Port)> Servers(string bootstrapServers)
    {
        foreach (var raw in bootstrapServers.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var server = raw.Contains("://", StringComparison.Ordinal) ? raw[(raw.IndexOf("://", StringComparison.Ordinal) + 3)..] : raw;
            var colon = server.LastIndexOf(':');
            if (colon > 0 && !server.EndsWith(']') && int.TryParse(server[(colon + 1)..], out var port))
            {
                yield return (server[..colon].Trim('[', ']'), port);
            }
            else
            {
                yield return (server.Trim('[', ']'), 9092);
            }
        }
    }

    /// <summary>Sends what's still queued before the producer closes.</summary>
    private sealed class ProducerHolder(IProducer<string?, byte[]> producer) : IDisposable
    {
        public IProducer<string?, byte[]> Producer { get; } = producer;

        public void Dispose()
        {
            Producer.Flush(TimeSpan.FromSeconds(2));
            Producer.Dispose();
        }
    }
}
