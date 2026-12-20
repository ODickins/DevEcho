using Azure.Messaging.ServiceBus;
using DevEcho.Server.Calls;
using DevEcho.Server.Processing;

namespace DevEcho.Server.Queues;

/// <summary>Where a Service Bus message goes: a queue or topic, with optional subject (label) and session.</summary>
public sealed record ServiceBusTarget(string ConnectionString, string Entity, string? Subject, string? SessionId);

/// <summary>Sends to an Azure Service Bus queue or topic, including the local Service Bus emulator.</summary>
public sealed class ServiceBusPublisher(QueueClients clients, NetworkRules network)
{
    public async Task<PublishOutcome> PublishAsync(ServiceBusTarget target, OutgoingMessage message, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var properties = ParseConnectionString(target.ConnectionString);
        var endpoint = properties.Endpoint;
        var port = endpoint.IsDefaultPort || endpoint.Port <= 0 ? (target.ConnectionString.Contains("UseDevelopmentEmulator=true", StringComparison.OrdinalIgnoreCase) ? 5672 : 5671) : endpoint.Port;
        await network.EnsureAllowedAsync(endpoint.Host, port, cancellationToken);

        var config = $"{target.ConnectionString}\n{timeout}";
        var client = await clients.GetAsync("servicebus", config, () => Task.FromResult(new ServiceBusClient(target.ConnectionString, new ServiceBusClientOptions
        {
            Identifier = "DevEcho",
            RetryOptions = new ServiceBusRetryOptions { MaxRetries = 0, TryTimeout = timeout },
        })), c => !c.IsClosed);
        var sender = await clients.GetAsync("servicebus-sender", $"{config}\n{target.Entity}",
            () => Task.FromResult(client.CreateSender(target.Entity)), s => !s.IsClosed);

        var sent = new ServiceBusMessage(message.Body)
        {
            MessageId = string.IsNullOrWhiteSpace(message.MessageId) ? Guid.CreateVersion7().ToString() : message.MessageId,
            ContentType = string.IsNullOrWhiteSpace(message.ContentType) ? null : message.ContentType,
            Subject = string.IsNullOrWhiteSpace(target.Subject) ? null : target.Subject,
            SessionId = string.IsNullOrWhiteSpace(target.SessionId) ? null : target.SessionId,
        };
        foreach (var (name, value) in message.Properties)
        {
            sent.ApplicationProperties[name] = value;
        }

        try
        {
            await sender.SendMessageAsync(sent, cancellationToken);
        }
        catch (ServiceBusException ex)
        {
            throw new ProcessorException(ex.Reason == ServiceBusFailureReason.MessagingEntityNotFound
                ? $"Service Bus has no queue or topic called '{target.Entity}'."
                : $"Service Bus didn't take the message ({ex.Reason}): {FirstLine(ex.Message)}");
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new ProcessorException($"Service Bus refused the connection string: {FirstLine(ex.Message)}");
        }

        return new PublishOutcome(target.Entity, sent.MessageId, new Dictionary<string, object?>
        {
            ["subject"] = sent.Subject,
            ["session_id"] = sent.SessionId,
        });
    }

    public static ServiceBusConnectionStringProperties ParseConnectionString(string connectionString)
    {
        try
        {
            return ServiceBusConnectionStringProperties.Parse(connectionString);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            throw new ProcessorException("The Service Bus connection string should look like Endpoint=sb://name.servicebus.windows.net/;SharedAccessKeyName=...;SharedAccessKey=...");
        }
    }

    private static string FirstLine(string text) => text.Split('\n', 2)[0].Trim();
}
