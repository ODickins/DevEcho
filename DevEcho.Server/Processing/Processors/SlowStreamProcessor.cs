using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace DevEcho.Server.Processing.Processors;

public sealed class SlowStreamSettings
{
    public string Template { get; set; } = string.Empty;
    public string? ContentType { get; set; } = "application/json";
    public int ChunkSize { get; set; } = 64;
    public int DelayMs { get; set; } = 200;
    public int FirstByteDelayMs { get; set; }
}

/// <summary>Sends the body in small pieces with pauses between them, to test timeouts and progress on slow networks.</summary>
public sealed class SlowStreamProcessor(ScribanRenderer renderer) : Processor<SlowStreamSettings>
{
    public const string TypeName = "slow-stream";

    public override string Type => TypeName;
    public override string Name => "Slow stream";
    public override string Category => ProcessorCategories.BodyWriter;
    public override string Description => "Trickles the body out in small pieces with pauses, to test client timeouts and progress bars.";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        new("template", "Body template", ProcessorFieldKinds.Template,
            JsonValue.Create("{\n  \"id\": \"{{ guid }}\",\n  \"received\": {{ to_json request.json }}\n}"), "Scriban, like Scriban body."),
        Field.Text("contentType", "Content type", "application/json", "Leave empty to keep the content type set by an earlier processor."),
        Field.Number("chunkSize", "Piece size (bytes)", 64, 1, 1000000),
        Field.Number("delayMs", "Pause between pieces (ms)", 200, 0, 60000),
        Field.Number("firstByteDelayMs", "Wait before the first piece (ms)", 0, 0, 600000, "Headers go out first, then this wait, then the body."),
    ];

    protected override Task ExecuteAsync(ProcessorContext context, SlowStreamSettings settings, CancellationToken cancellationToken)
    {
        var body = renderer.Render(settings.Template, context);
        var size = Math.Clamp(settings.ChunkSize, 1, 1_000_000);
        var pause = TimeSpan.FromMilliseconds(Math.Clamp(settings.DelayMs, 0, 60_000));
        var chunks = new List<ResponseChunk>();
        foreach (var piece in Split(body, size))
        {
            chunks.Add(new ResponseChunk(chunks.Count == 0 ? TimeSpan.FromMilliseconds(Math.Clamp(settings.FirstByteDelayMs, 0, 600_000)) : pause, piece));
        }

        context.Response.SetStreamedBody(chunks);
        if (!string.IsNullOrWhiteSpace(settings.ContentType))
        {
            context.Response.ContentType = settings.ContentType.Trim();
        }

        var total = chunks.Sum(c => c.Delay.TotalMilliseconds);
        context.StepNote = string.Create(CultureInfo.InvariantCulture, $"{chunks.Count} piece(s) of up to {size} bytes over about {total / 1000:0.#} s");
        return Task.CompletedTask;
    }

    /// <summary>Splits text into pieces of at most <paramref name="size"/> UTF-8 bytes without breaking a character.</summary>
    private static IEnumerable<string> Split(string text, int size)
    {
        var builder = new StringBuilder();
        var bytes = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            var length = rune.Utf8SequenceLength;
            if (bytes > 0 && bytes + length > size)
            {
                yield return builder.ToString();
                builder.Clear();
                bytes = 0;
            }

            builder.Append(rune.ToString());
            bytes += length;
        }

        if (builder.Length > 0)
        {
            yield return builder.ToString();
        }
    }
}
