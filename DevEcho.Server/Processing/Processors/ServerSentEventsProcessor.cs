using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace DevEcho.Server.Processing.Processors;

public sealed class SseEventSetting
{
    public string? Event { get; set; }
    public string Data { get; set; } = string.Empty;
    public string? Id { get; set; }
    public int DelayMs { get; set; } = 1000;
}

public sealed class ServerSentEventsSettings
{
    public List<SseEventSetting> Events { get; set; } = [];
    public int Repeat { get; set; } = 1;
    public int? RetryMs { get; set; }
    public string AfterLast { get; set; } = "close";
}

/// <summary>Streams a series of events over time as text/event-stream, for clients that listen to live updates.</summary>
public sealed class ServerSentEventsProcessor(ScribanRenderer renderer) : Processor<ServerSentEventsSettings>
{
    public const string TypeName = "server-sent-events";

    public override string Type => TypeName;
    public override string Name => "Server-sent events";
    public override string Category => ProcessorCategories.BodyWriter;
    public override string Description => "Streams a series of events over time (text/event-stream), for clients that listen to live updates.";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        new ProcessorField("events", "Events", ProcessorFieldKinds.Rows,
            new JsonArray(
                new JsonObject { ["event"] = "status", ["data"] = "{ \"step\": {{ vars.event_number }}, \"status\": \"processing\" }", ["id"] = "", ["delayMs"] = 1000 },
                new JsonObject { ["event"] = "status", ["data"] = "{ \"step\": {{ vars.event_number }}, \"status\": \"done\" }", ["id"] = "", ["delayMs"] = 1000 }),
            "Each event waits its pause, then goes out. Data is Scriban; vars.event_number counts from 1 across repeats, vars.repeat_number counts the rounds. Empty Id uses the event number.",
            Columns:
            [
                Field.ScribanLine("event", "Event name", ""),
                Field.ScribanBlock("data", "Data (Scriban)", ""),
                Field.ScribanLine("id", "Id", ""),
                Field.Number("delayMs", "Pause before (ms)", 1000, 0, 600000),
            ]) with { Required = true },
        Field.Number("repeat", "Send the list", 1, 1, 1000, "How many times to go through the events."),
        new("retryMs", "Reconnect after (ms)", ProcessorFieldKinds.Number, null,
            "Optional. Sent as retry:, telling the browser how long to wait before reconnecting.", Min: 0, Max: 600000),
        Field.Select("afterLast", "After the last event", [
            "close=Close the stream",
            "hold=Keep it open (keep-alive comments every 15 s, up to 10 minutes)",
        ]),
    ];

    protected override Task ExecuteAsync(ProcessorContext context, ServerSentEventsSettings settings, CancellationToken cancellationToken)
    {
        var events = settings.Events.Where(e => !string.IsNullOrWhiteSpace(e.Data) || !string.IsNullOrWhiteSpace(e.Event)).ToList();
        if (events.Count == 0)
        {
            throw new ProcessorException("Add at least one event with some data.");
        }

        var chunks = new List<ResponseChunk>();
        if (settings.RetryMs is > 0)
        {
            chunks.Add(new ResponseChunk(TimeSpan.Zero, $"retry: {settings.RetryMs.Value.ToString(CultureInfo.InvariantCulture)}\n\n"));
        }

        var number = 0;
        var rounds = Math.Clamp(settings.Repeat, 1, 1000);
        for (var round = 1; round <= rounds; round++)
        {
            foreach (var item in events)
            {
                number++;
                context.Variables["event_number"] = number;
                context.Variables["repeat_number"] = round;
                var text = new StringBuilder();
                if (!string.IsNullOrWhiteSpace(item.Event))
                {
                    text.Append("event: ").Append(OneLine(renderer.Render(item.Event, context))).Append('\n');
                }

                var id = string.IsNullOrWhiteSpace(item.Id) ? number.ToString(CultureInfo.InvariantCulture) : OneLine(renderer.Render(item.Id, context));
                text.Append("id: ").Append(id).Append('\n');
                foreach (var line in renderer.Render(item.Data, context).Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
                {
                    text.Append("data: ").Append(line).Append('\n');
                }

                chunks.Add(new ResponseChunk(TimeSpan.FromMilliseconds(Math.Clamp(item.DelayMs, 0, 600_000)), text.Append('\n').ToString()));
            }
        }

        context.Variables.Remove("event_number");
        context.Variables.Remove("repeat_number");
        context.Response.SetStreamedBody(chunks, settings.AfterLast == "hold");
        context.Response.ContentType = "text/event-stream; charset=utf-8";
        context.Response.Headers["Cache-Control"] = "no-cache";
        context.Response.Headers["X-Accel-Buffering"] = "no";
        context.StepNote = string.Create(CultureInfo.InvariantCulture,
            $"{number} event(s) over about {chunks.Sum(c => c.Delay.TotalMilliseconds) / 1000:0.#} s{(settings.AfterLast == "hold" ? ", then held open" : "")}");
        return Task.CompletedTask;
    }

    private static string OneLine(string value) => value.Replace("\r", " ").Replace("\n", " ").Trim();
}
