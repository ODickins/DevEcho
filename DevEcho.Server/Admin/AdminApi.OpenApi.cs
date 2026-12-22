using System.Net;
using System.Text;
using DevEcho.Server.Calls;
using DevEcho.Server.Data;
using DevEcho.Server.Flows;
using DevEcho.Server.OpenApi;
using DevEcho.Server.Processing;
using DevEcho.Server.Processing.Validation;
using Microsoft.AspNetCore.Mvc;

namespace DevEcho.Server.Admin;

/// <summary>Import from an OpenAPI spec: list its endpoints, then create a fake flow for each one picked.</summary>
public static partial class AdminApi
{
    private const int MaxSpecRedirects = 5;
    private static readonly TimeSpan SpecTimeout = TimeSpan.FromSeconds(30);

    private static void MapOpenApi(RouteGroupBuilder openApi, ReservedPaths paths)
    {
        // Reads a spec, sent as text or fetched from a URL, without changing anything.
        openApi.MapPost("/read", async (OpenApiReadInput input, IHttpClientFactory clients, CancellationToken ct) =>
        {
            try
            {
                var fetched = string.IsNullOrWhiteSpace(input.Url) ? null : await FetchSpecAsync(input.Url.Trim(), clients, ct);
                var spec = OpenApiSpec.Parse(fetched ?? input.Text);
                return Results.Ok(new OpenApiSpecDto(spec.Title, spec.Version, spec.Format, spec.BasePath,
                    spec.Endpoints.Select(e => new OpenApiEndpointDto(e.Id, e.Method, e.Path, OpenApiFlowBuilder.NameOf(e),
                        e.Operation.Tags?.Select(t => t.Name).FirstOrDefault(t => !string.IsNullOrWhiteSpace(t)), e.Operation.Deprecated)).ToList(),
                    spec.Warnings, fetched));
            }
            catch (OpenApiSpecException ex)
            {
                return SpecProblem(ex.Message);
            }
        }).WithMetadata(new RequestSizeLimitAttribute(MaxSpecRequestBytes));

        // Creates a flow per endpoint, through the same checks and conflict choices as Import.
        openApi.MapPost("/import", async (OpenApiImportInput input, DevEchoDbContext db, ProcessorRegistry registry, FlowValidator validator,
            SecretProtector secrets, FileStore files, FlowVersions versions, FlowCache cache, TimeProvider time, CancellationToken ct) =>
        {
            try
            {
                var spec = OpenApiSpec.Parse(input.Text);
                var wanted = input.Endpoints?.ToHashSet(StringComparer.Ordinal);
                var endpoints = spec.Endpoints.Where(e => wanted is null || wanted.Contains(e.Id)).ToList();
                if (GroupNameProblem(input.Group) is { } groupProblem)
                {
                    return ValidationProblem(new Dictionary<string, string[]> { ["group"] = [groupProblem] });
                }

                if (endpoints.Count == 0)
                {
                    return SpecProblem("Pick at least one endpoint to import.");
                }

                var builder = new OpenApiFlowBuilder(spec, input.PathPrefix ?? spec.BasePath, input.UseExamples, input.CheckAnswers ? OpenApiContract.ParseLarge(input.Text!) : null);

                // Specs can list one route twice (AWS ones tell operations apart after a # or ?). A flow has only
                // method and path to go by, so the first one is imported and the others are reported.
                var flows = new List<FlowInput>();
                var repeated = new List<FlowImportProblem>();
                var routes = new Dictionary<string, string>();
                foreach (var endpoint in endpoints)
                {
                    if (routes.TryAdd(RouteKey(endpoint.Method, builder.PathOf(endpoint)), endpoint.Id))
                    {
                        flows.Add(builder.Build(endpoint) with { Group = input.Group });
                        continue;
                    }

                    var message = $"It has the same method and path as {routes[RouteKey(endpoint.Method, builder.PathOf(endpoint))]}.";
                    repeated.Add(new FlowImportProblem(-1, endpoint.Id, new Dictionary<string, string[]> { ["pathTemplate"] = [message] }, message));
                }

                var result = await ImportAsync(flows, input.OnConflict ?? "skip", db, registry, validator, secrets, files, versions, paths, time.GetUtcNow().UtcDateTime, ct, keepGroups: true);
                cache.Invalidate();
                return Results.Ok(result with
                {
                    Problems = [.. result.Problems.Select(p => p with { Name = $"{flows[p.Index].Method} {flows[p.Index].PathTemplate}" }), .. repeated],
                });
            }
            catch (OpenApiSpecException ex)
            {
                return SpecProblem(ex.Message);
            }
        }).WithMetadata(new RequestSizeLimitAttribute(MaxSpecRequestBytes));
    }

