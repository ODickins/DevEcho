using System.Text.Json.Nodes;
using Scriban.Runtime;

namespace DevEcho.Server.Processing.Processors;

public sealed class WeightedOutcomeSetting
{
    public double Weight { get; set; } = 1;
    public string Outcome { get; set; } = "continue";
    public int? Status { get; set; }
    public int? DelayMs { get; set; }
    public string? Body { get; set; }
}

public sealed class WeightedRandomSettings
{
    public List<WeightedOutcomeSetting> Outcomes { get; set; } = [];
    public string SaveAs { get; set; } = "pick";
}

/// <summary>Picks what happens next by percentage, e.g. 90% carry on and 10% a 503, to mock a flaky upstream.</summary>
public sealed class WeightedRandomProcessor(ScribanRenderer renderer) : Processor<WeightedRandomSettings>
{
    public const string TypeName = "weighted-random";

    public override string Type => TypeName;
    public override string Name => "Weighted random";
    public override string Category => ProcessorCategories.Checks;
    public override string Description => "Picks what happens next by weight, e.g. 90% carry on and 10% a 503 or a timeout, to mock a flaky upstream.";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        new ProcessorField("outcomes", "Outcomes", ProcessorFieldKinds.Rows,
            new JsonArray(
                new JsonObject { ["weight"] = 90, ["outcome"] = "continue", ["status"] = 503, ["delayMs"] = 0, ["body"] = "" },
                new JsonObject { ["weight"] = 10, ["outcome"] = "respond", ["status"] = 503, ["delayMs"] = 0, ["body"] = "{ \"errorMessage\": \"Service unavailable\" }" }),
            "Each request picks one row; a row's chance is its weight out of the total. Status and Body are used by \"Answer with\", Wait by \"Wait, then carry on\". Bodies are Scriban.",
            Columns:
            [
                Field.Number("weight", "Weight", 1, 0, 1_000_000),
                Field.Select("outcome", "Then", [
                    "continue=Carry on", "respond=Answer with", "delay=Wait, then carry on", "drop=Drop the connection", "hang=Hang until the caller gives up",
                ]),
                Field.Number("status", "Status", 503, 200, 599),
                Field.Number("delayMs", "Wait (ms)", 0, 0, 300_000),
                Field.ScribanBlock("body", "Body (Scriban)", ""),
            ]) with { Required = true },
        Field.SaveAs("pick", "Later steps read vars.<name>.row (from 1), vars.<name>.outcome and vars.<name>.roll (0-100)."),
    ];

    protected override async Task ExecuteAsync(ProcessorContext context, WeightedRandomSettings settings, CancellationToken cancellationToken)
    {
        var rows = settings.Outcomes.Where(o => o.Weight > 0).ToList();
        var total = rows.Sum(o => o.Weight);
        if (rows.Count == 0 || total <= 0)
        {
            throw new ProcessorException("Give at least one outcome a weight above 0.");
        }

        var roll = Random.Shared.NextDouble() * total;
        var picked = rows[^1];
        var running = 0.0;
        foreach (var row in rows)
        {
            running += row.Weight;
            if (roll < running)
            {
                picked = row;
                break;
            }
        }

        var index = settings.Outcomes.IndexOf(picked) + 1;
        var chance = Math.Round(picked.Weight / total * 100, 1);
        ProcessorResults.Save(context, settings.SaveAs, new ScriptObject
        {
            ["row"] = index, ["outcome"] = picked.Outcome, ["roll"] = Math.Round(roll / total * 100, 2), ["chance"] = chance,
        });
        var why = $"Picked row {index} ({chance}% chance)";

        switch (picked.Outcome)
        {
            case "respond":
                context.Response.StatusCode = picked.Status is >= 200 and <= 599 ? picked.Status.Value : 503;
                var body = renderer.Render(picked.Body ?? string.Empty, context);
                if (body.TrimStart().StartsWith('{') || body.TrimStart().StartsWith('['))
                {
                    context.Response.ContentType = "application/json; charset=utf-8";
                }

                context.Response.SetBody(body);
                context.Stop($"{why}: answered {context.Response.StatusCode}");
                break;
            case "delay":
                var wait = TimeSpan.FromMilliseconds(Math.Clamp(picked.DelayMs ?? 0, 0, 300_000));
                if (context.Mode != RunMode.Preview && wait > TimeSpan.Zero)
                {
                    await Task.Delay(wait, cancellationToken);
                }

                context.StepNote = $"{why}: waited {wait.TotalMilliseconds:0} ms";
                break;
            case "drop":
                context.Response.Fault = ResponseFault.Drop;
                context.Stop($"{why}: dropping the connection");
                break;
            case "hang":
                context.Response.Fault = ResponseFault.Hang;
                context.Stop($"{why}: hanging until the caller gives up");
                break;
            default:
                context.StepNote = $"{why}: carried on";
                break;
        }
    }
}
