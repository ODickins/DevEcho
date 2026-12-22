using System.Collections.Concurrent;
using System.Globalization;
using Scriban.Runtime;

namespace DevEcho.Server.Processing.Processors;

public sealed class AsyncJobSettings
{
    public string Mode { get; set; } = "start";
    public string JobUrl { get; set; } = "{{ request.path }}/{{ job.id }}";
    public int RetryAfterSeconds { get; set; } = 1;
    public string AcceptedBody { get; set; } = "{\n  \"id\": \"{{ job.id }}\",\n  \"status\": \"pending\",\n  \"statusUrl\": \"{{ job.url }}\"\n}";
    public string FinishWhen { get; set; } = "polls";
    public int PendingPolls { get; set; } = 2;
    public int ReadySeconds { get; set; } = 5;
    public int ResultStatus { get; set; } = 200;
    public string ResultContentType { get; set; } = "application/json";
    public string ResultBody { get; set; } = "{\n  \"id\": \"{{ job.id }}\",\n  \"status\": \"done\"\n}";
    public string JobId { get; set; } = "{{ request.route.id }}";
    public int PendingStatus { get; set; } = 200;
    public string PendingBody { get; set; } = "{\n  \"id\": \"{{ job.id }}\",\n  \"status\": \"pending\",\n  \"progress\": {{ job.progress }}\n}";
}

/// <summary>One long-running job started by an Async job step.</summary>
public sealed class AsyncJob
{
    public required Guid Id { get; init; }
    public required string Url { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
    public int PendingPolls { get; init; }
    public DateTimeOffset? ReadyAt { get; init; }
    public int Polls;
    public required int ResultStatus { get; init; }
    public required string ResultContentType { get; init; }
    public required string ResultBody { get; init; }
}

/// <summary>Jobs started by Async job steps, kept in memory for an hour.</summary>
public sealed class AsyncJobStore(TimeProvider time)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);
    private const int MaxJobs = 10_000;
    private readonly ConcurrentDictionary<Guid, AsyncJob> _jobs = new();

    public void Add(AsyncJob job)
    {
        RemoveExpired();
        if (_jobs.Count >= MaxJobs)
        {
            foreach (var oldest in _jobs.Values.OrderBy(j => j.CreatedAt).Take(_jobs.Count - MaxJobs + 1))
            {
                _jobs.TryRemove(oldest.Id, out _);
            }
        }

        _jobs[job.Id] = job;
    }

    public AsyncJob? Find(Guid id) => _jobs.TryGetValue(id, out var job) && time.GetUtcNow() - job.CreatedAt < Lifetime ? job : null;

    public void Clear() => _jobs.Clear();

    private void RemoveExpired()
    {
        var now = time.GetUtcNow();
        foreach (var (id, job) in _jobs)
        {
            if (now - job.CreatedAt >= Lifetime)
            {
                _jobs.TryRemove(id, out _);
            }
        }
    }
}

/// <summary>
/// Mocks a long-running API: the start call answers 202 with a status URL; polling that URL says pending a few times,
/// then returns the result.
/// </summary>
public sealed class AsyncJobProcessor(ScribanRenderer renderer, AsyncJobStore jobs, TimeProvider time) : Processor<AsyncJobSettings>, IResettableStep
{
    public const string TypeName = "async-job";

