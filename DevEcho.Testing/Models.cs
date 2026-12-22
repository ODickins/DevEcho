using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DevEcho.Testing;

/// <summary>Calls recorded by <b>Expectations</b> steps under one name.</summary>
/// <param name="Name">The step's "Record as" name.</param>
/// <param name="Count">How many times it was called.</param>
/// <param name="Calls">The latest calls, newest first. DevEcho keeps up to 500 per name; the count carries on.</param>
public sealed record DevEchoCalls(string Name, long Count, IReadOnlyList<DevEchoCall> Calls);

/// <summary>One call recorded by an Expectations step.</summary>
/// <param name="At">When it was made (UTC).</param>
/// <param name="Method">HTTP method.</param>
/// <param name="Path">Request path.</param>
/// <param name="Query">Query string with its "?", or null.</param>
/// <param name="FlowName">The flow that answered.</param>
/// <param name="Value">What the step's "Also record" kept, or null.</param>
public sealed record DevEchoCall(DateTime At, string Method, string Path, string? Query, string FlowName, string? Value);

/// <summary>A request in History.</summary>
/// <param name="Id">Pass it to <see cref="DevEchoClient.GetRequestAsync"/> for the headers and bodies.</param>
/// <param name="Timestamp">When it arrived (UTC).</param>
/// <param name="FlowName">The flow that answered, or null when none matched.</param>
/// <param name="BranchName">The branch that answered.</param>
/// <param name="Method">HTTP method.</param>
/// <param name="Path">Request path.</param>
/// <param name="QueryString">Query string with its "?", or null.</param>
/// <param name="StatusCode">What we answered.</param>
/// <param name="HasError">True when a step failed.</param>
/// <param name="Kind">"request" for a call to a mock, "callback" for a call DevEcho made later.</param>
public sealed record DevEchoRequest(
    Guid Id, DateTime Timestamp, string? FlowName, string? BranchName, string Method, string Path, string? QueryString,
    int StatusCode, bool HasError, string Kind);

/// <summary>A request in History, with its headers and bodies.</summary>
/// <param name="Id">Its id in History.</param>
/// <param name="Timestamp">When it arrived (UTC).</param>
/// <param name="FlowName">The flow that answered, or null when none matched.</param>
/// <param name="BranchName">The branch that answered.</param>
/// <param name="Method">HTTP method.</param>
/// <param name="Path">Request path.</param>
/// <param name="QueryString">Query string with its "?", or null.</param>
/// <param name="RequestHeaders">Request headers. Look them up in any case.</param>
/// <param name="RequestBody">What was sent.</param>
/// <param name="StatusCode">What we answered.</param>
/// <param name="ResponseHeaders">Response headers. Look them up in any case.</param>
/// <param name="ResponseBody">What we sent back.</param>
/// <param name="Error">What went wrong in the flow, or null.</param>
public sealed record DevEchoRequestDetail(
    Guid Id, DateTime Timestamp, string? FlowName, string? BranchName, string Method, string Path, string? QueryString,
    IReadOnlyDictionary<string, string> RequestHeaders, DevEchoBody RequestBody,
    int StatusCode, IReadOnlyDictionary<string, string> ResponseHeaders, DevEchoBody ResponseBody, string? Error);

/// <summary>A recorded body.</summary>
/// <param name="Data">The bytes DevEcho kept.</param>
/// <param name="Size">The body's full size.</param>
/// <param name="ContentType">Its Content-Type, or null.</param>
/// <param name="Truncated">True when DevEcho kept only the start (see its MaxCapturedBodyLength setting).</param>
public sealed record DevEchoBody(byte[]? Data, long Size, string? ContentType, bool Truncated)
{
    /// <summary>The body as UTF-8 text; empty when there was none.</summary>
    public string Text => Data is null ? string.Empty : Encoding.UTF8.GetString(Data);

    /// <summary>The body read as JSON, with camelCase names and any letter case accepted.</summary>
    /// <exception cref="JsonException">It isn't JSON.</exception>
    public T? Json<T>() => JsonSerializer.Deserialize<T>(Data ?? [], DevEchoClient.Json);
}

/// <summary>An email in the Inbox list.</summary>
/// <param name="Id">Pass it to <see cref="DevEchoClient.GetEmailAsync"/> for the whole message.</param>
/// <param name="ReceivedAt">When it arrived (UTC).</param>
/// <param name="From">The From header.</param>
/// <param name="To">The To header.</param>
/// <param name="Recipients">Everyone it was delivered to, Bcc included.</param>
/// <param name="Subject">Subject.</param>
/// <param name="AttachmentCount">How many attachments it has.</param>
public sealed record DevEchoEmailSummary(
    Guid Id, DateTime ReceivedAt, string? From, string? To, string Recipients, string Subject, int AttachmentCount);

