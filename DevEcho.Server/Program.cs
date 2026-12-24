using DevEcho.Server;
using DevEcho.Server.Admin;
using DevEcho.Server.Calls;
using DevEcho.Server.Debugging;
using DevEcho.Server.State;
using Microsoft.AspNetCore.DataProtection;
using DevEcho.Server.Data;
using DevEcho.Server.Echo;
using DevEcho.Server.Flows;
using DevEcho.Server.Health;
using DevEcho.Server.History;
using DevEcho.Server.Hosting;
using DevEcho.Server.Identity;
using DevEcho.Server.Mail;
using DevEcho.Server.Processing;
using DevEcho.Server.Processing.Processors;
using DevEcho.Server.Telemetry;
using DevEcho.Server.Traffic;
using DevEcho.Server.Queues;
using DevEcho.Server.Processing.Validation;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

// Docker HEALTHCHECK: "dotnet DevEcho.Server.dll --healthcheck" asks the running server's ready probe and exits 0 or 1.
if (args.Contains("--healthcheck"))
{
    // This short-lived process inherits the container's OpenTelemetry settings; its one call isn't worth a trace.
    AppContext.SetSwitch("System.Net.Http.EnableActivityPropagation", false);
    return await HealthEndpoints.CheckRunningServerAsync();
}

// Patterns come from flows, imported specs and schemas. One that backtracks for ages must not hold a request forever.
// This covers every regex without a time limit of its own, also those inside libraries, and has to be set before the first.
AppContext.SetData("REGEX_DEFAULT_MATCH_TIMEOUT", TimeSpan.FromSeconds(2));

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddOptions<DevEchoOptions>()
    .Bind(builder.Configuration.GetSection(DevEchoOptions.SectionName))
    .Validate(o => o.HistoryCleanupInterval > TimeSpan.Zero, "DevEcho:HistoryCleanupInterval must be positive.");

// Storage: SQLite through EF Core. The database path is read from options when the context is created.
builder.Services.AddDbContextFactory<DevEchoDbContext>((services, db) =>
{
    var options = services.GetRequiredService<IOptions<DevEchoOptions>>().Value;
    var environment = services.GetRequiredService<IHostEnvironment>();
    var connection = new SqliteConnectionStringBuilder
    {
        DataSource = options.ResolveDatabasePath(environment.ContentRootPath),
        // How long a command retries while another connection holds SQLite's write lock (history writer,
        // store writer, cleanup and the admin API all write). Microsoft.Data.Sqlite's default, made explicit.
        DefaultTimeout = 30,
    };
    db.UseSqlite(connection.ToString(), sqlite =>
        // Flows load with branches and their processors: two collection levels. One JOINed query repeats
        // each flow and branch row per processor, so split it into one query per level. This is also what
        // silences warning 20504 (MultipleCollectionIncludeWarning).
        sqlite.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery));
});

builder.Services.AddSingleton(TimeProvider.System);

