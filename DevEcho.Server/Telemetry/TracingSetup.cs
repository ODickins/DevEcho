using System.Diagnostics;

namespace DevEcho.Server.Telemetry;

/// <summary>Request-level tracing glue. See <see cref="DevEchoTelemetry"/> for how traces get out of the process.</summary>
public static class TracingSetup
{
    /// <summary>Call first, before any other middleware.</summary>
    public static WebApplication UseDevEchoTracing(this WebApplication app, DevEchoOptions settings)
    {
        // MailKit traces the Send email step's SMTP calls once it is told to.
        global::MailKit.Telemetry.SmtpClient.Configure();

        // Kubernetes asks the health endpoints every few seconds. Those requests (and their database checks) stay out of
        // traces, or they would bury the requests that matter. Everything else under the admin path is traced as usual.
        var healthPath = settings.NormalizedAdminPath + "/health";
        app.Use((context, next) =>
        {
            if (context.Request.Path.StartsWithSegments(healthPath))
            {
                DevEchoTelemetry.DontRecord(Activity.Current);
            }

            return next(context);
        });

        return app;
    }
}
