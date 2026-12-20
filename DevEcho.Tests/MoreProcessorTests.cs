using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using DevEcho.Server.Processing.Grpc;
using Microsoft.AspNetCore.Mvc.Testing;
using static DevEcho.Tests.TestHelpers;

namespace DevEcho.Tests;

/// <summary>
/// Round 7: Static body, Async job, Multipart response, Record and replay, Idempotency key, Weighted random, GraphQL,
/// SOAP / XML, WebSocket, gRPC, OAuth / OIDC server, Set cookie, Compress, Transform JSON, Log, Webhook signature, and
/// fixture uploads for Static file.
/// </summary>
public sealed class MoreProcessorTests : IDisposable
{
    private readonly DevEchoFactory _factory = new();
    private readonly HttpClient _client;

    public MoreProcessorTests() => _client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    [Fact]
    public async Task Static_body_sends_braces_untouched()
    {
        await _client.CreateFlowAsync(Flow("Static", "GET", "/static", CatchAll(Status(),
            Step("static-body", new { contentType = "text/plain", body = "{{ not scriban }} {% raw %}" }))));
        var response = await _client.GetAsync("/static", TestContext.Current.CancellationToken);
        Assert.Equal("{{ not scriban }} {% raw %}", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal("text/plain", response.Content.Headers.ContentType!.MediaType);
    }

    [Fact]
    public async Task Async_job_is_pending_then_done()
    {
        await _client.CreateFlowAsync(Flow("Start", "POST", "/reports", CatchAll(Status(),
            Step("async-job", new
            {
                mode = "start", jobUrl = "/reports/{{ job.id }}", pendingPolls = 2, resultStatus = 200,
                resultContentType = "application/json", resultBody = "{ \"name\": {{ to_json request.json.name }} }",
                acceptedBody = "{ \"id\": \"{{ job.id }}\" }",
            }))));
        await _client.CreateFlowAsync(Flow("Status", "GET", "/reports/{id}", CatchAll(Status(),
            Step("async-job", new { mode = "status", jobId = "{{ request.route.id }}", pendingStatus = 202, pendingBody = "pending {{ job.polls }}" }))));

        var start = await _client.PostAsJsonAsync("/reports", new { name = "Q4" }, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Accepted, start.StatusCode);
        var location = start.Headers.Location!.OriginalString;
        var id = (string)(await start.Content.ReadFromJsonAsync<JsonObject>(cancellationToken: TestContext.Current.CancellationToken))!["id"]!;
        Assert.Equal($"/reports/{id}", location);
        Assert.Equal(7, Guid.Parse(id).Version);

        var first = await _client.GetAsync(location, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        Assert.Equal("pending 1", await first.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal("pending 2", await _client.GetStringAsync(location, TestContext.Current.CancellationToken) is var s ? s : null);
        var done = await _client.GetAsync(location, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, done.StatusCode);
        Assert.Equal("Q4", (string)(await done.Content.ReadFromJsonAsync<JsonObject>(cancellationToken: TestContext.Current.CancellationToken))!["name"]!);

        var missing = await _client.GetAsync($"/reports/{Guid.CreateVersion7()}", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.NotNull((await missing.Content.ReadFromJsonAsync<JsonObject>(cancellationToken: TestContext.Current.CancellationToken))!["errorMessage"]);
    }

    [Fact]
    public async Task Multipart_response_builds_parts()
    {
        await _client.CreateFlowAsync(Flow("Multi", "GET", "/multi", CatchAll(Status(),
            Step("multipart-response", new
            {
                subtype = "form-data", boundary = "b0und",
                parts = new[]
                {
                    new { name = "meta", contentType = "application/json", fileName = "", body = "{ \"path\": \"{{ request.path }}\" }" },
                    new { name = "file", contentType = "text/plain", fileName = "a.txt", body = "hello" },
                },
            }))));
        var response = await _client.GetAsync("/multi", TestContext.Current.CancellationToken);
        Assert.Equal("multipart/form-data", response.Content.Headers.ContentType!.MediaType);
        var reader = new Microsoft.AspNetCore.WebUtilities.MultipartReader("b0und", await response.Content.ReadAsStreamAsync(TestContext.Current.CancellationToken));
        var first = (await reader.ReadNextSectionAsync(TestContext.Current.CancellationToken))!;
        Assert.Equal("{ \"path\": \"/multi\" }", await new StreamReader(first.Body).ReadToEndAsync(TestContext.Current.CancellationToken));
        var second = (await reader.ReadNextSectionAsync(TestContext.Current.CancellationToken))!;
        Assert.Contains("filename=\"a.txt\"", second.ContentDisposition);
        Assert.Equal("hello", await new StreamReader(second.Body).ReadToEndAsync(TestContext.Current.CancellationToken));
        Assert.Null(await reader.ReadNextSectionAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Record_and_replay_calls_once_then_replays()
    {
        await _client.CreateFlowAsync(Flow("Upstream", "ANY", "/up/{**rest}", CatchAll(Status(), Body("{{ guid }}"))));
        await _client.CreateFlowAsync(Flow("Recorder", "GET", "/rr/{**rest}", CatchAll(Status(),
            Step("record-replay", new { baseUrl = "http://localhost/up", mode = "replay", matchOn = "query", storeName = "recordings" }))));

        var first = await _client.GetStringAsync("/rr/items?x=1", TestContext.Current.CancellationToken);
        var second = await _client.GetStringAsync("/rr/items?x=1", TestContext.Current.CancellationToken);
        var other = await _client.GetStringAsync("/rr/items?x=2", TestContext.Current.CancellationToken);
        Assert.True(Guid.TryParse(first, out _), first);
        Assert.Equal(first, second);
        Assert.NotEqual(first, other);
    }

    [Fact]
    public async Task Idempotency_key_replays_rejects_and_checks_the_body()
    {
        await _client.CreateFlowAsync(Flow("Pay", "POST", "/payments", CatchAll(Status("201"),
            Step("idempotency-key", new { headerName = "Idempotency-Key", onRepeat = "replay", whenMissing = "reject", checkBody = true }),
            Body("{{ guid }}"))));

        async Task<HttpResponseMessage> Send(string? key, string body)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, "/payments") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            if (key is not null)
            {
                request.Headers.Add("Idempotency-Key", key);
            }

            return await _client.SendAsync(request);
        }

        var first = await Send("k1", "{\"amount\":5}");
        var again = await Send("k1", "{\"amount\":5}");
        Assert.Equal(HttpStatusCode.Created, again.StatusCode);
        Assert.Equal(await first.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), await again.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal("true", again.Headers.GetValues("Idempotent-Replayed").Single());
        Assert.False(first.Headers.Contains("Idempotent-Replayed"));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Send("k1", "{\"amount\":6}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(null, "{}")).StatusCode);
        Assert.NotEqual(await first.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), await (await Send("k2", "{\"amount\":5}")).Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Weighted_random_picks_by_weight()
    {
        await _client.CreateFlowAsync(Flow("Flaky", "GET", "/flaky", CatchAll(Status(),
            Step("weighted-random", new
            {
                outcomes = new object[]
                {
                    new { weight = 0, outcome = "continue", status = 200, delayMs = 0, body = "" },
                    new { weight = 100, outcome = "respond", status = 503, delayMs = 0, body = "{ \"errorMessage\": \"down\" }" },
                },
                saveAs = "pick",
            }),
            Body("fine"))));
        for (var i = 0; i < 5; i++)
        {
            var response = await _client.GetAsync("/flaky", TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Equal("down", (string)(await response.Content.ReadFromJsonAsync<JsonObject>(cancellationToken: TestContext.Current.CancellationToken))!["errorMessage"]!);
        }
    }

    [Fact]
    public async Task GraphQl_matches_operation_and_variables()
    {
        await _client.CreateFlowAsync(Flow("Gql", "POST", "/graphql", CatchAll(Status(),
            Step("graphql", new
            {
                operations = new[]
                {
                    new { operation = "GetUser", when = "vars.graphql.variables.id == \"1\"", data = "{ \"user\": { \"id\": \"1\", \"name\": \"Name\" } }", error = "" },
                    new { operation = "GetUser", when = "", data = "", error = "No user {{ vars.graphql.variables.id }}" },
                    new { operation = "*", when = "", data = "{ \"ok\": true }", error = "" },
                },
                noMatch = "error",
            }))));

        var hit = await _client.PostAsJsonAsync("/graphql", new { query = "query GetUser($id: ID!) { user(id: $id) { id name } }", variables = new { id = "1" } }, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("Name", (string)(await hit.Content.ReadFromJsonAsync<JsonObject>(cancellationToken: TestContext.Current.CancellationToken))!["data"]!["user"]!["name"]!);

        var miss = await _client.PostAsJsonAsync("/graphql", new { query = "query GetUser($id: ID!) { user(id: $id) { id } }", operationName = "GetUser", variables = new { id = "2" } }, cancellationToken: TestContext.Current.CancellationToken);
        var missJson = (await miss.Content.ReadFromJsonAsync<JsonObject>(cancellationToken: TestContext.Current.CancellationToken))!;
        Assert.Equal("No user 2", (string)missJson["errors"]![0]!["message"]!);
        Assert.Null(missJson["data"]);

        var batch = await _client.PostAsync("/graphql", new StringContent(
            """[ { "query": "mutation Save { save }" }, { "query": "{ things }" } ]""", Encoding.UTF8, "application/json"), TestContext.Current.CancellationToken);
        var answers = (await batch.Content.ReadFromJsonAsync<JsonArray>(cancellationToken: TestContext.Current.CancellationToken))!;
        Assert.Equal(2, answers.Count);
        Assert.True((bool)answers[1]!["data"]!["ok"]!);
    }

    [Fact]
    public async Task Soap_reads_xpath_values_and_answers_faults()
    {
        await _client.CreateFlowAsync(Flow("Soap", "POST", "/soap", CatchAll(Status(),
            Step("soap-xml", new
            {
                values = new[] { new { name = "id", xpath = "//Body/GetOrder/id" }, new { name = "lines", xpath = "//line" } },
                ignoreNamespaces = true, saveAs = "soap", onProblem = "fault", requireAll = true,
            }),
            Body("{{ vars.soap.operation }}|{{ vars.soap.values.id }}|{{ vars.soap.values.lines | array.size }}|{{ vars.soap.version }}"))));

        const string envelope = """
            <s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/" xmlns:o="urn:orders">
              <s:Body><o:GetOrder><o:id>42</o:id><o:line>a</o:line><o:line>b</o:line></o:GetOrder></s:Body>
            </s:Envelope>
            """;
        var ok = await _client.PostAsync("/soap", new StringContent(envelope, Encoding.UTF8, "text/xml"), TestContext.Current.CancellationToken);
        Assert.Equal("GetOrder|42|2|1.1", await ok.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        var broken = await _client.PostAsync("/soap", new StringContent("<s:Envelope", Encoding.UTF8, "text/xml"), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.InternalServerError, broken.StatusCode);
        var fault = await broken.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("<faultcode>soap:Client</faultcode>", fault);

        var missing = await _client.PostAsync("/soap", new StringContent(
            """<e:Envelope xmlns:e="http://www.w3.org/2003/05/soap-envelope"><e:Body><GetOrder /></e:Body></e:Envelope>""",
            Encoding.UTF8, "application/soap+xml"), TestContext.Current.CancellationToken);
        Assert.Equal("application/soap+xml", missing.Content.Headers.ContentType!.MediaType);
        Assert.Contains("env:Sender", await missing.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        var dtd = await _client.PostAsync("/soap", new StringContent(
            """<!DOCTYPE x [ <!ENTITY e SYSTEM "file:///etc/passwd"> ]><x>&e;</x>""", Encoding.UTF8, "text/xml"), TestContext.Current.CancellationToken);
        Assert.Contains("valid XML", await dtd.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task WebSocket_greets_answers_rules_and_echoes()
    {
        await _client.CreateFlowAsync(Flow("Socket", "GET", "/ws", CatchAll(Status(),
            Step("websocket", new
            {
                greeting = "hello {{ request.query.name }}",
                rules = new object[]
                {
                    new { match = "equals", pattern = "ping", reply = "pong", close = false },
                    new { match = "json", pattern = "type", reply = "got {{ message.json.type }}", close = false },
                    new { match = "equals", pattern = "bye", reply = "see you", close = true },
                },
                otherwise = "echo", intervalSeconds = 0, idleSeconds = 10, maxMinutes = 1,
            }))));

        using var socket = await _factory.Server.CreateWebSocketClient().ConnectAsync(new Uri("ws://localhost/ws?name=dev"), CancellationToken.None);
        Assert.Equal("hello dev", await Receive(socket));
        await Send(socket, "ping");
        Assert.Equal("pong", await Receive(socket));
        await Send(socket, "{\"type\":\"order\"}");
        Assert.Equal("got order", await Receive(socket));
        await Send(socket, "anything");
        Assert.Equal("anything", await Receive(socket));
        await Send(socket, "bye");
        Assert.Equal("see you", await Receive(socket));

        var plain = await _client.GetAsync("/ws", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.UpgradeRequired, plain.StatusCode);

        static Task Send(WebSocket socket, string text) =>
            socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, CancellationToken.None);

        static async Task<string> Receive(WebSocket socket)
        {
            var buffer = new byte[4096];
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var result = await socket.ReceiveAsync(buffer, timeout.Token);
            return Encoding.UTF8.GetString(buffer, 0, result.Count);
        }
    }

    private const string GreeterProto = """
        syntax = "proto3";
        package greet;
        import "google/protobuf/timestamp.proto";
        service Greeter { rpc SayHello (HelloRequest) returns (HelloReply); }
        enum Mood { MOOD_UNKNOWN = 0; HAPPY = 1; }
        message HelloRequest { string name = 1; int32 times = 2; repeated string tags = 3; }
        message HelloReply { string message = 1; Mood mood = 2; map<string, int64> counts = 3; google.protobuf.Timestamp at = 4; }
        """;

    [Fact]
    public async Task Grpc_answers_unary_calls_from_a_proto()
    {
        var file = await UploadAsync("greet.proto", GreeterProto);
        await _client.CreateFlowAsync(Flow("Greeter", "POST", "/greet.Greeter/SayHello", CatchAll(Status(),
            Step("grpc", new
            {
                protoFileId = file,
                response = "{ \"message\": \"Hello {{ vars.grpc.request.name }} x{{ vars.grpc.request.times }}\", \"mood\": \"HAPPY\", \"counts\": { \"a\": \"5\" }, \"at\": { \"seconds\": 10 } }",
                status = "0",
            }))));

        var schema = ProtoSchema.Parse(GreeterProto);
        var message = ProtoJson.Encode(schema, ".greet.HelloRequest", new JsonObject { ["name"] = "Dev", ["times"] = 3, ["tags"] = new JsonArray("x", "y") });

        // gRPC-Web: the trailers come back as a last frame in the body.
        var request = new HttpRequestMessage(HttpMethod.Post, "/greet.Greeter/SayHello") { Content = new ByteArrayContent(Frame(message, 0)) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/grpc-web+proto");
        var response = await _client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);
        var length = (body[1] << 24) | (body[2] << 16) | (body[3] << 8) | body[4];
        var reply = ProtoJson.Decode(schema, ".greet.HelloReply", body.AsSpan(5, length));
        Assert.Equal("Hello Dev x3", (string)reply["message"]!);
        Assert.Equal("HAPPY", (string)reply["mood"]!);
        Assert.Equal("5", (string)reply["counts"]!["a"]!);
        Assert.Equal("10", (string)reply["at"]!["seconds"]!);
        Assert.Equal(0x80, body[5 + length]);
        Assert.Contains("grpc-status:0", Encoding.ASCII.GetString(body, 10 + length, body.Length - 10 - length));

        // Plain gRPC: the reply is one frame.
        var native = new HttpRequestMessage(HttpMethod.Post, "/greet.Greeter/SayHello") { Content = new ByteArrayContent(Frame(message, 0)) };
        native.Content.Headers.ContentType = new MediaTypeHeaderValue("application/grpc");
        var nativeResponse = await _client.SendAsync(native, TestContext.Current.CancellationToken);
        Assert.Equal("application/grpc", nativeResponse.Content.Headers.ContentType!.MediaType);
        var nativeBody = await nativeResponse.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);
        Assert.Equal(5 + length, nativeBody.Length);
    }

    [Fact]
    public async Task Grpc_error_status_goes_in_the_headers()
    {
        var file = await UploadAsync("greet.proto", GreeterProto);
        await _client.CreateFlowAsync(Flow("Greeter", "POST", "/greet.Greeter/SayHello", CatchAll(Status(),
            Step("grpc", new { protoFileId = file, response = "{}", status = "5", statusMessage = "No such person" }))));
        var request = new HttpRequestMessage(HttpMethod.Post, "/greet.Greeter/SayHello") { Content = new ByteArrayContent(Frame([], 0)) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/grpc");
        var response = await _client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal("5", response.Headers.GetValues("grpc-status").Single());
        Assert.Equal("No%20such%20person", response.Headers.GetValues("grpc-message").Single());
    }

    [Fact]
    public async Task OAuth_server_signs_in_with_code_and_pkce()
    {
        await _client.CreateFlowAsync(Flow("Sign-in", "ANY", "/oauth/{**endpoint}", CatchAll(Status(),
            Step("oauth-server", new
            {
                issuerPath = "/oauth", issuerUrl = "", subject = "user-1", scopes = "openid profile offline_access", accessTokenMinutes = 60,
                clients = new[] { new { clientId = "web", redirectUris = "http://localhost:3000/callback" } },
                claims = new[] { new { name = "role", value = "admin" }, new { name = "email", value = "{{ oauth.subject }}@example.com" } },
            }))));

        var discovery = (await _client.GetFromJsonAsync<JsonObject>("/oauth/.well-known/openid-configuration", cancellationToken: TestContext.Current.CancellationToken))!;
        Assert.Equal("http://localhost/oauth", (string)discovery["issuer"]!);
        Assert.Equal("http://localhost/oauth/token", (string)discovery["token_endpoint"]!);
        var jwks = (await _client.GetFromJsonAsync<JsonObject>("/oauth/jwks", cancellationToken: TestContext.Current.CancellationToken))!;
        Assert.Equal("RSA", (string)jwks["keys"]![0]!["kty"]!);

        var verifier = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var challenge = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var authorize = await _client.GetAsync($"/oauth/authorize?response_type=code&client_id=web&redirect_uri={Uri.EscapeDataString("http://localhost:3000/callback")}&scope=openid%20offline_access&state=xyz&nonce=n1&code_challenge={challenge}&code_challenge_method=S256", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Found, authorize.StatusCode);
        var redirect = authorize.Headers.Location!;
        Assert.StartsWith("http://localhost:3000/callback?", redirect.ToString());
        var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(redirect.Query);
        Assert.Equal("xyz", query["state"].ToString());

        var bad = await _client.GetAsync("/oauth/authorize?response_type=code&client_id=web&redirect_uri=https%3A%2F%2Fevil.test%2F", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

        var wrongVerifier = await _client.PostAsync("/oauth/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code", ["code"] = query["code"].ToString(), ["client_id"] = "web",
            ["redirect_uri"] = "http://localhost:3000/callback", ["code_verifier"] = "nope",
        }), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, wrongVerifier.StatusCode);

        // The failed attempt used the code up, so sign in again.
        authorize = await _client.GetAsync($"/oauth/authorize?response_type=code&client_id=web&redirect_uri={Uri.EscapeDataString("http://localhost:3000/callback")}&scope=openid%20offline_access&nonce=n1&code_challenge={challenge}&code_challenge_method=S256", TestContext.Current.CancellationToken);
        query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(authorize.Headers.Location!.Query);
        var token = await _client.PostAsync("/oauth/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code", ["code"] = query["code"].ToString(), ["client_id"] = "web",
            ["redirect_uri"] = "http://localhost:3000/callback", ["code_verifier"] = verifier,
        }), TestContext.Current.CancellationToken);
        var tokens = (await token.Content.ReadFromJsonAsync<JsonObject>(cancellationToken: TestContext.Current.CancellationToken))!;
        Assert.Equal(HttpStatusCode.OK, token.StatusCode);
        var idToken = new Microsoft.IdentityModel.JsonWebTokens.JsonWebToken((string)tokens["id_token"]!);
        Assert.Equal("n1", idToken.GetClaim("nonce").Value);
        Assert.Equal("user-1", idToken.Subject);
        Assert.NotNull(tokens["refresh_token"]);

        var userInfo = new HttpRequestMessage(HttpMethod.Get, "/oauth/userinfo");
        userInfo.Headers.Authorization = new AuthenticationHeaderValue("Bearer", (string)tokens["access_token"]!);
        var info = (await (await _client.SendAsync(userInfo, TestContext.Current.CancellationToken)).Content.ReadFromJsonAsync<JsonObject>(cancellationToken: TestContext.Current.CancellationToken))!;
        Assert.Equal("user-1", (string)info["sub"]!);
        Assert.Equal("user-1@example.com", (string)info["email"]!);

        var refreshed = await _client.PostAsync("/oauth/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token", ["refresh_token"] = (string)tokens["refresh_token"]!, ["client_id"] = "web",
        }), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);
    }

    [Fact]
    public async Task OAuth_client_credentials_checks_the_secret()
    {
        await _client.CreateFlowAsync(Flow("Sign-in", "ANY", "/auth/{**endpoint}", CatchAll(Status(),
            Step("oauth-server", new { issuerPath = "/auth", clientSecret = "s3cret", subject = "x", scopes = "api" }))));

        var wrong = new HttpRequestMessage(HttpMethod.Post, "/auth/token")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["grant_type"] = "client_credentials" }),
        };
        wrong.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("svc:wrong")));
        var wrongResponse = await _client.SendAsync(wrong, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, wrongResponse.StatusCode);
        Assert.Equal("invalid_client", (string)(await wrongResponse.Content.ReadFromJsonAsync<JsonObject>(cancellationToken: TestContext.Current.CancellationToken))!["error"]!);

        var right = await _client.PostAsync("/auth/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials", ["client_id"] = "svc", ["client_secret"] = "s3cret", ["scope"] = "api",
        }), TestContext.Current.CancellationToken);
        var json = (await right.Content.ReadFromJsonAsync<JsonObject>(cancellationToken: TestContext.Current.CancellationToken))!;
        Assert.Equal("Bearer", (string)json["token_type"]!);
        Assert.Null(json["id_token"]);
        var access = new Microsoft.IdentityModel.JsonWebTokens.JsonWebToken((string)json["access_token"]!);
        Assert.Equal("RS256", access.Alg);
        Assert.Equal("svc", access.Subject);
    }

    [Fact]
    public async Task Set_cookie_sends_each_cookie_with_flags()
    {
        await _client.CreateFlowAsync(Flow("Login", "POST", "/login", CatchAll(Status(),
            Step("set-cookie", new
            {
                cookies = new object[]
                {
                    new { action = "set", name = "session", value = "abc 123", maxAgeSeconds = 3600 },
                    new { action = "delete", name = "old", value = "", maxAgeSeconds = 0 },
                },
                path = "/", domain = "", sameSite = "strict", httpOnly = true, secure = true,
            }),
            Body("ok"))));
        var response = await _client.PostAsync("/login", null, TestContext.Current.CancellationToken);
        var cookies = response.Headers.GetValues("Set-Cookie").ToList();
        Assert.Equal(2, cookies.Count);
        Assert.StartsWith("session=abc%20123", cookies[0]);
        Assert.Contains("max-age=3600", cookies[0], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", cookies[0], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", cookies[0], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", cookies[0], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("max-age=0", cookies[1], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Compress_gzips_when_the_caller_accepts_it()
    {
        var text = string.Concat(Enumerable.Repeat("compress me ", 200));
        await _client.CreateFlowAsync(Flow("Big", "GET", "/big", CatchAll(Status(),
            Step("static-body", new { contentType = "text/plain", body = text }),
            Step("compress", new { algorithm = "auto", onlyWhenAccepted = true, minBytes = 0, level = "optimal" }))));

        var request = new HttpRequestMessage(HttpMethod.Get, "/big");
        request.Headers.AcceptEncoding.ParseAdd("gzip");
        var response = await _client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal("gzip", response.Content.Headers.ContentEncoding.Single());
        var bytes = await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);
        Assert.True(bytes.Length < text.Length);
        await using var gzip = new GZipStream(new MemoryStream(bytes), CompressionMode.Decompress);
        Assert.Equal(text, await new StreamReader(gzip).ReadToEndAsync(TestContext.Current.CancellationToken));

        var plain = await _client.GetAsync("/big", TestContext.Current.CancellationToken);
        Assert.Empty(plain.Content.Headers.ContentEncoding);
        Assert.Equal(text, await plain.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Transform_json_reshapes_with_jmespath_and_jsonpath()
    {
        await _client.CreateFlowAsync(Flow("Shape", "POST", "/shape", CatchAll(Status(),
            Step("transform-json", new { source = "request", language = "jmespath", expression = "{ id: order.id, names: order.lines[].name }", output = "vars", saveAs = "shaped" }),
            Step("transform-json", new { source = "request", language = "jsonpath", expression = "$.order.lines[?(@.price > 5)].name", output = "body", saveAs = "" }))));
        var response = await _client.PostAsJsonAsync("/shape", new { order = new { id = 7, lines = new[] { new { name = "a", price = 3 }, new { name = "b", price = 9 } } } }, cancellationToken: TestContext.Current.CancellationToken);
        var body = (await response.Content.ReadFromJsonAsync<JsonArray>(cancellationToken: TestContext.Current.CancellationToken))!;
        Assert.Equal(["b"], body.Select(n => (string)n!));
    }

    [Fact]
    public async Task Log_writes_its_message_into_history()
    {
        await _client.CreateFlowAsync(Flow("Logged", "GET", "/logged", CatchAll(Status(),
            Step("log", new { message = "Saw {{ request.query.id }}", level = "warning" }),
            Body("ok"))));
        await _client.GetAsync("/logged?id=9", TestContext.Current.CancellationToken);
        var page = await _client.WaitForHistoryAsync(1);
        var detail = (await _client.GetFromJsonAsync<JsonObject>($"/admin/api/history/{page.Items[0].Id}", cancellationToken: TestContext.Current.CancellationToken))!;
        Assert.Contains("Warning: Saw 9", detail.ToJsonString());
    }

    [Fact]
    public async Task Webhook_signature_is_accepted_by_verify_signature()
    {
        await _client.CreateFlowAsync(Flow("Receiver", "POST", "/hook", CatchAll(Status(),
            Step("verify-signature", new { style = "stripe", secret = "whsec", toleranceSeconds = 300, onFailure = "stop", failureStatus = 401 }),
            Body("verified"))));
        await _client.CreateFlowAsync(Flow("Sender", "POST", "/send", CatchAll(Status(),
            Step("webhook-signature", new { style = "stripe", secret = "whsec", payload = "{ \"id\": {{ to_json request.json.id }} }", saveAs = "signed" }),
            Step("webhook", new
            {
                method = "POST", url = "http://localhost/hook", saveAs = "webhook", timeoutMs = 5000, onFailure = "continue", waitForResponse = true,
                headers = new[] { new { name = "Stripe-Signature", value = "{{ vars.signed.signature }}" }, new { name = "Content-Type", value = "application/json" } },
                body = "{{ vars.signed.payload }}",
            }),
            Body("{{ vars.webhook.status_code }}|{{ vars.webhook.body }}"))));

        var response = await _client.PostAsJsonAsync("/send", new { id = 5 }, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("200|verified", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Fixtures_upload_list_replace_and_delete()
    {
        async Task<HttpResponseMessage> Upload(string name, string content, string folder, bool overwrite = false)
        {
            using var form = new MultipartFormDataContent
            {
                { new ByteArrayContent(Encoding.UTF8.GetBytes(content)), "file", name },
                { new StringContent(folder), "folder" },
                { new StringContent(overwrite ? "true" : "false"), "overwrite" },
            };
            return await _client.PostAsync("/admin/api/fixtures", form);
        }

        Assert.Equal(HttpStatusCode.OK, (await Upload("1.json", "{\"id\":1}", "users")).StatusCode);
        Assert.Equal("{\"id\":1}", await File.ReadAllTextAsync(Path.Combine(_factory.FixturesPath, "users", "1.json"), TestContext.Current.CancellationToken));
        Assert.Equal(HttpStatusCode.Conflict, (await Upload("1.json", "{\"id\":2}", "users")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Upload("1.json", "{\"id\":2}", "users", overwrite: true)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Upload("x.json", "x", "../outside")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Upload("x.json", "x", "a/../../outside")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Upload("x.json", "x", "/rooted")).StatusCode);
        Assert.True(File.Exists(Path.Combine(_factory.FixturesPath, "rooted", "x.json")));

        var listing = (await _client.GetFromJsonAsync<JsonObject>("/admin/api/fixtures", cancellationToken: TestContext.Current.CancellationToken))!;
        Assert.Contains(listing["files"]!.AsArray(), f => (string)f!["path"]! == "users/1.json");

        await _client.CreateFlowAsync(Flow("Users", "GET", "/users/{id}", CatchAll(Status(),
            Step("static-file", new { path = "users/{{ request.route.id }}.json", contentType = "", notFound = "404" }))));
        Assert.Equal("{\"id\":2}", await _client.GetStringAsync("/users/1", TestContext.Current.CancellationToken));

        Assert.Equal(HttpStatusCode.BadRequest, (await _client.DeleteAsync("/admin/api/fixtures?path=../devecho.db", TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _client.DeleteAsync("/admin/api/fixtures?path=users/1.json", TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync("/users/1", TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.DeleteAsync("/admin/api/fixtures?path=users/1.json", TestContext.Current.CancellationToken)).StatusCode);
        Assert.True(File.Exists(Path.Combine(_factory.DataDirectory, "devecho.db")));
    }

    private async Task<string> UploadAsync(string name, string content)
    {
        using var form = new MultipartFormDataContent { { new ByteArrayContent(Encoding.UTF8.GetBytes(content)), "file", name } };
        var response = await _client.PostAsync("/admin/api/files", form);
        return (string)(await response.Content.ReadFromJsonAsync<JsonObject>())!["id"]!;
    }

    private static byte[] Frame(byte[] message, byte flag)
    {
        var framed = new byte[5 + message.Length];
        framed[0] = flag;
        framed[1] = (byte)(message.Length >> 24);
        framed[2] = (byte)(message.Length >> 16);
        framed[3] = (byte)(message.Length >> 8);
        framed[4] = (byte)message.Length;
        message.CopyTo(framed, 5);
        return framed;
    }
}
