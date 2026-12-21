using System.Net.WebSockets;
using System.Text;
using DevEcho.Server.Processing;

namespace DevEcho.Server.Echo;

/// <summary>What the WebSocket step decided the connection should do once it is upgraded.</summary>
public sealed class WebSocketPlan
{
    /// <summary>Sent as soon as the connection opens; null for none.</summary>
    public string? Greeting { get; init; }

    /// <summary>The reply to one message from the caller: null sends nothing; <see cref="WebSocketReply.Close"/> ends the connection.</summary>
    public required Func<string, WebSocketReply> Reply { get; init; }

    /// <summary>A message to push every <see cref="Interval"/>, given the tick number (from 1). Null for none.</summary>
    public Func<int, string?>? Tick { get; init; }

    public TimeSpan Interval { get; init; }

    /// <summary>Close when the caller sends nothing for this long.</summary>
    public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Close after this long whatever happens.</summary>
    public TimeSpan MaxDuration { get; init; } = TimeSpan.FromMinutes(10);
}

/// <summary>A reply to one WebSocket message.</summary>
public sealed record WebSocketReply(string? Text, bool Close = false)
{
    public static readonly WebSocketReply None = new((string?)null);
}

/// <summary>Runs an upgraded connection by a <see cref="WebSocketPlan"/> and keeps a transcript for history.</summary>
public static class WebSocketSession
{
    private const int MaxMessageBytes = 1024 * 1024;
    private const int MaxTranscriptChars = 256 * 1024;

    public static async Task RunAsync(HttpContext http, ResponseData response, WebSocketPlan plan, CancellationToken cancellationToken)
    {
        var transcript = new StringBuilder();
        void Note(string direction, string text)
        {
            if (transcript.Length < MaxTranscriptChars)
            {
                transcript.Append(DateTime.UtcNow.ToString("HH:mm:ss.fff")).Append(' ').Append(direction).Append(' ').AppendLine(text);
            }
        }

        using var socket = await http.WebSockets.AcceptWebSocketAsync();
        using var session = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        session.CancelAfter(plan.MaxDuration);
        var sendLock = new SemaphoreSlim(1, 1);

        async Task SendAsync(string text)
        {
            await sendLock.WaitAsync(session.Token);
            try
            {
                await socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, session.Token);
                Note("→", text);
            }
            finally
            {
                sendLock.Release();
            }
        }

        Task ticker = Task.CompletedTask;
        try
        {
            if (!string.IsNullOrEmpty(plan.Greeting))
            {
                await SendAsync(plan.Greeting);
            }

            if (plan.Tick is { } tick && plan.Interval > TimeSpan.Zero)
            {
                ticker = Task.Run(async () =>
                {
                    for (var n = 1; !session.IsCancellationRequested && socket.State == WebSocketState.Open; n++)
                    {
                        await Task.Delay(plan.Interval, session.Token);
                        if (tick(n) is { Length: > 0 } text)
                        {
                            await SendAsync(text);
                        }
                    }
                }, session.Token);
            }

            var buffer = new byte[16 * 1024];
            while (socket.State == WebSocketState.Open && !session.IsCancellationRequested)
            {
                using var idle = CancellationTokenSource.CreateLinkedTokenSource(session.Token);
                idle.CancelAfter(plan.IdleTimeout);
                var message = await ReceiveAsync(socket, buffer, idle.Token);
                if (message is null)
                {
                    Note("×", "closed by the caller");
                    break;
                }

                Note("←", message);
                var reply = plan.Reply(message);
                if (reply.Text is { Length: > 0 } text)
                {
                    await SendAsync(text);
                }

                if (reply.Close)
                {
                    Note("×", "closed by the flow");
                    break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            Note("×", cancellationToken.IsCancellationRequested ? "caller went away" : "closed after the idle or maximum time");
        }
        catch (WebSocketException ex)
        {
            Note("×", ex.Message);
        }
        finally
        {
            await session.CancelAsync();
            try
            {
                await ticker;
            }
            catch (Exception)
            {
                // The ticker stops when the session ends.
            }

            if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                using var close = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                try
                {
                    await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Bye", close.Token);
                }
                catch (Exception)
                {
                    // Best effort.
                }
            }

            response.StatusCode = StatusCodes.Status101SwitchingProtocols;
            response.ContentType = "text/plain; charset=utf-8";
            response.SetBody(transcript.ToString());
        }
    }

    /// <summary>One whole text message, or null once the caller closes.</summary>
    private static async Task<string?> ReceiveAsync(WebSocket socket, byte[] buffer, CancellationToken cancellationToken)
    {
        using var message = new MemoryStream();
        while (true)
        {
            var result = await socket.ReceiveAsync(buffer, cancellationToken);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                return null;
            }

            message.Write(buffer, 0, result.Count);
            if (message.Length > MaxMessageBytes)
            {
                throw new WebSocketException("Message larger than 1 MB.");
            }

            if (result.EndOfMessage)
            {
                return result.MessageType == WebSocketMessageType.Binary
                    ? $"[{message.Length} bytes binary] {Convert.ToBase64String(message.ToArray())}"
                    : Encoding.UTF8.GetString(message.ToArray());
            }
        }
    }
}
