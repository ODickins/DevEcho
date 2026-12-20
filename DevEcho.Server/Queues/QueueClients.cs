using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace DevEcho.Server.Queues;

/// <summary>
/// Keeps broker connections (a Kafka producer, a RabbitMQ connection, a Service Bus sender, an SQS client) open between
/// requests, one per connection setting, so a step doesn't connect and sign in on every call. A connection that fails to
/// open isn't kept, and one that has closed is replaced. All are closed when the server stops.
/// </summary>
public sealed class QueueClients(ILogger<QueueClients> logger) : IAsyncDisposable
{
    private readonly ConcurrentDictionary<string, Lazy<Task<object>>> _clients = new(StringComparer.Ordinal);

    /// <summary>The open client for this connection, made with <paramref name="create"/> when there's none (or it closed).</summary>
    /// <param name="config">Everything the client is made from, secrets included; only its hash is kept as the key.</param>
    public async Task<T> GetAsync<T>(string kind, string config, Func<Task<T>> create, Func<T, bool>? isOpen = null)
        where T : class
    {
        var key = kind + ":" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(config)));
        for (var attempt = 0; ; attempt++)
        {
            var lazy = _clients.GetOrAdd(key, _ => new Lazy<Task<object>>(async () => await create()));
            T client;
            try
            {
                client = (T)await lazy.Value;
            }
            catch
            {
                _clients.TryRemove(new KeyValuePair<string, Lazy<Task<object>>>(key, lazy));
                throw;
            }

            if (isOpen is null || isOpen(client) || attempt > 0)
            {
                return client;
            }

            // Closed since we last used it (the broker restarted, say): forget it and open a new one.
            if (_clients.TryRemove(new KeyValuePair<string, Lazy<Task<object>>>(key, lazy)))
            {
                await CloseAsync(client);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var lazy in _clients.Values)
        {
            if (lazy.IsValueCreated && lazy.Value.IsCompletedSuccessfully)
            {
                await CloseAsync(lazy.Value.Result);
            }
        }

        _clients.Clear();
    }

    private async Task CloseAsync(object client)
    {
        try
        {
            switch (client)
            {
                case IAsyncDisposable asyncDisposable:
                    await asyncDisposable.DisposeAsync();
                    break;
                case IDisposable disposable:
                    disposable.Dispose();
                    break;
            }
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Closing a {Client} failed", client.GetType().Name);
        }
    }
}
