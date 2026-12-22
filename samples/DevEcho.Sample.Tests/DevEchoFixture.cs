using DevEcho.Testing;

[assembly: AssemblyFixture(typeof(DevEcho.Sample.Tests.DevEchoFixture))]

namespace DevEcho.Sample.Tests;

/// <summary>One client for every test. Loads the mocks the tests need before the first one runs.</summary>
public sealed class DevEchoFixture : IAsyncLifetime
{
    /// <summary>Where DevEcho runs: DEVECHO_URL, or the address docker compose uses.</summary>
    public static Uri Url { get; } = new(Environment.GetEnvironmentVariable("DEVECHO_URL") ?? "http://localhost:5080");

    /// <summary>The port of DevEcho's SMTP inbox: DEVECHO_SMTP_PORT, or 2525.</summary>
    public static int SmtpPort { get; } = int.Parse(Environment.GetEnvironmentVariable("DEVECHO_SMTP_PORT") ?? "2525");

    private string? _notRunning;

    public DevEchoClient DevEcho { get; } = new(Url);

    /// <summary>The app under test would normally make these calls. Here the tests make them, to stay short.</summary>
    public HttpClient App { get; } = new() { BaseAddress = Url };

    public async ValueTask InitializeAsync()
    {
        try
        {
            await DevEcho.WaitUntilReadyAsync(TimeSpan.FromSeconds(3));
        }
        catch (DevEchoException ex)
        {
            _notRunning = ex.Message;
            return;
        }

        await DevEcho.ImportFlowsFromFileAsync(Path.Combine(AppContext.BaseDirectory, "mocks", "orders.json"));

        // This may be a DevEcho you use for other things, so these tests clean up nothing but their own calls.
        // With a DevEcho of their own, call ResetAsync() before each test instead.
        await DevEcho.ResetCallsAsync("sample-place-order");
    }

    public void SkipUnlessRunning() => Assert.SkipWhen(_notRunning is not null, $"Start DevEcho first (docker compose up). {_notRunning}");

    public ValueTask DisposeAsync()
    {
        App.Dispose();
        DevEcho.Dispose();
        return ValueTask.CompletedTask;
    }
}
