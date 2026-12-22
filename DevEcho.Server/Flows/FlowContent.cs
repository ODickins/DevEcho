using System.Text.Json;
using DevEcho.Server.Admin;

namespace DevEcho.Server.Flows;

/// <summary>
/// The part of a flow its versions keep. Its on/off switch and its group aren't here: they say how the flow is used right
/// now, so flipping them makes no version and going back to one leaves them alone. Passwords stay encrypted.
/// </summary>
public sealed record FlowContent(
    string Name,
    string? Description,
    string Method,
    string PathTemplate,
    int Priority,
    IReadOnlyList<BranchDto> Branches,
    TestRequestDto? ExampleRequest)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static FlowContent From(FlowDto flow) =>
        new(flow.Name, flow.Description, flow.Method, flow.PathTemplate, flow.Priority, flow.Branches, flow.ExampleRequest);

    public static FlowContent Parse(byte[] json) => JsonSerializer.Deserialize<FlowContent>(json, Json)!;

    public byte[] ToJson() => JsonSerializer.SerializeToUtf8Bytes(this, Json);

    /// <summary>As the input of a save. It names no group, so the flow stays in the one it's in.</summary>
    public FlowInput ToInput(bool enabled) => new(Name, Description, Method, PathTemplate, Priority, enabled, Branches, ExampleRequest);
}
