using DevEcho.Server.Processing.Grpc;
using DevEcho.Server.Processing.Processors;

namespace DevEcho.Server.Processing;

/// <summary>The protocol, response and extra processors added in round 7, with the services they keep state in.</summary>
public static class MoreProcessorsSetup
{
    public static IServiceCollection AddMoreProcessors(this IServiceCollection services)
    {
        services.AddSingleton<AsyncJobStore>();
        services.AddSingleton<IdempotencyCache>();
        services.AddSingleton<OAuthSigningKey>();
        services.AddSingleton<OAuthGrants>();
        services.AddSingleton<ProtoSchemaCache>();

        services.AddSingleton<IProcessor, StaticBodyProcessor>();
        services.AddSingleton<IProcessor, AsyncJobProcessor>();
        services.AddSingleton<IProcessor, MultipartResponseProcessor>();
        services.AddSingleton<IProcessor, RecordReplayProcessor>();
        services.AddSingleton<IProcessor, IdempotencyKeyProcessor>();
        services.AddSingleton<IProcessor, WeightedRandomProcessor>();
        services.AddSingleton<IProcessor, GraphQlProcessor>();
        services.AddSingleton<IProcessor, SoapXmlProcessor>();
        services.AddSingleton<IProcessor, WebSocketProcessor>();
        services.AddSingleton<IProcessor, GrpcProcessor>();
        services.AddSingleton<IProcessor, OAuthServerProcessor>();
        services.AddSingleton<IProcessor, SetCookieProcessor>();
        services.AddSingleton<IProcessor, CompressProcessor>();
        services.AddSingleton<IProcessor, TransformJsonProcessor>();
        services.AddSingleton<IProcessor, LogProcessor>();
        services.AddSingleton<IProcessor, WebhookSignatureProcessor>();
        services.AddSingleton<IProcessor, LatencyProfileProcessor>();
        services.AddSingleton<IProcessor, ColdStartProcessor>();
        services.AddSingleton<IProcessor, LoadLatencyProcessor>();
        services.AddSingleton<IProcessor, TimeWindowProcessor>();
        services.AddSingleton<IProcessor, FreezeClockProcessor>();
        services.AddSingleton<IProcessor, CheckResponseProcessor>();
        services.AddSingleton<IProcessor, CallFlowProcessor>();
        services.AddSingleton<IProcessor, NoteProcessor>();
        services.AddSingleton<IProcessor, BreakpointProcessor>();
        services.AddSingleton<IProcessor, TagRequestProcessor>();
        services.AddSingleton<IProcessor, SnapshotProcessor>();
        services.AddSingleton<IProcessor, TodoProcessor>();
        services.AddSingleton<IProcessor, LinkProcessor>();
        services.AddSingleton<IProcessor, SectionProcessor>();
        return services;
    }
}
