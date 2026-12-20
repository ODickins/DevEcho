using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace DevEcho.Server.Mail;

/// <summary>
/// Reports the SMTP listener on {admin}/health/ready. A listener that can't bind its port reports Degraded, not
/// Unhealthy: the mock API still works, so the container shouldn't be taken out of service for it.
/// </summary>
public sealed class SmtpListenerHealthCheck(SmtpListenerStatus status, IOptions<MailOptions> options) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var port = options.Value.Port;
        return Task.FromResult(
            !options.Value.Enabled ? HealthCheckResult.Healthy("SMTP listener is off.")
            : status.Listening ? HealthCheckResult.Healthy($"Listening on port {port}.")
            : new HealthCheckResult(context.Registration.FailureStatus, status.Error ?? $"Not listening on port {port} yet."));
    }
}
