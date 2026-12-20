using System.Text.Json.Nodes;
using DevEcho.Server.Processing.Processors;

namespace DevEcho.Server.Processing.Validation.Validators;

/// <summary>Status 200–599 (generic range check); header rows; headers we always set ourselves; a written Content-Type must be a content type.</summary>
public sealed class ResponseSetupValidator : IProcessorValidator
{
    /// <summary>Headers the server works out itself and drops from Response setup (see EchoHandler.RestrictedHeaders).</summary>
    private static readonly HashSet<string> Ignored = new(StringComparer.OrdinalIgnoreCase)
    {
        "Content-Length", "Transfer-Encoding", "Connection", "Keep-Alive", "Upgrade",
    };

    public string Type => ResponseSetupProcessor.TypeName;

    public void Validate(SettingsScope s, StepContext step)
    {
        if (s.Node("headers") is not JsonArray rows)
        {
            return;
        }

        for (var i = 0; i < rows.Count; i++)
        {
            if (rows[i] is not JsonObject row)
            {
                continue;
            }

            var path = $"{s.PathOf("headers")}[{i}]";
            var name = SettingsScope.AsText(row["name"])?.Trim() ?? string.Empty;
            var value = SettingsScope.AsText(row["value"])?.Trim() ?? string.Empty;
            if (Ignored.Contains(name))
            {
                s.Errors.TryAdd($"{path}.name", $"We set {name} ourselves, so this header is ignored. Remove it.");
            }
            else if (name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase) && !ValueChecks.IsTemplate(value)
                     && ValueChecks.MediaType(value) is { } problem)
            {
                s.Errors.TryAdd($"{path}.value", problem);
            }
        }
    }
}
