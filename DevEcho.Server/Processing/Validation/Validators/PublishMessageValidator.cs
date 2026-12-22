using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DevEcho.Server.Calls;
using DevEcho.Server.Processing.Processors;
using DevEcho.Server.Queues;

namespace DevEcho.Server.Processing.Validation.Validators;

/// <summary>
/// Per broker, checks what's written out (not templates or stored secrets): the AMQP URI, Kafka servers and topic name,
/// the Service Bus connection string, the SQS queue URL, region and FIFO group. Timeout 1 s–5 min; SQS takes 10 attributes.
/// For our Inbox, the connection settings are hidden and not checked, and an SQS queue can be a plain name.
/// </summary>
public sealed partial class PublishMessageValidator : IProcessorValidator
{
    public string Type => PublishMessageProcessor.TypeName;

    public void Validate(SettingsScope s, StepContext step)
    {
        var toInbox = s.Value("deliverTo") == "inbox";
        switch (s.Value("broker"))
        {
            case QueueBrokers.RabbitMq:
                if (!toInbox && Plain(s, "amqpUri") is { } uri && (!Uri.TryCreate(uri, UriKind.Absolute, out var parsed) || parsed.Scheme is not ("amqp" or "amqps") || parsed.Host.Length == 0))
                {
                    s.Error("amqpUri", "Write it as amqp://user:password@host:5672/vhost, or amqps:// for TLS.");
                }

                MaxLength(s, "exchange", 255);
                MaxLength(s, "routingKey", 255);
                break;

            case QueueBrokers.Kafka:
                if (!toInbox && s.Literal("bootstrapServers"))
                {
                    s.Check("bootstrapServers", v => ValueChecks.SplitList(v).Select(server => ValueChecks.HostName(server, allowPort: true)).FirstOrDefault(p => p is not null));
                }

                if (!s.IsEmpty("topic") && !s.IsTemplate("topic") && !KafkaTopic().IsMatch(s.Value("topic")))
                {
                    s.Error("topic", "Kafka topic names use letters, digits, dots, underscores and dashes, up to 249 characters.");
                }

                break;

            case QueueBrokers.ServiceBus:
                if (!toInbox && Plain(s, "connectionString") is { } connection)
                {
                    try
                    {
                        ServiceBusPublisher.ParseConnectionString(connection);
                    }
                    catch (ProcessorException ex)
                    {
                        s.Error("connectionString", ex.Message);
                    }
                }

                MaxLength(s, "sessionId", 128);
                break;

            case QueueBrokers.Sqs:
                if (!s.IsEmpty("queueUrl") && (!toInbox || s.Value("queueUrl").Contains("://", StringComparison.Ordinal)))
                {
                    CommonRules.TemplatedUrl(s, "queueUrl");
                }

                if (!toInbox && !s.IsEmpty("serviceUrl"))
                {
                    CommonRules.TemplatedUrl(s, "serviceUrl");
                }

                if (!toInbox && !s.IsEmpty("region") && !s.IsTemplate("region") && !AwsRegion().IsMatch(s.Value("region")))
                {
                    s.Error("region", "Write an AWS region code, such as eu-west-2 or us-east-1.");
                }

                if (!toInbox && !s.IsEmpty("accessKeyId") && s.IsEmpty("secretAccessKey"))
                {
                    s.Error("secretAccessKey", "Enter the secret for this access key, or clear the access key ID to use the default AWS sign-in.");
                }

                if (s.Value("queueUrl").EndsWith(".fifo", StringComparison.OrdinalIgnoreCase) && s.IsEmpty("messageGroupId"))
                {
                    s.Error("messageGroupId", "FIFO queues need a message group ID. Use a fixed value, or one per customer such as {{ request.json.customerId }}.");
                }

                if (s.Node("properties") is JsonArray rows && rows.Count > SqsPublisher.MaxAttributes)
                {
                    s.Error("properties", $"SQS takes at most {SqsPublisher.MaxAttributes} message attributes; remove {rows.Count - SqsPublisher.MaxAttributes}.");
                }

                break;
        }

        if (s.IsVisible("contentType"))
        {
            CommonRules.ContentType(s);
        }

        if (!toInbox)
        {
            CommonRules.OutboundTimeout(s, min: 1000);
        }
    }

    /// <summary>A secret as typed: null when it's empty, already stored encrypted, or an {{ env.NAME }} reference.</summary>
    private static string? Plain(SettingsScope s, string key)
    {
        var value = s.Value(key);
        return value.Length == 0 || SecretProtector.IsProtected(value) || SecretProtector.IsEnvironmentReference(value) ? null : value;
    }

    private static void MaxLength(SettingsScope s, string key, int max)
    {
        if (!s.IsTemplate(key) && s.Value(key).Length > max)
        {
            s.Error(key, $"Keep this to {max} characters.");
        }
    }

    [GeneratedRegex("^[a-zA-Z0-9._-]{1,249}$")]
    private static partial Regex KafkaTopic();

    [GeneratedRegex("^[a-z]{2}(-[a-z]+)+-\\d+$")]
    private static partial Regex AwsRegion();
}
