using System.Text.RegularExpressions;
using Microsoft.OpenApi;
using Microsoft.OpenApi.Reader;

namespace DevEcho.Server.OpenApi;

/// <summary>One operation in a spec: a method on a path.</summary>
/// <param name="Id">How the UI names it when importing, e.g. "GET /pets/{petId}" (as written in the spec, without the server's path).</param>
/// <param name="Path">The path as a flow path: parameter names we can route, nothing after ? or #.</param>
public sealed record OpenApiEndpoint(string Id, string Method, string Path, string RawPath, OpenApiOperation Operation, IReadOnlyList<IOpenApiParameter> Parameters);

/// <summary>A spec we can't use; the message says why and is safe to show.</summary>
public sealed class OpenApiSpecException(string message) : Exception(message);

/// <summary>
/// Reads an OpenAPI document (Swagger 2.0, OpenAPI 3.0, 3.1 or 3.2, as JSON or YAML) into a list of endpoints.
/// <see cref="OpenApiFlowBuilder"/> turns each one into a flow.
/// </summary>
public sealed partial class OpenApiSpec
{
    /// <summary>Largest spec we read. GitHub's, one of the biggest around, is about 15 MB.</summary>
    public const int MaxLength = 25 * 1024 * 1024;

    public required string Title { get; init; }
    public required string Version { get; init; }

    /// <summary>What the document is written in, e.g. "OpenAPI 3.1".</summary>
    public required string Format { get; init; }

    /// <summary>The path of the first server ("/api/v3" for https://example.com/api/v3), or empty.</summary>
    public required string BasePath { get; init; }

    public required IReadOnlyList<OpenApiEndpoint> Endpoints { get; init; }

    /// <summary>Problems in the spec that didn't stop us reading it.</summary>
    public required IReadOnlyList<string> Warnings { get; init; }

    public static OpenApiSpec Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new OpenApiSpecException("The spec is empty.");
        }

        if (text.Length > MaxLength)
        {
            throw new OpenApiSpecException($"The spec is over {MaxLength / 1024 / 1024} MB, which is more than we read.");
        }

        text = text.TrimStart('\uFEFF');
        ReadResult result;
        try
        {
            var settings = new OpenApiReaderSettings();
            settings.AddYamlReader();
            result = OpenApiDocument.Parse(text, text.AsSpan().TrimStart()[0] is '{' or '[' ? OpenApiConstants.Json : OpenApiConstants.Yaml, settings);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw Unreadable(text, ex.Message);
        }

        var problems = (result.Diagnostic?.Errors ?? []).Concat(result.Diagnostic?.Warnings ?? []).ToList();
        if (result.Document is not { } document || document.Paths is null)
        {
            throw Unreadable(text, problems.FirstOrDefault()?.Message ?? "it has no paths.");
        }

        var endpoints = new List<OpenApiEndpoint>();
        foreach (var (rawPath, item) in document.Paths)
        {
            foreach (var (method, operation) in item.Operations ?? [])
            {
                // The operation's own parameters win over the ones shared by the whole path.
                var parameters = (operation.Parameters ?? []).Concat(item.Parameters ?? [])
                    .Where(p => !string.IsNullOrEmpty(p.Name))
                    .DistinctBy(p => (p.Name, p.In))
                    .ToList();
                var name = method.Method.ToUpperInvariant();
                endpoints.Add(new OpenApiEndpoint($"{name} {rawPath}", name, ToFlowPath(rawPath), rawPath, operation, parameters));
            }
        }

        if (endpoints.Count == 0)
        {
            throw new OpenApiSpecException("This spec has no endpoints.");
        }

        return new OpenApiSpec
        {
            Title = string.IsNullOrWhiteSpace(document.Info?.Title) ? "Untitled API" : document.Info.Title.Trim(),
            Version = document.Info?.Version?.Trim() ?? string.Empty,
            Format = result.Diagnostic?.SpecificationVersion switch
            {
                OpenApiSpecVersion.OpenApi2_0 => "Swagger 2.0",
                OpenApiSpecVersion.OpenApi3_0 => "OpenAPI 3.0",
                OpenApiSpecVersion.OpenApi3_1 => "OpenAPI 3.1",
                OpenApiSpecVersion.OpenApi3_2 => "OpenAPI 3.2",
                _ => "OpenAPI",
            },
            BasePath = ServerPath(document.Servers?.FirstOrDefault()),
            Endpoints = endpoints,
            Warnings = problems.Select(p => string.IsNullOrEmpty(p.Pointer) ? p.Message : $"{p.Message} ({p.Pointer})").Distinct().ToList(),
        };
    }

    private static OpenApiSpecException Unreadable(string text, string reason) => new(VersionLine().IsMatch(text)
        ? $"We couldn't read this spec: {reason}"
        : "This isn't an OpenAPI spec. We need a JSON or YAML file with an \"openapi\" or \"swagger\" version in it.");

    /// <summary>The path part of a server URL, with its {variables} filled in from their defaults.</summary>
    private static string ServerPath(OpenApiServer? server)
    {
        var url = server?.Url ?? string.Empty;
        foreach (var (name, variable) in server?.Variables ?? new Dictionary<string, OpenApiServerVariable>())
        {
            url = url.Replace($"{{{name}}}", variable.Default, StringComparison.Ordinal);
        }

        return PathOfUrl(url);
    }

    /// <summary>"/api/v3" for https://example.com/api/v3?x=1; empty when there is no path.</summary>
    internal static string PathOfUrl(string url) => NormalizePrefix(Origin().Replace(url, string.Empty).Split('?', '#')[0]);

    /// <summary>"" or "/api/v3": one slash in front, none at the end.</summary>
    public static string NormalizePrefix(string? prefix)
    {
        var trimmed = (prefix ?? string.Empty).Trim().Trim('/');
        return trimmed.Length == 0 ? string.Empty : "/" + trimmed;
    }

    /// <summary>
    /// OpenAPI paths are nearly route templates. We drop ?query and #fragment (AWS specs use them to tell operations
    /// apart), turn {+name} and {name*} into plain parameters, and replace characters a route parameter can't have.
    /// </summary>
    internal static string ToFlowPath(string rawPath) =>
        "/" + PathParameter().Replace(PathOnly(rawPath), m => $"{{{RouteName(m.Groups[1].Value)}}}").TrimStart('/');

    private static string PathOnly(string rawPath)
    {
        var depth = 0;
        for (var i = 0; i < rawPath.Length; i++)
        {
            switch (rawPath[i])
            {
                case '{': depth++; break;
                case '}': depth--; break;
                case '?' or '#' when depth <= 0: return rawPath[..i];
            }
        }

        return rawPath;
    }

    /// <summary>The route value a path parameter ends up in: "user:id" and "+user-id" become "user_id" and "user-id".</summary>
    public static string RouteName(string parameter) => NotRoutable().Replace(parameter.Trim().TrimStart('+').TrimEnd('*', '+'), "_");

    [GeneratedRegex(@"(^|[\s{,])[""']?(openapi|swagger)[""']?\s*:", RegexOptions.IgnoreCase)]
    private static partial Regex VersionLine();

    [GeneratedRegex(@"^([a-zA-Z][a-zA-Z0-9+.\-]*:)?//[^/]*")]
    private static partial Regex Origin();

    [GeneratedRegex(@"\{([^{}]*)\}")]
    private static partial Regex PathParameter();

    [GeneratedRegex(@"[^\p{L}\p{N}_.\-]")]
    private static partial Regex NotRoutable();
}