/// <summary>An email, with its bodies.</summary>
/// <param name="Id">Its id in the Inbox.</param>
/// <param name="ReceivedAt">When it arrived (UTC).</param>
/// <param name="From">The From header.</param>
/// <param name="To">The To header.</param>
/// <param name="Cc">The Cc header.</param>
/// <param name="Recipients">Everyone it was delivered to, Bcc included.</param>
/// <param name="Subject">Subject.</param>
/// <param name="Text">The plain text body, or null.</param>
/// <param name="Html">The HTML body, or null. Links to inline images (cid:) point at DevEcho.</param>
/// <param name="Headers">Every header, in order.</param>
/// <param name="Attachments">Attachments. Read one with <see cref="DevEchoClient.GetEmailAttachmentAsync"/>.</param>
public sealed record DevEchoEmail(
    Guid Id, DateTime ReceivedAt, string? From, string? To, string? Cc, string Recipients, string Subject,
    string? Text, string? Html, IReadOnlyList<DevEchoField> Headers, IReadOnlyList<DevEchoAttachment> Attachments);

/// <summary>A name and its value.</summary>
public sealed record DevEchoField(string Name, string Value);

/// <summary>An email attachment.</summary>
/// <param name="Index">Its position in the message, from 0.</param>
/// <param name="FileName">The name the sender gave it. Don't use it as a path without checking it.</param>
/// <param name="ContentType">The type the sender gave it.</param>
/// <param name="Size">Size in bytes.</param>
public sealed record DevEchoAttachment(int Index, string FileName, string ContentType, long Size);

/// <summary>A message a flow posted to the Inbox: a fake SMS, a push notification, a queue message.</summary>
/// <param name="Id">Its id in the Inbox.</param>
/// <param name="ReceivedAt">When it was posted (UTC).</param>
/// <param name="Channel">Its channel, such as SMS, or the queue or topic it was published to.</param>
/// <param name="Title">Title, or null.</param>
/// <param name="From">Sender, or null.</param>
/// <param name="To">Recipient, or null.</param>
/// <param name="FlowName">The flow that posted it.</param>
/// <param name="Body">The whole body.</param>
/// <param name="Details">Extra details, such as a queue message's headers.</param>
public sealed record DevEchoMessage(
    Guid Id, DateTime ReceivedAt, string Channel, string? Title, string? From, string? To, string? FlowName,
    string Body, IReadOnlyList<DevEchoField> Details);

/// <summary>A message in the Inbox list.</summary>
/// <param name="Id">Pass it to <see cref="DevEchoClient.GetMessageAsync"/> for the whole message.</param>
/// <param name="ReceivedAt">When it was posted (UTC).</param>
/// <param name="Channel">Its channel.</param>
/// <param name="Title">Title, or null.</param>
/// <param name="From">Sender, or null.</param>
/// <param name="To">Recipient, or null.</param>
/// <param name="Preview">The start of the body.</param>
public sealed record DevEchoMessageSummary(
    Guid Id, DateTime ReceivedAt, string Channel, string? Title, string? From, string? To, string? Preview);

/// <summary>One record in a store.</summary>
/// <param name="StoreName">The store's name.</param>
/// <param name="Key">The record's key.</param>
/// <param name="Scope">"*" when every flow shares it, or the id of the flow it belongs to.</param>
/// <param name="Data">Its fields.</param>
/// <param name="ExpiresAt">When DevEcho forgets it (UTC), or null.</param>
public sealed record DevEchoStoreEntry(string StoreName, string Key, string Scope, JsonObject Data, DateTime? ExpiresAt);

/// <summary>A flow in the list.</summary>
/// <param name="Id">Its id.</param>
/// <param name="Name">Its name.</param>
/// <param name="Method">The method it answers, or ANY.</param>
/// <param name="PathTemplate">The path it answers, such as /orders/{id}.</param>
/// <param name="Enabled">Whether it is switched on.</param>
public sealed record DevEchoFlow(Guid Id, string Name, string Method, string PathTemplate, bool Enabled);

/// <summary>What to do when an imported flow's method and path are already taken.</summary>
public enum DevEchoImportConflict
{
    /// <summary>Overwrite the flow that is there.</summary>
    Replace,

    /// <summary>Leave the flow that is there alone.</summary>
    Skip,

    /// <summary>Add it as a second flow.</summary>
    KeepBoth,
}

/// <summary>What an import did. Each entry reads like "Send SMS (POST /api/sms)".</summary>
/// <param name="Created">Flows added.</param>
/// <param name="Replaced">Flows overwritten.</param>
/// <param name="Skipped">Flows left as they were.</param>
public sealed record DevEchoImportResult(IReadOnlyList<string> Created, IReadOnlyList<string> Replaced, IReadOnlyList<string> Skipped);

/// <summary>What <see cref="DevEchoClient.ResetAsync"/> clears.</summary>
[Flags]
public enum DevEchoReset
{
    /// <summary>Nothing.</summary>
    None = 0,

    /// <summary>Counts from Expectations steps.</summary>
    Calls = 1,

    /// <summary>What steps remember between requests: sequence positions, rate limits, idempotency keys, async jobs, "every Nth request" counts and cold starts. Needs DevEcho 0.3 or later.</summary>
    Steps = 2,

    /// <summary>Every store.</summary>
    Stores = 4,

    /// <summary>Emails in the Inbox.</summary>
    Emails = 8,

    /// <summary>Messages in the Inbox.</summary>
    Messages = 16,

    /// <summary>Files kept by Capture upload steps.</summary>
    Uploads = 32,

    /// <summary>Request history.</summary>
    History = 64,

    /// <summary>All of the above. Flows and identity providers stay.</summary>
    Everything = Calls | Steps | Stores | Emails | Messages | Uploads | History,
}
