using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DevEcho.Server.Admin;
using static DevEcho.Tests.TestHelpers;

namespace DevEcho.Tests;

/// <summary>Export, import, bulk delete and the startup seed file (all the same JSON format).</summary>
public sealed class TransferTests : IDisposable
{
    private readonly DevEchoFactory _factory = new();
    private readonly HttpClient _client;

    public TransferTests() => _client = _factory.CreateClient();

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    private async Task<JsonArray> ExportAsync(params Guid[] ids)
    {
        var response = await _client.PostAsJsonAsync("/admin/api/flows/export", new { ids });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsArray();
    }

    private async Task<JsonObject> ImportAsync(JsonArray flows, string onConflict = "skip")
    {
        var response = await _client.PostAsync($"/admin/api/flows/import?onConflict={onConflict}",
            new StringContent(flows.ToJsonString(), System.Text.Encoding.UTF8, "application/json"));
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
        return JsonNode.Parse(body)!.AsObject();
    }

    [Fact]
    public async Task Export_then_delete_then_import_gives_working_flows_and_secrets_travel_as_env_references()
    {
        var login = await _client.CreateFlowAsync(Flow("Login", "POST", "/login", CatchAll(Status(),
            Step("issue-token", new { algorithm = "HS256", secret = "token-secret", subject = "{{ request.json.username }}", expiresInSeconds = 600, saveAs = "token" }),
            Body("{{ vars.token.access_token }}"))));
        var me = await _client.CreateFlowAsync(Flow("Who am I", "GET", "/me", CatchAll(Status(),
            Step("auth-check", new { mode = "jwt", signing = "hs256", secret = "token-secret", requireExpiry = true, onFailure = "401" }),
            Body("hi {{ vars.auth.subject }}"))));
        var other = await _client.CreateFlowAsync(Flow("Other", "GET", "/other", CatchAll(Status(), Body("other"))));

        var export = await ExportAsync(login.Id, me.Id);
        var text = export.ToJsonString();
        Assert.Equal(2, export.Count);
        Assert.DoesNotContain("token-secret", text);
        Assert.DoesNotContain("enc:", text);
        Assert.DoesNotContain("\"id\"", text);
        Assert.Contains("{{ env.DEVECHO_LOGIN_SECRET }}", text);
        Assert.Contains("{{ env.DEVECHO_WHO_AM_I_SECRET }}", text);

        var deleted = await _client.PostAsJsonAsync("/admin/api/flows/delete", new { ids = new[] { login.Id, me.Id } }, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(2, (int)(await deleted.Content.ReadFromJsonAsync<JsonObject>(cancellationToken: TestContext.Current.CancellationToken))!["deleted"]!);
        var left = (await _client.GetFromJsonAsync<JsonArray>("/admin/api/flows", cancellationToken: TestContext.Current.CancellationToken))!;
        Assert.Single(left);
        Assert.Equal(other.Id.ToString(), (string?)left[0]!["id"]);

        Environment.SetEnvironmentVariable("DEVECHO_LOGIN_SECRET", "from-env");
        Environment.SetEnvironmentVariable("DEVECHO_WHO_AM_I_SECRET", "from-env");
        try
        {
            var result = await ImportAsync(export);
            Assert.Equal(2, result["created"]!.AsArray().Count);
            Assert.Empty(result["problems"]!.AsArray());

            var token = await (await _client.PostAsJsonAsync("/login", new { username = "oli" }, cancellationToken: TestContext.Current.CancellationToken)).Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            using var request = new HttpRequestMessage(HttpMethod.Get, "/me");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            var response = await _client.SendAsync(request, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("hi oli", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        }
        finally
        {
            Environment.SetEnvironmentVariable("DEVECHO_LOGIN_SECRET", null);
            Environment.SetEnvironmentVariable("DEVECHO_WHO_AM_I_SECRET", null);
        }
    }

    [Fact]
    public async Task Uploaded_files_are_bundled_in_the_export_and_restored_on_import()
    {
        var bytes = new byte[] { 1, 2, 3, 250, 0, 9 };
        using var form = new MultipartFormDataContent();
        var part = new ByteArrayContent(bytes);
        part.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        form.Add(part, "file", "doc.pdf");
        var file = (await (await _client.PostAsync("/admin/api/files", form, TestContext.Current.CancellationToken)).Content.ReadFromJsonAsync<StoredFileDto>(cancellationToken: TestContext.Current.CancellationToken))!;
        var flow = await _client.CreateFlowAsync(Flow("Doc", "GET", "/doc", CatchAll(Status(), Step("file-download", new { fileId = file.Id }))));

        var export = await ExportAsync(flow.Id);
        var settings = export[0]!["branches"]![0]!["processors"]![1]!["settings"]!;
        Assert.Null(settings["fileId"]);
        Assert.Equal(Convert.ToBase64String(bytes), (string?)settings["file"]!["base64"]);

        await _client.PostAsJsonAsync("/admin/api/flows/delete", new { ids = new[] { flow.Id } }, cancellationToken: TestContext.Current.CancellationToken);
        await ImportAsync(export);

        var response = await _client.GetAsync("/doc", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(bytes, await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Import_skips_or_replaces_existing_routes_and_reports_bad_flows()
    {
        var flow = await _client.CreateFlowAsync(Flow("Ping", "GET", "/ping", CatchAll(Status(), Body("one"))));
        var export = await ExportAsync(flow.Id);
        export[0]!["branches"]![0]!["processors"]![1]!["settings"]!["template"] = "two";
        export.Add(JsonNode.Parse("""{ "name": "Broken", "method": "GET", "pathTemplate": "/admin/broken" }"""));

        var skipped = await ImportAsync(export.DeepClone().AsArray());
        Assert.Single(skipped["skipped"]!.AsArray());
        var problem = Assert.Single(skipped["problems"]!.AsArray());
        Assert.Equal("Broken", (string?)problem!["name"]);
        Assert.Equal("one", await _client.GetStringAsync("/ping", TestContext.Current.CancellationToken));

        var replaced = await ImportAsync(export.DeepClone().AsArray(), "replace");
        Assert.Single(replaced["replaced"]!.AsArray());
        Assert.Equal("two", await _client.GetStringAsync("/ping", TestContext.Current.CancellationToken));
        var flows = (await _client.GetFromJsonAsync<JsonArray>("/admin/api/flows", cancellationToken: TestContext.Current.CancellationToken))!;
        Assert.Single(flows);
        Assert.Equal(flow.Id.ToString(), (string?)flows[0]!["id"]);
    }

    [Fact]
    public async Task Seed_file_adds_flows_once_and_keeps_ui_edits_across_restarts()
    {
        var seed = Path.Combine(Path.GetTempPath(), "devecho-tests", $"seed-{Guid.NewGuid():N}.json");
        Directory.CreateDirectory(Path.GetDirectoryName(seed)!);
        await File.WriteAllTextAsync(seed, new JsonArray(
            JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(Flow("Seeded", "GET", "/seeded", CatchAll(Status(), Body("from seed")))))).ToJsonString(), TestContext.Current.CancellationToken);

        var database = Path.Combine(Path.GetTempPath(), "devecho-tests", $"seed-{Guid.NewGuid():N}.db");

        using (var firstHost = new SeedFactory(seed, database, "add"))
        using (var first = firstHost.CreateClient())
        {
            Assert.Equal("from seed", await first.GetStringAsync("/seeded", TestContext.Current.CancellationToken));
            var health = JsonNode.Parse(await first.GetStringAsync("/admin/health/startup", TestContext.Current.CancellationToken))!;
            Assert.Equal("Healthy", (string?)health["status"]);

            var flows = (await first.GetFromJsonAsync<JsonArray>("/admin/api/flows", cancellationToken: TestContext.Current.CancellationToken))!;
            var id = (string)flows[0]!["id"]!;
            var edited = await first.PutAsJsonAsync($"/admin/api/flows/{id}", Flow("Seeded", "GET", "/seeded", CatchAll(Status(), Body("edited"))), cancellationToken: TestContext.Current.CancellationToken);
            Assert.True(edited.IsSuccessStatusCode, await edited.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        }

        using (var secondHost = new SeedFactory(seed, database, "add"))
        using (var second = secondHost.CreateClient())
        {
            Assert.Equal("edited", await second.GetStringAsync("/seeded", TestContext.Current.CancellationToken));
            Assert.Single((await second.GetFromJsonAsync<JsonArray>("/admin/api/flows", cancellationToken: TestContext.Current.CancellationToken))!);
        }

        using (var thirdHost = new SeedFactory(seed, database, "replace"))
        using (var third = thirdHost.CreateClient())
        {
            Assert.Equal("from seed", await third.GetStringAsync("/seeded", TestContext.Current.CancellationToken));
            Assert.Single((await third.GetFromJsonAsync<JsonArray>("/admin/api/flows", cancellationToken: TestContext.Current.CancellationToken))!);
        }
    }

    private sealed class SeedFactory(string seedFile, string database, string mode) : Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
        {
            builder.UseSetting("DevEcho:DatabasePath", database);
            builder.UseSetting("DevEcho:SeedFile", seedFile);
            builder.UseSetting("DevEcho:SeedMode", mode);
            builder.UseSetting("DevEcho:Smtp:Enabled", "false");
        }
    }
}
