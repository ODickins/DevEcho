namespace DevEcho.Server.Data;

/// <summary>
/// A mock definition matched on method and path. Its branches are tried top to bottom;
/// the first enabled branch whose conditions all pass builds the response.
/// </summary>
public sealed class Flow
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }

    /// <summary>HTTP method to match, or <see cref="AnyMethod"/>.</summary>
    public string Method { get; set; } = AnyMethod;

    /// <summary>ASP.NET style route template, e.g. <c>/api/users/{id}</c> or <c>/files/{**rest}</c>.</summary>
    public string PathTemplate { get; set; } = "/";

    /// <summary>Higher priority flows are tried first.</summary>
    public int Priority { get; set; }

    public bool Enabled { get; set; } = true;

    /// <summary>
    /// JSON of an <see cref="DevEcho.Server.Admin.TestRequestDto"/>: a request that works against this flow, for the Test and
    /// Debug dialogs and Copy as cURL. Its values can use templates, such as {{ fake.email }}.
    /// </summary>
    public string? ExampleRequest { get; set; }

    /// <summary>The group the flow is listed under, if any. Switching the group off stops all its flows.</summary>
    public Guid? GroupId { get; set; }
    public FlowGroup? Group { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public List<FlowBranch> Branches { get; set; } = [];

    public const string AnyMethod = "ANY";
}

/// <summary>
/// A named set of flows, for organising the list. A flow answers only while both it and its group are on,
/// so switching a group off and on again leaves each flow's own switch as it was.
/// </summary>
public sealed class FlowGroup
{
    public Guid Id { get; set; }

    /// <summary>Unique, ignoring case.</summary>
    public string Name { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;
    public DateTime CreatedAt { get; set; }

    public const int MaxNameLength = 100;
}

/// <summary>
/// One scenario inside a flow, e.g. "valid API key" or "everything else".
/// A branch with no conditions always passes.
/// </summary>
public sealed class FlowBranch
{
    public Guid Id { get; set; }
    public Guid FlowId { get; set; }
    public int Order { get; set; }
    public string Name { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// The permanent last branch of every flow. It has no conditions and cannot be deleted;
    /// disable it to let unmatched requests fall through to the next flow.
    /// </summary>
    public bool IsCatchAll { get; set; }

    /// <summary>
    /// Recorded by a Proxy processor from a real upstream reply. Drafts are saved switched off,
    /// for someone to review and keep.
    /// </summary>
    public bool IsDraft { get; set; }

    public const string CatchAllName = "Catch-all";

    /// <summary>JSON array of <see cref="DevEcho.Server.Flows.BranchCondition"/>; all must pass.</summary>
    public string Conditions { get; set; } = "[]";

    /// <summary>Processor chain. The first one is always Response Setup.</summary>
    public List<FlowProcessor> Processors { get; set; } = [];
}

/// <summary>One step in a branch's processor chain.</summary>
public sealed class FlowProcessor
{
    public Guid Id { get; set; }
    public Guid BranchId { get; set; }
    public int Order { get; set; }
    public string Type { get; set; } = string.Empty;

    /// <summary>Optional label shown on the step's pill and in traces, e.g. "Fake customer". Null shows the type's name.</summary>
    public string? Name { get; set; }
    public bool Enabled { get; set; } = true;

    /// <summary>Processor settings as a JSON object; the shape depends on <see cref="Type"/>.</summary>
    public string Settings { get; set; } = "{}";
}

/// <summary>What a flow looked like before it was changed.</summary>
public sealed class FlowVersion
{
    /// <summary>From <see cref="OrderedId"/>: sorting by id is sorting by when it was replaced.</summary>
    public Guid Id { get; set; } = OrderedId.New();
    public Guid FlowId { get; set; }

    /// <summary>When a newer version took its place.</summary>
    public DateTime ReplacedAt { get; set; }

    /// <summary>What did that: one of the By constants.</summary>
    public string ReplacedBy { get; set; } = ByEdit;

    /// <summary>What that change touched, never its values.</summary>
    public string Summary { get; set; } = string.Empty;

    /// <summary>Length of <see cref="Content"/>, so the size limit never reads it.</summary>
    public long Size { get; set; }

    /// <summary>JSON of a <see cref="DevEcho.Server.Flows.FlowContent"/>. Passwords in it are encrypted, as in the flow.</summary>
    public byte[] Content { get; set; } = [];