    /// <summary>The spec travels inside JSON, where quotes and line breaks take twice the room.</summary>
    private const long MaxSpecRequestBytes = OpenApiSpec.MaxLength * 3L;

    private static IResult SpecProblem(string message) => ValidationProblem(new Dictionary<string, string[]> { ["spec"] = [message] });

    /// <summary>Downloads a spec with the outbound client, so the same addresses are off limits as for Webhook and Proxy steps.</summary>
    private static async Task<string> FetchSpecAsync(string url, IHttpClientFactory clients, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new OpenApiSpecException("Enter a full address that starts with http:// or https://.");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(SpecTimeout);
        try
        {
            using var client = clients.CreateClient(OutboundHttp.ClientName);
            for (var hop = 0; hop <= MaxSpecRedirects; hop++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                request.Headers.TryAddWithoutValidation("Accept", "application/json, application/yaml, text/yaml, */*;q=0.8");
                request.Headers.TryAddWithoutValidation("User-Agent", "DevEcho");
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                if (response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther
                        or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect
                    && response.Headers.Location is { } location)
                {
                    uri = new Uri(uri, location);
                    if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
                    {
                        break;
                    }

                    continue;
                }

                if (!response.IsSuccessStatusCode)
                {
                    throw new OpenApiSpecException($"{uri.Host} answered {(int)response.StatusCode} {response.ReasonPhrase}, not a spec.".Replace(" ,", ",", StringComparison.Ordinal));
                }

                await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
                return await ReadLimitedAsync(stream, timeout.Token);
            }

            throw new OpenApiSpecException("That address keeps redirecting, so we stopped.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new OpenApiSpecException($"{uri.Host} took longer than {SpecTimeout.TotalSeconds:0} seconds to answer.");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            var reason = (ex.InnerException as BlockedDestinationException ?? ex).Message.TrimEnd('.');
            var hint = uri.IsLoopback
                ? " We fetch it from the server, so in Docker \"localhost\" is the container: use host.docker.internal, or choose the file instead."
                : " If your browser can open it, download the file and choose it instead.";
            throw new OpenApiSpecException($"We couldn't get the spec: {reason}.{hint}");
        }
    }

    private static async Task<string> ReadLimitedAsync(Stream stream, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > OpenApiSpec.MaxLength)
            {
                throw new OpenApiSpecException($"The spec is over {OpenApiSpec.MaxLength / 1024 / 1024} MB, which is more than we read.");
            }

            buffer.Write(chunk, 0, read);
        }

        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }
}

/// <summary>Send the spec's text, or a URL for us to fetch it from.</summary>
public sealed record OpenApiReadInput(string? Text, string? Url = null);

/// <param name="BasePath">The path of the spec's first server, e.g. "/api/v3"; the UI offers it as the path prefix.</param>
/// <param name="Text">The spec as fetched, when it came from a URL, to send back with the import.</param>
public sealed record OpenApiSpecDto(
    string Title,
    string Version,
    string Format,
    string BasePath,
    IReadOnlyList<OpenApiEndpointDto> Endpoints,
    IReadOnlyList<string> Warnings,
    string? Text);

/// <param name="Id">Names the endpoint in an import, e.g. "GET /pets/{petId}".</param>
/// <param name="Path">The flow's path, without the prefix.</param>
/// <param name="Tag">The spec's first tag for it, which the UI groups by.</param>
public sealed record OpenApiEndpointDto(string Id, string Method, string Path, string Name, string? Tag, bool Deprecated);

/// <param name="Endpoints">Ids from the read answer; null imports every endpoint.</param>
/// <param name="PathPrefix">In front of every path; null uses the spec's own base path and "" uses none.</param>
/// <param name="UseExamples">Answer with the spec's examples where it has them, instead of fake data.</param>
/// <param name="OnConflict">skip | replace | keep, as for Import.</param>
/// <param name="Group">Group to put the flows in, made if it doesn't exist. Empty for none. Flows that are replaced stay in the group they're in.</param>
public sealed record OpenApiImportInput(string? Text, IReadOnlyList<string>? Endpoints = null, string? PathPrefix = null, bool UseExamples = false, string? OnConflict = null,
    bool CheckAnswers = false, string? Group = null);
