using System.Collections;
using DevEcho.Server.Calls;
using DevEcho.Server.Mail;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;
using Scriban.Runtime;

namespace DevEcho.Server.Processing.Processors;

public sealed class SendEmailSettings
{
    /// <summary>"inbox" stores the message in our own Inbox; "smtp" sends it through an SMTP server. Steps saved before
    /// the inbox existed have no value here and keep sending through their server.</summary>
    public string DeliverTo { get; set; } = "smtp";
    public string Host { get; set; } = "localhost";
    public int Port { get; set; } = 587;
    public string Security { get; set; } = "starttls";
    public bool AllowSelfSigned { get; set; }
    public int TimeoutMs { get; set; } = 10_000;
    public bool Auth { get; set; }
    public string? Username { get; set; }
    public string? Password { get; set; }
    public string From { get; set; } = "DevEcho <devecho@localhost>";
    public string To { get; set; } = string.Empty;
    public string? Cc { get; set; }
    public string? Bcc { get; set; }
    public string? ReplyTo { get; set; }
    public string Subject { get; set; } = string.Empty;
    public string BodyFormat { get; set; } = "text";
    public string Body { get; set; } = string.Empty;
    /// <summary>Scriban that renders a JSON array of attachments: filename, content (base64), type, disposition, content_id.</summary>
    public string? Attachments { get; set; }
    public string? SaveAs { get; set; } = "email";
    public string OnFailure { get; set; } = "continue";
    public bool WaitUntilSent { get; set; } = true;
}

