using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Aspire.Hosting;
using DevEcho.Tests;

namespace DevEcho.Aspire.Hosting.Tests;

/// <summary>The seed file the Aspire integration builds is one the DevEcho server loads cleanly.</summary>
public sealed class SeedServerTests
{
    [Fact]
    public async Task Every_template_seeds_into_the_server_without_rejects()
    {
        var token = TestContext.Current.CancellationToken;
        var seed = await DevEchoSeedFile.BuildAsync(DevEchoTemplates.All.Select(DevEchoSeedSource.FromTemplate), token);
        var file = Path.Combine(Path.GetTempPath(), $"devecho-aspire-seed-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(file, seed, token);

        try
        {
            using var factory = new DevEchoFactory
            {
                ExtraSettings =
                {
                    ["DevEcho:SeedFile"] = file,
                    ["DevEcho:SeedMode"] = "replace",
                    ["DevEcho:TemplatesPath"] = Path.Combine(Path.GetTempPath(), "devecho-no-templates"),
                },
            };
            using var client = factory.CreateClient();

            var flows = await client.GetFromJsonAsync<JsonArray>("/admin/api/flows", token);
            Assert.Equal(DevEchoTemplates.All.Count, flows!.Count);

            var startup = await client.GetFromJsonAsync<JsonObject>("/admin/health/startup", token);
            Assert.Equal("Healthy", startup!["status"]!.GetValue<string>());

            // A seeded template answers: Postmark without its token header is refused, the way the real API does.
            using var response = await client.PostAsJsonAsync("/email", new { From = "a@example.com" }, token);
            Assert.False(response.IsSuccessStatusCode);
            Assert.True((int)response.StatusCode < 500);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public async Task Sample_AppHost_flows_answer_the_way_the_sample_API_calls_them()
    {
        var token = TestContext.Current.CancellationToken;
        var sampleFlows = Path.Combine(RepositoryRoot(), "samples", "DevEcho.Sample.AppHost", "mocks", "flows.json");
        var seed = await DevEchoSeedFile.BuildAsync(
            [DevEchoSeedSource.FromTemplate(DevEchoTemplates.Sms.Twilio), DevEchoSeedSource.FromFile(sampleFlows)], token);
        var file = Path.Combine(Path.GetTempPath(), $"devecho-aspire-sample-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(file, seed, token);

        try
        {
            using var factory = new DevEchoFactory { ExtraSettings = { ["DevEcho:SeedFile"] = file } };
            using var client = factory.CreateClient();

            var loyalty = await client.GetFromJsonAsync<JsonObject>("/loyalty/customers/42", token);
            Assert.Equal("42", loyalty!["customerId"]!.GetValue<string>());
            Assert.Equal(1250, loyalty["points"]!.GetValue<int>());

            const string sid = "ACtest00000000000000000000000000";
            using var sms = new HttpRequestMessage(HttpMethod.Post, $"/2010-04-01/Accounts/{sid}/Messages.json")
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["To"] = "+447700900123",
                    ["From"] = "+15005550006",
                    ["Body"] = "You have 1250 points.",
                }),
            };
            sms.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue(
                "Basic", Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(sid + ":not-a-real-token")));
            using var response = await client.SendAsync(sms, token);
            Assert.Equal(System.Net.HttpStatusCode.Created, response.StatusCode);
        }
        finally
        {
            File.Delete(file);
        }
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "DevEcho.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("No DevEcho.slnx above the test output.");
    }
}
