using System.Text;

namespace DevEcho.Server.Requests;

public static class RequestReader
{
    public static async Task<RequestData> ReadAsync(HttpContext context, CancellationToken cancellationToken)
    {
        var request = context.Request;
        request.EnableBuffering();

        byte[] bytes;
        using (var buffer = new MemoryStream())
        {
            await request.Body.CopyToAsync(buffer, cancellationToken);
            bytes = buffer.ToArray();
        }

        var body = Encoding.UTF8.GetString(bytes);
        request.Body.Position = 0;

        IReadOnlyDictionary<string, string[]>? form = null;
        if (request.HasFormContentType)
        {
            try
            {
                var formCollection = await request.ReadFormAsync(cancellationToken);
                form = formCollection.ToDictionary(
                    kv => kv.Key,
                    kv => kv.Value.Select(v => v ?? string.Empty).ToArray(),
                    StringComparer.OrdinalIgnoreCase);
            }
            catch (InvalidDataException)
            {
                // Malformed form body: keep the raw body and carry on.
            }
            finally
            {
                request.Body.Position = 0;
            }
        }

        return new RequestData
        {
            Method = request.Method,
            Path = request.Path.Value ?? "/",
            QueryString = request.QueryString.Value ?? string.Empty,
            Query = request.Query.ToDictionary(
                kv => kv.Key,
                kv => kv.Value.Select(v => v ?? string.Empty).ToArray(),
                StringComparer.OrdinalIgnoreCase),
            Headers = request.Headers.ToDictionary(
                kv => kv.Key.ToLowerInvariant(),
                kv => kv.Value.ToString(),
                StringComparer.OrdinalIgnoreCase),
            ContentType = request.ContentType,
            Body = body,
            BodyBytes = bytes,
            Form = form,
            RemoteIp = context.Connection.RemoteIpAddress?.ToString(),
            Scheme = request.Scheme,
            Host = request.Host.HasValue ? request.Host.Value : "localhost",
        };
    }
}