// Flow matching (method + path, then branch conditions) and the processor pipeline. Register new processors here.
builder.Services.AddSingleton<FlowCache>();
builder.Services.AddSingleton<ScribanRenderer>();
builder.Services.AddSingleton<ConditionEvaluator>();
builder.Services.AddSingleton<IProcessor, ScribanBodyProcessor>();
builder.Services.AddSingleton<IProcessor, ResponseSetupProcessor>();
builder.Services.AddSingleton<IProcessor, DelayProcessor>();
builder.Services.AddSingleton<IProcessor, FileDownloadProcessor>();
builder.Services.AddSingleton<IProcessor, ProxyProcessor>();
builder.Services.AddSingleton<IProcessor, WebhookProcessor>();
builder.Services.AddSingleton<IProcessor, CallbackLaterProcessor>();
builder.Services.AddSingleton<SendEmailProcessor>();
builder.Services.AddSingleton<IProcessor>(services => services.GetRequiredService<SendEmailProcessor>());
builder.Services.AddSingleton<IProcessor, ValidateRequestProcessor>();
builder.Services.AddSingleton<IProcessor, FaultInjectionProcessor>();
builder.Services.AddSingleton<IProcessor, StoreProcessor>();
builder.Services.AddSingleton<IProcessor, StoreTransactionProcessor>();
builder.Services.AddSingleton<IProcessor, SetVariablesProcessor>();
builder.Services.AddSingleton<IProcessor, RateLimitProcessor>();
builder.Services.AddSingleton<IProcessor, SequenceProcessor>();
builder.Services.AddSingleton<IProcessor, FakeDataProcessor>();
builder.Services.AddSingleton<IProcessor, AuthCheckProcessor>();
builder.Services.AddSingleton<IProcessor, IdentityCheckProcessor>();
builder.Services.AddSingleton<IProcessor, CorsProcessor>();
builder.Services.AddSingleton<IProcessor, StaticFileProcessor>();
builder.Services.AddSingleton<IProcessor, PaginateProcessor>();
builder.Services.AddSingleton<IProcessor, IssueTokenProcessor>();
builder.Services.AddSingleton<IProcessor, VerifySignatureProcessor>();
builder.Services.AddSingleton<IProcessor, SlowStreamProcessor>();
builder.Services.AddSingleton<IProcessor, ServerSentEventsProcessor>();
builder.Services.AddSingleton<IProcessor, ConditionalResponseProcessor>();
builder.Services.AddSingleton<IProcessor, RedirectProcessor>();
builder.Services.AddSingleton<IProcessor, CaptureUploadProcessor>();
builder.Services.AddSingleton<IProcessor, ExpectationsProcessor>();
builder.Services.AddSingleton<DevEcho.Server.Expectations.ExpectationLog>();
builder.Services.AddMoreProcessors();
builder.Services.AddQueuePublishing();
builder.Services.AddSingleton<ProcessorRegistry>();
// Save-time checks: each processor type has an IProcessorValidator next to the generic field checks (Processing/Validation).
builder.Services.AddProcessorValidation();
builder.Services.AddSingleton<FlowRunner>();
builder.Services.AddSingleton<FlowCalls>();
builder.Services.AddSingleton<EchoHandler>();

// Calls to other systems, uploads, the Stateful store and the debugger.
// Outgoing calls never reach cloud metadata or DevEcho's own admin path (NetworkRules), and never follow redirects:
// a Proxy step hands redirects back to its caller, and a Webhook shows what the other side answered.
builder.Services.AddSingleton<NetworkRules>();
builder.Services.AddTransient<AdminPathGuardHandler>();
builder.Services.AddHttpClient(OutboundHttp.ClientName, client => client.MaxResponseContentBufferSize = OutboundHttp.MaxResponseBytes)
    .ConfigurePrimaryHttpMessageHandler(services => new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        ConnectCallback = services.GetRequiredService<NetworkRules>().ConnectCallback,
    })
    .AddHttpMessageHandler<AdminPathGuardHandler>();
// The same for URLs that hold a secret. Without a propagator HttpClient makes no trace span, which would carry the URL.
builder.Services.AddHttpClient(OutboundHttp.QuietClientName, client => client.MaxResponseContentBufferSize = OutboundHttp.MaxResponseBytes)
    .ConfigurePrimaryHttpMessageHandler(services => new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        ConnectCallback = services.GetRequiredService<NetworkRules>().ConnectCallback,
        ActivityHeadersPropagator = null,
    })
    .AddHttpMessageHandler<AdminPathGuardHandler>()
    .RemoveAllLoggers();
builder.Services.AddSingleton<CallbackService>();
builder.Services.AddSingleton<ProxyRecorder>();
builder.Services.AddSingleton<FileStore>();
builder.Services.AddSingleton<SecretProtector>();
builder.Services.AddSingleton<FlowComparer>();
builder.Services.AddSingleton<FlowVersions>();
builder.Services.AddSingleton<StateStore>();
builder.Services.AddHostedService<StateStoreWriterService>();
builder.Services.AddSingleton<DebugSessions>();

// Keys that encrypt stored secrets (SMTP passwords) live next to the database, so they survive restarts.
builder.Services.AddDataProtection()
    .SetApplicationName("DevEcho")
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(
        Path.GetDirectoryName(builder.Configuration.GetSection(DevEchoOptions.SectionName).Get<DevEchoOptions>() is { } o
            ? o.ResolveDatabasePath(builder.Environment.ContentRootPath)
            : Path.Combine(builder.Environment.ContentRootPath, "data", "devecho.db"))!,
        "keys")));