    public const string ByEdit = "edit";
    public const string ByImport = "import";
    public const string BySeed = "seed";
    public const string ByRestore = "restore";
    public const int MaxSummaryLength = 200;
}

/// <summary>A recorded request and the response DevEcho sent back.</summary>
public sealed class HistoryEntry
{
    /// <summary>UUIDv7 from <see cref="OrderedId"/>: sorting by id is sorting by when the entry was made.</summary>
    public Guid Id { get; set; } = OrderedId.New();
    public DateTime Timestamp { get; set; }

    /// <summary>Null when no flow matched.</summary>
    public Guid? FlowId { get; set; }
    public string? FlowName { get; set; }
    public string? BranchName { get; set; }

    public string Method { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public string? QueryString { get; set; }
    public string? RemoteIp { get; set; }
    public string RequestHeaders { get; set; } = "{}";
    /// <summary>Raw request body bytes, up to MaxCapturedBodyLength.</summary>
    public byte[]? RequestBodyData { get; set; }

    /// <summary>Full size of the request body in bytes, even when only part of it was stored.</summary>
    public long RequestBodySize { get; set; }
    public string? RequestContentType { get; set; }
    public bool RequestBodyTruncated { get; set; }

    public int StatusCode { get; set; }
    public string ResponseHeaders { get; set; } = "{}";
    /// <summary>Raw response body bytes, up to MaxCapturedBodyLength.</summary>
    public byte[]? ResponseBodyData { get; set; }
    public long ResponseBodySize { get; set; }
    public string? ResponseContentType { get; set; }
    public bool ResponseBodyTruncated { get; set; }

    public double DurationMs { get; set; }
    public string? Error { get; set; }

    /// <summary>Labels from Tag request steps, in the order they were added. Kept in their own table, so filtering by one never reads bodies.</summary>
    public List<HistoryTag> Tags { get; set; } = [];

    /// <summary>JSON array of <see cref="DevEcho.Server.Processing.StepLog"/>.</summary>
    public string Steps { get; set; } = "[]";

    /// <summary>"request" for a request DevEcho received, "callback" for a call DevEcho made after responding.</summary>
    public string Kind { get; set; } = HistoryKinds.Request;

    /// <summary>The request's id (request.id in templates), so callbacks can point back to it.</summary>
    public string? RequestId { get; set; }

    /// <summary>For a callback: the RequestId of the request that scheduled it.</summary>
    public string? ParentRequestId { get; set; }
}

/// <summary>One label a Tag request step put on a History entry.</summary>
public sealed class HistoryTag
{
    public long Id { get; set; }
    public Guid HistoryId { get; set; }
    public string Tag { get; set; } = string.Empty;
}

public static class HistoryKinds
{
    public const string Request = "request";
    public const string Callback = "callback";
}

/// <summary>A file a caller uploaded, kept by a Capture upload step so it can be looked at or downloaded later.</summary>
public sealed class CapturedUpload
{
    public Guid Id { get; set; }
    public DateTime CapturedAt { get; set; }

    /// <summary>The step's "Keep in" name; the UI lists uploads by it.</summary>
    public string Bucket { get; set; } = string.Empty;
    public Guid? FlowId { get; set; }
    public string? FlowName { get; set; }
    public string RequestId { get; set; } = string.Empty;

    /// <summary>The multipart field name, or null when the whole body was kept.</summary>
    public string? FieldName { get; set; }
    public string FileName { get; set; } = string.Empty;
    public string ContentType { get; set; } = "application/octet-stream";
    public long Size { get; set; }
    public byte[] Data { get; set; } = [];
}

public static class CapturedUploadLimits
{
    public const int BucketLength = 100;
    public const int FileNameLength = 255;
}

/// <summary>A file uploaded for a File download processor.</summary>
public sealed class StoredFile
{
    public Guid Id { get; set; }
    public string FileName { get; set; } = string.Empty;
    public string ContentType { get; set; } = "application/octet-stream";
    public byte[] Data { get; set; } = [];
    public long Size { get; set; }
    public DateTime CreatedAt { get; set; }
}

/// <summary>
/// One key of a Stateful store: a JSON object of fields, kept between requests.
/// Scope is a flow id for stores shared with one flow, or "*" for stores shared with all flows.
/// </summary>
public sealed class StoreEntry
{
    public long Id { get; set; }
    public string Scope { get; set; } = AllFlows;
    public string StoreName { get; set; } = string.Empty;
    public string Key { get; set; } = string.Empty;
    public string Data { get; set; } = "{}";
    public DateTime UpdatedAt { get; set; }
    public DateTime? ExpiresAt { get; set; }

    public const string AllFlows = "*";
}

public static class FlowProcessorLimits
{
    public const int NameLength = 80;
}
