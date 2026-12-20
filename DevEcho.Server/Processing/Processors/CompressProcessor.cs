using System.IO.Compression;

namespace DevEcho.Server.Processing.Processors;

public sealed class CompressSettings
{
    public string Algorithm { get; set; } = "auto";
    public bool OnlyWhenAccepted { get; set; } = true;
    public int MinBytes { get; set; } = 0;
    public string Level { get; set; } = "optimal";
}

/// <summary>Compresses the body with gzip, Brotli or deflate, to test how a client decompresses.</summary>
public sealed class CompressProcessor : Processor<CompressSettings>
{
    public const string TypeName = "compress";

    public override string Type => TypeName;
    public override string Name => "Compress";
    public override string Category => ProcessorCategories.Response;
    public override string Description => "Compresses the body with gzip, Brotli or deflate and sets Content-Encoding. Put it after the body writer.";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        Field.Select("algorithm", "Encoding", ["auto=Best the caller accepts (br, gzip, deflate)", "gzip=gzip", "br=Brotli (br)", "deflate=deflate"]),
        Field.Switch("onlyWhenAccepted", "Only when the caller accepts it", true,
            "On: we check Accept-Encoding and send the body as it is when the encoding isn't listed. Off: always compress, to test a client that doesn't ask."),
        Field.Number("minBytes", "Smallest body to compress (bytes)", 0, 0, 10_000_000),
        Field.Select("level", "Level", ["optimal=Balanced", "fastest=Fastest", "smallest=Smallest"]),
    ];

    protected override Task ExecuteAsync(ProcessorContext context, CompressSettings settings, CancellationToken cancellationToken)
    {
        var response = context.Response;
        if (response.Chunks is not null)
        {
            context.StepNote = "Left as it is: streamed bodies aren't compressed";
            return Task.CompletedTask;
        }

        if (response.Headers.ContainsKey("Content-Encoding"))
        {
            context.StepNote = "Left as it is: the body already has a Content-Encoding";
            return Task.CompletedTask;
        }

        var body = response.GetBodyBytes();
        if (body.Length == 0 || body.Length < settings.MinBytes)
        {
            context.StepNote = body.Length == 0 ? "Nothing to compress" : $"Left as it is: {body.Length} bytes is below {settings.MinBytes}";
            return Task.CompletedTask;
        }

        var accepted = Accepted(context.Request.Headers.GetValueOrDefault("accept-encoding"));
        var encoding = settings.Algorithm switch
        {
            "gzip" or "br" or "deflate" => settings.Algorithm,
            _ => new[] { "br", "gzip", "deflate" }.FirstOrDefault(accepted.Contains) ?? (settings.OnlyWhenAccepted ? null : "gzip"),
        };

        AddVary(response);
        if (encoding is null || (settings.OnlyWhenAccepted && !accepted.Contains(encoding)))
        {
            context.StepNote = $"Left as it is: the caller doesn't accept {encoding ?? "br, gzip or deflate"}";
            return Task.CompletedTask;
        }

        var level = settings.Level switch
        {
            "fastest" => CompressionLevel.Fastest,
            "smallest" => CompressionLevel.SmallestSize,
            _ => CompressionLevel.Optimal,
        };
        var compressed = Compress(body, encoding, level);
        response.Chunks = null;
        response.BodyBytes = compressed;
        response.Body = null;
        response.Headers["Content-Encoding"] = encoding;
        context.StepNote = $"{encoding}: {body.Length:N0} → {compressed.Length:N0} bytes";
        return Task.CompletedTask;
    }

    public static byte[] Compress(byte[] body, string encoding, CompressionLevel level = CompressionLevel.Optimal)
    {
        using var output = new MemoryStream();
        using (Stream stream = encoding switch
        {
            "br" => new BrotliStream(output, level, leaveOpen: true),
            "deflate" => new ZLibStream(output, level, leaveOpen: true),
            _ => new GZipStream(output, level, leaveOpen: true),
        })
        {
            stream.Write(body);
        }

        return output.ToArray();
    }

    /// <summary>The encodings an Accept-Encoding header allows (q=0 excluded; * allows all three).</summary>
    private static HashSet<string> Accepted(string? header)
    {
        var accepted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in (header ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var pieces = part.Split(';', StringSplitOptions.TrimEntries);
            if (pieces.Skip(1).Any(p => p.Replace(" ", "") is "q=0" or "q=0.0" or "q=0.00" or "q=0.000"))
            {
                continue;
            }

            if (pieces[0] == "*")
            {
                accepted.UnionWith(["br", "gzip", "deflate"]);
            }
            else
            {
                accepted.Add(pieces[0].ToLowerInvariant());
            }
        }

        return accepted;
    }

    private static void AddVary(ResponseData response)
    {
        if (!response.Headers.TryGetValue("Vary", out var vary) || string.IsNullOrWhiteSpace(vary))
        {
            response.Headers["Vary"] = "Accept-Encoding";
        }
        else if (!vary.Contains("Accept-Encoding", StringComparison.OrdinalIgnoreCase))
        {
            response.Headers["Vary"] = vary + ", Accept-Encoding";
        }
    }
}
