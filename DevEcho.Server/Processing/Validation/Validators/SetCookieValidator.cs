using DevEcho.Server.Processing.Processors;

namespace DevEcho.Server.Processing.Validation.Validators;

/// <summary>Cookie names are tokens and appear once; SameSite=None needs Secure; path starts with /; domain is a host name.</summary>
public sealed class SetCookieValidator : IProcessorValidator
{
    public string Type => SetCookieProcessor.TypeName;
    private const string Separators = "()<>@,;:\\\"/[]?={} \t";

    public void Validate(SettingsScope s, StepContext step)
    {
        foreach (var row in s.Rows("cookies"))
        {
            if (row.IsEmpty("name"))
            {
                if (!row.IsEmpty("value"))
                {
                    row.Error("name", "Give this cookie a name, or remove the row.");
                }

                continue;
            }

            if (row.Literal("name"))
            {
                row.Check("name", value => value.Trim().All(c => c > ' ' && c < 0x7f && !Separators.Contains(c))
                    ? null
                    : "Cookie names can't have spaces or any of ()<>@,;:\\\"/[]?={}.");
            }
        }

        s.UniqueInRows("cookies", "name", name => $"{name} is already set in an earlier row.");
        if (s.Value("sameSite") == "none" && !s.Bool("secure"))
        {
            s.Error("secure", "Browsers drop SameSite=None cookies that aren't Secure. Switch Secure on, or pick another SameSite.");
        }

        if (s.Literal("path"))
        {
            s.Check("path", value => value.Trim().StartsWith('/') && !value.Contains(';') ? null : "Start the path with /, e.g. / or /account.");
        }

        if (s.Literal("domain"))
        {
            s.Check("domain", value => ValueChecks.HostName(value.Trim().TrimStart('.')));
        }
    }
}
