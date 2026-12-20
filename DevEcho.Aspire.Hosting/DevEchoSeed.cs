using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aspire.Hosting.ApplicationModel;

namespace Aspire.Hosting;

/// <summary>How DevEcho treats a seeded flow whose method and path already exist in its database.</summary>
public enum DevEchoSeedMode
{
    /// <summary>The seed's version overwrites it on every start: the AppHost is the source of truth (the default here).</summary>
    Replace,

    /// <summary>It's left alone, so changes made in the admin UI survive restarts (needs a data volume to matter).</summary>
    Add,
}

/// <summary>Flows to load at startup: templates, files and JSON, merged into the seed file DevEcho reads.</summary>
internal sealed class DevEchoSeedAnnotation : IResourceAnnotation
{
    public List<DevEchoSeedSource> Sources { get; } = [];

    public DevEchoSeedMode Mode { get; set; } = DevEchoSeedMode.Replace;
}

/// <summary>One part of the seed: a template, a JSON file on the AppHost machine, or JSON text.</summary>
internal sealed record DevEchoSeedSource(string Description, Func<CancellationToken, Task<string>> ReadAsync)
{
    public static DevEchoSeedSource FromTemplate(DevEchoTemplate template) =>
        new($"template {template.Id}", _ => Task.FromResult(template.Json));

    public static DevEchoSeedSource FromFile(string fullPath) =>
        new(fullPath, cancellationToken => File.ReadAllTextAsync(fullPath, cancellationToken));

    public static DevEchoSeedSource FromJson(string json) =>
        new("JSON passed to WithFlowsJson", _ => Task.FromResult(json));
}

internal static class DevEchoSeedFile
{
    /// <summary>Folder in the container the seed file is written to.</summary>
    public const string ContainerFolder = "/devecho-seed";

    public const string FileName = "flows.json";

    public const string ContainerPath = ContainerFolder + "/" + FileName;

    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };

    /// <summary>
    /// Merges every source into one JSON array of flows. A flow with the same method and path as an earlier one
    /// replaces it, so your own file can override a template by listing it after.
    /// </summary>
    public static async Task<string> BuildAsync(IEnumerable<DevEchoSeedSource> sources, CancellationToken cancellationToken)
    {
        var flows = new List<JsonNode>();
        var positions = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var source in sources)
        {
            string text;
            try
            {
                text = await source.ReadAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new DistributedApplicationException($"DevEcho couldn't read the flows in {source.Description}: {ex.Message}", ex);
            }

            foreach (var flow in ReadFlows(text, source.Description))
            {
                var key = Key(flow);
                if (key is not null && positions.TryGetValue(key, out var index))
                {
                    flows[index] = flow;
                    continue;
                }

                if (key is not null)
                {
                    positions[key] = flows.Count;
                }

                flows.Add(flow);
            }
        }

        return new JsonArray([.. flows]).ToJsonString(WriteOptions);
    }

    private static IEnumerable<JsonNode> ReadFlows(string json, string description)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            });
        }
        catch (JsonException ex)
        {
            throw new DistributedApplicationException(
                $"DevEcho's flows in {description} aren't valid JSON: {ex.Message}", ex);
        }

        switch (root)
        {
            case JsonArray array:
                foreach (var item in array)
                {
                    if (item is not JsonObject flow)
                    {
                        throw new DistributedApplicationException(
                            $"DevEcho's flows in {description} must be a JSON array of flow objects (what Export on the Flows page makes).");
                    }

                    yield return flow.DeepClone();
                }

                break;
            case JsonObject single:
                yield return single.DeepClone();
                break;
            default:
                throw new DistributedApplicationException(
                    $"DevEcho's flows in {description} must be a JSON array of flow objects (what Export on the Flows page makes).");
        }
    }

    private static string? Key(JsonNode flow)
    {
        var method = flow["method"]?.GetValueKind() == JsonValueKind.String ? flow["method"]!.GetValue<string>() : null;
        var path = flow["pathTemplate"]?.GetValueKind() == JsonValueKind.String ? flow["pathTemplate"]!.GetValue<string>() : null;
        return method is null || path is null
            ? null
            : new StringBuilder(method.Trim().ToUpperInvariant()).Append(' ').Append(path.Trim()).ToString();
    }
}
