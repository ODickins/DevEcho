using DevEcho.Server.Calls;
using DevEcho.Server.Processing.Processors;

namespace DevEcho.Server.Processing.Validation.Validators;

/// <summary>
/// From and To are required email addresses (Cc optional) when written out; for SMTP: host is a written host name,
/// timeout 1 s–5 min, and a sign-in needs a username and password.
/// </summary>
public sealed class SendEmailValidator : IProcessorValidator
{
    public string Type => SendEmailProcessor.TypeName;

    public void Validate(SettingsScope s, StepContext step)
    {
        s.Check("from", ValueChecks.EmailAddresses);
        s.Check("to", ValueChecks.EmailAddresses);

        s.Check("cc", ValueChecks.EmailAddresses);
        s.Check("bcc", ValueChecks.EmailAddresses);
        s.Check("replyTo", ValueChecks.EmailAddresses);

        if (!s.IsVisible("host"))
        {
            return; // Our Inbox: nothing below is used.
        }

        if (s.Literal("host"))
        {
            s.HostName("host");
        }

        if (s.IsVisible("timeoutMs") && s.Number("timeoutMs") is { } timeout && !s.HasError("timeoutMs") && timeout is < 1000 or > 300_000)
        {
            s.Error("timeoutMs", "Use a timeout between 1000 and 300000 ms. We don't wait any shorter or longer than that.");
        }

        if (s.IsVisible("username"))
        {
            s.Required("username", "Enter the username to sign in with, or turn off Server needs a sign-in.");
            s.Required("password", "Enter the password to sign in with, or turn off Server needs a sign-in.");
            if (!SecretProtector.IsProtected(s.Text("password")))
            {
                s.Template("password");
            }
        }
    }
}
