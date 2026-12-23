using System.Text.Json.Nodes;
using DevEcho.Server.Flows;

namespace DevEcho.Server.Admin;

/// <param name="Name">Optional label for the step; empty shows the processor type's name.</param>
public sealed record ProcessorStepDto(string Type, bool Enabled, JsonObject? Settings, string? Name = null);

public sealed record BranchDto(
    string? Name,
    bool Enabled,
    bool IsCatchAll,
    IReadOnlyList<BranchCondition>? Conditions,
    IReadOnlyList<ProcessorStepDto>? Processors,
    bool IsDraft = false);

public sealed record FlowDto(
    Guid Id,
    string Name,
    string? Description,
    string Method,
    string PathTemplate,
    int Priority,
    bool Enabled,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    IReadOnlyList<BranchDto> Branches,
    TestRequestDto? ExampleRequest = null,
    string? Group = null,
    bool? GroupEnabled = null);

/// <param name="Group">Name of the flow's group, made if it doesn't exist. Empty for no group; left out, a saved flow stays where it is.</param>
/// <param name="GroupEnabled">
/// Whether the group is on, for export files. It applies when the group is made, or when an import replaces flows;
/// otherwise the group keeps the state it has.
/// </param>
public sealed record FlowInput(
    string? Name,
    string? Description,
    string? Method,
    string? PathTemplate,
    int Priority,
    bool Enabled,
    IReadOnlyList<BranchDto>? Branches,
    TestRequestDto? ExampleRequest = null,
    string? Group = null,
    bool? GroupEnabled = null);

/// <summary>Answer of POST {admin}/api/flows/validate. Errors are keyed by field path, like a 400 from save.</summary>
/// <param name="ErrorMessage">A one-line summary such as "3 fields need fixing."; null when valid.</param>
public sealed record FlowValidationDto(bool Valid, string? ErrorMessage, IReadOnlyDictionary<string, string[]> Errors);

public sealed record ProcessorFieldDto(
    string Key,
    string Label,
    string Kind,
    JsonNode? Default,
    string? Help,
    IReadOnlyList<string>? Options,
    IReadOnlyList<string>? OptionLabels,
    string? VisibleWhen,
    IReadOnlyList<ProcessorFieldDto>? Columns,
    double? Min,
    double? Max,
    bool Required = false,
    string? Scriban = null,
    bool CanBeSecret = false);

/// <param name="Defaults">What the step uses for settings a saved flow leaves out; a new step starts from the fields' defaults instead.</param>
/// <param name="RunsLast">Stands at the end of the branch, so new steps go in front of it.</param>
public sealed record ProcessorTypeDto(
    string Type,
    string Name,
    string Description,
    string Category,
    bool IsBodyWriter,
    IReadOnlyList<ProcessorFieldDto> Fields,
    JsonObject? Defaults = null,
    bool RunsLast = false);

public sealed record HistorySummaryDto(
    Guid Id,
    DateTime Timestamp,
    Guid? FlowId,
    string? FlowName,
    string? BranchName,
    string Method,
    string Path,
    string? QueryString,
    int StatusCode,
    double DurationMs,
    bool HasError,
    string Kind,
    string? ParentRequestId,
    IReadOnlyList<string> Tags);

/// <param name="Total">How many requests match, over all pages. Only counted when a page number was asked for.</param>
/// <param name="Page">The page these items are from, which is the last one when the number asked for is past the end.</param>
public sealed record HistoryPageDto(IReadOnlyList<HistorySummaryDto> Items, Guid? NextBeforeId, int? Total = null, int? Page = null);

public sealed record HistoryDetailDto(
    Guid Id,
    DateTime Timestamp,
    Guid? FlowId,
    string? FlowName,
    string? BranchName,
    string Method,
    string Path,
    string? QueryString,
    string? RemoteIp,
    JsonNode? RequestHeaders,
    BodyDto RequestBody,
    int StatusCode,
    JsonNode? ResponseHeaders,
    BodyDto ResponseBody,
    double DurationMs,
    string? Error,
    JsonNode? Steps,
    Guid? NewerId,
    Guid? OlderId,
    string Kind,
    string? RequestId,
    Guid? ParentId,
    IReadOnlyList<HistorySummaryDto> Callbacks,
    IReadOnlyList<string> Tags);

public sealed record ServerInfoDto(
    string AdminPath,
    bool RedirectRootToAdmin,
    TimeSpan HistoryRetention,
    TimeSpan HistoryCleanupInterval,
    int MaxCapturedBodyLength,
    IReadOnlyList<string> Methods,
    IReadOnlyList<string> ConditionSources,
    IReadOnlyList<string> ConditionOperators,
    string RequiredFirstProcessor);