// Flow history: written in the background, expired entries removed by a periodic worker.
builder.Services.AddSingleton<HistoryQueue>();
builder.Services.AddSingleton<HistoryCleaner>();
builder.Services.AddHostedService<HistoryWriterService>();
builder.Services.AddHostedService<HistoryCleanupService>();
builder.Services.AddDevEchoHealthChecks();

// Flows seeded from DevEcho__SeedFile at startup (same format as Export).
builder.Services.AddSingleton<SeedStatus>();

// SMTP inbox: a second port that accepts any mail, shown on the Inbox page.
builder.Services.AddMailInbox(builder.Configuration);

// Mock identity providers (Entra ID, Auth0, Keycloak, SAML ...) with a user picker instead of passwords.
builder.Services.AddIdentityProviders();

// Debugging HTTP proxy: a third port apps send their outgoing calls through, shown on the Traffic page.
builder.Services.AddTrafficProxy(builder.Configuration);

// Behind a reverse proxy that terminates TLS: X-Forwarded-Proto/Host/For (DevEcho:ForwardedHeaders, off by default).
builder.Services.AddDevEchoForwardedHeaders();

builder.Services.AddCors(cors => cors.AddPolicy(AdminApi.CorsPolicy, policy =>
{
    var origins = builder.Configuration.GetSection($"{DevEchoOptions.SectionName}:{nameof(DevEchoOptions.CorsOrigins)}").Get<string[]>() ?? [];
    if (origins.Contains("*"))
    {
        // Any website the developer visits could then read and change everything DevEcho holds.
        Console.Error.WriteLine("warning: DevEcho:CorsOrigins contains \"*\", so any website can use the admin API. List the origins you need instead.");
        policy.AllowAnyOrigin();
    }
    else
    {
        policy.WithOrigins(origins);
    }

    policy.AllowAnyHeader().AllowAnyMethod();
}));

var app = builder.Build();

// Migrations, store load and seeding: one "startup" trace instead of dozens of loose database spans.
using (DevEchoTelemetry.StartRoot("startup"))
{
    await app.Services.InitializeDatabaseAsync();
    await app.Services.GetRequiredService<StateStore>().LoadAsync(
        app.Services.GetRequiredService<IDbContextFactory<DevEchoDbContext>>(), CancellationToken.None);
    await using (var scope = app.Services.CreateAsyncScope())
    {
        await app.Services.GetRequiredService<FlowVersions>().RemoveWhenOffAsync(scope.ServiceProvider.GetRequiredService<DevEchoDbContext>(), CancellationToken.None);
    }

    await app.Services.SeedFlowsAsync();
    await app.Services.InitializeIdentityAsync();
}

var settings = app.Services.GetRequiredService<IOptions<DevEchoOptions>>().Value;
var adminPath = settings.NormalizedAdminPath;

// First, so everything after sees the scheme, host name and client address the caller used, not the proxy's.
app.UseDevEchoForwardedHeaders(settings);

// Traces: spans for flows, steps, mail and the proxy, picked up by OpenTelemetry auto-instrumentation when it is injected.
app.UseDevEchoTracing(settings);

// Only known host names, and no cross-site changes, under the admin path (DNS rebinding and CSRF protection).
app.UseAdminGuard(settings);

// The web UI, its assets and the admin API all live under the admin path.
app.UseAdminUi(settings);

// CORS only applies to the admin API; mock responses are left exactly as the flows define them.
app.UseWhen(
    context => context.Request.Path.StartsWithSegments(adminPath + "/api"),
    admin => admin.UseCors(AdminApi.CorsPolicy));
app.MapAdminApi(settings);
app.MapDevEchoHealthChecks(adminPath);
app.MapMailInbox(settings);
app.MapTrafficProxy(settings);
app.MapIdentityProviders(settings);

// Everything else is a mock request. WebSocket steps need the upgrade support switched on.
app.UseWebSockets();
app.MapFallback("{**path}", (HttpContext context, EchoHandler handler) => handler.HandleAsync(context));

app.Logger.LogInformation("DevEcho admin UI at {AdminPath}/ (API at {AdminPath}/api)", adminPath, adminPath);
await app.RunAsync();
return 0;

public partial class Program;
