using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace DevEcho.Testing;

public sealed partial class DevEchoClient
{
    /// <summary>Every record in a store, by key.</summary>
    /// <param name="name">The store's name.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    public Task<IReadOnlyList<DevEchoStoreEntry>> GetStoreAsync(string name, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return GetAsync<IReadOnlyList<DevEchoStoreEntry>>($"api/stores{Query(("name", name))}", cancellationToken);
    }

    /// <summary>One record from a store, read as your own type; null (or default) when it isn't there.</summary>
    /// <param name="name">The store's name.</param>
    /// <param name="key">The record's key.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <remarks>If several flows each keep a store of this name, use <see cref="GetStoreAsync"/> and pick by scope.</remarks>
    public async Task<T?> GetStoredAsync<T>(string name, string key, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        var matches = (await GetStoreAsync(name, cancellationToken).ConfigureAwait(false)).Where(e => e.Key == key).ToList();
        return matches.Count switch
        {
            0 => default,
            1 => matches[0].Data.Deserialize<T>(Json),
            _ => throw new DevEchoException($"{matches.Count} flows keep their own store called \"{Clean(name)}\" with this key. Use GetStoreAsync and pick by Scope."),
        };
    }

    /// <summary>Empties one store.</summary>
    /// <param name="name">The store's name.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    public Task ClearStoreAsync(string name, CancellationToken cancellationToken = default)
    {
        // Without a name DevEcho would clear every store.
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return DeleteAsync($"api/stores{Query(("name", name))}", cancellationToken);
    }

    /// <summary>Every flow.</summary>
    /// <param name="cancellationToken">Cancels the request.</param>
    public Task<IReadOnlyList<DevEchoFlow>> GetFlowsAsync(CancellationToken cancellationToken = default) =>
        GetAsync<IReadOnlyList<DevEchoFlow>>("api/flows", cancellationToken);

    /// <summary>Loads flows from a file made with Export on the Flows page.</summary>
    /// <param name="path">The file.</param>
    /// <param name="onConflict">What to do when a flow with the same method and path is there already.</param>
    /// <param name="cancellationToken">Cancels the import.</param>
    /// <exception cref="DevEchoException">DevEcho turned at least one flow down. The others were loaded.</exception>
    public async Task<DevEchoImportResult> ImportFlowsFromFileAsync(string path, DevEchoImportConflict onConflict = DevEchoImportConflict.Replace,
        CancellationToken cancellationToken = default) =>
        await ImportFlowsAsync(await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false), onConflict, cancellationToken).ConfigureAwait(false);

    /// <summary>Loads flows from JSON: the array that Export on the Flows page makes.</summary>
    /// <param name="json">A JSON array of flows.</param>
    /// <param name="onConflict">What to do when a flow with the same method and path is there already.</param>
    /// <param name="cancellationToken">Cancels the import.</param>
    /// <exception cref="DevEchoException">DevEcho turned at least one flow down. The others were loaded.</exception>
    public async Task<DevEchoImportResult> ImportFlowsAsync(string json, DevEchoImportConflict onConflict = DevEchoImportConflict.Replace,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        var conflict = onConflict switch
        {
            DevEchoImportConflict.Replace => "replace",
            DevEchoImportConflict.Skip => "skip",
            DevEchoImportConflict.KeepBoth => "keep",
            _ => throw new ArgumentOutOfRangeException(nameof(onConflict)),
        };
        using var content = new StringContent(json, Encoding.UTF8, new MediaTypeHeaderValue("application/json", "utf-8"));
        using var response = await SendAsync(HttpMethod.Post, $"api/flows/import{Query(("onConflict", conflict))}", content, cancellationToken).ConfigureAwait(false);
        var answer = await ReadAsync<ImportAnswer>(response, cancellationToken).ConfigureAwait(false);
        return answer.Problems is { Count: > 0 } problems
            ? throw new DevEchoException("DevEcho didn't accept every flow:" + List(
                problems.SelectMany(p => p.Errors.SelectMany(e => e.Value.Select(text => $"{Clean(p.Name ?? $"flow {p.Index + 1}")}, {Clean(e.Key)}: {Clean(text)}"))),
                problems.Sum(p => p.Errors.Sum(e => e.Value.Length))))
            : new DevEchoImportResult(answer.Created, answer.Replaced, answer.Skipped);
    }

    /// <summary>Deletes a flow.</summary>
    /// <param name="id">The flow's id.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    public Task DeleteFlowAsync(Guid id, CancellationToken cancellationToken = default) => DeleteAsync($"api/flows/{id}", cancellationToken);

    private sealed record ImportAnswer(
        IReadOnlyList<string> Created, IReadOnlyList<string> Replaced, IReadOnlyList<string> Skipped, IReadOnlyList<ImportProblem>? Problems);

    private sealed record ImportProblem(int Index, string? Name, Dictionary<string, string[]> Errors);
}
