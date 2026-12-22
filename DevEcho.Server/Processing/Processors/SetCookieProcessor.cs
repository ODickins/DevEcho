using System.Text.Json.Nodes;
using Microsoft.Net.Http.Headers;

namespace DevEcho.Server.Processing.Processors;

public sealed class CookieRowSetting
{
    public string Action { get; set; } = "set";
    public string Name { get; set; } = string.Empty;
    public string? Value { get; set; }
    public int? MaxAgeSeconds { get; set; }
}

public sealed class SetCookieSettings
{
    public List<CookieRowSetting> Cookies { get; set; } = [];
    public string? Path { get; set; } = "/";
    public string? Domain { get; set; }
    public bool HttpOnly { get; set; } = true;
    public bool Secure { get; set; }
    public string SameSite { get; set; } = "lax";
}

/// <summary>Sets or deletes cookies on the response, with expiry and flags.</summary>
public sealed class SetCookieProcessor(ScribanRenderer renderer, TimeProvider time) : Processor<SetCookieSettings>
{
    public const string TypeName = "set-cookie";

    public override string Type => TypeName;
    public override string Name => "Set cookie";
    public override string Category => ProcessorCategories.Response;
    public override string Description => "Sets or deletes cookies (session cookies, expiry, HttpOnly, Secure, SameSite).";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        new ProcessorField("cookies", "Cookies", ProcessorFieldKinds.Rows,
            new JsonArray(new JsonObject { ["action"] = "set", ["name"] = "session", ["value"] = "{{ guid }}", ["maxAgeSeconds"] = 0 }),
            "Values are Scriban; characters a cookie can't hold are URL-encoded. Max age 0 makes a session cookie, which goes when the browser closes.",
            Columns:
            [
                Field.Select("action", "Action", ["set=Set", "delete=Delete"]),
                Field.Text("name", "Name", ""),
                Field.ScribanLine("value", "Value (Scriban)", ""),
                Field.Number("maxAgeSeconds", "Max age (s)", 0, 0, 315_360_000),
            ]) with { Required = true },
        Field.Text("path", "Path", "/", "Empty leaves it out, so the browser uses the request's folder."),
        Field.Text("domain", "Domain", "", "Empty: only the host that sent it."),
        Field.Select("sameSite", "SameSite", ["lax=Lax", "strict=Strict", "none=None (needs Secure)", "unset=Leave out"]),
        Field.Switch("httpOnly", "HttpOnly", true, "Scripts in the page can't read it."),
        Field.Switch("secure", "Secure", false, "Only sent over HTTPS."),
    ];

    protected override Task ExecuteAsync(ProcessorContext context, SetCookieSettings settings, CancellationToken cancellationToken)
    {
        var notes = new List<string>();
        foreach (var row in settings.Cookies)
        {
            var name = row.Name.Trim();
            if (name.Length == 0)
            {
                continue;
            }

            var delete = row.Action == "delete";
            var value = delete ? string.Empty : renderer.Render(row.Value ?? string.Empty, context);
            var cookie = new SetCookieHeaderValue(name, Encode(value))
            {
                Path = string.IsNullOrWhiteSpace(settings.Path) ? null : settings.Path.Trim(),
                Domain = string.IsNullOrWhiteSpace(settings.Domain) ? null : settings.Domain.Trim(),
                HttpOnly = settings.HttpOnly,
                Secure = settings.Secure,
                SameSite = settings.SameSite switch
                {
                    "strict" => Microsoft.Net.Http.Headers.SameSiteMode.Strict,
                    "none" => Microsoft.Net.Http.Headers.SameSiteMode.None,
                    "unset" => Microsoft.Net.Http.Headers.SameSiteMode.Unspecified,
                    _ => Microsoft.Net.Http.Headers.SameSiteMode.Lax,
                },
            };

            if (delete)
            {
                cookie.Expires = DateTimeOffset.UnixEpoch;
                cookie.MaxAge = TimeSpan.Zero;
            }
            else if (row.MaxAgeSeconds is > 0 and var seconds)
            {
                cookie.MaxAge = TimeSpan.FromSeconds(seconds);
                cookie.Expires = time.GetUtcNow().AddSeconds(seconds);
            }

            context.Response.Cookies.RemoveAll(c => c.StartsWith(name + "=", StringComparison.Ordinal));
            context.Response.Cookies.Add(cookie.ToString());
            notes.Add(delete ? $"deleted {name}" : $"set {name}");
        }

        context.StepNote = notes.Count == 0 ? "No cookies to set" : string.Join(", ", notes);
        return Task.CompletedTask;
    }

    /// <summary>Cookie values can't hold spaces, quotes, commas, semicolons or backslashes; encode the value when it has any.</summary>
    private static string Encode(string value) =>
        value.Any(c => c <= ' ' || c >= 0x7f || c is '"' or ',' or ';' or '\\') ? Uri.EscapeDataString(value) : value;
}