public sealed record TemplateValidationInput(string? Template);

public sealed record TemplateValidationDto(bool Valid, IReadOnlyList<string> Errors);

public sealed record KeyValueDto(string? Name, string? Value);

/// <summary>A request built in the Test dialog.</summary>
public sealed record TestRequestDto(
    string? Method,
    string? Path,
    IReadOnlyList<KeyValueDto>? Query,
    IReadOnlyList<KeyValueDto>? Headers,
    string? Body);

/// <param name="FlowId">The saved flow being edited, if any: stores shared with "this flow" use it.</param>
public sealed record FlowTestInput(FlowInput? Flow, TestRequestDto? Request, Guid? FlowId = null);

/// <summary>What a caller sending the test request would have received, and how we got there.</summary>
/// <param name="HistoryId">The request's entry in history.</param>
/// <param name="FlowName">The tested flow when it answered; null when it didn't.</param>
/// <param name="UsualFlowName">The flow that answers this request when it doesn't ask for the tested one by id; null when that is the tested one, or none.</param>
/// <param name="ConnectionClosed">True when the flow closed the connection instead of finishing its answer.</param>
/// <param name="BodyData">The body's bytes when it isn't text.</param>
public sealed record FlowTestResultDto(
    bool MethodMatched,
    bool PathMatched,
    IReadOnlyDictionary<string, string?> Route,
    string? BranchName,
    int? BranchIndex,
    int StatusCode,
    IReadOnlyDictionary<string, string> Headers,
    string? Body,
    double DurationMs,
    string? Error,
    IReadOnlyList<DevEcho.Server.Processing.StepLog> Steps,
    string? StoreOutcome = null,
    Guid? HistoryId = null,
    string? FlowName = null,
    string? UsualFlowName = null,
    bool ConnectionClosed = false,
    byte[]? BodyData = null);

public sealed record StoredFileDto(Guid Id, string FileName, string ContentType, long Size, DateTime CreatedAt);

public sealed record EmailTestInput(JsonObject? Settings, TestRequestDto? Request);

public sealed record EmailTestResultDto(bool Sent, string? MessageId, IReadOnlyList<string> To, string? Error);

/// <summary>Starts a debug session: the flow as it is in the editor and the request to step through.</summary>
public sealed record DebugStartInput(FlowInput? Flow, TestRequestDto? Request, Guid? FlowId, bool FakeOutsideCalls);

/// <summary>Replaces parts of the state before the next step. Null parts are left as they are.</summary>
public sealed record DebugStateInput(JsonObject? Vars, DebugResponseInput? Response);

public sealed record DebugResponseInput(int? StatusCode, Dictionary<string, string>? Headers, string? ContentType, string? Body);

/// <param name="Key">Says which step it is in every run, unlike its place in the list: a flow's steps join the list once it is called.</param>
/// <param name="Depth">0 for the flow that answers, 1 for a flow it calls, and so on.</param>
/// <param name="FlowName">The flow the step belongs to.</param>
public sealed record DebugProcessorDto(string Type, string Name, JsonObject? Settings, string Key, int Depth, string FlowName);

public sealed record DebugSessionDto(
    string? SessionId,
    bool MethodMatched,
    bool PathMatched,
    IReadOnlyDictionary<string, string?> Route,
    string? BranchName,
    int? BranchIndex,
    IReadOnlyList<DebugProcessorDto> Processors,
    int Position,
    bool Finished,
    string? Error,
    string? StopReason,
    string? StoreOutcome,
    bool FakeOutsideCalls,
    IReadOnlyList<DevEcho.Server.Processing.StepLog> Steps,
    JsonObject State,
    double ElapsedMs,
    bool Paused = false,
    Guid? HistoryId = null,
    string? FlowName = null,
    string? UsualFlowName = null,
    DebugExchangeDto? Exchange = null);

/// <summary>A finished debug run as the caller saw it: the request that came in and the answer that reached them.</summary>
/// <param name="ConnectionClosed">The flow closed the connection instead of finishing its answer.</param>
public sealed record DebugExchangeDto(
    string Method,
    string Path,
    string? QueryString,
    IReadOnlyDictionary<string, string> RequestHeaders,
    BodyDto RequestBody,
    int StatusCode,
    IReadOnlyDictionary<string, string> ResponseHeaders,
    BodyDto ResponseBody,
    bool ConnectionClosed);

/// <summary>A stored body. <see cref="Data"/> is serialized as base64; it holds at most MaxCapturedBodyLength bytes.</summary>
public sealed record BodyDto(byte[]? Data, long Size, string? ContentType, bool Truncated);
