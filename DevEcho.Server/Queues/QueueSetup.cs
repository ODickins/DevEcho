using DevEcho.Server.Processing;
using DevEcho.Server.Processing.Processors;

namespace DevEcho.Server.Queues;

/// <summary>The Publish message step and the broker clients it keeps open.</summary>
public static class QueueSetup
{
    public static IServiceCollection AddQueuePublishing(this IServiceCollection services)
    {
        services.AddSingleton<QueueClients>();
        services.AddSingleton<RabbitMqPublisher>();
        services.AddSingleton<KafkaPublisher>();
        services.AddSingleton<ServiceBusPublisher>();
        services.AddSingleton<SqsPublisher>();
        services.AddSingleton<IProcessor, PublishMessageProcessor>();
        return services;
    }
}
