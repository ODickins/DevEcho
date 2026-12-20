using Amazon;
using Amazon.Runtime;
using Amazon.SQS;
using Amazon.SQS.Model;
using DevEcho.Server.Calls;
using DevEcho.Server.Processing;

namespace DevEcho.Server.Queues;

/// <summary>Where an SQS message goes. ServiceUrl points at LocalStack or ElasticMQ; no access key uses the default AWS sign-in.</summary>
public sealed record SqsTarget(
    string QueueUrl,
    string Region,
    string? ServiceUrl,
    string? AccessKeyId,
    string? SecretAccessKey,
    string? MessageGroupId,
    string? DeduplicationId);

/// <summary>Sends to an Amazon SQS queue (or LocalStack / ElasticMQ). Calls go through <see cref="NetworkRules"/> like webhooks.</summary>
public sealed class SqsPublisher(QueueClients clients, NetworkRules network)
{
    /// <summary>SQS takes at most 10 message attributes.</summary>
    public const int MaxAttributes = 10;

    public async Task<PublishOutcome> PublishAsync(SqsTarget target, OutgoingMessage message, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var config = string.Join('\n', target.Region, target.ServiceUrl, target.AccessKeyId, target.SecretAccessKey, timeout);
        var client = await clients.GetAsync("sqs", config, () =>
        {
            var sqsConfig = new AmazonSQSConfig
            {
                Timeout = timeout,
                MaxErrorRetry = 0,
                HttpClientFactory = new GuardedHttpClientFactory(network),
            };
            if (!string.IsNullOrWhiteSpace(target.ServiceUrl))
            {
                sqsConfig.ServiceURL = target.ServiceUrl;
                sqsConfig.AuthenticationRegion = target.Region;
            }
            else
            {
                sqsConfig.RegionEndpoint = RegionEndpoint.GetBySystemName(target.Region);
            }

            return Task.FromResult(string.IsNullOrWhiteSpace(target.AccessKeyId)
                ? new AmazonSQSClient(sqsConfig)
                : new AmazonSQSClient(new BasicAWSCredentials(target.AccessKeyId, target.SecretAccessKey ?? string.Empty), sqsConfig));
        });

        if (message.Properties.Count > MaxAttributes)
        {
            throw new ProcessorException($"SQS takes at most {MaxAttributes} message attributes; this message has {message.Properties.Count}.");
        }

        var request = new SendMessageRequest
        {
            QueueUrl = target.QueueUrl,
            MessageBody = System.Text.Encoding.UTF8.GetString(message.Body),
            MessageGroupId = string.IsNullOrWhiteSpace(target.MessageGroupId) ? null : target.MessageGroupId,
            MessageDeduplicationId = string.IsNullOrWhiteSpace(target.DeduplicationId) ? null : target.DeduplicationId,
        };
        if (message.Properties.Count > 0)
        {
            request.MessageAttributes = message.Properties
                .GroupBy(p => p.Key)
                .ToDictionary(g => g.Key, g => new MessageAttributeValue { DataType = "String", StringValue = g.Last().Value });
        }

        try
        {
            var response = await client.SendMessageAsync(request, cancellationToken);
            return new PublishOutcome(target.QueueUrl, response.MessageId, new Dictionary<string, object?>
            {
                ["sequence_number"] = response.SequenceNumber,
                ["md5_of_body"] = response.MD5OfMessageBody,
            });
        }
        catch (AmazonSQSException ex)
        {
            throw new ProcessorException($"SQS didn't take the message ({ex.ErrorCode}): {ex.Message}");
        }
        catch (AmazonClientException ex) when (ex.InnerException is BlockedDestinationException blocked)
        {
            throw new ProcessorException(blocked.Message);
        }
        catch (AmazonServiceException ex) when (ex.InnerException is HttpRequestException { InnerException: BlockedDestinationException blocked })
        {
            throw new ProcessorException(blocked.Message);
        }
    }

    /// <summary>Gives the AWS SDK an HttpClient that connects only where <see cref="NetworkRules"/> allows.</summary>
    private sealed class GuardedHttpClientFactory(NetworkRules network) : HttpClientFactory
    {
        public override HttpClient CreateHttpClient(IClientConfig clientConfig) =>
            new(new SocketsHttpHandler { ConnectCallback = network.ConnectCallback, PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
            {
                Timeout = clientConfig.Timeout ?? TimeSpan.FromSeconds(100),
            };
    }
}