/// <summary>Sends an email through an SMTP server.</summary>
public sealed class SendEmailProcessor(ScribanRenderer renderer, SecretProtector secrets, MailInbox inbox, NetworkRules network, ILogger<SendEmailProcessor> logger)
    : Processor<SendEmailSettings>
{
    public const string TypeName = "send-email";

    public override string Type => TypeName;
    public override string Name => "Send email (SMTP)";
    public override string Category => ProcessorCategories.Calls;
    public override string Description => "Sends a message to our built-in Inbox, or through an SMTP server: host, port, STARTTLS, sign-in.";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        Field.Select("deliverTo", "Deliver to", ["inbox=Our Inbox (built in)", "smtp=An SMTP server"], value: "inbox",
            help: "Our Inbox: the message shows on the Inbox page straight away, nothing leaves this server. An SMTP server: a real server or another catcher."),
        Field.Text("host", "Host", "localhost", visibleWhen: "deliverTo=smtp") with { Required = true },
        Field.Number("port", "Port", 587, 1, 65535, visibleWhen: "deliverTo=smtp"),
        Field.Select("security", "Security", ["none=None", "starttls=STARTTLS", "ssl=SSL/TLS"], value: "starttls",
            help: "None: plain, fine for a local catcher such as our own listener on 2525. STARTTLS: upgrades to TLS, usually 587. SSL/TLS: TLS from the first byte, usually 465.",
            visibleWhen: "deliverTo=smtp"),
        Field.Switch("allowSelfSigned", "Accept self-signed certificates", false, visibleWhen: "deliverTo=smtp"),
        Field.Number("timeoutMs", "Timeout (ms)", 10_000, 1, 600000, visibleWhen: "deliverTo=smtp"),
        Field.Switch("auth", "Server needs a sign-in", false, visibleWhen: "deliverTo=smtp"),
        Field.Text("username", "Username", "", visibleWhen: "deliverTo=smtp&auth=true"),
        new("password", "Password", ProcessorFieldKinds.Password, null,
            "Stored encrypted and never shown again. You can also write {{ env.SMTP_PASSWORD }} to read it from an environment variable.",
            VisibleWhen: "deliverTo=smtp&auth=true"),
        Field.ScribanLine("from", "From", "DevEcho <devecho@localhost>", "Every message field can use Scriban.") with { Required = true },
        Field.ScribanLine("to", "To", "dev-team@localhost", "Separate several addresses with commas.") with { Required = true },
        Field.ScribanLine("cc", "Cc (optional)", ""),
        Field.ScribanLine("bcc", "Bcc (optional)", ""),
        Field.ScribanLine("replyTo", "Reply-to (optional)", ""),
        Field.ScribanLine("subject", "Subject", "Request to {{ request.path }}"),
        Field.Select("bodyFormat", "Body format", ["text=Text", "html=HTML"]),
        Field.Template("body", "Body", "{{ request.method }} {{ request.path }}\n\n{{ request.body }}"),
        Field.Template("attachments", "Attachments (optional)", "",
            "Scriban that renders a JSON array of files, such as {{ request.json.attachments | to_json }}. Each item needs a file name "
            + "(filename or name) and base64 content (content), and can have a type, disposition (attachment or inline) and content_id. "
            + "Names are matched without caring about case or underscores, so SendGrid, Postmark, Resend and Brevo lists work as they are."),
        Field.SaveAs("email", "Later steps read the result as vars.<name>: sent, message_id, to, error."),
        Field.OnFailure(),
        Field.Switch("waitUntilSent", "Wait until sent", true, "Turn off to send in the background without holding up the response."),
    ];

    public sealed record Message(MimeMessage Mime, IReadOnlyList<string> To);

    /// <summary>Renders the message fields over the request.</summary>
    public Message BuildMessage(ProcessorContext context, SendEmailSettings settings)
    {
        var message = new MimeMessage();
        message.From.AddRange(ParseAddresses(renderer.Render(settings.From, context), "From"));
        var to = ParseAddresses(renderer.Render(settings.To, context), "To");
        message.To.AddRange(to);
        if (!string.IsNullOrWhiteSpace(settings.Cc))
        {
            var cc = renderer.Render(settings.Cc, context);
            if (!string.IsNullOrWhiteSpace(cc))
            {
                message.Cc.AddRange(ParseAddresses(cc, "Cc"));
            }
        }

        AddOptional(message.Bcc, settings.Bcc, "Bcc", context);
        AddOptional(message.ReplyTo, settings.ReplyTo, "Reply-to", context);

        message.Subject = renderer.Render(settings.Subject, context).Trim();
        var body = renderer.Render(settings.Body, context);
        var attachments = string.IsNullOrWhiteSpace(settings.Attachments)
            ? []
            : EmailAttachments.Parse(renderer.Render(settings.Attachments, context));
        if (attachments.Count == 0)
        {
            message.Body = new TextPart(settings.BodyFormat == "html" ? "html" : "plain") { Text = body };
        }
        else
        {
            var builder = new BodyBuilder();
            if (settings.BodyFormat == "html")
            {
                builder.HtmlBody = body;
            }
            else
            {
                builder.TextBody = body;
            }

            foreach (var file in attachments)
            {
                var part = file.Inline
                    ? builder.LinkedResources.Add(file.FileName, file.Content, file.ContentType)
                    : builder.Attachments.Add(file.FileName, file.Content, file.ContentType);
                if (file.ContentId is { } contentId)
                {
                    part.ContentId = contentId;
                }
            }

            message.Body = builder.ToMessageBody();
        }

        return new Message(message, to.Select(a => a.ToString()).ToList());
    }

    private void AddOptional(InternetAddressList list, string? template, string field, ProcessorContext context)
    {
        if (string.IsNullOrWhiteSpace(template))
        {
            return;
        }

        var text = renderer.Render(template, context);
        if (!string.IsNullOrWhiteSpace(text))
        {
            list.AddRange(ParseAddresses(text, field));
        }
    }

    /// <summary>True when the step delivers to our own Inbox rather than an SMTP server.</summary>
    public static bool ToInbox(SendEmailSettings settings) => string.Equals(settings.DeliverTo, "inbox", StringComparison.OrdinalIgnoreCase);

    /// <summary>Where the message goes, for step notes: "our Inbox" or "host:port".</summary>
    public static string Destination(SendEmailSettings settings) => ToInbox(settings) ? "our Inbox" : $"{settings.Host}:{settings.Port}";

    /// <summary>Stores the message in our Inbox, or connects, signs in if needed, and sends. Returns the message id.</summary>
    public async Task<string> SendAsync(ProcessorContext context, SendEmailSettings settings, MimeMessage message, CancellationToken cancellationToken)
    {
        // MimeMessage makes a Message-Id when it is built, but the header can be removed; make sure there is one to return.
        var messageId = message.MessageId ??= MimeKit.Utils.MimeUtils.GenerateMessageId();
        if (ToInbox(settings))
        {
            await inbox.SaveAsync(message, TypeName, cancellationToken);
            return messageId;
        }

        using var client = new SmtpClient { Timeout = Math.Clamp(settings.TimeoutMs, 1000, 300_000) };
        if (settings.AllowSelfSigned)
        {
            client.ServerCertificateValidationCallback = (_, _, _, _) => true;
        }

        var options = settings.Security switch
        {
            "none" => SecureSocketOptions.None,
            "ssl" => SecureSocketOptions.SslOnConnect,
            _ => SecureSocketOptions.StartTls,
        };

        // Through NetworkRules, like every other outgoing call: never to cloud metadata or our own ports.
        var host = settings.Host.Trim();
        var socket = await network.ConnectAsync(host, settings.Port, toHttpPortAllowed: false, cancellationToken, allowOwnSmtp: true);
        try
        {
            await client.ConnectAsync(socket, host, settings.Port, options, cancellationToken);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
        if (settings.Auth)
        {
            await client.AuthenticateAsync(settings.Username ?? string.Empty, ResolvePassword(settings.Password), cancellationToken);
        }

        await client.SendAsync(new MailKit.SendRequest(message), cancellationToken);
        await client.DisconnectAsync(true, cancellationToken);
        return messageId;
    }

    /// <summary>
    /// The password: decrypted, or read from one environment variable when it is exactly {{ env.NAME }}. It is never
    /// rendered as a template, so request data can't be mixed in and other variables can't be read alongside it.
    /// </summary>
    private string ResolvePassword(string? password) => secrets.Unprotect(password) ?? string.Empty;

    private static List<MailboxAddress> ParseAddresses(string text, string field)
    {
        var list = new List<MailboxAddress>();
        if (!InternetAddressList.TryParse(text.Trim(), out var parsed) || parsed.Count == 0)
        {
            throw new ProcessorException($"{field} '{text.Trim()}' is not a valid email address list.");
        }

        list.AddRange(parsed.Mailboxes);
        return list;
    }

    protected override async Task ExecuteAsync(ProcessorContext context, SendEmailSettings settings, CancellationToken cancellationToken)
    {
        var built = BuildMessage(context, settings);
        // Our Inbox isn't an outside call, but the template helper runs these steps again and again and must not fill it.
        if ((context.FakeOutsideCalls && !ToInbox(settings)) || context.Mode == RunMode.Preview)
        {
            ProcessorResults.Save(context, settings.SaveAs, Result(true, null, built.To, null, faked: true));
            context.StepNote = $"Faked sending to {string.Join(", ", built.To)} (nothing sent)";
            return;
        }

        if (!settings.WaitUntilSent)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await SendAsync(context, settings, built.Mime, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    logger.LogInformation("Background email to {To} failed: {Error}", string.Join(", ", built.To), ex.Message);
                }
            }, CancellationToken.None);
            ProcessorResults.Save(context, settings.SaveAs, Result(true, built.Mime.MessageId, built.To, null));
            context.StepNote = $"Queued to {Destination(settings)}";
            return;
        }

        try
        {
            var id = await SendAsync(context, settings, built.Mime, cancellationToken);
            ProcessorResults.Save(context, settings.SaveAs, Result(true, id, built.To, null));
            context.StepNote = $"Sent to {string.Join(", ", built.To)} via {Destination(settings)}";
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            var error = ex is ProcessorException ? ex.Message : $"{ex.GetType().Name}: {ex.Message}";
            if (settings.OnFailure == "stop")
            {
                ProcessorResults.StopWith502(context, Name, error);
                return;
            }

            ProcessorResults.Save(context, settings.SaveAs, Result(false, null, built.To, error));
            context.StepNote = $"Failed: {error}";
        }
    }

    private static ScriptObject Result(bool sent, string? id, IReadOnlyList<string> to, string? error, bool faked = false) => new()
    {
        ["sent"] = sent,
        ["message_id"] = id,
        ["to"] = new ScriptArray(to),
        ["error"] = error,
        ["faked"] = faked,
    };
}
