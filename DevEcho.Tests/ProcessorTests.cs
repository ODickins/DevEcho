using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using DevEcho.Server.Admin;
using static DevEcho.Tests.TestHelpers;

namespace DevEcho.Tests;

public sealed class ProcessorTests : IDisposable
{
    private readonly DevEchoFactory _factory = new();
    private readonly HttpClient _client;

    public ProcessorTests() => _client = _factory.CreateClient();

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    private static object Json(string template) => Body(template, "application/json");

    [Fact]
    public async Task A_branch_has_one_body_writer_and_unique_result_names()
    {
        var twoWriters = await _client.PostAsJsonAsync("/admin/api/flows", Flow("Two", "GET", "/two",
            Branch("B", null, Status(), Body("a"), Step("file-download", new { fileId = Guid.NewGuid() })), CatchAll(Status())), cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, twoWriters.StatusCode);
        Assert.Contains("one body writer", await twoWriters.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        var sameName = await _client.PostAsJsonAsync("/admin/api/flows", Flow("Hooks", "GET", "/hooks",
            Branch("B", null, Status(),
                Step("webhook", new { url = "http://localhost/a", saveAs = "crm" }),
                Step("webhook", new { url = "http://localhost/b", saveAs = "crm" })),
            CatchAll(Status())), cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, sameName.StatusCode);
        Assert.Contains("already saves as vars.crm", await sameName.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task File_download_sends_the_uploaded_file()
    {
        var bytes = new byte[] { 0x25, 0x50, 0x44, 0x46, 0x00, 0xFF, 0x10 };
        using var form = new MultipartFormDataContent();
        var part = new ByteArrayContent(bytes);
        part.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/pdf");
        form.Add(part, "file", "invoice.pdf");
        var upload = await _client.PostAsync("/admin/api/files", form, TestContext.Current.CancellationToken);
        var file = (await upload.Content.ReadFromJsonAsync<StoredFileDto>(cancellationToken: TestContext.Current.CancellationToken))!;
        Assert.Equal(bytes.Length, file.Size);

        await _client.CreateFlowAsync(Flow("Invoice", "GET", "/invoice/{id}",
            CatchAll(Status(), Step("file-download", new { fileId = file.Id, fileName = "invoice-{{ request.route.id }}.pdf" }))));

        var response = await _client.GetAsync("/invoice/2041", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(bytes, await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        Assert.Equal("application/pdf", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal("invoice-2041.pdf", response.Content.Headers.ContentDisposition!.FileNameStar);
    }

    [Fact]
    public async Task Webhook_reply_is_saved_in_vars_for_later_steps()
    {
        await _client.CreateFlowAsync(Flow("Carrier", "POST", "/carrier", CatchAll(Status("202"), Json("{ \"id\": \"c-{{ request.json.to }}\", \"state\": \"queued\" }"))));
        await _client.CreateFlowAsync(Flow("Send", "POST", "/send", CatchAll(Status(),
            Step("webhook", new
            {
                method = "POST",
                url = "http://localhost/carrier",
                headers = new[] { new { name = "Content-Type", value = "application/json" } },
                body = "{ \"to\": \"{{ request.json.to }}\" }",
                saveAs = "carrier",
                waitForResponse = true,
            }),
            Json("{ \"status\": {{ vars.carrier.status_code }}, \"id\": \"{{ vars.carrier.json.id }}\" }"))));

        var response = await _client.PostAsJsonAsync("/send", new { to = "447700900123" }, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("{ \"status\": 202, \"id\": \"c-447700900123\" }", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Store_keeps_values_between_requests_and_flows()
    {
        await _client.CreateFlowAsync(Flow("Send SMS", "POST", "/sms", CatchAll(Status(),
            Json("{ \"messageId\": \"m-{{ request.json.to }}\" }"),
            Step("store", new
            {
                storeName = "sms",
                scope = "all",
                key = "{{ request.json.to }}",
                actions = new object[]
                {
                    new { action = "increment", field = "calls", value = "" },
                    new { action = "set", field = "messageId", value = "{{ response.json.messageId }}" },
                },
            }))));
        await _client.CreateFlowAsync(Flow("Last SMS", "GET", "/sms/{to}/last", CatchAll(Status(),
            Json("{ \"last\": \"{{ store.sms[request.route.to].messageId ?? \"none\" }}\", \"calls\": {{ store.sms[request.route.to].calls ?? 0 }}, \"other\": \"{{ store.sms.nobody.messageId ?? \"none\" }}\" }"))));

        var firstRead = await _client.GetAsync("/sms/123/last", TestContext.Current.CancellationToken);
        Assert.True(firstRead.IsSuccessStatusCode, await firstRead.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal("{ \"last\": \"none\", \"calls\": 0, \"other\": \"none\" }", await firstRead.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        await _client.PostAsJsonAsync("/sms", new { to = "123" }, cancellationToken: TestContext.Current.CancellationToken);
        await _client.PostAsJsonAsync("/sms", new { to = "123" }, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("{ \"last\": \"m-123\", \"calls\": 2, \"other\": \"none\" }", await _client.GetStringAsync("/sms/123/last", TestContext.Current.CancellationToken));

        // store.set works inside a template too.
        await _client.CreateFlowAsync(Flow("Remember", "GET", "/remember/{v}", CatchAll(Status(), Body("{{ store.set \"notes\" \"k\" \"v\" request.route.v }}saved {{ store.notes.k.v }}"))));
        Assert.Equal("saved hello", await _client.GetStringAsync("/remember/hello", TestContext.Current.CancellationToken));

        var values = await _client.GetFromJsonAsync<JsonArray>("/admin/api/stores?name=sms", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(2, (int)values![0]!["data"]!["calls"]!);
        await _client.DeleteAsync("/admin/api/stores?name=sms", TestContext.Current.CancellationToken);
        Assert.Empty((await _client.GetFromJsonAsync<JsonArray>("/admin/api/stores?name=sms", cancellationToken: TestContext.Current.CancellationToken))!);
    }

    [Fact]
    public async Task Store_key_is_required_and_problems_are_explained()
    {
        // A fixed key keeps one shared record, so a plain counter just works.
        await _client.CreateFlowAsync(Flow("Count", "GET", "/count", CatchAll(Status(),
            Step("store", new { storeName = "counts", key = "all", actions = new[] { new { action = "increment", field = "n", value = "1" } } }),
            Body("{{ store.counts.all.n }}"))));
        await _client.GetStringAsync("/count", TestContext.Current.CancellationToken);
        Assert.Equal("2", await _client.GetStringAsync("/count", TestContext.Current.CancellationToken));

        // A key template that comes out empty fails with a message that names the key.
        await _client.CreateFlowAsync(Flow("Per id", "POST", "/per-id", CatchAll(Status(),
            Step("store", new { storeName = "ids", key = "{{ request.json.id }}", actions = new[] { new { action = "set", field = "seen", value = "true" } } }))));
        var failed = await _client.PostAsJsonAsync("/per-id", new { other = 1 }, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        var error = (await failed.Content.ReadFromJsonAsync<JsonObject>(cancellationToken: TestContext.Current.CancellationToken))!;
        Assert.Contains("{{ request.json.id }}", (string)error["errorMessage"]!);
        Assert.Null(error["devEchoError"]);

        // Saving catches a missing key, a missing field name and a non-number for Add to.
        var bad = await _client.PostAsJsonAsync("/admin/api/flows", Flow("Bad store", "GET", "/bad-store", CatchAll(Status(),
            Step("store", new { storeName = "x", key = "", actions = new[]
            {
                new { action = "increment", field = "", value = "1" },
                new { action = "increment", field = "n", value = "one" },
            } }))), cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        var problems = (await bad.Content.ReadFromJsonAsync<JsonObject>(cancellationToken: TestContext.Current.CancellationToken))!["errors"]!.AsObject();
        Assert.Contains(problems, p => p.Key.EndsWith(".key"));
        Assert.Contains(problems, p => p.Key.EndsWith("actions[0].field"));
        Assert.Contains(problems, p => p.Key.EndsWith("actions[1].value"));
    }

    [Fact]
    public async Task Store_transactions_commit_or_roll_back()
    {
        object Increment() => Step("store", new { storeName = "tx", key = "k", actions = new[] { new { action = "increment", field = "n", value = "1" } } });

        await _client.CreateFlowAsync(Flow("Tx", "GET", "/tx/{mode}",
            Branch("Rollback", [Condition("route", "mode", "equals", "rollback")], Status(),
                Step("store-transaction", new { action = "begin", atEnd = "commit" }), Increment(),
                Step("store-transaction", new { action = "rollback" }), Body("n={{ store.tx.k.n ?? 0 }}")),
            Branch("Fails", [Condition("route", "mode", "equals", "fails")], Status(),
                Step("store-transaction", new { action = "begin", atEnd = "commitUnlessFailed" }), Increment(),
                Step("fault-injection", new { when = "always", fault = "error", status = 503 })),
            Branch("Commit", [Condition("route", "mode", "equals", "commit")], Status(),
                Step("store-transaction", new { action = "begin", atEnd = "commitUnlessFailed" }), Increment(),
                Body("inside n={{ store.tx.k.n }}")),
            CatchAll(Status(), Increment(), Body("plain"))));

        Assert.Equal("n=0", await _client.GetStringAsync("/tx/rollback", TestContext.Current.CancellationToken));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await _client.GetAsync("/tx/fails", TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal("inside n=1", await _client.GetStringAsync("/tx/commit", TestContext.Current.CancellationToken));
        Assert.Equal("plain", await _client.GetStringAsync("/tx/none", TestContext.Current.CancellationToken)); // no transaction: saved straight away
        Assert.Equal("inside n=3", await _client.GetStringAsync("/tx/commit", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Fault_injection_can_fire_every_nth_request()
    {
        await _client.CreateFlowAsync(Flow("Flaky", "GET", "/flaky", CatchAll(Status(),
            Step("fault-injection", new { when = "nth", everyN = 3, fault = "error", status = 429, body = "{ \"error\": \"slow down\" }", retryAfter = "5" }),
            Body("ok"))));

        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 6; i++)
        {
            statuses.Add((await _client.GetAsync("/flaky", TestContext.Current.CancellationToken)).StatusCode);
        }

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.TooManyRequests, HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.TooManyRequests], statuses);
        var page = await _client.WaitForHistoryAsync(6);
        var detail = await _client.GetFromJsonAsync<HistoryDetailDto>($"/admin/api/history/{page.Items.First(i => i.StatusCode == 429).Id}", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(2, detail!.Steps!.AsArray().Count); // the Scriban body was skipped
        Assert.StartsWith("Fault fired", (string?)detail.Steps![1]!["note"]);
    }

    [Fact]
    public async Task Validate_request_checks_a_json_schema_and_an_openapi_description()
    {
        await _client.CreateFlowAsync(Flow("Validated", "POST", "/validated", CatchAll(Status(),
            Step("validate-request", new
            {
                mode = "jsonSchema",
                requiredHeaders = "X-ApiKey",
                schema = "{ \"type\": \"object\", \"required\": [\"to\"], \"properties\": { \"to\": { \"type\": \"string\", \"pattern\": \"^\\\\+[0-9]+$\" } } }",
                onFailure = "stop",
                failureStatus = 422,
                failureBody = "{ \"count\": {{ validation.errors.size }}, \"errors\": {{ validation.errors | to_json }} }",
            }),
            Body("ok"))));

        using var bad = new HttpRequestMessage(HttpMethod.Post, "/validated") { Content = JsonContent.Create(new { to = "abc" }) };
        var badResponse = await _client.SendAsync(bad, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, badResponse.StatusCode);
        var badBody = await badResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True(badBody.StartsWith("{ \"count\": 2,"), badBody);

        using var good = new HttpRequestMessage(HttpMethod.Post, "/validated") { Content = JsonContent.Create(new { to = "+44123" }) };
        good.Headers.Add("X-ApiKey", "123");
        Assert.Equal("ok", await (await _client.SendAsync(good, TestContext.Current.CancellationToken)).Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        const string openApi = """
            openapi: 3.0.0
            info: { title: Pets, version: "1" }
            paths:
              /pets/{id}:
                put:
                  parameters:
                    - { name: id, in: path, required: true, schema: { type: string } }
                    - { name: X-Owner, in: header, required: true, schema: { type: string } }
                  requestBody:
                    required: true
                    content:
                      application/json:
                        schema: { $ref: '#/components/schemas/Pet' }
            components:
              schemas:
                Pet:
                  type: object
                  required: [name]
                  properties:
                    name: { type: string }
            """;
        await _client.CreateFlowAsync(Flow("Pets", "PUT", "/pets/{id}", CatchAll(Status(),
            Step("validate-request", new { mode = "openApi", openApi, onFailure = "400" }), Body("ok"))));

        var invalid = await _client.PutAsJsonAsync("/pets/1", new { age = 3 }, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(invalid.StatusCode == HttpStatusCode.BadRequest, await invalid.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var details = await invalid.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("X-Owner", details);
        Assert.Contains("name", details);

        using var valid = new HttpRequestMessage(HttpMethod.Put, "/pets/1") { Content = JsonContent.Create(new { name = "Rex" }) };
        valid.Headers.Add("X-Owner", "me");
        Assert.Equal(HttpStatusCode.OK, (await _client.SendAsync(valid, TestContext.Current.CancellationToken)).StatusCode);
    }

    [Fact]
    public async Task Proxy_forwards_and_records_replies_as_draft_branches()
    {
        await _client.CreateFlowAsync(Flow("Real", "GET", "/real/{**rest}", CatchAll(
            new { statusCode = "201", headers = new[] { new { name = "X-Real", value = "yes" }, new { name = "Content-Type", value = "application/json" } } },
            Json("{ \"path\": \"{{ request.path }}\", \"q\": \"{{ request.query.q }}\" }"))));
        var proxy = await _client.CreateFlowAsync(Flow("Proxy", "GET", "/api/{**rest}", CatchAll(Status(),
            Step("proxy", new { baseUrl = "http://localhost", pathMode = "rewrite", path = "/real/{{ request.route.rest }}", useUpstreamStatus = true, recordReplies = true }))));

        var response = await _client.GetAsync("/api/users/7?q=x", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("yes", response.Headers.GetValues("X-Real").Single());
        Assert.Equal("{ \"path\": \"/real/users/7\", \"q\": \"x\" }", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        var flow = (await _client.GetFromJsonAsync<FlowDto>($"/admin/api/flows/{proxy.Id}", cancellationToken: TestContext.Current.CancellationToken))!;
        var draft = Assert.Single(flow.Branches, b => b.IsDraft);
        Assert.False(draft.Enabled);
        Assert.Equal("Recorded GET /api/users/7?q=x → 201", draft.Name);
        Assert.True(flow.Branches[^1].IsCatchAll);

        // Keeping the draft (switching it on) makes it answer without calling upstream.
        var input = new
        {
            flow.Name, flow.Method, flow.PathTemplate, flow.Priority, flow.Enabled,
            branches = flow.Branches.Select(b => b.IsDraft ? b with { Enabled = true, IsDraft = false } : b).ToList(),
        };
        (await _client.PutAsJsonAsync($"/admin/api/flows/{proxy.Id}", input, cancellationToken: TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();
        var replay = await _client.GetAsync("/api/users/7?q=x", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.Equal("{ \"path\": \"/real/users/7\", \"q\": \"x\" }", await replay.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Callback_later_calls_out_after_responding_and_is_linked_in_history()
    {
        await _client.CreateFlowAsync(Flow("Receipts", "POST", "/receipts", CatchAll(Status("204"))));
        await _client.CreateFlowAsync(Flow("Send", "POST", "/send-later", CatchAll(Status("202"),
            Step("callback-later", new
            {
                method = "POST",
                url = "http://localhost/receipts",
                headers = new[] { new { name = "Content-Type", value = "application/json" } },
                body = "{ \"for\": \"{{ request.id }}\" }",
                delayMs = 10,
            }))));

        Assert.Equal(HttpStatusCode.Accepted, (await _client.PostAsync("/send-later", null, TestContext.Current.CancellationToken)).StatusCode);

        // The original request, the receipt request DevEcho received, and the callback entry.
        var page = await _client.WaitForHistoryAsync(3);
        var callback = Assert.Single(page.Items, i => i.Kind == "callback");
        Assert.Equal(204, callback.StatusCode);
        var detail = (await _client.GetFromJsonAsync<HistoryDetailDto>($"/admin/api/history/{callback.Id}", cancellationToken: TestContext.Current.CancellationToken))!;
        var parent = (await _client.GetFromJsonAsync<HistoryDetailDto>($"/admin/api/history/{detail.ParentId}", cancellationToken: TestContext.Current.CancellationToken))!;
        Assert.Equal("/send-later", parent.Path);
        Assert.Equal(callback.Id, Assert.Single(parent.Callbacks).Id);
    }

    [Fact]
    public async Task Stats_count_requests_errors_and_busiest_flows()
    {
        await _client.CreateFlowAsync(Flow("Stats ok", "GET", "/stats-ok", CatchAll(Status("200"))));
        await _client.CreateFlowAsync(Flow("Stats bad", "GET", "/stats-bad", CatchAll(Status("500"))));
        for (var i = 0; i < 3; i++)
        {
            await _client.GetAsync("/stats-ok", TestContext.Current.CancellationToken);
        }

        await _client.GetAsync("/stats-bad", TestContext.Current.CancellationToken);
        await _client.GetAsync("/stats-nothing-here", TestContext.Current.CancellationToken);
        await _client.WaitForHistoryAsync(5);

        var stats = (await _client.GetFromJsonAsync<StatsDto>("/admin/api/stats?range=1h", cancellationToken: TestContext.Current.CancellationToken))!;
        Assert.Equal(5, stats.Current.Requests);
        Assert.Equal(1, stats.Current.FallbackHits);
        Assert.Equal(2, stats.Current.ActiveFlows);
        Assert.Equal(0.4, stats.Current.ErrorRate, 3);
        Assert.Equal(60, stats.Buckets.Count);
        Assert.Equal(5, stats.Buckets.Sum(b => b.Requests));
        Assert.Equal(3, stats.Status.Success);
        Assert.Equal("Stats ok", stats.BusiestFlows[0].Name);
    }

    [Fact]
    public async Task Debugger_steps_through_shows_state_and_accepts_edits()
    {
        var flow = Flow("Debug me", "POST", "/debug-me", CatchAll(Status("200"),
            Step("set-variables", new { variables = new[] { new { name = "who", value = "request.json.name" } } }),
            Step("webhook", new { url = "http://localhost/nowhere", saveAs = "hook" }),
            Json("{ \"hello\": \"{{ vars.who }}\", \"hook\": {{ vars.hook.status_code }} }")));
        var request = new { method = "POST", path = "/debug-me", headers = new[] { new { name = "Content-Type", value = "application/json" } }, body = "{ \"name\": \"Ada\" }" };

        var start = await (await _client.PostAsJsonAsync("/admin/api/debug", new { flow, request, fakeOutsideCalls = true }, cancellationToken: TestContext.Current.CancellationToken)).Content.ReadFromJsonAsync<DebugSessionDto>(cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(4, start!.Processors.Count);
        Assert.Equal(0, start.Position);
        Assert.Equal("Ada", (string?)start.State["request"]!["json"]!["name"]);

        DebugSessionDto Next(DebugSessionDto s) =>
            _client.PostAsync($"/admin/api/debug/{s.SessionId}/step", null).Result.Content.ReadFromJsonAsync<DebugSessionDto>().Result!;

        var afterSetup = Next(start);
        var afterVars = Next(afterSetup);
        Assert.Equal("Ada", (string?)afterVars.State["vars"]!["who"]);

        // Inject state before the next step.
        var edited = await (await _client.PutAsJsonAsync($"/admin/api/debug/{start.SessionId}/state", new { vars = new { who = "Grace" } }, cancellationToken: TestContext.Current.CancellationToken))
            .Content.ReadFromJsonAsync<DebugSessionDto>(cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("Grace", (string?)edited!.State["vars"]!["who"]);

        var afterHook = Next(edited);
        Assert.True((bool)afterHook.State["vars"]!["hook"]!["faked"]!);
        var done = Next(afterHook);
        Assert.True(done.Finished);
        Assert.Equal("{ \"hello\": \"Grace\", \"hook\": 200 }", (string?)done.State["response"]!["body"]);
        await _client.DeleteAsync($"/admin/api/debug/{start.SessionId}", TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Send_email_talks_smtp_and_passwords_are_stored_encrypted()
    {
        using var smtp = new FakeSmtpServer();
        var result = await (await _client.PostAsJsonAsync("/admin/api/processors/send-email/test", new
        {
            settings = new
            {
                host = "127.0.0.1", port = smtp.Port, security = "none", from = "DevEcho <a@devecho.local>",
                to = "{{ request.json.to }}", subject = "Hi {{ request.json.name }}", body = "Body for {{ request.json.name }}",
            },
            request = new { method = "POST", path = "/x", headers = new[] { new { name = "Content-Type", value = "application/json" } }, body = "{ \"to\": \"dev@devecho.local\", \"name\": \"Ada\" }" },
        }, cancellationToken: TestContext.Current.CancellationToken)).Content.ReadFromJsonAsync<EmailTestResultDto>(cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result!.Sent, result.Error);
        Assert.Contains("Subject: Hi Ada", smtp.Received);
        Assert.Contains("dev@devecho.local", smtp.Received);

        var saved = await _client.CreateFlowAsync(Flow("Mail", "POST", "/mail", CatchAll(Status(),
            Step("send-email", new { host = "127.0.0.1", port = smtp.Port, security = "none", auth = true, username = "u", password = "secret", to = "a@b.c" }))));
        var password = (string?)saved.Branches[0].Processors![1].Settings!["password"];
        Assert.StartsWith("enc:", password);
        Assert.DoesNotContain("secret", password);
    }

    [Fact]
    public async Task Rate_limit_returns_429_per_key()
    {
        await _client.CreateFlowAsync(Flow("Limited", "GET", "/limited", CatchAll(Status(),
            Step("rate-limit", new { key = "{{ request.headers[\"x-apikey\"] }}", limit = 2, windowSeconds = 60 }), Body("ok"))));

        async Task<HttpResponseMessage> Call(string key)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/limited");
            request.Headers.Add("X-ApiKey", key);
            return await _client.SendAsync(request);
        }

        Assert.Equal(HttpStatusCode.OK, (await Call("a")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Call("a")).StatusCode);
        var limited = await Call("a");
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.True(limited.Headers.Contains("Retry-After"));
        Assert.Equal(HttpStatusCode.OK, (await Call("b")).StatusCode);
    }

    [Fact]
    public async Task Sequence_cycles_through_responses()
    {
        await _client.CreateFlowAsync(Flow("Poll", "GET", "/poll", CatchAll(Status(),
            Step("sequence", new
            {
                mode = "stopAtLast",
                responses = new[]
                {
                    new { status = "202", contentType = "application/json", body = "{ \"state\": \"pending\" }" },
                    new { status = "200", contentType = "application/json", body = "{ \"state\": \"done\" }" },
                },
            }))));

        Assert.Equal(HttpStatusCode.Accepted, (await _client.GetAsync("/poll", TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal("{ \"state\": \"done\" }", await _client.GetStringAsync("/poll", TestContext.Current.CancellationToken));
        Assert.Equal("{ \"state\": \"done\" }", await _client.GetStringAsync("/poll", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Fake_data_is_stable_for_the_same_seed()
    {
        await _client.CreateFlowAsync(Flow("People", "GET", "/people/{id}", CatchAll(Status(),
            Step("fake-data", new { locale = "en_GB", seed = "{{ request.route.id }}", saveAs = "person", values = new[] { new { name = "name", kind = "fullName" }, new { name = "email", kind = "email" } } }),
            Body("{{ vars.person.name }}|{{ vars.person.email }}|{{ fake.uuid | string.size }}"))));

        var first = await _client.GetStringAsync("/people/7", TestContext.Current.CancellationToken);
        var again = await _client.GetStringAsync("/people/7", TestContext.Current.CancellationToken);
        var other = await _client.GetStringAsync("/people/8", TestContext.Current.CancellationToken);
        Assert.Equal(first.Split('|')[0], again.Split('|')[0]);
        Assert.NotEqual(first.Split('|')[1], other.Split('|')[1]);
        Assert.Contains("@", first.Split('|')[1]);
        Assert.Equal("36", first.Split('|')[2]);
    }

    [Fact]
    public async Task Fake_data_catalogue_comes_from_bogus_by_reflection()
    {
        var types = (await _client.GetFromJsonAsync<JsonArray>("/admin/api/processors", cancellationToken: TestContext.Current.CancellationToken))!;
        var fake = types.First(t => t!["type"]!.GetValue<string>() == "fake-data")!;
        var kind = fake["fields"]!.AsArray().First(f => f!["key"]!.GetValue<string>() == "values")!["columns"]!.AsArray()
            .First(c => c!["key"]!.GetValue<string>() == "kind")!;
        var options = kind["options"]!.AsArray().Select(o => o!.GetValue<string>()).ToList();
        var labels = kind["optionLabels"]!.AsArray().Select(o => o!.GetValue<string>()).ToList();
        Assert.Equal("groupedSelect", kind["kind"]!.GetValue<string>());
        Assert.Contains("vehicle.vin", options);
        Assert.Contains("Vehicle › VIN", labels);
        Assert.Contains(options, o => o.StartsWith("system."));
        Assert.True(options.Count > 100, $"Only {options.Count} generators");

        await _client.CreateFlowAsync(Flow("Cars", "GET", "/cars/{id}", CatchAll(Status(),
            Step("fake-data", new { seed = "{{ request.route.id }}", saveAs = "car", values = new[] { new { name = "vin", kind = "vehicle.vin" }, new { name = "make", kind = "vehicle.manufacturer" } } }),
            Body("{{ vars.car.vin }}|{{ vars.car.make }}|{{ fake.vehicle.vin | string.size }}"))));

        var parts = (await _client.GetStringAsync("/cars/1", TestContext.Current.CancellationToken)).Split('|');
        Assert.Equal(17, parts[0].Length);
        Assert.False(string.IsNullOrWhiteSpace(parts[1]));
        Assert.Equal("17", parts[2]);
        Assert.Equal(parts[0], (await _client.GetStringAsync("/cars/1", TestContext.Current.CancellationToken)).Split('|')[0]);
    }

    [Fact]
    public async Task Fake_data_makes_lists_with_fixed_or_seeded_random_counts()
    {
        await _client.CreateFlowAsync(Flow("Fleet", "GET", "/fleet/{id}", CatchAll(Status(),
            Step("fake-data", new { saveAs = "cars", shape = "list", countMode = "fixed", count = 3, values = new[] { new { name = "vin", kind = "vehicle.vin" } } }),
            Step("fake-data", new { seed = "{{ request.route.id }}", saveAs = "people", shape = "list", countMode = "range", min = 2, max = 8, values = new[] { new { name = "name", kind = "person.fullName" } } }),
            Body("{{ vars.cars.size }}|{{ for car in vars.cars }}{{ car.vin | string.size }},{{ end }}|{{ vars.people.size }}|{{ to_json vars.people }}"))));

        var parts = (await _client.GetStringAsync("/fleet/7", TestContext.Current.CancellationToken)).Split('|');
        Assert.Equal("3", parts[0]);
        Assert.Equal("17,17,17,", parts[1]);
        var people = int.Parse(parts[2]);
        Assert.InRange(people, 2, 8);
        var json = JsonNode.Parse(parts[3])!.AsArray();
        Assert.Equal(people, json.Count);
        Assert.False(string.IsNullOrWhiteSpace(json[0]!["name"]!.GetValue<string>()));
        Assert.Equal(parts[3], (await _client.GetStringAsync("/fleet/7", TestContext.Current.CancellationToken)).Split('|')[3]);
    }

    [Fact]
    public async Task Auth_check_validates_jwt_basic_and_api_keys()
    {
        const string secret = "a-test-secret-that-is-long-enough-123";
        await _client.CreateFlowAsync(Flow("Secure", "GET", "/secure/{mode}",
            Branch("JWT", [Condition("route", "mode", "equals", "jwt")], Status(),
                Step("auth-check", new { mode = "jwt", signing = "hs256", secret, issuer = "devecho" }), Body("hi {{ vars.auth.subject }} {{ vars.auth.claims.role }}")),
            Branch("Basic", [Condition("route", "mode", "equals", "basic")], Status(),
                Step("auth-check", new { mode = "basic", users = new[] { new { username = "dev", password = "pw" } } }), Body("hi {{ vars.auth.subject }}")),
            CatchAll(Status(), Step("auth-check", new { mode = "apiKey", headerName = "X-ApiKey", apiKeys = "123, 456" }), Body("key ok"))));

        var handler = new Microsoft.IdentityModel.JsonWebTokens.JsonWebTokenHandler();
        var token = handler.CreateToken(new Microsoft.IdentityModel.Tokens.SecurityTokenDescriptor
        {
            Issuer = "devecho",
            Claims = new Dictionary<string, object> { ["sub"] = "ada", ["role"] = "admin" },
            Expires = DateTime.UtcNow.AddMinutes(5),
            SigningCredentials = new Microsoft.IdentityModel.Tokens.SigningCredentials(
                new Microsoft.IdentityModel.Tokens.SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret)), "HS256"),
        });

        async Task<HttpResponseMessage> Get(string path, string? header, string? value)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            if (header is not null)
            {
                request.Headers.TryAddWithoutValidation(header, value);
            }

            return await _client.SendAsync(request);
        }

        Assert.Equal("hi ada admin", await (await Get("/secure/jwt", "Authorization", "Bearer " + token)).Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var noToken = await Get("/secure/jwt", null, null);
        Assert.Equal(HttpStatusCode.Unauthorized, noToken.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Get("/secure/jwt", "Authorization", "Bearer " + token[..^4] + "AAAA")).StatusCode);
        Assert.Equal("hi dev", await (await Get("/secure/basic", "Authorization", "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("dev:pw")))).Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Get("/secure/basic", "Authorization", "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("dev:no")))).StatusCode);
        Assert.Equal("key ok", await (await Get("/secure/key", "X-ApiKey", "456")).Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Get("/secure/key", "X-ApiKey", "999")).StatusCode);
    }

    [Fact]
    public async Task Cors_answers_preflights_and_adds_headers()
    {
        await _client.CreateFlowAsync(Flow("Api", "POST", "/cors-api", CatchAll(Status("201"),
            Step("cors", new { allowedOrigins = "http://localhost:3000", allowedMethods = "POST", allowedHeaders = "*", allowCredentials = true, maxAgeSeconds = 60 }),
            Body("made"))));

        using var preflight = new HttpRequestMessage(HttpMethod.Options, "/cors-api");
        preflight.Headers.Add("Origin", "http://localhost:3000");
        preflight.Headers.Add("Access-Control-Request-Method", "POST");
        preflight.Headers.Add("Access-Control-Request-Headers", "content-type, x-apikey");
        var answer = await _client.SendAsync(preflight, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, answer.StatusCode);
        Assert.Equal("http://localhost:3000", answer.Headers.GetValues("Access-Control-Allow-Origin").Single());
        Assert.Equal("content-type, x-apikey", answer.Headers.GetValues("Access-Control-Allow-Headers").Single());
        Assert.Equal("true", answer.Headers.GetValues("Access-Control-Allow-Credentials").Single());

        using var actual = new HttpRequestMessage(HttpMethod.Post, "/cors-api");
        actual.Headers.Add("Origin", "http://localhost:3000");
        var made = await _client.SendAsync(actual, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Created, made.StatusCode);
        Assert.Equal("http://localhost:3000", made.Headers.GetValues("Access-Control-Allow-Origin").Single());
        Assert.Equal("made", await made.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Static_file_serves_fixtures_and_refuses_paths_outside()
    {
        var root = _factory.FixturesPath;
        Directory.CreateDirectory(Path.Combine(root, "users"));
        await File.WriteAllTextAsync(Path.Combine(root, "users", "7.json"), "{ \"id\": 7 }", TestContext.Current.CancellationToken);

        await _client.CreateFlowAsync(Flow("Fixtures", "GET", "/fixtures/{**rest}", CatchAll(Status(), Step("static-file", new { path = "{{ request.route.rest }}" }))));

        var found = await _client.GetAsync("/fixtures/users/7.json", TestContext.Current.CancellationToken);
        Assert.Equal("{ \"id\": 7 }", await found.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal("application/json", found.Content.Headers.ContentType!.MediaType);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync("/fixtures/users/8.json", TestContext.Current.CancellationToken)).StatusCode);
        // Written out, a path leaving the fixtures folder is refused when saving...
        var refused = await _client.PostAsJsonAsync("/admin/api/flows", Flow("Escape", "GET", "/escape", CatchAll(Status(), Step("static-file", new { path = "../devecho.db" }))), cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("branches[0].processors[1].path", await refused.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        // ...and one that only comes out that way per request is refused when it runs.
        await _client.CreateFlowAsync(Flow("Escape", "GET", "/escape", CatchAll(Status(), Step("static-file", new { path = "{{ \"../devecho.db\" }}" }))));
        var escape = await _client.GetAsync("/escape", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.InternalServerError, escape.StatusCode);
        Assert.Contains("not a file inside the fixtures folder", await escape.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Store_transaction_locks_the_store_until_it_ends()
    {
        // The first request begins a transaction, reads the counter, waits, then writes it back plus one.
        // A plain increment from a second request has to wait, so neither update is lost.
        await _client.CreateFlowAsync(Flow("Slow", "GET", "/slow-tx", CatchAll(Status(),
            Step("store-transaction", new { action = "begin", atEnd = "commit" }),
            Step("set-variables", new { variables = new[] { new { name = "n", value = "(store.lock.k.n ?? 0) + 1" } } }),
            Step("delay", new { milliseconds = 400 }),
            Step("store", new { storeName = "lock", key = "k", actions = new[] { new { action = "set", field = "n", value = "{{ vars.n }}" } } }),
            Body("{{ vars.n }}"))));
        await _client.CreateFlowAsync(Flow("Quick", "GET", "/quick-inc", CatchAll(Status(),
            Step("store", new { storeName = "lock", key = "k", actions = new[] { new { action = "increment", field = "n", value = "1" } } }),
            Body("{{ store.lock.k.n }}"))));

        var slow = _client.GetStringAsync("/slow-tx", TestContext.Current.CancellationToken);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        var quick = await _client.GetStringAsync("/quick-inc", TestContext.Current.CancellationToken);
        Assert.Equal("1", await slow);
        Assert.Equal("2", quick);
    }

    /// <summary>Just enough SMTP to accept one message.</summary>
    private sealed class FakeSmtpServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly StringBuilder _received = new();

        public FakeSmtpServer()
        {
            _listener.Start();
            _ = Task.Run(AcceptAsync);
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        public string Received
        {
            get
            {
                lock (_received)
                {
                    return _received.ToString();
                }
            }
        }

        private async Task AcceptAsync()
        {
            try
            {
                using var client = await _listener.AcceptTcpClientAsync();
                await using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII);
                await using var writer = new StreamWriter(stream, Encoding.ASCII) { NewLine = "\r\n", AutoFlush = true };
                await writer.WriteLineAsync("220 fake ESMTP");
                var inData = false;
                while (await reader.ReadLineAsync() is { } line)
                {
                    if (inData)
                    {
                        if (line == ".")
                        {
                            inData = false;
                            await writer.WriteLineAsync("250 OK queued");
                            continue;
                        }

                        lock (_received)
                        {
                            _received.AppendLine(line);
                        }

                        continue;
                    }

                    var command = line.Split(' ')[0].ToUpperInvariant();
                    switch (command)
                    {
                        case "EHLO":
                            await writer.WriteLineAsync("250-fake");
                            await writer.WriteLineAsync("250 8BITMIME");
                            break;
                        case "DATA":
                            inData = true;
                            await writer.WriteLineAsync("354 go ahead");
                            break;
                        case "QUIT":
                            await writer.WriteLineAsync("221 bye");
                            return;
                        default:
                            lock (_received)
                            {
                                _received.AppendLine(line);
                            }

                            await writer.WriteLineAsync("250 OK");
                            break;
                    }
                }
            }
            catch (Exception)
            {
                // Test helper: the listener was stopped.
            }
        }

        public void Dispose() => _listener.Stop();
    }
}
