namespace DevEcho.Server.Mail;

/// <summary>
/// Settings for the built-in SMTP inbox, bound from "DevEcho:Smtp".
/// In Docker, set them with environment variables such as <c>DevEcho__Smtp__Port=2525</c>.
/// </summary>
public sealed class MailOptions
{
    public const string SectionName = "DevEcho:Smtp";

    /// <summary>Turns the SMTP listener on. The Inbox page and the Send email processor's built-in inbox work either way.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Port the SMTP listener accepts mail on. Any sender, any recipient, no sign-in needed.</summary>
    public int Port { get; set; } = 2525;

    /// <summary>
    /// Offers STARTTLS. It is optional: clients that ask for it upgrade to TLS, clients that don't stay plain.
    /// </summary>
    public bool StartTls { get; set; } = true;

    /// <summary>
    /// Certificate for STARTTLS: a .pfx/.p12 file, or a PEM certificate with <see cref="CertificateKeyPath"/>.
    /// Empty: we generate a self-signed certificate on first start and keep it next to the database (smtp-certificate.pfx).
    /// Relative paths are resolved against the content root.
    /// </summary>
    public string? CertificatePath { get; set; }

    /// <summary>PEM private key for a PEM <see cref="CertificatePath"/>.</summary>
    public string? CertificateKeyPath { get; set; }

    /// <summary>Password for a .pfx certificate, or for an encrypted PEM key.</summary>
    public string? CertificatePassword { get; set; }

    /// <summary>
    /// Host name or IP address apps use to reach us, when it isn't localhost: a Kubernetes LoadBalancer IP, an
    /// ingress name, a server's DNS name. Shown in Connection settings and added to our STARTTLS certificate.
    /// </summary>
    public string? PublicHost { get; set; }

    /// <summary>Port apps connect to, when it differs from <see cref="Port"/> (a LoadBalancer exposing 25 for our 2525, say).</summary>
    public int? PublicPort { get; set; }

    /// <summary>Name we give in the SMTP greeting.</summary>
    public string ServerName { get; set; } = "devecho";

    /// <summary>Largest message we accept, in bytes. Bigger messages are refused with 552.</summary>
    public int MaxMessageSize { get; set; } = 25 * 1024 * 1024;

    /// <summary>How long received mail, and messages flows post to the Inbox, are kept. Zero or negative keeps it forever. Cleanup runs with history cleanup's interval.</summary>
    public TimeSpan Retention { get; set; } = TimeSpan.FromDays(7);

    /// <summary>Most messages we keep. Past it, the oldest are deleted as new mail arrives. Zero or negative: no limit. Messages flows post have a limit of their own, the same size.</summary>
    public int MaxStoredMessages { get; set; } = 10_000;

    /// <summary>Most bytes of mail we keep. Past it, the oldest are deleted as new mail arrives. Zero or negative: no limit. Messages flows post have a limit of their own, the same size.</summary>
    public long MaxStoredBytes { get; set; } = 1024L * 1024 * 1024;
}
