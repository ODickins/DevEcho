namespace Aspire.Hosting;

/// <summary>
/// One of DevEcho's ready-made flow templates, such as <c>DevEchoTemplates.Payments.Stripe.CreatePaymentIntent</c>.
/// Pass it to <see cref="DevEchoBuilderExtensions.WithTemplates(ApplicationModel.IResourceBuilder{ApplicationModel.DevEchoResource}, DevEchoTemplate[])"/>.
/// </summary>
public sealed class DevEchoTemplate
{
    internal DevEchoTemplate(string id, string name, string? description, string method, string path, string json)
    {
        Id = id;
        Name = name;
        Description = description;
        Method = method;
        Path = path;
        Json = json;
    }

    /// <summary>The template's id, its path in DevEcho's seeds/ folder without ".json": "payments/stripe/create-payment-intent".</summary>
    public string Id { get; }

    /// <summary>The flow's name, as the Flows page shows it: "Stripe: create a PaymentIntent".</summary>
    public string Name { get; }

    /// <summary>What the mock checks and answers.</summary>
    public string? Description { get; }

    /// <summary>HTTP method the flow answers, such as POST.</summary>
    public string Method { get; }

    /// <summary>Path the flow answers, such as /v1/payment_intents. Point your client's base URL at DevEcho to use it.</summary>
    public string Path { get; }

    /// <summary>The template file: a JSON array of flows, in the format the Flows page exports and imports.</summary>
    public string Json { get; }

    /// <summary>Finds a template by id ("email/sendgrid"), or returns null.</summary>
    public static DevEchoTemplate? Find(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        var normalized = id.Replace('\\', '/').Trim().Trim('/');
        if (normalized.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized[..^".json".Length];
        }

        return DevEchoTemplates.All.FirstOrDefault(t => string.Equals(t.Id, normalized, StringComparison.OrdinalIgnoreCase));
    }

    /// <inheritdoc />
    public override string ToString() => $"{Id} ({Method} {Path})";
}
