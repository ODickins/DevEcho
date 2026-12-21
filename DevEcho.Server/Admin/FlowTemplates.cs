using System.Text.Json;

namespace DevEcho.Server.Admin;

/// <summary>One ready-made flow file, e.g. id "email/sendgrid" for seeds/email/sendgrid.json.</summary>
public sealed record FlowTemplateFile(string Id, string FilePath);

/// <summary>
/// The flow template library: a folder of ready-made flows (one flow per file, in the Export format, grouped in
/// folders by kind of service). "New from template" on the Flows page lists them and creates a flow from one.
/// </summary>
public static class FlowTemplates
{
    private static readonly Dictionary<string, string> CategoryLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ai"] = "AI",
        ["chat"] = "Chat webhooks",
        ["cloud"] = "Storage and cloud",
        ["crm"] = "CRM and support",
        ["devtools"] = "Developer tools",
        ["email"] = "Email",
        ["geo"] = "Address and maps",
        ["identity"] = "Identity",
        ["other"] = "Other",
        ["payments"] = "Payments",
        ["push"] = "Push notifications",
        ["sms"] = "SMS",
        ["soap"] = "SOAP services",
        ["uk"] = "UK services",
    };

    /// <summary>Every *.json file under the folder, by id (path relative to the folder, "/" separated, no extension), sorted.</summary>
    public static IReadOnlyList<FlowTemplateFile> List(string folder)
    {
        if (!Directory.Exists(folder))
        {
            return [];
        }

        return Directory.EnumerateFiles(folder, "*.json", SearchOption.AllDirectories)
            .Select(file => new FlowTemplateFile(IdFor(folder, file), file))
            .OrderBy(entry => entry.Id, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>The file for an id, or null when there's none. Ids come from <see cref="List"/>, so "../" can't escape the folder.</summary>
    public static FlowTemplateFile? Find(string folder, string? id) =>
        string.IsNullOrWhiteSpace(id) ? null : List(folder).FirstOrDefault(t => string.Equals(t.Id, id.Trim().Trim('/'), StringComparison.Ordinal));

    /// <summary>"payments/stripe/create-payment-intent" is in category "payments" and service "stripe".</summary>
    public static (string Category, string CategoryLabel, string Service) Describe(string id)
    {
        var parts = id.Split('/');
        var category = parts.Length > 1 ? parts[0] : "other";
        var service = parts.Length > 2 ? parts[1] : parts[^1];
        return (category, CategoryLabels.TryGetValue(category, out var label) ? label : Title(category), service);
    }

    /// <summary>Reads a template file: a JSON array holding one flow (what Export makes and Import takes). A bare flow object is accepted too.</summary>
    public static async Task<List<FlowInput>> ReadAsync(string file, JsonSerializerOptions options, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(file);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        return document.RootElement.ValueKind == JsonValueKind.Object
            ? [document.RootElement.Deserialize<FlowInput>(options)!]
            : document.RootElement.Deserialize<List<FlowInput>>(options) ?? [];
    }

    private static string Title(string value) =>
        value.Length == 0 ? value : char.ToUpperInvariant(value[0]) + value[1..].Replace('-', ' ');

    private static string IdFor(string folder, string file)
    {
        var relative = Path.GetRelativePath(folder, file).Replace('\\', '/');
        return relative[..^Path.GetExtension(relative).Length];
    }
}
