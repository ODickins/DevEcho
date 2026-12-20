namespace DevEcho.Server.Processing.Processors;

public sealed class CorsSettings
{
    public string AllowedOrigins { get; set; } = "*";
    public string AllowedMethods { get; set; } = "GET, POST, PUT, PATCH, DELETE, QUERY";
    public string AllowedHeaders { get; set; } = "*";
    public string? ExposeHeaders { get; set; }
    public bool AllowCredentials { get; set; }
    public int MaxAgeSeconds { get; set; } = 600;
}

/// <summary>Answers CORS preflight requests and adds the CORS headers to responses.</summary>
public sealed class CorsProcessor : Processor<CorsSettings>
{
    public const string TypeName = "cors";

    public override string Type => TypeName;
    public override string Name => "CORS";
    public override string Category => ProcessorCategories.Checks;
    public override string Description => "Answers preflight requests and adds the CORS headers, so browsers can call this mock.";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        Field.Text("allowedOrigins", "Allowed origins", "*", "Comma separated, e.g. http://localhost:3000. * allows any origin."),
        Field.Text("allowedMethods", "Allowed methods", "GET, POST, PUT, PATCH, DELETE, QUERY"),
        Field.Text("allowedHeaders", "Allowed headers", "*", "* allows whatever the browser asks for."),
        Field.Text("exposeHeaders", "Headers the browser may read", "", "Comma separated, e.g. X-Request-Id."),
        Field.Switch("allowCredentials", "Allow cookies and credentials", false),
        Field.Number("maxAgeSeconds", "Cache preflight for (seconds)", 600, 0, 86400),
    ];

    /// <summary>True when the request is a browser's CORS preflight (OPTIONS with Access-Control-Request-Method).</summary>
    public static bool IsPreflight(string method, IReadOnlyDictionary<string, string> headers) =>
        HttpMethods.IsOptions(method) && headers.ContainsKey("access-control-request-method");

    protected override Task ExecuteAsync(ProcessorContext context, CorsSettings settings, CancellationToken cancellationToken)
    {
        var request = context.Request;
        var preflight = IsPreflight(request.Method, request.Headers);
        if (!request.Headers.TryGetValue("origin", out var origin) || string.IsNullOrWhiteSpace(origin))
        {
            context.StepNote = "No Origin header: not a cross-origin request";
            return Task.CompletedTask;
        }

        var origins = Split(settings.AllowedOrigins);
        var anyOrigin = origins.Contains("*");
        if (!anyOrigin && !origins.Contains(origin, StringComparer.OrdinalIgnoreCase))
        {
            context.StepNote = $"Origin {origin} is not allowed; no CORS headers added";
            if (preflight)
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                context.Response.SetBody(null);
                context.Stop($"Preflight from {origin} refused");
            }

            return Task.CompletedTask;
        }

        var headers = context.Response.Headers;
        headers["Access-Control-Allow-Origin"] = anyOrigin && !settings.AllowCredentials ? "*" : origin;
        if (!anyOrigin || settings.AllowCredentials)
        {
            headers["Vary"] = headers.TryGetValue("Vary", out var vary) && !vary.Contains("Origin", StringComparison.OrdinalIgnoreCase) ? vary + ", Origin" : "Origin";
        }

        if (settings.AllowCredentials)
        {
            headers["Access-Control-Allow-Credentials"] = "true";
        }

        if (!string.IsNullOrWhiteSpace(settings.ExposeHeaders))
        {
            headers["Access-Control-Expose-Headers"] = string.Join(", ", Split(settings.ExposeHeaders));
        }

        if (!preflight)
        {
            context.StepNote = $"Added CORS headers for {origin}";
            return Task.CompletedTask;
        }

        var requestedHeaders = request.Headers.GetValueOrDefault("access-control-request-headers");
        var allowedHeaders = Split(settings.AllowedHeaders);
        headers["Access-Control-Allow-Methods"] = string.Join(", ", Split(settings.AllowedMethods));
        if (allowedHeaders.Contains("*"))
        {
            if (!string.IsNullOrWhiteSpace(requestedHeaders))
            {
                headers["Access-Control-Allow-Headers"] = requestedHeaders;
            }
        }
        else if (allowedHeaders.Count > 0)
        {
            headers["Access-Control-Allow-Headers"] = string.Join(", ", allowedHeaders);
        }

        headers["Access-Control-Max-Age"] = Math.Max(0, settings.MaxAgeSeconds).ToString();
        context.Response.StatusCode = StatusCodes.Status204NoContent;
        context.Response.SetBody(null);
        context.Response.ContentType = null;
        context.Stop($"Answered the preflight from {origin}");
        return Task.CompletedTask;
    }

    private static List<string> Split(string? value) =>
        (value ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
}
