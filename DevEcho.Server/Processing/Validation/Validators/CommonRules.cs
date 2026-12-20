namespace DevEcho.Server.Processing.Validation.Validators;

/// <summary>Rules several processors share.</summary>
internal static class CommonRules
{
    /// <summary>Waits are capped at 5 minutes when they run (Delay, Callback later), so a longer one would quietly be cut short.</summary>
    public const int MaxWaitMs = 300_000;

    /// <summary>Outbound calls clamp their timeout to 100 ms – 5 minutes; outside that the number you typed isn't what's used.</summary>
    public static void OutboundTimeout(SettingsScope s, string key = "timeoutMs", int min = 100, int max = 300_000)
    {
        if (s.IsVisible(key) && s.Number(key) is { } ms && !s.HasError(key) && (ms < min || ms > max))
        {
            s.Error(key, $"Use a timeout between {min} and {max} ms (5 minutes). We don't wait any shorter or longer than that.");
        }
    }

    /// <summary>A URL that's either a template (compile-checked already) or a full http(s) URL.</summary>
    public static void TemplatedUrl(SettingsScope s, string key = "url")
    {
        if (s.Value(key) is "https://" or "http://")
        {
            s.Error(key, "Finish the URL, e.g. https://api.example.com/hooks.");
            return;
        }

        s.HttpUrl(key);
    }

    /// <summary>A content type used exactly as written.</summary>
    public static void ContentType(SettingsScope s, string key = "contentType") => s.MediaType(key);
}