    public override string Type => TypeName;
    public override string Name => "Async job";
    public override string Category => ProcessorCategories.BodyWriter;
    public override string Description => "Starts a pretend long-running job (202 with a status URL), or answers a status check: pending a few times, then the result.";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        Field.Select("mode", "This step", ["start=Starts a job (answers 202)", "status=Answers a status check"]),
        Field.ScribanLine("jobUrl", "Status URL", "{{ request.path }}/{{ job.id }}",
            "Scriban; job.id is the new job's id. Sent in the Location header. Add a second flow for this path with an Async job step that answers status checks.",
            "mode=start") with { Required = true },
        Field.Number("retryAfterSeconds", "Retry-After (seconds)", 1, 0, 3600, "0 leaves the header out.", "mode=start"),
        Field.Template("acceptedBody", "202 body", "{\n  \"id\": \"{{ job.id }}\",\n  \"status\": \"pending\",\n  \"statusUrl\": \"{{ job.url }}\"\n}",
            "Uses the Content-Type from Response setup.", "mode=start"),
        Field.Select("finishWhen", "Finishes", ["polls=After a number of status checks", "seconds=After a number of seconds"], visibleWhen: "mode=start"),
        Field.Number("pendingPolls", "Status checks that say pending", 2, 0, 1000, visibleWhen: "finishWhen=polls"),
        Field.Number("readySeconds", "Seconds until done", 5, 0, 3600, visibleWhen: "finishWhen=seconds"),
        Field.Number("resultStatus", "Result status", 200, 200, 599, visibleWhen: "mode=start"),
        Field.Text("resultContentType", "Result Content-Type", "application/json", visibleWhen: "mode=start"),
        Field.Template("resultBody", "Result body", "{\n  \"id\": \"{{ job.id }}\",\n  \"status\": \"done\"\n}",
            "Rendered now, when the job starts, so it can use this request. Status checks return it once the job is done.", "mode=start"),
        Field.ScribanLine("jobId", "Job id", "{{ request.route.id }}", "Scriban. Where the status check's job id is, e.g. a {id} in this flow's path.", "mode=status") with { Required = true },
        Field.Number("pendingStatus", "Pending status", 200, 200, 599, "Some APIs answer 202 while a job runs.", "mode=status"),
        Field.Template("pendingBody", "Pending body", "{\n  \"id\": \"{{ job.id }}\",\n  \"status\": \"pending\",\n  \"progress\": {{ job.progress }}\n}",
            "Scriban; job.id, job.polls, job.progress (0-100) and job.created_at.", "mode=status"),
    ];

    /// <summary>Forgets every job; its status URL then answers as an unknown job.</summary>
    public void Reset() => jobs.Clear();

    protected override Task ExecuteAsync(ProcessorContext context, AsyncJobSettings settings, CancellationToken cancellationToken)
    {
        if (settings.Mode == "status")
        {
            Status(context, settings);
        }
        else
        {
            Start(context, settings);
        }

        return Task.CompletedTask;
    }

    private void Start(ProcessorContext context, AsyncJobSettings settings)
    {
        var id = Guid.CreateVersion7();
        var job = new ScriptObject { ["id"] = id.ToString() };
        var globals = new Dictionary<string, object?> { ["job"] = job };
        var url = renderer.Render(settings.JobUrl, context, globals).Trim();
        if (url.Length == 0)
        {
            throw new ProcessorException("Status URL came out empty. Use something like {{ request.path }}/{{ job.id }}.");
        }

        job["url"] = url;
        var now = time.GetUtcNow();
        var stored = new AsyncJob
        {
            Id = id,
            Url = url,
            CreatedAt = now,
            PendingPolls = settings.FinishWhen == "seconds" ? 0 : Math.Clamp(settings.PendingPolls, 0, 1000),
            ReadyAt = settings.FinishWhen == "seconds" ? now.AddSeconds(Math.Clamp(settings.ReadySeconds, 0, 3600)) : null,
            ResultStatus = settings.ResultStatus is >= 200 and <= 599 ? settings.ResultStatus : 200,
            ResultContentType = string.IsNullOrWhiteSpace(settings.ResultContentType) ? "application/json" : settings.ResultContentType.Trim(),
            ResultBody = renderer.Render(settings.ResultBody, context, globals),
        };

        context.Response.SetBody(renderer.Render(settings.AcceptedBody, context, globals));
        context.Response.StatusCode = StatusCodes.Status202Accepted;
        context.Response.Headers["Location"] = url;
        if (settings.RetryAfterSeconds > 0)
        {
            context.Response.Headers["Retry-After"] = settings.RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
        }

        if (context.Mode == RunMode.Preview)
        {
            context.StepNote = $"Would start job {id} (previews don't keep jobs)";
            return;
        }

        jobs.Add(stored);
        context.StepNote = stored.ReadyAt is { } ready
            ? $"Started job {id}; done after {(ready - now).TotalSeconds:0} s"
            : $"Started job {id}; done after {stored.PendingPolls} pending status check(s)";
    }

    private void Status(ProcessorContext context, AsyncJobSettings settings)
    {
        var text = renderer.Render(settings.JobId, context).Trim();
        if (!Guid.TryParse(text, out var id) || jobs.Find(id) is not { } job)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            context.Response.ContentType = "application/json; charset=utf-8";
            context.Response.SetBody(ScribanRenderer.ToJson(new ScriptObject
            {
                ["errorMessage"] = text.Length == 0 ? "No job id in the request." : $"We have no job {text}. Jobs are kept for an hour.",
            }));
            context.StepNote = text.Length == 0 ? "No job id" : $"No job {text}";
            return;
        }

        var now = time.GetUtcNow();
        var polls = context.Mode == RunMode.Preview ? job.Polls + 1 : Interlocked.Increment(ref job.Polls);
        var done = job.ReadyAt is { } readyAt ? now >= readyAt : polls > job.PendingPolls;
        if (done)
        {
            context.Response.StatusCode = job.ResultStatus;
            context.Response.ContentType = job.ResultContentType;
            context.Response.SetBody(job.ResultBody);
            context.StepNote = $"Job {id} is done (status check {polls})";
            return;
        }

        var progress = job.ReadyAt is { } until
            ? (int)Math.Clamp((now - job.CreatedAt) / (until - job.CreatedAt) * 100, 0, 99)
            : (int)Math.Clamp(100.0 * (polls - 1) / Math.Max(1, job.PendingPolls), 0, 99);
        var globals = new Dictionary<string, object?>
        {
            ["job"] = new ScriptObject
            {
                ["id"] = id.ToString(), ["url"] = job.Url, ["polls"] = polls, ["progress"] = progress, ["created_at"] = job.CreatedAt.ToString("O"),
            },
        };
        context.Response.StatusCode = settings.PendingStatus is >= 200 and <= 599 ? settings.PendingStatus : 200;
        context.Response.SetBody(renderer.Render(settings.PendingBody, context, globals));
        context.StepNote = $"Job {id} is pending (status check {polls}, {progress}%)";
    }
}
